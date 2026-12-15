#nullable disable
using System;
using System.Windows;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Reports.Model;
using Bimwright.Nwd.Shared.Reports.Presentation;
using Bimwright.Nwd.Shared.Reports.Views;

namespace Bimwright.Nwd.Shared.Reports.Host
{
    /// <summary>
    /// The Reports window (shared with rvt-mcp, dwg-mcp and ipt-mcp) in Navisworks: one read-only window on the
    /// History window's UI thread (<see cref="ReportsHost"/>), opened from the Status window or a toast report row.
    /// Closing hides it; unloading the plug-in closes it. Navisworks pushes the open document title and the theme.
    /// The window takes the toast's Light/Dark preference (Q11-Toast: one toastTheme for both).
    /// </summary>
    internal sealed class NwdReportsModule
    {
        private const string WindowKey = "reports";
        private readonly ReportsHost _host;
        private readonly string _directory;
        private readonly bool _persistState;
        private readonly Func<IntPtr> _navisworksWindow;
        private readonly Func<ReportHostStatus> _hostStatus;
        private volatile ActiveDocumentIdentity _active;
        private volatile string _theme;
        private volatile NwdReportsRuntime _runtime;   // UI thread creates it; any thread reads it
        private ReportsViewModel _viewModel;           // UI thread only
        private ReportsWindow _window;                 // UI thread only

        /// <param name="persistState">Read and write <c>reportsWindow</c> and <c>toastTheme</c> in the settings file.</param>
        public NwdReportsModule(ReportsHost host, string directory, Func<IntPtr> navisworksWindow,
            Func<ReportHostStatus> hostStatus, bool persistState = true)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _directory = directory ?? throw new ArgumentNullException(nameof(directory));
            _persistState = persistState;
            _navisworksWindow = navisworksWindow;
            _hostStatus = hostStatus ?? throw new ArgumentNullException(nameof(hostStatus));
            _theme = persistState ? PluginSettings.LoadToastTheme() : PreferenceValues.DefaultToastTheme;
        }

        /// <summary>True once the window exists (shown or hidden); Navisworks then keeps its document current.</summary>
        public bool IsOpen => _runtime != null;

        /// <summary>Any thread: show the window, at <paramref name="reportId"/> when given.</summary>
        public void ShowOrFocus(string reportId = null)
        {
            _host.ShowOrFocus(WindowKey, () => Create(reportId), window =>
            {
                (window as ReportsWindow)?.SetDarkTheme(IsDark);
                _runtime?.RefreshHostStatus();
                if (!string.IsNullOrEmpty(reportId)) _viewModel?.ShowReport(reportId);
            });
        }

        /// <summary>Any thread: the toastTheme preference ("light" | "dark"); an open window re-themes at once.</summary>
        public void SetTheme(string theme)
        {
            _theme = PreferenceValues.ToastTheme(theme);
            if (_runtime == null) return;
            _host.Post(() => _window?.SetDarkTheme(IsDark));
        }

        private bool IsDark => PreferenceValues.ResolveToastDark(_theme);

        /// <summary>Navisworks' thread: the open document's title (what recorded writes name) and path.</summary>
        public void SetActiveDocument(string title, string path)
        {
            var next = string.IsNullOrEmpty(title) && string.IsNullOrEmpty(path)
                ? null : new ActiveDocumentIdentity
                {
                    Token = title,
                    Title = title,
                    Path = string.IsNullOrEmpty(path) ? null : path,
                    MatchName = ReportMatchName.ForDocument(title, path)
                };
            _active = next;
            _runtime?.SetActiveDocument(next);
        }

        private Window Create(string reportId)
        {
            var runtime = new NwdReportsRuntime(_directory, Dispatcher.CurrentDispatcher, _hostStatus, _active, _persistState);
            var state = _persistState ? PluginSettings.LoadReportsWindow() : new ReportsWindowState();
            var viewModel = new ReportsViewModel(runtime, new NoReportNavigation(),
                state.Mode == ReportsWindowMode.Compact ? DisplayMode.Compact : DisplayMode.Wide);
            var window = new ReportsWindow(viewModel, state, SaveState, new ReportsScreen(_navisworksWindow), IsDark);
            window.Closed += (_, _) =>
            {
                _runtime = null;
                _viewModel = null;
                _window = null;
                viewModel.Dispose();
                runtime.Dispose();
            };
            _runtime = runtime;
            _viewModel = viewModel;
            _window = window;
            if (!string.IsNullOrEmpty(reportId)) viewModel.ShowReport(reportId);
            return window;
        }

        private void SaveState(ReportsWindowState state)
        {
            if (_persistState && !PluginSettings.SaveReportsWindow(state))
                System.Diagnostics.Trace.WriteLine("[nwd-mcp] Reports: the window state could not be saved.");
        }
    }
}
