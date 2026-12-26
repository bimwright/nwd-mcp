using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Update;
using Bimwright.Nwd.Shared.Views.Toast;
using Bimwright.Nwd.Shared.Views.Update;
using Microsoft.Win32;

/// <summary>
/// The lightweight card inside this add-in: live results through the real notifier and host on the toast's own STA
/// thread, the display-change subscription, and the scroll bar of an expanded card beside the update window.
/// </summary>
internal static class LiveDeliveryTests
{
    private const int BurstIntervalMs = 60;

    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-toast-delivery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        PluginSettings.FilePathOverride = Path.Combine(directory, "settings.json"); // never the user's own settings
        try
        {
            CheckCardWorksOnSuccessiveThreads();
            CheckDisplayChangeIsMarshalled();
            CheckCardFollowsOwnerAndWorkArea();
            CheckCardKeepsItsScrollBarBesideTheUpdateNotice(Path.Combine(directory, "update-check.json"));
            CheckParkedResultsFlushAtOnce();
            CheckDirectPathsDrawAtOnce();
            CheckCardNamesTheAppAndHistoryTheGateway();
            CheckFailedBurstPaintIsContained();
            CheckLiveResults();
        }
        finally
        {
            PluginSettings.FilePathOverride = previousPath;
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    internal static void DrainHost(McpToastHost host)
    {
        var dispatcher = Field<Dispatcher>(host, "_dispatcher");
        if (dispatcher != null && !dispatcher.HasShutdownStarted)
            dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
    }

    internal static T OnHost<T>(McpToastHost host, Func<McpToastManager, T> read)
    {
        var dispatcher = Field<Dispatcher>(host, "_dispatcher");
        var manager = Field<McpToastManager>(host, "_manager");
        if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
            return default(T);
        return dispatcher.Invoke(() => read(manager), DispatcherPriority.ContextIdle);
    }

    /// <summary>LW-07: the card opens under the pointer, takes a result and closes on one UI thread after another.</summary>
    private static void CheckCardWorksOnSuccessiveThreads()
    {
        for (var round = 1; round <= 2; round++)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try { OpenAndCloseACard(); }
                catch (Exception ex) { error = ex; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if (!thread.Join(20000)) throw new Exception("UI thread " + round + " did not finish");
            if (error != null) throw new Exception("UI thread " + round + ": " + error.Message, error);
        }
        Console.WriteLine("PASS: LW-07 the card works on one UI thread after another");
    }

    private static void OpenAndCloseACard()
    {
        var cursor = new Point(-500, -500);
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => true, cursorPosition: () => cursor);
        void Add(string tool, bool success)
        {
            if (activity.RecordResult(tool, "Done", success, null, true)) manager.ScheduleRender();
        }
        void Hover(McpToastWindow window, bool over)
        {
            void Raise(RoutedEvent kind) =>
                window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = kind });
            cursor = over ? new Point(28, 14) : new Point(-500, -500);
            Raise(over ? Mouse.MouseEnterEvent : Mouse.MouseLeaveEvent);
            if (over)
            {
                // The first real movement, not the enter event alone, opens the card.
                cursor = new Point(34, 16);
                Raise(Mouse.MouseMoveEvent);
            }
            WaitUntil(() => window.HasExpandedRows == over, 2500, over ? "the card did not expand" : "the card did not collapse");
            var height = -1.0;
            var still = Stopwatch.StartNew();
            WaitUntil(() =>
            {
                if (Math.Abs(height - window.ActualHeight) > 0.01) { height = window.ActualHeight; still.Restart(); }
                return still.ElapsedMilliseconds > 260;
            }, 4000, "the card height did not settle");
        }
        try
        {
            Add("Query", true);
            var window = Field<McpToastWindow>(manager, "_window");
            Hover(window, over: true);
            Add("Next", false);
            Wait(120);
            Hover(window, over: false);
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
    }

    /// <summary>
    /// LW-08: 50 results that each reach the toast thread on their own are coalesced and end in the right state; a
    /// status card does not wait for the burst interval; closing never hangs or brings a card back.
    /// </summary>
    private static void CheckLiveResults()
    {
        const string mode = "dedicated toast thread";
        var host = new McpToastHost();
        host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
        var notifier = new McpToastNotifier(host, () => true);
        McpToastManager manager;
        try
        {
            Complete(notifier, "first_tool", true);
            var dispatcher = Field<Dispatcher>(host, "_dispatcher");
            manager = Field<McpToastManager>(host, "_manager");
            if (dispatcher.CheckAccess())
                throw new Exception(mode + ": the host must run the card on its own thread, not Navisworks' dispatcher.");
            T On<T>(Func<T> read) => dispatcher.Invoke(read, DispatcherPriority.Send);
            void Drain() => dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            McpToastWindow Window() => Field<McpToastWindow>(manager, "_window");
            string Text(string field) => On(() => Window() == null ? null : Field<TextBlock>(Window(), field).Text);

            Drain();
            if (Text("_toolText") != "First Tool")
                throw new Exception(mode + ": the first result must show at once, got '" + Text("_toolText") + "'.");

            var repaints = 0;
            var title = On(() => Field<TextBlock>(Window(), "_toolText"));
            var property = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
            EventHandler onText = (_, __) => repaints++;
            On(() => { property.AddValueChanged(title, onText); return true; });
            var clock = Stopwatch.StartNew();
            for (var i = 1; i <= 50; i++)
            {
                Complete(notifier, "burst_tool_" + i, i % 10 != 0);
                Drain(); // the toast thread is idle again before the next result, so only the manager can coalesce
            }
            WaitUntil(() => Text("_toolText") == "Burst Tool 50", 1500, mode + ": the last result never reached the card");
            var elapsed = clock.ElapsedMilliseconds;
            On(() => { property.RemoveValueChanged(title, onText); return true; });

            var allowed = elapsed / BurstIntervalMs + 2; // one per interval, plus the leading and the trailing repaint
            if (repaints > allowed)
                throw new Exception($"{mode}: 50 results repainted {repaints} times in {elapsed} ms, expected at most {allowed}.");
            var finalCounts = On(() => Tuple.Create(
                Field<RollingToastNumber>(Window(), "_successCount").Value,
                Field<RollingToastNumber>(Window(), "_failedCount").Value));
            if (finalCounts.Item1 != 46 || finalCounts.Item2 != 5)
                throw new Exception($"{mode}: final counters are {finalCounts.Item1}/{finalCounts.Item2}, expected 46/5.");
            if (notifier.History.Snapshot().Length != 51)
                throw new Exception(mode + ": coalescing repaints must not drop calls from History.");

            // Right after a live repaint a further live result would wait for the burst interval; a status does not.
            const string statusTitle = "Toast notifications enabled";
            var burstTimer = Field<DispatcherTimer>(manager, "_burstTimer");
            Wait(2 * BurstIntervalMs);
            Complete(notifier, "before_status", true);
            Drain();
            if (Text("_toolText") != "Before Status")
                throw new Exception(mode + ": a result after an idle gap must show at once.");
            notifier.OnToastEnabledChanged(true);
            Drain();
            if (Text("_toolText") != statusTitle || On(() => burstTimer.IsEnabled))
                throw new Exception($"{mode}: the status card must show at once, got '{Text("_toolText")}'.");

            // A status raised while a live repaint is already waiting shows with that repaint, never later.
            Complete(notifier, "leading_result", true);
            Drain();
            Complete(notifier, "waiting_result", true);
            Drain();
            notifier.OnToastEnabledChanged(true);
            WaitUntil(() => Text("_toolText") == statusTitle && !On(() => burstTimer.IsEnabled), 1000,
                mode + ": a status raised during a burst never reached the card");

            // Closing with a repaint waiting: the card stays closed after the burst interval has passed.
            Complete(notifier, "after_status", true);
            Drain();
            Complete(notifier, "waiting_at_dismiss", true);
            notifier.DismissAll();
            Drain();
            if (On(() => Window() != null || burstTimer.IsEnabled))
                throw new Exception(mode + ": DismissAll left the card or its waiting repaint behind.");
            Wait(3 * BurstIntervalMs);
            if (On(() => Window() != null))
                throw new Exception(mode + ": a dismissed card was painted again.");

            // Shutdown with a card open, a repaint waiting and another result still queued.
            Complete(notifier, "before_shutdown", true);
            Drain();
            Complete(notifier, "waiting_at_shutdown", true);
            var thread = Field<Thread>(host, "_thread");
            if (!IsSubscribed(manager))
                throw new Exception(mode + ": the running manager must follow display changes.");
            clock.Restart();
            notifier.Shutdown();
            if (clock.ElapsedMilliseconds > 1500)
                throw new Exception($"{mode}: Shutdown took {clock.ElapsedMilliseconds} ms.");
            if (thread != null && thread.IsAlive)
                throw new Exception(mode + ": the fallback thread outlived Shutdown.");
            Complete(notifier, "after_shutdown", true); // a call that was finishing on the socket thread
            Wait(3 * BurstIntervalMs);
            if (Window() != null)
                throw new Exception(mode + ": a card was painted after Shutdown.");
            if (IsSubscribed(manager))
                throw new Exception(mode + ": Shutdown must release the process-wide display subscription.");
            Console.WriteLine($"PASS: LW-08 {mode}: 50 live results -> {repaints} repaints in {elapsed} ms, status at once, clean dismiss and shutdown");
        }
        finally { host.Shutdown(); }
    }

    /// <summary>LW-08: results counted while the Navisworks frame was unusable show on the flush itself.</summary>
    private static void CheckParkedResultsFlushAtOnce()
    {
        var owner = new Window
        {
            Width = 400, Height = 300, Left = -4000, Top = 100, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        var host = new McpToastHost();
        host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
        var notifier = new McpToastNotifier(host, () => true);
        try
        {
            notifier.SetOwnerHandle(new WindowInteropHelper(owner).EnsureHandle()); // created but not visible
            Complete(notifier, "parked_one", true);
            Complete(notifier, "parked_two", false);
            notifier.FlushPendingIfUsable();
            DrainHost(host);
            if (OnHost(host, m => Field<McpToastWindow>(m, "_window") != null))
                throw new Exception("A hidden Navisworks frame must keep the card parked.");

            owner.Show();
            notifier.FlushPendingIfUsable();
            var shown = OnHost(host, m =>
            {
                var window = Field<McpToastWindow>(m, "_window");
                if (window == null) return Tuple.Create<string, int, int>(null, -1, -1);
                return Tuple.Create(
                    Field<TextBlock>(window, "_toolText").Text,
                    Field<RollingToastNumber>(window, "_successCount").Value,
                    Field<RollingToastNumber>(window, "_failedCount").Value);
            });
            if (shown == null || shown.Item1 != "Parked Two" || shown.Item2 != 1 || shown.Item3 != 1)
                throw new Exception("The flush must show every parked result at once.");

            // While the user drags the card its window outlives a hidden frame, so here a flush could wait.
            OnHost(host, m =>
            {
                StretchBurstInterval(m);
                var window = Field<McpToastWindow>(m, "_window");
                window.IsHitTestVisible = false; // the real cursor must not end the pretended drag
                Set(window, "_dragPending", true);
                return true;
            });
            owner.Hide();
            OnHost(host, m => { Set(m, "_lastRenderTimestamp", 0L); return true; });
            Complete(notifier, "parked_three", true);
            if (OnHost(host, m => Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_toolText").Text) != "Parked Two")
                throw new Exception("A hidden Navisworks frame must keep a new result off the dragged card.");
            owner.Show();
            OnHost(host, m => { JustPainted(m); return true; });
            notifier.FlushPendingIfUsable();
            var flushed = OnHost(host, m =>
            {
                var window = Field<McpToastWindow>(m, "_window");
                var text = Field<TextBlock>(window, "_toolText").Text;
                Set(window, "_dragPending", false);
                return text;
            });
            if (flushed != "Parked Three")
                throw new Exception("The flush waited for the burst interval; the card shows '" + flushed + "'.");
        }
        finally
        {
            notifier.Shutdown();
            owner.Close();
        }
        Console.WriteLine("PASS: LW-08 results parked behind a hidden frame show on the flush");
    }

    /// <summary>
    /// LW-08: pause, on/off, a new status and a preview draw on their own. Each starts right after a paint, where a
    /// live result waits for the burst interval.
    /// </summary>
    private static void CheckDirectPathsDrawAtOnce()
    {
        var host = new McpToastHost();
        host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
        var notifier = new McpToastNotifier(host, () => true);
        try
        {
            Complete(notifier, "first_tool", true);
            OnHost(host, m => { StretchBurstInterval(m); return true; });
            string Text(string field) => OnHost(host, m =>
            {
                var window = Field<McpToastWindow>(m, "_window");
                return window == null ? "(closed)" : Field<TextBlock>(window, field).Text;
            });
            void AtOnce(string path, Action trigger, Func<McpToastManager, bool> drawn)
            {
                OnHost(host, m => { JustPainted(m); return true; });
                trigger();
                if (!OnHost(host, drawn))
                    throw new Exception(path + " waited for the burst interval; the card shows '" + Text("_toolText") + "'.");
            }

            OnHost(host, m => { JustPainted(m); return true; });
            Complete(notifier, "second_tool", true);
            if (Text("_toolText") != "First Tool")
                throw new Exception("A live result right after a paint must wait, or this check proves nothing.");
            OnHost(host, m => { m.Render(); return true; });

            AtOnce("Pause for today", () => notifier.PauseForToday(), m => Field<McpToastWindow>(m, "_window") == null);
            notifier.ResumeFromPause();
            Complete(notifier, "third_tool", true);
            OnHost(host, m => { m.Render(); return true; });
            if (Text("_toolText") != "Third Tool") throw new Exception("The result after a pause did not show.");
            AtOnce("Turning toasts on", () => notifier.OnToastEnabledChanged(true),
                m => Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_toolText").Text == "Toast notifications enabled");
            AtOnce("A new status", () => notifier.OnPreferenceSaveFailed(),
                m => Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_toolText").Text == "Show branding");
            AtOnce("An opacity preview", () => notifier.SetGlassOpacity(72, showPreview: true),
                m => Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_toolText").Text == "Glass opacity"
                    && Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_bodyText").Text == "72%");
        }
        finally { notifier.Shutdown(); }
        Console.WriteLine("PASS: LW-08 pause, on/off, status and preview draw at once, right after a paint");
    }

    /// <summary>The card tells the apps apart; the History window keeps the name of the gateway.</summary>
    private static void CheckCardNamesTheAppAndHistoryTheGateway()
    {
        var host = new McpToastHost();
        host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
        var notifier = new McpToastNotifier(host, () => true);
        try
        {
            notifier.SetAgent("claude-code");
            Complete(notifier, "first_tool", true);
            string Title() => OnHost(host, m => Program.PlainText(Field<TextBlock>(Field<McpToastWindow>(m, "_window"), "_titleText")));
            if (Title() != "Navisworks \u00B7 Claude")
                throw new Exception("Before the year is known the card must still name the app: " + Title());

            notifier.SetInstanceInfo("Navisworks 2027", "nwd-mcp 2027");
            Complete(notifier, "second_tool", true);
            OnHost(host, m => { m.Render(); return true; });
            if (Title() != "Navisworks 2027 \u00B7 Claude")
                throw new Exception("The card must name the app, its year and the agent: " + Title());

            notifier.ShowHistory();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            var history = Field<Window>(host, "_history");
            if (history == null || !history.IsVisible || !history.Title.StartsWith("nwd-mcp 2027 "))
                throw new Exception("The History window must keep the gateway name: " + history?.Title);
        }
        finally { notifier.Shutdown(); }
        Console.WriteLine("PASS: the card names the app and agent while the History window names the gateway");
    }

    /// <summary>The waiting repaint of a burst runs from a timer on Navisworks' dispatcher: its failure stays inside.</summary>
    private static void CheckFailedBurstPaintIsContained()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var activity = new ActivityAggregator(() => 60);
        var failing = false;
        var failures = 0;
        var manager = new McpToastManager(dispatcher, activity, motionEnabled: () => false, instanceIdentity: () =>
        {
            if (!failing) return null;
            failures++;
            throw new InvalidOperationException("paint failure");
        });
        Exception escaped = null;
        DispatcherUnhandledExceptionEventHandler onEscape = (_, e) => { escaped = e.Exception; e.Handled = true; };
        dispatcher.UnhandledException += onEscape;
        try
        {
            activity.RecordResult("First", "Done", true, false, true);
            manager.Render();
            JustPainted(manager);
            activity.RecordResult("Second", "Done", true, false, true);
            manager.ScheduleRender();
            failing = true;
            WaitUntil(() => failures > 0, 2000, "the waiting repaint never ran");
            dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            failing = false;
            if (escaped != null)
                throw new Exception("A failed repaint reached the host's dispatcher: " + escaped.Message);

            activity.RecordResult("Third", "Done", true, false, true);
            manager.Render();
            if (Field<TextBlock>(Field<McpToastWindow>(manager, "_window"), "_toolText").Text != "Third")
                throw new Exception("The card did not recover after a failed repaint.");
        }
        finally
        {
            failing = false;
            dispatcher.UnhandledException -= onEscape;
            manager.DismissAllImmediate();
            manager.Dispose();
        }
        Console.WriteLine("PASS: a failed burst repaint stays inside the toast and the next result shows");
    }

    /// <summary>As if the card was painted a moment ago, however slow this machine is.</summary>
    private static void JustPainted(McpToastManager manager) =>
        Set(manager, "_lastRenderTimestamp", Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency);

    /// <summary>A path that waits for the burst cannot pass by luck within the check.</summary>
    private static void StretchBurstInterval(McpToastManager manager) =>
        Field<DispatcherTimer>(manager, "_burstTimer").Interval = TimeSpan.FromSeconds(10);

    /// <summary>
    /// LW-10: the event is raised through SystemEvents on a foreign thread. That thread must not touch the cached
    /// monitors or the last placement; the toast thread clears both, and Dispose ends the subscription.
    /// </summary>
    private static void CheckDisplayChangeIsMarshalled()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        var activity = new ActivityAggregator(() => 60);
        // Without a captured context SystemEvents calls the handler directly on the raising thread.
        var context = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        McpToastManager manager;
        try { manager = new McpToastManager(dispatcher, activity, motionEnabled: () => false); }
        finally { SynchronizationContext.SetSynchronizationContext(context); }
        object Cache() => Field<object>(manager, "_cachedMonitorsPx");
        object Placed() => Field<object>(manager, "_lastPosWindow");
        var owner = ShowOwner();
        void Drain() => dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        try
        {
            manager.SetOwnerHandle(new WindowInteropHelper(owner).Handle);
            activity.RecordResult("Find Items", "Done", true, false, true);
            manager.Render();
            Drain();
            manager.Tick(frameUsable: true);
            Field<DispatcherTimer>(manager, "_timer").Stop(); // the next tick would fill both again
            var before = Cache();
            if (before == null || Placed() == null)
                throw new Exception("Placing the card must remember the monitor work areas and the placement.");

            RaiseDisplaySettingsChangedOnForeignThread(); // this thread is blocked, so nothing is dispatched yet
            if (!ReferenceEquals(before, Cache()) || Placed() == null)
                throw new Exception("A foreign thread changed the toast's position cache.");
            Drain();
            if (Cache() != null || Placed() != null)
                throw new Exception("The display change must clear the cached monitors and the last placement on the toast thread.");

            manager.ApplyPosition();
            Drain();
            manager.DismissAllImmediate();
            manager.Dispose();
            if (IsSubscribed(manager))
                throw new Exception("Dispose must release the display subscription.");
            var afterDispose = Cache();
            RaiseDisplaySettingsChangedOnForeignThread();
            Drain();
            if (!ReferenceEquals(afterDispose, Cache()))
                throw new Exception("A disposed manager still reacted to a display change.");
        }
        finally
        {
            manager.DismissAllImmediate();
            manager.Dispose();
            owner.Close();
        }
        Console.WriteLine("PASS: LW-10 a display change on a foreign thread is applied on the toast thread and Dispose unsubscribes");
    }

    /// <summary>LW-11: the card follows its owner window, and a work area that changes without a display event.</summary>
    private static void CheckCardFollowsOwnerAndWorkArea()
    {
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false);
        var owner = ShowOwner();
        try
        {
            manager.SetOwnerHandle(new WindowInteropHelper(owner).Handle);
            activity.RecordResult("Find Items", "Done", true, false, true);
            manager.Render();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            manager.Tick(frameUsable: true);
            var window = Field<McpToastWindow>(manager, "_window");
            Point Card()
            {
                if (!window.TryGetWindowDeviceRect(out var topLeft, out _)) throw new Exception("The card has no window.");
                return topLeft;
            }
            void ExpectCard(Point expected, string failure)
            {
                manager.Tick(frameUsable: true);
                if ((Card() - expected).Length > 1.5) throw new Exception($"{failure} The card is at {Card()}, expected {expected}.");
            }

            var ownerBefore = owner.PointToScreen(new Point());
            var cardBefore = Card();
            owner.Left += 60;
            owner.Top += 40;
            var moved = owner.PointToScreen(new Point()) - ownerBefore;
            if (moved.Length < 20) throw new Exception("The owner window did not move.");
            ExpectCard(cardBefore + moved, "The card did not follow its owner window.");

            // As if a docked bar had reserved the top of the screen when the card was placed and is gone now: the card
            // and everything remembered about it belong to the smaller work area, and no display event arrives.
            var current = Card();
            var shrunk = Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx")
                .Select(area => new ToastBounds(area.Left, area.Top + 300, area.Width, area.Height - 300)).ToList();
            Set(manager, "_cachedMonitorsPx", shrunk.AsReadOnly());
            Set(manager, "_lastTargetTopPx", (int)current.Y + 100);
            window.SetPositionPixels((int)current.X, (int)current.Y + 100);
            if (Math.Abs(Card().Y - current.Y - 100) > 1.5) throw new Exception("The card was not at its old place.");
            ExpectCard(current, "The card stayed in a work area that no longer exists.");

            // Nothing changed since: idle ticks must keep the cached bounds instead of reading the monitors again.
            var settled = Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx");
            manager.Tick(frameUsable: true);
            manager.Tick(frameUsable: true);
            if (settled == null || !ReferenceEquals(settled, Field<IReadOnlyList<ToastBounds>>(manager, "_cachedMonitorsPx")))
                throw new Exception("Idle ticks threw away a work area that is still right.");
        }
        finally
        {
            manager.DismissAllImmediate();
            manager.Dispose();
            owner.Close();
        }
        Console.WriteLine("PASS: LW-11 the card follows its owner window and a work area that changes without a display event");
    }

    private static Window ShowOwner()
    {
        var work = SystemParameters.WorkArea;
        var owner = new Window
        {
            Width = 600, Height = 400, Left = work.Left + 120, Top = work.Top + 80, ShowActivated = false,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual
        };
        owner.Show();
        return owner;
    }

    /// <summary>
    /// The card takes its scroll bar from one dictionary per thread. The update window opens and closes beside it on the
    /// same thread and has no scroll bar of its own.
    /// </summary>
    private static void CheckCardKeepsItsScrollBarBesideTheUpdateNotice(string statePath)
    {
        var cursor = new Point(-500, -500);
        var activity = new ActivityAggregator(() => 60);
        McpToastManager NewCard()
        {
            var created = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false,
                cursorPosition: () => cursor);
            for (var i = 1; i <= 12; i++) activity.RecordResult("Tool " + i, "Done", true, false, true);
            created.Render();
            var window = Field<McpToastWindow>(created, "_window");
            cursor = new Point(28, 14);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseEnterEvent });
            cursor = new Point(34, 16);
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.MouseMoveEvent });
            WaitUntil(() => window.HasExpandedRows && CardViewer(created)?.ScrollableHeight > 0, 2500, "the card did not expand");
            return created;
        }
        UpdateNoticeWindow NewNotice()
        {
            var created = new UpdateNoticeWindow(new UpdateInfo
            {
                CurrentVersion = "v1.0.0", LatestVersion = "v1.0.1", ReleaseUrl = "https://example.invalid/"
            }, statePath);
            created.Show();
            var prompt = UpdateNoticeChecks.Find<TextBox>(created).Single();
            WaitUntil(() => created.IsVisible && created.ActualHeight > 0, 2500, "the update window did not open");
            if (prompt.IsVisible || !UpdateNoticeChecks.NoScrollBar(created))
                throw new Exception("The update window must open with the prompt folded and without a scroll bar.");
            UpdateNoticeChecks.Click(UpdateNoticeChecks.Find<Button>(created).Single(b => ((string)b.Content).Contains("Preview agent update prompt")));
            WaitUntil(() => prompt.IsVisible && prompt.ViewportHeight > 0, 2500, "the prompt did not open");
            return created;
        }

        McpToastManager card = null;
        UpdateNoticeWindow notice = null;
        try
        {
            card = NewCard();
            notice = NewNotice();
            AssertScrollBar(CardViewer(card), "card beside the notice");
            AssertWholePrompt(notice, "notice beside the card");

            notice.Close();
            notice = null;
            AssertScrollBar(CardViewer(card), "card after the notice closed");

            notice = NewNotice();
            card.DismissAllImmediate();
            card.Dispose();
            card = null;
            AssertWholePrompt(notice, "notice after the card closed");

            cursor = new Point(-500, -500);
            card = NewCard();
            AssertScrollBar(CardViewer(card), "new card beside the open notice");
        }
        finally
        {
            notice?.Close();
            card?.DismissAllImmediate();
            card?.Dispose();
        }
        Console.WriteLine("PASS: an expanded card keeps its scroll bar while the update window opens and closes beside it; that window shows its whole prompt without one");
    }

    private static ScrollViewer CardViewer(McpToastManager manager) =>
        Tree(Field<ToastActivityPanel>(Field<McpToastWindow>(manager, "_window"), "_detailsPanel"))
            .OfType<ListBox>().SelectMany(Tree).OfType<ScrollViewer>().FirstOrDefault();

    private static void AssertWholePrompt(Window notice, string state)
    {
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        var prompt = UpdateNoticeChecks.Find<TextBox>(notice).Single();
        if (!prompt.IsVisible || prompt.Text.Split('\n').Length != 4 || prompt.ExtentHeight > prompt.ViewportHeight + .5)
            throw new Exception($"{state}: the prompt must show its four lines whole ({prompt.ExtentHeight:0} of {prompt.ViewportHeight:0} DIP): {prompt.Text}");
        if (!UpdateNoticeChecks.NoScrollBar(notice)) throw new Exception(state + ": the update window must have no scroll bar.");
    }

    private static void AssertScrollBar(ScrollViewer viewer, string state)
    {
        void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        viewer.ScrollToTop();
        Settle();
        var bar = Tree(viewer).OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Orientation.Vertical && b.IsVisible);
        if (bar == null) throw new Exception(state + ": no visible scroll bar.");
        var thin = (Style)ToastScrollBarStyles.Create()["ToastThinScrollBar"];
        if (!ReferenceEquals(bar.Style, thin)) throw new Exception(state + ": the scroll bar lost the thin toast style.");
        var thumb = Tree(bar).OfType<Thumb>().FirstOrDefault();
        if (thumb == null || thumb.ActualHeight <= 0) throw new Exception(state + ": the scroll bar has no thumb.");
        var top = thumb.TranslatePoint(new Point(), bar).Y;
        viewer.ScrollToEnd();
        Settle();
        if (viewer.VerticalOffset <= 0 || thumb.TranslatePoint(new Point(), bar).Y <= top)
            throw new Exception(state + ": the thumb does not follow the content.");
    }

    private static void Complete(McpToastNotifier notifier, string tool, bool success) =>
        notifier.OnCompleted(tool, success ? "{\"ok\":true,\"data\":{}}" : null, success, success ? null : "Refused", null);

    private static void RaiseDisplaySettingsChangedOnForeignThread()
    {
        var raise = typeof(SystemEvents).GetMethod("RaiseEvent", BindingFlags.Static | BindingFlags.NonPublic, null,
            new[] { typeof(object), typeof(object[]) }, null);
        var key = typeof(SystemEvents).GetField("OnDisplaySettingsChangedEvent", BindingFlags.Static | BindingFlags.NonPublic);
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { raise.Invoke(null, new[] { key.GetValue(null), new object[] { null, EventArgs.Empty } }); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.Start();
        if (!thread.Join(5000)) throw new Exception("Raising DisplaySettingsChanged blocked the foreign thread.");
        if (error != null) throw new Exception("DisplaySettingsChanged handler failed: " + error, error);
    }

    /// <summary>Reads the .NET Framework's own handler table: the event is static, so a leaked handler keeps its manager alive.</summary>
    private static bool IsSubscribed(McpToastManager manager)
    {
        var table = (IDictionary)typeof(SystemEvents).GetField("_handlers", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        if (table == null) return false;
        foreach (IEnumerable handlers in table.Values)
            foreach (var handler in handlers)
                if (ReferenceEquals(Field<Delegate>(handler, "_delegate").Target, manager)) return true;
        return false;
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Tree(VisualTreeHelper.GetChild(root, i)))
                yield return child;
    }

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    private static void Set(object owner, string name, object value) =>
        owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(owner, value);

    private static void WaitUntil(Func<bool> condition, int maxMilliseconds, string failure)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.ElapsedMilliseconds > maxMilliseconds) throw new Exception(failure);
            Wait(10);
        }
    }

    private static void Wait(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
