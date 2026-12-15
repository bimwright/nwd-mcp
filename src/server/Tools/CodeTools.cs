using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.CodeModules;
using Bimwright.Nwd.Shared.Scripting;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class CodeTools
{
    private const string Legacy = "legacy";
    private const string TaskV1 = "task_v1";
    private static readonly string[] UsageContexts = { "project", "test", "unknown" };
    private readonly PluginClient _client;
    public CodeTools(PluginClient client) => _client = client;

    [McpServerTool(Name = "nwd_send_code"), Description(
        "Run a C# script inside Navisworks on its UI thread. doc is the active Document; the value of the last expression comes back as result and Console output as stdout. " +
        "Imported: System, System.Collections.Generic, System.Linq, Autodesk.Navisworks.Api (and Bimwright.Nwd.Scripting with task_v1). " +
        "Batch edits in using (var t = doc.BeginTransaction(\"name\")) { ...; t.Commit(); }: Navisworks requires Commit after the edits and cannot roll a transaction back, so edits made before an exception stay. " +
        "A compile or runtime error returns ok=false with the first 20 diagnostics, or the cause's type and message, masked and without a stack trace. Return warnings and skipped items in the result. " +
        "Put values that change from run to run (names, ids, lists, numbers) in data, not in the code: the script reads them as data[\"key\"] (Newtonsoft JToken). " +
        "result_contract=\"task_v1\" (default \"legacy\"): the script must return McpTaskResult.Pass(value) or McpTaskResult.Fail(code, message, details?) (imported automatically); " +
        "the response carries _task{contract, status: passed|failed|not_reported, error{code, message}}, Fail sets ok=false, and no McpTaskResult fails with TASK_RESULT_REQUIRED. " +
        "Fail does not undo changes the script already made. Loaded DLLs whose metadata cannot be read are left out of the compile and listed in skipped_references. " +
        "Navisworks is blocked while the script runs, so keep it short and do not await. Output above 1 MiB auto-spills to a local same-machine file with schema and preview; there is no output parameter. " +
        "modules: names of helper modules saved with nwd_save_code_module; they compile with the script (and everything they require), so the script can call their types and methods. " +
        "compile_only=true compiles the script with its modules and data and returns compiled, compile_only, executed=false and diagnostics[{source,line,column,code,message,severity}] (source is script or module:<name>); nothing runs and no confirmed document is needed. " +
        "compile_only and modules need a plug-in from the same release; an older one gets SCRIPT_INPUTS_UNSUPPORTED and nothing is sent. " +
        "usage_context=project|test labels real work versus testing in the gateway call log only.")]
    public Task<string> SendCode(
        string code,
        [Description("JSON input; the script sees it as the variable `data` (JToken). Omit when the script needs none.")] JsonElement? data = null,
        [Description("\"legacy\" (default) or \"task_v1\": return McpTaskResult.Pass/Fail and read _task.")] string result_contract = Legacy,
        [Description("Names of saved code modules to compile with the script (nwd_list_code_modules). Omit when none.")] string[]? modules = null,
        [Description("Compile and return diagnostics without running the script. Default false.")] bool compile_only = false,
        [Description("project for real model work, test for testing nwd-mcp itself, unknown (default). Recorded in the gateway call log only.")] string usage_context = "unknown",
        CancellationToken ct = default)
    {
        if (result_contract is not (Legacy or TaskV1))
            return Task.FromResult(Error("INVALID_ARGUMENT", "result_contract must be \"legacy\" or \"task_v1\""));
        if (!UsageContexts.Contains(usage_context, StringComparer.Ordinal))
            return Task.FromResult(Error("INVALID_ARGUMENT", "usage_context must be \"project\", \"test\" or \"unknown\""));
        if (!TryData(data, out var dataJson, out var dataError))
            return Task.FromResult(Error("INVALID_ARGUMENT", dataError!));
        var p = new JObject { ["code"] = code };
        // Only sent when set, so a plain request keeps its wire shape for older plug-ins.
        if (dataJson != null) p["data_json"] = dataJson;
        if (result_contract == TaskV1) p["result_contract"] = TaskV1;
        // Q9: modules resolve here, from the local store, and travel with their source; the plug-in checks each hash again.
        if (modules is { Length: > 0 })
        {
            try { p[ScriptProtocol.ResolvedModulesKey] = ScriptModuleWire.ToWire(CodeModuleCore.Store(_client.Config).Resolve(modules).Modules); }
            catch (ScriptContractException ex) { return Task.FromResult(Error(ex.ErrorCode, ex.Message)); }
        }
        if (compile_only) p[ScriptProtocol.CompileOnlyKey] = true;
        return Call("send_code", p, ct);
    }

    [McpServerTool(Name = "nwd_save_code_module", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description(
        "Save a reusable C# helper module for nwd_send_code after a compile-only check on the bound Navisworks: the module is compiled with the modules it requires, nothing runs and no confirmed document is needed. " +
        "name: 1-64 lowercase letters, digits or underscores, starting with a letter. code: declarations only (types and methods, no top-level statements or fields), at most 64 KiB. " +
        "requires: names of saved modules it uses. expected_hash is optional: when given it must equal the module's current hash from nwd_list_code_modules, else MODULE_CONFLICT and nothing changes; omitted creates or replaces. " +
        "Credential-like values are refused (SCRIPT_SOURCE_NOT_STORABLE); pass them at run time in data. A compile error returns SCRIPT_COMPILE_FAILED with diagnostics and saves nothing. " +
        "Stored in %LOCALAPPDATA%\\Bimwright\\nwd-mcp\\modules; Navisworks undo cannot restore it. " +
        "Example: {\"name\":\"math_helper\",\"code\":\"public static class MathHelper { public static int Twice(int n) => n * 2; }\",\"requires\":[]}.")]
    public Task<string> SaveCodeModule(string name, string code,
        [Description("Optional single-line description, at most 500 characters.")] string description = "",
        [Description("Names of saved modules this module uses. Omit when none.")] string[]? requires = null,
        [Description("Optional current hash from nwd_list_code_modules; a mismatch refuses the save (MODULE_CONFLICT).")] string? expected_hash = null,
        CancellationToken ct = default)
        => CodeModuleCore.SaveAsync(_client, name, code, description, requires, expected_hash, ct);

    [McpServerTool(Name = "nwd_delete_code_module", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description(
        "Delete a saved code module from local storage without Navisworks. Refused while another module requires it (MODULE_IN_USE); there is no force delete. " +
        "expected_hash is optional: when given it must equal the current hash from nwd_list_code_modules, else MODULE_CONFLICT and nothing changes. " +
        "Navisworks undo cannot restore it. Example: {\"name\":\"math_helper\"}.")]
    public string DeleteCodeModule(string name,
        [Description("Optional current hash from nwd_list_code_modules; a mismatch refuses the delete (MODULE_CONFLICT).")] string? expected_hash = null)
        => CodeModuleCore.Delete(_client.Config, name, expected_hash);

    /// <summary>
    /// send_code <c>data</c>, read the way the plug-in prelude reads <c>data_json</c>: one JSON value, no duplicate keys,
    /// dates stay strings, other numbers must be finite doubles. Its compact text travels as <c>data_json</c>.
    /// </summary>
    internal static bool TryData(JsonElement? data, out string? json, out string? error)
    {
        json = null;
        error = null;
        if (data is not { } element || element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;
        try
        {
            using var reader = new JsonTextReader(new StringReader(element.GetRawText()))
            {
                DateParseHandling = DateParseHandling.None,
                FloatParseHandling = FloatParseHandling.Double
            };
            var token = JToken.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            var bad = ((token as JContainer)?.DescendantsAndSelf() ?? new[] { token }).OfType<JValue>()
                .FirstOrDefault(v => v.Value is double d && (double.IsInfinity(d) || double.IsNaN(d)));
            if (bad != null)
            {
                error = $"data number at '{bad.Path}' is not a finite double; send it as a string";
                return false;
            }
            json = token.ToString(Formatting.None);
            return true;
        }
        catch (JsonReaderException ex)
        {
            error = "data is not valid JSON for the script: " + ex.Message;
            return false;
        }
    }

    private static string Error(string code, string message)
        => JsonConvert.SerializeObject(new { ok = false, error = new { code, message } }, Formatting.None);

    private async Task<string> Call(string command, JObject p, CancellationToken ct)
    {
        try
        {
            var data = await _client.SendAsync(command, p, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return Error(ex.Code, ex.Message);
        }
    }
}
