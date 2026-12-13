using System;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Bimwright.Nwd.Shared.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

/// <summary>
/// SKILL-PROMPT-LOG (BW-MCP-UPGRADE-001): records skills/list, skills/get and skill resource reads, and the MCP Tasks
/// opt-in and lifecycle (eligible, create, dispatch, get, cancel, complete, fail), the events ipt-mcp logs, as lines
/// of the gateway call log (<see cref="ToolCallLog.FileName"/>, "tool" holds the MCP method or task event).
/// Like the rest of that log it is written only while call logging is on (off by default), so --disable-call-log
/// still writes nothing. A line holds a count, an allowlisted skill URI or a task id this gateway created, a status,
/// the session and a sanitized client name, never request text. Logging never changes the response.
/// </summary>
internal static class McpFeatureLogging
{
    internal const string TasksExtensionId = "io.modelcontextprotocol/tasks";
    private const string UnknownTask = "(unknown)";
    private const int MaxTokenLength = 64;
    private static readonly Regex CredentialTokenPattern = new(
        @"(?i)\b(?:bearer\s+\S+|(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization)\s*[:=]\s*\S+)",
        RegexOptions.Compiled);

    internal static void LogSkillList(bool enabled, int count, long durationMs, McpServer? server, JsonRpcRequest? request)
        => Write(enabled, "skills/list", count >= 0, durationMs, server, request, new JObject { ["count"] = count });

    internal static void LogSkillGet(bool enabled, string? uri, bool ok, long durationMs, McpServer? server, JsonRpcRequest? request, UserSkillStore? userSkills = null)
        => Write(enabled, "skills/get", ok, durationMs, server, request, new JObject { ["uri"] = SkillLabel(uri, userSkills) });

    internal static void LogSkillRead(bool enabled, string? uri, bool ok, long durationMs, McpServer? server, JsonRpcRequest? request, UserSkillStore? userSkills = null)
    {
        if (uri is null || !uri.StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
            return;
        Write(enabled, "skills/read", ok, durationMs, server, request, new JObject { ["uri"] = SkillLabel(uri, userSkills) });
    }

    /// <summary>
    /// The SDK's own opt-in test (SEP-2663): a 2026-07-28 or later request that declares the Tasks extension in its
    /// client capabilities. Only such a request gets a task.
    /// </summary>
    internal static bool HasTaskOptIn(JsonRpcRequest? request)
    {
        if (!IsJuly2026OrLater(request?.Context?.ProtocolVersion))
            return false;
        if (request?.Context?.ClientCapabilities?.Extensions?.ContainsKey(TasksExtensionId) == true)
            return true;
        return request?.Params?["_meta"]?["io.modelcontextprotocol/clientCapabilities"]?["extensions"] is JsonObject extensions
            && extensions.ContainsKey(TasksExtensionId);
    }

    internal static bool IsJuly2026OrLater(string? protocolVersion)
        => protocolVersion is { Length: 10 } && protocolVersion[4] == '-' && protocolVersion[7] == '-'
            && string.CompareOrdinal(protocolVersion, "2026-07-28") >= 0;

    internal static void LogTaskEligible(bool enabled, string tool, bool asTask, McpServer? server, JsonRpcRequest? request)
        => Write(enabled, "tasks/eligible", true, 0, server, request, new JObject
        {
            ["tool"] = FormatToken(tool),
            ["mode"] = asTask ? "task" : "sync",
            ["protocol"] = FormatToken(request?.Context?.ProtocolVersion ?? server?.NegotiatedProtocolVersion),
        });

    // The lifecycle lines below come from the task store, which has no request: they carry the task id (one this
    // gateway created; an id it does not hold is written as "(unknown)") and no session or client.
    internal static void LogTaskCreate(bool enabled, string taskId)
        => Write(enabled, "tasks/create", true, 0, null, null, new JObject { ["task"] = taskId }, caller: false);

    internal static void LogTaskDispatch(bool enabled, string taskId, string command, bool readOnly)
        => Write(enabled, "tasks/dispatch", true, 0, null, null,
            new JObject { ["task"] = taskId, ["command"] = FormatToken(command), ["read_only"] = readOnly }, caller: false);

    internal static void LogTaskGet(bool enabled, string? taskId, string status)
        => Write(enabled, "tasks/get", status is not ("missing" or "expired"), 0, null, null,
            new JObject { ["task"] = taskId ?? UnknownTask, ["status"] = status }, caller: false);

    internal static void LogTaskCancel(bool enabled, string? taskId, string stage)
        => Write(enabled, "tasks/cancel", stage == "pre_dispatch", 0, null, null,
            new JObject { ["task"] = taskId ?? UnknownTask, ["stage"] = stage }, caller: false);

    internal static void LogTaskComplete(bool enabled, string taskId, bool isError, bool afterCancel, long durationMs)
        => Write(enabled, "tasks/complete", !isError, durationMs, null, null,
            new JObject { ["task"] = taskId, ["is_error"] = isError, ["after_cancel"] = afterCancel }, caller: false);

    internal static void LogTaskFail(bool enabled, string taskId, bool afterCancel, long durationMs)
        => Write(enabled, "tasks/fail", false, durationMs, null, null,
            new JObject { ["task"] = taskId, ["after_cancel"] = afterCancel }, caller: false);

    /// <summary>
    /// A bundled skill's URI, "(user)" for a saved user skill (rvt-mcp label, Q9 9.3), or "(unknown)": a URI the
    /// client made up is never written.
    /// </summary>
    internal static string SkillLabel(string? uri, UserSkillStore? userSkills = null)
        => NwdSkills.TryFindByUri(uri, out var def) ? def.Uri : userSkills?.TryFindByUri(uri, out _) == true ? "(user)" : "(unknown)";

    internal static string FormatToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(unknown)";
        var trimmed = CredentialTokenPattern.Replace(value.Trim(), "***");
        var sb = new StringBuilder(Math.Min(trimmed.Length, MaxTokenLength));
        foreach (var ch in trimmed)
        {
            if (sb.Length >= MaxTokenLength)
                break;
            sb.Append(char.IsWhiteSpace(ch) || char.IsControl(ch) ? '_' : ch);
        }
        return sb.ToString();
    }

    private static void Write(bool enabled, string method, bool ok, long durationMs,
        McpServer? server, JsonRpcRequest? request, JObject fields, bool caller = true)
    {
        if (!enabled)
            return;
        try
        {
            if (caller)
            {
                fields["session"] = FormatToken(server?.SessionId ?? "stdio");
                fields["client"] = FormatToken(server?.ClientInfo?.Name ?? request?.Context?.ClientInfo?.Name);
            }
            NwdCallLog.Record(method, fields.ToString(Formatting.None), ok, durationMs, error: null, resultJson: null,
                enabled: true, fileName: ToolCallLog.FileName);
        }
        catch
        {
            // Passive logging must never fail an MCP request.
        }
    }
}
