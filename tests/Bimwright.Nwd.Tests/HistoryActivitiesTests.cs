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
    public void ActivityInputInspector_matches_trailing_Json_stripped_wire_keys_without_IsExtra()
    {
        var schema = "{\"type\":\"object\",\"properties\":{\"filtersJson\":{\"type\":\"string\",\"description\":\"Search filter\"},\"maxItems\":{\"type\":\"integer\",\"default\":500}},\"required\":[\"filtersJson\"]}";
        var paramsJson = "{\"filters\":{\"category\":\"Item\",\"property\":\"Name\",\"operator\":\"contains\",\"value\":\"Pipe\"},\"max_items\":5}";

        var model = ActivityInputInspector.Inspect(schema, paramsJson);
        Assert.False(model.ParseFailed);
        Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
        Assert.Contains(model.Parameters, p => p.Name == "filters" && !p.IsExtra && p.IsRequired && p.Description == "Search filter" && p.State == ActivityInputValueState.Passed);
        Assert.Contains(model.Parameters, p => p.Name == "max_items" && !p.IsExtra && p.State == ActivityInputValueState.Passed);
    }

    [Fact]
    public void McpSessionLog_preserves_10k_params_as_valid_json_caps_at_64k_and_keeps_disk_log_at_4k()
    {
        var itemIds = Enumerable.Range(0, 1400).Select(i => $"0:{i}:0").ToArray();
        var batchParams = new JObject
        {
            ["item_ids"] = new JArray(itemIds),
            ["max_items"] = 1400
        }.ToString(Newtonsoft.Json.Formatting.None);
        Assert.True(batchParams.Length >= 10_000 && batchParams.Length < McpSessionLog.MaxParamsJsonLength);

        var bakedParams = new JObject
        {
            ["name"] = "my_baked",
            ["params"] = new JObject { ["payload"] = new string('a', 10_000) },
            ["tool_record"] = new JObject { ["name"] = "my_baked", ["handler_tool"] = "get_model_tree" }
        }.ToString(Newtonsoft.Json.Formatting.None);

        var log = new McpSessionLog();
        var batchEntry = new McpCallEntry { ToolName = "batch_get_properties", Success = true, ParamsJson = batchParams };
        var bakedEntry = new McpCallEntry { ToolName = "run_baked_tool", Success = true, ParamsJson = bakedParams };
        log.Add(batchEntry);
        log.Add(bakedEntry);

        Assert.False(batchEntry.ParamsTruncated);
        Assert.Equal(1400, ((JArray)JObject.Parse(batchEntry.ParamsJson!)["item_ids"]!).Count);

        Assert.False(bakedEntry.ParamsTruncated);
        Assert.Equal(10_000, ((string)JObject.Parse(bakedEntry.ParamsJson!)["params"]!["payload"]!).Length);

        // Over 64 KiB sets ParamsTruncated == true for both non-send_code and send_code entries.
        var hugeNonSendCode = new JObject { ["payload"] = new string('b', McpSessionLog.MaxParamsJsonLength + 1024) }.ToString(Newtonsoft.Json.Formatting.None);
        var hugeEntry = new McpCallEntry { ToolName = "find_items_by_name", Success = true, ParamsJson = hugeNonSendCode };
        log.Add(hugeEntry);
        Assert.True(hugeEntry.ParamsTruncated);

        var hugeModules = Enumerable.Range(0, 300)
            .Select(i => new JObject
            {
                ["name"] = $"mod_{i:D3}_" + new string('m', 180),
                ["code"] = "public static class C" + i + " {}",
                ["hash"] = new string('0', 64)
            });
        var hugeSendCode = new JObject
        {
            ["code"] = "return 1;",
            ["resolved_modules"] = new JArray(hugeModules)
        }.ToString(Newtonsoft.Json.Formatting.None);
        var hugeSendCodeEntry = new McpCallEntry { ToolName = "send_code", Success = true, ParamsJson = hugeSendCode };
        log.Add(hugeSendCodeEntry);
        Assert.True(hugeSendCodeEntry.ParamsTruncated);

        // Disk JSONL SafeParams (2-arg) still caps at 4,000 chars.
        var diskToken = NwdCallLog.SafeParams("batch_get_properties", batchParams);
        Assert.Equal(JTokenType.String, diskToken.Type);
        Assert.Contains("…[truncated,", diskToken.Value<string>());
    }

    [Fact]
    public async Task PluginClient_ShouldSendToolCatalog_requires_tool_catalog_capability_and_caps_retries_at_3()
    {
        var onlySendCodeV2 = new TargetDescriptor
        {
            SchemaVersion = TargetDescriptor.CurrentSchemaVersion,
            HostApp = "navisworks",
            TargetId = "navis-2025-1",
            Capabilities = new[] { DocumentTargetPolicy.Protocol, Bimwright.Nwd.Shared.Scripting.ScriptProtocol.Capability },
            Port = 12345,
            AuthToken = "tok"
        };
        Assert.False(PluginClient.ShouldSendToolCatalog(onlySendCodeV2));

        var withToolCatalog = new TargetDescriptor
        {
            SchemaVersion = TargetDescriptor.CurrentSchemaVersion,
            HostApp = "navisworks",
            TargetId = "navis-2025-2",
            Capabilities = new[] { DocumentTargetPolicy.Protocol, "tool_catalog" },
            Port = 12345,
            AuthToken = "tok"
        };
        Assert.True(PluginClient.ShouldSendToolCatalog(withToolCatalog));

        // Verify TryPushToolCatalogAsync stops retrying after 3 failed attempts.
        var dir = CreateTempDir();
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var catalogAttempts = 0;
        using var cts = new CancellationTokenSource();
        var acceptTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient peer;
                try { peer = await listener.AcceptTcpClientAsync(cts.Token); }
                catch { break; }
                _ = Task.Run(async () =>
                {
                    using (peer)
                    using (var sr = new StreamReader(peer.GetStream(), System.Text.Encoding.UTF8))
                    using (var sw = new StreamWriter(peer.GetStream(), new System.Text.UTF8Encoding(false)) { AutoFlush = true })
                    {
                        var line = await sr.ReadLineAsync();
                        if (line == null) return;
                        var env = Newtonsoft.Json.JsonConvert.DeserializeObject<NwdCommandEnvelope>(line)!;
                        if (env.Command == "set_tool_catalog")
                        {
                            Interlocked.Increment(ref catalogAttempts);
                            await sw.WriteLineAsync(Newtonsoft.Json.JsonConvert.SerializeObject(
                                NwdCommandResult.Fail(env.Id, "CATALOG_FAIL", "fail", new NwdResponseMeta())));
                        }
                        else
                        {
                            await sw.WriteLineAsync(Newtonsoft.Json.JsonConvert.SerializeObject(
                                NwdCommandResult.Success(env.Id, new JObject { ["ok"] = true }, new NwdResponseMeta())));
                        }
                    }
                });
            }
        });

        var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        File.WriteAllText(Path.Combine(dir, $"navis-2025-{pid}.json"), new JObject
        {
            ["schema_version"] = TargetDescriptor.CurrentSchemaVersion,
            ["host_app"] = "navisworks",
            ["host_year"] = 2025,
            ["pid"] = pid,
            ["capabilities"] = new JArray(DocumentTargetPolicy.Protocol, "tool_catalog"),
            ["target_id"] = $"navis-2025-{pid}",
            ["navisworks_year"] = 2025,
            ["process_id"] = pid,
            ["host_product"] = "Manage",
            ["port"] = port,
            ["auth_token"] = "tok",
            ["last_heartbeat_utc"] = DateTimeOffset.UtcNow.ToString("O")
        }.ToString(Newtonsoft.Json.Formatting.None));

        var client = new PluginClient(new NwdMcpConfig
        {
            DescriptorDirectory = dir,
            TargetId = "auto",
            TimeoutMs = 3000
        });

        for (var i = 0; i < 5; i++)
            await client.SendAsync("get_document_info", new JObject(), CancellationToken.None);

        cts.Cancel();
        listener.Stop();
        try { await acceptTask; } catch { }

        Assert.Equal(3, Volatile.Read(ref catalogAttempts));
    }

    [Fact]
    public async Task TcpTransportServer_records_started_timeout_in_session_log_and_call_log()
    {
        var dir = CreateTempDir();
        var logDir = CreateTempDir();
        NwdCallLog.DirectoryOverride = logDir;
        NavisworksUiThreadInvoker.Override = a => a();

        var sessionLog = new McpSessionLog();
        using var server = new TcpTransportServer(new PluginOptions(2025, false, 0), dir);
        server.SessionCallRecorded = entry => sessionLog.Add(entry);
        server.Start(new Dictionary<string, INwdCommand>
        {
            ["get_document_info"] = new BlockingTimeoutCmd()
        });

        using var peer = new System.Net.Sockets.TcpClient();
        await peer.ConnectAsync("127.0.0.1", server.Port);
        var env = new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = server.AuthToken,
            Command = "get_document_info",
            Params = new JObject { ["probe"] = "timeout-check" },
            TimeoutMs = 1500,
            RecordCalls = true,
            ClientName = "claude-code"
        };
        var bytes = System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(env) + "\n");
        await peer.GetStream().WriteAsync(bytes);

        using var reader = new StreamReader(peer.GetStream(), System.Text.Encoding.UTF8);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(line);
        var response = JObject.Parse(line!);
        Assert.False(response.Value<bool>("ok"));
        Assert.Equal("TIMEOUT", (string?)response["error"]?["code"]);

        var entry = Assert.Single(sessionLog.Entries);
        Assert.Equal("get_document_info", entry.ToolName);
        Assert.False(entry.Success);
        Assert.Contains("did not finish within 1500 ms", entry.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("claude-code", entry.ClientName);

        var logPath = Path.Combine(logDir, NwdCallLog.FileName);
        Assert.True(File.Exists(logPath));
        var diskLine = JObject.Parse(File.ReadAllLines(logPath).Single());
        Assert.Equal("get_document_info", diskLine.Value<string>("tool"));
        Assert.False(diskLine.Value<bool>("ok"));
        Assert.Contains("did not finish within 1500 ms", diskLine.Value<string>("error"), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class BlockingTimeoutCmd : INwdCommand
    {
        public string Name => "get_document_info";
        public bool IsReadOnly => true;
        public NwdCommandResult Execute(NwdCommandContext ctx, JObject parameters)
        {
            ctx.CancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
            ctx.CancellationToken.ThrowIfCancellationRequested();
            return NwdCommandResult.Success(Guid.Empty, new JObject(), new NwdResponseMeta());
        }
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
