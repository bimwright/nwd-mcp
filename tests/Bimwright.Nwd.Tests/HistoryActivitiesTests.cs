using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Localization;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Shared.Plugin;
using Bimwright.Nwd.Shared.Presentation.History;
using Bimwright.Nwd.Shared.Security;
using Bimwright.Nwd.Shared.ToolCatalog;
using Bimwright.Nwd.Shared.Transport;
using Bimwright.Nwd.Shared.Views.Toast;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

[Collection("Call log")]
public sealed class HistoryActivitiesTests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        McpSessionLog.CacheSendCodeBodiesOverride = null;
        NwdCallLog.DirectoryOverride = null;
        NavisworksUiThreadInvoker.Override = null;
        PluginClient.ClientName = null;
        ToolCatalogStore.Clear();
        foreach (var dir in _tempDirs)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch { }
        }
    }

    private string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nwd-hist-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    [Fact]
    public void ToolCatalogBuilder_reflects_tools_full_description_and_schema()
    {
        var config = new NwdMcpConfig();
        var payload = ToolCatalogBuilder.Build(config);
        var tools = Assert.IsType<JArray>(payload["tools"]);
        Assert.NotEmpty(tools);

        var openFile = tools.OfType<JObject>()
            .FirstOrDefault(t => string.Equals(t.Value<string>("mcp_name"), "nwd_open_file", StringComparison.Ordinal));
        Assert.NotNull(openFile);
        Assert.Equal(ToolCatalogBuilder.FileOperationTimeoutSeconds, openFile!.Value<int>("timeout_seconds"));
        Assert.False(string.IsNullOrWhiteSpace(openFile.Value<string>("full_description_en")));

        var schema = Assert.IsType<JObject>(openFile!["parameters_schema"]);
        Assert.Equal("object", schema.Value<string>("type"));
        var props = Assert.IsType<JObject>(schema["properties"]);
        Assert.Contains("path", props.Properties().Select(p => p.Name));
        Assert.Contains("discardChanges", props.Properties().Select(p => p.Name));
        Assert.DoesNotContain("ct", props.Properties().Select(p => p.Name));
        Assert.DoesNotContain("server", props.Properties().Select(p => p.Name));

        var findByName = tools.OfType<JObject>()
            .FirstOrDefault(t => string.Equals(t.Value<string>("mcp_name"), "nwd_find_items_by_name", StringComparison.Ordinal));
        Assert.NotNull(findByName);
        var findSchema = Assert.IsType<JObject>(findByName!["parameters_schema"]);
        var req = Assert.IsType<JArray>(findSchema["required"]);
        Assert.Contains("name", req.Values<string>());
    }

    [Fact]
    public void ToolCatalogStore_accepts_json_maps_aliases_and_rejects_invalid_payloads()
    {
        Assert.NotNull(ToolCatalogStore.AcceptJson(""));
        Assert.NotNull(ToolCatalogStore.AcceptJson("{bad json"));
        Assert.NotNull(ToolCatalogStore.AcceptJson(new JObject()));
        Assert.Equal(ToolCatalogStatus.Invalid, ToolCatalogStore.Status);

        var config = new NwdMcpConfig();
        var built = ToolCatalogBuilder.Build(config);
        var error = ToolCatalogStore.AcceptJson(built);
        Assert.Null(error);
        Assert.Equal(ToolCatalogStatus.Current, ToolCatalogStore.Status);

        var byWire = ToolCatalogStore.FindTool("find_items_by_name");
        Assert.NotNull(byWire);
        Assert.Equal("nwd_find_items_by_name", byWire!.McpName);
        Assert.False(string.IsNullOrWhiteSpace(byWire.FullDescriptionEn));

        var byApplyBake = ToolCatalogStore.FindTool("apply_bake");
        Assert.NotNull(byApplyBake);
        Assert.Equal("nwd_accept_bake_suggestion", byApplyBake!.McpName);

        ToolCatalogStore.Clear();
        Assert.Equal(ToolCatalogStatus.Empty, ToolCatalogStore.Status);
        Assert.Null(ToolCatalogStore.FindTool("find_items_by_name"));
    }

    [Fact]
    public void McpSessionLog_enforces_capacity_send_code_privacy_and_10k_cap()
    {
        var log = new McpSessionLog();
        var secretCode = "var token = \"sk-ant-api03-1234567890abcdef1234567890abcdef\";";
        var rawParams = new JObject { ["code"] = secretCode, ["compile_only"] = true }.ToString(Newtonsoft.Json.Formatting.None);
        var bigResult = "{\"payload\":\"" + new string('x', McpSessionLog.MaxResultJsonLength + 500) + "\"}";

        var sendCodeEntry = new McpCallEntry
        {
            ToolName = "send_code",
            Success = true,
            ParamsJson = rawParams,
            ResultJson = bigResult,
            CodeSnippet = secretCode
        };
        log.Add(sendCodeEntry);

        Assert.Equal(1, sendCodeEntry.Index);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(rawParams), sendCodeEntry.InputBytes);
        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(bigResult), sendCodeEntry.OutputBytes);
        Assert.Null(sendCodeEntry.CodeSnippet);
        Assert.Contains("code_sha256", sendCodeEntry.ParamsJson);
        Assert.DoesNotContain("sk-ant-api03", sendCodeEntry.ParamsJson);
        Assert.True(sendCodeEntry.OutputTruncated);
        Assert.Equal(McpSessionLog.MaxResultJsonLength, sendCodeEntry.ResultJson!.Length);

        McpSessionLog.CacheSendCodeBodiesOverride = () => true;
        var cachedEntry = new McpCallEntry
        {
            ToolName = "send_code",
            Success = true,
            ParamsJson = new JObject { ["code"] = "var api_key = \"super-secret-value\"; var k = \"ghp_abcdefghijklmnopqrstuvwxyz1234567890\";" }.ToString(Newtonsoft.Json.Formatting.None)
        };
        log.Add(cachedEntry);
        Assert.NotNull(cachedEntry.CodeSnippet);
        Assert.DoesNotContain("super-secret-value", cachedEntry.CodeSnippet);
        Assert.DoesNotContain("ghp_abcdefghijklmnopqrstuvwxyz1234567890", cachedEntry.CodeSnippet);

        for (var i = 0; i < McpSessionLog.MaxEntries + 25; i++)
        {
            log.Add(new McpCallEntry { ToolName = "get_document_info", Success = true });
        }
        Assert.Equal(McpSessionLog.MaxEntries, log.Count);
    }

    [Fact]
    public void McpResponsePrivacy_masks_secrets_and_paths()
    {
        var redacted = McpResponsePrivacy.RedactResultJson(
            "get_document_info",
            "{\"token\":\"sk-ant-api03-secretsecretsecret123456\",\"path\":\"C:\\\\Users\\\\alice\\\\secret.nwd\"}");
        Assert.NotNull(redacted);
        Assert.DoesNotContain("sk-ant-api03", redacted);
        Assert.DoesNotContain(@"Users\alice", redacted);
    }

    [Fact]
    public void ActivityHistoryGrouping_groups_bursts_by_5min_gap_and_breaks_ties()
    {
        var t0 = new DateTime(2026, 12, 16, 10, 0, 0);
        var e1 = new McpCallEntry { Index = 1, Timestamp = t0, ToolName = "get_document_info" };
        var e2 = new McpCallEntry { Index = 2, Timestamp = t0, ToolName = "list_viewpoints" };
        var e3 = new McpCallEntry { Index = 3, Timestamp = t0.AddMinutes(6), ToolName = "find_items" };

        var groups = ActivityHistoryGrouping.AssignGroups(new[] { e1, e2, e3 });
        Assert.NotEqual(groups[e3].GroupId, groups[e2].GroupId);
        Assert.Equal(groups[e2].GroupId, groups[e1].GroupId);
        Assert.Equal(2, groups[e2].Count);
        Assert.Equal(1, groups[e3].Count);

        Assert.Equal("Commands (3)", ActivityHistoryGrouping.FormatCommandsHeader(3, 3));
        Assert.Equal("Commands (1 / 3)", ActivityHistoryGrouping.FormatCommandsHeader(1, 3));
    }

    [Fact]
    public void ActivityRunSummary_includes_status_kind_tokens_sizes_client_and_omits_time()
    {
        var entry = new McpCallEntry
        {
            ToolName = "hide_items",
            Success = true,
            DurationMs = 450,
            InputBytes = 128,
            OutputBytes = 4096,
            OutputSpilled = true,
            ResultJson = "{\"spilled\":true}",
            ClientName = "claude-desktop"
        };

        var summary = ActivityRunSummary.Build(entry);
        Assert.DoesNotContain(summary.Fields, f => string.Equals(f.Label, "Time", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(summary.Fields, f => f.Label == L.T("history.run.status") && f.Value.Contains("OK"));
        Assert.Contains(summary.Fields, f => f.Label == L.T("history.run.kind") && f.Value == L.T("history.kind.write"));
        Assert.Contains(summary.Fields, f => f.Label == L.T("history.run.tokens") && f.Value.Contains("spilled"));
        Assert.Contains(summary.Fields, f => f.Label == L.T("history.run.client") && f.Value == "Claude");
    }

    [Fact]
    public void ActivityInputInspector_classifies_passed_default_omitted_and_normalized_names()
    {
        var schema = "{\"type\":\"object\",\"properties\":{\"namePattern\":{\"type\":\"string\",\"description\":\"Glob pattern\"},\"maxResults\":{\"type\":\"integer\",\"default\":100},\"caseSensitive\":{\"type\":\"boolean\",\"default\":false}},\"required\":[\"namePattern\"]}";
        var paramsJson = "{\"name_pattern\":\"*Pipe*\",\"extraFlag\":true}";

        var model = ActivityInputInspector.Inspect(schema, paramsJson);
        Assert.False(model.ParseFailed);
        Assert.Equal(2, model.PassedCount);
        Assert.Equal(2, model.DefaultCount);
        Assert.Contains(model.Parameters, p => p.Name == "name_pattern" && !p.IsExtra && p.IsRequired && p.Description == "Glob pattern" && p.State == ActivityInputValueState.Passed && p.ValueDisplay == "\"*Pipe*\"");
        Assert.Contains(model.Parameters, p => p.Name == "maxResults" && p.State == ActivityInputValueState.Default);
        Assert.Contains(model.Parameters, p => p.Name == "extraFlag" && p.IsExtra && p.State == ActivityInputValueState.Passed);
    }

    [Fact]
    public void ActivityCodeFormatter_formats_sql_safely_skips_empty_table_rows_and_validates_spill_paths()
    {
        var formattedSql = ActivityCodeFormatter.FormatSqlClauses(
            "SELECT '-- not where', name FROM items -- FROM comment\nWHERE id > 1");
        Assert.Contains("SELECT '-- not where', name\nFROM items -- FROM comment\nWHERE id > 1", formattedSql);

        var tabular = ActivityCodeFormatter.TryFindTabularArray("{\"items\":[{},{\"name\":\"Wall\",\"id\":42}]}");
        Assert.NotNull(tabular);
        Assert.Equal("items", tabular!.ArrayKey);
        Assert.Equal(2, tabular.Rows.Count);

        var fakeLocal = CreateTempDir();
        var dataDir = Path.Combine(fakeLocal, "Bimwright", "nwd-mcp");
        var spillDir = Path.Combine(dataDir, "spill");
        Directory.CreateDirectory(spillDir);
        NwdCallLog.DirectoryOverride = dataDir;
        var validSpill = Path.Combine(spillDir, "result-1.json");
        File.WriteAllText(validSpill, "{}");
        var outsideFile = Path.Combine(fakeLocal, "outside.json");
        File.WriteAllText(outsideFile, "{}");

        Assert.Equal(Path.GetFullPath(validSpill), ActivityCodeFormatter.TryResolveSafeSpillPath(validSpill));
        Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath(@"\\server\share\evil.json"));
        Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("//server/share/evil.json"));
        Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath("relative.json"));
        Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath(Path.Combine(spillDir, "..", "..", "..", "outside.json")));
        Assert.Null(ActivityCodeFormatter.TryResolveSafeSpillPath(outsideFile));
    }

    [Fact]
    public void ActivityHistoryViewModel_filters_and_clears_session()
    {
        var log = new McpSessionLog();
        var okRead = new McpCallEntry { ToolName = "get_document_info", Success = true, Summary = "Model A", ParamsJson = "{}" };
        var failWrite = new McpCallEntry { ToolName = "hide_items", Success = false, ErrorMessage = "No items", ParamsJson = "{}" };
        log.Add(okRead);
        log.Add(failWrite);

        var runtime = new TestHistoryRuntime(log);
        var dialogs = new TestHistoryDialogs(confirm: true);
        using var vm = new ActivityHistoryViewModel(runtime, dialogs);

        vm.KindFilter = "write";
        Assert.False(vm.Matches(okRead));
        Assert.True(vm.Matches(failWrite));

        vm.KindFilter = "all";
        vm.ResultFilter = "failed";
        Assert.False(vm.Matches(okRead));
        Assert.True(vm.Matches(failWrite));

        vm.ResultFilter = "all";
        vm.SearchText = "No items";
        Assert.False(vm.Matches(okRead));
        Assert.True(vm.Matches(failWrite));

        vm.SelectedEntry = failWrite;
        Assert.Equal(UiTone.Error, vm.StatusTone);

        vm.NewSessionCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
    }

    [Fact]
    public async Task PluginClient_pushes_tool_catalog_to_real_server_once_and_skips_fake_plugin()
    {
        var fakeDescriptor = new TargetDescriptor
        {
            SchemaVersion = 0,
            HostApp = null,
            TargetId = "fake",
            Port = 12345,
            AuthToken = "tok"
        };
        Assert.False(PluginClient.ShouldSendToolCatalog(fakeDescriptor));

        var dir = CreateTempDir();
        NavisworksUiThreadInvoker.Override = a => a();
        var recorded = new List<McpCallEntry>();
        using var server = new TcpTransportServer(new PluginOptions(2025, false, 0), dir);
        server.SessionCallRecorded = entry => recorded.Add(entry);
        server.Start(new Dictionary<string, INwdCommand>
        {
            ["health_check"] = new StubCmd("health_check", true),
            ["get_document_info"] = new StubCmd("get_document_info", true)
        });

        var client = new PluginClient(new NwdMcpConfig
        {
            DescriptorDirectory = dir,
            TargetId = "auto",
            TimeoutMs = 5000
        });
        PluginClient.ClientName = "claude-code";

        await client.SendAsync("get_document_info", new JObject(), CancellationToken.None);
        Assert.Equal(ToolCatalogStatus.Current, ToolCatalogStore.Status);
        var catalogEntry = ToolCatalogStore.FindTool("get_document_info");
        Assert.NotNull(catalogEntry);
        Assert.False(string.IsNullOrWhiteSpace(catalogEntry!.ParametersSchema));

        var sessionCall = Assert.Single(recorded);
        Assert.Equal("get_document_info", sessionCall.ToolName);
        Assert.Equal("claude-code", sessionCall.ClientName);
        Assert.Equal(catalogEntry.Description, sessionCall.ToolDescription);
        Assert.Equal(catalogEntry.FullDescriptionEn, sessionCall.ServerDescription);
        Assert.True(sessionCall.IsReadOnly);
    }

    private sealed class StubCmd(string name, bool readOnly) : INwdCommand
    {
        public string Name => name;
        public bool IsReadOnly => readOnly;
        public NwdCommandResult Execute(NwdCommandContext ctx, JObject parameters) =>
            NwdCommandResult.Success(Guid.Empty, new JObject { ["healthy"] = true, ["title"] = "Sample.nwd" }, new NwdResponseMeta());
    }

    private sealed class TestHistoryRuntime : IHistoryRuntime
    {
        private readonly McpSessionLog _log;
        public TestHistoryRuntime(McpSessionLog log) { _log = log; }
        public ObservableCollection<McpCallEntry> Entries => _log.Entries;
        public void ClearSession() => _log.Clear();
        public string? Description(string? toolName) => ToolCatalogStore.FindTool(toolName)?.Description;
        public string? ServerDescription(string? toolName) => ToolCatalogStore.FindTool(toolName)?.FullDescriptionEn;
        public string? ParametersSchema(string? toolName) => ToolCatalogStore.FindTool(toolName)?.ParametersSchema;
        public void OpenLogs() { }
        public void Dispose() { }
    }

    private sealed class TestHistoryDialogs : IHistoryDialogs
    {
        private readonly bool _confirm;
        public TestHistoryDialogs(bool confirm) { _confirm = confirm; }
        public bool ConfirmNewSession() => _confirm;
    }
}
