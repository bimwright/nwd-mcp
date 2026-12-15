using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Config;
using Bimwright.Nwd.Shared.Reports;
using Bimwright.Nwd.Shared.Reports.Host;
using Bimwright.Nwd.Shared.Reports.Model;
using Bimwright.Nwd.Shared.Reports.Presentation;
using Bimwright.Nwd.Shared.Reports.Storage;
using Bimwright.Nwd.Shared.Reports.Views;
using Newtonsoft.Json.Linq;

/// <summary>
/// The read-only Reports window (ported from ipt-mcp) over the report files the nwd-mcp server saves: a toast report
/// row or the Status window opens it, it follows new saves, keeps its state in settings.json (reportsWindow) and takes
/// the toast's Light/Dark preference (Q11-Toast). Navisworks is replaced by a document title and a host status.
/// </summary>
internal static class ReportsWindowTests
{
    private const string Older = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Newer = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Newest = "cccccccccccccccccccccccccccccccc";
    private const string Other = "dddddddddddddddddddddddddddddddd";

    internal static void Run()
    {
        InFolder(CheckOpensFiltersFollowsSavesAndDeletes);
        InFolder(CheckThemeSwitchesLiveAndKeepsTheSelection);
        InFolder(CheckModuleKeepsOneWindowThemesItAndSavesItsState);
        InFolder(CheckShareImportDragDropAndDarkDialog);
    }

    private static void InFolder(Action<string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-reports-window-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previousPath = PluginSettings.FilePathOverride;
        try
        {
            PluginSettings.FilePathOverride = Path.Combine(directory, "settings.json");
            test(directory);
        }
        finally
        {
            PluginSettings.FilePathOverride = previousPath;
            try { Directory.Delete(directory, true); } catch { }
        }
    }

    private static string Save(string directory, string stamp, string id, string task, string outcome, int calls,
        string document = "Plant.nwd")
    {
        var report = new JObject
        {
            ["schema"] = 1, ["report_id"] = id, ["task_id"] = task, ["outcome"] = outcome, ["summary"] = "Summary " + task,
            ["body"] = "## Checked\n- **Level 2** ducts hidden\n\n| Set | Items |\n|---|---|\n| Ducts | 24 |",
            ["agent_reported"] = true, ["source"] = new JObject { ["target_id"] = "navisworks-2027-1" },
            ["calls"] = new JArray(Enumerable.Range(0, calls).Select(i => new JObject
                { ["tool"] = "nwd_hide_items", ["document_title"] = document, ["utc"] = "2026-12-10T08:00:00.0000000Z" })),
            ["calls_truncated"] = false, ["created_utc"] = "2026-12-10T08:00:00.0000000Z", ["updated_utc"] = "2026-12-10T08:00:00.0000000Z",
        };
        var path = Path.Combine(directory, stamp + "-" + id + ".json");
        File.WriteAllText(path, report.ToString());
        return path;
    }

    private static ReportHostStatus Status() => new ReportHostStatus(4242, true, "TCP:127.0.0.1:50123");

    /// <summary>A toast report row, then the Status window: the window opens at a report, lists the open
    /// document's reports, follows new saves without a click and deletes only after a confirmation.</summary>
    private static void CheckOpensFiltersFollowsSavesAndDeletes(string directory)
    {
        Save(directory, "20261210T080000000Z", Older, "older", "failed", 2);
        Save(directory, "20261210T090000000Z", Newer, "newer", "completed", 0);
        Save(directory, "20261210T093000000Z", Other, "other", "completed", 1, "Site.nwf");
        var runtime = new NwdReportsRuntime(directory, Dispatcher.CurrentDispatcher, Status,
            new ActiveDocumentIdentity { Token = "Plant.nwd", Title = "Plant.nwd" });
        var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
        ReportsWindowState saved = null;
        var window = new ReportsWindow(vm, new ReportsWindowState(), state => saved = state, new ReportsScreen(() => IntPtr.Zero));
        try
        {
            window.Show();
            vm.ShowReport(Older);
            Check(PumpUntil(() => vm.SelectedReport?.ReportId == Older, 5000), "The window must open at the clicked report.");
            Check(vm.Filter == ReportFilter.ActiveDrawing, "A report of the open document must open on the open-document filter.");
            // Its own document's report and the one that recorded no document; not Site.nwf's.
            Check(vm.Reports.Select(r => r.ReportId).SequenceEqual(new[] { Newer, Older }),
                "The open-document filter must list the open document's reports and the ones without a document.");
            Pump(200);
            var shown = Text(window);
            foreach (var expected in new[] { "Summary older", "Failed", "Self-reported by the agent", "Level 2",
                         "Recorded writes (2)", "nwd_hide_items", "Open document" })
                Check(shown.Contains(expected), "The report view must show '" + expected + "'.");
            Check(!shown.Contains("**"), "The report body must render Markdown, not show it raw.");

            vm.ShowReport(Other);                                            // a toast row for another document's report
            Check(PumpUntil(() => vm.SelectedReport?.ReportId == Other, 5000), "A report of another document must open too.");
            Check(vm.Filter == ReportFilter.All && vm.Reports.Count == 3, "Opening another document's report must show all reports.");

            var newest = Save(directory, "20261210T100000000Z", Newest, "newest", "cancelled", 1);
            Check(PumpUntil(() => vm.Reports.Count == 4, 5000), "A report saved while the window is open must appear without a click.");
            Check(vm.SelectedReport?.ReportId == Other, "A new save must keep the reader's selection.");

            vm.SelectedReport = vm.Reports.Single(r => r.ReportId == Newest);
            vm.DeleteCommand.Execute(null);
            Check(File.Exists(newest) && vm.DeleteLabel == "Confirm?", "The first delete click must only ask.");
            vm.DeleteCommand.Execute(null);
            Check(!File.Exists(newest) && vm.StatusText == "Report deleted.", "The confirmed delete must remove the file.");
            Check(PumpUntil(() => vm.Reports.Count == 3, 5000), "A deleted report must leave the list.");

            window.Close();                                                  // closing hides and saves the state
            Check(!window.IsVisible && saved != null, "Closing must hide the window and save its state.");
        }
        finally
        {
            window.CloseForShutdown();
            vm.Dispose();
            runtime.Dispose();
        }
        Console.WriteLine("PASS: Reports window opens at a report, filters by the open document, follows saves and confirms deletes");
    }

    /// <summary>Q11-Toast: one toastTheme preference themes the Reports window too, live, without losing the
    /// reader's place; a mode switch keeps the theme.</summary>
    private static void CheckThemeSwitchesLiveAndKeepsTheSelection(string directory)
    {
        Save(directory, "20261210T080000000Z", Older, "older", "failed", 2);
        Save(directory, "20261210T090000000Z", Newer, "newer", "completed", 0);
        var runtime = new NwdReportsRuntime(directory, Dispatcher.CurrentDispatcher, Status,
            new ActiveDocumentIdentity { Token = "Plant.nwd", Title = "Plant.nwd" });
        var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
        var window = new ReportsWindow(vm, new ReportsWindowState(), _ => { }, new ReportsScreen(() => IntPtr.Zero));
        try
        {
            window.Show();
            vm.ShowReport(Older);
            Check(PumpUntil(() => vm.SelectedReport?.ReportId == Older, 5000), "The window must open at the report.");
            Check(!window.IsDarkTheme && ColorOf(window.Background) == Colors.White
                && ReferenceEquals(ReportsStyles.DictionaryFor(ReportsPalette.Light), window.Resources.MergedDictionaries.Single()),
                "Light must be the default theme.");

            window.SetDarkTheme(true);
            Pump(100);
            var wide = window.View as ReportsWideView;
            var brand = window.TitleText.Inlines.OfType<Run>().Take(2).Select(r => ColorOf(r.Foreground)).ToArray();
            Check(window.IsDarkTheme && ColorOf(window.Background) == ReportsPalette.Dark.Surface.Color
                && ReferenceEquals(ReportsStyles.DictionaryFor(ReportsPalette.Dark), window.Resources.MergedDictionaries.Single())
                && wide != null
                && ColorOf(wide.Body.Foreground) == ReportsPalette.Dark.Text.Color
                && ColorOf(wide.SummaryText.Foreground) == ReportsPalette.Dark.Text.Color
                && brand.SequenceEqual(new[] { ReportsPalette.Dark.BrandBim.Color, ReportsPalette.Dark.BrandWright.Color })
                && ColorOf(window.StatusBar.Background) == ReportsPalette.Dark.Status(ReportStatusTone.Neutral).Background.Color,
                "Dark must re-theme the open window, its body, title and status bar.");
            Check(vm.SelectedReport?.ReportId == Older, "A theme change must keep the reader's selection.");

            window.SetDarkTheme(true);                                       // the same theme again changes nothing
            Check(ReferenceEquals(wide, window.View), "Applying the same theme again must not rebuild the view.");

            vm.Mode = DisplayMode.Compact;                                   // a mode switch keeps the theme
            Check(PumpUntil(() => window.View is ReportsCompactView, 5000), "The compact view did not open.");
            Check(ColorOf(((ReportsCompactView)window.View).Feed.Background) == ReportsPalette.Dark.Feed.Color,
                "A mode switch must keep the dark theme.");

            window.SetDarkTheme(false);
            Pump(100);
            Check(!window.IsDarkTheme && ColorOf(window.Background) == Colors.White
                && ColorOf(((ReportsCompactView)window.View).Feed.Background) == ReportsPalette.Light.Feed.Color
                && vm.SelectedReport?.ReportId == Older,
                "Light must re-theme the open window live and keep the selection.");
        }
        finally
        {
            window.CloseForShutdown();
            vm.Dispose();
            runtime.Dispose();
        }
        Console.WriteLine("PASS: Reports window switches Light/Dark live, keeps the selection and keeps the theme across modes");
    }

    /// <summary>
    /// The module behind the toast report rows and the Status window, on the toast's own dispatcher: one window that
    /// Close only hides, opened in the saved theme (a legacy "auto" reads as Light, Q11-Toast) and re-themed live,
    /// with its state saved to reportsWindow next to the other preferences when the plug-in shuts down.
    /// </summary>
    private static void CheckModuleKeepsOneWindowThemesItAndSavesItsState(string directory)
    {
        Save(directory, "20261210T080000000Z", Older, "older", "completed", 1);
        Save(directory, "20261210T090000000Z", Newer, "newer", "completed", 0);
        File.WriteAllText(PluginSettings.FilePathOverride, "{\"unrelated\":5}");
        Check(PluginSettings.SaveToastTheme("dark"), "The theme could not be saved.");
        var host = new ReportsHost(Dispatcher.CurrentDispatcher);
        try
        {
            var module = new NwdReportsModule(host, directory, () => IntPtr.Zero, Status);
            module.SetActiveDocument("Plant.nwd", null);
            ReportsWindow Window() => Field<ReportsWindow>(module, "_window");
            string Selected() => Field<ReportsViewModel>(module, "_viewModel")?.SelectedReport?.ReportId;

            Check(!module.IsOpen, "The module must not open a window before it is asked.");
            module.ShowOrFocus(Older);
            Check(PumpUntil(() => Selected() == Older, 5000), "The module must open the window at the report.");
            var first = Window();
            Check(first.IsVisible && first.IsDarkTheme && module.IsOpen, "The window must open visible in the saved dark theme.");

            first.Close();                                                   // the close button only hides it
            Pump(50);
            module.ShowOrFocus(Newer);
            Check(PumpUntil(() => Selected() == Newer, 5000), "Reopening must move to the next report.");
            Check(ReferenceEquals(first, Window()) && first.IsVisible, "Reopening must reuse the one hidden window.");
            var status = Field<ReportsViewModel>(module, "_viewModel").HostStatus;
            Check(status.Pid == 4242 && status.Transport + ": " + status.Endpoint == "TCP: 127.0.0.1:50123",
                "The window must show the Navisworks process and its loopback endpoint.");

            module.SetTheme("light");
            Check(PumpUntil(() => !first.IsDarkTheme, 5000), "A theme change must re-theme the open window live.");
            module.SetTheme("dark");
            Check(PumpUntil(() => first.IsDarkTheme, 5000), "Dark must re-theme the open window live.");
            module.SetTheme("auto");                                         // legacy value: Light
            Check(PumpUntil(() => !first.IsDarkTheme, 5000), "A legacy auto theme must read as Light.");

            host.Shutdown();
            Pump(50);
            var root = JObject.Parse(File.ReadAllText(PluginSettings.FilePathOverride));
            var box = root["reportsWindow"] as JObject;
            Check(box != null && (string)box["mode"] == "wide" && (int)box["textScale"] == 100
                && (int)root["unrelated"] == 5 && (string)root["toastTheme"] == "dark",
                "Shutdown must save reportsWindow and keep the other preferences.");
            Check(!module.IsOpen && !first.IsVisible, "Shutdown must close the window.");
        }
        finally { host.Shutdown(); }   // a second call is a no-op
        Console.WriteLine("PASS: Reports module keeps one window, opens in the saved theme, re-themes live and saves reportsWindow");
    }

    /// <summary>BW-REPORT-001 RC-UI-01..04: Share/Copy/Delete bar, Import button, drag-drop over body, Shared/From chips, NoteBox and Dark dialog.</summary>
    private static void CheckShareImportDragDropAndDarkDialog(string directory)
    {
        Save(directory, "20261210T090000000Z", Newer, "newer", "completed", 1, "Plant.nwd");
        var runtime = new NwdReportsRuntime(directory, Dispatcher.CurrentDispatcher, Status,
            new ActiveDocumentIdentity { Token = "Plant.nwd", Title = "Plant.nwd", MatchName = "Plant" });
        var vm = new ReportsViewModel(runtime, new NoReportNavigation(), DisplayMode.Wide);
        var window = new ReportsWindow(vm, new ReportsWindowState(), null, new ReportsScreen(() => IntPtr.Zero));
        try
        {
            window.Show();
            Check(PumpUntil(() => vm.Reports.Count == 1, 5000), "Local report must load.");
            Check(window.AllowDrop, "ReportsWindow must accept dropped files.");
            var wide = (ReportsWideView)window.View;
            var actions = (Panel)wide.ShareButton.Parent;
            Check(actions.Children.IndexOf(wide.ShareButton) == 0
                && actions.Children.IndexOf(wide.CopyButton) == 1
                && actions.Children.IndexOf(wide.DeleteButton) == 2,
                "Action bar must be [Share] [Copy] [Delete].");
            Check(!wide.Body.AllowDrop, "ReportBodyView must disable AllowDrop so drops tunnel to ReportsWindow.");
            Check(window.ImportButton != null && window.ImportButton.IsEnabled, "Import button must be enabled in Wide mode.");

            // Export in Dark theme via ReportShareDialog (pinned snapshot, blank default From, Dark TextBoxes, no Recorded writes in file).
            window.SetDarkTheme(true);
            Pump(50);
            var exportedPath = Path.Combine(directory, "shared.bwreport");
            var dialog = window.CreateShareDialog();
            Check(dialog.FromBox.Text == "", "Share dialog From must default blank (RC-UI-01).");
            Check(ReferenceEquals(dialog.FromBox.Background, ReportsPalette.Dark.CardBackground)
                && ReferenceEquals(dialog.FromBox.Foreground, ReportsPalette.Dark.Text)
                && ReferenceEquals(dialog.NoteBox.Background, ReportsPalette.Dark.CardBackground)
                && ReferenceEquals(dialog.NoteBox.Foreground, ReportsPalette.Dark.Text),
                "Dark Share dialog TextBoxes must follow the Dark Smoked Glass palette.");
            dialog.FromBox.Text = "Lead Coordinator";
            dialog.NoteBox.Text = "Please review Level 3 clashes.";
            var exportTask = dialog.Export(exportedPath);
            dialog.Close();
            Check(PumpUntil(() => exportTask.IsCompleted, 5000), "Export must complete off the UI thread.");
            exportTask.GetAwaiter().GetResult();
            Check(File.Exists(exportedPath), "Export must write .bwreport file.");
            var exportedText = File.ReadAllText(exportedPath);
            Check(!exportedText.Contains("Recorded writes") && !exportedText.Contains("nwd_hide_items"),
                "Exported .bwreport must omit adapter-appended Recorded writes.");
            Check(PluginSettings.LoadReportsShareFrom() == "Lead Coordinator", "Export must remember From name.");

            // Drag & drop directly onto ReportBodyView (read-only RichTextBox) imports and selects the imported report.
            wide = (ReportsWideView)window.View;
            var over = NewDragEventArgs(DragDrop.PreviewDragOverEvent, wide.Body, new[] { exportedPath });
            wide.Body.RaiseEvent(over);
            Check(over.Handled && over.Effects == DragDropEffects.Copy, "PreviewDragOver over ReportBodyView must accept FileDrop.");
            var textPreview = NewDataDragEventArgs(DragDrop.PreviewDragOverEvent, wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
            wide.Body.RaiseEvent(textPreview);
            Check(!textPreview.Handled, "PreviewDragOver must leave non-file drags unhandled for child controls.");
            var textBubble = NewDataDragEventArgs(DragDrop.DragOverEvent, wide.Body, new DataObject(DataFormats.UnicodeText, "note"));
            wide.Body.RaiseEvent(textBubble);
            Check(textBubble.Handled && textBubble.Effects == DragDropEffects.None, "Bubbling DragOver must reject unhandled non-file drags.");
            var drop = NewDragEventArgs(DragDrop.PreviewDropEvent, wide.Body, new[] { exportedPath });
            wide.Body.RaiseEvent(drop);
            Check(drop.Handled, "PreviewDrop over ReportBodyView must handle FileDrop.");
            Check(PumpUntil(() => vm.SelectedDetail != null && vm.SelectedDetail.IsImported, 5000),
                "Dropped .bwreport must import and open.");
            Pump(150);
            var shown = Text(window);
            Check(shown.Contains("Shared") && shown.Contains("From Lead Coordinator") && shown.Contains("Please review Level 3 clashes."),
                "Wide mode must render Shared chip, From chip and plain-text sender note.");
            Check(vm.Filter == ReportFilter.ActiveDrawing,
                "Imported report matching open model by normalized filename must stay visible under Open document.");

            // Compact mode exposes Import, [Share] [Copy] [Delete], Shared chip and sender note.
            vm.Mode = DisplayMode.Compact;
            Pump(150);
            var compact = (ReportsCompactView)window.View;
            Check(window.ImportButton != null && window.ImportButton.IsEnabled, "Import must be enabled in Compact mode.");
            Check(compact.OpenBody != null && compact.OpenBody.ShareButton != null && compact.OpenBody.CopyButton != null && compact.OpenBody.DeleteButton != null,
                "Compact card must show Share, Copy and Delete.");
            var compactActions = (Panel)compact.OpenBody.ShareButton.Parent;
            Check(compactActions.Children.IndexOf(compact.OpenBody.ShareButton) == 0
                && compactActions.Children.IndexOf(compact.OpenBody.CopyButton) == 1
                && compactActions.Children.IndexOf(compact.OpenBody.DeleteButton) == 2,
                "Compact action bar must be [Share] [Copy] [Delete].");
            var compactShown = Text(compact.OpenBody);
            Check(compactShown.Contains("Shared") && compactShown.Contains("Please review Level 3 clashes."),
                "Compact card must render Shared chip and sender note.");
        }
        finally
        {
            window.CloseForShutdown();
            vm.Dispose();
            runtime.Dispose();
        }

        // Empty list: Import button stays visible and enabled; Share dialog disables Export (RC-UI-02).
        var emptyDir = Path.Combine(directory, "empty");
        Directory.CreateDirectory(emptyDir);
        var emptyRuntime = new NwdReportsRuntime(emptyDir, Dispatcher.CurrentDispatcher, Status, null, persistState: false);
        var emptyVm = new ReportsViewModel(emptyRuntime, new NoReportNavigation(), DisplayMode.Wide);
        var emptyWindow = new ReportsWindow(emptyVm, new ReportsWindowState(), null, new ReportsScreen(() => IntPtr.Zero));
        try
        {
            emptyWindow.Show();
            Pump(100);
            Check(emptyWindow.ImportButton != null && emptyWindow.ImportButton.IsVisible && emptyWindow.ImportButton.IsEnabled,
                "Import button must stay visible and enabled when the list is empty.");
            var emptyDialog = emptyWindow.CreateShareDialog();
            Check(!emptyDialog.ExportButton.IsEnabled, "Share dialog must disable Export when no report is selected.");
            emptyDialog.Close();
        }
        finally
        {
            emptyWindow.CloseForShutdown();
            emptyVm.Dispose();
            emptyRuntime.Dispose();
        }
        Console.WriteLine("PASS: Reports Share, Import, drag-drop over body, Dark Share dialog and Compact chips");
    }

    private static DragEventArgs NewDragEventArgs(RoutedEvent routedEvent, DependencyObject target, string[] files) =>
        NewDataDragEventArgs(routedEvent, target, new DataObject(DataFormats.FileDrop, files));

    private static DragEventArgs NewDataDragEventArgs(RoutedEvent routedEvent, DependencyObject target, IDataObject data)
    {
        var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Length == 5);
        var args = (DragEventArgs)ctor.Invoke(new object[]
        {
            data, DragDropKeyStates.None, DragDropEffects.Copy, target, new Point(10, 10)
        });
        args.RoutedEvent = routedEvent;
        args.Source = target;
        return args;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static Color ColorOf(Brush brush) => ((SolidColorBrush)brush).Color;

    private static T Field<T>(object owner, string name) =>
        (T)owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);

    /// <summary>Every text the window shows: text blocks and the report body document.</summary>
    private static string Text(DependencyObject root)
    {
        var text = new StringBuilder();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock block) text.AppendLine(block.Text);
            if (node is RichTextBox rich) text.AppendLine(new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return text.ToString();
    }

    private static bool PumpUntil(Func<bool> condition, int budgetMs)
    {
        var left = budgetMs;
        while (left > 0 && !condition())
        {
            var slice = Math.Min(50, left);
            Pump(slice);
            left -= slice;
        }
        return condition();
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
