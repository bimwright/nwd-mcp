using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Bimwright.Nwd.Shared.Reports.Host
{
    /// <summary>
    /// Shows the Reports window on the UI thread nwd-mcp's History window uses: the toast's dispatcher, which is
    /// Navisworks' own (ipt-mcp's History host runs a second STA; Navisworks owns Application.Current, and a window on
    /// a second STA thread there is unstable, see <c>McpToastHost.EnsureStarted</c>). One window per key;
    /// <see cref="ShowOrFocus"/> and <see cref="Post"/> are safe from any thread.
    /// </summary>
    internal sealed class ReportsHost
    {
        private readonly Dispatcher _dispatcher;
        private readonly Dictionary<string, Window> _windows = new Dictionary<string, Window>(StringComparer.Ordinal);

        public ReportsHost(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        }

        /// <summary>Posts <paramref name="action"/> onto the Reports UI thread; safe from any thread.</summary>
        public void Post(Action action)
        {
            if (action == null || _dispatcher.HasShutdownStarted) return;
            try { _dispatcher.BeginInvoke(action); } catch { }
        }

        /// <summary>
        /// One window per <paramref name="key"/> on this thread. An open window is shown and
        /// brought forward after <paramref name="reuse"/> runs on it; otherwise <paramref name="factory"/> makes it.
        /// </summary>
        public void ShowOrFocus(string key, Func<Window> factory, Action<Window>? reuse)
        {
            Post(() =>
            {
                try
                {
                    if (!_windows.TryGetValue(key, out var window) || !window.IsLoaded)
                    {
                        window = factory();
                        _windows[key] = window;
                        var created = window;
                        window.Closed += (_, _) => { if (_windows.TryGetValue(key, out var w) && ReferenceEquals(w, created)) _windows.Remove(key); };
                        window.Show();
                        return;
                    }
                    reuse?.Invoke(window);
                    if (!window.IsVisible) window.Show();
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                catch { }
            });
        }

        /// <summary>Called when the plug-in unloads. Bounded wait: never hangs Navisworks' shutdown.</summary>
        public void Shutdown()
        {
            try
            {
                if (_dispatcher.CheckAccess()) CloseAll();
                else if (!_dispatcher.HasShutdownStarted)
                    _dispatcher.Invoke(CloseAll, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(3));
            }
            catch { }
        }

        private void CloseAll()
        {
            foreach (var window in new List<Window>(_windows.Values))
                try
                {
                    // The Reports window only hides on Close; shutdown saves its state and closes it for real.
                    if (window is Bimwright.Nwd.Shared.Reports.Views.ReportsWindow reports) reports.CloseForShutdown();
                    else window.Close();
                }
                catch { }
            _windows.Clear();
        }
    }
}
