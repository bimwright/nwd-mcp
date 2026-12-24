using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Handlers;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class ClashTools
{
    private readonly PluginClient _client;
    public ClashTools(PluginClient client) => _client = client;

    [McpServerTool(Name = "nwd_list_clash_tests", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("List Clash Detective tests in the open document, including those in folders: id, name, folder, type (hard, hardconservative, clearance, duplicate, custom), status (new, old, partial, complete), tolerance in the document units, last_run (UTC), result_count and counts per result status (new, active, reviewed, approved, resolved). Read-only: it does not run any test.")]
    public Task<string> ListClashTests(CancellationToken ct) => Call("list_clash_tests", new JObject(), ct);

    [McpServerTool(Name = "nwd_get_clash_results", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false), Description("List the results of one clash test (testId: id from nwd_list_clash_tests, or its name). Groups are flattened; group names the result's group. statuses filters by result status (new, active, reviewed, approved, resolved). Each result has id, name, status, distance and center in the document units, item1 and item2, assigned_to, description and comment_count. An item is the whole object: id (for nwd_get_item_properties and nwd_hide_items), name, type, Revit element_id, layer (the level in a Revit model) and file; look an element_id up in that file, which can be a link. maxItems (1-1000, default 100) and offset page through matched_count results; truncated says the page was cut (max_items or deadline).")]
    public Task<string> GetClashResults(string testId, string[]? statuses = null, int maxItems = ClashArguments.DefaultMaxResults,
        int offset = 0, CancellationToken ct = default)
    {
        var invalid = ClashArguments.ValidateResultsQuery(testId, statuses, maxItems, offset);
        if (invalid != null) return Task.FromResult(InvalidArgument(invalid));
        var p = new JObject { ["test_id"] = testId, ["max_items"] = maxItems, ["offset"] = offset };
        if (statuses is { Length: > 0 }) p["statuses"] = new JArray(statuses);
        return Call("get_clash_results", p, ct);
    }

    private async Task<string> Call(string command, JObject p, CancellationToken ct, int? timeoutMs = null)
    {
        try
        {
            var data = timeoutMs is int t
                ? await _client.SendAsync(command, p, t, ct)
                : await _client.SendAsync(command, p, ct);
            return JsonConvert.SerializeObject(data, Formatting.None);
        }
        catch (NwdGatewayException ex)
        {
            return JsonConvert.SerializeObject(new { ok = false, error = new { code = ex.Code, message = ex.Message } }, Formatting.None);
        }
    }

    private static string InvalidArgument(string message)
        => JsonConvert.SerializeObject(new { ok = false, error = new { code = "INVALID_ARGUMENT", message } }, Formatting.None);
}
