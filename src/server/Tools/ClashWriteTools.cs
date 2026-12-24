using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Bimwright.Nwd.Shared.Handlers;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Server.Tools;

[McpServerToolType]
public sealed class ClashWriteTools
{
    private readonly PluginClient _client;
    public ClashWriteTools(PluginClient client) => _client = client;

    [McpServerTool(Name = "nwd_create_clash_test", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false), Description("Add a clash test between two sides and return its test_id; it is not run, call nwd_run_clash_test next. selectionA and selectionB each list saved sets (id, path or name from nwd_list_sets; the test then follows the sets when they change) or model item ids (from nwd_get_model_tree or nwd_find_items; a file or folder id takes everything in it), not both kinds on one side. type: hard (default, surfaces that cross), hardconservative (reports more, some of them false), clearance (closer than toleranceMm) or duplicate (same shape in the same place). toleranceMm is in millimetres for any model units: the smallest overlap to report for hard (default 1), the gap to keep for clearance (required). Refused when the name is taken or a side has no items. Changes the open document (not the file on disk until it is saved).")]
    public Task<string> CreateClashTest(string name, string[] selectionA, string[] selectionB, string? type = null,
        double? toleranceMm = null, CancellationToken ct = default)
    {
        var invalid = ClashArguments.ValidateCreate(name, selectionA, selectionB, type, toleranceMm);
        if (invalid != null) return Task.FromResult(InvalidArgument(invalid));
        var p = new JObject { ["name"] = name, ["selection_a"] = new JArray(selectionA), ["selection_b"] = new JArray(selectionB) };
        if (type != null) p["type"] = type;
        if (toleranceMm != null) p["tolerance_mm"] = toleranceMm;
        return Call("create_clash_test", p, ct);
    }

    [McpServerTool(Name = "nwd_run_clash_test", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Run one existing clash test (testId: id from nwd_list_clash_tests, or its name) and return its status, last_run, elapsed_ms and result counts before and after. Navisworks updates the test's results in place: a clash found again keeps its assignee, comments and an active, reviewed or approved status, while new turns active and resolved turns new; a clash no longer found turns resolved, or is removed when the test's settings were changed since its last run. Changes the open document (not the file on disk until it is saved). A large test can take minutes; Navisworks is busy while it runs (timeout 300 s).")]
    public Task<string> RunClashTest(string testId, CancellationToken ct)
        => string.IsNullOrWhiteSpace(testId)
            ? Task.FromResult(InvalidArgument("testId must not be blank."))
            : Call("run_clash_test", new JObject { ["test_id"] = testId }, ct, PluginClient.FileOperationTimeoutMs);

    [McpServerTool(Name = "nwd_update_clash_results", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false), Description("Edit results of one clash test: resultIds (up to 500, id: values or names from nwd_get_clash_results) get the given status (new, active, reviewed, approved, resolved), assignedTo (empty string clears it) and/or a new comment (added, author is the Windows user). The description cannot be edited: Navisworks uses it to recognize the clash on the next run, so put notes in a comment. Give at least one field. All ids are checked first: if any matches no result or more than one, nothing changes. Overwrites the previous status and assignee; changes the open document, not the file on disk until it is saved.")]
    public Task<string> UpdateClashResults(string testId, string[] resultIds, string? status = null, string? assignedTo = null,
        string? comment = null, CancellationToken ct = default)
    {
        var invalid = ClashArguments.ValidateUpdate(testId, resultIds, status, assignedTo, comment);
        if (invalid != null) return Task.FromResult(InvalidArgument(invalid));
        var p = new JObject { ["test_id"] = testId, ["result_ids"] = new JArray(resultIds) };
        if (status != null) p["status"] = status;
        if (assignedTo != null) p["assigned_to"] = assignedTo;
        if (comment != null) p["comment"] = comment;
        return Call("update_clash_results", p, ct);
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
