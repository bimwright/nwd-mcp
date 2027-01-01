#nullable disable
using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Logging;

namespace Bimwright.Nwd.Shared.Views.Toast
{
    /// <summary>
    /// Runs the activity card on its own STA thread. Navisworks' UI thread stops for as long as it opens or updates a
    /// model, and a card drawn there freezes with it and turns black. For the same reason the card has no owner window:
    /// Windows joins the input queues of an owner and its window, also across threads.
    /// The History window and <see cref="SessionLog"/> stay on Navisworks' host dispatcher (<see cref="SetHostDispatcher"/>).
    /// </summary>
    public sealed class McpToastHost
    {
        private readonly object _lock = new object();
        private readonly object _positionSaveLock = new object();
        private int _positionSaveGeneration;
        private Thread _thread;
        private volatile Dispatcher _dispatcher;
        private volatile McpToastManager _manager;
        private volatile Dispatcher _hostDispatcher;
        private IntPtr _ownerHandle;
        private bool _startFailed;
        private volatile bool _shutdownRequested;
        private bool _showBranding;
        private volatile int _glassOpacity;
        private volatile string _toastTheme;
        private int _idleSeconds;
        private volatile ToastPositionOptions _positionOptions;
        private Action<string> _openReport = _ => { };
        private volatile Action _openSettings;

        /// <summary>Raised on the toast thread after a drag release was saved; the argument is the save result.</summary>
        public event Action<bool> PositionSaved;
        public ToastPositionOptions PositionOptions => _positionOptions;
        private volatile string _instanceIdentity;
        private volatile string _historyIdentity;
        private volatile string _agentName;
        private volatile Func<bool> _isPaused;
        private volatile Func<bool, bool> _setPaused;
        private Func<bool> _frameUsable = () => true;

        public ActivityAggregator Aggregator { get; }
        public ActivityHistory History { get; } = new ActivityHistory();
        public McpSessionLog SessionLog { get; }
        private HistoryWindow _history;

        public void RecordSessionCall(McpCallEntry entry)
        {
            if (entry != null)
                SessionLog.Add(entry);
        }

        private void MarshalToUi(Action action)
        {
            if (action == null || _shutdownRequested)
                return;
            // History and SessionLog belong to Navisworks' UI thread, never the toast thread (BW-TOAST-005 §5.3).
            var dispatcher = _hostDispatcher ?? Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                action();
                return;
            }
            if (dispatcher.CheckAccess())
                action();
            else if (!dispatcher.HasShutdownStarted)
            {
                try { dispatcher.BeginInvoke(action); }
                catch { }
            }
        }

        public void ShowHistory()
        {
            Bimwright.Nwd.Shared.Update.UpdateNoticeCoordinator.TriggerFromUi();
            MarshalToUi(() =>
            {
                if (_shutdownRequested)
                    return;
                if (_history == null)
                {
                    _history = new HistoryWindow(SessionLog, _historyIdentity);
                    if (_ownerHandle != IntPtr.Zero)
                    {
                        try { new System.Windows.Interop.WindowInteropHelper(_history).Owner = _ownerHandle; }
                        catch { }
                    }
                    _history.Closed += (_, __) => _history = null;
                }
                if (!_history.IsVisible)
                    _history.Show();
                if (_history.WindowState == WindowState.Minimized)
                    _history.WindowState = WindowState.Normal;
                _history.Activate();
            });
        }

        /// <summary>Hover wordmark. Default off; loaded from nwdmcp.config.json at startup.</summary>
        public bool ShowBranding => _showBranding;

        public McpToastHost() : this(null) { }

        internal McpToastHost(Func<int> idleSeconds)
        {
            SessionLog = new McpSessionLog(MarshalToUi);
            _idleSeconds = PluginSettings.LoadToastIdleSeconds();
            _showBranding = PluginSettings.LoadShowBranding();
            _glassOpacity = PluginSettings.LoadToastOpacity();
            _toastTheme = PluginSettings.LoadToastTheme();
            _positionOptions = PluginSettings.LoadToastPosition();
            Aggregator = new ActivityAggregator(idleSeconds ?? (() => _idleSeconds));
        }

        internal Action Starting { get; set; }
        internal Action<string> Log { get; set; } = message => System.Diagnostics.Trace.WriteLine("[nwd-mcp] " + message);

        public void SetShowBranding(bool show)
        {
            _showBranding = show;
            PostToManager(manager => manager.ApplyShowBranding());
        }

        /// <summary>Frosted glass background opacity percentage (50-100, step 2; default 80).</summary>
        public int GlassOpacity => _glassOpacity;

        public void SetGlassOpacity(int opacityPercent)
        {
            _glassOpacity = PreferenceValues.ToastOpacityPercent(opacityPercent);
            PostToManager(manager => manager.ApplyGlassOpacity());
        }

        /// <summary>Toast and Reports appearance: "light" (default) or "dark".</summary>
        public string ToastTheme => _toastTheme;

        public void SetToastTheme(string theme)
        {
            _toastTheme = PreferenceValues.ToastTheme(theme);
            PostToManager(manager => manager.ApplyDarkTheme());
        }

        private bool ResolveDarkTheme() => PreferenceValues.ResolveToastDark(_toastTheme);

        public void SetPositionOptions(ToastPositionOptions options)
        {
            lock (_positionSaveLock)
            {
                // A pending drag-release save is older than this choice; it must not overwrite it.
                Interlocked.Increment(ref _positionSaveGeneration);
                _positionOptions = options ?? new ToastPositionOptions();
            }
            PostToManager(manager => manager.ApplyPosition());
        }

        private void SaveDraggedPosition(ToastPositionOptions options)
        {
            _positionOptions = options;
            var generation = Interlocked.Increment(ref _positionSaveGeneration);
            // Persist off the WPF dispatcher thread so dropping the card never stalls hover/glass animations.
            System.Threading.Tasks.Task.Run(() =>
            {
                lock (_positionSaveLock)
                {
                    if (generation != Volatile.Read(ref _positionSaveGeneration))
                        return;
                    RaisePositionSaved(PluginSettings.SaveToastPosition(options));
                }
            });
        }

        /// <summary>Raises <see cref="PositionSaved"/> on the toast dispatcher, as its documentation promises.</summary>
        private void RaisePositionSaved(bool saved)
        {
            var handlers = PositionSaved;
            if (handlers == null)
                return;
            var dispatcher = _dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                try
                {
                    if (dispatcher.CheckAccess()) handlers(saved);
                    else dispatcher.BeginInvoke(new Action(() => PositionSaved?.Invoke(saved)));
                    return;
                }
                catch { }
            }
            handlers(saved);
        }

        public int IdleSeconds => _idleSeconds;

        public void SetIdleSeconds(int seconds)
        {
            _idleSeconds = PluginSettings.NormalizeToastIdleSeconds(seconds);
        }

        /// <summary>
        /// Card title naming this instance, such as "Navisworks 2024", read when each card is created, and the gateway
        /// name in the title of the History window, such as "nwd-mcp 2024".
        /// </summary>
        public void SetInstanceIdentity(string identity, string historyIdentity)
        {
            _instanceIdentity = string.IsNullOrWhiteSpace(identity) ? null : identity;
            _historyIdentity = historyIdentity;
        }

        /// <summary>
        /// Agent of the latest MCP call ("Claude"), or null when the gateway did not name one. The open card's title
        /// follows it on the next render.
        /// </summary>
        public void SetAgentName(string agent)
        {
            _agentName = string.IsNullOrWhiteSpace(agent) ? null : agent;
        }

        /// <summary>"Navisworks 2025 · Claude"; null leaves the card's own app-name fallback.</summary>
        private string IdentityTitle()
        {
            var identity = _instanceIdentity;
            var agent = _agentName;
            if (agent == null) return identity;
            return (identity ?? BrandAssets.HostName) + " \u00B7 " + agent;
        }

        /// <summary>The expanded card's Pause / Resume. Without handlers the card has no pause button.</summary>
        public void SetPauseHandlers(Func<bool> isPaused, Func<bool, bool> setPaused)
        {
            _isPaused = isPaused;
            _setPaused = setPaused;
        }

        public void SetFrameUsableProvider(Func<bool> provider)
        {
            if (provider != null)
                _frameUsable = provider;
        }

        /// <summary>A report row of the expanded card opens that report; nothing else on the card opens anything.</summary>
        internal void SetReportOpenHandler(Action<string> handler)
        {
            _openReport = handler ?? (_ => { });
        }

        /// <summary>The footer gear of the expanded card; null hides it.</summary>
        internal void SetSettingsOpenHandler(Action handler)
        {
            _openSettings = handler;
        }

        /// <summary>
        /// Navisworks' UI dispatcher, used only for the History window and <see cref="SessionLog"/> — never for the
        /// activity card, which runs on its own STA thread.
        /// </summary>
        public void SetHostDispatcher(Dispatcher dispatcher)
        {
            if (dispatcher == null)
                return;
            _hostDispatcher = dispatcher;
        }

        /// <summary>Navisworks' main window: the card follows its place and state, but is not owned by it; History keeps it as owner.</summary>
        public void SetOwnerHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            _ownerHandle = hwnd;
            PostToManager(manager => manager.SetOwnerHandle(hwnd));
        }

        /// <summary>
        /// Starts the toast thread before the first card. A thread that cannot start turns toasts off for the
        /// session: another try could hold Navisworks' UI thread again, and drawing there is what freezes the card.
        /// </summary>
        public void EnsureStarted()
        {
            lock (_lock)
            {
                if (_dispatcher != null || _startFailed || _shutdownRequested)
                    return;

                const int starting = 0, running = 1, abandoned = 2;
                var state = starting;
                Dispatcher dispatcher = null;
                McpToastManager manager = null;
                Exception error = null;
                // Not disposed: a thread that starts too late still sets it.
                var ready = new ManualResetEventSlim(false);
                var thread = new Thread(() =>
                {
                    try
                    {
                        dispatcher = Dispatcher.CurrentDispatcher;
                        // An error that leaves this thread would end Navisworks.
                        dispatcher.UnhandledException += (_, e) =>
                        {
                            LogMessage("McpToastHost toast thread error: " + e.Exception);
                            e.Handled = true;
                        };
                        Starting?.Invoke();
                        manager = CreateManager(dispatcher);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        ready.Set();
                        return;
                    }

                    try
                    {
                        if (Interlocked.CompareExchange(ref state, running, starting) != starting)
                            return;
                        ready.Set();
                        Dispatcher.Run();
                    }
                    finally { manager.Dispose(); }
                })
                {
                    IsBackground = true,
                    Name = "Bimwright.Nwd.Toast"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                if (!ready.Wait(TimeSpan.FromSeconds(5)) && Interlocked.CompareExchange(ref state, abandoned, starting) == starting)
                    error = new TimeoutException("the toast thread did not start in time");
                if (error != null)
                {
                    _startFailed = true;
                    LogMessage("McpToastHost: toasts are off for this session: " + error.Message);
                    return;
                }

                _thread = thread;
                _manager = manager;
                _dispatcher = dispatcher;
            }
        }

        private void LogMessage(string message)
        {
            try { Log?.Invoke(message); }
            catch { }
        }

        internal void Post(Action<McpToastManager> action)
        {
            if (_shutdownRequested || action == null)
                return;

            EnsureStarted();
            PostToManager(action);
        }

        public void Post(Action action)
        {
            if (_shutdownRequested || action == null)
                return;

            EnsureStarted();
            var dispatcher = _dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(action);
        }

        /// <summary>
        /// Dismiss all toasts. Prefer synchronous invoke during shutdown so Topmost
        /// windows are closed before Navisworks tears down the dispatcher.
        /// </summary>
        public void DismissAll(bool synchronous = false)
        {
            if (_shutdownRequested && !synchronous)
                return;

            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            void Run()
            {
                try { manager.DismissAllImmediate(); }
                catch (Exception) { }
            }

            if (synchronous)
            {
                try
                {
                    if (dispatcher.CheckAccess())
                        Run();
                    else
                        dispatcher.Invoke(Run, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(2));
                }
                catch (Exception)
                {
                }
                return;
            }

            PostToManager(m => m.DismissAllImmediate());
        }

        /// <summary>Closes History (on Navisworks' dispatcher), closes the card, and ends the toast thread within ~4 s.</summary>
        public void Shutdown()
        {
            lock (_lock)
            {
                if (_shutdownRequested)
                    return;
                _shutdownRequested = true;
            }

            try
            {
                // History lives on Navisworks' UI dispatcher, never the toast thread (BW-TOAST-005 §5.3).
                var historyDispatcher = _hostDispatcher ?? Application.Current?.Dispatcher;
                if (historyDispatcher != null && !historyDispatcher.HasShutdownStarted)
                {
                    if (historyDispatcher.CheckAccess())
                        _history?.CloseForShutdown();
                    else
                        historyDispatcher.Invoke(() => _history?.CloseForShutdown(), DispatcherPriority.Send,
                            CancellationToken.None, TimeSpan.FromSeconds(2));
                }
            }
            catch { }

            var dispatcher = _dispatcher;
            if (dispatcher == null)
                return;

            DismissAll(synchronous: true);
            try
            {
                // InvokeShutdown would wait for the toast thread without a limit.
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
                var thread = _thread;
                if (thread != null && thread.IsAlive && !thread.Join(TimeSpan.FromSeconds(2)))
                    LogMessage("McpToastHost: the toast thread did not end in time");
            }
            catch (Exception ex)
            {
                LogMessage("McpToastHost shutdown failed: " + ex.Message);
            }

            // Release its process-wide display subscription even if the thread did not reach finally; Dispose is idempotent.
            _manager?.Dispose();
        }

        private McpToastManager CreateManager(Dispatcher dispatcher)
        {
            var manager = new McpToastManager(
                dispatcher,
                Aggregator,
                () => _frameUsable(),
                showBranding: () => _showBranding,
                instanceIdentity: IdentityTitle,
                onOpenReport: id => _openReport(id),
                positionOptions: () => _positionOptions,
                positionChanged: SaveDraggedPosition,
                isPaused: () => _isPaused?.Invoke() ?? false,
                setPaused: paused => _setPaused?.Invoke(paused) ?? false,
                glassOpacity: () => _glassOpacity,
                darkTheme: ResolveDarkTheme,
                onOpenSettings: () => _openSettings?.Invoke(),
                log: LogMessage);
            if (_ownerHandle != IntPtr.Zero)
                manager.SetOwnerHandle(_ownerHandle);
            return manager;
        }

        private void PostToManager(Action<McpToastManager> action)
        {
            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_shutdownRequested)
                    return;
                try
                {
                    action(manager);
                }
                catch (Exception ex)
                {
                    LogMessage("McpToastHost action failed: " + ex);
                }
            }));
        }
    }
}
