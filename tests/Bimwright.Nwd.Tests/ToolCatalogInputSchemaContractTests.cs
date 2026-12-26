using System.Reflection;
using System.Text.Json;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Bake;
using Bimwright.Nwd.Server.CodeModules;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Presentation.History;
using Bimwright.Nwd.Shared.Scripting;
using Bimwright.Nwd.Shared.ToolBaker;
using Bimwright.Nwd.Shared.ToolCatalog;
using Bimwright.Nwd.Tests.Helpers;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Contract test invoking every plugin-dispatched [McpServerTool] against a loopback FakePlugin,
/// capturing the exact wire JObject params, and running ActivityInputInspector.Inspect against
/// ToolCatalogBuilder / ToolCatalogStore to guarantee zero IsExtra parameters.
/// </summary>
[Collection("Call log")]
public sealed class ToolCatalogInputSchemaContractTests : IDisposable
{
    private const string Nwc = @"C:\models\site.nwc";
    private const string HelperCode = "public static class ContractHelper { public static int Inc(int n) => n + 1; }";
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed record Case(string Tool, string ExpectedCommand, Func<FakePlugin, Task<string>> Invoke);

    public void Dispose()
    {
        ToolCatalogStore.Clear();
    }

    private static readonly Case[] PluginCases =
    {
        // files / files_write
        new("nwd_list_recent_files", "list_recent_files", p => new FileTools(p.Client).ListRecentFiles(10, Ct)),
        new("nwd_open_file", "open_file", p => new FileWriteTools(p.Client).OpenFile(Nwc, false, Ct)),
        new("nwd_import_model", "import_model", p => new FileWriteTools(p.Client).ImportModel(Nwc, "merge", Ct)),
        // query
        new("nwd_health_check", "health_check", p => new QueryTools(p.Client).HealthCheck(Ct, check_updates: false)),
        new("nwd_get_document_info", "get_document_info", p => new QueryTools(p.Client).GetDocumentInfo(Ct)),
        new("nwd_get_model_statistics", "get_model_statistics", p => new QueryTools(p.Client).GetModelStatistics(Ct)),
        new("nwd_get_model_tree", "get_model_tree", p => new QueryTools(p.Client).GetModelTree(3, 50, "inline", Ct)),
        new("nwd_get_item_properties", "get_item_properties", p => new QueryTools(p.Client).GetItemProperties("0:0:6", Ct)),
        new("nwd_batch_get_properties", "batch_get_properties", p => new QueryTools(p.Client).BatchGetProperties(new[] { "0:0", "0:1" }, 2, "inline", Ct)),
        new("nwd_find_items", "find_items", p => new QueryTools(p.Client).FindItems("""{"category":"Item","property":"Name","operator":"contains","value":"Pipe"}""", 5, Ct)),
        new("nwd_find_items_by_name", "find_items_by_name", p => new QueryTools(p.Client).FindItemsByName("Pipe", true, 5, "inline", Ct)),
        // selection / selection_write
        new("nwd_get_current_selection", "get_current_selection", p => new SelectionTools(p.Client).GetCurrentSelection(Ct)),
        new("nwd_clear_selection", "clear_selection", p => new SelectionWriteTools(p.Client).ClearSelection(Ct)),
        new("nwd_select_items_by_search", "select_items_by_search", p => new SelectionWriteTools(p.Client).SelectItemsBySearch("""[{"value":"Pipe"}]""", Ct)),
        // sets
        new("nwd_list_sets", "list_sets", p => new SetsTools(p.Client, new ServerState(p.Config)).ListSets(Ct)),
        new("nwd_get_selection_set_items", "get_selection_set_items", p => new SetsTools(p.Client, new ServerState(p.Config)).GetSelectionSetItems("Clash/Pipes", Ct)),
        new("nwd_execute_search_set", "execute_search_set", p => new SetsTools(p.Client, new ServerState(p.Config)).ExecuteSearchSet("Clash/Pipes", true, Ct)),
        // clash / clash_write
        new("nwd_list_clash_tests", "list_clash_tests", p => new ClashTools(p.Client).ListClashTests(Ct)),
        new("nwd_get_clash_results", "get_clash_results", p => new ClashTools(p.Client).GetClashResults("Pipes vs Ducts", new[] { "new" }, 50, 100, Ct)),
        new("nwd_create_clash_test", "create_clash_test", p => new ClashWriteTools(p.Client).CreateClashTest("Pipes vs Beams", new[] { "Pipes" }, new[] { "0:2" }, "hard", 1, Ct)),
        new("nwd_run_clash_test", "run_clash_test", p => new ClashWriteTools(p.Client).RunClashTest("Pipes vs Ducts", Ct)),
        new("nwd_update_clash_results", "update_clash_results", p => new ClashWriteTools(p.Client).UpdateClashResults("Pipes vs Ducts", new[] { "Clash1" }, "approved", "MEP team", "Move duct up", Ct)),
        // view / view_write
        new("nwd_list_viewpoints", "list_viewpoints", p => new ViewTools(p.Client).ListViewpoints(Ct)),
        new("nwd_get_current_viewpoint", "get_current_viewpoint", p => new ViewTools(p.Client).GetCurrentViewpoint(Ct)),
        new("nwd_goto_viewpoint", "goto_viewpoint", p => new ViewWriteTools(p.Client).GotoViewpoint("3D View/{3D}", Ct)),
        new("nwd_save_viewpoint", "save_viewpoint", p => new ViewWriteTools(p.Client).SaveViewpoint("review-1", Ct)),
        // visibility
        new("nwd_hide_items", "hide_items", p => new VisibilityWriteTools(p.Client).HideItems(new[] { "0:0:6" }, false, Ct)),
        new("nwd_unhide_all", "unhide_all", p => new VisibilityWriteTools(p.Client).UnhideAll(Ct)),
        // code (with data + resolved modules + compile_only + result_contract)
        new("nwd_send_code", "send_code", async p =>
        {
            await SeedCodeModuleAsync(p.Config);
            using var doc = JsonDocument.Parse("""{"limit":10}""");
            return await new CodeTools(p.Client).SendCode(
                "ContractHelper.Inc(1);",
                data: doc.RootElement,
                result_contract: "task_v1",
                modules: new[] { "contract_helper" },
                compile_only: true,
                usage_context: "test",
                ct: Ct);
        }),
        new("nwd_save_code_module", "send_code", p => new CodeTools(p.Client).SaveCodeModule("contract_helper", HelperCode, "Helper", null, null, Ct)),
        // baker
        new("nwd_run_baked_tool", "run_baked_tool", p =>
        {
            SeedBakedTool(p.Config);
            return new ToolBakerWriteTools(p.Client, p.Config).RunBakedTool("baked_tree", """{"max_depth":2}""", "inline", Ct);
        }),
        new("nwd_accept_bake_suggestion", "apply_bake", p =>
        {
            SeedSuggestion(p.Config);
            return new ToolBakerWriteTools(p.Client, p.Config).AcceptBakeSuggestion("sug-1", "baked_find", Ct);
        }),
        // meta (plugin-dispatched paths)
        new("nwd_report_task_result", "report_task_result", p => new MetaTools(p.Client).ReportTaskResult("task-1", "completed", "Found 3 pipes", "Details", Ct)),
        new("nwd_switch_target", "health_check", p => new MetaTools(p.Client).SwitchTarget(p.TargetId, rebind: false, verify: true, Ct)),
    };

    private static readonly string[] LocalOnlyTools =
    {
        "nwd_list_available_targets",
        "nwd_get_current_target",
        "nwd_get_report_history",
        "nwd_list_baked_tools",
        "nwd_list_bake_suggestions",
        "nwd_create_bake_issue_draft",
        "nwd_dismiss_bake_suggestion",
        "nwd_list_code_modules",
        "nwd_delete_code_module",
        "nwd_save_skill",
        "nwd_delete_skill",
    };

    public static IEnumerable<object[]> PluginCaseNames() => PluginCases.Select(c => new object[] { c.Tool });

    [Fact]
    public void Every_registered_tool_is_covered_by_contract_or_local_partition()
    {
        var surface = Program.ResolveToolTypesForRegistration(new NwdMcpConfig
            {
                Toolsets = new() { "all" },
                EnableSendCode = true,
                EnableToolBaker = true,
                EnableAdaptiveBake = true
            })
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(n => n != null)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        var covered = PluginCases.Select(c => c.Tool)
            .Concat(LocalOnlyTools)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(surface, covered);
    }

    [Theory]
    [MemberData(nameof(PluginCaseNames))]
    public async Task Wire_params_match_tool_catalog_schema_with_zero_IsExtra_parameters(string toolName)
    {
        var c = PluginCases.Single(x => x.Tool == toolName);
        using var plugin = new FakePlugin(readOnly: false, documentTarget: true, confirmed: true, scriptInputs: true)
        {
            Reply = BuildContractReply
        };

        // Build full catalog (all toolsets enabled) as the gateway does when pushing to the plugin.
        var catalogConfig = new NwdMcpConfig
        {
            Toolsets = new() { "all" },
            EnableSendCode = true,
            EnableToolBaker = true,
            EnableAdaptiveBake = true
        };
        var catalogPayload = ToolCatalogBuilder.Build(catalogConfig);
        Assert.Null(ToolCatalogStore.AcceptJson(catalogPayload));

        await c.Invoke(plugin);

        var env = plugin.Single();
        Assert.Equal(c.ExpectedCommand, env.Command);

        var catalogEntry = ToolCatalogStore.FindTool(env.Command);
        Assert.NotNull(catalogEntry);
        Assert.False(string.IsNullOrWhiteSpace(catalogEntry!.ParametersSchema));

        var wireJson = JsonConvert.SerializeObject(env.Params, Formatting.None);
        var model = ActivityInputInspector.Inspect(catalogEntry.ParametersSchema, wireJson);
        Assert.False(model.ParseFailed, $"{toolName}: wire JSON failed to parse: {wireJson}");

        var extras = model.Parameters.Where(p => p.IsExtra).Select(p => p.Name).ToArray();
        Assert.True(extras.Length == 0,
            $"{toolName} ({env.Command}) produced IsExtra parameters [{string.Join(", ", extras)}] for wire {wireJson} against schema {catalogEntry.ParametersSchema}");
    }

    [Fact]
    public async Task FiltersJson_and_wire_renames_are_classified_as_matched_Passed_parameters()
    {
        var catalogPayload = ToolCatalogBuilder.Build(new NwdMcpConfig
        {
            Toolsets = new() { "all" },
            EnableSendCode = true,
            EnableToolBaker = true,
            EnableAdaptiveBake = true
        });
        Assert.Null(ToolCatalogStore.AcceptJson(catalogPayload));

        // nwd_find_items: filtersJson -> filters
        using (var plugin = new FakePlugin(scriptInputs: true) { Reply = BuildContractReply })
        {
            await new QueryTools(plugin.Client).FindItems("""{"category":"Item","property":"Name","operator":"contains","value":"Pipe"}""", 5, Ct);
            var env = plugin.Single();
            var model = ActivityInputInspector.Inspect(
                ToolCatalogStore.FindTool(env.Command)!.ParametersSchema,
                JsonConvert.SerializeObject(env.Params, Formatting.None));
            Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "filters" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
        }

        // nwd_select_items_by_search: filtersJson -> filters
        using (var plugin = new FakePlugin(scriptInputs: true) { Reply = BuildContractReply })
        {
            await new SelectionWriteTools(plugin.Client).SelectItemsBySearch("""[{"value":"Pipe"}]""", Ct);
            var env = plugin.Single();
            var model = ActivityInputInspector.Inspect(
                ToolCatalogStore.FindTool(env.Command)!.ParametersSchema,
                JsonConvert.SerializeObject(env.Params, Formatting.None));
            Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "filters" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
        }

        // nwd_send_code: data -> data_json, modules -> resolved_modules
        using (var plugin = new FakePlugin(scriptInputs: true) { Reply = BuildContractReply })
        {
            await SeedCodeModuleAsync(plugin.Config);
            using var doc = JsonDocument.Parse("""{"limit":10}""");
            await new CodeTools(plugin.Client).SendCode("ContractHelper.Inc(1);", data: doc.RootElement, modules: new[] { "contract_helper" }, ct: Ct);
            var env = plugin.Single();
            var model = ActivityInputInspector.Inspect(
                ToolCatalogStore.FindTool(env.Command)!.ParametersSchema,
                JsonConvert.SerializeObject(env.Params, Formatting.None));
            Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "data_json" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "resolved_modules" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
        }

        // nwd_run_baked_tool: paramsJson -> params, plus tool_record
        using (var plugin = new FakePlugin(scriptInputs: true) { Reply = BuildContractReply })
        {
            SeedBakedTool(plugin.Config);
            await new ToolBakerWriteTools(plugin.Client, plugin.Config).RunBakedTool("baked_tree", """{"max_depth":2}""", "inline", Ct);
            var env = plugin.Single();
            var model = ActivityInputInspector.Inspect(
                ToolCatalogStore.FindTool(env.Command)!.ParametersSchema,
                JsonConvert.SerializeObject(env.Params, Formatting.None));
            Assert.DoesNotContain(model.Parameters, p => p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "params" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
            Assert.Contains(model.Parameters, p => p.Name == "tool_record" && p.State == ActivityInputValueState.Passed && !p.IsExtra);
        }
    }

    private static NwdCommandResult BuildContractReply(NwdCommandEnvelope env)
    {
        if (env.Command == "send_code" && env.Params[ScriptProtocol.CompileOnlyKey]?.Value<bool>() == true)
        {
            var modules = env.Params[ScriptProtocol.ResolvedModulesKey] as JArray ?? new JArray();
            return NwdCommandResult.Success(env.Id, new JObject
            {
                ["ok"] = true,
                ["result"] = null,
                ["stdout"] = "",
                ["error"] = null,
                ["compiled"] = true,
                ["compile_only"] = true,
                ["executed"] = false,
                ["diagnostics"] = new JArray(),
                ["compile_host"] = new JObject
                {
                    ["host_year"] = 2025,
                    ["runtime_identity"] = ".NET Framework 4.8.9300.0",
                    ["process_id"] = 4242
                },
                ["module_signatures"] = new JObject(modules.Select(m =>
                    new JProperty((string)m["name"]!, new JArray("class ContractHelper", "ContractHelper.int Inc(int n)"))))
            }, new NwdResponseMeta { DocumentId = FakePlugin.DocumentId, DocumentTitle = "fake.nwd" });
        }

        if (env.Command == "apply_bake")
        {
            return NwdCommandResult.Success(env.Id, new JObject
            {
                ["success"] = true,
                ["description"] = "Baked tool",
                ["params_schema"] = "{\"type\":\"object\",\"properties\":{}}",
                ["source_code"] = "// baked"
            }, new NwdResponseMeta { DocumentId = FakePlugin.DocumentId, DocumentTitle = "fake.nwd" });
        }

        return NwdCommandResult.Success(
            env.Id,
            new JObject { ["echo"] = env.Command },
            new NwdResponseMeta { DocumentId = FakePlugin.DocumentId, DocumentTitle = "fake.nwd" });
    }

    private static Task SeedCodeModuleAsync(NwdMcpConfig config)
        => CodeModuleCore.Store(config).SaveAsync(
            "contract_helper",
            HelperCode,
            "Helper",
            null,
            null,
            (_, _) => Task.FromResult(new CodeModuleCompilation(2025, ".NET Framework 4.8.9300.0", new[] { "class ContractHelper" })));

    private static void SeedBakedTool(NwdMcpConfig config)
    {
        BakePaths.EnsureDir(config);
        using var db = new BakeDb(BakePaths.Db(config));
        db.Migrate();
        db.TryInsertRegistryRecord(new BakedToolRecord
        {
            Name = "baked_tree",
            Description = "test",
            Source = "preset",
            HandlerTool = "get_model_tree",
            ParamsSchema = "{\"type\":\"object\",\"properties\":{\"max_depth\":{\"type\":\"integer\"}}}"
        });
    }

    private static void SeedSuggestion(NwdMcpConfig config)
    {
        BakePaths.EnsureDir(config);
        using var db = new BakeDb(BakePaths.Db(config));
        db.Migrate();
        db.UpsertSuggestion(new BakeSuggestionRecord
        {
            Id = "sug-1",
            ClusterKey = "sug-1",
            Source = "preset",
            Title = "Find Pipes",
            Description = "Find pipes by name",
            State = BakeSuggestionStates.Open,
            PayloadJson = "{\"tool\":\"find_items_by_name\",\"fixed_args\":{\"name\":\"Pipe\"}}"
        });
    }
}
