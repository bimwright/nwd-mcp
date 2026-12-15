using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Infrastructure;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;

namespace Bimwright.Nwd.Server;

/// <summary>
/// The MCP task a tool call runs in, carried into the background execution that <c>WithTasks</c> starts (SEP-2663).
/// <see cref="PluginClient"/> sends the command with the task id as its envelope id and marks the task dispatched
/// right before the first byte is written.
/// </summary>
internal sealed class NwdTaskContext
{
    private static readonly AsyncLocal<NwdTaskContext?> Slot = new();

    internal static NwdTaskContext? Current
    {
        get => Slot.Value;
        set => Slot.Value = value;
    }

    internal string TaskId { get; }
    internal NwdTaskStore Store { get; }
    internal volatile bool DispatchedToHost;

    internal NwdTaskContext(string taskId, NwdTaskStore store)
    {
        TaskId = taskId;
        Store = store;
    }

    /// <summary>False when the task was cancelled first: nothing may be sent to Navisworks.</summary>
    internal bool TryMarkDispatched(string command, CancellationToken ct)
    {
        if (!Store.TryMarkDispatched(TaskId, command, ct))
            return false;
        DispatchedToHost = true;
        return true;
    }
}

/// <summary>
/// <see cref="IMcpTaskStore"/> for nwd-mcp's opt-in MCP Tasks (BW-MCP-UPGRADE-001 TASK-OPT-IN, TASK-CANCEL-HONEST /
/// FC-BUSY-04, TASK-TIMING), ported from ipt-mcp. Each task is bound 1:1 to the envelope id of the command it sends.
/// A task cancelled before dispatch ends <c>cancelled</c> and nothing reaches Navisworks. Once the command is sent,
/// Navisworks cannot stop it, so a cancel keeps the task <c>working</c> with a warning and the task ends with the
/// plug-in's real reply; it never reports <c>cancelled</c> for a command Navisworks may still run. Results are kept
/// for 1 hour after the task ends; a working task is never evicted. Tasks live in this process: on stdio they end
/// when the server exits, and a new server knows none of them (nwd-mcp has no operation ledger to recover them).
/// </summary>
internal sealed class NwdTaskStore : IMcpTaskStore
{
    // TASK-TIMING: Claude Code's guidance is to keep task results for at least 1 hour and poll every 10-30 s for
    // work over a minute.
    internal static readonly TimeSpan RecommendedTimeToLive = TimeSpan.FromHours(1);
    internal const long RecommendedPollIntervalMs = 10_000;

    // A short bounded wait in tasks/get on a working task, so a fast task (a quick search) ends on the client's first
    // poll instead of after a 10 s poll interval (ipt-mcp / rvt-mcp parity).
    internal static readonly TimeSpan DefaultGetWaitTimeout = TimeSpan.FromMilliseconds(500);

    private static readonly long SweepIntervalTicks = TimeSpan.FromSeconds(30).Ticks;

    private sealed class TaskRecord
    {
        public readonly object Sync = new();
        public McpTaskInfo Info = null!;
        public bool DispatchedToHost;
        public bool CancelRequestedAfterDispatch;
        public readonly TaskCompletionSource<bool> TerminalSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ConcurrentDictionary<string, TaskRecord> _tasks = new(StringComparer.Ordinal);
    private readonly bool _log;
    private readonly TimeSpan _timeToLive;
    private readonly long _pollIntervalMs;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly TimeSpan _getWaitTimeout;
    private long _lastSweepTicks;

    public event Action<InputResponseReceivedEventArgs>? InputResponseReceived;

    /// <param name="logEnabled">The gateway's call-log choice: task lines are written only when it is on (SKILL-PROMPT-LOG rule).</param>
    internal NwdTaskStore(
        bool logEnabled = false,
        TimeSpan? timeToLive = null,
        long pollIntervalMs = RecommendedPollIntervalMs,
        Func<DateTimeOffset>? utcNow = null,
        TimeSpan? getWaitTimeout = null)
    {
        if (pollIntervalMs <= 0)
            throw new ArgumentOutOfRangeException(nameof(pollIntervalMs), "Poll interval must be positive.");
        if (timeToLive is { } ttl && ttl <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeToLive), "Time to live must be positive.");
        var waitTimeout = getWaitTimeout ?? DefaultGetWaitTimeout;
        if (waitTimeout < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(getWaitTimeout), "Get wait timeout must be non-negative.");
        _log = logEnabled;
        _timeToLive = timeToLive ?? RecommendedTimeToLive;
        _pollIntervalMs = pollIntervalMs;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _getWaitTimeout = waitTimeout;
        _lastSweepTicks = _utcNow().UtcTicks;
    }

    // Must stay synchronous (no async/await): setting NwdTaskContext.Current here changes the caller's
    // ExecutionContext before the SDK's Task.Run captures it for the background execution of the tool.
    public Task<McpTaskInfo> CreateTaskAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = _utcNow();
        SweepExpired(now);

        var taskId = Guid.NewGuid().ToString("N");
        var info = new McpTaskInfo(
            taskId,
            McpTaskStatus.Working,
            now,
            now,
            _timeToLive,
            _pollIntervalMs,
            $"Starting in the gateway (requestId={taskId}); not sent to Navisworks yet.");

        _tasks[taskId] = new TaskRecord { Info = info };
        NwdTaskContext.Current = new NwdTaskContext(taskId, this);
        McpFeatureLogging.LogTaskCreate(_log, taskId);
        return Task.FromResult(info);
    }

    internal bool TryMarkDispatched(string taskId, string command, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || !_tasks.TryGetValue(taskId, out var record))
            return false;

        var readOnly = NwdCommandCatalog.TryGet(command ?? "", out var info) && info.IsReadOnly;
        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status) || record.CancelRequestedAfterDispatch || ct.IsCancellationRequested)
                return false;

            record.DispatchedToHost = true;
            record.Info = record.Info with
            {
                LastUpdatedAt = _utcNow(),
                StatusMessage = readOnly
                    ? $"Running in Navisworks (requestId={taskId}); read-only. The task ends if this stdio server exits."
                    : $"Running in Navisworks (requestId={taskId}). The task ends if this stdio server exits; if it does, check the document state in Navisworks before resending."
            };
            McpFeatureLogging.LogTaskDispatch(_log, taskId, command ?? "", readOnly);
            return true;
        }
    }

    public async Task<McpTaskInfo?> GetTaskAsync(string taskId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(taskId) || !_tasks.TryGetValue(taskId, out var record))
        {
            McpFeatureLogging.LogTaskGet(_log, null, "missing");
            return null;
        }

        if (_getWaitTimeout > TimeSpan.Zero && !record.TerminalSignal.Task.IsCompleted)
        {
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var delayTask = Task.Delay(_getWaitTimeout, delayCts.Token);
            var winner = await Task.WhenAny(record.TerminalSignal.Task, delayTask).ConfigureAwait(false);
            delayCts.Cancel();
            if (winner == delayTask)
                cancellationToken.ThrowIfCancellationRequested();
        }

        var now = _utcNow();
        lock (record.Sync)
        {
            if (IsExpired(record.Info, now))
            {
                _tasks.TryRemove(taskId, out _);
                McpFeatureLogging.LogTaskGet(_log, taskId, "expired");
                return null;
            }

            McpFeatureLogging.LogTaskGet(_log, taskId, FormatStatus(record.Info.Status));
            return record.Info;
        }
    }

    public Task SetCompletedAsync(string taskId, JsonElement result, CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        var isError = IsToolErrorResult(result);
        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var afterCancel = record.CancelRequestedAfterDispatch;
            var message = afterCancel
                ? (isError
                    ? $"Completed with error after cancellation was requested (requestId={taskId}). Navisworks could not stop the command it had started; read this result and check the document state in Navisworks before resending."
                    : $"Completed after cancellation was requested (requestId={taskId}). Navisworks could not stop the command it had started, so it ran to the end; read this result and check the document state in Navisworks before resending.")
                : !record.DispatchedToHost
                    ? (isError
                        ? $"Completed with error before anything was sent to Navisworks (requestId={taskId}); read this result before retrying."
                        : $"Completed in the gateway (requestId={taskId}).")
                    : (isError
                        ? $"Completed with error (requestId={taskId}); read this result before retrying."
                        : $"Completed (requestId={taskId}).");

            var now = _utcNow();
            record.Info = record.Info with
            {
                Status = McpTaskStatus.Completed,
                Result = result,
                StatusMessage = message,
                LastUpdatedAt = now,
            };
            McpFeatureLogging.LogTaskComplete(_log, taskId, isError, afterCancel, Elapsed(record.Info, now));
        }

        record.TerminalSignal.TrySetResult(true);
        return Task.CompletedTask;
    }

    public Task SetFailedAsync(string taskId, JsonElement error, CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var afterCancel = record.CancelRequestedAfterDispatch;
            var message = record.DispatchedToHost
                ? $"Failed after the command was sent to Navisworks (requestId={taskId}); it may have run. Check the document state in Navisworks before resending."
                : $"Failed before anything was sent to Navisworks (requestId={taskId}).";

            var now = _utcNow();
            record.Info = record.Info with
            {
                Status = McpTaskStatus.Failed,
                Error = error,
                StatusMessage = message,
                LastUpdatedAt = now,
            };
            McpFeatureLogging.LogTaskFail(_log, taskId, afterCancel, Elapsed(record.Info, now));
        }

        record.TerminalSignal.TrySetResult(true);
        return Task.CompletedTask;
    }

    public Task<bool> SetCancelledAsync(string taskId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(taskId) || !_tasks.TryGetValue(taskId, out var record))
        {
            McpFeatureLogging.LogTaskCancel(_log, null, "missing");
            return Task.FromResult(false);
        }

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
            {
                McpFeatureLogging.LogTaskCancel(_log, taskId, "terminal");
                return Task.FromResult(false);
            }

            // TASK-CANCEL-HONEST (FC-BUSY-04): Navisworks cannot stop a command it has started. Keep the task working
            // with a warning and let it end with the plug-in's real reply; never claim cancelled.
            if (record.DispatchedToHost)
            {
                record.CancelRequestedAfterDispatch = true;
                record.Info = record.Info with
                {
                    StatusMessage = $"Cancellation requested after the command was sent to Navisworks (requestId={taskId}). Navisworks cannot stop a command it has started: it may still be running or may already have taken effect. Wait for the final result and check the document state in Navisworks before resending.",
                    LastUpdatedAt = _utcNow(),
                };
                McpFeatureLogging.LogTaskCancel(_log, taskId, "post_dispatch");
                return Task.FromResult(false);
            }

            record.Info = record.Info with
            {
                Status = McpTaskStatus.Cancelled,
                StatusMessage = $"Cancelled before dispatch to Navisworks (requestId={taskId}); nothing was sent, so nothing ran.",
                LastUpdatedAt = _utcNow(),
            };
            McpFeatureLogging.LogTaskCancel(_log, taskId, "pre_dispatch");
        }

        record.TerminalSignal.TrySetResult(true);
        return Task.FromResult(true);
    }

    public Task ResolveInputRequestsAsync(
        string taskId,
        IDictionary<string, InputResponse> inputResponses,
        CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        var resolved = new List<InputResponseReceivedEventArgs>();
        lock (record.Sync)
        {
            if (!IsTerminal(record.Info.Status) && record.Info.InputRequests is { Count: > 0 } currentRequests && inputResponses != null)
            {
                var remaining = currentRequests.ToImmutableDictionary();
                foreach (var kvp in inputResponses)
                {
                    if (remaining.ContainsKey(kvp.Key))
                    {
                        remaining = remaining.Remove(kvp.Key);
                        resolved.Add(new InputResponseReceivedEventArgs
                        {
                            TaskId = taskId,
                            RequestId = kvp.Key,
                            Response = kvp.Value,
                        });
                    }
                }

                record.Info = record.Info with
                {
                    InputRequests = remaining,
                    Status = remaining.Count == 0 ? McpTaskStatus.Working : McpTaskStatus.InputRequired,
                    LastUpdatedAt = _utcNow(),
                };
            }
        }

        foreach (var args in resolved)
            InputResponseReceived?.Invoke(args);

        return Task.CompletedTask;
    }

    public Task SetInputRequestsAsync(
        string taskId,
        IDictionary<string, InputRequest> inputRequests,
        CancellationToken cancellationToken = default)
    {
        if (!_tasks.TryGetValue(taskId, out var record))
            throw new InvalidOperationException($"Task '{taskId}' not found.");

        lock (record.Sync)
        {
            if (IsTerminal(record.Info.Status))
                return Task.CompletedTask;

            var merged = record.Info.InputRequests?.ToImmutableDictionary() ?? ImmutableDictionary<string, InputRequest>.Empty;
            if (inputRequests != null)
            {
                foreach (var kvp in inputRequests)
                    merged = merged.SetItem(kvp.Key, kvp.Value);
            }

            record.Info = record.Info with
            {
                InputRequests = merged,
                Status = McpTaskStatus.InputRequired,
                LastUpdatedAt = _utcNow(),
            };
        }

        return Task.CompletedTask;
    }

    /// <summary>TASK-TIMING: only an ended task expires, counted from when it ended.</summary>
    internal static bool IsExpired(McpTaskInfo info, DateTimeOffset now)
        => IsTerminal(info.Status)
            && info.TimeToLive is { } ttl
            && now - info.LastUpdatedAt > ttl;

    internal void SweepExpired(DateTimeOffset now)
    {
        var last = Volatile.Read(ref _lastSweepTicks);
        if (now.UtcTicks - last < SweepIntervalTicks)
            return;
        if (Interlocked.CompareExchange(ref _lastSweepTicks, now.UtcTicks, last) != last)
            return;

        foreach (var kvp in _tasks)
        {
            bool expired;
            lock (kvp.Value.Sync)
                expired = IsExpired(kvp.Value.Info, now);
            if (expired)
                _tasks.TryRemove(kvp.Key, out _);
        }
    }

    private static bool IsTerminal(McpTaskStatus status)
        => status is McpTaskStatus.Completed or McpTaskStatus.Failed or McpTaskStatus.Cancelled;

    private static long Elapsed(McpTaskInfo info, DateTimeOffset now)
        => Math.Max(0, (long)(now - info.CreatedAt).TotalMilliseconds);

    /// <summary>A tool error: <c>isError</c>, or nwd's <c>{"ok":false}</c> body (<see cref="ToolErrorFlag"/>).</summary>
    private static bool IsToolErrorResult(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
            return false;
        if (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True)
            return true;
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array && content.GetArrayLength() > 0)
        {
            var first = content[0];
            if (first.ValueKind == JsonValueKind.Object
                && first.TryGetProperty("text", out var text)
                && text.ValueKind == JsonValueKind.String)
                return ToolErrorFlag.IsFailure(text.GetString());
        }
        return false;
    }

    private static string FormatStatus(McpTaskStatus status) => status switch
    {
        McpTaskStatus.Working => "working",
        McpTaskStatus.Completed => "completed",
        McpTaskStatus.Failed => "failed",
        McpTaskStatus.Cancelled => "cancelled",
        McpTaskStatus.InputRequired => "input_required",
        _ => "unknown",
    };
}
