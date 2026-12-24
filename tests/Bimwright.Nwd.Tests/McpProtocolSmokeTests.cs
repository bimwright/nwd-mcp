using System.Diagnostics;
using System.Reflection;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ModelContextProtocol.Server;

namespace Bimwright.Nwd.Tests;

public sealed class McpProtocolSmokeTests
{
    private static readonly string[] AlwaysLoadKeys = { "anthropic/alwaysLoad", "antigravity/alwaysLoad" };
    private static readonly string[] ExpectedAlwaysLoadTools =
    {
        "nwd_health_check", "nwd_list_available_targets", "nwd_switch_target"
    };

    public static IEnumerable<object[]> ToolsetCases()
        => Program.ToolsetRegistrations.Select(registration => new object[] { registration.Name, registration.ToolType });

    [Theory]
    [MemberData(nameof(ToolsetCases))]
    public async Task EachToolsetRegistersItsDeclaredToolsOverStdio(string toolset, Type toolType)
    {
        var responses = await RunProtocolHandshake(toolset: toolset);
        var expected = toolType.GetMethods()
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(name => name is not null)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        var actual = ((JArray)responses[1]["result"]!["tools"]!)
            .Select(tool => (string?)tool["name"])
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Server_exposes_tools_list_over_stdio()
    {
        var responses = await RunProtocolHandshake();
        Assert.NotNull(responses[0]["result"]?["capabilities"]?["tools"]);
        Assert.Equal("nwd-mcp", (string?)responses[0]["result"]?["serverInfo"]?["name"]);
        var tools = Assert.IsAssignableFrom<JArray>(responses[1]["result"]?["tools"]);
        Assert.Equal(45, tools.Count);
        Assert.Contains(tools, t => (string?)t["name"] == "nwd_list_available_targets");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Health_schema_and_runtime_evidence_are_available_over_MCP_including_read_only(
        bool readOnly, bool explicitArgument)
    {
        var responses = await RunProtocolHandshake(checkHealth: true, readOnly: readOnly, explicitArgument: explicitArgument);
        var tools = (JArray)responses[1]["result"]!["tools"]!;
        Assert.Equal(readOnly ? 28 : 45, tools.Count);
        var health = Assert.Single(tools, tool => (string?)tool["name"] == "nwd_health_check");
        Assert.Equal("boolean", (string?)health["inputSchema"]?["properties"]?["check_updates"]?["type"]);
        Assert.DoesNotContain("check_updates", health["inputSchema"]?["required"]?.Values<string>() ?? Array.Empty<string>());
        Assert.True(health["annotations"]!.Value<bool>("readOnlyHint"));
        Assert.False(health["annotations"]!.Value<bool>("destructiveHint"));
        Assert.True(health["annotations"]!.Value<bool>("openWorldHint"));
        Assert.Contains("nwd_health_check(check_updates=true)", (string?)health["description"]);
        Assert.Contains("update.notification", (string?)health["description"]);
        Assert.Contains("bundle_update_proposal_allowed", (string?)health["description"]);
        Assert.Contains("nwd_health_check(check_updates=true)", (string?)responses[0]["result"]?["instructions"]);
        // INSTR-MOVE-TO-TOOL: update-check detail moved from the instructions into the health description.
        var instructions = (string)responses[0]["result"]!["instructions"]!;
        Assert.Contains("protected_component_reasons", (string?)health["description"]);
        Assert.DoesNotContain("protected_component_reasons", instructions);
        // INSTR-MAX-2KB, INSTR-SAFETY-BLOCK (FC-SRV-06): wire instructions fit in 2,048 UTF-8 bytes and end with Safety & permissions.
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(instructions) <= 2048);
        Assert.EndsWith(ServerInstructions.SafetyAndPermissions, instructions);
        AssertFeedbackLine(instructions);
        AssertWireToolDescriptionCaps(tools);
        AssertAlwaysLoadMetadata(tools, readOnly: readOnly);
        var data = JObject.Parse((string)responses[2]["result"]!["content"]![0]!["text"]!);
        Assert.Equal(Program.ServerInformationalVersion, (string?)responses[0]["result"]?["serverInfo"]?["version"]);
        Assert.Equal((string?)responses[0]["result"]?["serverInfo"]?["version"], (string?)data["mcp"]?["server_informational_version"]);
        Assert.True(JToken.DeepEquals(responses[0]["result"]?["serverInfo"]?["version"],
            data["client_verification"]?["expected_server_info"]?["version"]));
        Assert.True(JToken.DeepEquals(health["_meta"]?[HealthRuntimeInfo.ClientRuntimeMetadataKey],
            data["client_verification"]?["expected_runtime"]));
        Assert.Equal("not_observable_by_server", (string?)data["client_verification"]?["status"]);
        Assert.NotEmpty(data["mcp"]!["server_build_id"]!.Value<string>()!);
        Assert.Equal("not_checked", (string?)data["update"]?["status"]);
        Assert.Equal("check_only", (string?)data["update_guidance"]?["mode"]);
        Assert.False(data["update_guidance"]!.Value<bool>("requires_user_authorization"));
        Assert.DoesNotContain("install.ps1", data["update_guidance"]!["steps"]!.ToString());
        // The disposable profile has no Navisworks descriptors.
        Assert.False(data.Value<bool>("host_connected"));
        Assert.False(data.Value<bool>("ok"));
        Assert.True(responses[2]["result"]!.Value<bool>("isError"));
    }

    [Fact]
    public async Task Reconnect_can_detect_a_catalog_cached_from_a_previous_process_with_the_same_version()
    {
        var previous = await RunProtocolHandshake(checkHealth: true);
        var current = await RunProtocolHandshake(checkHealth: true);
        var oldTool = ((JArray)previous[1]["result"]!["tools"]!).Single(t => (string?)t["name"] == "nwd_health_check");
        var newTool = ((JArray)current[1]["result"]!["tools"]!).Single(t => (string?)t["name"] == "nwd_health_check");
        var data = JObject.Parse((string)current[2]["result"]!["content"]![0]!["text"]!);
        var expected = data["client_verification"]!["expected_runtime"]!;
        Assert.Equal((string?)previous[0]["result"]?["serverInfo"]?["version"], (string?)current[0]["result"]?["serverInfo"]?["version"]);
        Assert.False(JToken.DeepEquals(oldTool["_meta"]?[HealthRuntimeInfo.ClientRuntimeMetadataKey], expected));
        Assert.True(JToken.DeepEquals(newTool["_meta"]?[HealthRuntimeInfo.ClientRuntimeMetadataKey], expected));
    }

    // SDK-UPGRADE, SDK-OLD-AND-NEW-CLIENT: MCP 2026-07-28 clients negotiate via server/discover + per-request _meta
    // without calling initialize and still receive instructions, serverInfo, tools/list and tool results.
    [Theory]
    [InlineData(false, 45)]
    [InlineData(true, 28)]
    public async Task Modern_2026_07_28_server_discover_and_stateless_requests_work_over_stdio(bool readOnly, int expectedToolCount)
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(serverAssembly);
        startInfo.ArgumentList.Add("--toolsets");
        startInfo.ArgumentList.Add("all");
        startInfo.ArgumentList.Add("--enable-send-code");
        startInfo.ArgumentList.Add("--read-only");
        startInfo.ArgumentList.Add(readOnly ? "true" : "false");
        startInfo.ArgumentList.Add("--timeout-ms");
        startInfo.ArgumentList.Add("1000");
        foreach (var key in startInfo.Environment.Keys.Where(k => k.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        var profile = Directory.CreateTempSubdirectory("nwd-modern-protocol-");
        startInfo.Environment["LOCALAPPDATA"] = profile.FullName;

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start nwd-mcp server.");
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            var meta = new JObject
            {
                ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                ["io.modelcontextprotocol/clientInfo"] = new JObject { ["name"] = "modern-smoke", ["version"] = "1.0" },
                ["io.modelcontextprotocol/clientCapabilities"] = new JObject(),
            };

            async Task<JObject> SendModernAsync(int id, string method, JObject? extraParams = null)
            {
                var @params = extraParams is null ? new JObject() : (JObject)extraParams.DeepClone();
                @params["_meta"] = meta.DeepClone();
                await process.StandardInput.WriteLineAsync(new JObject
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id,
                    ["method"] = method,
                    ["params"] = @params,
                }.ToString(Formatting.None));
                return await ReadJsonResponse(process, method);
            }

            var discover = await SendModernAsync(1, "server/discover");
            Assert.Null(discover["error"]);
            var discoverResult = (JObject)discover["result"]!;
            Assert.Contains("2026-07-28", discoverResult["supportedVersions"]!.Values<string>());
            Assert.NotNull(discoverResult["capabilities"]?["tools"]);

            var instructions = (string?)discoverResult["instructions"];
            Assert.Equal(ServerInstructions.Text, instructions);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(instructions!) <= 2048);
            Assert.EndsWith(ServerInstructions.SafetyAndPermissions, instructions);
            AssertFeedbackLine(instructions!);

            var serverInfo = discoverResult["_meta"]?["io.modelcontextprotocol/serverInfo"] as JObject;
            Assert.NotNull(serverInfo);
            Assert.Equal("nwd-mcp", (string?)serverInfo!["name"]);
            Assert.Equal(Program.ServerInformationalVersion, (string?)serverInfo["version"]);

            var toolsReply = await SendModernAsync(2, "tools/list");
            Assert.Null(toolsReply["error"]);
            var tools = (JArray)toolsReply["result"]!["tools"]!;
            Assert.Equal(expectedToolCount, tools.Count);
            AssertWireToolDescriptionCaps(tools);
            AssertAlwaysLoadMetadata(tools, readOnly: readOnly);

            var healthTool = Assert.Single(tools, t => (string?)t["name"] == "nwd_health_check");
            var healthCall = await SendModernAsync(3, "tools/call", new JObject
            {
                ["name"] = "nwd_health_check",
                ["arguments"] = new JObject { ["check_updates"] = false },
            });
            Assert.Null(healthCall["error"]);
            Assert.True(healthCall["result"]!.Value<bool>("isError"));
            var data = JObject.Parse((string)healthCall["result"]!["content"]![0]!["text"]!);
            Assert.Equal((string?)serverInfo["version"], (string?)data["mcp"]?["server_informational_version"]);
            Assert.True(JToken.DeepEquals(healthTool["_meta"]?[HealthRuntimeInfo.ClientRuntimeMetadataKey],
                data["client_verification"]?["expected_runtime"]));

            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var stderr = await stderrTask;
            Assert.True(process.ExitCode == 0, "nwd-mcp server exited with code " + process.ExitCode + ". Stderr: " + stderr);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            profile.Delete(recursive: true);
        }
    }

    // TOOL-ALWAYSLOAD, INSTR-MAX-2KB, INSTR-SAFETY-BLOCK: verify bare default and --disable-send-code launches too.
    [Theory]
    [InlineData(false, 45)]
    [InlineData(true, 42)]
    public async Task Default_and_disable_send_code_launches_publish_alwaysLoad_and_bounded_instructions(
        bool disableSendCode, int expectedCount)
    {
        var responses = await RunProtocolHandshake(bareDefault: !disableSendCode, disableSendCode: disableSendCode);
        var instructions = (string)responses[0]["result"]!["instructions"]!;
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(instructions) <= 2048);
        Assert.EndsWith(ServerInstructions.SafetyAndPermissions, instructions);
        AssertFeedbackLine(instructions);
        var tools = (JArray)responses[1]["result"]!["tools"]!;
        Assert.Equal(expectedCount, tools.Count);
        AssertWireToolDescriptionCaps(tools);
        AssertAlwaysLoadMetadata(tools, readOnly: false, expectSendCode: !disableSendCode);
    }

    // INSTR-MAX-2KB, FC-SRV-06, TOOL-ALWAYSLOAD: filtered catalogs must not misdirect the agent.
    [Theory]
    [InlineData("meta", false, false, true, true)]
    [InlineData("query", false, true, false, false)]
    [InlineData("files_write", false, false, false, false)]
    [InlineData("meta", true, false, false, true)]
    public async Task Filtered_toolsets_publish_safe_startup_guidance(string toolset, bool readOnly,
        bool hasHealth, bool hasSwitch, bool hasReport)
    {
        var responses = await RunProtocolHandshake(toolset: toolset, readOnly: readOnly);
        var tools = (JArray)responses[1]["result"]!["tools"]!;
        var names = tools.Select(t => (string)t["name"]!).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(hasHealth, names.Contains("nwd_health_check"));
        Assert.Equal(hasSwitch, names.Contains("nwd_switch_target"));
        Assert.Equal(hasReport, names.Contains("nwd_report_task_result"));

        var instructions = (string)responses[0]["result"]!["instructions"]!;
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(instructions) <= 2048);
        Assert.EndsWith(ServerInstructions.SafetyAndPermissions, instructions);
        AssertFeedbackLine(instructions);
        Assert.Contains("Use only registered tools", instructions);
        Assert.Contains("if available, call nwd_health_check(check_updates=true)", instructions);
        Assert.Contains("If available, call nwd_report_task_result", instructions);
        if (!hasSwitch)
        {
            Assert.Contains("If switching is unavailable, start reads with --target pid:<n>", instructions);
            Assert.Contains("For writes, include meta in writable mode", instructions);
        }
        AssertWireToolDescriptionCaps(tools);
        AssertAlwaysLoadMetadata(tools, readOnly, expectSendCode: false);
    }

    // BW-ARGS-001 (A1-A3, A8-A9) / FC-ERR-04: stdio E2E test for ToolArgumentGuard and key-only call logging.
    [Fact]
    public async Task ToolArgumentGuard_enforces_strict_write_and_safety_args_and_redacts_call_log_over_stdio()
    {
        const string secretValue = "SECRET-PATH-VAL-91a4";
        using var plugin = new FakePlugin();
        var profile = Directory.CreateTempSubdirectory("nwd-args-smoke-");
        var dataDir = Path.Combine(profile.FullName, "Bimwright", "nwd-mcp");
        Directory.CreateDirectory(dataDir);
        File.Copy(
            Path.Combine(plugin.Config.DescriptorDirectory, plugin.TargetId + ".json"),
            Path.Combine(dataDir, plugin.TargetId + ".json"));

        var serverAssembly = typeof(Program).Assembly.Location;
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(serverAssembly);
        startInfo.ArgumentList.Add("--enable-call-log");
        startInfo.ArgumentList.Add("--timeout-ms");
        startInfo.ArgumentList.Add("1000");
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        startInfo.Environment["LOCALAPPDATA"] = profile.FullName;

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start nwd-mcp server.");
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"args-smoke-test","version":"0.0"}}}""");
            await ReadJsonResponse(process, "initialize");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");

            // 1. Write tool rejects snake_case discard_changes with did_you_mean=discardChanges before dispatch.
            await process.StandardInput.WriteLineAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 2,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "nwd_open_file",
                    ["arguments"] = new JObject
                    {
                        ["path"] = @"C:\models\" + secretValue + ".nwd",
                        ["discard_changes"] = true
                    }
                }
            }.ToString(Formatting.None));
            var openResp = await ReadJsonResponse(process, "nwd_open_file");
            Assert.True(openResp["result"]!.Value<bool>("isError"));
            var openBody = JObject.Parse((string)openResp["result"]!["content"]![0]!["text"]!);
            Assert.False(openBody.Value<bool>("ok"));
            Assert.Equal("INVALID_ARGUMENT", (string?)openBody["error"]?["code"]);
            var openUnknown = Assert.Single((JArray)openBody["error"]!["details"]!["unknown"]!);
            Assert.Equal("discard_changes", (string?)openUnknown["key"]);
            Assert.Equal("discardChanges", (string?)openUnknown["did_you_mean"]);
            Assert.DoesNotContain(secretValue, openResp.ToString(Formatting.None));
            Assert.Empty(plugin.Received);

            // 2. Read-only tool rejects misnamed safety/scope arg max_depth with did_you_mean=maxDepth before dispatch.
            await process.StandardInput.WriteLineAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 3,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "nwd_get_model_tree",
                    ["arguments"] = new JObject { ["max_depth"] = 1 }
                }
            }.ToString(Formatting.None));
            var treeResp = await ReadJsonResponse(process, "nwd_get_model_tree");
            Assert.True(treeResp["result"]!.Value<bool>("isError"));
            var treeBody = JObject.Parse((string)treeResp["result"]!["content"]![0]!["text"]!);
            Assert.False(treeBody.Value<bool>("ok"));
            Assert.Equal("INVALID_ARGUMENT", (string?)treeBody["error"]?["code"]);
            var treeUnknown = Assert.Single((JArray)treeBody["error"]!["details"]!["unknown"]!);
            Assert.Equal("max_depth", (string?)treeUnknown["key"]);
            Assert.Equal("maxDepth", (string?)treeUnknown["did_you_mean"]);
            Assert.Empty(plugin.Received);

            // 3. Read-only tool allows an ordinary extra arg and attaches _ignored_arguments.
            await process.StandardInput.WriteLineAsync(new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 4,
                ["method"] = "tools/call",
                ["params"] = new JObject
                {
                    ["name"] = "nwd_get_document_info",
                    ["arguments"] = new JObject { ["extra_note"] = "hello" }
                }
            }.ToString(Formatting.None));
            var docResp = await ReadJsonResponse(process, "nwd_get_document_info");
            Assert.NotEqual(true, docResp["result"]!["isError"]?.Value<bool>());
            var docBody = JObject.Parse((string)docResp["result"]!["content"]![0]!["text"]!);
            var ignored = Assert.IsType<JObject>(docBody["_ignored_arguments"]);
            var ignoredEntry = Assert.Single((JArray)ignored["unknown"]!);
            Assert.Equal("extra_note", (string?)ignoredEntry["key"]);
            Assert.Equal("get_document_info", plugin.Single().Command);

            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var stderr = await stderrTask;
            Assert.True(process.ExitCode == 0, "nwd-mcp server exited with code " + process.ExitCode + ". Stderr: " + stderr);

            // 4. A9: call log records key-only rejection payloads and never secret argument values.
            var logPath = Path.Combine(dataDir, ToolCallLog.FileName);
            Assert.True(File.Exists(logPath));
            var rawLog = File.ReadAllText(logPath);
            Assert.DoesNotContain(secretValue, rawLog);

            var rows = File.ReadAllLines(logPath).Select(JObject.Parse).ToArray();
            Assert.Equal(3, rows.Length);
            Assert.False(rows[0].Value<bool>("ok"));
            Assert.True(rows[0]["params"]!.Value<bool>("rejected"));
            Assert.Equal("unknown_arguments", (string?)rows[0]["params"]!["reason"]);
            Assert.Equal(new[] { "discard_changes" }, ((JArray)rows[0]["params"]!["unknown"]!).Select(v => (string)v!).ToArray());
            Assert.Equal(new[] { "path", "discard_changes" }, ((JArray)rows[0]["params"]!["received_keys"]!).Select(v => (string)v!).ToArray());

            Assert.False(rows[1].Value<bool>("ok"));
            Assert.True(rows[1]["params"]!.Value<bool>("rejected"));
            Assert.Equal("unknown_arguments", (string?)rows[1]["params"]!["reason"]);
            Assert.Equal(new[] { "max_depth" }, ((JArray)rows[1]["params"]!["unknown"]!).Select(v => (string)v!).ToArray());

            Assert.True(rows[2].Value<bool>("ok"));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            profile.Delete(recursive: true);
        }
    }

    // FB-GW-04 (FB-GW-01): the wire instructions carry the static feedback pointer as exactly one line of its
    // own, before the Safety & permissions block that stays last.
    private static void AssertFeedbackLine(string instructions)
    {
        const string feedbackLine = "Problems or feedback: https://bimwright.dev/feedback";
        Assert.Single(instructions.Split('\n'), line => line == feedbackLine);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(instructions, "https?://"));
        Assert.True(instructions.IndexOf(feedbackLine, StringComparison.Ordinal)
            < instructions.IndexOf(ServerInstructions.SafetyAndPermissions, StringComparison.Ordinal));
    }

    private static void AssertWireToolDescriptionCaps(JArray tools)
    {
        foreach (var tool in tools)
        {
            var desc = (string?)tool["description"] ?? "";
            Assert.False(string.IsNullOrWhiteSpace(desc), $"{tool["name"]} has empty description");
            Assert.True(desc.Length <= 4096, $"{tool["name"]} description length {desc.Length} > 4096");
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(desc) <= 4096,
                $"{tool["name"]} description UTF-8 bytes > 4096");
            if (tool["inputSchema"]?["properties"] is JObject props)
                foreach (var prop in props.Properties())
                {
                    var pdesc = (string?)prop.Value["description"] ?? "";
                    Assert.True(System.Text.Encoding.UTF8.GetByteCount(pdesc) <= 2048,
                        $"{tool["name"]}.{prop.Name} description UTF-8 bytes > 2048");
                }
        }
    }

    private static void AssertAlwaysLoadMetadata(JArray tools, bool readOnly, bool expectSendCode = true)
    {
        var names = tools.Select(t => (string)t["name"]!).ToHashSet(StringComparer.Ordinal);
        var expectedAlwaysLoad = ExpectedAlwaysLoadTools.Where(names.Contains).ToArray();
        foreach (var alwaysLoadKey in AlwaysLoadKeys)
        {
            var actualAlwaysLoad = tools
                .Where(t => t["_meta"]?[alwaysLoadKey] is { Type: JTokenType.Boolean } flag && flag.Value<bool>())
                .Select(t => (string)t["name"]!)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expectedAlwaysLoad, actualAlwaysLoad);
        }
        var health = tools.SingleOrDefault(t => (string?)t["name"] == "nwd_health_check");
        if (health != null)
            Assert.NotNull(health["_meta"]?[HealthRuntimeInfo.ClientRuntimeMetadataKey]);
        var report = tools.SingleOrDefault(t => (string?)t["name"] == "nwd_report_task_result");
        if (report != null)
            foreach (var alwaysLoadKey in AlwaysLoadKeys)
                Assert.Null(report["_meta"]?[alwaysLoadKey]);
        if (!readOnly && expectSendCode)
        {
            var sendCode = Assert.Single(tools, t => (string?)t["name"] == "nwd_send_code");
            foreach (var alwaysLoadKey in AlwaysLoadKeys)
                Assert.Null(sendCode["_meta"]?[alwaysLoadKey]);
            Assert.NotEqual(true, sendCode["_meta"]?["anthropic/requiresUserInteraction"]?.Value<bool>());
        }
    }

    private static async Task<JObject[]> RunProtocolHandshake(bool checkHealth = false,
        bool readOnly = false, bool explicitArgument = false, string toolset = "all",
        bool bareDefault = false, bool disableSendCode = false)
    {
        var serverAssembly = typeof(Program).Assembly.Location;
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet", WorkingDirectory = Path.GetDirectoryName(serverAssembly)!,
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(serverAssembly);
        var args = bareDefault
            ? new[] { "--timeout-ms", "1000" }
            : disableSendCode
                ? new[] { "--disable-send-code", "--timeout-ms", "1000" }
                : new[] { "--toolsets", toolset, "--enable-send-code", "--read-only", readOnly ? "true" : "false", "--timeout-ms", "1000" };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);
        foreach (var key in startInfo.Environment.Keys.Where(key => key.StartsWith("BIMWRIGHT_NWD_", StringComparison.OrdinalIgnoreCase)).ToArray())
            startInfo.Environment.Remove(key);
        var profile = Directory.CreateTempSubdirectory("nwd-protocol-");
        startInfo.Environment["LOCALAPPDATA"] = profile.FullName;

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start nwd-mcp server.");
        var stderrTask = process.StandardError.ReadToEndAsync();
        try
        {
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"smoke-test","version":"0.0"}}}""");
            var initialize = await ReadJsonResponse(process, "initialize");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}""");
            await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
            var toolsList = await ReadJsonResponse(process, "tools/list");
            JObject? healthCall = null;
            if (checkHealth)
            {
                await process.StandardInput.WriteLineAsync(new JObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call",
                    ["params"] = new JObject { ["name"] = "nwd_health_check",
                        ["arguments"] = explicitArgument ? new JObject { ["check_updates"] = false } : new JObject() },
                }.ToString(Formatting.None));
                healthCall = await ReadJsonResponse(process, "health");
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var stderr = await stderrTask;
            Assert.True(process.ExitCode == 0, "nwd-mcp server exited with code " + process.ExitCode + ". Stderr: " + stderr);
            var responses = healthCall is null ? new[] { initialize, toolsList } : new[] { initialize, toolsList, healthCall };
            Assert.DoesNotContain(responses, r => r["error"] is not null);
            return responses;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            profile.Delete(recursive: true);
        }
    }

    private static async Task<JObject> ReadJsonResponse(Process process, string label)
    {
        var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
        if (string.IsNullOrWhiteSpace(line)) throw new InvalidOperationException("No MCP response received for " + label + ".");
        return JObject.Parse(line);
    }
}
