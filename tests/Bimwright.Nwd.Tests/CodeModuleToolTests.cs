using Bimwright.Nwd.Server.CodeModules;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Scripting;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Owner decision Q9 (9.1 send_code compile_only/usage_context, 9.2 Code Modules): shell cases for nwd_save_code_module,
/// nwd_list_code_modules and nwd_delete_code_module and the new nwd_send_code inputs, through the real server methods
/// against a loopback fake plug-in. Each checks the wire command (or that nothing was sent) and the returned data.
/// </summary>
public sealed class CodeModuleToolTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string MathCode = "public static class MathHelper { public static int Twice(int n) => n * 2; }";

    /// <summary>What a plug-in of this release answers to a compile-only send_code that compiled.</summary>
    private static NwdCommandResult CompiledReceipt(NwdCommandEnvelope env)
    {
        var modules = env.Params[ScriptProtocol.ResolvedModulesKey] as JArray ?? new JArray();
        return NwdCommandResult.Success(env.Id, new JObject
        {
            ["ok"] = true, ["result"] = null, ["stdout"] = "", ["error"] = null,
            ["compiled"] = true, ["compile_only"] = true, ["executed"] = false, ["diagnostics"] = new JArray(),
            ["compile_host"] = new JObject { ["host_year"] = 2025, ["runtime_identity"] = ".NET Framework 4.8.9300.0", ["process_id"] = 4242 },
            ["module_signatures"] = new JObject(modules.Select(m => new JProperty((string)m["name"]!, new JArray("class MathHelper", "MathHelper.int Twice(int n)"))))
        }, new NwdResponseMeta());
    }

    private static Task SaveDirect(FakePlugin plugin, string name, string code, string[]? requires = null)
        => CodeModuleCore.Store(plugin.Config).SaveAsync(name, code, null, requires, null,
            (_, _) => Task.FromResult(new CodeModuleCompilation(2025, ".NET Framework 4.8.9300.0", new[] { "class MathHelper" })));

    private static string ModuleFile(FakePlugin plugin, string name) => Path.Combine(plugin.Config.ModuleDirectory, name + ".json");

    // Q9 9.2 shell case: save sends one compile-only send_code with the resolved module and stores it after the receipt.
    // A compile-only check changes nothing, so it needs no confirmed document (ipt-mcp IsDryCompile parity).
    [Fact]
    public async Task Q9_save_code_module_compiles_on_the_plugin_without_running_then_stores_it()
    {
        using var plugin = new FakePlugin(confirmed: false, scriptInputs: true) { Reply = CompiledReceipt };
        var expected = new ScriptModuleRevision("math_helper", MathCode);

        var result = JObject.Parse(await new CodeTools(plugin.Client).SaveCodeModule("math_helper", MathCode, "Doubles numbers", null, null, Ct));

        var env = plugin.Single();
        Assert.Equal("send_code", env.Command);
        Assert.True(JToken.DeepEquals(JObject.Parse($$"""
            {"code":"null","compile_only":true,"resolved_modules":[{"name":"math_helper","code":{{Newtonsoft.Json.JsonConvert.ToString(MathCode)}},"hash":"{{expected.Hash}}","requires":[]}]}
            """), env.Params), env.Params.ToString());
        Assert.Null(env.DocumentTarget?.ExpectedDocumentId);
        Assert.True((bool?)result["ok"]);
        Assert.True((bool?)result["saved"]);
        Assert.Equal(expected.Hash, (string?)result["module"]?["hash"]);
        Assert.Equal("Doubles numbers", (string?)result["module"]?["description"]);
        Assert.Equal(new[] { "class MathHelper", "MathHelper.int Twice(int n)" }, ((JArray)result["module"]!["signatures"]!).Values<string>());
        Assert.Equal(2025, (int?)result["validation"]?["host_year"]);
        Assert.Equal("passed", (string?)result["validation"]?["compile"]);
        Assert.Null(result["_report"]);
        Assert.True(File.Exists(ModuleFile(plugin, "math_helper")));
    }

    // Q9 9.2 (coordinator check): real Navisworks API code names identifiers of 24+ characters. Nothing on the save
    // path masks or refuses long tokens: the source travels, is stored and is listed back byte for byte.
    [Fact]
    public async Task Q9_module_source_with_long_api_identifiers_is_saved_and_listed_verbatim()
    {
        const string code =
            "public static class NavisworksSelectionStatisticsHelper\n{\n" +
            "    public static int CountSelectedModelItemsInDocument(Autodesk.Navisworks.Api.Document activeNavisworksDocument)\n" +
            "        => activeNavisworksDocument.CurrentSelection.SelectedItems.Count;\n" +
            "    public static string DescribeClashResultCollectionIdentifier(Autodesk.Navisworks.Api.ModelItemCollection selectedModelItemCollection)\n" +
            "        => selectedModelItemCollection.Count + \" items\";\n}\n";
        using var plugin = new FakePlugin(scriptInputs: true) { Reply = CompiledReceipt };
        var tools = new CodeTools(plugin.Client);

        var saved = JObject.Parse(await tools.SaveCodeModule("selection_statistics", code, "Counts NavisworksSelectionStatisticsHelper items", null, null, Ct));
        var listed = JObject.Parse(new MetaTools(plugin.Client).ListCodeModules("selection", true, 0, 10));

        Assert.True((bool?)saved["saved"], saved.ToString());
        Assert.Equal(code, (string?)plugin.Single().Params[ScriptProtocol.ResolvedModulesKey]?[0]?["code"]);
        Assert.Equal(code, (string?)listed["modules"]?[0]?["code"]);
        Assert.Equal("Counts NavisworksSelectionStatisticsHelper items", (string?)listed["modules"]?[0]?["description"]);
        Assert.Equal(new ScriptModuleRevision("selection_statistics", code).Hash, (string?)listed["modules"]?[0]?["hash"]);
    }

    // Q9 9.2: a plug-in that did not confirm module support gets nothing (dwg-mcp SCRIPT_INPUTS_UNSUPPORTED), and nothing is saved.
    [Fact]
    public async Task Q9_save_code_module_is_refused_before_sending_to_a_plugin_without_send_code_v2()
    {
        using var plugin = new FakePlugin();

        var result = JObject.Parse(await new CodeTools(plugin.Client).SaveCodeModule("math_helper", MathCode, "", null, null, Ct));

        Assert.Equal(ScriptErrorCodes.InputsUnsupported, (string?)result["error"]?["code"]);
        Assert.Contains("No script was sent or executed", (string?)result["error"]?["message"]);
        Assert.Empty(plugin.Received);
        Assert.False(File.Exists(ModuleFile(plugin, "math_helper")));
    }

    [Fact]
    public async Task Q9_save_code_module_compile_error_returns_diagnostics_and_saves_nothing()
    {
        using var plugin = new FakePlugin(scriptInputs: true)
        {
            Reply = env => NwdCommandResult.Success(env.Id, new JObject
            {
                ["ok"] = false, ["result"] = null, ["stdout"] = "", ["error"] = "Compile error: module:math_helper(1,40): error CS1002: ; expected",
                ["compiled"] = false, ["compile_only"] = true, ["executed"] = false,
                ["diagnostics"] = new JArray(new JObject { ["source"] = "module:math_helper", ["line"] = 1, ["column"] = 40, ["code"] = "CS1002", ["message"] = "; expected", ["severity"] = "error" })
            }, new NwdResponseMeta())
        };

        var result = JObject.Parse(await new CodeTools(plugin.Client).SaveCodeModule("math_helper", "public static class MathHelper { int x }", "", null, null, Ct));

        Assert.Equal("send_code", plugin.Single().Command);
        Assert.Equal(ScriptErrorCodes.CompileFailed, (string?)result["error"]?["code"]);
        Assert.Equal("module:math_helper", (string?)result["diagnostics"]?[0]?["source"]);
        Assert.False(File.Exists(ModuleFile(plugin, "math_helper")));
    }

    // BW-PERM-001: the write tools are not registered in these modes; a direct call is refused as well (rvt-mcp CheckWritePolicy).
    [Fact]
    public async Task Q9_module_storage_changes_are_refused_under_read_only_and_with_send_code_off()
    {
        using (var readOnly = new FakePlugin(readOnly: true, scriptInputs: true) { Reply = CompiledReceipt })
        {
            await SaveDirect(readOnly, "math_helper", MathCode);
            var tools = new CodeTools(readOnly.Client);
            Assert.Equal("READ_ONLY", (string?)JObject.Parse(await tools.SaveCodeModule("other", MathCode, "", null, null, Ct))["error"]?["code"]);
            Assert.Equal("READ_ONLY", (string?)JObject.Parse(tools.DeleteCodeModule("math_helper", null))["error"]?["code"]);
            Assert.True(File.Exists(ModuleFile(readOnly, "math_helper")));
            Assert.Empty(readOnly.Received);
        }
        using (var off = new FakePlugin(scriptInputs: true) { Reply = CompiledReceipt })
        {
            off.Config.EnableSendCode = false;
            var tools = new CodeTools(off.Client);
            Assert.Equal("SEND_CODE_DISABLED", (string?)JObject.Parse(await tools.SaveCodeModule("other", MathCode, "", null, null, Ct))["error"]?["code"]);
            Assert.Equal("SEND_CODE_DISABLED", (string?)JObject.Parse(tools.DeleteCodeModule("other", null))["error"]?["code"]);
            Assert.Empty(off.Received);
        }
    }

    // Q9 9.2 shell case: list reads local storage only; include_code adds the source.
    [Fact]
    public async Task Q9_list_code_modules_reads_local_storage_without_the_plugin()
    {
        using var plugin = new FakePlugin(readOnly: true);
        await SaveDirect(plugin, "math_helper", MathCode);
        var meta = new MetaTools(plugin.Client);

        var withCode = JObject.Parse(meta.ListCodeModules("math", true, 0, 100));
        var withoutCode = JObject.Parse(meta.ListCodeModules("", false, 0, 100));
        var badPage = JObject.Parse(meta.ListCodeModules("", false, 0, 501));

        Assert.True((bool?)withCode["ok"]);
        Assert.Equal(1, (int?)withCode["total"]);
        Assert.False((bool?)withCode["has_more"]);
        var row = (JObject)withCode["modules"]![0]!;
        Assert.Equal("math_helper", (string?)row["name"]);
        Assert.Equal(new ScriptModuleRevision("math_helper", MathCode).Hash, (string?)row["hash"]);
        Assert.Equal("current", (string?)row["dependency_status"]);
        Assert.Equal(MathCode, (string?)row["code"]);
        Assert.Null(withoutCode["modules"]![0]!["code"]);
        Assert.Equal(ScriptErrorCodes.InputInvalid, (string?)badPage["error"]?["code"]);
        Assert.Empty(plugin.Received);
    }

    // Q9 9.2 shell case: delete changes local storage only; expected_hash is optional and a mismatch changes nothing.
    [Fact]
    public async Task Q9_delete_code_module_removes_local_storage_without_the_plugin()
    {
        using var plugin = new FakePlugin(scriptInputs: true);
        await SaveDirect(plugin, "math_helper", MathCode);
        var tools = new CodeTools(plugin.Client);

        var mismatch = JObject.Parse(tools.DeleteCodeModule("math_helper", new string('f', 64)));
        Assert.Equal(ScriptErrorCodes.ModuleConflict, (string?)mismatch["error"]?["code"]);
        Assert.True(File.Exists(ModuleFile(plugin, "math_helper")));

        var deleted = JObject.Parse(tools.DeleteCodeModule("math_helper", new ScriptModuleRevision("math_helper", MathCode).Hash));
        Assert.True((bool?)deleted["deleted"]);
        Assert.Equal("math_helper", (string?)deleted["name"]);
        Assert.False(File.Exists(ModuleFile(plugin, "math_helper")));
        Assert.Equal(ScriptErrorCodes.ModuleNotFound, (string?)JObject.Parse(tools.DeleteCodeModule("math_helper", null))["error"]?["code"]);
        Assert.Empty(plugin.Received);
    }

    // Q9 9.2: modules resolve on the gateway and travel with their source and hash, dependencies first.
    [Fact]
    public async Task Q9_send_code_with_modules_sends_the_resolved_sources_in_dependency_order()
    {
        using var plugin = new FakePlugin(scriptInputs: true);
        await SaveDirect(plugin, "base_helper", "public static class BaseHelper { }");
        await SaveDirect(plugin, "math_helper", MathCode, new[] { "base_helper" });

        await new CodeTools(plugin.Client).SendCode("MathHelper.Twice(21)", modules: new[] { "math_helper" }, ct: Ct);

        var env = plugin.Single();
        Assert.Equal("send_code", env.Command);
        var modules = (JArray)env.Params[ScriptProtocol.ResolvedModulesKey]!;
        Assert.Equal(new[] { "base_helper", "math_helper" }, modules.Select(m => (string?)m["name"]));
        Assert.Equal(MathCode, (string?)modules[1]!["code"]);
        Assert.Equal(new ScriptModuleRevision("math_helper", MathCode, new[] { "base_helper" }).Hash, (string?)modules[1]!["hash"]);
        Assert.Equal(new[] { "base_helper" }, ((JArray)modules[1]!["requires"]!).Values<string>());
        Assert.Null(env.Params[ScriptProtocol.CompileOnlyKey]);
        Assert.Equal(ScriptModuleWire.Parse(modules).Select(m => m.Hash), modules.Select(m => (string?)m["hash"]));
    }

    // Q9 9.1: compile_only goes on the wire, needs no confirmed document, and carries no _report (nothing ran).
    [Fact]
    public async Task Q9_send_code_compile_only_needs_no_confirmed_document_and_carries_no_report()
    {
        using var plugin = new FakePlugin(confirmed: false, scriptInputs: true);
        var tools = new CodeTools(plugin.Client);

        var dry = JObject.Parse(await tools.SendCode("1 +", compile_only: true, usage_context: "test", ct: Ct));
        var env = plugin.Single();
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"code":"1 +","compile_only":true}"""), env.Params), env.Params.ToString());
        Assert.Equal("send_code", (string?)dry["echo"]);
        Assert.Null(dry["_report"]);

        // Control: the same script without compile_only is a write and needs the confirmed document.
        var run = JObject.Parse(await tools.SendCode("1 +", ct: Ct));
        Assert.Equal("TARGET_UNCONFIRMED", (string?)run["error"]?["code"]);
        Assert.Single(plugin.Received);
    }

    // Q9 9.1/9.2, FC-PAIR-01 style: an older plug-in would ignore compile_only and run the script, or run it without
    // its modules, so both are refused before any byte is sent; a plain send_code still goes through.
    [Fact]
    public async Task Q9_compile_only_and_modules_are_refused_before_sending_to_a_plugin_without_send_code_v2()
    {
        using var plugin = new FakePlugin();
        await SaveDirect(plugin, "math_helper", MathCode);
        var tools = new CodeTools(plugin.Client);

        var dry = JObject.Parse(await tools.SendCode("1", compile_only: true, ct: Ct));
        var withModules = JObject.Parse(await tools.SendCode("MathHelper.Twice(2)", modules: new[] { "math_helper" }, ct: Ct));

        Assert.Equal(ScriptErrorCodes.InputsUnsupported, (string?)dry["error"]?["code"]);
        Assert.Equal(ScriptErrorCodes.InputsUnsupported, (string?)withModules["error"]?["code"]);
        Assert.Contains("No script was sent or executed", (string?)dry["error"]?["message"]);
        Assert.Empty(plugin.Received);

        await tools.SendCode("1", ct: Ct);
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"code":"1"}"""), plugin.Single().Params));
    }

    // Q9 9.1: usage_context follows rvt-mcp (project, test or unknown) and is a gateway call-log label only, never on the wire.
    [Fact]
    public async Task Q9_send_code_refuses_unknown_modules_and_bad_usage_context_before_sending()
    {
        using var plugin = new FakePlugin(scriptInputs: true);
        var tools = new CodeTools(plugin.Client);

        var missing = JObject.Parse(await tools.SendCode("1", modules: new[] { "nope" }, ct: Ct));
        var badName = JObject.Parse(await tools.SendCode("1", modules: new[] { "Bad-Name" }, ct: Ct));
        var badContext = JObject.Parse(await tools.SendCode("1", usage_context: "prod", ct: Ct));
        Assert.Equal(ScriptErrorCodes.ModuleNotFound, (string?)missing["error"]?["code"]);
        Assert.Equal(ScriptErrorCodes.InputInvalid, (string?)badName["error"]?["code"]);
        Assert.Equal("INVALID_ARGUMENT", (string?)badContext["error"]?["code"]);
        Assert.Empty(plugin.Received);

        await tools.SendCode("1", usage_context: "project", ct: Ct);
        Assert.True(JToken.DeepEquals(JObject.Parse("""{"code":"1"}"""), plugin.Single().Params));
    }
}
