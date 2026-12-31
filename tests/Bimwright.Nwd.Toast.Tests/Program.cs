using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Views.Toast;

internal static class Program
{
    /// <summary>
    /// The checks raise their own mouse events and pass in the pointer position. Windows also reports the real pointer
    /// to a card that opens or moves under it, even when nobody touches the mouse, and a pointer that rests on the card
    /// opens it. Keep the real pointer out, so that a run does not depend on where it is.
    /// </summary>
    private static void IgnoreRealPointer()
    {
        const int wmMouseFirst = 0x0200, wmMouseLast = 0x020E;
        UIElement.IsHitTestVisibleProperty.OverrideMetadata(typeof(McpToastWindow), new UIPropertyMetadata(false));
        ComponentDispatcher.ThreadFilterMessage += (ref MSG message, ref bool handled) =>
            handled |= message.message >= wmMouseFirst && message.message <= wmMouseLast;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || (args[0] != "--demo" && args[0] != "--preview")) IgnoreRealPointer();
            if (args.Length == 1 && args[0] == "--delivery")
            {
                LiveDeliveryTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--own-thread")
            {
                ToastOwnThreadTests.Run();
                return 0;
            }
            if (args.Length > 0 && args[0] == "--settings")
            {
                StatusVisualTests.Run();
                StatusVisualTests.RunPause();
                StatusVisualTests.RunAppearance();
                StatusVisualTests.RunSync();
                StatusVisualTests.RunInput();
                StatusVisualTests.RunErrors();
                return 0;
            }
            if (args.Length > 0 && args[0] == "--history")
            {
                HistoryVisualTests.Run();
                return 0;
            }
            if (args.Length > 0 && args[0] == "--reports")
            {
                ReportsWindowTests.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ready-card")
            {
                ReadyCardChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--update-notice")
            {
                UpdateNoticeChecks.Run();
                return 0;
            }
            if (args.Length == 1 && args[0] == "--manager")
            {
                CheckSingleActivityCard();
                CheckStatusAndClickLifecycle();
                CheckPauseKeepsTheCard();
                CheckSettingsKeepsTheCard();
                return 0;
            }
            if (args.Length > 0 && (args[0] == "--demo" || args[0] == "--preview"))
                return ToastPreview.Run();
            if (args.Length == 2 && args[0] == "--capture")
                return ToastPreview.Capture(args[1]);
            CheckCardWidthAndFailureAccent();
            CheckCompactBody();
            CheckCompactLayout();
            CheckCountsShowOnlyInTheOpenCard();
            CheckNaNSafePlacement();
            CheckBrandingFollowsPreference();
            CheckIdentityRow();
            ReadyCardChecks.Run();
            CheckThumbnailRow();
            CheckSingleActivityCard();
            CheckStatusAndClickLifecycle();
            CheckPauseKeepsTheCard();
            CheckSettingsKeepsTheCard();
            HistoryVisualTests.Run();
            StatusVisualTests.Run();
            StatusVisualTests.RunPause();
            StatusVisualTests.RunAppearance();
            StatusVisualTests.RunSync();
            StatusVisualTests.RunInput();
            StatusVisualTests.RunErrors();
            ReportsWindowTests.Run();
            UpdateNoticeChecks.Run();
            LiveDeliveryTests.Run();
            Console.WriteLine("PASS: single-card activity manager and WPF guards");
            // Last: needs a process without a WPF Application, and then creates one.
            ToastOwnThreadTests.Run();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    /// <summary>
    /// BW-TOAST-006 (CP-01): the glass card is 300 DIP wide inside its transparent shadow margin, and a failed result
    /// keeps the neutral optical rim and draws its cross in crimson ink.
    /// </summary>
    private static void CheckCardWidthAndFailureAccent()
    {
        var ok = new ActivitySnapshot(1, false, 1, 0, 0, "List Layers", "Done", true, false);
        var window = new McpToastWindow(ok, null, null, null, null, null);
        try
        {
            var card = (Border)typeof(McpToastWindow)
                .GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
            if (Math.Abs(card.Width - 300) > 0.1)
                throw new Exception($"Card width must be 300 DIP, got {card.Width}.");
        }
        finally { window.CloseImmediate(); }

        var failed = new ActivitySnapshot(1, false, 0, 1, 0, "Hide Items", "no document", false, true);
        var bad = new McpToastWindow(failed, null, null, null, null, null);
        try
        {
            var root = (Border)typeof(McpToastWindow)
                .GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(bad);
            var mark = (ToastStatusMark)typeof(McpToastWindow)
                .GetField("_mark", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(bad);
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(root.DesiredSize));
            if (!ReferenceEquals(root.Background, McpToastTheme.OpticalRimBrush)
                || !ShowsOnly(mark, ToastPalette.Light, ToastEventKind.Error))
                throw new Exception("A failed result must keep the neutral rim and draw its cross in crimson ink.");
        }
        finally { bad.CloseImmediate(); }
        Console.WriteLine("PASS: card width 300 and crimson failure ink on the neutral rim");
    }

    private const double TickLength = 13.95, CrossLength = 20.93;

    /// <summary>Length of the mark's own strokes in one colour; the ring, the disc and the light do not count.</summary>
    private static double Ink(ToastStatusMark mark, Color color)
    {
        mark.UpdateLayout();
        double Sum(Drawing drawing)
        {
            if (drawing is DrawingGroup group) return group.Children.Sum(Sum);
            if (!(drawing is GeometryDrawing stroke) || stroke.Pen == null || stroke.Pen.Thickness < 2
                || !(stroke.Pen.Brush is SolidColorBrush brush) || brush.Color != color) return 0;
            var length = 0.0;
            foreach (var figure in PathGeometry.CreateFromGeometry(stroke.Geometry).Figures)
            {
                var last = figure.StartPoint;
                foreach (var segment in figure.Segments)
                    foreach (var point in segment is PolyLineSegment many ? (IEnumerable<Point>)many.Points : new[] { ((LineSegment)segment).Point })
                    {
                        length += (point - last).Length;
                        last = point;
                    }
            }
            return length;
        }
        return VisualTreeHelper.GetDrawing(mark) is DrawingGroup all ? Sum(all) : 0;
    }

    /// <summary>Green tick, blue tick for a capture, violet tick for a report, or red cross; and no other mark.</summary>
    private static bool ShowsOnly(ToastStatusMark mark, ToastPalette palette, ToastEventKind kind)
    {
        bool Shows(ToastEventKind other, SolidColorBrush ink, double length) =>
            Math.Abs(Ink(mark, ink.Color) - (kind == other ? length : 0)) < 0.2;
        return Shows(ToastEventKind.Success, palette.Success, TickLength) && Shows(ToastEventKind.Capture, palette.Capture, TickLength)
            && Shows(ToastEventKind.Report, palette.DotReport, TickLength) && Shows(ToastEventKind.Error, palette.Error, CrossLength);
    }

    private static void CheckCompactBody()
    {
        var cases = new (string Summary, string Detail, string Expected)[]
        {
            ("24 layers", "Locked 22, unlocked 2", "24 layers · Locked 22, unlocked 2"),
            ("Done", null, "Done"),
            (null, "Context only", "Context only"),
            (null, null, ""),
            (" ", " ", ""),
            ("Done", " list layers ", "Done"),
            (" Done ", " done ", "Done"),
            (" output_path is required. ", " Export a view. ", "output_path is required. · Export a view."),
            ("Saved view.png", "Click to open", "Saved view.png · Click to open")
        };
        foreach (var item in cases)
        {
            var vm = new McpToastViewModel
            {
                Title = "List Layers", Summary = item.Summary, Detail = item.Detail
            };
            if (vm.Body != item.Expected)
                throw new Exception($"Expected body '{item.Expected}', got '{vm.Body}'.");
        }
        Console.WriteLine("PASS: merged body preserves results, handles blanks, removes duplicates");
    }

    private static void CheckCompactLayout()
    {
        int processId;
        using (var process = System.Diagnostics.Process.GetCurrentProcess()) processId = process.Id;
        double Measure(string body)
        {
            var snapshot = new ActivitySnapshot(1, false, 2, 1, 1, "List Layers", body, true, true);
            var window = new McpToastWindow(snapshot, null, null, null, null, null);
            try
            {
                var root = (Border)typeof(McpToastWindow).GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (root.CornerRadius != new CornerRadius(McpToastTheme.RestingOuterCornerRadius))
                    throw new Exception("Resting Dynamic Island pill must keep stadium outer corners.");
                var glassBody = (Border)root.Child;
                if (glassBody.CornerRadius != new CornerRadius(McpToastTheme.RestingInnerCornerRadius))
                    throw new Exception("Inner glass body must nest cleanly inside the outer rim.");
                var grid = (Grid)glassBody.Child;
                if (grid.RowDefinitions.Count != 5 || grid.Children.Count != 5)
                    throw new Exception("Expected the five-row Dynamic Island activity card layout.");
                var titleBlock = (TextBlock)typeof(McpToastWindow).GetField("_titleText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var toolBlock = (TextBlock)typeof(McpToastWindow).GetField("_toolText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var identityRow = (Border)typeof(McpToastWindow).GetField("_identityRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var dockExpandRow = (Border)typeof(McpToastWindow).GetField("_dockExpandRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var miniStatusPill = (Border)typeof(McpToastWindow).GetField("_miniStatusPill", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var counterRow = (Viewbox)typeof(McpToastWindow).GetField("_counterRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                if (PlainText(titleBlock) != "Navisworks" || (string)titleBlock.ToolTip != "Navisworks · PID " + processId)
                    throw new Exception("The resting card must name the app, with the owning process PID in the tooltip: " + PlainText(titleBlock));
                if (toolBlock.Text != "List Layers")
                    throw new Exception("The primary line must name the latest tool.");
                if (identityRow.Height != 16 || dockExpandRow.Height != 0 || miniStatusPill.Visibility != Visibility.Collapsed)
                    throw new Exception("The resting card must show the app line and the tool line only.");
                if (miniStatusPill.CornerRadius != new CornerRadius(McpToastTheme.MiniPillCornerRadius)
                    || miniStatusPill.CornerRadius.TopLeft > miniStatusPill.Height / 2.0 + 0.01)
                    throw new Exception("The status label must use radius <= height/2 (flat-edged stadium pill, never CornerRadius 999 oval).");
                if (counterRow.Visibility != Visibility.Visible || counterRow.ToolTip != null)
                    throw new Exception("Activity counter dock must stay laid out for hover expansion without tooltips.");
                var thumbnail = (Border)grid.Children[3];
                if (thumbnail.Visibility != Visibility.Collapsed)
                    throw new Exception("Thumbnail row must stay collapsed without a capture.");
                var footer = (Grid)grid.Children[4];
                if (footer.Visibility != Visibility.Collapsed || ((Grid)footer.Children[0]).HorizontalAlignment != HorizontalAlignment.Right)
                    throw new Exception("Brand must align right and stay collapsed in the resting Dynamic Island.");
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                root.Arrange(new Rect(root.DesiredSize));
                var compactTotalHeight = root.DesiredSize.Height;
                var visibleCapsuleHeight = compactTotalHeight - root.Margin.Top - root.Margin.Bottom;
                if (visibleCapsuleHeight > 57)
                    throw new Exception($"The resting two-line card should stay compact (~55 DIP), got {visibleCapsuleHeight:0.#}.");

                // Expand the dock row to verify the unified 4-column counter dock layout (success, failed, capture, report).
                dockExpandRow.Visibility = Visibility.Visible;
                dockExpandRow.Height = 41;
                dockExpandRow.Measure(new Size(300, 41));
                dockExpandRow.Arrange(new Rect(0, 0, 300, 41));
                var dock = (Border)counterRow.Child;
                var dockGrid = (Grid)dock.Child;
                if (dockGrid.ColumnDefinitions.Count != 4)
                    throw new Exception($"Counter dock must have 4 equal columns, got {dockGrid.ColumnDefinitions.Count}.");
                var col0 = dockGrid.ColumnDefinitions[0].ActualWidth;
                var col1 = dockGrid.ColumnDefinitions[1].ActualWidth;
                var col2 = dockGrid.ColumnDefinitions[2].ActualWidth;
                var col3 = dockGrid.ColumnDefinitions[3].ActualWidth;
                if (col0 <= 0 || Math.Abs(col0 - col1) > 0.5 || Math.Abs(col1 - col2) > 0.5 || Math.Abs(col2 - col3) > 0.5)
                    throw new Exception($"Counter dock columns must be equal ({col0} / {col1} / {col2} / {col3}).");
                return compactTotalHeight;
            }
            finally { window.CloseImmediate(); }
        }

        var first = Measure("Done");
        var second = Measure("A longer body still stays on one fixed row");
        if (Math.Abs(first - second) > 0.1)
            throw new Exception($"Activity card height changed ({first} -> {second}).");
        Console.WriteLine("PASS: r16 optical glass layout, identity/tool hierarchy, unified 4-column counter dock, right-aligned brand and stable height");
    }

    /// <summary>
    /// BW-TOAST-006 (CP-01..CP-07): the resting card is 300 DIP wide and shows only the app line, the full tool name
    /// and the close button; the open card shows all four named counts without dots at >= 10 DIP, keeps no tooltip over
    /// the tool name (CP-07), and shows exact counts after a burst.
    /// </summary>
    private static void CheckCountsShowOnlyInTheOpenCard()
    {
        const string identity = "Navisworks 2027 \u00B7 Antigravity", closeGlyph = "\uE711";
        const double fullSize = 11.5;
        var longestTool = NwdCommandCatalog.All
            .Select(c => ToolNameFormatter.Format(c.Name))
            .OrderByDescending(name => name.Length)
            .First();

        var cursor = new Point(10, 10);
        var window = new McpToastWindow(
            new ActivitySnapshot(1, false, 128, 12, 24, longestTool, "Done", true, true, reports: 13),
            null, null, null, null, null, () => cursor, () => false, instanceIdentity: identity);
        try
        {
            window.CapturePointerBaseline();
            window.SetPosition(50, 50);
            window.Show();
            window.PlayEnterAnimation();
            Pump();
            window.UpdateLayout();

            var root = (Border)Field(window, "_root");
            if (Math.Abs(root.ActualWidth - 300) > 0.1)
                throw new Exception($"CP-01: card width must be 300 DIP, got {root.ActualWidth:0.#}.");
            var shown = VisibleTexts(window);
            if (!shown.SequenceEqual(new[] { closeGlyph, identity, longestTool }.OrderBy(t => t, StringComparer.Ordinal)))
                throw new Exception($"CP-02: resting card must show app line, tool and close button only: {string.Join(" | ", shown)}.");
            AssertNotCut((TextBlock)Field(window, "_titleText"), "resting");
            foreach (var name in NwdCommandCatalog.All.Select(c => ToolNameFormatter.Format(c.Name)))
            {
                var toolText = (TextBlock)Field(window, "_toolText");
                AssertTextFits(toolText, name, "resting");
            }

            typeof(McpToastWindow).GetMethod("BeginDetailsReveal", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
            Pump();
            window.UpdateLayout();
            shown = VisibleTexts(window);
            foreach (var word in new[] { "success", "failed", "capture", "report" }.Select(k => L.T("toast.activity." + k)))
                if (!shown.Contains(word))
                    throw new Exception($"CP-04: open card must name counter '{word}': {string.Join(" | ", shown)}.");
            foreach (var pair in new[] { ("_successCount", 128), ("_failedCount", 12), ("_captureCount", 24), ("_reportCount", 13) })
            {
                var number = (RollingToastNumber)Field(window, pair.Item1);
                if (!number.IsVisible || number.Value != pair.Item2)
                    throw new Exception($"CP-04: open card must show {pair.Item2} in {pair.Item1}.");
            }
            if (((TextBlock)Field(window, "_toolText")).ToolTip != null)
                throw new Exception("CP-07: activity card tool name must have no tooltip over the open counters.");
            var dock = (Border)Field(window, "_counterDock");
            var size = fullSize * dock.TransformToAncestor(window).TransformBounds(new Rect(0, 0, 100, 10)).Width / 100;
            if (size < 10)
                throw new Exception($"CP-04: counters shrank to {size:0.0} DIP; must stay >= 10.");
            if (TreeChildren<Border>(dock).Any(b => b.Width == 6 && b.Height == 6))
                throw new Exception("CP-04: open counters must have no 6x6 dots.");
        }
        finally { window.CloseImmediate(); }

        // CP-07: status cards keep their tooltip.
        var status = new McpToastWindow(new ActivitySnapshot(1, true, 0, 0, 0, "nwd-mcp is ready", "Navisworks 2027", true, false),
            null, null, null, null, null, motionEnabled: () => false);
        try
        {
            if (((TextBlock)Field(status, "_toolText")).ToolTip == null)
                throw new Exception("CP-07: status card must keep its tooltip.");
        }
        finally { status.CloseImmediate(); }

        // CP-05: a burst while resting shows exact final counts when expanded.
        var activity = new ActivityAggregator(() => 60);
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, activity, motionEnabled: () => false, instanceIdentity: () => identity);
        try
        {
            activity.RecordResult("Query", "ok", true, null, true);
            manager.ScheduleRender();
            for (var i = 1; i <= 50; i++)
                if (activity.RecordResult("Burst tool " + i, "ok", i % 10 != 0, null, true)) manager.ScheduleRender();
            var card = (McpToastWindow)typeof(McpToastManager).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(manager);
            var clock = Stopwatch.StartNew();
            while (((TextBlock)Field(card, "_toolText")).Text != "Burst tool 50" && clock.ElapsedMilliseconds < 1500)
                Pump();
            if (((TextBlock)Field(card, "_toolText")).Text != "Burst tool 50")
                throw new Exception("CP-05: burst did not settle on final tool.");
            typeof(McpToastWindow).GetMethod("BeginDetailsReveal", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(card, null);
            card.UpdateLayout();
            foreach (var pair in new[] { ("_successCount", 46), ("_failedCount", 5) })
            {
                var number = (RollingToastNumber)Field(card, pair.Item1);
                if (!number.IsVisible || number.RollPosition != pair.Item2)
                    throw new Exception($"CP-05: after burst open card must show {pair.Item2} in {pair.Item1}, got {number.RollPosition}.");
            }
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }

        Console.WriteLine($"PASS: BW-TOAST-006 300 DIP card shows app line and all {NwdCommandCatalog.All.Count} tool names in full; open card names 4 counts without dots or tooltip overlap");

        object Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(owner);
        IEnumerable<T> TreeChildren<T>(DependencyObject rootNode) where T : DependencyObject
        {
            var count = VisualTreeHelper.GetChildrenCount(rootNode);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(rootNode, i);
                if (child is T typed) yield return typed;
                foreach (var nested in TreeChildren<T>(child)) yield return nested;
            }
        }
        List<string> VisibleTexts(McpToastWindow w) => TreeChildren<TextBlock>(w)
            .Where(t => t.IsVisible && t.ActualWidth > 0)
            .Select(PlainText).Where(t => !string.IsNullOrWhiteSpace(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();
        void AssertNotCut(TextBlock line, string state) => AssertTextFits(line, PlainText(line), state);
        void AssertTextFits(TextBlock line, string text, string state)
        {
            var full = new TextBlock { FontFamily = line.FontFamily, FontSize = line.FontSize, FontWeight = line.FontWeight, Text = text };
            full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var room = ((FrameworkElement)line.Parent).ActualWidth - line.Margin.Left - line.Margin.Right;
            if (full.DesiredSize.Width > room + 0.5)
                throw new Exception($"CP-03: {state} card cuts '{text}': needs {full.DesiredSize.Width:0.#}, has {room:0.#}.");
        }
    }

    private static void CheckNaNSafePlacement()
    {
        void VerifyFixedGeometry(string label, ToastBounds owner, ToastBounds work, double expectedTop, double expectedLeft)
        {
            var agg = new ActivityAggregator();
            var mgr = new McpToastManager(Dispatcher.CurrentDispatcher, agg, motionEnabled: () => false,
                geometry: () => Tuple.Create(owner, work));
            try
            {
                if (!agg.RecordResult("nwd_find_items", "Done", true, null, true))
                    throw new Exception($"{label}: first activity result did not request a render.");
                mgr.Render();
                Pump();
                var card = Current(mgr);
                if (card == null)
                    throw new Exception($"{label}: first activity card was not created.");
                AssertPosition(card, expectedTop, expectedLeft);
            }
            finally { mgr.DismissAllImmediate(); mgr.Dispose(); }
        }

        // T03a.1: zero-origin work area lands at (72, 16).
        VerifyFixedGeometry("zero-origin",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(0, 0, 1920, 1040),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, ToastPlacement.Margin);

        // T03a.2: left-docked bar (WorkArea.Left = 440), top-docked bar (WorkArea.Top = 96), negative-origin monitor.
        VerifyFixedGeometry("left-docked-440",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(440, 0, 1480, 1032),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, 440);
        VerifyFixedGeometry("top-docked-96",
            new ToastBounds(0, 0, 1920, 1080), new ToastBounds(0, 96, 1920, 984),
            96, ToastPlacement.Margin);
        VerifyFixedGeometry("negative-monitor",
            new ToastBounds(-1920, 0, 1920, 1080), new ToastBounds(-1920, 0, 1920, 1040),
            ToastPlacement.Margin + ToastPlacement.RibbonClearance, -1920 + ToastPlacement.Margin);

        // T03a.3: default manager (no injected geometry) clamps zero-origin fallback to live SystemParameters.WorkArea.
        var aggregator = new ActivityAggregator();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator);
        try
        {
            if (!aggregator.RecordResult("List Layers", "Done", true, false, true))
                throw new Exception("The first activity result did not request a render.");
            manager.Render();
            Pump();
            var first = Current(manager);
            if (first == null)
                throw new Exception("The first activity card was not created.");
            var work = SystemParameters.WorkArea;
            // The top-left anchor sits below the ribbon (ToastPlacement.RibbonClearance), so the first card lands at
            // (72, 16), clamped into the monitor work area when there is no owner window.
            AssertPosition(first, Math.Max(work.Top, ToastPlacement.Margin + ToastPlacement.RibbonClearance),
                Math.Max(work.Left, ToastPlacement.Margin));
        }
        finally { manager.DismissAllImmediate(); manager.Dispose(); }
        Console.WriteLine("PASS: first placement from unset WPF coordinates via manager (zero-origin, docked work areas, negative monitor, live WorkArea)");
    }

    private static void CheckBrandingFollowsPreference()
    {
        const string expectedTitle = "Navisworks";
        var show = false;
        var aggregator = new ActivityAggregator();
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, showBranding: () => show);
        try
        {
            if (!aggregator.RecordResult("List Layers", "Done", true, false, true))
                throw new Exception("The first activity result did not request a render.");
            manager.Render();
            Pump();
            var window = Current(manager);
            if (window == null)
                throw new Exception("The activity card was not created.");
            var footer = BrandRow(window);
            if (TitleText(window) != expectedTitle || ToolText(window) != "List Layers"
                || footer.Visibility != Visibility.Collapsed)
                throw new Exception("A card opened with branding off must omit the wordmark row.");
            show = true;
            manager.ApplyShowBranding();
            Pump();
            if (TitleText(window) != expectedTitle || ToolText(window) != "List Layers"
                || footer.Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding on keeps the resting Dynamic Island compact until hover.");
        }
        finally { manager.DismissAllImmediate(); }
        Console.WriteLine("PASS: new and open cards follow the branding preference");
    }

    private static void CheckIdentityRow()
    {
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 0, "List Layers", "Done", true, false);

        var window = new McpToastWindow(snapshot, null, null, null, null, null,
            instanceIdentity: "Navisworks 2027");
        try
        {
            if (TitleText(window) != "Navisworks 2027" || ToolText(window) != "List Layers")
                throw new Exception("The title must carry the app and year above the tool.");
            window.SetShowBranding(false);
            if (TitleText(window) != "Navisworks 2027" || BrandRow(window).Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding off must keep the title and collapse the wordmark row.");
            window.SetShowBranding(true);
            if (TitleText(window) != "Navisworks 2027" || BrandRow(window).Visibility != Visibility.Collapsed)
                throw new Exception("Turning branding on keeps the resting Dynamic Island collapsed until hover.");
        }
        finally { window.CloseImmediate(); }

        var plain = new McpToastWindow(snapshot, null, null, null, null, null);
        try
        {
            if (TitleText(plain) != "Navisworks")
                throw new Exception("A card without instance metadata must still name the app.");
        }
        finally { plain.CloseImmediate(); }
        Console.WriteLine("PASS: title names the instance independently of branding");
    }

    private static void CheckThumbnailRow()
    {
        var png = WriteTempPng();
        var snapshot = new ActivitySnapshot(1, false, 1, 0, 1, "Capture View", "Saved", true, false,
            imagePath: png);

        var window = new McpToastWindow(snapshot, null, null, null, null, null);
        try
        {
            var host = (Border)typeof(McpToastWindow)
                .GetField("_thumbnailRow", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
            var image = (Image)typeof(McpToastWindow)
                .GetField("_thumbnailImage", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
            WaitUntil(() => host.Visibility == Visibility.Visible && image.Source != null, 1500);
            if (host.Visibility != Visibility.Visible || image.Source == null)
                throw new Exception("A capture result must render its thumbnail in the card.");

            // A newer result without an image collapses the row again.
            window.Update(new ActivitySnapshot(1, false, 2, 0, 1, "List Layers", "Done", true, false));
            if (host.Visibility != Visibility.Collapsed || image.Source != null)
                throw new Exception("The thumbnail must clear when the latest result has no image.");

            // An unsafe path never renders (validated asynchronously off UI thread).
            window.Update(new ActivitySnapshot(1, false, 3, 0, 1, "Capture View", "Saved", true, false,
                imagePath: @"C:\Windows\System32\cmd.exe.png"));
            Pump();
            if (host.Visibility != Visibility.Collapsed || image.Source != null)
                throw new Exception("An out-of-allowlist path must not render a thumbnail.");
        }
        finally { window.CloseImmediate(); }
        Console.WriteLine("PASS: latest-capture thumbnail shows, clears and rejects unsafe paths");
    }

    private static string WriteTempPng()
    {
        var path = Path.Combine(Path.GetTempPath(), "nwdmcp-toast-check.png");
        // 1x1 transparent PNG
        var bytes = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44,
            0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F,
            0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00,
            0x01, 0x00, 0x00, 0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
            0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82
        };
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string ToolText(McpToastWindow window)
    {
        var tool = (TextBlock)typeof(McpToastWindow).GetField("_toolText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        return tool.Text;
    }

    private static string TitleText(McpToastWindow window)
    {
        var title = (TextBlock)typeof(McpToastWindow).GetField("_titleText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        return PlainText(title);
    }

    /// <summary>Text of a TextBlock built from Runs (TextBlock.Text stays empty then).</summary>
    internal static string PlainText(TextBlock block)
    {
        if (block.Inlines.Count == 0) return block.Text;
        var text = new System.Text.StringBuilder();
        foreach (var inline in block.Inlines)
            if (inline is System.Windows.Documents.Run run) text.Append(run.Text);
        return text.ToString();
    }

    /// <summary>
    /// FC-TST-04: through the manager, pausing keeps the open card and offers Resume, and a render while paused keeps
    /// the card and its label.
    /// </summary>
    private static void CheckPauseKeepsTheCard()
    {
        var aggregator = new ActivityAggregator();
        var paused = false;
        var pauses = 0;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => false,
            isPaused: () => paused, setPaused: value => { pauses++; paused = value; return paused; });
        try
        {
            if (aggregator.RecordResult("List Items", "Done", true, false, true)) manager.Render();
            Pump();
            var window = Current(manager);
            var pause = (Border)typeof(McpToastWindow).GetField("_snoozeButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || !window.IsVisible || pause.Visibility != Visibility.Visible)
                throw new Exception("A manager given a pause action must show a card with the pause button.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            pause.RaiseEvent(click);
            Pump();
            var label = (System.Windows.Documents.Run)typeof(McpToastWindow).GetField("_pauseText", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (pauses != 1 || !paused || !ReferenceEquals(Current(manager), window) || !window.IsVisible || !label.Text.Contains("Resume"))
                throw new Exception("Pausing must keep the open card and offer Resume.");
            if (aggregator.RecordResult("List Items", "Done again", true, false, true)) manager.Render();
            Pump();
            if (!ReferenceEquals(Current(manager), window) || !label.Text.Contains("Resume"))
                throw new Exception("A render while paused must keep the card and its Resume label.");
        }
        finally { manager.DismissAllImmediate(); }
        Console.WriteLine("PASS: the pause button keeps the open card and turns into Resume");
    }

    private static Grid BrandRow(McpToastWindow window)
    {
        return (Grid)typeof(McpToastWindow).GetField("_brandRow", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
    }

    private static void CheckSingleActivityCard()
    {
        var aggregator = new ActivityAggregator();
        // Pin motion on: the fade assertions below must not depend on the machine's
        // Windows animation setting (with it off, a dismissed card closes instantly).
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => true);
        try
        {
            for (var i = 0; i < 100; i++)
            {
                if (aggregator.RecordResult("List Layers", "Done", true, false, true))
                    manager.Render();
            }
            Pump();

            var first = Current(manager);
            if (first == null)
                throw new Exception("The activity card was not created.");
            var firstId = first.CardId;
            var stableHeight = first.ActualHeight;

            if (aggregator.RecordResult("List Layers", "Updated", true, false, true))
                manager.Render();
            Pump();
            var updated = Current(manager);
            if (!ReferenceEquals(first, updated) || updated.CardId != firstId)
                throw new Exception("A result update must reuse the one visible window and CardId.");
            if (Math.Abs(updated.ActualHeight - stableHeight) > 0.1)
                throw new Exception("Updating an activity card changed its height.");

            if (!aggregator.Dismiss(firstId))
                throw new Exception("The current card could not be dismissed.");
            manager.Render(); // begin the one-way fade

            if (aggregator.RecordResult("List Layers", "New card", true, false, true))
                manager.Render(); // force-closes the fading card before creating the new one
            Pump();
            var replacement = Current(manager);
            if (replacement == null || replacement.CardId == firstId)
                throw new Exception("A result during fade must create one replacement card.");

            if (!aggregator.Dismiss(replacement.CardId))
                throw new Exception("The replacement card could not enter its fade.");
            manager.Render();
            if (!aggregator.Reset())
                throw new Exception("Turning toast off during fade did not clear the card.");
            manager.Render();
            Pump();
            if (Current(manager) != null)
                throw new Exception("Turning toast off during fade left a topmost window behind.");

            if (!aggregator.RecordResult("List Layers", "Restored", true, false, true))
                throw new Exception("The post-toggle activity result did not request a render.");
            manager.Render();
            Pump();
            replacement = Current(manager);
            if (replacement == null)
                throw new Exception("The activity card did not return after the toggle test.");

            if (!aggregator.Tick(false))
                throw new Exception("Minimized/modal frame did not park the visible card.");
            manager.Render();
            Pump();
            if (Current(manager) != null)
                throw new Exception("Parking a card left a topmost window behind.");

            if (!aggregator.FlushIfUsable(true))
                throw new Exception("A parked card did not flush when the frame became usable.");
            manager.Render();
            Pump();
            if (Current(manager) == null)
                throw new Exception("The parked activity card was not restored.");

            manager.DismissAllImmediate();
            if (Current(manager) != null)
                throw new Exception("DismissAllImmediate left a toast window behind.");

            if (!aggregator.RecordResult("List Layers", "After shutdown", true, false, true))
                throw new Exception("DismissAllImmediate left the aggregator render request stuck.");
            manager.Render();
            Pump();
            if (Current(manager) == null)
                throw new Exception("A result after DismissAllImmediate was not rendered.");
        }
        finally
        {
            manager.DismissAllImmediate();
        }
    }

    private static void CheckStatusAndClickLifecycle()
    {
        var aggregator = new ActivityAggregator();
        string opened = null;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator,
            onOpenReport: reportId => opened = reportId);
        try
        {
            if (!aggregator.ShowStatus("Agent connected", "nwd-mcp is ready", 6))
                throw new Exception("The status card did not request a render.");
            manager.Render();
            Pump();

            var window = Current(manager);
            if (window == null || ToolText(window) != "Agent connected")
                throw new Exception("The status card was not rendered in the shared slot.");

            var closeHost = (Border)typeof(McpToastWindow)
                .GetField("_closeHost", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(window);
            var closeArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            };
            closeHost.RaiseEvent(closeArgs);
            Pump();
            if (Current(manager) != null)
                throw new Exception("Clicking the × control did not dismiss the status card.");

            if (!aggregator.ShowStatus("Agent connected", "nwd-mcp is ready", 6))
                throw new Exception("The status card could not be recreated for the click test.");
            manager.Render();
            Pump();
            window = Current(manager);
            if (window == null)
                throw new Exception("The recreated status card was not rendered.");

            const string reportId = "0123456789abcdef0123456789abcdef";
            var click = typeof(McpToastManager).GetMethod(
                "OnReportClicked",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (click == null)
                throw new Exception("The manager report-click callback seam is missing.");
            click.Invoke(manager, new object[] { reportId });
            Pump();

            if (opened != reportId)
                throw new Exception("A report row click did not reach the host callback with its report id.");
            if (!ReferenceEquals(Current(manager), window))
                throw new Exception("Opening a report must keep the toast open (only × or idle dismisses it).");

            Console.WriteLine("PASS: status card uses the shared slot, × dismisses, and a report row click reaches the host with its report id without hiding the toast");
        }
        finally
        {
            manager.DismissAllImmediate();
        }
    }

    /// <summary>
    /// Through the manager: clicking the Settings gear icon calls the host callback while keeping the card open.
    /// </summary>
    private static void CheckSettingsKeepsTheCard()
    {
        var aggregator = new ActivityAggregator();
        var opened = 0;
        var manager = new McpToastManager(Dispatcher.CurrentDispatcher, aggregator, motionEnabled: () => false,
            onOpenSettings: () => opened++);
        try
        {
            if (aggregator.RecordResult("List Layers", "Done", true, null, true)) manager.Render();
            Pump();
            var window = Current(manager);
            var settings = (Border)typeof(McpToastWindow).GetField("_settingsButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || settings.Visibility != Visibility.Visible)
                throw new Exception("A manager given a settings action must offer the settings icon button.");
            var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonUpEvent };
            settings.RaiseEvent(click);
            Pump();
            if (!click.Handled || opened != 1 || !ReferenceEquals(Current(manager), window) || !window.IsVisible)
                throw new Exception("Opening Settings from the expanded card must invoke the callback once and keep the card open.");
        }
        finally { manager.DismissAllImmediate(); }

        var plainAggregator = new ActivityAggregator();
        var plainManager = new McpToastManager(Dispatcher.CurrentDispatcher, plainAggregator, motionEnabled: () => false);
        try
        {
            if (plainAggregator.RecordResult("List Layers", "Done", true, null, true)) plainManager.Render();
            Pump();
            var window = Current(plainManager);
            var settings = (Border)typeof(McpToastWindow).GetField("_settingsButton", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            if (window == null || settings.Visibility != Visibility.Collapsed)
                throw new Exception("A manager without a settings action must hide the settings icon button.");
        }
        finally { plainManager.DismissAllImmediate(); }
        Console.WriteLine("PASS: the settings icon invokes the host callback and keeps the open card");
    }

    private static McpToastWindow Current(McpToastManager manager)
    {
        return (McpToastWindow)typeof(McpToastManager)
            .GetField("_window", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .GetValue(manager);
    }

    private static void WaitUntil(Func<bool> condition, int maxMilliseconds)
    {
        var start = Environment.TickCount;
        while (!condition() && unchecked(Environment.TickCount - start) < maxMilliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void AssertPosition(McpToastWindow window, double top, double left)
    {
        if (double.IsNaN(window.Top) || double.IsInfinity(window.Top)
            || double.IsNaN(window.Left) || double.IsInfinity(window.Left)
            || Math.Abs(window.Top - top) > 1 || Math.Abs(window.Left - left) > 1)
            throw new Exception($"Expected ({top}, {left}); got ({window.Top}, {window.Left}).");
    }
}
