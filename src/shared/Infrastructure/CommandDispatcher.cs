using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Bimwright.Nwd.Shared.Security;

namespace Bimwright.Nwd.Shared.Infrastructure;

public sealed class CommandDispatcher
{
    // Transient UI commands (D11) stay allowed in read-only mode, matching their MCP ReadOnly=true annotation.
    private static readonly HashSet<string> ReadOnlyTransientUiCommands = new(StringComparer.Ordinal)
    {
        "goto_viewpoint",
        "clear_selection",
        "select_items_by_search"
    };

    /// <summary>This Navisworks process, named in the nwd_switch_target step of a document refusal.</summary>
    public static readonly int HostProcessId = ReadProcessId();

    private static int ReadProcessId()
    {
        using var process = Process.GetCurrentProcess();
        return process.Id;
    }

    private readonly IReadOnlyDictionary<string, INwdCommand> _commands;
    private readonly int _maxResponseBytes;
    public CommandDispatcher(IReadOnlyDictionary<string, INwdCommand> commands, int maxResponseBytes)
    { _commands = commands; _maxResponseBytes = maxResponseBytes; }

    public NwdCommandResult Dispatch(NwdCommandContext ctx, NwdCommandEnvelope env)
    {
        var started = Stopwatch.StartNew();
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var rawCommand = env.Command ?? string.Empty;
        var cmdName = rawCommand.Trim();
        if (PolicyFailure(ctx, cmdName) is { } earlyFailure)
            return NwdCommandResult.Fail(env.Id, earlyFailure.Code, earlyFailure.Message, meta);
        if (!_commands.TryGetValue(rawCommand, out var cmd))
            return NwdCommandResult.Fail(env.Id, "INVALID_ARGUMENT", $"unknown command: {env.Command}", meta);
        if (PolicyFailure(ctx, cmd.Name.Trim()) is { } handlerFailure)
            return NwdCommandResult.Fail(env.Id, handlerFailure.Code, handlerFailure.Message, meta);
        if (!cmd.IsReadOnly && ctx.ReadOnly && !ReadOnlyTransientUiCommands.Contains(cmd.Name))
            return NwdCommandResult.Fail(env.Id, "READ_ONLY", $"{env.Command} is a write command and the server is read-only", meta);

        // Family contract FC-DOC-04 / FC-PAIR-01, on the UI thread right before the handler. Commands dispatched from
        // the transport thread must not read the document here: send_code checks it where its script runs
        // (SendCodeHandler), report_task_result is a read. Pairing is checked here for every command.
        var onHostThread = !NwdCommandCatalog.RunsOffUiThread(cmd.Name);
        DocumentStamp? before = onHostThread && ctx.ReadDocument != null ? ctx.ReadDocument() : null;
        if (before is { } b) { meta.DocumentId = b.Id; meta.DocumentTitle = b.Title; }
        if (DocumentTargetPolicy.Check(cmd.Name, cmd.IsReadOnly, ctx.DocumentTarget, before, HostProcessId) is { } refused)
            return NwdCommandResult.Fail(env.Id, refused.Code, refused.Message, meta);

        try
        {
            var result = cmd.Execute(ctx, env.Params ?? new JObject());
            Normalize(env, ctx, result, started);
            if (!result.Ok && result.Error != null && !string.IsNullOrEmpty(result.Error.Message))
                result.Error.Message = ErrorSanitizer.Sanitize(result.Error.Message);
            if (before is { } prior)
            {
                var after = ctx.ReadDocument!();
                result.Meta.DocumentId = after.Id;
                result.Meta.DocumentTitle = after.Title;
                if (result.Ok) result.Meta.RepinDocumentId = DocumentTargetPolicy.Repin(cmd.Name, ctx.DocumentTarget, prior, after);
            }
            var serialized = JsonConvert.SerializeObject(result.Data);
            if (!ResponseSizeGuard.Check(serialized, _maxResponseBytes, out var sizeError))
            {
                var message = cmd.IsReadOnly
                    ? sizeError!.Message
                    : sizeError!.Message + " The command already ran; do not blindly retry a mutation.";
                return NwdCommandResult.Fail(env.Id, sizeError!.Code, message, result.Meta);
            }
            return result;
        }
        // The caller's wait ended while the command was running: the transport answers TIMEOUT, outcome unknown (FC-BUSY-04).
        catch (OperationCanceledException) when (ctx.CancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return NwdCommandResult.Fail(env.Id, "API_ERROR", ErrorSanitizer.Sanitize(ex), meta);
        }
    }

    private static (string Code, string Message)? PolicyFailure(NwdCommandContext ctx, string normalizedName)
    {
        if (string.Equals(normalizedName, "send_code", StringComparison.OrdinalIgnoreCase) && !ctx.EnableSendCode)
            return ("SEND_CODE_DISABLED", "send_code is disabled in this Navisworks session. Leave BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE unset, or set it to 1.");
        if (string.Equals(normalizedName, "run_baked_tool", StringComparison.OrdinalIgnoreCase) && !ctx.EnableToolBaker)
            return ("TOOLBAKER_DISABLED", "ToolBaker is disabled in this Navisworks session.");
        if (string.Equals(normalizedName, "apply_bake", StringComparison.OrdinalIgnoreCase) && (!ctx.EnableToolBaker || !ctx.EnableAdaptiveBake))
            return ("ADAPTIVE_BAKE_DISABLED", "Adaptive bake is disabled in this Navisworks session.");
        return null;
    }

    private static void Normalize(NwdCommandEnvelope env, NwdCommandContext ctx, NwdCommandResult result, Stopwatch started)
    {
        result.Id = env.Id;
        result.Meta.TargetId ??= ctx.TargetId;
        result.Meta.NavisworksYear ??= ctx.NavisworksYear == 0 ? null : ctx.NavisworksYear;
        result.Meta.DurationMs = started.ElapsedMilliseconds;
    }
}
