use anyhow::{Context, Result, anyhow, bail, ensure};
use chrono::{DateTime, Local, TimeZone, Utc};
use rusty_awake_engine::{
    platform::{self, Windows},
    session::{self, Action, Guard, Limit, Now, Plan, Power, Process, Record, Session},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    fs::{File, OpenOptions},
    os::windows::fs::OpenOptionsExt,
    sync::mpsc::{self, Receiver, RecvTimeoutError, Sender},
    thread::{self, JoinHandle},
    time::Duration,
};

#[derive(Default)]
pub struct Engine {
    worker: Option<Worker>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Instance {
    name: String,
    pid: u32,
    created: u64,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Draft {
    screen: bool,
    mode: String,
    minutes: String,
    until: String,
    guard: String,
    process: Option<Instance>,
}

#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "snake_case", deny_unknown_fields)]
enum Command {
    View {
        draft: Draft,
    },
    Apps {
        window_pid: u32,
    },
    Start {
        draft: Draft,
        deadline: Option<i64>,
        confirmed_no_timer: bool,
    },
    Stop,
    Extend,
    Screen {
        enabled: bool,
    },
}

impl Draft {
    fn plan(&self, now: Now, zone: &impl TimeZone, choices: &[Process]) -> Result<Plan> {
        let guard = match self.guard.as_str() {
            "plugged" => Guard::PluggedIn,
            "off" => Guard::Off,
            "10" | "20" | "30" | "50" => Guard::Reserve(self.guard.parse()?),
            _ => bail!("Choose a battery rule."),
        };
        let limit = match self.mode.as_str() {
            "timer" => Limit::minutes(&self.minutes).map_err(|e| anyhow!(e))?,
            "until" => Limit::Until(
                session::next_time(zone, now.wall, &self.until).map_err(|e| anyhow!(e))?,
            ),
            "manual" => Limit::Manual,
            _ => bail!("Choose a duration."),
        };
        let process = self
            .process
            .as_ref()
            .map(|selected| {
                choices
                    .iter()
                    .find(|p| {
                        p.pid == selected.pid
                            && p.created == selected.created
                            && p.name == selected.name
                    })
                    .cloned()
                    .context("Choose that running app again or clear the stop condition.")
            })
            .transpose()?;
        Ok(Plan {
            screen: self.screen,
            limit,
            guard,
            process,
        })
    }
}

fn deadline(limit: Limit) -> Option<i64> {
    match limit {
        Limit::Until(at) => Some(at.timestamp()),
        _ => None,
    }
}

fn validate_start(plan: &Plan, expected: Option<i64>, confirmed_no_timer: bool) -> Result<()> {
    ensure!(
        plan.limit != Limit::Manual || confirmed_no_timer,
        "Confirm running without a timer first."
    );
    ensure!(
        deadline(plan.limit) == expected,
        "The stop time changed. Check the new date and time before starting."
    );
    Ok(())
}

fn clock(span: Duration, round_up: bool) -> String {
    let seconds = span.as_secs() + u64::from(round_up && span.subsec_nanos() != 0);
    format!(
        "{:02}:{:02}:{:02}",
        seconds / 3600,
        seconds / 60 % 60,
        seconds % 60
    )
}

fn local(time: DateTime<Utc>) -> String {
    time.with_timezone(&Local)
        .format("%a, %d %b %Y · %H:%M %:z")
        .to_string()
}

fn guard_name(guard: Guard) -> String {
    match guard {
        Guard::PluggedIn => "Stop if unplugged".into(),
        Guard::Off => "No battery rule".into(),
        Guard::Reserve(level) => format!("Stop at {level}% or less on battery"),
    }
}

fn preview(plan: &Plan, now: Now, power: Power) -> Value {
    let caption = match plan.limit {
        Limit::Timer(span) => format!("Ends around {}", local(now.wall + span)),
        Limit::Until(at) => format!(
            "Until {} · in {}",
            local(at),
            clock((at - now.wall).to_std().unwrap_or_default(), true)
        ),
        Limit::Manual => "No timer · Stop manually or use a stop condition.".into(),
    };
    json!({
        "caption": caption, "deadline": deadline(plan.limit),
        "warning": plan.guard.check(power).err()
    })
}

fn status(s: &Session, now: Now) -> Value {
    let left = s.remaining(now);
    let caption = match (s.plan.limit, left) {
        (Limit::Until(at), _) => format!("Remaining · scheduled for {}", local(at)),
        (_, Some(time)) => format!("Remaining · ends around {}", local(now.wall + time)),
        _ => "Elapsed · no timer".into(),
    };
    let progress = left
        .zip(s.total())
        .map(|(remaining, total)| 100.0 * (1.0 - remaining.as_secs_f64() / total.as_secs_f64()));
    json!({
        "clock": clock(left.unwrap_or_else(|| s.elapsed(now)), left.is_some()),
        "progress": progress, "caption": caption, "started": local(s.started.wall),
        "screen": s.plan.screen, "timer": matches!(s.plan.limit, Limit::Timer(_)),
        "can_extend": s.can_extend(), "guard": guard_name(s.plan.guard),
        "process": s.plan.process.as_ref().map(|p| format!("{} · PID {}", p.name, p.pid))
    })
}

fn record(item: &Record) -> Value {
    json!({
        "started": local(item.started), "elapsed": clock(item.elapsed, false),
        "screen": item.screen, "process": item.process, "reason": item.reason
    })
}

struct Monitor {
    core: session::Engine<Windows>,
    choices: Vec<Process>,
    problem: Option<String>,
}

impl Monitor {
    fn execute(&mut self, command: Command, now: Now, power: Power) -> Result<Value> {
        let mut setup = Value::Null;
        let mut apps = Vec::new();
        let action = match command {
            Command::View { draft } => {
                if self.core.current().is_none() {
                    setup = match draft.plan(now, &Local, &self.choices) {
                        Ok(plan) => preview(&plan, now, power),
                        Err(e) => {
                            json!({"caption": "", "deadline": null, "warning": e.to_string()})
                        }
                    };
                }
                None
            }
            Command::Apps { window_pid } => {
                ensure!(
                    self.core.current().is_none(),
                    "Stop the session before choosing an app."
                );
                self.choices = platform::processes().context("Cannot list running apps")?;
                self.choices.retain(|p| p.pid != window_pid);
                apps = self
                    .choices
                    .iter()
                    .map(|p| {
                        json!({
                            "pid": p.pid, "name": p.name, "created": p.created
                        })
                    })
                    .collect();
                None
            }
            Command::Start {
                draft,
                deadline,
                confirmed_no_timer,
            } => {
                let plan = draft.plan(now, &Local, &self.choices)?;
                validate_start(&plan, deadline, confirmed_no_timer)?;
                Some(Action::Start(plan))
            }
            Command::Stop => Some(Action::Stop),
            Command::Extend => Some(Action::Extend),
            Command::Screen { enabled } => Some(Action::Screen(enabled)),
        };
        if let Some(action) = action {
            let starting = matches!(action, Action::Start(_));
            let stopping = matches!(action, Action::Stop);
            match self.core.apply(action, now, power) {
                Ok(()) if starting => self.problem = None,
                Ok(()) => {}
                Err(error) if stopping => self.problem = Some(error),
                Err(error) => bail!(error),
            }
        }
        let source = match power.plugged {
            Some(true) => "Plugged in",
            Some(false) => "On battery",
            None => "Power source unknown",
        };
        let history: Vec<_> = self.core.history.iter().map(record).collect();
        Ok(json!({
            "active": self.core.current().map(|s| status(s, now)),
            "source": source, "percent": power.percent, "apps": apps,
            "preview": setup, "history": history, "problem": self.problem
        }))
    }
}

struct Job {
    command: Command,
    reply: Sender<Result<Value>>,
}

struct Worker {
    _lock: File,
    sender: Option<Sender<Job>>,
    task: Option<JoinHandle<()>>,
}

impl Worker {
    fn start() -> Result<Self> {
        let lock = OpenOptions::new()
            .read(true)
            .write(true)
            .truncate(false)
            .create(true)
            .share_mode(0)
            .open(crate::data_dir()?.join("session.lock"))
            .context("Close any other Awake preview first")?;
        let (sender, receiver) = mpsc::channel();
        let task = thread::Builder::new()
            .name("Awake stop conditions".into())
            .spawn(move || Self::run(receiver))
            .context("Cannot start the power monitor")?;
        Ok(Self {
            _lock: lock,
            sender: Some(sender),
            task: Some(task),
        })
    }

    // The request lives here, not on the window's refresh clock. Stop conditions
    // must still be checked while the UI is minimized or the pipe is idle.
    fn run(receiver: Receiver<Job>) {
        let mut monitor = Monitor {
            core: session::Engine::new(Windows),
            choices: Vec::new(),
            problem: None,
        };
        loop {
            let job = if let Some(active) = monitor.core.current() {
                let wait = active
                    .remaining(Now::read())
                    .unwrap_or(Duration::MAX)
                    .min(Duration::from_secs(1));
                match receiver.recv_timeout(wait) {
                    Ok(job) => Some(job),
                    Err(RecvTimeoutError::Timeout) => None,
                    Err(RecvTimeoutError::Disconnected) => break,
                }
            } else {
                let Ok(job) = receiver.recv() else { break };
                Some(job)
            };
            let power = platform::power();
            let now = Now::read();
            if let Err(error) = monitor.core.poll(now, power) {
                monitor.problem = Some(error);
            }
            if let Some(job) = job
                && job
                    .reply
                    .send(monitor.execute(job.command, now, power))
                    .is_err()
            {
                break;
            }
        }
    }
}

impl Drop for Worker {
    fn drop(&mut self) {
        self.sender.take();
        if let Some(task) = self.task.take() {
            let _ = task.join();
        }
    }
}

impl Engine {
    pub fn handle(&mut self, request: &Value) -> Result<Value> {
        let command = serde_json::from_value(request.clone()).context("Invalid Awake command")?;
        if self.worker.is_none() {
            self.worker = Some(Worker::start()?);
        }
        let worker = self.worker.as_ref().context("No power monitor")?;
        let (reply, result) = mpsc::channel();
        worker
            .sender
            .as_ref()
            .context("Monitor is closing")?
            .send(Job { command, reply })
            .map_err(|_| anyhow!("Power monitor ended. Restart Awake."))?;
        result
            .recv()
            .context("Power monitor ended before replying. Restart Awake.")?
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Instant;

    fn draft() -> Draft {
        Draft {
            screen: false,
            mode: "until".into(),
            minutes: "60".into(),
            until: "00:05".into(),
            guard: "20".into(),
            process: None,
        }
    }

    #[test]
    fn starting_after_the_previewed_deadline_cannot_roll_into_tomorrow() -> Result<()> {
        let now = Now {
            wall: Utc.with_ymd_and_hms(2026, 4, 1, 23, 59, 0).unwrap(),
            tick: Instant::now(),
        };
        let draft = draft();
        let plan = draft.plan(now, &Utc, &[])?;
        let expected = deadline(plan.limit);
        validate_start(&plan, expected, false)?;
        let later = Now {
            wall: now.wall + Duration::from_secs(360),
            ..now
        };
        let new_plan = draft.plan(later, &Utc, &[])?;
        assert!(validate_start(&new_plan, expected, false).is_err());
        assert!(validate_start(&new_plan, None, false).is_err());
        Ok(())
    }

    #[test]
    fn manual_sessions_require_explicit_confirmation_without_a_deadline() -> Result<()> {
        let plan = Plan {
            screen: true,
            limit: Limit::Manual,
            guard: Guard::Off,
            process: None,
        };
        assert!(validate_start(&plan, None, false).is_err());
        assert!(validate_start(&plan, Some(1), true).is_err());
        validate_start(&plan, None, true)?;
        Ok(())
    }

    #[test]
    fn selection_requires_the_same_instance_not_just_a_reused_pid() -> Result<()> {
        let now = Now {
            wall: Utc.with_ymd_and_hms(2026, 4, 1, 9, 0, 0).unwrap(),
            tick: Instant::now(),
        };
        let mut draft = draft();
        draft.process = Some(Instance {
            name: "Test.exe".into(),
            pid: 123,
            created: 42,
        });
        let mut choices = [Process {
            name: "Test.exe".into(),
            pid: 123,
            created: 24,
        }];
        assert!(draft.plan(now, &Utc, &choices).is_err());
        choices[0].created = 42;
        let plan = draft.plan(now, &Utc, &choices)?;
        assert!(
            plan.guard
                .check(Power {
                    plugged: Some(false),
                    percent: Some(20)
                })
                .is_err()
        );
        assert!(
            plan.guard
                .check(Power {
                    plugged: Some(true),
                    percent: Some(10)
                })
                .is_ok()
        );
        Ok(())
    }
}
