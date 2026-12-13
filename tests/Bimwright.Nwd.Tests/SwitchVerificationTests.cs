using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// nwd_switch_target through the MCP protocol harness (production call filter and tools) against fake Navisworks
/// instances that answer with the plug-in's real <see cref="CommandDispatcher"/>, so its document check (FC-DOC-04)
/// runs before handlers that only record that they ran. A switch whose verification fails leaves the previous binding
/// exactly as it was (instance, confirmed document, generation) and nothing more reaches the other instance
/// (FC-TGT-01, FC-TGT-03). A changed confirmed document refuses writes only, until nwd_switch_target verifies it
/// (FC-DOC-04, FC-DOC-05).
/// </summary>
[Collection("Call log")]
public sealed class SwitchVerificationTests : IDisposable
{
    private const int PidA = 41001;
    private const int PidB = 41002;
    private const string DocA = "doc-a";
    private const string DocB = "doc-b";
    private static readonly DateTime T0 = new(2026, 12, 13, 8, 0, 0, DateTimeKind.Utc);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-switch-" + Guid.NewGuid().ToString("N"));
    // Fake PIDs: identity comes from this table, not the OS.
    private readonly ConcurrentDictionary<int, ProcessProbe> _processes = new();
    private readonly List<FakeHost> _hosts = new();

    public SwitchVerificationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var host in _hosts) host.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    // ---- unbound -> B ----

    [Fact]
    public async Task FC_TGT_01_unbound_switch_verifies_B_and_binds_it_with_its_document()
    {
        var hostA = Host(PidA, DocA);
        var hostB = Host(PidB, DocB);
        await using var rpc = await Start();
        Assert.Equal("none", (string?)(await Current(rpc))["binding_state"]);

        var result = await Switch(rpc, PidB);

        Assert.False(result.IsError, result.Text);
        Assert.True(result.Data!.Value<bool>("ok"));
        Assert.True(result.Data.Value<bool>("document_confirmed"));
        Assert.Equal(DocB, (string?)result.Data["confirmed_document_id"]);
        var current = await Current(rpc);
        AssertSameBinding(current, result.Data["binding"], "binding in the switch result");
        Assert.Equal(PidB, (int?)current["bound_pid"]);
        Assert.Equal("explicit", (string?)current["binding"]);
        Assert.Equal(1L, (long?)current["generation"]);
        Assert.True((bool?)current["selection_confirmed"]);
        Assert.Equal(DocB, (string?)current["confirmed_document_id"]);

        var write = await rpc.CallAsync("nwd_unhide_all", "{}");

        Assert.False(write.IsError, write.Text);
        Assert.Equal(new[] { "health_check", "unhide_all" }, hostB.Commands);
        Assert.Equal(DocB, hostB.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.Contains("unhide_all", hostB.Handled);
        Assert.Empty(hostA.Received);
        Assert.Equal(0, hostA.Connections);
    }

    // ---- A confirmed -> B with rebind=true, B cannot be verified ----

    // FC-TGT-01 / FC-TGT-03: each way verification of B can fail in this gateway. "older_plugin" is the pairing
    // refusal (a plug-in without document_target_v1); "health_refused" a plug-in that refuses the health check.
    [Theory]
    [InlineData("unreachable", "TARGET_UNAVAILABLE")]
    [InlineData("older_plugin", "PAIRING_REQUIRED")]
    [InlineData("health_refused", "UNAUTHORIZED")]
    [InlineData("busy", "HOST_BUSY")]
    [InlineData("no_answer", "TIMEOUT")]
    [InlineData("connection_closed", "TARGET_INTERRUPTED")]
    public async Task FC_TGT_01_failed_verification_of_B_keeps_A_its_document_and_generation(string failure, string code)
    {
        var hostA = Host(PidA, DocA);
        FakeHost? hostB = null;
        if (failure == "unreachable")
            Unreachable(PidB);
        else
        {
            hostB = Host(PidB, DocB, pairing: failure != "older_plugin", descriptorToken: failure == "health_refused" ? "stale-token" : null);
            hostB.Fault = failure switch
            {
                "busy" => Fault.Busy,
                "no_answer" => Fault.NoAnswer,
                "connection_closed" => Fault.CloseAfterRead,
                _ => Fault.None,
            };
        }
        await using var rpc = await Start();
        var before = await ConfirmA(rpc);

        var result = await Switch(rpc, PidB, rebind: true);

        Assert.True(result.IsError, result.Text);
        Assert.False(result.Data!.Value<bool>("ok"));
        Assert.Equal(code, (string?)result.Data["error"]?["code"]);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the refusal");
        AssertSameBinding(before, result.Data["binding"], "binding in the refusal");
        Assert.EndsWith("The binding was not changed.", (string?)result.Data["error"]?["message"]);
        Assert.Equal(failure == "unreachable" ? Array.Empty<string>() : new[] { "health_check" }, hostB?.Commands ?? Array.Empty<string>());
        var receivedAtB = hostB?.Received.Count ?? 0;
        var connectionsAtB = hostB?.Connections ?? 0;

        // The next write and read still go to A, on A's confirmed document.
        var write = await rpc.CallAsync("nwd_unhide_all", "{}");
        Assert.False(write.IsError, write.Text);
        Assert.Equal("unhide_all", hostA.Received.Last().Command);
        Assert.Equal(DocA, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.Contains("unhide_all", hostA.Handled);
        var read = await rpc.CallAsync("nwd_get_document_info", "{}");
        Assert.False(read.IsError, read.Text);
        Assert.Equal("get_document_info", hostA.Received.Last().Command);

        // Nothing more reached B.
        Assert.Equal(receivedAtB, hostB?.Received.Count ?? 0);
        Assert.Equal(connectionsAtB, hostB?.Connections ?? 0);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the write");
    }

    // ---- re-verifying the same PID ----

    [Fact]
    public async Task FC_DOC_02_reverifying_the_same_pid_with_the_same_document_keeps_the_binding()
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var before = await ConfirmA(rpc);

        var result = await Switch(rpc, PidA);

        Assert.False(result.IsError, result.Text);
        Assert.Equal(DocA, (string?)result.Data!["confirmed_document_id"]);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after re-verification");

        var write = await rpc.CallAsync("nwd_unhide_all", "{}");

        Assert.False(write.IsError, write.Text);
        Assert.Equal(DocA, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.Contains("unhide_all", hostA.Handled);
    }

    // nwd's model: after another file was opened in the same Navisworks, verify=true on that pid confirms the file
    // open now (no rebind needed); the binding and its generation stay.
    [Fact]
    public async Task FC_DOC_02_reverifying_the_same_pid_after_another_file_was_opened_confirms_that_file()
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var before = await ConfirmA(rpc);
        hostA.DocumentId = DocB;

        var result = await Switch(rpc, PidA);

        Assert.False(result.IsError, result.Text);
        Assert.Equal(DocB, (string?)result.Data!["confirmed_document_id"]);
        var current = await Current(rpc);
        AssertSameBinding(current, result.Data["binding"], "binding in the switch result");
        Assert.Equal(PidA, (int?)current["bound_pid"]);
        Assert.Equal((long?)before["generation"], (long?)current["generation"]);
        Assert.Equal(DocB, (string?)current["confirmed_document_id"]);

        var write = await rpc.CallAsync("nwd_unhide_all", "{}");

        Assert.False(write.IsError, write.Text);
        Assert.Equal(DocB, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.Contains("unhide_all", hostA.Handled);
    }

    // A refused nwd_switch_target changes nothing, also on the bound instance: a binding the first command made
    // stays implicit and unconfirmed when verify=true fails.
    [Fact]
    public async Task FC_TGT_01_failed_reverification_of_the_same_pid_keeps_the_binding_as_it_was()
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var read = await rpc.CallAsync("nwd_get_document_info", "{}");   // first selection: A, implicit
        Assert.False(read.IsError, read.Text);
        var before = await Current(rpc);
        Assert.Equal("implicit", (string?)before["binding"]);
        Assert.False((bool?)before["selection_confirmed"]);
        hostA.Fault = Fault.Busy;

        var result = await Switch(rpc, PidA);

        Assert.True(result.IsError, result.Text);
        Assert.Equal("HOST_BUSY", (string?)result.Data!["error"]?["code"]);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the refusal");
        AssertSameBinding(before, result.Data["binding"], "binding in the refusal");
        Assert.EndsWith("The binding was not changed.", (string?)result.Data["error"]?["message"]);
    }

    // ---- confirmed document changed: reads run, writes wait for verify ----

    [Fact]
    public async Task FC_DOC_05_changed_document_runs_reads_and_refuses_writes_until_switch_target_verifies_it()
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var before = await ConfirmA(rpc);
        hostA.DocumentId = DocB;   // the user opened another file in Navisworks
        var handled = hostA.Handled.Count;

        foreach (var tool in new[] { "nwd_get_document_info", "nwd_list_viewpoints", "nwd_health_check", "nwd_get_current_target", "nwd_list_available_targets" })
        {
            var read = await rpc.CallAsync(tool, "{}");
            Assert.False(read.IsError, tool + ": " + read.Text);
        }
        Assert.Equal(new[] { "get_document_info", "list_viewpoints", "health_check" }, hostA.Handled.Skip(handled));
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the reads");

        // FC-DOC-04: the plug-in refuses the write before its handler.
        var refused = await rpc.CallAsync("nwd_unhide_all", "{}");

        Assert.True(refused.IsError, refused.Text);
        Assert.Equal("DOCUMENT_CHANGED", (string?)refused.Data!["error"]?["code"]);
        Assert.Equal("not_started", (string?)refused.Data["error"]?["target"]?["outcome"]);
        Assert.Equal("unhide_all", hostA.Received.Last().Command);
        Assert.Equal(DocA, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.DoesNotContain("unhide_all", hostA.Handled);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the refused write");

        var confirmed = await Switch(rpc, PidA);

        Assert.False(confirmed.IsError, confirmed.Text);
        Assert.Equal(DocB, (string?)(await Current(rpc))["confirmed_document_id"]);
        var write = await rpc.CallAsync("nwd_unhide_all", "{}");
        Assert.False(write.IsError, write.Text);
        Assert.Contains("unhide_all", hostA.Handled);
        Assert.Equal(DocB, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
    }

    // ---- null, empty or blank targetId (FC-TGT-06, R2-03) ----

    // Only a missing start-up selector means auto. A null targetId sent to the tool used to switch as auto, contact
    // Navisworks (verify=true) and confirm the instance; it is refused like "" and "   ", before anything is sent.
    public static IEnumerable<object?[]> BlankSelectors()
    {
        foreach (var selector in new[] { "null", "\"\"", "\"   \"" })
            foreach (var verify in new[] { false, true })
                yield return new object?[] { selector, verify };
    }

    [Theory]
    [MemberData(nameof(BlankSelectors))]
    public async Task FC_TGT_06_blank_selector_is_refused_and_keeps_the_confirmed_binding(string selectorJson, bool verify)
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var before = await ConfirmA(rpc);
        var receivedAtA = hostA.Received.Count;
        var connectionsAtA = hostA.Connections;

        var result = await SwitchRaw(rpc, selectorJson, verify);

        AssertInvalidSelector(result);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the refusal");
        AssertSameBinding(before, result.Data!["binding"], "binding in the refusal");
        Assert.Equal(receivedAtA, hostA.Received.Count);       // nothing was sent to Navisworks
        Assert.Equal(connectionsAtA, hostA.Connections);

        // The confirmed binding still takes writes on A's document.
        var write = await rpc.CallAsync("nwd_unhide_all", "{}");
        Assert.False(write.IsError, write.Text);
        Assert.Equal(DocA, hostA.Received.Last().DocumentTarget?.ExpectedDocumentId);
        Assert.Contains("unhide_all", hostA.Handled);
    }

    [Theory]
    [MemberData(nameof(BlankSelectors))]
    public async Task FC_TGT_06_blank_selector_with_nothing_bound_selects_nothing(string selectorJson, bool verify)
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        var before = await Current(rpc);
        Assert.Equal("none", (string?)before["binding_state"]);

        var result = await SwitchRaw(rpc, selectorJson, verify);

        AssertInvalidSelector(result);
        AssertSameBinding(before, await Current(rpc), "nwd_get_current_target after the refusal");
        AssertSameBinding(before, result.Data!["binding"], "binding in the refusal");
        Assert.Empty(hostA.Received);
        Assert.Equal(0, hostA.Connections);
    }

    // Start-up without --target is still auto: the first command selects the only live instance, implicitly and
    // unconfirmed, after a refused blank switch exactly as without one.
    [Fact]
    public async Task FC_TGT_06_startup_without_a_selector_still_selects_automatically_after_a_refused_null_switch()
    {
        var hostA = Host(PidA, DocA);
        await using var rpc = await Start();
        Assert.True((await SwitchRaw(rpc, "null", verify: true)).IsError);

        var read = await rpc.CallAsync("nwd_get_document_info", "{}");

        Assert.False(read.IsError, read.Text);
        Assert.Equal(new[] { "get_document_info" }, hostA.Commands);
        var current = await Current(rpc);
        Assert.Equal("auto", (string?)current["selector"]);
        Assert.Equal("implicit", (string?)current["binding"]);
        Assert.Equal(PidA, (int?)current["bound_pid"]);
        Assert.Equal(1L, (long?)current["generation"]);
        Assert.False((bool?)current["selection_confirmed"]);
        Assert.False((bool?)current["document_confirmed"]);
    }

    private static void AssertInvalidSelector(ToolArgumentGuardTests.CallResult result)
    {
        Assert.True(result.IsError, result.Text);
        Assert.False(result.Data!.Value<bool>("ok"));
        Assert.Equal("INVALID_TARGET_SELECTOR", (string?)result.Data["error"]?["code"]);
        Assert.Equal("not_started", (string?)result.Data["error"]?["target"]?["outcome"]);
        Assert.Contains("an empty target selector is not valid", (string?)result.Data["error"]?["message"]);
        Assert.EndsWith("The binding was not changed.", (string?)result.Data["error"]?["message"]);
    }

    // ---- helpers ----

    private async Task<ToolArgumentGuardTests.Harness> Start()
    {
        var config = new NwdMcpConfig
        {
            DescriptorDirectory = _dir,
            BakeDirectory = Path.Combine(_dir, "baked"),
            ReportDirectory = Path.Combine(_dir, "reports"),
            // A refused loopback connect takes about 2 s on Windows; no_answer waits this long.
            TimeoutMs = 5000
        };
        var client = new PluginClient(config,
            pid => _processes.TryGetValue(pid, out var p) ? p : new ProcessProbe(ProcessState.Gone, null), _ => null);
        return await ToolArgumentGuardTests.Harness.StartAsync(client: client, config: config);
    }

    private FakeHost Host(int pid, string documentId, bool pairing = true, string? descriptorToken = null)
    {
        var host = new FakeHost(documentId);
        _hosts.Add(host);
        Describe(pid, host.Port, descriptorToken ?? FakeHost.Token, pairing);
        return host;
    }

    /// <summary>A live process whose descriptor names a port nothing listens on.</summary>
    private void Unreachable(int pid)
    {
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        Describe(pid, port, FakeHost.Token);
    }

    /// <param name="pairing">False: a plug-in older than document_target_v1.</param>
    private void Describe(int pid, int port, string token, bool pairing = true)
    {
        var start = T0.AddMinutes(pid % 100);
        _processes[pid] = new ProcessProbe(ProcessState.Alive, start);
        File.WriteAllText(Path.Combine(_dir, $"navis-2025-{pid}.json"), new JObject
        {
            ["schema_version"] = 3, ["host_app"] = "navisworks", ["host_year"] = 2025, ["pid"] = pid,
            ["process_start_utc"] = start.ToString("O"), ["transport"] = "tcp",
            ["capabilities"] = pairing ? new JArray(DocumentTargetPolicy.Protocol) : new JArray(),
            ["target_id"] = $"navis-2025-{pid}", ["navisworks_year"] = 2025, ["process_id"] = pid,
            ["host_product"] = "Manage", ["port"] = port, ["auth_token"] = token,
            ["document_title"] = "model.nwd", ["last_heartbeat_utc"] = DateTimeOffset.UtcNow.ToString("O")
        }.ToString(Formatting.None));
    }

    private static Task<ToolArgumentGuardTests.CallResult> Switch(ToolArgumentGuardTests.Harness rpc, int pid, bool rebind = false)
        => rpc.CallAsync("nwd_switch_target",
            new JObject { ["targetId"] = "pid:" + pid, ["rebind"] = rebind, ["verify"] = true }.ToString(Formatting.None));

    /// <param name="selectorJson">The targetId value as raw JSON, so JSON null reaches the tool as sent.</param>
    private static Task<ToolArgumentGuardTests.CallResult> SwitchRaw(ToolArgumentGuardTests.Harness rpc, string selectorJson, bool verify)
        => rpc.CallAsync("nwd_switch_target", "{\"targetId\":" + selectorJson + ",\"verify\":" + (verify ? "true" : "false") + "}");

    private static async Task<JObject> Current(ToolArgumentGuardTests.Harness rpc)
    {
        var current = await rpc.CallAsync("nwd_get_current_target", "{}");
        Assert.False(current.IsError, current.Text);
        return current.Data!;
    }

    private static async Task<JObject> ConfirmA(ToolArgumentGuardTests.Harness rpc)
    {
        var confirmed = await Switch(rpc, PidA);
        Assert.False(confirmed.IsError, confirmed.Text);
        var current = await Current(rpc);
        Assert.Equal("bound", (string?)current["binding_state"]);
        Assert.Equal(PidA, (int?)current["bound_pid"]);
        Assert.Equal(DocA, (string?)current["confirmed_document_id"]);
        return current;
    }

    /// <summary>The whole nwd_get_current_target state: instance, selector, generation, confirmed document, last switch.</summary>
    private static void AssertSameBinding(JObject expected, JToken? actual, string where)
        => Assert.True(JToken.DeepEquals(expected, actual),
            $"{where}: expected {expected.ToString(Formatting.None)} but was {actual?.ToString(Formatting.None) ?? "missing"}");

    private enum Fault { None, Busy, NoAnswer, CloseAfterRead }

    /// <summary>
    /// A Navisworks instance on loopback: checks the token like the plug-in, then answers through the plug-in's real
    /// <see cref="CommandDispatcher"/> with handlers that record that they ran. <see cref="Fault"/> makes it answer
    /// health as busy (FC-BUSY-05: no document id), never answer, or close the connection after reading a command.
    /// </summary>
    private sealed class FakeHost : IDisposable
    {
        public const string Token = "token";
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly CommandDispatcher _dispatcher;
        private int _connections;

        public FakeHost(string documentId)
        {
            DocumentId = documentId;
            var handlers = new (string Name, bool IsReadOnly)[]
                {
                    ("health_check", true), ("get_document_info", true), ("list_viewpoints", true), ("unhide_all", false),
                }
                .ToDictionary(c => c.Name, c => (INwdCommand)new Handler(c.Name, c.IsReadOnly, Handled));
            _dispatcher = new CommandDispatcher(handlers, 1 << 20);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        public int Port { get; }
        public volatile string DocumentId;
        public volatile Fault Fault;
        public ConcurrentQueue<NwdCommandEnvelope> Received { get; } = new();
        public ConcurrentQueue<string> Handled { get; } = new();
        public int Connections => Volatile.Read(ref _connections);
        public string[] Commands => Received.Select(e => e.Command).ToArray();

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch { return; }
                Interlocked.Increment(ref _connections);
                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                    string? line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        var env = JsonConvert.DeserializeObject<NwdCommandEnvelope>(line)!;
                        Received.Enqueue(env);
                        if (Fault == Fault.CloseAfterRead) return;
                        if (Fault == Fault.NoAnswer)
                        {
                            try { await Task.Delay(Timeout.Infinite, _stop.Token); } catch (OperationCanceledException) { }
                            return;
                        }
                        await writer.WriteLineAsync(JsonConvert.SerializeObject(Answer(env)));
                    }
                }
                catch (IOException) { }   // the gateway closed the connection
            }
        }

        private NwdCommandResult Answer(NwdCommandEnvelope env)
        {
            if (env.AuthToken != Token)
                return NwdCommandResult.Fail(env.Id, "UNAUTHORIZED", "Invalid authorization token.", new NwdResponseMeta());
            if (env.Command == "health_check" && Fault == Fault.Busy)
                return NwdCommandResult.Success(env.Id,
                    new JObject { ["healthy"] = true, ["answered_without_ui_thread"] = true }.WithHostBusy(modalOpen: true, uiThreadBusy: false),
                    new NwdResponseMeta());
            var document = DocumentId;
            return _dispatcher.Dispatch(new NwdCommandContext
            {
                DocumentTarget = env.DocumentTarget,
                ReadDocument = () => new DocumentStamp(document, document + ".nwd"),
            }, env);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        private sealed class Handler(string name, bool isReadOnly, ConcurrentQueue<string> handled) : INwdCommand
        {
            public string Name => name;
            public bool IsReadOnly => isReadOnly;
            public NwdCommandResult Execute(NwdCommandContext context, JObject parameters)
            {
                handled.Enqueue(name);
                return NwdCommandResult.Success(Guid.Empty, new JObject { ["echo"] = name }, new NwdResponseMeta());
            }
        }
    }
}
