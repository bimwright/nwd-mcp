using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Presentation.Status;
using Bimwright.Nwd.Shared.Views;
using Bimwright.Nwd.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

/// <summary>The real Status window over the real settings file; only the Navisworks side is a stand-in.</summary>
internal static class StatusVisualTests
{
    private const string Corrupt = "{ invalid JSON";

    internal static void Run()
    {
        WithWindow("{\"unrelated\":42}", (path, runtime, window) =>
        {
            Equal("Ready", Text(window, "_stateText"), "State");
            Equal("None since Navisworks started", Text(window, "_lastCall"), "Last call");
            Equal("Target: navis-2025-4242", Text(window, "_target"), "Target");
            Equal("Transport: TCP   |   Port: 50123", Text(window, "_transport"), "Transport");
            Equal("On/Off", Text(window, "_sendCode") + "/" + Text(window, "_readOnly"), "send_code and read-only lock");
            Equal(path, Text(window, "_configPath"), "Config file");
            Click(window, "_history");
            Click(window, "_reports");
            Equal("ShowHistory,ShowReports", string.Join(",", runtime.Calls), "History and Reports buttons");
            var shown = Shown(window);
            Check(shown.Contains("Call log files\nOff by default. An MCP client turns them on with --enable-call-log"),
                "Status must say how call logs are turned on.");
            Check(shown.Contains("Lets the agent run C# in this Navisworks. On by default."), "Status must say that send_code is on by default.");
            Check(!shown.Contains("Record tool calls"), "The Record switch had no effect with a current gateway and must stay out.");

            var idle = Field<ComboBox>(window, "_idle");
            Equal("10,20,30,60", string.Join(",", idle.Items.Cast<int>()), "Toast duration choices");
            File.WriteAllText(path, Corrupt);
            idle.SelectedItem = 30;
            Equal("This could not be saved. The previous setting is still in use.", Error(window, "_idle"), "Failed duration save");
            Check(runtime.IdleSeconds == 20 && (int)idle.SelectedItem == 20, "A failed save must keep the active duration and show it.");
            Equal(Corrupt, File.ReadAllText(path), "File after a failed save");

            File.WriteAllText(path, "{\"unrelated\":42}");
            idle.SelectedItem = 30;
            Check(runtime.IdleSeconds == 30 && PluginSettings.LoadToastIdleSeconds() == 30, "The duration must be saved and applied at once.");
            Equal("", Error(window, "_idle"), "Error after a successful save");
            Equal(42, JObject.Parse(File.ReadAllText(path)).Value<int>("unrelated"), "Another preference");
        });
        Console.WriteLine("PASS: Status shows the connection, opens History and Reports, and saves the toast duration at once or says why not");
    }

    // FC-TST-04
    internal static void RunPause()
    {
        WithWindow("{\"unrelated\":true}", (path, runtime, window) =>
        {
            var enabled = Field<CheckBox>(window, "_toastsOn");
            var paused = Field<CheckBox>(window, "_paused");
            var branding = Field<CheckBox>(window, "_branding");
            Check(paused.IsEnabled && paused.IsChecked == false && !ToastSnooze.IsActive(), "Pause for today must start enabled and unchecked.");

            paused.IsChecked = true;
            var saved = JObject.Parse(File.ReadAllText(path));
            Check(ToastSnooze.IsActive() && !string.IsNullOrWhiteSpace(saved.Value<string>("toastSnoozedDate")) && saved.Value<bool>("unrelated"),
                "Pause for today must save at once and keep the other preferences.");
            paused.IsChecked = false;
            Check(!ToastSnooze.IsActive() && JObject.Parse(File.ReadAllText(path))["toastSnoozedDate"] == null,
                "Unchecking Pause for today must remove toastSnoozedDate at once.");

            // The card pauses on its own thread; the window follows at once, not with its next refresh.
            Field<DispatcherTimer>(window, "_refresh").Stop();
            var card = new Thread(() => ToastSnooze.PauseForToday());
            card.Start();
            card.Join();
            Check(PumpUntil(() => paused.IsChecked == true), "An open Status window must follow a pause made on the card.");

            enabled.IsChecked = false;
            Check(!paused.IsEnabled && !branding.IsEnabled, "Turning toasts off must disable Pause for today and branding.");
            Check(Field<ComboBox>(window, "_theme").IsEnabled, "Appearance also serves Reports, so it stays available.");
            enabled.IsChecked = true;
            Check(paused.IsEnabled && paused.IsChecked == false && !ToastSnooze.IsActive(),
                "Turning toasts back on must end the pause and re-enable the switch.");
            branding.IsChecked = true;
            Check(runtime.State.ShowBranding && PluginSettings.LoadShowBranding(), "Branding must apply and save at once.");

            File.WriteAllText(path, Corrupt);
            paused.IsChecked = true;
            Check(Error(window, "_paused").StartsWith("This could not be saved") && paused.IsChecked == false && File.ReadAllText(path) == Corrupt,
                "A failed save must show the error, keep the switch off and leave the file alone.");
            enabled.IsChecked = false;
            Check(!runtime.State.ToastsOn && Error(window, "_toastsOn").StartsWith("Preference could not be saved; this session"),
                "Toasts must turn off for this session and say that this was not saved.");
        });
        Console.WriteLine("PASS: Status Pause for today saves at once, follows the card and ends when toasts turn on");
    }

    /// <summary>
    /// Q11-Toast: Appearance (Light/Dark) saves at once and previews live; Glass opacity runs 50-100 % in 2 % steps from
    /// 80 %, previews while the slider moves and saves on release. A legacy "auto" reads as Light, other preferences
    /// stay, and a failed save shows the error without touching the file.
    /// </summary>
    internal static void RunAppearance()
    {
        WithWindow("{\"unrelated\":7,\"toastTheme\":\"auto\"}", (path, runtime, window) =>
        {
            var theme = Field<ComboBox>(window, "_theme");
            var opacity = Field<Slider>(window, "_opacity");
            Check(theme.SelectedIndex == 0 && opacity.Value == 80 && Text(window, "_opacityValue") == "80%" && opacity.Minimum == 50
                && opacity.Maximum == 100 && opacity.TickFrequency == 2 && opacity.IsSnapToTickEnabled && Error(window, "_theme") == "",
                "A legacy auto theme must read as Light, and Glass opacity must start at 80 % on a 50-100 % slider in 2 % steps.");

            theme.SelectedIndex = 1;
            var saved = JObject.Parse(File.ReadAllText(path));
            Check(saved.Value<string>("toastTheme") == "dark" && saved.Value<int>("unrelated") == 7 && runtime.State.Theme == "dark",
                "Dark must save at once, preview live and keep the other preferences.");

            opacity.Value = 90;
            runtime.State = runtime.State with { Opacity = 70 };
            window.Refresh();                                                // the timer must not move the slider during a drag
            Check(opacity.Value == 90 && runtime.Previews.SequenceEqual(new[] { 90 }) && Text(window, "_opacityValue") == "90%"
                && JObject.Parse(File.ReadAllText(path))["toastOpacity"] == null, "Moving the opacity slider must preview live without saving.");
            opacity.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Check(PluginSettings.LoadToastOpacity() == 90 && JObject.Parse(File.ReadAllText(path)).Value<int>("unrelated") == 7,
                "Releasing the opacity thumb must save the value and keep the other preferences.");

            opacity.Value = 75;                                              // between steps: the 2 % step wins
            Check(runtime.Previews.Last() == 76 && Text(window, "_opacityValue") == "76%", "The preview and the label must be on the 2 % step.");
            opacity.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent });
            Check(PluginSettings.LoadToastOpacity() == 76, "A click on the opacity track must save the value, on the 2 % step, on release.");

            File.WriteAllText(path, Corrupt);
            theme.SelectedIndex = 0;
            Check(Error(window, "_theme").StartsWith("Preference could not be saved") && File.ReadAllText(path) == Corrupt,
                "A failed theme save must show the error and leave the file alone.");
            File.WriteAllText(path, "{\"unrelated\":7}");
            theme.SelectedIndex = 1;
            Equal("", Error(window, "_theme"), "Error after a later successful save");

            opacity.Value = 82;
            opacity.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Right)
                { RoutedEvent = UIElement.KeyUpEvent });
            Equal(82, PluginSettings.LoadToastOpacity(), "Opacity saved by releasing an arrow key");
            opacity.Value = 84;
            window.Close();
            Equal(84, PluginSettings.LoadToastOpacity(), "Opacity saved by closing the window");
        });
        Console.WriteLine("PASS: Status Appearance saves Light/Dark at once; Glass opacity previews live, snaps to 2 % and saves on release");
    }

    /// <summary>The ribbon, the card or a client changes something while the window is open.</summary>
    internal static void RunSync()
    {
        WithWindow("{}", (path, runtime, window) =>
        {
            runtime.State = runtime.State with
            {
                ListenerRunning = false, Port = 0, ToastsOn = false, ToastsSetByEnvironment = true, ShowBranding = true, Theme = "dark",
                Opacity = 60, Position = new ToastPositionOptions(true, true, false, 3, 4),
            };
            runtime.ApplyIdleSeconds(60);
            Check(PumpUntil(() => Field<CheckBox>(window, "_toastsOn").IsChecked == false), "An open window must follow the ribbon.");
            Equal("Listener stopped", Text(window, "_stateText"), "State");
            Check(Field<CheckBox>(window, "_branding").IsChecked == true && Field<ComboBox>(window, "_theme").SelectedIndex == 1
                && Field<Slider>(window, "_opacity").Value == 60 && (int)Field<ComboBox>(window, "_idle").SelectedItem == 60
                && Field<ComboBox>(window, "_horizontal").SelectedIndex == 1 && Field<ComboBox>(window, "_vertical").SelectedIndex == 1
                && Field<CheckBox>(window, "_drag").IsChecked == false, "Every setting must show the value in use.");
            Check(Field<TextBlock>(window, "_toastEnvironment").Visibility == Visibility.Visible,
                "A toast switch set by the environment must be explained.");
            Equal("", string.Join(",", runtime.Calls), "Settings written back by showing them");
            Equal("{}", File.ReadAllText(path), "File after showing changes");
        });
        Console.WriteLine("PASS: Status follows changes made elsewhere and writes none of them back");
    }

    internal static void RunInput()
    {
        WithWindow("{}", (path, runtime, window) =>
        {
            var reset = Field<Button>(window, "_resetPosition");
            Check(!reset.IsEnabled, "Reset needs a dragged card.");
            Field<ComboBox>(window, "_horizontal").SelectedIndex = 1;
            Field<ComboBox>(window, "_vertical").SelectedIndex = 1;
            Check(PluginSettings.LoadToastPosition() is { Right: true, Bottom: true }, "A corner must save at once.");

            // The card is dragged while the window is open: the next choice starts from that place.
            runtime.State = runtime.State with { Position = runtime.State.Position.WithOffset(7, 9) };
            Field<CheckBox>(window, "_drag").IsChecked = false;
            Check(PluginSettings.LoadToastPosition() is { DragEnabled: false, OffsetX: 7, OffsetY: 9 }, "Turning dragging off must keep the place.");
            window.OnCardMoved(saved: false);
            Check(reset.IsEnabled && Error(window, "_drag").StartsWith("Preference could not be saved"), "A drop that was not saved must say so.");
            window.OnCardMoved(saved: true);
            Equal("", Error(window, "_drag"), "Error after a saved drop");
            Click(window, "_resetPosition");
            Check(!PluginSettings.LoadToastPosition().HasOffset && !reset.IsEnabled, "Reset must clear the dragged place.");

            window.ShowToastTab();
            window.UpdateLayout();
            Check(Field<TabItem>(window, "_toast").IsSelected, "The gear of the card must open the Toast tab.");
            var idle = Field<ComboBox>(window, "_idle");
            Check(PumpUntil(() => idle.IsLoaded), "The Toast tab did not load.");
            var scrolled = 0;
            window.AddHandler(UIElement.MouseWheelEvent, new MouseWheelEventHandler((_, _) => scrolled++), handledEventsToo: true);
            idle.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            Check(scrolled > 0 && runtime.IdleSeconds == 20, "The wheel over a closed drop-down must scroll the page, not change the setting.");

            var closed = false;
            window.Closed += (_, _) => closed = true;
            void Escape() => idle.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape)
                { RoutedEvent = UIElement.KeyDownEvent });
            idle.IsDropDownOpen = true;
            Check(idle.IsDropDownOpen, "The drop-down did not open.");
            Escape();
            Check(!idle.IsDropDownOpen && !closed, "Escape must close the open drop-down first.");
            Escape();
            Check(closed, "Escape must then close the window, without a question.");
            Check(!Field<DispatcherTimer>(window, "_refresh").IsEnabled, "A closed window must stop its timer.");
            var pauseHandlers = (Delegate)typeof(ToastSnooze).GetField("Changed", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Check(pauseHandlers?.GetInvocationList().Any(handler => handler.Target == window) != true, "A closed window must not listen for a pause.");
        });
        Console.WriteLine("PASS: Status position, wheel, gear and Escape");
    }

    /// <summary>A setting that applies but cannot be saved says so on its own row; saving works again clears it.</summary>
    internal static void RunErrors()
    {
        const string failed = "Preference could not be saved; this session is still using the new state.";
        WithWindow("{}", (path, runtime, window) =>
        {
            var rows = new[] { "_toastsOn", "_paused", "_branding", "_theme", "_opacity", "_horizontal", "_vertical", "_drag", "_resetPosition", "_idle" };
            string Failing() => string.Join(",", rows.Where(row => Error(window, row) != ""));
            void Fails(string row, Action choose)
            {
                File.WriteAllText(path, Corrupt);
                choose();
                Equal(row, Failing(), "Rows with an error");
                Equal(failed, Error(window, row), row);
                Equal(Corrupt, File.ReadAllText(path), "File after a failed save");
                File.WriteAllText(path, "{}");
            }

            var branding = Field<CheckBox>(window, "_branding");
            Fails("_branding", () => branding.IsChecked = true);
            Check(runtime.State.ShowBranding && branding.IsChecked == true, "Branding applies to this session.");
            branding.IsChecked = false;
            var opacity = Field<Slider>(window, "_opacity");
            void Release(int percent)
            {
                opacity.Value = percent;
                opacity.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            }
            Fails("_opacity", () => Release(60));
            Release(62);

            // The four position rows save one value: a later success on any of them settles the error.
            Fails("_horizontal", () => Field<ComboBox>(window, "_horizontal").SelectedIndex = 1);
            Field<ComboBox>(window, "_vertical").SelectedIndex = 1;
            Check(Failing() == "" && PluginSettings.LoadToastPosition() is { Right: true, Bottom: true }, "Both corners are saved now, so no error may stay.");
            Fails("_drag", () => Field<CheckBox>(window, "_drag").IsChecked = false);
            window.OnCardMoved(saved: true);
            Equal("", Failing(), "Rows with an error after a saved drop");
            runtime.State = runtime.State with { Position = runtime.State.Position.WithOffset(7, 9) };
            Fails("_resetPosition", () => Click(window, "_resetPosition"));
            Field<CheckBox>(window, "_drag").IsChecked = true;
            Equal("", Failing(), "Rows with an error at the end");
        });
        Console.WriteLine("PASS: Status shows a failed save on its own row until the value is saved");
    }

    private static void WithWindow(string settings, Action<string, TestStatusRuntime, StatusWindow> body)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        var path = Path.Combine(directory, "settings.json");
        PluginSettings.FilePathOverride = path;
        StatusWindow window = null;
        try
        {
            File.WriteAllText(path, settings);
            var runtime = new TestStatusRuntime();
            window = new StatusWindow(runtime)
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false,
            };
            window.Show();
            body(path, runtime, window);
        }
        finally
        {
            window?.Close();
            PluginSettings.FilePathOverride = previousPath;
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Saves like the plug-in does; an unreadable settings file makes a save fail.</summary>
    private sealed class TestStatusRuntime : IStatusRuntime
    {
        private readonly McpToastHost _host = new McpToastHost();
        private readonly McpToastNotifier _notifier;

        public TestStatusRuntime() => _notifier = new McpToastNotifier(_host, () => true);

        public readonly List<string> Calls = new List<string>();
        public readonly List<int> Previews = new List<int>();

        public StatusSnapshot State = new StatusSnapshot("navis-2025-4242", true, null, 50123, true, false, PluginSettings.FilePath, true, false,
            false, false, PluginSettings.LoadToastTheme(), PluginSettings.LoadToastOpacity(), PluginSettings.LoadToastPosition(), 20);

        public StatusSnapshot Read() => State with { Paused = ToastSnooze.IsActive(), IdleSeconds = _notifier.IdleSeconds };
        public int IdleSeconds => _notifier.IdleSeconds;
        public void ApplyIdleSeconds(int seconds) => _host.SetIdleSeconds(seconds);
        public void ShowHistory() => Calls.Add(nameof(ShowHistory));
        public void ShowReports() => Calls.Add(nameof(ShowReports));

        public bool SetToastsOn(bool on)
        {
            Calls.Add(nameof(SetToastsOn));
            State = State with { ToastsOn = on };
            var saved = PluginSettings.SaveEnableToast(on);
            return (!on || ToastSnooze.ResumeIfPaused()) && saved;
        }

        public bool SetPaused(bool paused)
        {
            Calls.Add(nameof(SetPaused));
            return paused ? ToastSnooze.PauseForToday() : ToastSnooze.Resume();
        }

        public bool SetBranding(bool show)
        {
            Calls.Add(nameof(SetBranding));
            State = State with { ShowBranding = show };
            return PluginSettings.SaveShowBranding(show);
        }

        public bool SetTheme(string theme)
        {
            Calls.Add(nameof(SetTheme));
            State = State with { Theme = theme };
            return PluginSettings.SaveToastTheme(theme);
        }

        public void PreviewOpacity(int percent)
        {
            Calls.Add(nameof(PreviewOpacity));
            Previews.Add(percent);
            State = State with { Opacity = percent };
        }

        public bool SaveOpacity(int percent)
        {
            Calls.Add(nameof(SaveOpacity));
            State = State with { Opacity = percent };
            return PluginSettings.SaveToastOpacity(percent);
        }

        public bool SetPosition(ToastPositionOptions position)
        {
            Calls.Add(nameof(SetPosition));
            State = State with { Position = position };
            return PluginSettings.SaveToastPosition(position);
        }

        public bool SetIdleSeconds(int seconds)
        {
            Calls.Add(nameof(SetIdleSeconds));
            return _notifier.SetIdleSeconds(seconds);
        }
    }

    private static bool PumpUntil(Func<bool> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!done() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            wait.Tick += (_, _) => { wait.Stop(); frame.Continue = false; };
            wait.Start();
            Dispatcher.PushFrame(frame);
        }
        return done();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Equal<T>(T expected, T actual, string what) =>
        Check(EqualityComparer<T>.Default.Equals(expected, actual), what + ": expected '" + expected + "', got '" + actual + "'.");

    /// <summary>The visible error of a setting's row; empty when there is none.</summary>
    private static string Error(StatusWindow window, string field)
    {
        var error = (TextBlock)Field<FrameworkElement>(window, field).Tag;
        return error.Visibility == Visibility.Visible ? error.Text : "";
    }

    private static string Text(StatusWindow window, string field) => Text(Field<TextBlock>(window, field));

    private static string Text(TextBlock text) =>
        text.Inlines.Count > 1 ? string.Concat(text.Inlines.OfType<Run>().Select(run => run.Text)) : text.Text;

    /// <summary>All text in the window, one block per line, on every tab.</summary>
    private static string Shown(DependencyObject root)
    {
        var lines = new List<string>();
        void Walk(DependencyObject item)
        {
            if (item is TextBlock text) lines.Add(Text(text));
            else foreach (var child in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>()) Walk(child);
        }
        Walk(root);
        return string.Join("\n", lines);
    }

    private static void Click(StatusWindow window, string field) =>
        Field<Button>(window, field).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static T Field<T>(StatusWindow window, string name) =>
        (T)typeof(StatusWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
}

namespace Bimwright.Nwd.Shared.Update
{
    // Host boundary stub for McpToastHost.ShowHistory: visual tests never probe GitHub.
    internal static class UpdateNoticeCoordinator
    {
        internal static void TriggerFromUi() { }
    }
}
