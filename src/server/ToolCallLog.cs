using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Logging;
using ModelContextProtocol.Protocol;

namespace Bimwright.Nwd.Server;

/// <summary>Records the final MCP outcome, including tools that do not reach the plug-in.</summary>
internal sealed class ToolCallLog(bool enabled)
{
    internal const string FileName = "nwd-mcp-calls.jsonl";

    public ValueTask<CallToolResult> InvokeAsync(string? name,
        IDictionary<string, JsonElement>? arguments, Func<ValueTask<CallToolResult>> next)
        => InvokeWithArgumentOverrideAsync(name, arguments, async () => (await next(), (string?)null));

    /// <summary>
    /// Runs <paramref name="next"/> and logs its outcome. When <paramref name="next"/> returns a non-null
    /// <c>ArgumentsOverride</c> (e.g. BW-ARGS-001 A9 key-only rejection payload), that string is logged instead
    /// of raw <paramref name="arguments"/>.
    /// </summary>
    public async ValueTask<CallToolResult> InvokeWithArgumentOverrideAsync(string? name,
        IDictionary<string, JsonElement>? arguments,
        Func<ValueTask<(CallToolResult Result, string? ArgumentsOverride)>> next)
    {
        if (!enabled) return (await next()).Result;
        var clock = Stopwatch.StartNew();
        CallToolResult? result = null;
        string? argumentsOverride = null;
        string? error = null;
        try
        {
            (result, argumentsOverride) = await next();
            return result;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            throw;
        }
        finally
        {
            // Recording is best effort and must never replace the tool's outcome.
            try
            {
                var loggedArgs = argumentsOverride ?? JsonSerializer.Serialize(arguments);
                NwdCallLog.Record(name, loggedArgs,
                    result is not null && result.IsError != true, clock.ElapsedMilliseconds,
                    error, result is null ? null : JsonSerializer.Serialize(result),
                    enabled: true, fileName: FileName);
            }
            catch { }
        }
    }
}
