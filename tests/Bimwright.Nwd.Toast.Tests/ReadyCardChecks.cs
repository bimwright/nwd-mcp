using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Views.Toast;

/// <summary>
/// The "nwd-mcp is ready" status card: its text fits, and the real notifier and host show it once in the first session
/// of the day, only when it is wanted and never in the way of the agent's cards.
/// </summary>
internal static class ReadyCardChecks
{
    private const string App = "Navisworks 2027";
    private static readonly string Ready = L.T("toast.connected.summary");

    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-ready-card-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        PluginSettings.FilePathOverride = Path.Combine(directory, "settings.json"); // never the user's own settings
        try
        {
            CheckTextFits();
            CheckFirstUsableSessionOfTheDay(Path.Combine(directory, "first"));
            CheckSilentSessionStaysSilent(Path.Combine(directory, "off"), paused: false);
            CheckSilentSessionStaysSilent(Path.Combine(directory, "paused"), paused: true);
            CheckAgentCardsComeFirst(Path.Combine(directory, "agent"));
        }
        finally
        {
            PluginSettings.FilePathOverride = previousPath;
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    private static void CheckTextFits()
    {
        var activity = new ActivityAggregator(() => 30);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
            cursorPosition: () => new Point(-1000, -1000),
            geometry: () => Tuple.Create(new ToastBounds(100, 100, 1000, 600), new ToastBounds(0, 0, 1200, 800)));
        try
        {
            activity.ShowStatus(Ready, App, 60);
            manager.Render();
            Drain();
            var window = Field<McpToastWindow>(manager, "_window");
            window.UpdateLayout();
            foreach (var (block, expected) in new[] { (Field<TextBlock>(window, "_toolText"), Ready), (Field<TextBlock>(window, "_bodyText"), App) })
            {
                Expect(block.Text == expected, $"the card shows '{block.Text}', not '{expected}'");
                var full = new TextBlock { Text = block.Text, FontFamily = block.FontFamily, FontSize = block.FontSize, FontWeight = block.FontWeight };
                full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Expect(block.IsVisible && block.ActualWidth + .5 >= full.DesiredSize.Width,
                    $"'{block.Text}' is cut off ({block.ActualWidth:0} of {full.DesiredSize.Width:0} DIP)");
            }
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: the ready card shows its whole text");
    }

    private static void CheckFirstUsableSessionOfTheDay(string directory)
    {
        var owner = new Window
        {
            Width = 400, Height = 300, Left = -4000, Top = 100, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            using (var first = new Session(directory))
            {
                first.Host.SetIdleSeconds(60); // the ready card has its own time
                first.Notifier.SetOwnerHandle(new WindowInteropHelper(owner).EnsureHandle()); // created but not visible
                first.Idle();
                Expect(first.Title == null && !first.DayIsTaken, "a hidden Navisworks window must keep the card waiting");
                owner.Show();
                first.Idle(mcpRunning: false);
                Expect(first.Title == null && !first.DayIsTaken, "without MCP there must be no card, and the day stays free");

                first.Idle();
                Expect(first.Title == "nwd-mcp is ready" && first.Body == App, $"the card must say that nwd-mcp is ready in {App}, not '{first.Title}' / '{first.Body}'");
                Expect(first.CloseAfter == TimeSpan.FromSeconds(20), $"the card must close after 20 seconds, not {first.CloseAfter.TotalSeconds}");
                Expect(first.DayIsTaken, "the day must be saved");
                first.Notifier.DismissAll(); Drain();
                first.Idle(times: 3);
                Expect(first.Title == null, "a dismissed card must not come back in the same session");
            }
            using (var second = new Session(directory))
            {
                second.Idle(times: 3);
                Expect(second.Title == null, "a second session on the same day must stay quiet");
            }
        }
        finally { owner.Close(); }
        Console.WriteLine("PASS: the first session of the day shows the ready card for 20 seconds, once MCP runs and the Navisworks window is usable");
    }

    /// <summary>A greeting that was held back must not turn up later, but the next session of the day may show it.</summary>
    private static void CheckSilentSessionStaysSilent(string directory, bool paused)
    {
        var what = paused ? "paused" : "turned off";
        using (var silent = new Session(directory))
        {
            if (paused) Expect(silent.Notifier.PauseForToday(), "the pause must be saved");
            else silent.Enabled = false;
            silent.Idle(times: 3);
            Expect(silent.Title == null && !silent.DayIsTaken, $"with toasts {what} there must be no card, and the day stays free");

            silent.Enabled = true;
            if (paused) silent.Notifier.ResumeFromPause();
            else silent.Notifier.OnToastEnabledChanged(true);
            silent.Idle(times: 3);
            Expect(silent.Title == "Toast notifications enabled", $"turning toasts on again must confirm just that, not '{silent.Title}'");
            silent.Notifier.DismissAll(); Drain();
            silent.Idle(times: 3);
            Expect(silent.Title == null, "turning toasts on during the session must not bring up a late ready card");
        }
        using (var next = new Session(directory))
        {
            next.Idle();
            Expect(next.Title == Ready, $"the next session of the day must show the card after one with toasts {what}");
        }
        Console.WriteLine($"PASS: a session with toasts {what} stays quiet, also after they are back on, and leaves the day to the next one");
    }

    private static void CheckAgentCardsComeFirst(string directory)
    {
        using (var session = new Session(Path.Combine(directory, "connect")))
        {
            session.Idle();
            Expect(session.Title == Ready, "the ready card must be open here");
            session.Notifier.OnClientConnected("port 1"); Drain();
            Expect(session.Title == "Agent connected", $"an agent that connects must replace the ready card, not leave '{session.Title}'");
            session.Idle(times: 3);
            Expect(session.Title == "Agent connected", "the ready card must not come back over the connection card");
        }
        using (var session = new Session(Path.Combine(directory, "result")))
        {
            session.Idle();
            Expect(session.Title == Ready, "the ready card must be open here");
            session.Complete("first_tool");
            for (var wait = 0; wait < 100 && session.Title == Ready; wait++) Pump(10); // right after a paint a result waits for the burst interval
            Expect(session.Title == "First Tool", $"a result must replace the ready card, not leave '{session.Title}'");
        }
        using (var session = new Session(Path.Combine(directory, "busy")))
        {
            session.Complete("first_tool"); Drain();
            session.Idle(times: 3);
            Expect(session.Title == "First Tool", $"the ready card must not cover an activity card with '{session.Title}'");
        }
        Console.WriteLine("PASS: the ready card gives way to a connecting agent and to results, and never covers them");
    }

    /// <summary>One Navisworks session: the real notifier and host, with the day kept in a test folder.</summary>
    private sealed class Session : IDisposable
    {
        private readonly McpToastHost _host = new McpToastHost();
        private readonly string _statePath;

        internal Session(string directory)
        {
            _statePath = Path.Combine(directory, "ready-shown.txt");
            _host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
            Notifier = new McpToastNotifier(_host, () => Enabled,
                new DailyReadyNotice(_statePath, () => new DateTime(2026, 12, 24, 8, 30, 0)));
        }

        internal McpToastHost Host => _host;
        internal McpToastNotifier Notifier { get; }
        internal bool Enabled { get; set; } = true;
        internal bool DayIsTaken => File.Exists(_statePath);
        internal string Title => LiveDeliveryTests.OnHost(_host, m =>
            Field<McpToastWindow>(m, "_window") is McpToastWindow w ? Field<TextBlock>(w, "_toolText").Text : null);
        internal string Body => LiveDeliveryTests.OnHost(_host, m =>
            Field<McpToastWindow>(m, "_window") is McpToastWindow w ? Field<TextBlock>(w, "_bodyText").Text : null);
        internal TimeSpan CloseAfter => Field<TimeSpan>(_host.Aggregator, "_idleTime");

        /// <summary>What Navisworks' Idle event does.</summary>
        internal void Idle(bool mcpRunning = true, int times = 1)
        {
            for (var i = 0; i < times; i++)
            {
                Notifier.FlushPendingIfUsable();
                Notifier.ShowReadyOncePerDay(App, mcpRunning);
                LiveDeliveryTests.DrainHost(_host);
            }
        }

        internal void Complete(string tool)
        {
            Notifier.OnCompleted(tool, "{\"ok\":true,\"data\":{}}", true, null, null);
            LiveDeliveryTests.DrainHost(_host);
        }
        public void Dispose() => Notifier.Shutdown();
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    private static void Expect(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message + "."); }
    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
}
