using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Server;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class SetsTools
{
    private readonly PluginClient _client;
    private readonly ServerState _state;

    public SetsTools(PluginClient client, ServerState state)
    {
        _client = client;
        _state = state;
    }

    [McpServerTool(Name = "nwd_list_sets", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("List selection sets and search sets, including those in folders.")]
    public Task<string> ListSets(CancellationToken ct) => Call("list_sets", new JObject(), ct);

    [McpServerTool(Name = "nwd_get_selection_set_items", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Get items belonging to a selection or search set.")]
    public Task<string> GetSelectionSetItems(string setId, CancellationToken ct)
        => Call("get_selection_set_items", new JObject { ["set_id"] = setId }, ct);

    [McpServerTool(Name = "nwd_execute_search_set", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("Resolve a saved selection set or search set (id or path from nwd_list_sets) and return its item ids; a search set runs its search now. select=true also selects them. Selecting changes only the transient selection, not the model, so it also works in read-only mode, like nwd_select_items_by_search.")]
    public Task<string> ExecuteSearchSet(string setId, bool select = false, CancellationToken ct = default)
        => Call("execute_search_set", new JObject { ["set_id"] = setId, ["select"] = select }, ct);

    private async Task<string> Call(string command, JObject p, CancellationToken ct)
    {
        try
        {
            var data = await _client.SendAsync(command, p, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = ex.Code, message = ex.Message } }, Formatting.None);
        }
    }
}
