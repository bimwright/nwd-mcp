using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Scripting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.CodeModules;

/// <summary>
/// The bodies of nwd_save_code_module, nwd_list_code_modules and nwd_delete_code_module (rvt-mcp CodeModuleToolCore
/// parity). Save compiles the module with everything it requires on the bound Navisworks (send_code compile_only,
/// nothing runs) and stores it only after a complete compile-only receipt. Results use the nwd error shape
/// {ok:false, error:{code, message}}.
/// </summary>
internal static class CodeModuleCore
{
    internal static CodeModuleStore Store(NwdMcpConfig config) => new(config.ModuleDirectory);

    internal static async Task<string> SaveAsync(PluginClient client, string name, string code, string? description,
        string[]? requires, string? expectedHash, CancellationToken ct)
    {
        if (WritePolicy(client.Config) is { } refused) return refused;
        JArray? diagnostics = null;
        try
        {
            var saved = await Store(client.Config).SaveAsync(name, code, description, requires, expectedHash, async (snapshot, token) =>
            {
                var request = new JObject
                {
                    ["code"] = "null",
                    [ScriptProtocol.CompileOnlyKey] = true,
                    [ScriptProtocol.ResolvedModulesKey] = ScriptModuleWire.ToWire(snapshot.Modules)
                };
                var receipt = await client.SendAsync("send_code", request, token) as JObject;
                diagnostics = receipt?["diagnostics"] as JArray;
                return Validate(receipt, name);
            }, ct);
            return new JObject
            {
                ["ok"] = true,
                ["saved"] = saved.Changed,
                ["unchanged"] = !saved.Changed,
                ["module"] = Describe(saved.Record),
                ["validation"] = new JObject
                {
                    ["compile"] = "passed",
                    ["module_manifest_hash"] = saved.Snapshot.ManifestHash,
                    ["host_year"] = saved.Validation.HostYear,
                    ["runtime_identity"] = saved.Validation.RuntimeIdentity,
                    ["native_verified"] = false,
                    ["runtime_observed"] = false
                }
            }.ToString(Formatting.None);
        }
        catch (ScriptContractException ex) { return Error(ex.ErrorCode, ex.Message, diagnostics); }
        catch (NwdGatewayException ex) { return Error(ex.Code, ex.Message); }
    }

    internal static string List(NwdMcpConfig config, string? nameFilter, bool includeCode, int startIndex, int limit)
    {
        try
        {
            var (items, total) = Store(config).ReadPage(nameFilter, startIndex, limit);
            var rows = new JArray(items.Select(item =>
            {
                var row = Describe(item.Record);
                row["dependency_status"] = item.DependencyStatus;
                if (includeCode) row["code"] = item.Record.Revision.Code;
                return (object)row;
            }).ToArray());
            var next = (long)startIndex + rows.Count;
            return new JObject
            {
                ["ok"] = true,
                ["modules"] = rows,
                ["total"] = total,
                ["start_index"] = startIndex,
                ["limit"] = limit,
                ["returned"] = rows.Count,
                ["has_more"] = next < total,
                ["next_start_index"] = next < total ? new JValue(next) : JValue.CreateNull()
            }.ToString(Formatting.None);
        }
        catch (ScriptContractException ex) { return Error(ex.ErrorCode, ex.Message); }
    }

    internal static string Delete(NwdMcpConfig config, string name, string? expectedHash)
    {
        if (WritePolicy(config) is { } refused) return refused;
        try
        {
            var deleted = Store(config).Delete(name, expectedHash);
            return new JObject { ["ok"] = true, ["deleted"] = true, ["name"] = name, ["hash"] = deleted.Revision.Hash }.ToString(Formatting.None);
        }
        catch (ScriptContractException ex) { return Error(ex.ErrorCode, ex.Message); }
    }

    /// <summary>The tools are not registered in these modes; this refuses a direct call too (rvt-mcp CheckWritePolicy).</summary>
    private static string? WritePolicy(NwdMcpConfig config)
        => config.ReadOnly ? Error("READ_ONLY", "Module storage changes are disabled in read-only mode.")
            : !config.EnableSendCode ? Error("SEND_CODE_DISABLED", "Module storage changes are disabled because send_code is off for this session.")
            : null;

    internal static JObject Describe(CodeModuleRecord record) => new()
    {
        ["name"] = record.Revision.Name,
        ["hash"] = record.Revision.Hash,
        ["description"] = record.Description,
        ["code_sha256"] = record.Revision.CodeSha256,
        ["byte_count"] = ScriptIdentity.Utf8Bytes(record.Revision.Code),
        ["requires"] = new JArray(record.Revision.Requires.Cast<object>().ToArray()),
        ["signatures"] = record.Signatures.DeepClone(),
        ["compiled_host"] = record.CompiledHost.DeepClone(),
        ["updated_at"] = record.UpdatedAt
    };

    /// <summary>
    /// The compile-only receipt must say the module compiled and nothing ran (rvt-mcp ValidateCompilation, reduced to
    /// what the Navisworks plug-in reports). Anything else refuses the save.
    /// </summary>
    internal static CodeModuleCompilation Validate(JObject? receipt, string name)
    {
        static bool True(JToken? token) => token?.Type == JTokenType.Boolean && (bool)token;
        static bool False(JToken? token) => token?.Type == JTokenType.Boolean && !(bool)token;
        if (receipt != null && False(receipt["compiled"]) && receipt["error"]?.Type == JTokenType.String)
            throw new ScriptContractException(ScriptErrorCodes.CompileFailed, (string)receipt["error"]! + " No module was saved.");
        var host = receipt?["compile_host"] as JObject;
        var signatures = (receipt?["module_signatures"] as JObject)?[name] as JArray;
        if (receipt == null || !True(receipt["ok"]) || !True(receipt["compiled"]) || !True(receipt["compile_only"]) || !False(receipt["executed"])
            || host?["host_year"]?.Type != JTokenType.Integer || (int)host["host_year"]! is < 2022 or > 2027
            || host["runtime_identity"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string?)host["runtime_identity"])
            || signatures == null || signatures.Count > 200 || signatures.Any(s => s.Type != JTokenType.String || ((string)s!).Length > 512))
            throw new ScriptContractException(ScriptErrorCodes.CompileFailed,
                "The compile-only receipt from Navisworks is incomplete; no module was saved. Update the server and plug-in together.");
        return new CodeModuleCompilation((int)host["host_year"]!, (string)host["runtime_identity"]!, signatures.Values<string>().Select(s => s!).ToArray());
    }

    internal static string Error(string code, string message, JArray? diagnostics = null)
    {
        var result = new JObject { ["ok"] = false, ["error"] = new JObject { ["code"] = code, ["message"] = message } };
        if (diagnostics is { Count: > 0 }) result["diagnostics"] = diagnostics;
        return result.ToString(Formatting.None);
    }
}
