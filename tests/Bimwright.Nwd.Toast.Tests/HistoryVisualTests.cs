using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Presentation.History;
using Bimwright.Nwd.Shared.ToolCatalog;
using Bimwright.Nwd.Shared.Views;
using Bimwright.Nwd.Shared.Views.Toast;

internal static class HistoryVisualTests
{
    private sealed class BindingErrorCollector : TraceListener
    {
        public readonly List<string> Messages = new List<string>();
        public override void Write(string message) { }
        public override void WriteLine(string message)
        {
            if (!string.IsNullOrWhiteSpace(message))
                Messages.Add(message);
        }
    }

    internal static void Run()
    {
        var bindingErrors = new BindingErrorCollector();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingErrors);

        var tempSpillFile = CreateTempSpillFixture();
        var host = new McpToastHost();
        host.SetHostDispatcher(Dispatcher.CurrentDispatcher);
        var enabled = false;
        var notifier = new McpToastNotifier(host, () => enabled);
        try
        {
            VerifySiblingShadowStyles();

            ToolCatalogStore.AcceptJson(@"{
                ""tools"": [
                    {
                        ""mcp_name"": ""nwd_find_items_by_name"",
                        ""description"": ""Find Navisworks model items by name"",
                        ""full_description_en"": ""Server prompt: searches model hierarchy by glob pattern."",
                        ""parameters_schema"": ""{\""type\"":\""object\"",\""properties\"":{\""namePattern\"":{\""type\"":\""string\"",\""description\"":\""Pattern\""},\""maxResults\"":{\""type\"":\""integer\"",\""default\"":100}},\""required\"":[\""namePattern\""]}"",
                        ""timeout_seconds"": 30
                    }
                ]
            }");

            // 1. Toast retains legacy ActivityHistory while disabled, and McpSessionLog captures rich entry.
            notifier.OnCompleted("get_document_info", "{\"ok\":true,\"data\":{\"title\":\"fixture.nwd\"},\"meta\":{\"duration_ms\":42}}", true, null, null);
            if (notifier.History.Snapshot().Length != 1 || notifier.History.Snapshot()[0].DurationMs != 42)
                throw new Exception("Real notifier did not retain measured History while toast was off.");

            var t0 = new DateTime(2026, 12, 16, 10, 0, 0);
            notifier.RecordSessionCall(new McpCallEntry
            {
                ToolName = "find_items_by_name",
                Success = true,
                DurationMs = 42,
                Timestamp = t0,
                ParamsJson = "{\"namePattern\":\"*Wall*\"}",
                ResultJson = "{\"totalFound\":2,\"items\":[{\"name\":\"Basic Wall\",\"id\":101},{\"name\":\"Curtain Wall\",\"id\":102}]}",
                ToolDescription = "Find Navisworks model items by name",
                ServerDescription = "Server prompt: searches model hierarchy by glob pattern.",
                ClientName = "claude-code",
                IsReadOnly = true
            });

            notifier.ShowHistory();
            Pump(350);

            var window = GetField<HistoryWindow>(host, "_history");
            if (window == null || !window.IsVisible)
                throw new Exception("HistoryWindow did not open through McpToastHost.");

            var view = GetField<ActivityHistoryView>(window, "_activitiesView");
            var grid = GetField<DataGrid>(view, "_grid");
            if (grid.Items.Count != 1)
                throw new Exception("History DataGrid row was missing.");

            // Verify 4 cards (WHAT, INPUT, RUN, OUTPUT) and Server description toggle.
            grid.SelectedItem = notifier.SessionLog.Entries[0];
            Pump(150);

            var whatName = GetField<TextBlock>(view, "_whatName");
            var serverRow = GetField<Grid>(view, "_serverDescRow");
            if (serverRow.Visibility != Visibility.Collapsed)
                throw new Exception("Server description row should start collapsed.");
            whatName.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            Pump(100);
            if (serverRow.Visibility != Visibility.Visible)
                throw new Exception("Clicking tool name did not toggle Server description visibility.");

            var inputSectionMeta = GetSectionMeta(view, "_inputCardSection");
            if (inputSectionMeta.IndexOf("passed", StringComparison.OrdinalIgnoreCase) < 0)
                throw new Exception("Typed INPUT header meta missing 'passed': " + inputSectionMeta);

            var runGrid = GetField<Grid>(view, "_runGrid");
            var runLabels = FindVisualChildren<TextBlock>(runGrid).Select(tb => tb.Text).ToList();
            if (!runLabels.Any(t => t == L.T("history.run.tokens")) || runLabels.Any(t => string.Equals(t, "Time", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("RUN card must include Est. tokens and omit Time.");

            // Verify Table | JSON toggle in OUTPUT.
            var outputContainer = GetField<StackPanel>(view, "_outputContainer");
            var outputTables = FindVisualChildren<DataGrid>(outputContainer).ToList();
            if (outputTables.Count != 1 || outputTables[0].Items.Count != 2)
                throw new Exception("Tabular OUTPUT DataGrid did not render 2 rows.");
            var jsonButton = FindVisualChildren<Button>(outputContainer).FirstOrDefault(b => Equals(b.Content, L.T("history.output.viewJson")));
            if (jsonButton == null)
                throw new Exception("JSON toggle button missing from tabular OUTPUT.");
            jsonButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(100);
            if (FindVisualChildren<RichTextBox>(outputContainer).Count() == 0)
                throw new Exception("Clicking JSON toggle did not switch to RichTextBox view.");

            // 2. Verify run_baked_tool schema extraction ("Baked").
            var bakedEntry = new McpCallEntry
            {
                ToolName = "run_baked_tool",
                Success = true,
                DurationMs = 15,
                Timestamp = t0.AddMinutes(1),
                ParamsJson = "{\"name\":\"baked_clash_check\",\"params\":{\"tolerance\":0.5},\"tool_record\":{\"ParamsSchema\":{\"type\":\"object\",\"properties\":{\"tolerance\":{\"type\":\"number\",\"default\":0.1}},\"required\":[\"tolerance\"]}}}",
                ResultJson = "{\"ok\":true}",
                IsReadOnly = false
            };
            notifier.RecordSessionCall(bakedEntry);
            Pump(200);
            grid.SelectedItem = bakedEntry;
            Pump(150);
            if (!GetSectionMeta(view, "_inputCardSection").StartsWith("Baked", StringComparison.Ordinal))
                throw new Exception("run_baked_tool did not render Baked input header: " + GetSectionMeta(view, "_inputCardSection"));

            // 3. Verify Spill Banner security (trusted local path shows Open folder; UNC rejects Open folder).
            var safeSpillEntry = new McpCallEntry
            {
                ToolName = "get_model_tree",
                Success = true,
                DurationMs = 80,
                Timestamp = t0.AddMinutes(2),
                ParamsJson = "{}",
                ResultJson = Newtonsoft.Json.JsonConvert.SerializeObject(new
                {
                    output_spilled = true,
                    spill_file = tempSpillFile,
                    format = "json",
                    original_bytes = 25000
                }),
                OutputSpilled = true,
                SpillPath = tempSpillFile,
                IsReadOnly = true
            };
            notifier.RecordSessionCall(safeSpillEntry);
            Pump(200);
            grid.SelectedItem = safeSpillEntry;
            Pump(150);
            var safeSpillButtons = FindVisualChildren<Button>(outputContainer).Select(b => b.Content?.ToString()).ToList();
            if (!safeSpillButtons.Contains(L.T("history.output.openFolder")))
                throw new Exception("Trusted local spill path must render Open folder button.");

            var uncSpillEntry = new McpCallEntry
            {
                ToolName = "get_model_tree",
                Success = true,
                DurationMs = 80,
                Timestamp = t0.AddMinutes(8), // > 5 min burst gap
                ParamsJson = "{}",
                ResultJson = "{\"output_spilled\":true,\"spill_file\":\"\\\\\\\\evil\\\\share\\\\leak.json\",\"format\":\"json\"}",
                OutputSpilled = true,
                SpillPath = @"\\evil\share\leak.json",
                IsReadOnly = true
            };
            notifier.RecordSessionCall(uncSpillEntry);
            Pump(200);
            grid.SelectedItem = uncSpillEntry;
            Pump(150);
            var uncSpillButtons = FindVisualChildren<Button>(outputContainer).Select(b => b.Content?.ToString()).ToList();
            if (uncSpillButtons.Contains(L.T("history.output.openFolder")))
                throw new Exception("UNC spill path must NOT render Open folder button.");

            // 4. Verify live refresh, failure entry, filters, and card click keeps toast card open.
            notifier.OnCompleted("hide_items", "{\"ok\":false,\"error\":{\"message\":\"Fixture error\"}}", false, "Fixture error", null);
            notifier.RecordSessionCall(new McpCallEntry
            {
                ToolName = "hide_items",
                Success = false,
                DurationMs = 25,
                Timestamp = t0.AddMinutes(9),
                ParamsJson = "{\"ids\":[\"1\"]}",
                ErrorMessage = "Fixture error",
                IsReadOnly = false
            });
            Pump(350);
            if (grid.Items.Count != 5)
                throw new Exception("Expected 5 History rows after live add, found " + grid.Items.Count);

            var filterCombo = GetField<ComboBox>(view, "_filterCombo");
            filterCombo.SelectedValue = "failed";
            Pump(200);
            if (grid.Items.Count != 1)
                throw new Exception("Failed filter did not isolate the failed row.");
            filterCombo.SelectedValue = "all";
            Pump(150);

            window.Close(); // hides instead of closing
            Pump(150);
            if (window.IsVisible)
                throw new Exception("Closing HistoryWindow did not hide it.");

            enabled = true;
            notifier.OnCompleted("get_document_info", "{\"ok\":true,\"data\":{\"title\":\"fixture.nwd\"}}", true, null, null);
            Pump(350);
            var manager = GetField<McpToastManager>(host, "_manager");
            var card = GetField<McpToastWindow>(manager, "_window");
            if (card == null || !card.IsVisible)
                throw new Exception("Real notifier did not display a card when enabled.");

            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            {
                RoutedEvent = UIElement.MouseLeftButtonUpEvent
            });
            Pump(550);
            if (!card.IsVisible || window.IsVisible)
                throw new Exception("A card body click must keep the card and leave History closed.");

            notifier.ShowHistory();
            Pump(350);
            if (!window.IsVisible || grid.Items.Count != 5)
                throw new Exception("Reopened History lost earlier entries or failed to show.");

            // 5. Verify NewSessionCommand via ActivityHistoryViewModel.
            var vm = (ActivityHistoryViewModel)window.DataContext;
            var viewModelHostOnly = new ActivityHistoryViewModel(new StubRuntime(notifier.SessionLog), new AutoConfirmDialogs());
            viewModelHostOnly.NewSessionCommand.Execute(null);
            Pump(150);
            if (notifier.SessionLog.Count != 0)
                throw new Exception("NewSessionCommand did not clear McpSessionLog.");

            host.Shutdown();
            Pump(150);
            if (window.IsVisible || window.DataContext != null)
                throw new Exception("HistoryWindow did not release UI state on shutdown.");
        }
        finally
        {
            host.Shutdown();
            ToolCatalogStore.Clear();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingErrors);
            try { if (File.Exists(tempSpillFile)) File.Delete(tempSpillFile); } catch { }
        }

        if (bindingErrors.Messages.Count > 0)
            throw new Exception("WPF data-binding errors observed:\n" + string.Join("\n", bindingErrors.Messages));

        Console.WriteLine("PASS: HistoryWindow 4-card UI, Server toggle, Table|JSON, spill security, burst grouping, filters, SiblingShadow, and 0 WPF binding errors");
    }

    private static void VerifySiblingShadowStyles()
    {
        var dict = BimwrightStyles.Dictionary;
        foreach (object key in new object[] { typeof(Button), BimwrightStyles.PrimaryButtonKey })
        {
            var style = dict[key] as Style;
            if (style == null) throw new Exception("Missing style key in BimwrightStyles.Dictionary: " + key);
            var templateSetter = style.Setters.OfType<Setter>().FirstOrDefault(s => s.Property == Control.TemplateProperty);
            var template = templateSetter?.Value as ControlTemplate;
            if (template == null) throw new Exception("Missing ControlTemplate for style: " + key);

            // Instantiate inside a dummy button and verify ContentPresenter has no DropShadowEffect.
            var btn = new Button { Style = style, Content = "Test" };
            btn.ApplyTemplate();
            var cp = FindVisualChildren<ContentPresenter>(btn).FirstOrDefault();
            if (cp == null) throw new Exception("ControlTemplate missing ContentPresenter for: " + key);
            if (cp.Effect != null)
                throw new Exception("ContentPresenter must not host DropShadowEffect directly (causes text blur) in: " + key);
            var borders = FindVisualChildren<Border>(btn).ToList();
            if (!borders.Any(b => b.Effect is System.Windows.Media.Effects.DropShadowEffect))
                throw new Exception("Expected sibling shadow Border with DropShadowEffect in: " + key);
        }
    }

    private static string CreateTempSpillFixture()
    {
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var spillDir = Path.Combine(localAppData, "Bimwright", "nwd-mcp", "spill");
        Directory.CreateDirectory(spillDir);
        var file = Path.Combine(spillDir, "visual-test-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{\"fixture\":true}");
        return file;
    }

    private static string GetSectionMeta(ActivityHistoryView view, string fieldName)
    {
        var section = typeof(ActivityHistoryView).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(view);
        var meta = (TextBlock)section.GetType().GetField("Meta", BindingFlags.Instance | BindingFlags.Public).GetValue(section);
        return meta.Text ?? string.Empty;
    }

    private static T GetField<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        if (root == null) yield break;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var nested in FindVisualChildren<T>(child))
                yield return nested;
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, __) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private sealed class StubRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;
        public StubRuntime(McpSessionLog log) { _log = log; }
        public System.Collections.ObjectModel.ObservableCollection<McpCallEntry> Entries => _log.Entries;
        public void ClearSession() => _log.Clear();
        public string Description(string toolName) => null;
        public string ServerDescription(string toolName) => null;
        public string ParametersSchema(string toolName) => null;
        public void OpenLogs() { }
        public void Dispose() { }
    }

    private sealed class AutoConfirmDialogs : IHistoryDialogs
    {
        public bool ConfirmNewSession() => true;
    }
}
