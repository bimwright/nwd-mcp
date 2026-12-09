using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

/// <summary>
/// BW-ARGS-001 argument check for tools/call, run before the SDK binds arguments (rvt-mcp v2.5.3 parity).
/// Missing required parameters are rejected with INVALID_ARGUMENT before dispatch (A1).
/// Undeclared top-level keys on non-read-only tools (including unannotated nwd_send_code), or keys targeting
/// safety/scope parameters (e.g. discardChanges, maxDepth, maxItems, output, verify, rebind), are also rejected
/// before dispatch so a misspelled flag can never trigger an unintended mutation or unscoped read.
/// Ordinary undeclared keys on read-only tools still run and carry <c>_ignored_arguments</c> (A2/A3).
/// Only key and parameter names are reported or logged on rejection, never values (A8/A9).
/// Exceptions from SDK binding or the tool body pass through unchanged (A4 deferred, A7).
/// </summary>
internal static class ToolArgumentGuard
{
    internal const int MaxKeys = 32;
    internal const int MaxNameLength = 64;

    private static readonly HashSet<string> SafetyOrScopeKeys = new(StringComparer.Ordinal)
    {
        "discardchanges",
        "hide",
        "mode",
        "rebind",
        "verify",
        "select",
        "exact",
        "maxitems",
        "maxdepth",
        "limit",
        "output",
        "resultcontract",
        "checkupdates"
    };

    /// <summary>
    /// Wires the single CallTool filter shared by Program.cs and protocol tests:
    /// client name stamping, ToolCallLog with key-only rejection logging (A9), ToolArgumentGuard,
    /// TargetCallContext/TargetErrorPayload, ResponseBudget, and ToolErrorFlag.
    /// </summary>
    internal static IMcpServerBuilder AddCallFilter(
        IMcpServerBuilder mcp,
        PluginClient pluginClient,
        ResponseBudget responseBudget,
        ToolCallLog callLog)
        => mcp.WithRequestFilters(f => f.AddCallToolFilter(next => async (request, ct) =>
        {
            // Stamp clientInfo.name on every call so the toast title follows the latest caller (FC-TST-03).
            if (request.Server?.ClientInfo?.Name is { } clientName && !string.IsNullOrWhiteSpace(clientName))
                PluginClient.ClientName = clientName;
            return await callLog.InvokeWithArgumentOverrideAsync(request.Params?.Name, request.Params?.Arguments, async () =>
            {
                var (result, rejectedArguments) = await InvokeAsync(request, async (req, token) =>
                {
                    // Pin the binding generation on arrival (BW-TARGET-001 §6.6) and surface target refusals intact.
                    using var targetCall = TargetCallContext.Begin(pluginClient.Generation);
                    return TargetErrorPayload.Apply(await next(req, token));
                }, ct);
                if (rejectedArguments is not null)
                    return (ToolErrorFlag.Apply(result), rejectedArguments);
                result = responseBudget.Apply(request.Params?.Name, request.Params?.Arguments, result);
                return (ToolErrorFlag.Apply(result), null);
            });
        }));

    /// <summary>
    /// Runs <paramref name="next"/> unless required arguments are missing or disallowed unknown keys were supplied.
    /// <c>RejectedArguments</c> is the key-only JSON payload replacing raw arguments in call logs on rejection; null otherwise.
    /// </summary>
    internal static async ValueTask<(CallToolResult Result, string? RejectedArguments)> InvokeAsync(
        RequestContext<CallToolRequestParams> request,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        CancellationToken ct)
    {
        // Unknown tool (A5) or a schema without declared properties: the SDK keeps its own behavior.
        if (request.MatchedPrimitive is not McpServerTool tool
            || !TryReadSchema(tool.ProtocolTool.InputSchema, out var properties, out var required, out var extraAllowed))
            return (await next(request, ct), null);

        var name = tool.ProtocolTool.Name;
        var arguments = request.Params?.Arguments;
        var received = arguments?.Keys.ToList() ?? new List<string>();
        var missing = required.Where(key => arguments == null || !arguments.ContainsKey(key)).ToList();
        var unknown = extraAllowed ? new List<string>() : received.Where(key => !properties.ContainsKey(key)).ToList();
        var nestedUnder = arguments == null
            ? new List<string>()
            : unknown.Where(key => arguments.TryGetValue(key, out var value)
                && value.ValueKind == JsonValueKind.Object
                && value.EnumerateObject().Any(p => properties.ContainsKey(p.Name))).ToList();

        if (missing.Count > 0)
        {
            var payload = new JObject
            {
                ["rejected"] = true,
                ["reason"] = "missing_required",
                ["missing"] = Names(missing),
                ["unknown"] = Names(unknown),
                ["received_keys"] = Names(received)
            };
            return (MissingRejection(name, properties, required, missing, unknown, received, nestedUnder),
                payload.ToString(Formatting.None));
        }

        // Unannotated tools (such as nwd_send_code) have ReadOnlyHint == null, so !isReadOnly treats them strictly.
        var isReadOnly = tool.ProtocolTool.Annotations?.ReadOnlyHint == true;
        var rejectUnknown = unknown.Count > 0 && (!isReadOnly || unknown.Any(key => IsSafetyOrScopeMismatch(key, properties)));
        if (rejectUnknown)
        {
            var payload = new JObject
            {
                ["rejected"] = true,
                ["reason"] = "unknown_arguments",
                ["missing"] = Names(missing),
                ["unknown"] = Names(unknown),
                ["received_keys"] = Names(received)
            };
            return (UnknownRejection(name, properties, required, unknown, received, nestedUnder),
                payload.ToString(Formatting.None));
        }

        var result = await next(request, ct);
        if (unknown.Count > 0)
        {
            AttachIgnored(result, new JObject
            {
                ["unknown"] = Unknown(unknown, properties),
                ["note"] = IgnoredNote(name, nestedUnder)
            });
        }
        return (result, null);
    }

    private static bool IsSafetyOrScopeMismatch(string key, Dictionary<string, JsonElement> properties)
    {
        if (SafetyOrScopeKeys.Contains(Normalize(key)))
            return true;
        var suggested = Suggest(key, properties);
        return suggested != null && SafetyOrScopeKeys.Contains(Normalize(suggested));
    }

    private static CallToolResult MissingRejection(
        string tool,
        Dictionary<string, JsonElement> properties,
        List<string> required,
        List<string> missing,
        List<string> unknown,
        List<string> received,
        List<string> nestedUnder)
    {
        var quoted = string.Join(", ", missing.Take(MaxKeys).Select(key => "'" + Clip(key) + "'"));
        var summary = "Parameter validation failed: required "
            + (missing.Count == 1 ? $"field {quoted} is missing" : $"fields {quoted} are missing")
            + $" for {tool}.";
        var suggestions = new List<string> { $"Add {quoted} to the arguments of {tool}." };
        AppendUnknownSuggestions(suggestions, unknown, nestedUnder, properties);
        var suggestion = string.Join(" ", suggestions);
        var hint = ReceivedHint(received);

        return ErrorResult(
            summary + " " + suggestion,
            new JObject
            {
                ["missing"] = Names(missing),
                ["unknown"] = Unknown(unknown, properties),
                ["received"] = Names(received),
                ["expected"] = Expected(properties, required),
                ["suggestion"] = suggestion,
                ["hint"] = hint
            });
    }

    private static CallToolResult UnknownRejection(
        string tool,
        Dictionary<string, JsonElement> properties,
        List<string> required,
        List<string> unknown,
        List<string> received,
        List<string> nestedUnder)
    {
        var quoted = string.Join(", ", unknown.Take(MaxKeys).Select(key => "'" + Clip(key) + "'"));
        var summary = "Parameter validation failed: unknown "
            + (unknown.Count == 1 ? $"field {quoted} is not a parameter of {tool}." : $"fields {quoted} are not parameters of {tool}.");
        var suggestions = new List<string>();
        AppendUnknownSuggestions(suggestions, unknown, nestedUnder, properties);
        if (suggestions.Count == 0)
            suggestions.Add($"Remove {quoted} and retry with exact parameter names declared for {tool}.");
        var suggestion = string.Join(" ", suggestions);
        var hint = ReceivedHint(received);

        return ErrorResult(
            summary + " " + suggestion,
            new JObject
            {
                ["missing"] = new JArray(),
                ["unknown"] = Unknown(unknown, properties),
                ["received"] = Names(received),
                ["expected"] = Expected(properties, required),
                ["suggestion"] = suggestion,
                ["hint"] = hint
            });
    }

    private static void AppendUnknownSuggestions(
        List<string> suggestions,
        List<string> unknown,
        List<string> nestedUnder,
        Dictionary<string, JsonElement> properties)
    {
        foreach (var key in unknown.Take(MaxKeys))
        {
            var suggested = Suggest(key, properties);
            if (suggested != null)
                suggestions.Add($"Rename '{Clip(key)}' to '{suggested}'.");
        }
        foreach (var key in nestedUnder.Take(MaxKeys))
            suggestions.Add($"Move the parameters nested under '{Clip(key)}' to the top level of arguments.");
    }

    private static string ReceivedHint(List<string> received)
        => "Argument names are case-sensitive. Received keys: "
            + (received.Count == 0 ? "(none)" : string.Join(", ", received.Take(MaxKeys).Select(Clip))) + ".";

    private static CallToolResult ErrorResult(string message, JObject details)
    {
        // NWD error envelope (BW-ARGS-001 §3.1 / FC-ERR-04).
        var body = new JObject
        {
            ["ok"] = false,
            ["error"] = new JObject
            {
                ["code"] = "INVALID_ARGUMENT",
                ["message"] = message,
                ["details"] = details
            }
        };
        return new CallToolResult
        {
            Content = new List<ContentBlock> { new TextContentBlock { Text = body.ToString(Formatting.None) } },
            IsError = true
        };
    }

    private static string IgnoredNote(string tool, List<string> nestedUnder)
    {
        var note = $"These keys are not parameters of {tool} and were ignored; the call ran without them. "
            + "Argument names are case-sensitive.";
        return nestedUnder.Count == 0
            ? note
            : note + " Parameters appear to be nested under "
                + string.Join(", ", nestedUnder.Take(MaxKeys).Select(key => "'" + Clip(key) + "'")) + ".";
    }

    // A JSON object result gets a field; a JSON array or plain-text result gets a trailing line.
    private static void AttachIgnored(CallToolResult result, JObject ignored)
    {
        var block = result?.Content?.OfType<TextContentBlock>().FirstOrDefault();
        if (block == null) return;
        try
        {
            if (RawJson.Parse(block.Text ?? "") is JObject data)
            {
                data["_ignored_arguments"] = ignored;
                block.Text = data.ToString(Formatting.None);
                return;
            }
        }
        catch (Newtonsoft.Json.JsonException) { }
        block.Text = (block.Text ?? "") + "\n_ignored_arguments: " + ignored.ToString(Formatting.None);
    }

    private static JArray Unknown(List<string> unknown, Dictionary<string, JsonElement> properties)
        => new(unknown.Take(MaxKeys).Select(key =>
        {
            var entry = new JObject { ["key"] = Clip(key) };
            var target = Suggest(key, properties);
            if (target != null) entry["did_you_mean"] = target;
            return entry;
        }));

    private static JArray Expected(Dictionary<string, JsonElement> properties, List<string> required)
        => new(properties.Take(MaxKeys).Select(p => new JObject
        {
            ["name"] = Clip(p.Key),
            ["type"] = TypeOf(p.Value),
            ["required"] = required.Contains(p.Key)
        }));

    // Matches after removing '_'/'-' and ignoring case (discard_changes -> discardChanges, max_depth -> maxDepth).
    private static string? Suggest(string key, Dictionary<string, JsonElement> properties)
    {
        var normalized = Normalize(key);
        var match = properties.Keys.FirstOrDefault(p => Normalize(p) == normalized);
        return match == null ? null : Clip(match);
    }

    private static string Normalize(string key)
        => new string(key.Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-').ToArray()).ToLowerInvariant();

    private static JArray Names(IEnumerable<string> keys) => new(keys.Take(MaxKeys).Select(Clip));

    private static string Clip(string key) => key.Length > MaxNameLength ? key.Substring(0, MaxNameLength) : key;

    private static string TypeOf(JsonElement property)
    {
        if (property.ValueKind != JsonValueKind.Object || !property.TryGetProperty("type", out var type))
            return "any";
        if (type.ValueKind == JsonValueKind.Array)
        {
            var parts = type.EnumerateArray()
                .Where(t => t.ValueKind == JsonValueKind.String)
                .Select(t => t.GetString())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToArray();
            return parts.Length == 0 ? "any" : string.Join("|", parts);
        }
        return type.ValueKind == JsonValueKind.String ? type.GetString() ?? "any" : "any";
    }

    /// <summary>extraAllowed is true when the schema explicitly allows extra keys; those keys are then not unknown.</summary>
    private static bool TryReadSchema(
        JsonElement schema,
        out Dictionary<string, JsonElement> properties,
        out List<string> required,
        out bool extraAllowed)
    {
        properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        required = new List<string>();
        extraAllowed = false;
        if (schema.ValueKind != JsonValueKind.Object
            || !schema.TryGetProperty("properties", out var declared)
            || declared.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var property in declared.EnumerateObject())
            properties[property.Name] = property.Value;
        if (schema.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } reqName)
                    required.Add(reqName);
        }
        if (schema.TryGetProperty("additionalProperties", out var extra) && extra.ValueKind != JsonValueKind.False)
            extraAllowed = true;
        return true;
    }
}
