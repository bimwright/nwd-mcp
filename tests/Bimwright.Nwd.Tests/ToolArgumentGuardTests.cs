using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Logging;
using Bimwright.Nwd.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

// BW-ARGS-001 (A1-A3, A5-A10) + rvt-mcp v2.5.3 strict mode on writes/unannotated tools and SafetyOrScopeKeys,
// exercised over an in-process MCP stream transport with the exact production ToolArgumentGuard filter.
[Collection("Call log")]
public sealed class ToolArgumentGuardTests
{
    private const string SecretMarker = "BWARGS-SECRET-7f3a";

    [Theory]
    [InlineData("")]
    [InlineData(",\"arguments\":null")]
    [InlineData(",\"arguments\":{}")]
    public async Task A1_MissingRequired_RejectsAbsentNullAndEmptyArgumentsBeforeDispatch(string argumentsMember)
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallRawAsync("{\"name\":\"nwd_open_file\"" + argumentsMember + "}");

        Assert.True(r.IsError);
        Assert.NotNull(r.Data);
        Assert.False(r.Data!.Value<bool>("ok"));
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data["error"]?["code"]);
        var details = (JObject)r.Data["error"]!["details"]!;
        Assert.Equal(new[] { "path" }, ((JArray)details["missing"]!).Select(v => (string)v!).ToArray());
        Assert.Empty((JArray)details["received"]!);
        Assert.Contains((JArray)details["expected"]!, e => (string?)e["name"] == "path" && e.Value<bool>("required"));
        Assert.Contains((JArray)details["expected"]!, e => (string?)e["name"] == "discardChanges" && !e.Value<bool>("required"));
        Assert.Empty(h.Plugin.Received);
    }

    [Fact]
    public async Task A1_MissingRequired_WithMisnamedOptional_ReportsMissingAndDidYouMean()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_open_file", "{\"discard_changes\":true}");

        Assert.True(r.IsError);
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data!["error"]?["code"]);
        var details = (JObject)r.Data["error"]!["details"]!;
        Assert.Equal(new[] { "path" }, ((JArray)details["missing"]!).Select(v => (string)v!).ToArray());
        var unknown = Assert.Single((JArray)details["unknown"]!);
        Assert.Equal("discard_changes", (string?)unknown["key"]);
        Assert.Equal("discardChanges", (string?)unknown["did_you_mean"]);
        Assert.Contains("Rename 'discard_changes' to 'discardChanges'.", (string?)r.Data["error"]?["message"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Fact]
    public async Task A1_NestedParametersUnderWrapperKey_GivesNestingHint()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_open_file", "{\"arguments\":{\"path\":\"C:\\\\models\\\\a.nwd\"}}");

        Assert.True(r.IsError);
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data!["error"]?["code"]);
        Assert.Contains("nested under 'arguments'", (string?)r.Data["error"]?["message"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Theory]
    [InlineData("nwd_open_file", "{\"path\":\"C:\\\\models\\\\a.nwd\",\"discard_changes\":true}", "discard_changes", "discardChanges")]
    [InlineData("nwd_open_file", "{\"path\":\"C:\\\\models\\\\a.nwd\",\"extra\":1}", "extra", null)]
    [InlineData("nwd_unhide_all", "{\"extra\":1}", "extra", null)]
    [InlineData("nwd_hide_items", "{\"itemIds\":[\"0:0\"],\"extra\":true}", "extra", null)]
    [InlineData("nwd_switch_target", "{\"targetId\":\"auto\",\"REBIND\":true}", "REBIND", "rebind")]
    public async Task StrictMode_WriteTool_RejectsUnknownKeysBeforeDispatch(
        string tool, string arguments, string expectedKey, string? expectedSuggestion)
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync(tool, arguments);

        Assert.True(r.IsError);
        Assert.False(r.Data!.Value<bool>("ok"));
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data["error"]?["code"]);
        var details = (JObject)r.Data["error"]!["details"]!;
        Assert.Empty((JArray)details["missing"]!);
        var entry = Assert.Single((JArray)details["unknown"]!);
        Assert.Equal(expectedKey, (string?)entry["key"]);
        Assert.Equal(expectedSuggestion, (string?)entry["did_you_mean"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Fact]
    public async Task StrictMode_UnannotatedSendCode_RejectsUnknownKeyAndReportsTypelessDataAsAny()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_send_code", "{\"code\":\"return 1;\",\"resultContract\":\"task_v1\"}");

        Assert.True(r.IsError);
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data!["error"]?["code"]);
        var details = (JObject)r.Data["error"]!["details"]!;
        var unknown = Assert.Single((JArray)details["unknown"]!);
        Assert.Equal("resultContract", (string?)unknown["key"]);
        Assert.Equal("result_contract", (string?)unknown["did_you_mean"]);
        var dataExpected = Assert.Single((JArray)details["expected"]!, e => (string?)e["name"] == "data");
        Assert.Equal("any", (string?)dataExpected["type"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Theory]
    [InlineData("nwd_get_model_tree", "{\"max_depth\":1}", "max_depth", "maxDepth")]
    [InlineData("nwd_get_model_tree", "{\"max_items\":10}", "max_items", "maxItems")]
    [InlineData("nwd_get_model_tree", "{\"OUTPUT\":\"file\"}", "OUTPUT", "output")]
    [InlineData("nwd_batch_get_properties", "{\"itemIds\":[\"0:0\"],\"max_items\":5}", "max_items", "maxItems")]
    [InlineData("nwd_find_items_by_name", "{\"name\":\"Pipe\",\"EXACT\":true}", "EXACT", "exact")]
    [InlineData("nwd_execute_search_set", "{\"setId\":\"Set1\",\"SELECT\":true}", "SELECT", "select")]
    [InlineData("nwd_health_check", "{\"checkUpdates\":true}", "checkUpdates", "check_updates")]
    [InlineData("nwd_list_recent_files", "{\"LIMIT\":5}", "LIMIT", "limit")]
    [InlineData("nwd_get_document_info", "{\"max_items\":5}", "max_items", null)]
    public async Task StrictMode_ReadOnlyTool_RejectsSafetyOrScopeKeysBeforeDispatch(
        string tool, string arguments, string expectedKey, string? expectedSuggestion)
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync(tool, arguments);

        Assert.True(r.IsError);
        Assert.False(r.Data!.Value<bool>("ok"));
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data["error"]?["code"]);
        var entry = Assert.Single((JArray)r.Data["error"]!["details"]!["unknown"]!);
        Assert.Equal(expectedKey, (string?)entry["key"]);
        Assert.Equal(expectedSuggestion, (string?)entry["did_you_mean"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Fact]
    public async Task A2_A3_ReadOnlyTool_OrdinaryUnknownKey_RunsAndAttachesIgnoredArguments()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_get_document_info", "{\"extra\":1}");

        Assert.False(r.IsError);
        var ignored = Assert.IsType<JObject>(r.Data!["_ignored_arguments"]);
        var entry = Assert.Single((JArray)ignored["unknown"]!);
        Assert.Equal("extra", (string?)entry["key"]);
        Assert.Null(entry["did_you_mean"]);
        Assert.Contains("were ignored", (string?)ignored["note"]);
        Assert.Equal("get_document_info", h.Plugin.Single().Command);
    }

    // T-25d: attaching _ignored_arguments read the whole result again with Newtonsoft's defaults, which wrote a
    // "+00:00" timestamp back in local time.
    [Fact]
    public async Task Ignored_arguments_keep_date_strings_as_sent()
    {
        const string started = "2026-12-10T01:02:03.4567890+00:00";
        await using var h = await Harness.StartAsync();
        h.Plugin.Reply = env => Bimwright.Nwd.Shared.Infrastructure.NwdCommandResult.Success(env.Id,
            new JObject { ["started_utc"] = started }, new Bimwright.Nwd.Shared.Infrastructure.NwdResponseMeta());

        var r = await h.CallAsync("nwd_get_document_info", "{\"extra\":1}");

        Assert.NotNull(r.Data!["_ignored_arguments"]);
        Assert.Contains($"\"started_utc\":\"{started}\"", r.Text);
    }

    [Fact]
    public async Task A2_A3_ReadOnlyTool_MisnamedNonSafetyKey_RunsAndSuggestsDidYouMean()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_get_item_properties", "{\"itemId\":\"0:0\",\"item_id\":\"0:1\"}");

        Assert.False(r.IsError);
        var ignored = Assert.IsType<JObject>(r.Data!["_ignored_arguments"]);
        var entry = Assert.Single((JArray)ignored["unknown"]!);
        Assert.Equal("item_id", (string?)entry["key"]);
        Assert.Equal("itemId", (string?)entry["did_you_mean"]);
        Assert.Equal("get_item_properties", h.Plugin.Single().Command);
    }

    [Fact]
    public async Task A2_A3_ReadOnlyTool_NonJsonAndArrayResult_AppendsIgnoredArgumentsLine()
    {
        var plainTool = new FakeMcpTool(
            "test_plain_read",
            """{"type":"object","properties":{}}""",
            readOnlyHint: true,
            (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = "plain-text-response" } }
            }));

        await using var h = await Harness.StartAsync(extraTools: new[] { plainTool });

        var plain = await h.CallAsync("test_plain_read", "{\"extra\":1}");
        Assert.False(plain.IsError);
        Assert.StartsWith("plain-text-response\n_ignored_arguments: ", plain.Text);
        Assert.Contains("\"extra\"", plain.Text);

        // nwd_list_available_targets returns a JSON array (not an object).
        var targets = await h.CallAsync("nwd_list_available_targets", "{\"extra\":1}");
        Assert.False(targets.IsError);
        Assert.Contains("\n_ignored_arguments: ", targets.Text);
        Assert.Contains("\"extra\"", targets.Text);
    }

    [Fact]
    public async Task A5_UnknownTool_KeepsSdkJsonRpcError()
    {
        await using var h = await Harness.StartAsync();
        var response = await h.RequestAsync("{\"name\":\"nwd_no_such_tool\",\"arguments\":{}}");
        Assert.Equal(-32602, response["error"]!.Value<int>("code"));
    }

    [Fact]
    public async Task A5_SchemaWithoutProperties_AndAdditionalPropertiesTrue_PassThrough()
    {
        var noPropsInvoked = false;
        var extraAllowedInvoked = false;
        var noPropsTool = new FakeMcpTool(
            "test_no_props",
            """{"type":"object"}""",
            readOnlyHint: false,
            (_, _) =>
            {
                noPropsInvoked = true;
                return ValueTask.FromResult(new CallToolResult
                {
                    Content = new List<ContentBlock> { new TextContentBlock { Text = """{"ok":true}""" } }
                });
            });
        var extraAllowedTool = new FakeMcpTool(
            "test_extra_allowed",
            """{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":true}""",
            readOnlyHint: false,
            (_, _) =>
            {
                extraAllowedInvoked = true;
                return ValueTask.FromResult(new CallToolResult
                {
                    Content = new List<ContentBlock> { new TextContentBlock { Text = """{"ok":true}""" } }
                });
            });

        await using var h = await Harness.StartAsync(extraTools: new[] { noPropsTool, extraAllowedTool });

        var r1 = await h.CallAsync("test_no_props", "{\"anything\":123}");
        Assert.False(r1.IsError);
        Assert.True(noPropsInvoked);
        Assert.Null(r1.Data!["_ignored_arguments"]);

        var r2 = await h.CallAsync("test_extra_allowed", "{\"id\":\"1\",\"freeform\":true}");
        Assert.False(r2.IsError);
        Assert.True(extraAllowedInvoked);
        Assert.Null(r2.Data!["_ignored_arguments"]);
    }

    [Fact]
    public async Task A7_ToolExceptionPassesThroughGuardWithoutBeingRewritten()
    {
        var invoked = false;
        var throwingTool = new FakeMcpTool(
            "test_throws",
            """{"type":"object","properties":{"x":{"type":"string"}},"required":["x"]}""",
            readOnlyHint: true,
            (_, _) =>
            {
                invoked = true;
                throw new InvalidOperationException("synthetic-tool-failure");
            });

        await using var h = await Harness.StartAsync(enableCallLog: true, extraTools: new[] { throwingTool });
        var response = await h.RequestAsync("{\"name\":\"test_throws\",\"arguments\":{\"x\":\"ok\"}}");

        Assert.True(invoked);
        Assert.DoesNotContain("INVALID_ARGUMENT", response.ToString());
        var row = JObject.Parse(Assert.Single(h.CallLogLines()));
        Assert.False(row.Value<bool>("ok"));
        Assert.Equal(nameof(InvalidOperationException), (string?)row["error"]);
    }

    [Fact]
    public async Task A8_ReportedKeyNamesAreCappedInCountAndLength_AndNeverEchoValues()
    {
        await using var h = await Harness.StartAsync();
        var keys = Enumerable.Range(0, 40).Select(i => $"\"{new string('k', 80)}{i:D2}\":\"{SecretMarker}\"");
        var r = await h.CallAsync("nwd_open_file", "{" + string.Join(",", keys) + "}");

        Assert.True(r.IsError);
        Assert.DoesNotContain(SecretMarker, r.Raw);
        var details = (JObject)r.Data!["error"]!["details"]!;
        var received = ((JArray)details["received"]!).Select(v => (string)v!).ToArray();
        Assert.Equal(ToolArgumentGuard.MaxKeys, received.Length);
        Assert.All(received, k => Assert.Equal(ToolArgumentGuard.MaxNameLength, k.Length));
        Assert.Empty(h.Plugin.Received);
    }

    [Theory]
    [InlineData("nwd_open_file", "{\"path\":\"" + SecretMarker + "\",\"discard_changes\":true}", "unknown_arguments")]
    [InlineData("nwd_send_code", "{\"Code\":\"" + SecretMarker + "\"}", "missing_required")]
    [InlineData("nwd_send_code", "{\"code\":\"" + SecretMarker + "\",\"extra\":1}", "unknown_arguments")]
    public async Task A9_RejectedCallLogsKeyOnlyPayloadAndNeverSecretValues(
        string tool, string arguments, string expectedReason)
    {
        await using var h = await Harness.StartAsync(enableCallLog: true);
        var r = await h.CallAsync(tool, arguments);

        Assert.True(r.IsError);
        Assert.DoesNotContain(SecretMarker, r.Raw);
        Assert.Empty(h.Plugin.Received);

        var logText = h.CallLogText();
        Assert.DoesNotContain(SecretMarker, logText);
        var row = JObject.Parse(Assert.Single(h.CallLogLines()));
        Assert.False(row.Value<bool>("ok"));
        Assert.Equal(tool, (string?)row["tool"]);
        var logged = Assert.IsType<JObject>(row["params"]);
        Assert.True(logged.Value<bool>("rejected"));
        Assert.Equal(expectedReason, (string?)logged["reason"]);
        Assert.NotNull(logged["received_keys"]);
    }

    [Fact]
    public async Task WhitespacePaddedSafetyOrScopeKey_IsStillRejectedOnReadOnlyTool()
    {
        await using var h = await Harness.StartAsync();
        var r = await h.CallAsync("nwd_get_model_tree", "{\" max_depth \":3}");

        Assert.True(r.IsError);
        Assert.Equal("INVALID_ARGUMENT", (string?)r.Data!["error"]!["code"]);
        var unknown = (JArray)r.Data["error"]!["details"]!["unknown"]!;
        Assert.Equal("maxDepth", (string?)unknown[0]["did_you_mean"]);
        Assert.Empty(h.Plugin.Received);
    }

    [Fact]
    public async Task NonObjectPropertySchema_FallsBackToAnyTypeCleanly()
    {
        var weirdTool = new FakeMcpTool(
            "test_weird_prop",
            """{"type":"object","properties":{"a":true,"b":{"type":["string","null"]}},"required":["a"]}""",
            readOnlyHint: false,
            (_, _) => ValueTask.FromResult(new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = """{"ok":true}""" } }
            }));

        await using var h = await Harness.StartAsync(extraTools: new[] { weirdTool });
        var r = await h.CallAsync("test_weird_prop", "{}");

        Assert.True(r.IsError);
        var expected = (JArray)r.Data!["error"]!["details"]!["expected"]!;
        Assert.Equal("any", (string?)expected.Single(e => (string?)e["name"] == "a")["type"]);
        Assert.Equal("string|null", (string?)expected.Single(e => (string?)e["name"] == "b")["type"]);
    }

    private sealed class FakeMcpTool : McpServerTool
    {
        private readonly Func<RequestContext<CallToolRequestParams>, CancellationToken, ValueTask<CallToolResult>> _handler;

        public FakeMcpTool(
            string name,
            string inputSchemaJson,
            bool? readOnlyHint,
            Func<RequestContext<CallToolRequestParams>, CancellationToken, ValueTask<CallToolResult>> handler)
        {
            _handler = handler;
            using var doc = JsonDocument.Parse(inputSchemaJson);
            ProtocolTool = new Tool
            {
                Name = name,
                Description = "Synthetic test tool.",
                InputSchema = doc.RootElement.Clone(),
                Annotations = readOnlyHint.HasValue
                    ? new ToolAnnotations { ReadOnlyHint = readOnlyHint.Value }
                    : null
            };
        }

        public override Tool ProtocolTool { get; }
        public override IReadOnlyList<object> Metadata => Array.Empty<object>();
        public override ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
            => _handler(request, cancellationToken);
    }

    internal sealed record CallResult(string Raw, bool IsError, string Text, JObject? Data);

    internal sealed class Harness : IAsyncDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "nwd-bw-args-" + Guid.NewGuid().ToString("N"));
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(20));
        private NamedPipeServerStream? _input;
        private NamedPipeClientStream? _output;
        private StreamReader? _reader;
        private IHost? _host;
        private int _nextId = 10;
        private FakePlugin? _plugin;

        /// <summary>The loopback plug-in behind the gateway, unless the caller started it with its own client.</summary>
        public FakePlugin Plugin => _plugin ??= new FakePlugin();

        /// <param name="client">A gateway client of the caller's own fake instances, with its <paramref name="config"/>; default: <see cref="Plugin"/>.</param>
        public static async Task<Harness> StartAsync(bool enableCallLog = false, IEnumerable<McpServerTool>? extraTools = null,
            PluginClient? client = null, NwdMcpConfig? config = null)
        {
            var h = new Harness();
            await h.InitAsync(enableCallLog, extraTools, client, config);
            return h;
        }

        private async Task InitAsync(bool enableCallLog, IEnumerable<McpServerTool>? extraTools, PluginClient? client, NwdMcpConfig? config)
        {
            if (client is null)
            {
                client = Plugin.Client;
                config = Plugin.Config;
            }
            else if (config is null)
                throw new ArgumentNullException(nameof(config), "A caller's client needs its config.");
            Directory.CreateDirectory(_root);
            NwdCallLog.DirectoryOverride = _root;

            var pipe = "nwd-bw-args-" + Guid.NewGuid().ToString("N");
            _input = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _output = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            await Task.WhenAll(_input.WaitForConnectionAsync(_deadline.Token), _output.ConnectAsync(_deadline.Token));

            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton(config);
            builder.Services.AddSingleton<ServerState>();
            builder.Services.AddSingleton(client);

            var responseBudget = ResponseBudget.CreateDefault(
                new ResponseSpillWriter(Path.Combine(_root, "spill")),
                ResponseSizePolicy.Limits.From(config));
            var callLog = new ToolCallLog(enableCallLog);

            var mcp = builder.Services
                .AddMcpServer(Program.ConfigureMcpServerOptions)
                .WithStreamServerTransport(_input, _input);
            mcp = ToolArgumentGuard.AddCallFilter(mcp, client, responseBudget, callLog);
            mcp = Program.RegisterToolsets(
                mcp,
                Program.ResolveToolTypesForRegistration(new NwdMcpConfig { Toolsets = new() { "all" }, EnableSendCode = true }),
                client.GatewayIdentity,
                readOnly: false);
            if (extraTools != null)
                mcp.WithTools(extraTools);

            _host = builder.Build();
            await _host.StartAsync(_deadline.Token);
            _reader = new StreamReader(_output, new UTF8Encoding(false));

            await SendAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"bw-args-tests","version":"1"}}}""");
            await ReceiveAsync(1);
            await SendAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
        }

        public Task<CallResult> CallAsync(string tool, string argumentsJson)
            => CallRawAsync("{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}");

        public async Task<CallResult> CallRawAsync(string paramsJson)
        {
            var response = await RequestAsync(paramsJson);
            var result = (JObject)response["result"]!;
            var text = (string)result["content"]![0]!["text"]!;
            JObject? data = null;
            try { data = JObject.Parse(text); } catch (Newtonsoft.Json.JsonException) { }
            return new CallResult(response.ToString(Newtonsoft.Json.Formatting.None), result.Value<bool?>("isError") == true, text, data);
        }

        public async Task<JObject> RequestAsync(string paramsJson)
        {
            var id = _nextId++;
            await SendAsync("{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":" + paramsJson + "}");
            return await ReceiveAsync(id);
        }

        public string[] CallLogLines()
        {
            var path = Path.Combine(_root, ToolCallLog.FileName);
            return File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Length > 0).ToArray() : Array.Empty<string>();
        }

        public string CallLogText() => string.Join("\n", CallLogLines());

        private async Task SendAsync(string line)
        {
            var bytes = Encoding.UTF8.GetBytes(line + "\n");
            await _output!.WriteAsync(bytes, 0, bytes.Length, _deadline.Token);
            await _output.FlushAsync(_deadline.Token);
        }

        private async Task<JObject> ReceiveAsync(int id)
        {
            while (true)
            {
                var line = await _reader!.ReadLineAsync().WaitAsync(_deadline.Token);
                if (line == null) throw new EndOfStreamException("server closed the stream");
                var message = JObject.Parse(line);
                if (message["id"]?.Type == JTokenType.Integer && message.Value<int>("id") == id)
                    return message;
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                _reader?.Dispose();
                _output?.Dispose();
                if (_host != null)
                {
                    await _host.StopAsync(TimeSpan.FromSeconds(5));
                    _host.Dispose();
                }
            }
            finally
            {
                _input?.Dispose();
                _deadline.Dispose();
                _plugin?.Dispose();
                NwdCallLog.DirectoryOverride = null;
                if (Directory.Exists(_root))
                    try { Directory.Delete(_root, true); } catch { }
            }
        }
    }
}
