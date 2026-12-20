#nullable disable
using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Logging;
using Microsoft.Win32;

namespace Bimwright.Nwd.Shared.Views.Toast
{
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
        private bool _shutdownRequested;
        private bool _usesDedicatedThread;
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
        private volatile string _agentName;
        private volatile Func<bool> _isPaused;
        private volatile Func<bool, bool> _setPaused;
        private Func<bool> _frameUsable = () => true;
        private Application _toastApplication;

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
            var dispatcher = _dispatcher ?? _hostDispatcher ?? Application.Current?.Dispatcher;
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
            Post(manager =>
            {
                if (_history == null)
                {
                    _history = new HistoryWindow(SessionLog, _instanceIdentity);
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

        public McpToastHost()
        {
            SessionLog = new McpSessionLog(MarshalToUi);
            _idleSeconds = PluginSettings.LoadToastIdleSeconds();
            _showBranding = PluginSettings.LoadShowBranding();
            _glassOpacity = PluginSettings.LoadToastOpacity();
            _toastTheme = PluginSettings.LoadToastTheme();
            _positionOptions = PluginSettings.LoadToastPosition();
            Aggregator = new ActivityAggregator(() => _idleSeconds);
        }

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

        public void SetIdleSeconds(int seconds)
        {
            _idleSeconds = PluginSettings.NormalizeToastIdleSeconds(seconds);
        }

        /// <summary>
        /// Card title naming this instance, such as "nwd-mcp 2024". Read when each card is created.
        /// </summary>
        public void SetInstanceIdentity(string identity)
        {
            _instanceIdentity = string.IsNullOrWhiteSpace(identity) ? null : identity;
        }

        /// <summary>
        /// Agent of the latest MCP call ("Claude"), or null when the gateway did not name one. The open card's title
        /// follows it on the next render.
        /// </summary>
        public void SetAgentName(string agent)
        {
            _agentName = string.IsNullOrWhiteSpace(agent) ? null : agent;
        }

        /// <summary>"nwd-mcp 2025 · Claude"; null leaves the card's own product-name fallback.</summary>
        private string IdentityTitle()
        {
            var identity = _instanceIdentity;
            var agent = _agentName;
            if (agent == null) return identity;
            return (identity ?? BrandAssets.ProductName) + " \u00B7 " + agent;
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

        public void SetHostDispatcher(Dispatcher dispatcher)
        {
            if (dispatcher == null)
                return;
            _hostDispatcher = dispatcher;
        }

        public void SetOwnerHandle(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero)
                return;
            _ownerHandle = hwnd;
            PostToManager(manager => manager.SetOwnerHandle(hwnd));
        }

        public void EnsureStarted()
        {
            lock (_lock)
            {
                if (_dispatcher != null || _shutdownRequested)
                    return;

                // Navisworks (and most WPF hosts) already own Application.Current in this
                // AppDomain. Creating Window on a second STA thread in that case is
                // unstable — use the host dispatcher.
                var hostDispatcher = _hostDispatcher ?? Application.Current?.Dispatcher;
                if (hostDispatcher != null)
                {
                    _dispatcher = hostDispatcher;
                    _manager = CreateManager(_dispatcher);
                    if (_ownerHandle != IntPtr.Zero)
                        _manager.SetOwnerHandle(_ownerHandle);
                    _usesDedicatedThread = false;
                    return;
                }

                var started = new ManualResetEventSlim(false);
                Exception startupError = null;

                _thread = new Thread(() =>
                {
                    try
                    {
                        if (Application.Current == null)
                        {
                            _toastApplication = new Application
                            {
                                ShutdownMode = ShutdownMode.OnExplicitShutdown
                            };
                        }

                        _dispatcher = Dispatcher.CurrentDispatcher;
                        KeepSystemEventsOffThisThread();
                        _manager = CreateManager(_dispatcher);
                        if (_ownerHandle != IntPtr.Zero)
                            _manager.SetOwnerHandle(_ownerHandle);
                    }
                    catch (Exception ex)
                    {
                        startupError = ex;
                    }
                    finally
                    {
                        started.Set();
                    }

                    if (startupError != null)
                    {
                        _manager?.Dispose();
                        _manager = null;
                        return;
                    }

                    try
                    {
                        Dispatcher.Run();
                    }
                    finally
                    {
                        _manager?.Dispose();
                        if (_toastApplication != null)
                        {
                            try { _toastApplication.Shutdown(); }
                            catch { }
                            _toastApplication = null;
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "Bimwright.Nwd.Toast"
                };
                _thread.SetApartmentState(ApartmentState.STA);
                _thread.Start();
                started.Wait(TimeSpan.FromSeconds(5));
                _usesDedicatedThread = startupError == null && _dispatcher != null;

                if (startupError != null)
                    _dispatcher = null;

            }
        }

        /// <summary>
        /// .NET Framework puts the process-wide SystemEvents window on the first subscriber's thread when that thread
        /// is STA. The fallback thread ends with the toast, and display events would then stop for all of Navisworks.
        /// A first subscriber that is not STA makes SystemEvents run its own thread instead.
        /// </summary>
        private static void KeepSystemEventsOffThisThread()
        {
            var subscriber = new Thread(() =>
            {
                EventHandler none = (_, __) => { };
                try
                {
                    SystemEvents.DisplaySettingsChanged += none;
                    SystemEvents.DisplaySettingsChanged -= none;
                }
                catch { } // The manager's own subscription reports the failure.
            }) { IsBackground = true };
            subscriber.Start();
            subscriber.Join();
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

        public void Shutdown()
        {
            try
            {
                var historyDispatcher = _dispatcher ?? _hostDispatcher;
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
            // Close windows before flipping the shutdown flag so DismissAll can still run.
            DismissAll(synchronous: true);

            lock (_lock)
            {
                _shutdownRequested = true;
            }

            // No manager can be created past the flag. Release its process-wide display subscription even when the
            // dispatcher is already shutting down; Dispose is safe from any thread and may run twice.
            _manager?.Dispose();

            if (!_usesDedicatedThread)
                return;

            var dispatcher = _dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted)
                return;

            try
            {
                dispatcher.InvokeShutdown();
            }
            catch
            {
                // Best-effort shutdown during Navisworks exit.
            }

            var thread = _thread;
            if (thread != null && thread.IsAlive)
                thread.Join(TimeSpan.FromSeconds(2));
        }

        private McpToastManager CreateManager(Dispatcher dispatcher)
        {
            return new McpToastManager(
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
                onOpenSettings: () => _openSettings?.Invoke());
        }

        private void PostToManager(Action<McpToastManager> action)
        {
            var dispatcher = _dispatcher;
            var manager = _manager;
            if (dispatcher == null || manager == null || dispatcher.HasShutdownStarted)
                return;

            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                // Navisworks' dispatcher outlives this host, so work queued before Shutdown still runs after it.
                if (_shutdownRequested)
                    return;
                try
                {
                    action(manager);
                }
                catch (Exception)
                {
                }
            }));
        }
    }
}
