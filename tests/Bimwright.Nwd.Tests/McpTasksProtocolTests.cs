using System.Diagnostics;
using System.IO.Pipelines;
using System.Reflection;
using System.Text.Json;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Opt-in MCP Tasks (BW-MCP-UPGRADE-001 §7.3: TASK-OPT-IN, TASK-CANCEL-HONEST / FC-BUSY-04, TASK-TIMING) through the
/// real registration (<see cref="Program.RegisterMcpSurface"/>) and the loopback fake plug-in, with an in-process
/// MCP client. Waits are generous because other suites load this machine; the TTL test uses an injected clock.
/// </summary>
// PluginClient.ClientName and NwdCallLog.DirectoryOverride are process-wide.
[Collection("Call log")]
public sealed class McpTasksProtocolTests : IDisposable
{
    internal const string ClientName = "nwd-tasks-client";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nwd-tasks-" + Guid.NewGuid().ToString("N"));
    private readonly string? _oldClientName = PluginClient.ClientName;

    public McpTasksProtocolTests()
    {
        Directory.CreateDirectory(_root);
        // Nothing these tests log may reach the real data folder.
        NwdCallLog.DirectoryOverride = _root;
    }

    public void Dispose()
    {
        PluginClient.ClientName = _oldClientName;
        NwdCallLog.DirectoryOverride = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    // TASK-OPT-IN: a 2026-07-28 client that opts in gets a task, whose command carries the task id as its envelope id;
    // without the opt-in, and on a 2025-11-25 connection, the same tool answers synchronously. The three connections
    // share one store, as reconnecting clients of one server process would.
    [Theory]
    [InlineData("nwd_find_items")]
    [InlineData("nwd_import_model")]
    public async Task TASK_OPT_IN_task_tools_return_a_task_only_when_a_2026_07_28_client_opts_in(string tool)
    {
        using var plugin = new FakePlugin();
        var store = new NwdTaskStore(pollIntervalMs: 25);

        await WithServerAsync(plugin, store, null, async (client, ct) =>
        {
            Assert.Equal("2026-07-28", client.NegotiatedProtocolVersion);
            var raw = await client.CallToolAsTaskAsync(Call(tool), ct);
            Assert.True(raw.IsTask);
            var taskId = raw.TaskCreated!.TaskId;
            var result = ResultOf(await WaitForCompletionAsync(client, taskId, ct));
            Assert.NotEqual(true, result.IsError);
            Assert.Equal(WireCommand(tool), (string?)JObject.Parse(Text(result))["echo"]);
            var sent = plugin.Single();
            Assert.Equal(WireCommand(tool), sent.Command);
            Assert.Equal(Guid.ParseExact(taskId, "N"), sent.Id);
        });

        plugin.Received.Clear();
        await WithServerAsync(plugin, store, null, async (client, ct) =>
        {
            var sync = await client.CallToolAsync(tool, Args(tool), cancellationToken: ct);
            Assert.NotEqual(true, sync.IsError);
            Assert.Equal(WireCommand(tool), (string?)JObject.Parse(Text(sync))["echo"]);
        });

        await WithServerAsync(plugin, store, "2025-11-25", async (client, ct) =>
        {
            Assert.Equal("2025-11-25", client.NegotiatedProtocolVersion);
            var legacy = await client.CallToolAsTaskAsync(Call(tool), ct);
            Assert.False(legacy.IsTask);
            Assert.Equal(WireCommand(tool), (string?)JObject.Parse(Text(legacy.Result!))["echo"]);
        });
        Assert.Equal(new[] { WireCommand(tool), WireCommand(tool) }, plugin.Received.Select(e => e.Command).ToArray());
    }

    // TASK-OPT-IN: every other tool stays synchronous even when the client opts in.
    [Theory]
    [InlineData("nwd_get_document_info")]
    [InlineData("nwd_batch_get_properties")]
    [InlineData("nwd_execute_search_set")]
    [InlineData("nwd_open_file")]
    [InlineData("nwd_list_available_targets")]
    public async Task TASK_OPT_IN_other_tools_stay_synchronous_even_when_the_client_opts_in(string tool)
    {
        using var plugin = new FakePlugin();
        await WithServerAsync(plugin, new NwdTaskStore(pollIntervalMs: 25), null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(Call(tool), ct);
            Assert.False(raw.IsTask);
            Assert.NotNull(raw.Result);
            Assert.NotEqual(true, raw.Result!.IsError);
        });
    }

    // TASK-OPT-IN: of all tools the full configuration registers, only nwd_find_items and nwd_import_model accept a task.
    [Fact]
    public void TASK_OPT_IN_only_nwd_find_items_and_nwd_import_model_accept_a_task()
    {
        var names = Program.ResolveToolMethodsForRegistration(new NwdMcpConfig { Toolsets = new() { "all" }, EnableSendCode = true })
            .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!)
            .ToArray();
        Assert.Equal(new[] { "nwd_find_items", "nwd_import_model" }, NwdTaskSupport.TaskEnabledTools.OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(NwdTaskSupport.TaskEnabledTools, tool => Assert.Contains(tool, names));
        foreach (var name in names)
            Assert.Equal(NwdTaskSupport.TaskEnabledTools.Contains(name) ? McpTaskExecutionMode.Optional : McpTaskExecutionMode.Synchronous,
                NwdTaskSupport.ModeFor(name));
    }

    // BW-PERM-001 Q5 (owner decision #9): on the real surface with Tasks, tools/list shows nwd_import_model as
    // destructive, with a description that says what it changes and how to undo it; it stays a task tool.
    [Fact]
    public async Task Q5_nwd_import_model_is_listed_destructive_and_says_how_to_undo_it()
    {
        using var plugin = new FakePlugin();
        await WithServerAsync(plugin, new NwdTaskStore(pollIntervalMs: 25), null, async (client, ct) =>
        {
            var tool = Assert.Single(await client.ListToolsAsync(cancellationToken: ct), t => t.Name == "nwd_import_model").ProtocolTool;
            Assert.False(tool.Annotations!.ReadOnlyHint);
            Assert.True(tool.Annotations.DestructiveHint);
            Assert.False(tool.Annotations.IdempotentHint);
            Assert.False(tool.Annotations.OpenWorldHint);
            Assert.Contains("Either mode changes the open document, not the file on disk; to undo, reopen the saved file with nwd_open_file(discardChanges=true), which also discards every other unsaved change.",
                tool.Description);
            Assert.Equal(McpTaskExecutionMode.Optional, NwdTaskSupport.ModeFor(tool.Name));
        });
    }

    // TASK-CANCEL-HONEST (before dispatch): a task cancelled before its command is written ends cancelled, and nothing
    // reaches Navisworks.
    [Theory]
    [InlineData("nwd_find_items")]
    [InlineData("nwd_import_model")]
    public async Task TASK_CANCEL_HONEST_cancel_before_dispatch_ends_cancelled_and_sends_nothing(string tool)
    {
        using var plugin = new FakePlugin();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        plugin.Client.BeforeWriteForTests = () =>
        {
            entered.Set();
            release.Wait(Wait);
        };
        try
        {
            await WithServerAsync(plugin, new NwdTaskStore(pollIntervalMs: 25), null, async (client, ct) =>
            {
                var raw = await client.CallToolAsTaskAsync(Call(tool), ct);
                Assert.True(raw.IsTask);
                var taskId = raw.TaskCreated!.TaskId;
                Assert.True(await Task.Run(() => entered.Wait(Wait), ct), "the command never reached the point before dispatch");

                await client.CancelTaskAsync(taskId, cancellationToken: ct);
                var cancelled = Assert.IsType<CancelledTaskResult>(await client.GetTaskAsync(taskId, cancellationToken: ct));
                Assert.Contains("before dispatch to Navisworks", cancelled.StatusMessage, StringComparison.Ordinal);
                Assert.Contains("nothing was sent", cancelled.StatusMessage, StringComparison.Ordinal);

                plugin.Client.BeforeWriteForTests = null;
                release.Set();
                // The tool call ends (its call-log row is written) without writing the command.
                await WaitUntilAsync(() => CallLogRows().Any(r => (string?)r["tool"] == tool), ct);
                Assert.Empty(plugin.Received);
                Assert.IsType<CancelledTaskResult>(await client.GetTaskAsync(taskId, cancellationToken: ct));
            }, enableCallLog: true);
        }
        finally
        {
            release.Set();
        }
    }

    // TASK-CANCEL-HONEST / FC-BUSY-04 (after dispatch): Navisworks cannot stop a command it has started, so a cancel
    // after the command is sent keeps the task working with a warning (never "cancelled"), keeps the connection open,
    // and the task ends with the plug-in's real reply. Nothing is resent.
    [Theory]
    [InlineData("nwd_find_items")]
    [InlineData("nwd_import_model")]
    public async Task TASK_CANCEL_HONEST_cancel_after_dispatch_keeps_the_task_working_until_navisworks_replies(string tool)
    {
        using var plugin = new FakePlugin();
        var received = new TaskCompletionSource<NwdCommandEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        plugin.Reply = env =>
        {
            if (env.Command == WireCommand(tool))
            {
                received.TrySetResult(env);
                release.Wait(Wait);
            }
            return Echo(env, new JObject { ["finished"] = true });
        };
        try
        {
            await WithServerAsync(plugin, new NwdTaskStore(pollIntervalMs: 25), null, async (client, ct) =>
            {
                var raw = await client.CallToolAsTaskAsync(Call(tool), ct);
                Assert.True(raw.IsTask);
                var taskId = raw.TaskCreated!.TaskId;
                var sent = await received.Task.WaitAsync(Wait, ct);
                Assert.Equal(Guid.ParseExact(taskId, "N"), sent.Id);

                await client.CancelTaskAsync(taskId, cancellationToken: ct);
                var working = Assert.IsType<WorkingTaskResult>(await client.GetTaskAsync(taskId, cancellationToken: ct));
                Assert.Contains("Navisworks cannot stop a command it has started", working.StatusMessage, StringComparison.Ordinal);
                Assert.Contains("may still be running or may already have taken effect", working.StatusMessage, StringComparison.Ordinal);
                Assert.Contains("before resending", working.StatusMessage, StringComparison.Ordinal);

                release.Set();
                var completed = await WaitForCompletionAsync(client, taskId, ct);
                Assert.Contains("after cancellation was requested", completed.StatusMessage, StringComparison.Ordinal);
                var result = ResultOf(completed);
                Assert.NotEqual(true, result.IsError);
                Assert.True((bool?)JObject.Parse(Text(result))["finished"]);
                Assert.Equal(WireCommand(tool), plugin.Single().Command);
            });
        }
        finally
        {
            release.Set();
        }
    }

    // TASK-TIMING: the default store advertises a 1 hour TTL and a 10 s poll interval.
    [Fact]
    public async Task TASK_TIMING_default_store_advertises_one_hour_ttl_and_ten_second_poll_interval()
    {
        using var plugin = new FakePlugin();
        await WithServerAsync(plugin, store: null, null, async (client, ct) =>
        {
            var raw = await client.CallToolAsTaskAsync(Call("nwd_find_items"), ct);
            Assert.True(raw.IsTask);
            Assert.Equal(TimeSpan.FromHours(1), raw.TaskCreated!.TimeToLive);
            Assert.Equal(10_000L, raw.TaskCreated.PollIntervalMs);
            Assert.Equal(TimeSpan.FromHours(1), NwdTaskStore.RecommendedTimeToLive);
            Assert.Equal(10_000L, NwdTaskStore.RecommendedPollIntervalMs);
            await WaitForCompletionAsync(client, raw.TaskCreated.TaskId, ct);
        });
    }

    // TASK-TIMING (TTL expiry, injected clock): an ended task's result is kept for 1 hour after it ended and then
    // tasks/get no longer knows it; a working task is never evicted, however long it runs.
    [Fact]
    public async Task TASK_TIMING_a_result_expires_one_hour_after_its_task_ends_and_a_working_task_never_expires()
    {
        using var plugin = new FakePlugin();
        using var release = new ManualResetEventSlim();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        plugin.Reply = env =>
        {
            if (env.Command == "import_model")
            {
                dispatched.TrySetResult();
                release.Wait(Wait);
            }
            return Echo(env);
        };
        var clock = new TestClock(new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero));
        var store = new NwdTaskStore(pollIntervalMs: 25, utcNow: () => clock.Now);
        try
        {
            await WithServerAsync(plugin, store, null, async (client, ct) =>
            {
                var held = (await client.CallToolAsTaskAsync(Call("nwd_import_model"), ct)).TaskCreated!.TaskId;
                await dispatched.Task.WaitAsync(Wait, ct);
                var done = (await client.CallToolAsTaskAsync(Call("nwd_find_items"), ct)).TaskCreated!.TaskId;
                await WaitForCompletionAsync(client, done, ct);

                clock.Advance(TimeSpan.FromMinutes(59));
                Assert.IsType<CompletedTaskResult>(await client.GetTaskAsync(done, cancellationToken: ct));
                clock.Advance(TimeSpan.FromMinutes(2));
                await AssertUnknownTaskAsync(client, done, ct);

                clock.Advance(TimeSpan.FromHours(3));
                Assert.IsType<WorkingTaskResult>(await client.GetTaskAsync(held, cancellationToken: ct));
                release.Set();
                await WaitForCompletionAsync(client, held, ct);
                clock.Advance(TimeSpan.FromMinutes(59));
                Assert.IsType<CompletedTaskResult>(await client.GetTaskAsync(held, cancellationToken: ct));
                clock.Advance(TimeSpan.FromMinutes(2));
                await AssertUnknownTaskAsync(client, held, ct);
            });
        }
        finally
        {
            release.Set();
        }
    }

    // TASK-TIMING (ipt-mcp / rvt-mcp parity): tasks/get waits briefly on a working task, so a task that ends during
    // the wait comes back ended on that same poll; a zero wait answers at once and a negative wait is refused.
    [Fact]
    public async Task TASK_TIMING_tasks_get_waits_briefly_so_a_fast_task_ends_on_the_first_poll()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NwdTaskStore(getWaitTimeout: TimeSpan.FromMilliseconds(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new NwdTaskStore(pollIntervalMs: 0));

        var store = new NwdTaskStore(getWaitTimeout: TimeSpan.FromSeconds(30));
        var created = await store.CreateTaskAsync();
        NwdTaskContext.Current = null;
        var ending = Task.Run(async () =>
        {
            await Task.Delay(100);
            await store.SetCompletedAsync(created.TaskId, JsonSerializer.SerializeToElement(
                new CallToolResult { Content = new List<ContentBlock> { new TextContentBlock { Text = "{\"ok\":true}" } } },
                McpJsonUtilities.DefaultOptions));
        });
        var clock = Stopwatch.StartNew();
        var state = await store.GetTaskAsync(created.TaskId);
        await ending;
        Assert.Equal(McpTaskStatus.Completed, state!.Status);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(25), $"tasks/get should wake when the task ends, took {clock.Elapsed}.");

        var immediate = new NwdTaskStore(getWaitTimeout: TimeSpan.Zero);
        var working = await immediate.CreateTaskAsync();
        NwdTaskContext.Current = null;
        Assert.Equal(McpTaskStatus.Working, (await immediate.GetTaskAsync(working.TaskId))!.Status);
    }

    // TASK-OPT-IN with refusals: a refusal inside a task (not sent: TARGET_UNCONFIRMED, PAIRING_REQUIRED, an argument
    // error; sent but not started: HOST_BUSY, DOCUMENT_CHANGED) ends the task with exactly the isError result the
    // synchronous call returns. Per SEP-2663 the task status is "completed" (a tool error result), not "failed",
    // which is kept for JSON-RPC errors.
    [Theory]
    [InlineData("TARGET_UNCONFIRMED")]
    [InlineData("PAIRING_REQUIRED")]
    [InlineData("INVALID_ARGUMENT")]
    [InlineData("HOST_BUSY")]
    [InlineData("DOCUMENT_CHANGED")]
    public async Task TASK_OPT_IN_a_refusal_inside_a_task_ends_it_with_the_same_error_result_as_the_sync_call(string code)
    {
        using var plugin = code switch
        {
            "TARGET_UNCONFIRMED" => new FakePlugin(confirmed: false),
            "PAIRING_REQUIRED" => new FakePlugin(documentTarget: false),
            _ => new FakePlugin(),
        };
        var tool = code is "INVALID_ARGUMENT" or "HOST_BUSY" ? "nwd_find_items" : "nwd_import_model";
        var args = Args(tool);
        if (code == "INVALID_ARGUMENT")
            args["max_items"] = 5;   // misspelled scope argument (maxItems): refused before dispatch
        var sentToPlugin = code is "HOST_BUSY" or "DOCUMENT_CHANGED";
        if (sentToPlugin)
            plugin.Reply = env => NwdCommandResult.Fail(env.Id, code,
                code == "HOST_BUSY" ? "Navisworks is busy (modal_dialog); the command was not started." : "Another document is open; the command was not started.",
                new NwdResponseMeta { DocumentId = "doc-2", DocumentTitle = "other.nwd" });

        await WithServerAsync(plugin, new NwdTaskStore(pollIntervalMs: 25), null, async (client, ct) =>
        {
            var sync = await client.CallToolAsync(tool, args, cancellationToken: ct);
            var raw = await client.CallToolAsTaskAsync(new CallToolRequestParams { Name = tool, Arguments = ToJson(args) }, ct);
            Assert.True(raw.IsTask);
            var completed = await WaitForCompletionAsync(client, raw.TaskCreated!.TaskId, ct);
            var task = ResultOf(completed);

            Assert.True(sync.IsError);
            Assert.True(task.IsError);
            Assert.Equal(code, (string?)JObject.Parse(Text(task))["error"]?["code"]);
            Assert.Equal(Text(sync), Text(task));
            Assert.Contains(sentToPlugin ? "Completed with error (requestId=" : "Completed with error before anything was sent to Navisworks",
                completed.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(sentToPlugin ? 2 : 0, plugin.Received.Count);
        });
    }

    // SKILL-PROMPT-LOG for Tasks: the opt-in decision and the task lifecycle are written to the gateway call log in the
    // temporary folder with the task id this gateway created; a task id the client made up is never written. With the
    // call log off (the default) nothing is written.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SKILL_PROMPT_LOG_task_events_are_logged_in_the_call_log_only_when_it_is_on(bool enableCallLog)
    {
        const string sentinel = "MADE-UP-TASK-SENTINEL";
        using var plugin = new FakePlugin();
        var taskId = "";
        await WithServerAsync(plugin, store: null, null, async (client, ct) =>
        {
            await client.CallToolAsync("nwd_find_items", Args("nwd_find_items"), cancellationToken: ct);
            var raw = await client.CallToolAsTaskAsync(Call("nwd_find_items"), ct);
            taskId = raw.TaskCreated!.TaskId;
            await WaitForCompletionAsync(client, taskId, ct);
            await client.CancelTaskAsync(taskId, cancellationToken: ct);
            await AssertUnknownTaskAsync(client, sentinel, ct);
        }, enableCallLog: enableCallLog);

        var logPath = Path.Combine(_root, ToolCallLog.FileName);
        if (!enableCallLog)
        {
            Assert.False(File.Exists(logPath));
            Assert.Empty(Directory.GetFiles(_root, "*.jsonl"));
            return;
        }

        Assert.DoesNotContain(sentinel, File.ReadAllText(logPath), StringComparison.OrdinalIgnoreCase);
        var rows = CallLogRows();
        JObject[] Rows(string tool) => rows.Where(r => (string?)r["tool"] == tool).ToArray();

        var eligible = Rows("tasks/eligible");
        Assert.Equal(new[] { "sync", "task" }, eligible.Select(r => (string?)r["params"]?["mode"]).ToArray());
        Assert.All(eligible, r =>
        {
            Assert.Equal("nwd_find_items", (string?)r["params"]?["tool"]);
            Assert.Equal("2026-07-28", (string?)r["params"]?["protocol"]);
            Assert.Equal(ClientName, (string?)r["params"]?["client"]);
        });
        var create = Assert.Single(Rows("tasks/create"));
        var dispatch = Assert.Single(Rows("tasks/dispatch"));
        var complete = Assert.Single(Rows("tasks/complete"));
        Assert.All(new[] { create, dispatch, complete }, r => Assert.Equal(taskId, (string?)r["params"]?["task"]));
        Assert.True(Array.IndexOf(rows, create) < Array.IndexOf(rows, dispatch) && Array.IndexOf(rows, dispatch) < Array.IndexOf(rows, complete));
        Assert.Equal("find_items", (string?)dispatch["params"]?["command"]);
        Assert.True((bool?)dispatch["params"]?["read_only"]);
        Assert.True((bool?)complete["ok"]);
        Assert.False((bool?)complete["params"]?["is_error"]);
        Assert.Contains(Rows("tasks/get"), r => (string?)r["params"]?["task"] == taskId && (string?)r["params"]?["status"] == "completed");
        var missing = Assert.Single(Rows("tasks/get"), r => (string?)r["params"]?["status"] == "missing");
        Assert.Equal("(unknown)", (string?)missing["params"]?["task"]);
        Assert.False((bool?)missing["ok"]);
        var cancel = Assert.Single(Rows("tasks/cancel"));
        Assert.Equal("terminal", (string?)cancel["params"]?["stage"]);
        Assert.False((bool?)cancel["ok"]);
        Assert.Equal(2, Rows("nwd_find_items").Length);
    }

    internal static Dictionary<string, object?> FindItemsArgs(string value)
        => new() { ["filtersJson"] = "[{\"category\":\"Item\",\"property\":\"Name\",\"operator\":\"contains\",\"value\":\"" + value + "\"}]" };

    private Dictionary<string, object?> Args(string tool) => tool switch
    {
        "nwd_find_items" => FindItemsArgs("Duct"),
        "nwd_import_model" => new() { ["path"] = Path.Combine(_root, "fixture.nwc"), ["mode"] = "append" },
        "nwd_open_file" => new() { ["path"] = Path.Combine(_root, "fixture.nwd") },
        "nwd_batch_get_properties" => new() { ["itemIds"] = new[] { "0:0", "0:1" } },
        "nwd_execute_search_set" => new() { ["setId"] = "Coordination/Ducts" },
        "nwd_get_document_info" or "nwd_list_available_targets" => new(),
        _ => throw new ArgumentOutOfRangeException(nameof(tool)),
    };

    private CallToolRequestParams Call(string tool) => new() { Name = tool, Arguments = ToJson(Args(tool)) };

    internal static Dictionary<string, JsonElement> ToJson(Dictionary<string, object?> args)
        => args.ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));

    private static string WireCommand(string tool) => tool.Substring("nwd_".Length);

    private static NwdCommandResult Echo(NwdCommandEnvelope env, JObject? extra = null)
    {
        var data = new JObject { ["echo"] = env.Command };
        if (extra != null)
            data.Merge(extra);
        return NwdCommandResult.Success(env.Id, data, new NwdResponseMeta { DocumentId = FakePlugin.DocumentId, DocumentTitle = "fake.nwd" });
    }

    internal static string Text(CallToolResult result) => ((TextContentBlock)result.Content[0]).Text;

    internal static CallToolResult ResultOf(CompletedTaskResult completed)
        => JsonSerializer.Deserialize<CallToolResult>(completed.Result.GetRawText(), McpJsonUtilities.DefaultOptions)!;

    internal static async Task<CompletedTaskResult> WaitForCompletionAsync(McpClient client, string taskId, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < Wait)
        {
            var state = await client.GetTaskAsync(taskId, cancellationToken: ct);
            switch (state)
            {
                case CompletedTaskResult completed:
                    return completed;
                case FailedTaskResult failed:
                    throw new InvalidOperationException("Task failed unexpectedly: " + failed.StatusMessage);
                case CancelledTaskResult cancelled:
                    throw new InvalidOperationException("Task was cancelled unexpectedly: " + cancelled.StatusMessage);
            }
            await Task.Delay(25, ct);
        }
        throw new TimeoutException($"Task '{taskId}' did not complete in {Wait}.");
    }

    internal static async Task AssertUnknownTaskAsync(McpClient client, string taskId, CancellationToken ct)
    {
        var error = await Assert.ThrowsAsync<McpProtocolException>(() => client.GetTaskAsync(taskId, cancellationToken: ct).AsTask());
        Assert.Equal(McpErrorCode.InvalidParams, error.ErrorCode);
        Assert.Contains("Unknown task", error.Message, StringComparison.Ordinal);
    }

    private JObject[] CallLogRows()
    {
        var path = Path.Combine(_root, ToolCallLog.FileName);
        if (!File.Exists(path))
            return Array.Empty<JObject>();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n').Where(l => l.Trim().Length > 0).Select(JObject.Parse).ToArray();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.Elapsed > Wait)
                throw new TimeoutException("condition not met in " + Wait);
            await Task.Delay(25, ct);
        }
    }

    /// <summary>
    /// Serves the gateway's real MCP surface (<see cref="Program.RegisterMcpSurface"/>) for the fake plug-in's
    /// configuration over in-process streams, and connects an MCP client to it.
    /// </summary>
    private async Task WithServerAsync(FakePlugin plugin, NwdTaskStore? store, string? protocolVersion,
        Func<McpClient, CancellationToken, Task> body, bool enableCallLog = false)
    {
        var config = plugin.Config;
        config.EnableCallLog = enableCallLog;
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<ServerState>();
        builder.Services.AddSingleton(plugin.Client);
        var responseBudget = ResponseBudget.CreateDefault(
            new ResponseSpillWriter(Path.Combine(_root, "spill")), ResponseSizePolicy.Limits.From(config));

        var toServer = new Pipe();
        var toClient = new Pipe();
        var mcp = builder.Services
            .AddMcpServer(Program.ConfigureMcpServerOptions)
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        Program.RegisterMcpSurface(mcp, config, plugin.Client, responseBudget, new ToolCallLog(enableCallLog), store);

        // Generous: other suites load this machine.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        using var host = builder.Build();
        await host.StartAsync(cts.Token);
        try
        {
            await using var client = await McpClient.CreateAsync(
                new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()),
                new McpClientOptions
                {
                    ClientInfo = new Implementation { Name = ClientName, Version = "1.0" },
                    ProtocolVersion = protocolVersion,
                },
                cancellationToken: cts.Token);
            await body(client, cts.Token);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    private sealed class TestClock(DateTimeOffset start)
    {
        private long _ticks = start.UtcTicks;
        public DateTimeOffset Now => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
    }
}

/// <summary>
/// Opt-in MCP Tasks through the built gateway over stdio, with a temporary LOCALAPPDATA: what initialize and
/// server/discover advertise, and what reconnecting means for nwd-mcp. Tasks live in the server process (no operation
/// ledger, TASK-RECOVER is rvt-only), so a client that reconnects to a new server process finds none of its tasks,
/// and nothing is sent to Navisworks again.
/// </summary>
// Starts the server with this process's environment: kept out of parallel runs with tests that set BIMWRIGHT_NWD_*.
[Collection("Process environment")]
public sealed class McpTasksStdioTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "nwd-tasks-stdio-" + Guid.NewGuid().ToString("N"));

    public McpTasksStdioTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    // TASK-OPT-IN: initialize (2025-11-25) and server/discover (2026-07-28) advertise io.modelcontextprotocol/tasks
    // when a task tool registers (--read-only keeps nwd_find_items, files_write has nwd_import_model); a configuration
    // without one (meta alone) does not advertise Tasks.
    [Theory]
    [InlineData(null, "2026-07-28", "all", false, true)]
    [InlineData("2025-11-25", "2025-11-25", "all", false, true)]
    [InlineData(null, "2026-07-28", "all", true, true)]
    [InlineData(null, "2026-07-28", "files_write", false, true)]
    [InlineData(null, "2026-07-28", "meta", false, false)]
    public async Task TASK_OPT_IN_initialize_and_discover_advertise_tasks_when_a_task_tool_registers(
        string? requestedProtocol, string expectedProtocol, string toolsets, bool readOnly, bool expected)
    {
        await WithClientAsync(new[] { "--toolsets", toolsets, "--read-only", readOnly ? "true" : "false" }, requestedProtocol, async (client, ct) =>
        {
            Assert.Equal(expectedProtocol, client.NegotiatedProtocolVersion);
            Assert.Equal(expected, client.ServerCapabilities.Extensions?.ContainsKey(McpFeatureLogging.TasksExtensionId) == true);
            await Task.CompletedTask;
        });
    }

    // TASK-OPT-IN, reconnect: tasks are kept by the server process. A task that ended and one still running in
    // Navisworks when the client exits are both unknown to the next server process (tasks/get: Unknown task), nothing is
    // resent to Navisworks, and new work there gets a new task.
    [Fact]
    public async Task TASK_OPT_IN_reconnect_a_new_server_process_knows_no_earlier_task_and_resends_nothing()
    {
        using var plugin = new FakePlugin(confirmed: false);
        var dataDir = Path.Combine(_root, "Bimwright", "nwd-mcp");
        Directory.CreateDirectory(dataDir);
        File.Copy(Path.Combine(plugin.Config.DescriptorDirectory, plugin.TargetId + ".json"), Path.Combine(dataDir, plugin.TargetId + ".json"));
        var heldReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        plugin.Reply = env =>
        {
            if ((string?)env.Params["filters"]?[0]?["value"] == "Held")
            {
                heldReceived.TrySetResult();
                release.Wait(Wait);
            }
            return NwdCommandResult.Success(env.Id, new JObject { ["echo"] = env.Command }, new NwdResponseMeta { DocumentId = FakePlugin.DocumentId });
        };

        string done = "", held = "", fresh = "";
        try
        {
            await WithClientAsync(new[] { "--toolsets", "all" }, null, async (client, ct) =>
            {
                done = (await client.CallToolAsTaskAsync(FindItems("Duct"), ct)).TaskCreated!.TaskId;
                await McpTasksProtocolTests.WaitForCompletionAsync(client, done, ct);
                held = (await client.CallToolAsTaskAsync(FindItems("Held"), ct)).TaskCreated!.TaskId;
                await heldReceived.Task.WaitAsync(Wait, ct);
                Assert.IsType<WorkingTaskResult>(await client.GetTaskAsync(held, cancellationToken: ct));
            });
            // The client has exited, and its stdio server with it, while Navisworks still runs the held command.
            release.Set();

            await WithClientAsync(new[] { "--toolsets", "all" }, null, async (client, ct) =>
            {
                await McpTasksProtocolTests.AssertUnknownTaskAsync(client, done, ct);
                await McpTasksProtocolTests.AssertUnknownTaskAsync(client, held, ct);
                fresh = (await client.CallToolAsTaskAsync(FindItems("Duct"), ct)).TaskCreated!.TaskId;
                await McpTasksProtocolTests.WaitForCompletionAsync(client, fresh, ct);
            });
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(new[] { done, held, fresh }.Select(id => Guid.ParseExact(id, "N")).ToArray(),
            plugin.Received.Select(e => e.Id).ToArray());
        Assert.All(plugin.Received, e => Assert.Equal("find_items", e.Command));
    }

    private static CallToolRequestParams FindItems(string value)
        => new() { Name = "nwd_find_items", Arguments = McpTasksProtocolTests.ToJson(McpTasksProtocolTests.FindItemsArgs(value)) };

    private async Task WithClientAsync(string[] serverArgs, string? protocolVersion, Func<McpClient, CancellationToken, Task> body)
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var env = new Dictionary<string, string?> { ["LOCALAPPDATA"] = _root };
        foreach (var key in Environment.GetEnvironmentVariables().Keys.Cast<object>().Select(k => k.ToString()!)
            .Where(k => k.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)))
            env[key] = null;

        // Generous: other suites load this machine.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await using var client = await McpClient.CreateAsync(
            new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "nwd-tasks",
                Command = "dotnet",
                Arguments = new[] { serverAssembly }.Concat(serverArgs).Concat(new[] { "--timeout-ms", "60000" }).ToArray(),
                WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
                EnvironmentVariables = env,
            }),
            new McpClientOptions
            {
                ProtocolVersion = protocolVersion,
                ClientInfo = new Implementation { Name = McpTasksProtocolTests.ClientName, Version = "1.0" },
            },
            cancellationToken: cts.Token);
        await body(client, cts.Token);
    }
}
