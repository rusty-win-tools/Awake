using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace RustyPreview;

public sealed partial class MainWindow
{
    private sealed record AwakeDraft(bool screen, string mode, string minutes, string until, string guard, JsonElement? process);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? clock;

    private static StackPanel Stack(params UIElement[] items)
    {
        var panel = new StackPanel { Spacing = 12 };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    private static StackPanel Actions(params UIElement[] items)
    {
        var row = Stack(items);
        row.Orientation = Orientation.Horizontal;
        row.Spacing = 8;
        return row;
    }

    private static TextBlock Note(string body) => new() { Text = body, TextWrapping = TextWrapping.Wrap };
    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString() ?? "";
    private static bool Flag(JsonElement value, string key) => value.GetProperty(key).GetBoolean();
    private static string Mode(bool screen) => screen ? "PC + screen" : "PC only";

    private static Grid Pair(FrameworkElement left, FrameworkElement right)
    {
        var layout = new Grid { ColumnSpacing = 16, RowSpacing = 12 };
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.ColumnDefinitions.Add(new ColumnDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(right, 1);
        layout.Children.Add(left);
        layout.Children.Add(right);
        layout.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 690;
            Grid.SetColumnSpan(left, narrow ? 2 : 1);
            Grid.SetColumnSpan(right, narrow ? 2 : 1);
            Grid.SetColumn(right, narrow ? 0 : 1);
            Grid.SetRow(right, narrow ? 1 : 0);
        };
        return layout;
    }

    private async Task<JsonElement?> ChooseAppAsync(JsonElement? prior)
    {
        if (hostClosing || hostDialog || hostCheckingClose) return null;
        hostDialog = true;
        try
        {
            var find = new TextBox { PlaceholderText = "Find executable name or PID · Ctrl+F" };
            AutomationProperties.SetName(find, "Find executable name or PID");
            var list = new ListView { Height = Math.Clamp(Root.ActualHeight - 385, 120, 260) };
            AutomationProperties.SetName(list, "Running apps in this Windows session");
            var status = Note("Checking available processes…");
            var chooser = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, Title = "Stop when an app exits", PrimaryButtonText = "Use app",
                CloseButtonText = "Cancel", IsPrimaryButtonEnabled = false
            };
            var available = Array.Empty<JsonElement>();
            var matches = Array.Empty<JsonElement>();
            bool loading = false;
            JsonElement? accepted = null;
            JsonElement? Current() => list.SelectedIndex >= 0 && list.SelectedIndex < matches.Length
                ? matches[list.SelectedIndex] : null;
            void Filter()
            {
                prior = Current() ?? prior;
                string query = find.Text.Trim();
                matches = available.Where(item => Text(item, "name").Contains(query, StringComparison.OrdinalIgnoreCase)
                    || item.GetProperty("pid").ToString().Contains(query, StringComparison.Ordinal)).ToArray();
                chooser.IsPrimaryButtonEnabled = false;
                list.ItemsSource = matches.Select(item => $"{Text(item, "name")}   ·   PID {item.GetProperty("pid")}").ToArray();
                if (prior is { } chosen)
                {
                    int index = Array.FindIndex(matches, item =>
                        item.GetProperty("pid").GetUInt32() == chosen.GetProperty("pid").GetUInt32()
                        && item.GetProperty("created").GetUInt64() == chosen.GetProperty("created").GetUInt64()
                        && Text(item, "name") == Text(chosen, "name"));
                    list.SelectedIndex = index;
                    if (index >= 0) list.ScrollIntoView(list.SelectedItem);
                }
                status.Text = matches.Length == 0 ? "No matches. Try a different name or refresh." : $"{matches.Length} of {available.Length} available";
            }
            async Task Load()
            {
                if (loading) return;
                loading = true;
                chooser.IsPrimaryButtonEnabled = false;
                list.IsEnabled = find.IsEnabled = false;
                status.Text = "Checking available processes…";
                try
                {
                    var result = await CallAsync(new { op = "apps", window_pid = Environment.ProcessId });
                    available = result.GetProperty("apps").EnumerateArray().ToArray();
                    Filter();
                }
                catch (PreviewException error)
                {
                    available = [];
                    Filter();
                    status.Text = error.Message;
                }
                finally
                {
                    loading = false;
                    list.IsEnabled = find.IsEnabled = true;
                    chooser.IsPrimaryButtonEnabled = Current().HasValue;
                }
            }
            void UseCurrent()
            {
                if (loading || Current() is not { } item) return;
                accepted = item;
                chooser.Hide();
            }
            list.SelectionChanged += (_, _) => chooser.IsPrimaryButtonEnabled = !loading && list.SelectedIndex >= 0;
            list.DoubleTapped += (_, _) => UseCurrent();
            list.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                UseCurrent();
            };
            find.TextChanged += (_, _) => Filter();
            find.KeyDown += (_, e) =>
            {
                if (loading || e.Key is not (VirtualKey.Down or VirtualKey.Enter) || matches.Length == 0) return;
                e.Handled = true;
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                list.Focus(FocusState.Keyboard);
            };
            var refresh = ActionButton("Refresh · F5", Load);
            var searchKey = new KeyboardAccelerator { Key = VirtualKey.F, Modifiers = VirtualKeyModifiers.Control };
            searchKey.Invoked += (_, e) => { e.Handled = true; find.Focus(FocusState.Keyboard); };
            var refreshKey = new KeyboardAccelerator { Key = VirtualKey.F5 };
            refreshKey.Invoked += async (_, e) => { e.Handled = true; await GuardAsync(Load); };
            chooser.KeyboardAccelerators.Add(searchKey);
            chooser.KeyboardAccelerators.Add(refreshKey);
            chooser.Content = Stack(Note("Pick a process in this Windows session. Closing a window may leave it running. A restart counts as an exit."),
                find, Row(refresh, status, new Grid()), list);
            chooser.Opened += async (_, _) =>
            {
                await GuardAsync(Load);
                if (chooser.IsLoaded) find.Focus(FocusState.Programmatic);
            };
            var choice = await chooser.ShowAsync();
            return choice == ContentDialogResult.Primary ? Current() : accepted;
        }
        finally { hostDialog = false; }
    }

    private void BuildPages()
    {
        string[] modes = ["timer", "until", "manual"];
        string[] guards = ["20", "10", "30", "50", "plugged", "off"];
        var power = Label("Checking power…");
        var battery = new ProgressBar { Minimum = 0, Maximum = 100, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(battery, "Battery charge");
        var idleStatus = Note("No active request. Normal sleep settings apply until you start.");
        var warning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var screen = new ToggleSwitch { Header = "Prevent idle sleep", OffContent = "PC only", OnContent = "PC + screen" };
        var screenHelp = Note("Let the display sleep normally.");
        var mode = new ComboBox { Header = "Duration", ItemsSource = new[] { "Timer", "Until time", "No timer" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var minutes = new TextBox { Header = "Minutes · 1–1440", Text = "60", MaxLength = 12 };
        var presets = Actions();
        foreach (var (value, label) in new[] { (15, "15m"), (30, "30m"), (60, "1h"), (120, "2h"), (240, "4h") })
        {
            var preset = new Button { Content = label, Padding = new Thickness(9, 5, 9, 5) };
            AutomationProperties.SetName(preset, $"Set timer to {value} minutes");
            preset.Click += (_, _) => minutes.Text = value.ToString();
            presets.Children.Add(preset);
        }
        var timerFields = Stack(minutes, presets);
        var nextHour = DateTimeOffset.UtcNow.AddHours(1).ToLocalTime();
        var until = new TimePicker
        {
            Header = "Next local time", ClockIdentifier = "24HourClock",
            Time = new TimeSpan(nextHour.Hour, nextHour.Minute, 0), Visibility = Visibility.Collapsed
        };
        var preview = Note("Checking your schedule…");
        var guard = new ComboBox
        {
            Header = "Battery protection", HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "Stop at 20% on battery", "Stop at 10% on battery", "Stop at 30% on battery",
                "Stop at 50% on battery", "Stop if unplugged", "No battery rule" }, SelectedIndex = 0
        };
        var watchApp = Note("Optionally stop when one specific process exits.");
        var clear = new Button { Content = "Clear", Visibility = Visibility.Collapsed };
        JsonElement? selected = null;
        var start = new Button { Content = "Start session", IsEnabled = false, Style = StyleFor("AccentButtonStyle") };
        var stop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var recentStop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var guideStop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var recentPower = Label("");
        var guidePower = Label("");
        var guideLive = Note("");
        var guideWarning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var recentWarning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var extend = new Button { Content = "Add 15 min" };
        ToolTipService.SetToolTip(start, "Start on the Session page (Ctrl+Enter)");
        ToolTipService.SetToolTip(extend, "Add 15 minutes, up to 24 hours (Ctrl+E)");
        foreach (var action in new[] { stop, recentStop, guideStop })
            ToolTipService.SetToolTip(action, "End the active session (Ctrl+.)");
        var toggleDisplay = new Button();
        var liveMode = Heading("");
        var digits = new TextBlock { FontSize = 52, HorizontalAlignment = HorizontalAlignment.Center };
        var span = Note("");
        span.HorizontalAlignment = HorizontalAlignment.Center;
        var meter = new ProgressBar { Maximum = 100 };
        AutomationProperties.SetName(meter, "Session progress");
        var liveDetails = Note("");
        var live = Stack(Card(Stack(liveMode, digits, span, meter, Actions(extend, toggleDisplay))),
            Card(Stack(Heading("Stop conditions"), liveDetails)),
            Note("Minimize to keep running. Stop or exit to release the request. This will not put your PC to sleep."));
        live.Visibility = Visibility.Collapsed;
        var sessions = Stack();
        var recentSummary = Note("The last 20 completed sessions, only in this window.");
        var history = Stack(recentWarning, recentSummary, sessions);
        var guide = Stack(guideWarning, guideLive,
            Card(Stack(Heading("A temporary power request"),
                Note("PC only prevents automatic idle sleep. PC + screen also asks Windows to keep the display on. Minimize to keep the session running. Closing Awake releases the request. Stop does not force sleep."),
                Note("Manual sleep, screen savers, lid actions, policy, critical battery and Modern Standby limits may still override the request. Awake never changes your power plan or simulates activity."))),
            Card(Stack(Heading("The first stop condition wins"),
                Note("Pick a 1–1440 minute timer or the next occurrence of a local clock time. Until time can be tomorrow. A skipped time is rejected; moving the clock back never makes an active request last longer."),
                Note("No timer can run indefinitely. Battery protection ends a session if Windows cannot verify the required power information. A percentage cutoff only applies on battery."))),
            Card(Stack(Heading("Choose a running app"),
                Note("Pick the exact name and PID from this Windows session. Protected processes may be unavailable. Closing a window may leave the app running. A restarted app is a new instance and must be selected again."))),
            Card(Stack(Heading("Keyboard"),
                Note("Ctrl+Enter   Start on Session    ·    Ctrl+.   Stop from any page    ·    Ctrl+E   Add 15 minutes\nCtrl+F   Find an app    ·    F5   Refresh    ·    Ctrl+1–3   Switch pages    ·    Ctrl+B   Toggle sidebar"))),
            ActionButton("Back to Session", () => { GoTo(0); return Task.CompletedTask; }));
        var gate = new SemaphoreSlim(1, 1);
        bool active = false, sending = false, canExtend = false, displayOn = false;
        string historyKey = "";
        long? expected = null;
        AwakeDraft? ready = null;
        AwakeDraft Draft() => new(screen.IsOn, modes[Math.Max(0, mode.SelectedIndex)], minutes.Text,
            until.Time.ToString(@"hh\:mm"), guards[Math.Max(0, guard.SelectedIndex)], selected);
        void Invalidate()
        {
            ready = null;
            start.IsEnabled = false;
            screenHelp.Text = screen.IsOn ? "Keep the display on too. This uses more power." : "Let the display sleep normally.";
            timerFields.Visibility = ShowIf(mode.SelectedIndex == 0);
            until.Visibility = ShowIf(mode.SelectedIndex == 1);
            preview.Text = "Checking your schedule…";
        }
        var choose = new Button { Content = "Choose app…" };
        async Task Pick()
        {
            if (active || sending) return;
            if (await ChooseAppAsync(selected) is JsonElement app)
            {
                selected = app;
                watchApp.Text = $"Stop when {Text(app, "name")} · PID {app.GetProperty("pid")} exits.";
                choose.Content = "Change app…";
                clear.Visibility = Visibility.Visible;
            }
            Invalidate();
        }
        choose.Click += async (_, _) => await GuardAsync(Pick);
        ToolTipService.SetToolTip(choose, "Find a running app (Ctrl+F)");
        clear.Click += (_, _) =>
        {
            selected = null;
            watchApp.Text = "Optionally stop when one specific process exits.";
            choose.Content = "Choose app…";
            clear.Visibility = Visibility.Collapsed;
            Invalidate();
        };
        screen.Toggled += (_, _) => Invalidate();
        mode.SelectionChanged += (_, _) => Invalidate();
        minutes.TextChanging += (_, _) => Invalidate();
        until.TimeChanged += (_, _) => Invalidate();
        guard.SelectionChanged += (_, _) => Invalidate();
        var controls = Pair(
            Card(Stack(Heading("Keep awake"), screen, screenHelp, mode, timerFields, until, preview)),
            Card(Stack(Heading("Stop conditions"), battery, guard,
                Note("The first condition wins. A battery rule blocks or ends a session if Windows cannot verify power."),
                Heading("App exit"), watchApp, Actions(choose, clear))));
        var setup = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = Stack(idleStatus, controls,
                Note("No power plan changes or simulated activity. Manual sleep, locking, lid actions and Windows policies still apply."))
        };
        var sessionPage = new ScrollViewer { Content = Stack(warning, setup, live) };

        void History(JsonElement rows)
        {
            string key = rows.GetRawText();
            if (key == historyKey) return;
            historyKey = key;
            sessions.Children.Clear();
            if (rows.GetArrayLength() == 0)
                sessions.Children.Add(Card(Stack(Heading("No completed sessions"),
                    Note("Start a session to see its duration and the reason it ended here."))));
            foreach (var row in rows.EnumerateArray())
            {
                var entry = Stack(Heading($"{Text(row, "elapsed")}   ·   {Mode(Flag(row, "screen"))}"),
                    Caption($"Started {Text(row, "started")}"), Note(Text(row, "reason")));
                if (Text(row, "process") is { Length: > 0 } process) entry.Children.Add(Note($"Watched {process}"));
                sessions.Children.Add(Card(entry));
            }
            if (rows.GetArrayLength() > 0)
                idleStatus.Text = $"Last session · {Text(rows[0], "elapsed")} · {Text(rows[0], "reason")}";
        }

        void Render(JsonElement result, AwakeDraft draft)
        {
            var charge = result.GetProperty("percent");
            bool hasBattery = charge.ValueKind == JsonValueKind.Number;
            power.Text = recentPower.Text = guidePower.Text = Text(result, "source") + (hasBattery ? $" · {charge}%" : "");
            battery.Visibility = ShowIf(hasBattery);
            if (hasBattery) battery.Value = charge.GetInt32();
            var session = result.GetProperty("active");
            active = session.ValueKind == JsonValueKind.Object;
            History(result.GetProperty("history"));
            ready = null;
            string problem = Text(result, "problem");
            setup.Visibility = start.Visibility = ShowIf(!active);
            live.Visibility = stop.Visibility = recentStop.Visibility = guideStop.Visibility = ShowIf(active);
            guideLive.Text = active ? $"Active · {Text(session, "clock")} · {Mode(Flag(session, "screen"))}" : "No active request.";
            recentSummary.Text = (active ? $"Active · {Text(session, "clock")}   ·   " : "") +
                "The last 20 completed sessions, only in this window.";
            if (active)
            {
                displayOn = Flag(session, "screen");
                liveMode.Text = $"Request active   ·   {Mode(displayOn)}";
                digits.Text = Text(session, "clock");
                Title = $"{digits.Text} · {Mode(displayOn)} — Rusty Awake Preview";
                span.Text = Text(session, "caption");
                var progress = session.GetProperty("progress");
                meter.Visibility = ShowIf(progress.ValueKind == JsonValueKind.Number);
                if (progress.ValueKind == JsonValueKind.Number) meter.Value = progress.GetDouble();
                canExtend = Flag(session, "can_extend");
                extend.Visibility = ShowIf(Flag(session, "timer"));
                toggleDisplay.Content = displayOn ? "Allow screen sleep" : "Keep screen on";
                liveDetails.Text = $"Started {Text(session, "started")}\n{Text(session, "guard")}";
                if (Text(session, "process") is { Length: > 0 } process) liveDetails.Text += $"\nStop on exit · {process}";
            }
            else
            {
                Title = "Rusty Awake Preview";
                var proposal = result.GetProperty("preview");
                if (proposal.ValueKind == JsonValueKind.Object && draft == Draft())
                {
                    preview.Text = Text(proposal, "caption");
                    var deadline = proposal.GetProperty("deadline");
                    expected = deadline.ValueKind == JsonValueKind.Number ? deadline.GetInt64() : null;
                    string issue = Text(proposal, "warning");
                    if (issue.Length == 0) ready = draft;
                    else problem = issue;
                }
                else Invalidate();
            }
            warning.Message = problem;
            warning.IsOpen = problem.Length != 0;
            recentWarning.Message = guideWarning.Message = Text(result, "problem");
            recentWarning.IsOpen = guideWarning.IsOpen = recentWarning.Message.Length > 0;
        }

        void EnableCommands()
        {
            start.IsEnabled = !sending && !active && ready != null;
            stop.IsEnabled = recentStop.IsEnabled = guideStop.IsEnabled = toggleDisplay.IsEnabled = !sending && active;
            extend.IsEnabled = !sending && active && canExtend;
            setup.IsEnabled = !sending;
        }
        async Task Send(string op, bool closing = false)
        {
            if (hostClosing || !closing && (hostCheckingClose || hostDialog) || sending) return;
            bool view = op == "view";
            long? reviewedDeadline = expected;
            if (view && gate.CurrentCount == 0) return;
            if (!view)
            {
                if (op == "start" && (active || ready != Draft())) return;
                if (op != "start" && !active) return;
                sending = true;
                EnableCommands();
            }
            await gate.WaitAsync();
            try
            {
                if (hostClosing) return;
                var draft = Draft();
                if (op == "start" && draft.mode == "manual")
                {
                    var details = $"{Mode(draft.screen)} · {guard.SelectedItem}" +
                        (selected.HasValue ? $"\n{watchApp.Text}" : "");
                    if (!await ConfirmAsync("Run without a timer?", $"{details}\n\nThis request can run indefinitely until you stop, close Awake or a selected condition is met.", "Start session"))
                        return;
                }
                object command = op switch
                {
                    "view" => new { op, draft },
                    "start" when ready == draft && expected == reviewedDeadline => new
                        { op, draft, deadline = reviewedDeadline, confirmed_no_timer = draft.mode == "manual" },
                    "screen" => new { op, enabled = !displayOn },
                    "extend" or "stop" => new { op },
                    _ => throw new InvalidOperationException("Review the stop conditions before starting.")
                };
                var result = await CallAsync(command);
                if (!hostClosing) Render(result, draft);
                if (clock is { IsRunning: false }) clock.Start();
            }
            catch (PreviewException error)
            {
                ready = null;
                if (view || error.Disconnected)
                {
                    clock?.Stop();
                    recentWarning.Message = guideWarning.Message = warning.Message = "Power monitor unavailable. Refresh to check the session.";
                    recentWarning.IsOpen = guideWarning.IsOpen = warning.IsOpen = true;
                }
                throw;
            }
            finally
            {
                gate.Release();
                if (!view) sending = false;
                EnableCommands();
            }
        }
        Task View() => Send("view");
        foreach (var notice in new[] { warning, recentWarning, guideWarning })
            notice.ActionButton = ActionButton("Refresh", View);
        start.Click += async (_, _) => await GuardAsync(() => Send("start"));
        stop.Click += async (_, _) => await GuardAsync(() => Send("stop"));
        recentStop.Click += async (_, _) => await GuardAsync(() => Send("stop"));
        guideStop.Click += async (_, _) => await GuardAsync(() => Send("stop"));
        extend.Click += async (_, _) => await GuardAsync(() => Send("extend"));
        toggleDisplay.Click += async (_, _) => await GuardAsync(() => Send("screen"));
        AddPage("Session", "\uE7E8", sessionPage, View, Actions(power, start, stop));
        AddPage("Recent", "\uE81C", new ScrollViewer { Content = history }, View, Actions(recentPower, recentStop));
        AddPage("Guide", "\uE946", new ScrollViewer { Content = guide }, View, Actions(guidePower, guideStop));
        AddAccelerator(VirtualKey.F5, VirtualKeyModifiers.None, async () => await GuardAsync(View));
        AddAccelerator(VirtualKey.F, VirtualKeyModifiers.Control, async () =>
        {
            if (hostIndex == 0 && !active && !sending) await GuardAsync(Pick);
        });
        AddAccelerator(VirtualKey.Enter, VirtualKeyModifiers.Control, async () =>
        {
            if (sessionPage.Visibility == Visibility.Visible && start.IsEnabled) await GuardAsync(() => Send("start"));
        });
        AddAccelerator((VirtualKey)0xBE, VirtualKeyModifiers.Control, async () => await GuardAsync(() => Send("stop")));
        AddAccelerator(VirtualKey.E, VirtualKeyModifiers.Control, async () =>
        {
            if (active && canExtend) await GuardAsync(() => Send("extend"));
        });
        clock = DispatcherQueue.CreateTimer();
        clock.Interval = TimeSpan.FromSeconds(1);
        clock.Tick += async (_, _) => await GuardAsync(View);
        CanClosePreviewAsync = async () =>
        {
            if (sending) return false;
            await gate.WaitAsync();
            gate.Release();
            if (!active) return true;
            if (!await ConfirmAsync("End this session?", "Closing Awake releases the idle-sleep request. It does not force your PC to sleep.", "Stop and close"))
                return false;
            await Send("stop", true);
            return !active;
        };
    }

    partial void OnPreviewClosed() => clock?.Stop();
}
