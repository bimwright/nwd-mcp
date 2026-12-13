using System;
using System.Text;
using System.Text.RegularExpressions;
using Bimwright.Nwd.Shared.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server;

/// <summary>
/// SKILL-PROMPT-LOG (BW-MCP-UPGRADE-001): records skills/list, skills/get and skill resource reads, the events
/// ipt-mcp logs, as lines of the gateway call log (<see cref="ToolCallLog.FileName"/>, "tool" holds the MCP method).
/// Like the rest of that log it is written only while call logging is on (off by default), so --disable-call-log
/// still writes nothing. A line holds a count or an allowlisted skill URI, the session and a sanitized client name,
/// never request text. Logging never changes the response.
/// </summary>
internal static class McpFeatureLogging
{
    private const int MaxTokenLength = 64;
    private static readonly Regex CredentialTokenPattern = new(
        @"(?i)\b(?:bearer\s+\S+|(?:auth[_-]?token|access[_-]?token|refresh[_-]?token|id[_-]?token|api[_-]?key|apikey|password|passwd|client[_-]?secret|authorization)\s*[:=]\s*\S+)",
        RegexOptions.Compiled);

    internal static void LogSkillList(bool enabled, int count, long durationMs, McpServer? server, JsonRpcRequest? request)
        => Write(enabled, "skills/list", count >= 0, durationMs, server, request, new JObject { ["count"] = count });

    internal static void LogSkillGet(bool enabled, string? uri, bool ok, long durationMs, McpServer? server, JsonRpcRequest? request)
        => Write(enabled, "skills/get", ok, durationMs, server, request, new JObject { ["uri"] = SkillLabel(uri) });

    internal static void LogSkillRead(bool enabled, string? uri, bool ok, long durationMs, McpServer? server, JsonRpcRequest? request)
    {
        if (uri is null || !uri.StartsWith("skill://", StringComparison.OrdinalIgnoreCase))
            return;
        Write(enabled, "skills/read", ok, durationMs, server, request, new JObject { ["uri"] = SkillLabel(uri) });
    }

    /// <summary>A bundled skill's URI, or "(unknown)": a URI the client made up is never written.</summary>
    internal static string SkillLabel(string? uri) => NwdSkills.TryFindByUri(uri, out var def) ? def.Uri : "(unknown)";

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
        McpServer? server, JsonRpcRequest? request, JObject fields)
    {
        if (!enabled)
            return;
        try
        {
            fields["session"] = FormatToken(server?.SessionId ?? "stdio");
            fields["client"] = FormatToken(server?.ClientInfo?.Name ?? request?.Context?.ClientInfo?.Name);
            NwdCallLog.Record(method, fields.ToString(Formatting.None), ok, durationMs, error: null, resultJson: null,
                enabled: true, fileName: ToolCallLog.FileName);
        }
        catch
        {
            // Passive logging must never fail an MCP request.
        }
    }
}
