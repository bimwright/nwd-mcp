using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

public sealed class CommandDispatcherPolicyTests
{
    private sealed class CountingCommand(string name, bool isReadOnly) : INwdCommand
    {
        public string Name => name;
        public bool IsReadOnly => isReadOnly;
        public int Runs { get; private set; }
        public NwdCommandResult Execute(NwdCommandContext context, JObject parameters)
        {
            Runs++;
            return NwdCommandResult.Success(Guid.Empty, new JObject { ["ran"] = name }, new NwdResponseMeta());
        }
    }

    private static CommandDispatcher Dispatcher(StringComparer comparer, params INwdCommand[] commands)
    {
        var map = new Dictionary<string, INwdCommand>(comparer);
        foreach (var cmd in commands) map[cmd.Name] = cmd;
        return new CommandDispatcher(map, 10 * 1024 * 1024);
    }

    [Theory]
    [InlineData("send_code")]
    [InlineData("SEND_CODE")]
    [InlineData(" send_code ")]
    [InlineData(" Send_Code\t")]
    public void Send_code_case_and_whitespace_variants_are_blocked_when_disabled(string wireCommand)
    {
        foreach (var comparer in new[] { StringComparer.Ordinal, StringComparer.OrdinalIgnoreCase })
        {
            var cmd = new CountingCommand("send_code", isReadOnly: false);
            var d = Dispatcher(comparer, cmd);
            var result = d.Dispatch(
                new NwdCommandContext { EnableSendCode = false },
                new NwdCommandEnvelope { Command = wireCommand });

            Assert.False(result.Ok);
            Assert.Equal("SEND_CODE_DISABLED", result.Error!.Code);
            Assert.Equal(0, cmd.Runs);
        }
    }

    [Theory]
    [InlineData("SEND_CODE")]
    [InlineData(" send_code ")]
    public void Ordinal_registry_rejects_wrong_case_or_padded_send_code_even_when_enabled(string wireCommand)
    {
        var cmd = new CountingCommand("send_code", isReadOnly: false);
        var d = Dispatcher(StringComparer.Ordinal, cmd);
        var result = d.Dispatch(
            new NwdCommandContext { EnableSendCode = true, DocumentTarget = new DocumentTargetEnvelope() },
            new NwdCommandEnvelope { Command = wireCommand });

        Assert.False(result.Ok);
        Assert.Equal("INVALID_ARGUMENT", result.Error!.Code);
        Assert.Equal(0, cmd.Runs);
    }

    [Theory]
    [InlineData("goto_viewpoint")]
    [InlineData("clear_selection")]
    [InlineData("select_items_by_search")]
    public void Read_only_allows_transient_ui_commands(string command)
    {
        var cmd = new CountingCommand(command, isReadOnly: false);
        var d = Dispatcher(StringComparer.Ordinal, cmd);
        var result = d.Dispatch(
            new NwdCommandContext { ReadOnly = true },
            new NwdCommandEnvelope { Command = command });

        Assert.True(result.Ok);
        Assert.Equal(1, cmd.Runs);
    }

    [Theory]
    [InlineData("open_file")]
    [InlineData("import_model")]
    [InlineData("hide_items")]
    [InlineData("unhide_all")]
    [InlineData("save_viewpoint")]
    [InlineData("send_code")]
    [InlineData("run_baked_tool")]
    [InlineData("apply_bake")]
    public void Read_only_blocks_write_commands(string command)
    {
        var cmd = new CountingCommand(command, isReadOnly: false);
        var d = Dispatcher(StringComparer.Ordinal, cmd);
        var result = d.Dispatch(
            new NwdCommandContext
            {
                ReadOnly = true,
                EnableSendCode = true,
                EnableToolBaker = true,
                EnableAdaptiveBake = true,
                DocumentTarget = new DocumentTargetEnvelope()
            },
            new NwdCommandEnvelope { Command = command });

        Assert.False(result.Ok);
        Assert.Equal("READ_ONLY", result.Error!.Code);
        Assert.Equal(0, cmd.Runs);
    }

    [Theory]
    [InlineData("run_baked_tool")]
    [InlineData("RUN_BAKED_TOOL")]
    [InlineData(" run_baked_tool ")]
    public void ToolBaker_disabled_blocks_run_baked_tool(string wireCommand)
    {
        var cmd = new CountingCommand("run_baked_tool", isReadOnly: false);
        var d = Dispatcher(StringComparer.Ordinal, cmd);
        var result = d.Dispatch(
            new NwdCommandContext { EnableToolBaker = false },
            new NwdCommandEnvelope { Command = wireCommand });

        Assert.False(result.Ok);
        Assert.Equal("TOOLBAKER_DISABLED", result.Error!.Code);
        Assert.Equal(0, cmd.Runs);
    }

    [Theory]
    [InlineData("apply_bake", false, true)]
    [InlineData("apply_bake", true, false)]
    [InlineData("APPLY_BAKE", true, false)]
    [InlineData(" apply_bake ", true, false)]
    public void Adaptive_bake_or_toolbaker_disabled_blocks_apply_bake(string wireCommand, bool enableToolBaker, bool enableAdaptiveBake)
    {
        var cmd = new CountingCommand("apply_bake", isReadOnly: false);
        var d = Dispatcher(StringComparer.Ordinal, cmd);
        var result = d.Dispatch(
            new NwdCommandContext { EnableToolBaker = enableToolBaker, EnableAdaptiveBake = enableAdaptiveBake },
            new NwdCommandEnvelope { Command = wireCommand });

        Assert.False(result.Ok);
        Assert.Equal("ADAPTIVE_BAKE_DISABLED", result.Error!.Code);
        Assert.Equal(0, cmd.Runs);
    }

    [Fact]
    public async Task PluginClient_read_only_allows_transient_ui_and_blocks_writes_before_sending()
    {
        using var plugin = new FakePlugin(readOnly: true);

        await plugin.Client.SendAsync("goto_viewpoint", new JObject(), CancellationToken.None);
        await plugin.Client.SendAsync("clear_selection", new JObject(), CancellationToken.None);
        await plugin.Client.SendAsync("select_items_by_search", new JObject(), CancellationToken.None);
        Assert.Equal(3, plugin.Received.Count);
        Assert.All(plugin.Received, env => Assert.True(env.Runtime?.ReadOnly));

        plugin.Received.Clear();
        foreach (var blocked in new[] { "open_file", "hide_items", "send_code", "run_baked_tool", "apply_bake" })
        {
            var ex = await Assert.ThrowsAsync<NwdGatewayException>(() =>
                plugin.Client.SendAsync(blocked, new JObject(), CancellationToken.None));
            Assert.Equal("READ_ONLY", ex.Code);
        }
        Assert.Empty(plugin.Received);
    }

    [Fact]
    public async Task PluginClient_blocks_disabled_feature_commands_before_sending_and_stamps_runtime_envelope()
    {
        using var plugin = new FakePlugin();
        plugin.Config.EnableSendCode = false;
        plugin.Config.EnableToolBaker = false;
        plugin.Config.EnableAdaptiveBake = false;

        Assert.Equal("SEND_CODE_DISABLED",
            (await Assert.ThrowsAsync<NwdGatewayException>(() => plugin.Client.SendAsync("send_code", new JObject(), CancellationToken.None))).Code);
        Assert.Equal("TOOLBAKER_DISABLED",
            (await Assert.ThrowsAsync<NwdGatewayException>(() => plugin.Client.SendAsync("run_baked_tool", new JObject(), CancellationToken.None))).Code);
        Assert.Equal("TOOLBAKER_DISABLED",
            (await Assert.ThrowsAsync<NwdGatewayException>(() => plugin.Client.SendAsync("apply_bake", new JObject(), CancellationToken.None))).Code);
        Assert.Empty(plugin.Received);

        plugin.Config.EnableToolBaker = true;
        Assert.Equal("ADAPTIVE_BAKE_DISABLED",
            (await Assert.ThrowsAsync<NwdGatewayException>(() => plugin.Client.SendAsync("apply_bake", new JObject(), CancellationToken.None))).Code);
        Assert.Empty(plugin.Received);

        await plugin.Client.SendAsync("get_document_info", new JObject(), CancellationToken.None);
        var sent = plugin.Single();
        Assert.NotNull(sent.Runtime);
        Assert.False(sent.Runtime!.ReadOnly);
        Assert.False(sent.Runtime.EnableSendCode);
        Assert.True(sent.Runtime.EnableToolBaker);
        Assert.False(sent.Runtime.EnableAdaptiveBake);
    }
}
