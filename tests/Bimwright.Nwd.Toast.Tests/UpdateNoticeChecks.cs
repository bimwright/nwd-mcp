using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Update;
using Bimwright.Nwd.Shared.Views.Update;

/// <summary>The "update available" window. No network, and the update state is a file in a test folder.</summary>
internal static class UpdateNoticeChecks
{
    private const string ReleaseUrl = "https://github.com/bimwright/nwd-mcp/releases/tag/v2.6.2";

    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "nwd-update-notice-" + Guid.NewGuid().ToString("N"));
        var statePath = Path.Combine(directory, "update-check.json");
        try
        {
            CheckCompactWindow(statePath);
            CheckNothingIsCutOrOverlaps(statePath);
            CheckSkipAndClose(statePath);
        }
        finally { try { Directory.Delete(directory, true); } catch { } }
    }

    private static UpdateNoticeWindow Open(string statePath)
    {
        new UpdateCheckState { LatestTag = "v2.6.2", LatestUrl = ReleaseUrl, LastCheckedUtc = DateTime.UtcNow }.Save(statePath);
        var window = new UpdateNoticeWindow(UpdateChecker.FromState("2.6.1", UpdateCheckState.Load(statePath)), statePath);
        window.Show(); Pump();
        return window;
    }

    private static void CheckCompactWindow(string statePath)
    {
        var window = Open(statePath);
        try
        {
            Expect(window.Title == "nwd-mcp update available", "the title keeps the gateway name: " + window.Title);
            Expect(window.ActualWidth <= 400 && window.ActualHeight <= 240,
                $"the folded window is small, not {window.ActualWidth:0} x {window.ActualHeight:0}");
            var root = (FrameworkElement)window.Content;
            var buttons = Find<Button>(window).ToList();
            Expect(string.Join(" | ", buttons.Select(Label)) == "What's new ↗ | ▸ Preview agent update prompt | Skip this version | Copy prompt | Close",
                "the window has these five buttons only: " + string.Join(" | ", buttons.Select(Label)));
            var link = Bounds(buttons[0], root);
            Expect(link.Top < 10 && link.Right > root.ActualWidth - 1, $"What's new is in the top right corner, not at {link}");

            var prompt = Find<TextBox>(window).Single();
            Expect(!prompt.IsVisible, "the agent prompt starts folded");
            Expect(NoScrollBar(window), "the folded window has no scroll bar");
            double folded = window.ActualHeight, right = window.Left + window.ActualWidth, bottom = window.Top + folded;
            var toggle = buttons[1];
            for (var i = 0; i < 2; i++)
            {
                Click(toggle); Pump();
                Expect(prompt.IsVisible && window.ActualHeight > folded && Label(toggle) == "▾ Preview agent update prompt", "the toggle opens the prompt");
                Expect(prompt.ExtentHeight <= prompt.ViewportHeight + .5 && NoScrollBar(window), "the open prompt shows all its lines without scrolling");
                Near(window.Left + window.ActualWidth, right, "the right edge stays when the prompt opens");
                Near(window.Top + window.ActualHeight, bottom, "the bottom edge stays when the prompt opens");

                Click(toggle); Pump();
                Expect(!prompt.IsVisible && Label(toggle) == "▸ Preview agent update prompt", "the toggle folds the prompt");
                Near(window.ActualHeight, folded, "the folded window has its old height");
                Near(window.Left + window.ActualWidth, right, "the right edge stays when the prompt folds");
                Near(window.Top + window.ActualHeight, bottom, "the bottom edge stays when the prompt folds");
            }
            Expect(prompt.Text.Replace("\r\n", "\n") == "Please help me update nwd-mcp (the Navisworks MCP server and plug-in by bimwright).\n"
                + "Installed version: v2.6.1\nLatest version: v2.6.2\nRelease page: " + ReleaseUrl,
                "the prompt is these four lines only: " + prompt.Text);
            Console.WriteLine($"PASS: the update window is compact ({window.ActualWidth:0} x {folded:0} DIP), links to what is new, offers a four-line prompt and keeps its corner");
        }
        finally { window.Close(); }
    }

    private static void CheckNothingIsCutOrOverlaps(string statePath)
    {
        var window = Open(statePath);
        try
        {
            var root = (FrameworkElement)window.Content;
            var area = SystemParameters.WorkArea;
            Expect(window.Left >= area.Left && window.Left + window.ActualWidth <= area.Right && window.Top >= area.Top
                && window.Top + window.ActualHeight <= area.Bottom, "the window is inside the work area");
            Expect(root.ActualWidth >= 336, $"the content is at least 336 DIP wide, not {root.ActualWidth:0}");
            var rows = Find<Button>(window).Select(b => (Text: Label(b), Box: Bounds(b, root), Wanted: Wanted(b))).ToList();
            foreach (var row in rows)
            {
                Expect(row.Box.Left >= -.5 && row.Box.Right <= root.ActualWidth + .5 && row.Box.Width >= row.Wanted - .5,
                    $"'{row.Text}' is not cut off ({row.Box.Width:0} of {row.Wanted:0} DIP)");
                foreach (var other in rows.Where(o => o.Text != row.Text))
                {
                    var overlap = Rect.Intersect(row.Box, other.Box);
                    Expect(overlap.IsEmpty || overlap.Width < .5 || overlap.Height < .5, $"'{row.Text}' and '{other.Text}' do not overlap");
                }
            }
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: no button of the update window is cut off or covered");
    }

    /// <summary>Skip is remembered; Close only closes, so the next session shows this version again.</summary>
    private static void CheckSkipAndClose(string statePath)
    {
        var window = Open(statePath);
        var before = File.ReadAllText(statePath);
        try
        {
            Click(Find<Button>(window).Single(b => Label(b) == "Close")); Pump();
            Expect(!window.IsVisible && File.ReadAllText(statePath) == before, "Close must only close the window");
        }
        finally { window.Close(); }

        window = Open(statePath);
        try
        {
            Click(Find<Button>(window).Single(b => Label(b) == "Skip this version")); Pump();
            Expect(!window.IsVisible && UpdateCheckState.Load(statePath).SkippedVersion == "v2.6.2"
                && UpdateChecker.FromState("2.6.1", UpdateCheckState.Load(statePath)).IsSkipped, "Skip must remember this version and close the window");
        }
        finally { window.Close(); }
        Console.WriteLine("PASS: Skip remembers the version and Close postpones nothing");
    }

    internal static bool NoScrollBar(Window window) => !Find<ScrollBar>(window).Any(bar => bar.IsVisible);

    internal static void Click(Button button) =>
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(button, null);

    internal static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var below in Find<T>(child)) yield return below;
        }
    }

    private static string Label(Button button) => (string)button.Content;
    private static Rect Bounds(FrameworkElement element, Visual root) => element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));

    private static double Wanted(Button button)
    {
        var label = new TextBlock { Text = Label(button), FontFamily = button.FontFamily, FontSize = button.FontSize, FontWeight = button.FontWeight };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return label.DesiredSize.Width;
    }

    private static void Near(double actual, double expected, string what) => Expect(Math.Abs(actual - expected) <= 1, $"{what} ({actual:0.0}, not {expected:0.0})");
    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    private static void Expect(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message + "."); }
}
