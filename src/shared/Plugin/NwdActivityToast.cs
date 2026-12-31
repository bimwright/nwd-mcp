using System;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Presentation.Status;
using Bimwright.Nwd.Shared.Reports;
using Bimwright.Nwd.Shared.Reports.Host;
using Bimwright.Nwd.Shared.Reports.Presentation;
using Bimwright.Nwd.Shared.Transport;
using Bimwright.Nwd.Shared.Update;
using Bimwright.Nwd.Shared.Views;
using Bimwright.Nwd.Shared.Views.Toast;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Plugin;

/// <summary>
/// One activity card for the Navisworks session. A report row opens the Reports window; the footer gear opens
/// Status, where History and Reports are too.
/// </summary>
internal static class NwdActivityToast
{
    private static TcpTransportServer? _server;
    private static McpToastNotifier? _notifier;
    private static StatusWindow? _status;
    private static PluginOptions? _options;
    private static ClientPresence.State _presence;
    private static int _year;
    private static bool _enabled = true;
    private static IntPtr _owner;
    private static Dispatcher? _uiDispatcher;
    private static string? _reportsDirectory;
    private static NwdReportsModule? _reports;
    private static ReportsHost? _reportsHost;
    private static readonly int OwnPid = ReadOwnPid();

    public static bool Enabled => _enabled;

    /// <summary>"Pause for today" is active in every Navisworks on this computer.</summary>
    public static bool Paused => ToastSnooze.IsActive();

    /// <summary>Status window switch. Returns whether the choice was saved.</summary>
    public static bool SetPaused(bool paused)
    {
        var notifier = _notifier;
        if (notifier != null)
            return paused ? notifier.PauseForToday() : notifier.ResumeFromPause();
        return paused ? ToastSnooze.PauseForToday() : ToastSnooze.Resume();
    }
    public static void ShowHistoryWindow()
    {
        UpdateNoticeCoordinator.TriggerFromUi();
        _notifier?.ShowHistory();
    }

    /// <summary>
    /// Status window or a toast report row (that report): show the read-only Reports window over the reports the
    /// server saved. Made on first use, on the UI thread the History window uses.
    /// </summary>
    public static void ShowReportsWindow(string? reportId = null)
    {
        var dispatcher = _uiDispatcher;
        var directory = _reportsDirectory;
        if (dispatcher == null || directory == null || dispatcher.HasShutdownStarted)
            return;
        if (!dispatcher.CheckAccess())
        {
            try { dispatcher.BeginInvoke(new Action(() => ShowReportsWindow(reportId))); } catch { }
            return;
        }
        UpdateNoticeCoordinator.TriggerFromUi();
        if (_reports == null)
        {
            _reportsHost = new ReportsHost(dispatcher);
            _reports = new NwdReportsModule(_reportsHost, directory, () => _owner, ReportsHostStatus);
        }
        PushReportsDocument();
        _reports.ShowOrFocus(reportId);
    }

    /// <summary>Glass opacity of the toast (50-100 %, step 2; default 80).</summary>
    public static int GlassOpacity => _notifier?.GlassOpacity ?? PluginSettings.LoadToastOpacity();

    /// <summary>"light" (default) or "dark", for the toast and the Reports window (Q11-Toast).</summary>
    public static string ToastTheme => _notifier?.ToastTheme ?? PluginSettings.LoadToastTheme();

    /// <summary>Status window Appearance: re-themes the card (with a preview) and an open Reports window.</summary>
    public static void SetToastTheme(string theme)
    {
        var normalized = PreferenceValues.ToastTheme(theme);
        _notifier?.SetToastTheme(normalized, showPreview: true);
        _reports?.SetTheme(normalized);
    }

    public static bool ShowBranding => _notifier?.ShowBranding ?? PluginSettings.LoadShowBranding();

    public static ToastPositionOptions PositionOptions => _notifier?.PositionOptions ?? PluginSettings.LoadToastPosition();

    public static bool ApplyPosition(ToastPositionOptions options)
    {
        // Apply first: that cancels a pending drag-release save, which must not overwrite this choice.
        _notifier?.SetPositionOptions(options);
        return PluginSettings.SaveToastPosition(options);
    }

    /// <summary>Toast thread: the user dropped the card.</summary>
    private static void ReportPositionSaved(bool saved)
    {
        var status = _status;
        if (status != null && !status.Dispatcher.HasShutdownStarted)
            status.Dispatcher.BeginInvoke(new Action(() => status.OnCardMoved(saved)));
    }

    /// <param name="dataDirectory">The gateway's data folder; the server saves reports in its <c>reports</c> folder.</param>
    public static void Attach(TcpTransportServer server, PluginOptions options, string dataDirectory)
    {
        _server = server;
        _options = options;
        _year = options.NavisworksYear;
        _enabled = PluginSettings.LoadToastEnabled();
        _presence = default;
        _reportsDirectory = ReportFiles.DirectoryFor(dataDirectory);
        var host = new McpToastHost();
        _notifier = new McpToastNotifier(host, () => _enabled);
        _notifier.PositionSaved += ReportPositionSaved;
        _notifier.SetInstanceInfo(CardIdentity, HistoryIdentity);
        _notifier.SetReportOpenHandler(reportId => ShowReportsWindow(reportId));
        // The footer gear opens Status on Navisworks' thread; the card stays open.
        _notifier.SetSettingsOpenHandler(() => OnUiThread(() => ShowStatusWindow(toastTab: true)));
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher
                ?? Dispatcher.CurrentDispatcher;
            _uiDispatcher = dispatcher;
            _notifier.SetHostDispatcher(dispatcher);
        }
        catch
        {
        }
        server.CommandCompleted = OnCommandCompleted;
        server.SessionCallRecorded = entry => _notifier?.RecordSessionCall(entry);
        server.ClientNameSeen = name => _notifier?.SetAgent(name);
        TryAttachOwner();
    }

    public static void OnIdle()
    {
        var notifier = _notifier;
        if (notifier == null)
            return;

        notifier.SetInstanceInfo(CardIdentity, HistoryIdentity);
        TryAttachOwner();
        notifier.FlushPendingIfUsable();
        if (_reports?.IsOpen == true)
            PushReportsDocument();

        var server = _server;
        // Before the agent check, so that "Agent connected" replaces this card.
        notifier.ShowReadyOncePerDay(CardIdentity, server != null && server.Port > 0);
        var now = DateTime.UtcNow;
        var socketOpen = server != null && server.ActiveClientCount > 0;
        if (ClientPresence.Observe(ref _presence, now, socketOpen, server?.LastCommandUtc))
            notifier.OnClientConnected(server != null ? "port " + server.Port : null);
    }

    public static void Stop()
    {
        if (_server != null)
        {
            _server.CommandCompleted = null;
            _server.SessionCallRecorded = null;
            _server.ClientNameSeen = null;
        }
        try { _status?.Close(); } catch { }
        _status = null;
        _reports = null;
        try { _reportsHost?.Shutdown(); } catch { }
        _reportsHost = null;
        if (_notifier != null) _notifier.PositionSaved -= ReportPositionSaved;
        _notifier?.Shutdown();
        _notifier = null;
        _server = null;
    }

    public static void ToggleEnabled()
    {
        // While paused, the Toasts button ends the pause instead of turning toasts off.
        if (_enabled && Paused)
        {
            SetPaused(false);
            return;
        }
        ApplyEnabled(!_enabled);
    }

    /// <summary>Returns whether the choice was saved; it applies to this session either way.</summary>
    public static bool ApplyEnabled(bool enabled)
    {
        var persisted = PluginSettings.SaveEnableToast(enabled);
        // Turning toasts on means showing them now, so an active pause ends too.
        if (enabled && !ToastSnooze.ResumeIfPaused())
            persisted = false;
        _enabled = enabled;
        _notifier?.OnToastEnabledChanged(enabled, persisted);
        return persisted;
    }

    public static void ToggleBranding()
    {
        if (!_enabled)
            return;
        ApplyBranding(!ShowBranding);
    }

    /// <summary>Returns whether the choice was saved; it applies to this session either way.</summary>
    public static bool ApplyBranding(bool show)
    {
        if (!_enabled)
            return false;
        var persisted = PluginSettings.SaveShowBranding(show);
        _notifier?.SetShowBranding(show);
        if (!persisted)
            _notifier?.OnPreferenceSaveFailed();
        return persisted;
    }

    /// <summary>UI thread: the ribbon's Status button, or the gear of the toast card (which opens the Toast tab).</summary>
    public static void ShowStatusWindow(bool toastTab = false)
    {
        UpdateNoticeCoordinator.TriggerFromUi();
        if (_status != null)
        {
            if (_status.WindowState == WindowState.Minimized)
                _status.WindowState = WindowState.Normal;
            if (toastTab)
                _status.ShowToastTab();
            _status.Activate();
            return;
        }

        _status = new StatusWindow(new StatusRuntime());
        if (toastTab)
            _status.ShowToastTab();
        _status.Closed += (_, _) => _status = null;
        try
        {
            if (_owner != IntPtr.Zero)
                new WindowInteropHelper(_status).Owner = _owner;
        }
        catch
        {
        }
        _status.Show();
    }

    /// <summary>What the Status window reads and changes. UI thread.</summary>
    private sealed class StatusRuntime : IStatusRuntime
    {
        public StatusSnapshot Read() => new(
            _server?.TargetId ?? "",
            _server != null && _server.Port > 0,
            _server?.LastCommandUtc?.ToLocalTime(),
            _server?.Port ?? 0,
            _options?.EnableSendCode == true,
            _options?.ReadOnly == true,
            PluginSettings.FilePath,
            Enabled,
            PluginSettings.ToastSetByEnvironment,
            Paused,
            ShowBranding,
            ToastTheme,
            GlassOpacity,
            PositionOptions,
            _notifier?.IdleSeconds ?? PluginSettings.LoadToastIdleSeconds());

        public void ShowHistory() => ShowHistoryWindow();
        public void ShowReports() => ShowReportsWindow();
        public bool SetToastsOn(bool on) => ApplyEnabled(on);
        public bool SetPaused(bool paused) => NwdActivityToast.SetPaused(paused);
        public bool SetBranding(bool show) => ApplyBranding(show);

        public bool SetTheme(string theme)
        {
            SetToastTheme(theme);
            return PluginSettings.SaveToastTheme(theme);
        }

        public void PreviewOpacity(int percent) => _notifier?.SetGlassOpacity(percent, showPreview: true);
        public bool SaveOpacity(int percent) => PluginSettings.SaveToastOpacity(percent);
        public bool SetPosition(ToastPositionOptions position) => ApplyPosition(position);

        public bool SetIdleSeconds(int seconds)
        {
            if (!PluginSettings.SaveToastIdleSeconds(seconds))
                return false;
            _notifier?.SetIdleSeconds(seconds);
            return true;
        }
    }

    private static string CardIdentity => BrandAssets.HostName + " " + _year;
    private static string HistoryIdentity => BrandAssets.ProductName + " " + _year;

    private static void OnUiThread(Action action)
    {
        var dispatcher = _uiDispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            action();
            return;
        }
        if (!dispatcher.HasShutdownStarted)
            try { dispatcher.BeginInvoke(action); } catch { }
    }

    /// <summary>UI thread: the open document's title (what recorded writes name), so "Open document" filters by it.</summary>
    private static void PushReportsDocument()
    {
        try
        {
            var doc = NW.Application.ActiveDocument;
            if (doc == null || doc.IsClear)
            {
                _reports?.SetActiveDocument(null, null);
                return;
            }
            var path = doc.FileName;
            var title = doc.Title;
            _reports?.SetActiveDocument(string.IsNullOrEmpty(title) ? path : title, path);
        }
        catch
        {
        }
    }

    private static int ReadOwnPid()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.Id;
    }

    /// <summary>Any thread: process id and listener endpoint for the Reports window caption.</summary>
    private static ReportHostStatus ReportsHostStatus()
    {
        var server = _server;
        var port = server?.Port ?? 0;
        return new ReportHostStatus(OwnPid, server != null && port > 0,
            port > 0 ? "TCP:127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) : null);
    }

    private static void OnCommandCompleted(string command, string json, bool ok, string? error)
    {
        if (!ToastCommands.ShouldToast(command))
            return;
        _notifier?.OnCompleted(command, json, ok, error, null);
    }

    private static void TryAttachOwner()
    {
        try
        {
            var window = NW.Application.Gui?.MainWindow;
            var hwnd = window != null ? window.Handle : IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
                return;
            _owner = hwnd;
            _notifier?.SetOwnerHandle(hwnd);
        }
        catch
        {
        }
    }
}
