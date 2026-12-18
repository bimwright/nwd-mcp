#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System.Collections.Generic;
using System.Linq;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

public sealed class GetClashResultsHandler : INwdCommand
{
    public string Name => "get_clash_results";
    public bool IsReadOnly => true;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);

        var testId = (string?)p["test_id"];
        var statuses = (p["statuses"] as JArray)?.Select(t => (string)t!).ToList();
        var maxItems = p["max_items"]?.Value<int>() ?? ClashArguments.DefaultMaxResults;
        var offset = p["offset"]?.Value<int>() ?? 0;
        var invalid = ClashArguments.ValidateResultsQuery(testId, statuses, maxItems, offset);
        if (invalid != null)
            return NwdCommandResult.Fail(System.Guid.Empty, "INVALID_ARGUMENT", invalid, meta);

        var data = ClashHelper.TestsData(doc);
        if (data is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NOT_FOUND", "this document has no Clash Detective data", meta);

        NW.Clash.ClashTest? test;
        try { test = ClashHelper.ResolveTest(data, testId!); }
        catch (System.InvalidOperationException ex)
        { return NwdCommandResult.Fail(System.Guid.Empty, "AMBIGUOUS_ID", ex.Message, meta); }
        if (test is null)
            return NwdCommandResult.Fail(System.Guid.Empty, "NOT_FOUND", "no clash test matches test_id; use an id from nwd_list_clash_tests", meta);

        var wanted = statuses is null || statuses.Count == 0
            ? null
            : new HashSet<string>(statuses.Select(s => ClashArguments.CanonicalStatus(s)!));
        var ids = new ModelItemIdMap(doc);
        var results = new JArray();
        int matched = 0;
        string? truncated = null;
        foreach (var entry in ClashHelper.Results(test))
        {
            var r = entry.Result;
            var status = ClashHelper.Status(r.Status);
            if (wanted != null && !wanted.Contains(status)) continue;
            matched++;
            if (matched <= offset) continue;
            if (results.Count >= maxItems) { truncated = "max_items"; continue; }
            if (ctx.PastDeadline) { truncated = "deadline"; break; }
            results.Add(new JObject
            {
                ["id"] = ClashHelper.ItemId(r),
                ["name"] = r.DisplayName,
                ["group"] = entry.Group?.DisplayName,
                ["status"] = status,
                ["distance"] = r.Distance,
                ["center"] = ClashHelper.Point(r.Center),
                ["item1_id"] = r.Item1 is null ? null : ids.IdOf(r.Item1),
                ["item1_name"] = r.Item1?.DisplayName,
                ["item2_id"] = r.Item2 is null ? null : ids.IdOf(r.Item2),
                ["item2_name"] = r.Item2?.DisplayName,
                ["assigned_to"] = ClashHelper.AssigneeText(r.AssignedTo),
                ["description"] = string.IsNullOrEmpty(r.Description) ? null : r.Description,
                ["created"] = ClashHelper.Time(r.CreatedTime),
                ["approved_by"] = ClashHelper.AssigneeText(r.ApprovedBy),
                ["comment_count"] = r.Comments?.Count ?? 0
            });
        }

        var result = new JObject
        {
            ["test_id"] = ClashHelper.ItemId(test),
            ["test_name"] = test.DisplayName,
            ["units"] = doc.Units.ToString(),
            ["matched_count"] = matched,
            ["offset"] = offset,
            ["returned"] = results.Count,
            ["results"] = results
        };
        if (truncated != null) result["truncated"] = truncated;
        return NwdCommandResult.Success(System.Guid.Empty, result, meta);
    }
}
#endif
