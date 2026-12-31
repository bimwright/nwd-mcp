#nullable disable
using System;
using System.Runtime.InteropServices;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Logging;

namespace Bimwright.Nwd.Shared.Views.Toast
{
    /// <summary>
    /// Adapts finished tool calls to the activity state machine. The notifier never
    /// constructs a window. ActivityAggregator is the source of truth for the card.
    /// </summary>
    public sealed class McpToastNotifier
    {
        private readonly McpToastHost _host;
        private readonly ActivityAggregator _activity;
        private readonly Func<bool> _isEnabled;
        private readonly DailyReadyNotice _ready;
        private IntPtr _ownerHwnd;

        /// <param name="ready">Keeps the day of the ready card; null uses the user's own state file.</param>
        internal McpToastNotifier(McpToastHost host, Func<bool> isEnabled, DailyReadyNotice ready = null)
        {
            _ready = ready ?? new DailyReadyNotice();
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _activity = host.Aggregator;
            if (isEnabled == null) throw new ArgumentNullException(nameof(isEnabled));
            // "Pause for today" silences every card, errors included, until local midnight (FC-TST-04).
            _isEnabled = () => isEnabled() && !ToastSnooze.IsActive();
            _host.SetFrameUsableProvider(IsOwnerFrameUsable);
            _host.SetPauseHandlers(ToastSnooze.IsActive, SetPausedFromCard);
        }

        /// <summary>
        /// Agent of the MCP call about to run, from the gateway's clientInfo.name ("claude-code" -> "Claude").
        /// A gateway that sends no name clears it, so the title never shows a stale agent (FC-TST-03).
        /// </summary>
        public void SetAgent(string clientName) => _host.SetAgentName(AgentDisplayName.For(clientName));

        /// <summary>Status window "Pause for today": saved for every Navisworks on this computer; the open card closes now.</summary>
        public bool PauseForToday()
        {
            var saved = ToastSnooze.PauseForToday();
            if (_activity.Reset())
                _host.Post(manager => manager.Render());
            return saved;
        }

        /// <summary>Ends a pause early (Status window, or the Toasts button while paused) and confirms it on a card.</summary>
        public bool ResumeFromPause()
        {
            var saved = ToastSnooze.Resume();
            OnToastEnabledChanged(true, saved);
            return saved;
        }

        /// <summary>
        /// The expanded card's Pause / Resume: saved for every Navisworks on this computer. The open card stays, so a
        /// mis-click can be undone with Resume; while paused, new results do not reach it. Returns the resulting state.
        /// </summary>
        private bool SetPausedFromCard(bool paused)
        {
            // A failed save leaves the state unchanged, so the button keeps its label.
            if (paused) ToastSnooze.PauseForToday(); else ToastSnooze.Resume();
            return ToastSnooze.IsActive();
        }

        public void SetOwnerHandle(IntPtr hwnd)
        {
            _ownerHwnd = hwnd;
            _host.SetOwnerHandle(hwnd);
        }

        public ToastPositionOptions PositionOptions => _host.PositionOptions;
        public void SetPositionOptions(ToastPositionOptions options) => _host.SetPositionOptions(options);
        public event Action<bool> PositionSaved
        {
            add { _host.PositionSaved += value; }
            remove { _host.PositionSaved -= value; }
        }

        public bool ShowBranding => _host.ShowBranding;
        public ActivityHistory History => _host.History;
        public McpSessionLog SessionLog => _host.SessionLog;
        public void ShowHistory() => _host.ShowHistory();
        public void RecordSessionCall(McpCallEntry entry) => _host.RecordSessionCall(entry);

        public void SetShowBranding(bool show) => _host.SetShowBranding(show);

        /// <summary>A report row of the expanded card opens that report (the host opens the Reports window).</summary>
        public void SetReportOpenHandler(Action<string> handler) => _host.SetReportOpenHandler(handler);

        /// <summary>The expanded card's footer gear opens the toast settings; the card stays open.</summary>
        public void SetSettingsOpenHandler(Action handler) => _host.SetSettingsOpenHandler(handler);

        /// <summary>Current frosted glass background opacity percentage (50-100, step 2).</summary>
        public int GlassOpacity => _host.GlassOpacity;

        /// <summary>
        /// Applies <paramref name="opacityPercent"/> immediately. When <paramref name="showPreview"/> is true,
        /// either updates an already-visible card in place (re-arming its timer) or opens a short preview toast
        /// so the user can judge the translucency live over Navisworks while adjusting the Status slider.
        /// </summary>
        public void SetGlassOpacity(int opacityPercent, bool showPreview = false)
        {
            var normalized = PreferenceValues.ToastOpacityPercent(opacityPercent);
            _host.SetGlassOpacity(normalized);
            if (!showPreview)
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                StatusText("settings.toast.opacity", "Glass opacity"),
                _host.GlassOpacity + "%");
            ShowPreview(localize);
        }

        /// <summary>Current toast glass theme preference ("light" or "dark").</summary>
        public string ToastTheme => _host.ToastTheme;

        /// <summary>
        /// Applies <paramref name="theme"/> immediately. When <paramref name="showPreview"/> is true,
        /// updates an open card in place or opens a short preview capsule so the user sees Dark Smoked vs
        /// Sculpted Light directly over Navisworks.
        /// </summary>
        public void SetToastTheme(string theme, bool showPreview = false)
        {
            var normalized = PreferenceValues.ToastTheme(theme);
            _host.SetToastTheme(normalized);
            if (!showPreview)
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                StatusText("settings.toast.theme", "Appearance"),
                ToastThemeLabel(_host.ToastTheme));
            ShowPreview(localize);
        }

        private void ShowPreview(Func<ActivityStatusText> localize)
        {
            if (_activity.IsShowingStatus)
            {
                var copy = localize();
                if (_activity.UpdateVisibleStatus(copy.Title, copy.Body, 4, localize))
                    _host.Post(manager => manager.Render());
                return;
            }
            if (_activity.HasVisibleCard)
            {
                _activity.RearmVisible();
                return;
            }
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 4, allowWhenDisabled: true, statusTextProvider: localize);
        }

        private static string ToastThemeLabel(string theme)
        {
            return PreferenceValues.ResolveToastDark(theme)
                ? StatusText("settings.toast.theme.dark", "Dark")
                : StatusText("settings.toast.theme.light", "Light");
        }

        public int IdleSeconds => _host.IdleSeconds;

        /// <summary>Saves the duration and applies it from the next result. Not saved: false, and the previous one stays.</summary>
        public bool SetIdleSeconds(int seconds)
        {
            if (!PluginSettings.SaveToastIdleSeconds(seconds)) return false;
            _host.SetIdleSeconds(seconds);
            return true;
        }

        /// <summary>
        /// Card title, for example "Navisworks 2024" (applies to the next card), and the gateway name in the title of
        /// the History window, for example "nwd-mcp 2024".
        /// </summary>
        public void SetInstanceInfo(string info, string historyInfo) => _host.SetInstanceIdentity(info, historyInfo);

        /// <summary>Navisworks' UI dispatcher, used only for the History window and session log (never for the card).</summary>
        public void SetHostDispatcher(System.Windows.Threading.Dispatcher dispatcher) =>
            _host.SetHostDispatcher(dispatcher);

        public void OnCompleted(
            string toolName,
            string resultJson,
            bool success,
            string errorMessage,
            string toolDescription)
        {
            var vm = ToastContentBuilder.BuildCompleted(
                toolName,
                resultJson,
                success,
                errorMessage,
                toolDescription);

            _host.History.Record(vm);
            if (!_isEnabled()) return;

            var imagePath = ToastContentBuilder.IsSafeImagePath(vm.ThumbnailPath) ? vm.ThumbnailPath : null;
            // A saved agent report keeps its id on its row, which opens it in the Reports window.
            Record(vm.Title, vm.Body, vm.Success, vm.Success && imagePath != null, imagePath, vm.DurationMs,
                ToastReportRoute.ReportIdFrom(toolName, vm.Success, resultJson));
        }

        /// <summary>"nwd-mcp is ready" in the first Navisworks session of the day; see <see cref="DailyReadyNotice"/>.</summary>
        public void ShowReadyOncePerDay(string host, bool mcpRunning)
        {
            if (!_ready.ShouldShow(mcpRunning, IsOwnerFrameUsable(), _isEnabled))
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(L.T("toast.connected.summary"), host);
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, DailyReadyNotice.Seconds, statusTextProvider: localize);
        }

        /// <summary>One-shot connection confirmation. Does not cover an open activity card.</summary>
        public void OnClientConnected(string connectionInfo)
        {
            if (!_isEnabled())
                return;

            Func<ActivityStatusText> localize = () => new ActivityStatusText(
                L.T("toast.connected.title"),
                string.IsNullOrWhiteSpace(connectionInfo)
                    ? L.T("toast.connected.summary")
                    : L.T("toast.connected.summary") + " · " + connectionInfo);
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 6, statusTextProvider: localize);
        }

        /// <summary>
        /// Shared command/Settings transition. Turning off clears activity first and
        /// then shows exactly one status card.
        /// </summary>
        /// <summary>
        /// Branding changed for this session, but the file could not be written. Does not cover an open activity card.
        /// </summary>
        public void OnPreferenceSaveFailed()
        {
            ShowStatus(
                StatusText("settings.toast.brand", "Show branding"),
                StatusText(
                    "toast.status.saveFailed",
                    "Preference could not be saved; this session is still using the new state."),
                3);
        }

        public void OnToastEnabledChanged(bool enabled, bool persisted = true)
        {
            var resetRequestedRender = _activity.Reset();
            Func<ActivityStatusText> localize = enabled
                ? (Func<ActivityStatusText>)(() => new ActivityStatusText(
                    StatusText("toast.status.enabled", "Toast notifications enabled"),
                    StatusSummary("toast.status.enabled.summary", "New activity will appear here.", persisted)))
                : () => new ActivityStatusText(
                    StatusText("toast.status.disabled", "Toast notifications disabled"),
                    StatusSummary("toast.status.disabled.summary", "New activity is hidden until toast notifications are enabled.", persisted));
            var initial = localize();
            ShowStatus(initial.Title, initial.Body, 3, allowWhenDisabled: true, statusTextProvider: localize);
            if (resetRequestedRender)
                _host.Post(manager => manager.Render());
        }

        public void FlushPendingIfUsable()
        {
            if (_activity.FlushIfUsable(IsOwnerFrameUsable()))
                _host.Post(manager => manager.Render());
        }

        public void DismissAll()
        {
            _host.DismissAll(synchronous: false);
        }

        public void Shutdown()
        {
            _activity.Reset();
            _host.Shutdown();
        }

        private void Record(string title, string body, bool success, bool hasImage, string imagePath, long? durationMs,
            string reportId = null)
        {
            if (_activity.RecordResult(title, body, success, hasImage, IsOwnerFrameUsable(), imagePath, durationMs, reportId))
                _host.Post(manager => manager.ScheduleRender());
        }

        private void ShowStatus(string title, string body, int seconds, bool allowWhenDisabled = false,
            Func<ActivityStatusText> statusTextProvider = null)
        {
            if (!allowWhenDisabled && !_isEnabled())
                return;
            if (_activity.ShowStatus(title, body, seconds, statusTextProvider))
                _host.Post(manager => manager.Render());
        }

        private static string StatusText(string key, string fallback)
        {
            var value = L.T(key);
            return string.IsNullOrWhiteSpace(value) || string.Equals(value, key, StringComparison.Ordinal)
                ? fallback
                : value;
        }

        private static string StatusSummary(string key, string fallback, bool persisted)
        {
            var summary = StatusText(key, fallback);
            if (persisted)
                return summary;
            var warning = StatusText(
                "toast.status.saveFailed",
                "Preference could not be saved; this session is still using the new state.");
            return summary + " · " + warning;
        }

        private bool IsOwnerFrameUsable()
        {
            var hwnd = _ownerHwnd;
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
                return true;
            return IsWindowVisible(hwnd) && !IsIconic(hwnd) && IsWindowEnabled(hwnd);
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}
