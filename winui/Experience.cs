using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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

    private static Grid Beside(FrameworkElement content, FrameworkElement action)
    {
        var row = RustyUi.Cells((content, 1), (action, 1));
        row.ColumnDefinitions[1].Width = GridLength.Auto;
        return row;
    }

    private static TextBlock Note(string body, bool muted = false, bool numeric = false)
    {
        var note = RustyUi.Cell(body, numeric, muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        return note;
    }

    private static string Text(JsonElement value, string key) => value.GetProperty(key).GetString() ?? "";
    private static bool Flag(JsonElement value, string key) => value.GetProperty(key).GetBoolean();
    private static string Mode(bool screen) => screen ? "PC + screen" : "PC only";

    private static Grid SessionColumns(FrameworkElement started, FrameworkElement request,
        FrameworkElement reason, FrameworkElement duration)
    {
        var columns = RustyUi.Cells((started, 1.65), (request, 1.25), (reason, 2.9), (duration, 1));
        columns.ColumnDefinitions[3].MinWidth = 76;
        return columns;
    }

    private static Grid SessionRow(JsonElement row)
    {
        var started = Note(Text(row, "started").Replace(" · ", "\n"));
        var request = Note(Mode(Flag(row, "screen")));
        var reason = Stack(Note(Text(row, "reason")));
        reason.Spacing = 2;
        reason.VerticalAlignment = VerticalAlignment.Center;
        if (Text(row, "process") is { Length: > 0 } process)
            reason.Children.Add(Note($"Watched {process}", muted: true));
        var duration = RustyUi.Cell(Text(row, "elapsed"), numeric: true);
        duration.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var entry = SessionColumns(started, request, reason, duration);
        entry.Margin = new(12, 0, 12, 0);
        return entry;
    }

    private static Grid GuideContent()
    {
        var shortcuts = Stack(Heading("Keyboard"));
        foreach (var (keys, action) in new[]
        {
            ("Ctrl+Enter", "Start on Session"), ("Ctrl+.", "Stop from any page"),
            ("Ctrl+E", "Add 15 minutes to a timer"), ("Ctrl+F", "Find a running app"),
            ("F5", "Refresh"), ("Ctrl+1–3", "Switch pages"), ("Ctrl+B", "Toggle sidebar")
        })
            shortcuts.Children.Add(RustyUi.Cells((Note(keys, muted: true), 1), (Note(action), 2.25)));

        var rules = Card(Stack(Heading("Power requests"),
            Note("PC only prevents automatic idle sleep. PC + screen also asks Windows to keep the display on. Minimize to keep running. Stopping or closing Awake releases the request without forcing sleep."),
            Note("Manual sleep, screen savers, lid actions, policy, critical battery and Modern Standby can still override the request. Awake never changes your power plan or simulates activity.", muted: true),
            Heading("The first stop condition wins"),
            Note("Set a 1–1440 minute timer or choose the next local time, even tomorrow. Skipped times are rejected. Moving the clock back never extends an active request."),
            Note("With No timer selected, a session can run indefinitely. Battery protection stops the session if Windows cannot verify the power information it needs. Percentage limits only apply on battery.")));
        var usingApps = Card(Stack(Heading("App exit"),
            Note("Choose the exact name and PID in this Windows session. Protected processes may be unavailable."),
            Note("Closing a window may leave the process running. A restart counts as an exit. Choose the new instance to watch it again.", muted: true)));
        return RustyUi.Pair(rules, Stack(Card(shortcuts), usingApps), 686, 1.12);
    }

    private async Task<JsonElement?> ChooseAppAsync(JsonElement? prior)
    {
        if (hostClosing || hostDialog || hostCheckingClose) return null;
        hostDialog = true;
        try
        {
            var find = new TextBox { PlaceholderText = "Find executable name or PID · Ctrl+F" };
            AutomationProperties.SetName(find, "Find executable name or PID");
            var list = new ListView
            {
                ItemTemplate = (DataTemplate)new ProcessRows()["ProcessRow"],
                ItemContainerStyle = StyleFor("ResultItem")
            };
            AutomationProperties.SetName(list, "Running apps in this Windows session");
            var columns = RustyUi.Cells((Caption("Executable"), 3), (RustyUi.Cell("PID", numeric: true, muted: true), 1));
            columns.Margin = new(12, 0, 14, 0);
            var status = Note("Checking available processes…", muted: true);
            var chooser = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme, Title = "Stop when an app exits", PrimaryButtonText = "Use app",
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
                list.SelectedIndex = -1;
                list.ItemsSource = matches.Select(item => new ProcessLine(Text(item, "name"), item.GetProperty("pid").ToString())).ToArray();
                columns.Visibility = list.Visibility = ShowIf(matches.Length > 0);
                if (prior is { } chosen)
                {
                    int index = Array.FindIndex(matches, item =>
                        item.GetProperty("pid").GetUInt32() == chosen.GetProperty("pid").GetUInt32()
                        && item.GetProperty("created").GetUInt64() == chosen.GetProperty("created").GetUInt64()
                        && Text(item, "name") == Text(chosen, "name"));
                    list.SelectedIndex = index;
                    if (index >= 0) list.ScrollIntoView(list.SelectedItem);
                }
                status.Text = matches.Length switch
                {
                    0 when available.Length == 0 => "No processes available. Refresh to check again.",
                    0 => "No matches. Clear the filter or refresh the process list.",
                    _ => $"{matches.Length} of {available.Length} available"
                };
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
            var results = Stack(status, columns, list);
            results.Spacing = 6;
            list.MaxHeight = Math.Clamp(Root.ActualHeight - 385, 112, 310);
            results.MinHeight = 110;
            chooser.Content = Stack(Note("Select a process from this Windows session. Closing its window may leave it running. A restart counts as an exit."),
                Beside(find, refresh), results);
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
        var readings = new List<(TextBlock Source, ProgressBar Battery)>();
        Panel Commands(params UIElement[] actions)
        {
            var source = RustyUi.Cell("Checking power…");
            var battery = new ProgressBar { Maximum = 100, Visibility = Visibility.Collapsed };
            AutomationProperties.SetName(battery, "Battery charge");
            readings.Add((source, battery));
            var power = Stack(source, battery);
            power.Spacing = 2;
            power.Margin = new(0, 4, 6, 0);
            return RustyUi.Toolbar([power, .. actions]);
        }
        Task ToSession() { GoTo(0); return Task.CompletedTask; }
        var idleStatus = Note("No active request. Windows sleep settings apply until you start.");
        var viewRecent = ActionButton("Recent sessions", () => { GoTo(1); return Task.CompletedTask; });
        viewRecent.Visibility = Visibility.Collapsed;
        var warning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var screen = new ToggleSwitch { OffContent = "PC only", OnContent = "PC + screen" };
        AutomationProperties.SetName(screen, "Keep the display on as well as the PC");
        var screenHelp = Note("", muted: true);
        var mode = new ComboBox { Header = "Duration", MinWidth = 0, ItemsSource = new[] { "Timer", "Until time", "No timer" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var minutes = new TextBox { Header = "Minutes · 1–1440", Text = "60", MaxLength = 12 };
        var presets = RustyUi.Toolbar();
        presets.VerticalAlignment = VerticalAlignment.Bottom;
        var lengths = new List<(ToggleButton Button, string Value)>();
        foreach (var (value, label) in new[] { (15, "15m"), (30, "30m"), (60, "1h"), (120, "2h"), (240, "4h") })
        {
            var preset = new ToggleButton { Content = label, Padding = new Thickness(9, 5, 9, 5) };
            AutomationProperties.SetName(preset, $"Set timer to {value} minutes");
            preset.Click += (_, _) =>
            {
                minutes.Text = value.ToString();
                preset.IsChecked = true;
            };
            lengths.Add((preset, value.ToString()));
            presets.Children.Add(preset);
        }
        var timerFields = RustyUi.Pair(minutes, presets, 394, .59);
        var nextHour = DateTimeOffset.UtcNow.AddHours(1).ToLocalTime();
        var until = new TimePicker
        {
            Header = "Next local time", ClockIdentifier = "24HourClock", MinWidth = 0,
            Time = new TimeSpan(nextHour.Hour, nextHour.Minute, 0), Visibility = Visibility.Collapsed
        };
        var preview = Note("");
        var schedule = RustyUi.Inset(preview);
        var guard = new ComboBox
        {
            Header = "Battery protection", HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0,
            ItemsSource = new[] { "Stop at 20% on battery", "Stop at 10% on battery", "Stop at 30% on battery",
                "Stop at 50% on battery", "Stop if unplugged", "No battery rule" }, SelectedIndex = 0
        };
        var guardHelp = Note("", muted: true);
        var watchApp = Note("Optionally stop when one specific process exits.");
        var clear = new Button { Content = "Clear", Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(clear, "Clear app exit condition");
        JsonElement? selected = null;
        var start = new Button { Content = "Start session", IsEnabled = false, Style = StyleFor("AccentButtonStyle") };
        var stop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var recentStop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var guideStop = new Button { Content = "Stop now", Visibility = Visibility.Collapsed, Style = StyleFor("AccentButtonStyle") };
        var guideLive = Note("Checking the session…");
        var guideWarning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var recentWarning = new InfoBar { IsClosable = false, Severity = InfoBarSeverity.Warning };
        var extend = new Button { Content = "Add 15 min" };
        ToolTipService.SetToolTip(start, "Start on the Session page (Ctrl+Enter)");
        ToolTipService.SetToolTip(extend, "Add 15 minutes, up to 24 hours (Ctrl+E)");
        foreach (var action in new[] { stop, recentStop, guideStop })
            ToolTipService.SetToolTip(action, "End the active session (Ctrl+.)");
        var toggleDisplay = new Button();
        var liveMode = RustyUi.Cell("", muted: true);
        var modeBadge = RustyUi.Inset(liveMode);
        modeBadge.Padding = new(9, 3, 9, 3);
        var digits = RustyUi.Cell("", numeric: true);
        digits.FontSize = 36;
        digits.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        digits.TextAlignment = TextAlignment.Center;
        var span = Note("");
        span.TextAlignment = TextAlignment.Center;
        var meter = new ProgressBar { Maximum = 100 };
        AutomationProperties.SetName(meter, "Session progress");
        var started = Note("", numeric: true);
        var batteryRule = Note("");
        var exitRule = Note("");
        batteryRule.TextAlignment = exitRule.TextAlignment = TextAlignment.Right;
        Grid Detail(string label, TextBlock value) => RustyUi.Cells((Note(label, muted: true), 1), (value, 2.3));
        var countdown = Card(Stack(Beside(Heading("Request active"), modeBadge), digits, meter, span,
            RustyUi.Toolbar(extend, toggleDisplay)));
        var conditions = Card(Stack(Heading("Session details"), Detail("Started", started),
            Detail("Battery", batteryRule), Detail("App exit", exitRule),
            Note("The first stop condition ends this request. You can also stop it from any page with Ctrl+.", muted: true)));
        var live = Stack(RustyUi.Pair(countdown, conditions, 658, 1.1),
            Note("Minimize to keep running. Stopping or closing Awake releases the request without putting your PC to sleep.", muted: true));
        live.Visibility = Visibility.Collapsed;
        var sessions = Stack();
        var previous = Card(sessions);
        previous.Visibility = Visibility.Collapsed;
        var empty = RustyUi.Empty("\uE81C", "No completed sessions",
            "Start a session to see how long it ran and what stopped it.");
        empty.Visibility = Visibility.Collapsed;
        var recentSummary = Note("The last 20 completed sessions, only in this window.");
        var history = Stack(recentWarning, Beside(recentSummary, ActionButton("Go to Session", ToSession)), empty, previous);
        var guide = Stack(guideWarning, guideLive,
            GuideContent(), ActionButton("Back to Session", ToSession));
        var gate = new SemaphoreSlim(1, 1);
        bool active = false, sending = false, canExtend = false, displayOn = false;
        string historyKey = "";
        long? expected = null;
        AwakeDraft? ready = null;
        string GuardValue() => guards[Math.Max(0, guard.SelectedIndex)];
        AwakeDraft Draft() => new(screen.IsOn, modes[Math.Max(0, mode.SelectedIndex)], minutes.Text,
            until.Time.ToString(@"hh\:mm"), GuardValue(), selected);
        void Invalidate()
        {
            ready = null;
            start.IsEnabled = false;
            screenHelp.Text = screen.IsOn ? "Prevent idle sleep and keep the display on. This uses more power."
                : "Prevent idle sleep but let the display turn off normally.";
            guardHelp.Text = GuardValue() switch
            {
                "off" => "Awake won’t stop for low battery or a disconnected charger. Windows safety limits still apply.",
                "plugged" => "The charger must stay connected. A missing or unknown power source stops the session.",
                _ => "The cutoff applies only on battery. Missing power information can block or end a session."
            };
            foreach (var (button, value) in lengths) button.IsChecked = minutes.Text.Trim() == value;
            timerFields.Visibility = ShowIf(mode.SelectedIndex == 0);
            until.Visibility = ShowIf(mode.SelectedIndex == 1);
            preview.Text = "Checking your schedule…";
            schedule.Visibility = Visibility.Visible;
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
        Invalidate();
        var controls = RustyUi.Pair(
            Card(Stack(Beside(Heading("Keep awake"), screen), screenHelp, mode, timerFields, until, schedule)),
            Card(Stack(Heading("Stop conditions"), guard, guardHelp,
                Heading("App exit"), watchApp, RustyUi.Toolbar(choose, clear))), 664, 1.1);
        var setup = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Stack(RustyUi.Inset(Beside(idleStatus, viewRecent)), controls,
                Note("The first stop condition wins. Awake never changes your power plan or simulates activity. Manual sleep, locking, lid actions and Windows policies still apply.", muted: true))
        };
        var sessionPage = new ScrollViewer { Content = Stack(warning, setup, live) };

        void History(JsonElement rows)
        {
            string key = rows.GetRawText();
            if (key == historyKey) return;
            historyKey = key;
            sessions.Children.Clear();
            bool any = rows.GetArrayLength() > 0;
            previous.Visibility = viewRecent.Visibility = ShowIf(any);
            empty.Visibility = ShowIf(!any);
            if (!any)
            {
                idleStatus.Text = "No active request. Windows sleep settings apply until you start.";
                return;
            }
            sessions.Children.Add(RustyUi.Inset(SessionColumns(Caption("Started"), Caption("Request"),
                Caption("Stop reason"), RustyUi.Cell("Elapsed", numeric: true, muted: true))));
            foreach (var row in rows.EnumerateArray()) sessions.Children.Add(SessionRow(row));
            idleStatus.Text = $"Last session · {Text(rows[0], "elapsed")} · {Text(rows[0], "reason")}";
        }

        void Render(JsonElement result, AwakeDraft draft)
        {
            var charge = result.GetProperty("percent");
            bool hasBattery = charge.ValueKind == JsonValueKind.Number;
            string source = Text(result, "source") + (hasBattery ? $" · {charge}%" : "");
            foreach (var (power, battery) in readings)
            {
                power.Text = source;
                battery.Visibility = ShowIf(hasBattery);
                if (hasBattery) battery.Value = charge.GetInt32();
            }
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
                liveMode.Text = Mode(displayOn);
                digits.Text = Text(session, "clock");
                Title = $"{digits.Text} · {Mode(displayOn)} — Rusty Awake";
                span.Text = Text(session, "caption");
                var progress = session.GetProperty("progress");
                AutomationProperties.SetName(digits, $"{(progress.ValueKind == JsonValueKind.Number ? "Remaining" : "Elapsed")}: {digits.Text}");
                meter.Visibility = ShowIf(progress.ValueKind == JsonValueKind.Number);
                if (progress.ValueKind == JsonValueKind.Number) meter.Value = progress.GetDouble();
                canExtend = Flag(session, "can_extend");
                extend.Visibility = ShowIf(Flag(session, "timer"));
                toggleDisplay.Content = displayOn ? "Allow screen sleep" : "Keep screen on";
                started.Text = Text(session, "started");
                batteryRule.Text = Text(session, "guard");
                exitRule.Text = Text(session, "process") is { Length: > 0 } process ? process : "Not watching an app";
            }
            else
            {
                Title = "Rusty Awake";
                var proposal = result.GetProperty("preview");
                if (proposal.ValueKind == JsonValueKind.Object && draft == Draft())
                {
                    preview.Text = Text(proposal, "caption");
                    schedule.Visibility = ShowIf(preview.Text.Length != 0);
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
        AddPage("Session", "\uE7E8", sessionPage, View, Commands(start, stop));
        AddPage("Recent", "\uE81C", new ScrollViewer { Content = history }, View, Commands(recentStop));
        AddPage("Guide", "\uE946", new ScrollViewer { Content = guide }, View, Commands(guideStop));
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
