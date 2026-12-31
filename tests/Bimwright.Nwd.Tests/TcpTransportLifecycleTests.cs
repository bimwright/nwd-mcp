using System.Diagnostics;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Shared.Plugin;
using Bimwright.Nwd.Shared.Transport;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

[Collection("Call log")]
public sealed class TcpTransportLifecycleTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nwd-tcp-" + Guid.NewGuid().ToString("N"));
    public TcpTransportLifecycleTests() => Directory.CreateDirectory(_dir);

    // Q9: the descriptor tells the gateway this plug-in reads compile_only and resolved_modules (send_code_v2);
    // without it the gateway refuses both before sending (SCRIPT_INPUTS_UNSUPPORTED).
    [Fact]
    public void Q9_descriptor_advertises_send_code_v2_beside_document_target_v1()
    {
        using var server = Server();
        server.Start(Handlers());

        var descriptor = JObject.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "*.json"))));

        Assert.Equal(new[] { "document_target_v1", "send_code_v2", "tool_catalog" }, ((JArray)descriptor["capabilities"]!).Values<string>());
    }

    [Fact]
    public void Start_is_one_shot_and_publication_failure_releases_listener()
    {
        using var server = Server();
        server.Start(Handlers());
        Assert.Throws<InvalidOperationException>(() => server.Start(Handlers()));
        server.Dispose();
        Assert.Throws<ObjectDisposedException>(() => server.Start(Handlers()));
        Assert.Empty(Directory.GetFiles(_dir));

        var blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "fixture");
        using var failed = new TcpTransportServer(new PluginOptions(2025, false, 0), blocked);
        Assert.Throws<IOException>(() => failed.Start(Handlers()));
        using var peer = new TcpClient();
        Assert.ThrowsAny<SocketException>(() => peer.Connect("127.0.0.1", failed.Port));
        Assert.Throws<ObjectDisposedException>(() => failed.Start(Handlers()));
    }

    // The Status window shows this as Ready or Listener stopped.
    [Fact]
    public void IsListening_follows_the_accept_loop_and_not_the_port()
    {
        using var stopped = Server();
        Assert.False(stopped.IsListening);
        stopped.Start(Handlers());
        Assert.True(stopped.IsListening);
        stopped.Dispose();
        Assert.False(stopped.IsListening);

        using var failed = Server();
        failed.Start(Handlers());
        ((TcpListener)typeof(TcpTransportServer).GetField("_listener", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(failed)!).Stop();
        Assert.True(SpinWait.SpinUntil(() => !failed.IsListening, 5000));
        Assert.True(failed.Port > 0);
    }

    [Fact]
    public void Old_dispose_and_refresh_cannot_remove_or_overwrite_replacement_descriptor()
    {
        using var old = Server();
        old.Start(Handlers());
        using var replacement = Server();
        replacement.Start(Handlers());
        old.RefreshDocumentInfo(force: true);
        old.Dispose();
        var path = TargetDescriptorWriter.GetPath(_dir, 2025, Process.GetCurrentProcess().Id);
        Assert.Equal(replacement.AuthToken, JObject.Parse(File.ReadAllText(path)).Value<string>("auth_token"));
        replacement.Dispose();
        replacement.RefreshDocumentInfo(force: true);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Atomic_heartbeat_publication_remains_readable_during_replacement()
    {
        using var server = Server();
        server.Start(Handlers());
        var registry = new TargetRegistry(_dir);
        var writer = Task.Run(() => { for (var i = 0; i < 100; i++) server.RefreshDocumentInfo(force: true); });
        for (var i = 0; i < 100; i++) Assert.Single(registry.List());
        await writer;
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp-*"));
    }

    [Fact]
    public async Task Existing_gateway_refreshes_endpoint_and_token_after_same_pid_replacement()
    {
        using var old = Server();
        old.Start(Handlers(() => new JObject { ["generation"] = 1 }));
        var gateway = new PluginClient(new NwdMcpConfig { DescriptorDirectory = _dir, TimeoutMs = 2000 });
        Assert.Equal(1, (int)(await gateway.SendAsync("test", new { }, CancellationToken.None))["generation"]!);
        old.Dispose();
        using var replacement = Server();
        replacement.Start(Handlers(() => new JObject { ["generation"] = 2 }));
        Assert.Equal(2, (int)(await gateway.SendAsync("test", new { }, CancellationToken.None))["generation"]!);
    }

    [Fact]
    public async Task Stop_cancels_queued_ui_wait_and_skips_command_that_has_not_started()
    {
        using var queued = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        NavisworksUiThreadInvoker.Override = action => { queued.Set(); release.Wait(5000); action(); };
        using var server = Server();
        server.Start(Handlers(() => { Interlocked.Increment(ref calls); return new JObject(); }));
        using var peer = await Connect(server);
        await Send(peer, server);
        Assert.True(queued.Wait(2000));
        var clock = Stopwatch.StartNew();
        server.Dispose();
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
        Assert.Equal(0, server.ActiveClientCount);
        release.Set();
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task Stop_does_not_abort_or_retry_work_already_running()
    {
        using var running = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        using var server = Server(new TcpTransportServer.Limits { StopTimeoutMs = 100 });
        server.Start(Handlers(() => { Interlocked.Increment(ref calls); running.Set(); release.Wait(5000); return new JObject(); }));
        using var peer = await Connect(server);
        await Send(peer, server);
        Assert.True(running.Wait(2000));
        server.Dispose();
        Assert.Equal(1, Volatile.Read(ref calls));
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task Admission_is_bounded_and_stop_closes_all_idle_clients()
    {
        using var server = Server(new TcpTransportServer.Limits { Clients = 2 });
        server.Start(Handlers());
        using var first = await Connect(server);
        using var second = await Connect(server);
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 2, 2000));
        using var excess = await Connect(server);
        Assert.Equal(0, await excess.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Equal(2, server.ActiveClientCount);
        server.Dispose();
        Assert.Equal(0, server.ActiveClientCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unterminated_or_oversize_utf8_frame_is_closed_without_dispatch(bool oversize)
    {
        var calls = 0;
        using var server = Server(new TcpTransportServer.Limits { FrameBytes = 64, ReadTimeoutMs = 100 });
        server.Start(Handlers(() => { calls++; return new JObject(); }));
        using var peer = await Connect(server);
        await peer.GetStream().WriteAsync(Encoding.UTF8.GetBytes(oversize ? new string('é', 40) + "\n" : "{"));
        Assert.Equal(0, await peer.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Slow_reader_write_times_out_without_a_response_queue()
    {
        using var server = Server(new TcpTransportServer.Limits { WriteTimeoutMs = 100 });
        server.Start(Handlers(() => new JObject { ["payload"] = new string('x', 9 * 1024 * 1024) }));
        using var peer = new TcpClient { ReceiveBufferSize = 1024 };
        await peer.ConnectAsync("127.0.0.1", server.Port);
        await Send(peer, server);
        Assert.True(SpinWait.SpinUntil(() => server.LastCommandUtc != null, 3000));
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 3000), "Blocked write retained its client worker.");
    }

    [Fact]
    public async Task Idle_read_deadline_does_not_cut_short_a_legitimate_running_command()
    {
        using var server = Server(new TcpTransportServer.Limits { ReadTimeoutMs = 50 });
        server.Start(Handlers(() => { Thread.Sleep(150); return new JObject { ["completed"] = true }; }));
        using var peer = await Connect(server);
        await Send(peer, server, timeoutMs: 300000);
        using var reader = new StreamReader(peer.GetStream());
        var response = JObject.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!);
        Assert.True(response.Value<bool>("ok"));
        Assert.True(response["data"]!.Value<bool>("completed"));
    }

    [Fact]
    public async Task Non_json_frame_drops_socket_immediately_without_dispatch()
    {
        var calls = 0;
        using var server = Server();
        server.Start(Handlers(() => { Interlocked.Increment(ref calls); return new JObject(); }));
        using var peer = await Connect(server);
        await peer.GetStream().WriteAsync(Encoding.UTF8.GetBytes("not-valid-json\n"));
        Assert.Equal(0, await peer.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task Bad_auth_token_returns_UNAUTHORIZED_and_drops_socket_immediately()
    {
        var calls = 0;
        using var server = Server();
        server.Start(Handlers(() => { Interlocked.Increment(ref calls); return new JObject(); }));
        using var peer = await Connect(server);
        await SendEnvelope(peer, new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = "wrong-token",
            Command = "test",
            Params = new JObject(),
            TimeoutMs = 30000,
            RecordCalls = false
        });
        using var reader = new StreamReader(peer.GetStream(), Encoding.UTF8);
        var line = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(line);
        var response = JObject.Parse(line!);
        Assert.False(response.Value<bool>("ok"));
        Assert.Equal("UNAUTHORIZED", (string?)response["error"]?["code"]);
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task Pre_auth_idle_client_is_dropped_after_pre_auth_timeout()
    {
        using var server = Server(new TcpTransportServer.Limits { PreAuthReadTimeoutMs = 100, ReadTimeoutMs = 30000 });
        server.Start(Handlers());
        using var peer = await Connect(server);
        Assert.Equal(0, await peer.GetStream().ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
    }

    [Fact]
    public async Task Client_disconnect_cancels_queued_work_in_start_gate_so_handler_never_executes()
    {
        using var queued = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var calls = 0;
        NavisworksUiThreadInvoker.Override = action => { queued.Set(); release.Wait(5000); action(); };
        using var server = Server();
        server.Start(Handlers(() => { Interlocked.Increment(ref calls); return new JObject(); }));
        var peer = await Connect(server);
        await Send(peer, server, timeoutMs: 30000);
        Assert.True(queued.Wait(2000));
        peer.Dispose();
        Assert.True(SpinWait.SpinUntil(() => server.ActiveClientCount == 0, 2000));
        release.Set();
        await Task.Delay(150);
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task Bad_auth_token_with_plugin_client_reports_UNAUTHORIZED_not_TARGET_INTERRUPTED()
    {
        using var server = Server();
        server.Start(Handlers());
        var staleDir = Path.Combine(Path.GetTempPath(), "nwd-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staleDir);
        try
        {
            var pid = Process.GetCurrentProcess().Id;
            File.WriteAllText(Path.Combine(staleDir, $"navis-2025-{pid}.json"), JsonConvert.SerializeObject(new TargetDescriptor
            {
                TargetId = $"navis-2025-{pid}",
                NavisworksYear = 2025,
                ProcessId = pid,
                HostProduct = "Manage",
                Port = server.Port,
                AuthToken = "stale-v252-token",
                LastHeartbeatUtc = DateTimeOffset.UtcNow
            }));
            var gateway = new PluginClient(new NwdMcpConfig { DescriptorDirectory = staleDir, TimeoutMs = 2000 });
            var ex = await Assert.ThrowsAsync<NwdGatewayException>(() => gateway.SendAsync("test", new { }, CancellationToken.None));
            Assert.Equal("UNAUTHORIZED", ex.Code);
        }
        finally
        {
            try { Directory.Delete(staleDir, true); } catch { }
        }
    }

    [Fact]
    public async Task Runtime_policy_envelope_tightens_and_cannot_loosen_plugin_options()
    {
        var handlers = new Dictionary<string, INwdCommand>(StringComparer.Ordinal)
        {
            ["hide_items"] = new NamedCommand("hide_items", isReadOnly: false),
            ["send_code"] = new NamedCommand("send_code", isReadOnly: false),
            ["run_baked_tool"] = new NamedCommand("run_baked_tool", isReadOnly: false),
            ["apply_bake"] = new NamedCommand("apply_bake", isReadOnly: false),
        };

        using (var openServer = new TcpTransportServer(
            new PluginOptions(2025, EnableSendCode: true, Port: 0, ReadOnly: false, EnableToolBaker: true, EnableAdaptiveBake: true),
            _dir))
        {
            openServer.Start(handlers);
            Assert.Equal("READ_ONLY", (string?)(await Exchange(openServer, "hide_items", new RuntimePolicyEnvelope { ReadOnly = true }))["error"]?["code"]);
            Assert.Equal("SEND_CODE_DISABLED", (string?)(await Exchange(openServer, "send_code", new RuntimePolicyEnvelope { EnableSendCode = false }))["error"]?["code"]);
            Assert.Equal("TOOLBAKER_DISABLED", (string?)(await Exchange(openServer, "run_baked_tool", new RuntimePolicyEnvelope { EnableToolBaker = false }))["error"]?["code"]);
            Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)(await Exchange(openServer, "apply_bake", new RuntimePolicyEnvelope { EnableAdaptiveBake = false }))["error"]?["code"]);
        }

        using (var lockedServer = new TcpTransportServer(
            new PluginOptions(2025, EnableSendCode: false, Port: 0, ReadOnly: true, EnableToolBaker: false, EnableAdaptiveBake: false),
            _dir))
        {
            lockedServer.Start(handlers);
            var permissive = new RuntimePolicyEnvelope { ReadOnly = false, EnableSendCode = true, EnableToolBaker = true, EnableAdaptiveBake = true };
            Assert.Equal("READ_ONLY", (string?)(await Exchange(lockedServer, "hide_items", permissive))["error"]?["code"]);
            Assert.Equal("SEND_CODE_DISABLED", (string?)(await Exchange(lockedServer, "send_code", permissive))["error"]?["code"]);
            Assert.Equal("TOOLBAKER_DISABLED", (string?)(await Exchange(lockedServer, "run_baked_tool", permissive))["error"]?["code"]);
            Assert.Equal("ADAPTIVE_BAKE_DISABLED", (string?)(await Exchange(lockedServer, "apply_bake", permissive))["error"]?["code"]);
        }
    }

    [Fact]
    public async Task Runtime_policy_tightening_is_monotonic_within_one_connection()
    {
        var handlers = new Dictionary<string, INwdCommand>(StringComparer.Ordinal)
        {
            ["health_check"] = new NamedCommand("health_check", isReadOnly: true),
            ["hide_items"] = new NamedCommand("hide_items", isReadOnly: false),
            ["send_code"] = new NamedCommand("send_code", isReadOnly: false),
        };
        using var openServer = new TcpTransportServer(
            new PluginOptions(2025, EnableSendCode: true, Port: 0, ReadOnly: false, EnableToolBaker: true, EnableAdaptiveBake: true),
            _dir);
        openServer.Start(handlers);

        using var peer = await Connect(openServer);
        using var reader = new StreamReader(peer.GetStream(), Encoding.UTF8);

        // Request 1 tightens both read_only and enable_send_code on this connection.
        await SendEnvelope(peer, new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = openServer.AuthToken,
            Command = "health_check",
            Params = new JObject(),
            TimeoutMs = 30000,
            RecordCalls = false,
            Runtime = new RuntimePolicyEnvelope { ReadOnly = true, EnableSendCode = false }
        });
        var first = JObject.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!);
        Assert.True(first.Value<bool>("ok"));

        // Request 2 tries to re-enable send_code on the same TCP connection -> must remain latched off.
        await SendEnvelope(peer, new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = openServer.AuthToken,
            Command = "send_code",
            Params = new JObject(),
            TimeoutMs = 30000,
            RecordCalls = false,
            DocumentTarget = new DocumentTargetEnvelope(),
            Runtime = new RuntimePolicyEnvelope { ReadOnly = false, EnableSendCode = true }
        });
        var second = JObject.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!);
        Assert.False(second.Value<bool>("ok"));
        Assert.Equal("SEND_CODE_DISABLED", (string?)second["error"]?["code"]);

        // Request 3 tries to run a write command with read_only=false on the same connection -> must remain READ_ONLY.
        await SendEnvelope(peer, new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = openServer.AuthToken,
            Command = "hide_items",
            Params = new JObject(),
            TimeoutMs = 30000,
            RecordCalls = false,
            DocumentTarget = new DocumentTargetEnvelope(),
            Runtime = new RuntimePolicyEnvelope { ReadOnly = false }
        });
        var third = JObject.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!);
        Assert.False(third.Value<bool>("ok"));
        Assert.Equal("READ_ONLY", (string?)third["error"]?["code"]);
    }

    [Fact]
    public async Task PluginClient_converts_over_depth_wire_json_into_structured_API_ERROR()
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var deepPayload = new string('{', 85).Replace("{", "{\"n\":") + "1" + new string('}', 85);
        var wireResponse = $"{{\"id\":\"{Guid.NewGuid()}\",\"ok\":true,\"data\":{deepPayload}}}\n";
        var serveTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var sr = new StreamReader(stream, Encoding.UTF8);
            await sr.ReadLineAsync();
            var bytes = Encoding.UTF8.GetBytes(wireResponse);
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        });

        var dir = Path.Combine(Path.GetTempPath(), "nwd-depth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var pid = Process.GetCurrentProcess().Id;
            File.WriteAllText(Path.Combine(dir, $"navis-2025-{pid}.json"), JsonConvert.SerializeObject(new TargetDescriptor
            {
                TargetId = $"navis-2025-{pid}",
                NavisworksYear = 2025,
                ProcessId = pid,
                HostProduct = "Manage",
                Port = port,
                AuthToken = "depth-tok",
                LastHeartbeatUtc = DateTimeOffset.UtcNow
            }));
            var gateway = new PluginClient(new NwdMcpConfig { DescriptorDirectory = dir, TimeoutMs = 3000 });
            var ex = await Assert.ThrowsAsync<NwdGatewayException>(() => gateway.SendAsync("test", new { }, CancellationToken.None));
            Assert.Equal("API_ERROR", ex.Code);
            Assert.Contains("unparseable response", ex.Message);
            await serveTask.WaitAsync(TimeSpan.FromSeconds(3));
        }
        finally
        {
            listener.Stop();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static async Task<JObject> Exchange(TcpTransportServer server, string command, RuntimePolicyEnvelope? runtime)
    {
        using var peer = await Connect(server);
        await SendEnvelope(peer, new NwdCommandEnvelope
        {
            Id = Guid.NewGuid(),
            AuthToken = server.AuthToken,
            Command = command,
            Params = new JObject(),
            TimeoutMs = 30000,
            RecordCalls = false,
            DocumentTarget = new DocumentTargetEnvelope(),
            Runtime = runtime
        });
        using var reader = new StreamReader(peer.GetStream(), Encoding.UTF8);
        return JObject.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)))!);
    }

    private static Task SendEnvelope(TcpClient peer, NwdCommandEnvelope env)
        => peer.GetStream().WriteAsync(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(env) + "\n")).AsTask();

    private sealed class NamedCommand(string name, bool isReadOnly) : INwdCommand
    {
        public string Name => name;
        public bool IsReadOnly => isReadOnly;
        public NwdCommandResult Execute(NwdCommandContext context, JObject parameters)
            => NwdCommandResult.Success(Guid.Empty, new JObject { ["ran"] = true }, new NwdResponseMeta());
    }

    private TcpTransportServer Server(TcpTransportServer.Limits? limits = null)
        => new(new PluginOptions(2025, false, 0), _dir, limits ?? new TcpTransportServer.Limits());

    private static IReadOnlyDictionary<string, INwdCommand> Handlers(Func<JObject>? execute = null)
        => new Dictionary<string, INwdCommand> { ["test"] = new TestCommand(execute ?? (() => new JObject())) };

    private static async Task<TcpClient> Connect(TcpTransportServer server)
    { var client = new TcpClient(); await client.ConnectAsync("127.0.0.1", server.Port); return client; }

    private static Task Send(TcpClient peer, TcpTransportServer server, int timeoutMs = 30000)
        => peer.GetStream().WriteAsync(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new NwdCommandEnvelope
        { Id = Guid.NewGuid(), AuthToken = server.AuthToken, Command = "test", Params = new JObject(), TimeoutMs = timeoutMs, RecordCalls = false }) + "\n")).AsTask();

    private sealed class TestCommand(Func<JObject> execute) : INwdCommand
    {
        public string Name => "test";
        public bool IsReadOnly => true;
        public NwdCommandResult Execute(NwdCommandContext context, JObject parameters)
            => NwdCommandResult.Success(Guid.Empty, execute(), new NwdResponseMeta());
    }

    public void Dispose()
    {
        NavisworksUiThreadInvoker.Override = null;
        Directory.Delete(_dir, true);
    }
}
