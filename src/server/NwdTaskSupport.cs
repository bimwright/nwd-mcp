using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Nwd.Server;

/// <summary>
/// Opt-in MCP Tasks (SEP-2663; BW-MCP-UPGRADE-001 TASK-OPT-IN, TASK-CANCEL-HONEST, TASK-TIMING) for the two nwd tools
/// that run long on large models: <c>nwd_import_model</c> (appends or merges a model file, waits up to 5 minutes) and
/// <c>nwd_find_items</c> (one Navisworks search over the whole model, read-only). Only these accept a task, and only
/// when a 2026-07-28 client opts in with <c>io.modelcontextprotocol/tasks</c>; every other call, and every call from
/// a client that does not opt in, stays synchronous. A task ends with the same tool result as the synchronous call.
/// </summary>
internal static class NwdTaskSupport
{
    internal static readonly IReadOnlyCollection<string> TaskEnabledTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "nwd_find_items",
        "nwd_import_model",
    };

    /// <summary>Optional for the task tools, Synchronous for every other tool.</summary>
    internal static McpTaskExecutionMode ModeFor(string? toolName)
        => toolName is { Length: > 0 } && TaskEnabledTools.Contains(toolName)
            ? McpTaskExecutionMode.Optional
            : McpTaskExecutionMode.Synchronous;

    internal static McpTaskExecutionMode SelectExecutionMode(RequestContext<CallToolRequestParams> request, bool log)
    {
        var mode = ModeFor(request?.Params?.Name);
        if (mode != McpTaskExecutionMode.Synchronous)
            McpFeatureLogging.LogTaskEligible(log, request!.Params!.Name,
                McpFeatureLogging.HasTaskOptIn(request.JsonRpcRequest), request.Server, request.JsonRpcRequest);
        return mode;
    }

    /// <summary>
    /// Serves Tasks when a task tool registers for <paramref name="config"/>; otherwise registers nothing, so a
    /// configuration without one (for example <c>--toolsets meta</c>) does not advertise Tasks.
    /// </summary>
    internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, NwdMcpConfig config, NwdTaskStore? store = null)
    {
        var registered = Program.ResolveToolMethodsForRegistration(config)
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name);
        if (!registered.Any(name => name is not null && TaskEnabledTools.Contains(name)))
            return mcp;

        var log = config.EnableCallLog;
        return mcp.WithTasks(store ?? new NwdTaskStore(log), options => options.ExecutionModeSelector = request => SelectExecutionMode(request, log));
    }
}
