#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System;
using System.Collections.Generic;
using System.Linq;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Edits clash results of one test: status, assignee, description, and a new comment. Each id is resolved to a guid
/// first and the result is read again by guid before every edit, because an edit can replace the result object.
/// </summary>
public sealed class UpdateClashResultsHandler : INwdCommand
{
    public string Name => "update_clash_results";
    public bool IsReadOnly => false;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);

        var testId = (string?)p["test_id"];
        var resultIds = (p["result_ids"] as JArray)?.Select(t => (string)t!).ToList();
        var status = (string?)p["status"];
        var assignedTo = (string?)p["assigned_to"];
        var description = (string?)p["description"];
        var comment = (string?)p["comment"];
        var invalid = ClashArguments.ValidateUpdate(testId, resultIds, status, assignedTo, description, comment);
        if (invalid != null)
            return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", invalid, meta);

        var data = ClashHelper.TestsData(doc);
        if (data is null)
            return NwdCommandResult.Fail(Guid.Empty, "NOT_FOUND", "this document has no Clash Detective data", meta);

        ClashTest? test;
        try { test = ClashHelper.ResolveTest(data, testId!); }
        catch (InvalidOperationException ex)
        { return NwdCommandResult.Fail(Guid.Empty, "AMBIGUOUS_ID", ex.Message, meta); }
        if (test is null)
            return NwdCommandResult.Fail(Guid.Empty, "NOT_FOUND", "no clash test matches test_id; use an id from nwd_list_clash_tests", meta);

        // Resolve every id before the first edit: all-or-nothing on unknown or ambiguous ids.
        var entries = ClashHelper.Results(test).ToList();
        var guids = new List<Guid>();
        var notFound = new JArray();
        var ambiguous = new JArray();
        foreach (var id in resultIds!.Distinct(StringComparer.Ordinal))
        {
            List<ClashResult> hits;
            if (id.StartsWith("id:", StringComparison.Ordinal) && Guid.TryParse(id.Substring(3), out var g))
                hits = entries.Where(e => e.Result.Guid == g).Select(e => e.Result).ToList();
            else
                hits = entries.Where(e => string.Equals(e.Result.DisplayName, id, StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Result).ToList();
            if (hits.Count == 0) notFound.Add(id);
            else if (hits.Count > 1 || hits[0].Guid == Guid.Empty) ambiguous.Add(id);
            else if (!guids.Contains(hits[0].Guid)) guids.Add(hits[0].Guid);
        }
        if (notFound.Count > 0 || ambiguous.Count > 0)
        {
            var details = new JObject();
            if (notFound.Count > 0) details["not_found"] = notFound;
            if (ambiguous.Count > 0) details["ambiguous"] = ambiguous;
            return NwdCommandResult.Fail(Guid.Empty, notFound.Count > 0 ? "NOT_FOUND" : "AMBIGUOUS_ID",
                "Nothing was changed: some result ids match no result, or more than one, in this test; use the id: values from nwd_get_clash_results. " +
                details.ToString(Newtonsoft.Json.Formatting.None), meta);
        }

        var canonicalStatus = status is null ? null : ClashArguments.CanonicalStatus(status);
        var updated = new JArray();
        foreach (var guid in guids)
        {
            if (canonicalStatus != null)
                ClashHelper.EditStatus(data, Fresh(data, guid), ClashHelper.ParseStatus(canonicalStatus));
            if (assignedTo != null)
                ClashHelper.EditAssignedTo(data, Fresh(data, guid), assignedTo.Trim());
            if (description != null)
                data.TestsEditResultDescription(Fresh(data, guid), description);
            if (comment != null)
                ClashHelper.AddComment(data, Fresh(data, guid), comment.Trim());

            var r = Fresh(data, guid);
            updated.Add(new JObject
            {
                ["id"] = ClashHelper.ItemId(r),
                ["name"] = r.DisplayName,
                ["status"] = ClashHelper.Status(r.Status),
                ["assigned_to"] = ClashHelper.AssigneeText(r.AssignedTo),
                ["description"] = string.IsNullOrEmpty(r.Description) ? null : r.Description,
                ["comment_count"] = r.Comments?.Count ?? 0
            });
        }

        return NwdCommandResult.Success(Guid.Empty, new JObject
        {
            ["test_id"] = ClashHelper.ItemId(test),
            ["updated_count"] = updated.Count,
            ["results"] = updated
        }, meta);
    }

    private static ClashResult Fresh(DocumentClashTests data, Guid guid)
        => data.ResolveGuid(guid) as ClashResult
           ?? throw new InvalidOperationException("clash result " + guid.ToString("D") + " disappeared during the update");
}
#endif
