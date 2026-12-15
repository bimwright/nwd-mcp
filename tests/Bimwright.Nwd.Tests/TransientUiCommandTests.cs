using Bimwright.Nwd.Server;
using Bimwright.Nwd.Server.Tools;
using Bimwright.Nwd.Shared.Infrastructure;
using Bimwright.Nwd.Tests.Helpers;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Tests;

/// <summary>
/// Q4 / D11 / FC-TST-01: nwd_goto_viewpoint, nwd_clear_selection and nwd_select_items_by_search change only transient
/// UI state, so the plug-in catalog classes them read-only, like their tools' ReadOnly annotation. Each consumer of the
/// flag is checked through the real server code.
/// </summary>
public sealed class TransientUiCommandTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static readonly (string Command, Func<FakePlugin, Task<string>> Call)[] Tools =
    {
        ("goto_viewpoint", p => new ViewWriteTools(p.Client).GotoViewpoint("3D View/{3D}", Ct)),
        ("clear_selection", p => new SelectionWriteTools(p.Client).ClearSelection(Ct)),
        ("select_items_by_search", p => new SelectionWriteTools(p.Client).SelectItemsBySearch("""[{"value":"Pipe"}]""", Ct)),
    };

    // FC-TST-01: the plug-in's read/write class of every command matches the ReadOnly annotation of its MCP tool.
    [Fact]
    public void Catalog_read_only_flag_matches_each_tools_ReadOnly_annotation()
    {
        var tools = ToolAnnotationTests.ToolsFor(new NwdMcpConfig { Toolsets = new() { "all" }, EnableSendCode = true })
            .ToDictionary(t => t.Name);
        var compared = new List<string>();
        foreach (var command in NwdCommandCatalog.All)
        {
            // send_code is unannotated (BW-PERM-001); apply_bake has no tool of its own.
            if (!tools.TryGetValue("nwd_" + command.Name, out var tool) || tool.Annotations?.ReadOnlyHint is not bool readOnly)
                continue;
            Assert.True(readOnly == command.IsReadOnly,
                $"{command.Name}: catalog IsReadOnly={command.IsReadOnly}, tool ReadOnly={readOnly}");
            compared.Add(command.Name);
        }
        Assert.Contains("goto_viewpoint", compared);
        Assert.Contains("clear_selection", compared);
        Assert.Contains("select_items_by_search", compared);
        Assert.Contains("hide_items", compared);
    }

    // Q4 / D11: PluginClient.GateWrite and the --read-only refusal. A read-only server with no confirmed document
    // still sends the transient UI tools, and the plug-in sees the read-only runtime.
    [Fact]
    public async Task Read_only_server_sends_transient_ui_tools_without_a_confirmed_document()
    {
        using var plugin = new FakePlugin(readOnly: true, confirmed: false);
        foreach (var (command, call) in Tools)
        {
            var response = JObject.Parse(await call(plugin));
            Assert.Equal(command, response.Value<string>("echo"));
        }
        Assert.Equal(Tools.Select(t => t.Command), plugin.Received.Select(e => e.Command));
        Assert.All(plugin.Received, env => Assert.True(env.Runtime?.ReadOnly));

        // A document write is still refused before it is sent.
        var refused = JObject.Parse(await new VisibilityWriteTools(plugin.Client).HideItems(new[] { "0:0:6" }, true, Ct));
        Assert.Equal("READ_ONLY", refused["error"]?.Value<string>("code"));
        Assert.Equal(3, plugin.Received.Count);
    }

    // Q4 / D11: ReportTracker. A transient UI tool neither carries _report nor is saved as a recorded write.
    [Fact]
    public async Task Transient_ui_tools_carry_no_report_reminder_and_record_no_write()
    {
        using var plugin = new FakePlugin();
        foreach (var (_, call) in Tools)
            Assert.Null(JObject.Parse(await call(plugin))["_report"]);
        Assert.Empty(plugin.Client.Reports.TakeCalls().Calls);
    }

    // Q4 / D11: NwdTaskStore. A task running a transient UI tool says it is read-only; a document write does not.
    [Theory]
    [InlineData("goto_viewpoint", true)]
    [InlineData("clear_selection", true)]
    [InlineData("select_items_by_search", true)]
    [InlineData("save_viewpoint", false)]
    public async Task Task_status_of_a_dispatched_command_says_read_only_for_transient_ui(string command, bool readOnly)
    {
        var store = new NwdTaskStore(pollIntervalMs: 25);
        var task = await store.CreateTaskAsync(Ct);
        Assert.True(store.TryMarkDispatched(task.TaskId, command, Ct));
        var status = (await store.GetTaskAsync(task.TaskId, Ct))!.StatusMessage;
        Assert.Equal(readOnly, status!.Contains("; read-only.", StringComparison.Ordinal));
    }
}
