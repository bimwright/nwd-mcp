#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;
using NW = Autodesk.Navisworks.Api;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Adds a clash test between two selections; it does not run it. A side given as saved sets keeps the link to the sets,
/// as in Clash Detective, so the test follows them when they change.
/// </summary>
public sealed class CreateClashTestHandler : INwdCommand
{
    public string Name => "create_clash_test";
    public bool IsReadOnly => false;

    public NwdCommandResult Execute(NwdCommandContext ctx, JObject p)
    {
        var meta = new NwdResponseMeta { TargetId = ctx.TargetId, NavisworksYear = ctx.NavisworksYear };
        var doc = NW.Application.ActiveDocument;
        if (doc is null)
            return NwdCommandResult.Fail(Guid.Empty, "NO_DOCUMENT", "no active Navisworks document", meta);

        var name = (string?)p["name"];
        var a = (p["selection_a"] as JArray)?.Select(t => (string)t!).ToList();
        var b = (p["selection_b"] as JArray)?.Select(t => (string)t!).ToList();
        var type = (string?)p["type"];
        var toleranceMm = p["tolerance_mm"]?.Value<double?>();
        var invalid = ClashArguments.ValidateCreate(name, a, b, type, toleranceMm);
        if (invalid != null)
            return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", invalid, meta);

        var data = ClashHelper.TestsData(doc);
        if (data?.Value?.TestsRoot is null)
            return NwdCommandResult.Fail(Guid.Empty, "NOT_FOUND", "this document has no Clash Detective data", meta);
        name = name!.Trim();
        // The clash tools accept a test's name as its id, so a second test with the name would make both ambiguous.
        if (ClashHelper.AllTests(data).Any(t => string.Equals(t.Test.DisplayName, name, StringComparison.OrdinalIgnoreCase)))
            return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", $"a clash test named '{name}' already exists; choose another name.", meta);

        var tolerance = toleranceMm ?? ClashArguments.DefaultToleranceMm;
        var test = new ClashTest
        {
            DisplayName = name,
            TestType = (ClashTestType)Enum.Parse(typeof(ClashTestType), ClashArguments.CanonicalType(type)!, ignoreCase: true),
            Tolerance = tolerance * UnitConversion.ScaleFactor(Units.Millimeters, doc.Units)
        };
        int countA, countB;
        try
        {
            countA = Fill(doc, test.SelectionA, a!, "selectionA");
            countB = Fill(doc, test.SelectionB, b!, "selectionB");
        }
        catch (InvalidOperationException ex)
        { return NwdCommandResult.Fail(Guid.Empty, "INVALID_ARGUMENT", ex.Message, meta); }

        data.TestsAddCopy(data.Value.TestsRoot, test);
        var added = ClashHelper.AllTests(data).Single(t => string.Equals(t.Test.DisplayName, name, StringComparison.OrdinalIgnoreCase)).Test;
        return NwdCommandResult.Success(Guid.Empty, new JObject
        {
            ["test_id"] = ClashHelper.ItemId(added),
            ["test_name"] = added.DisplayName,
            ["type"] = added.TestType.ToString().ToLowerInvariant(),
            ["status"] = added.Status.ToString().ToLowerInvariant(),
            ["tolerance_mm"] = tolerance,
            ["tolerance"] = added.Tolerance,
            ["units"] = doc.Units.ToString(),
            ["selection_a_items"] = countA,
            ["selection_b_items"] = countB
        }, meta);
    }

    /// <summary>Puts the sets or items on one side and returns how many items that is now; an empty side is refused.</summary>
    private static int Fill(Document doc, ClashSelection side, List<string> entries, string label)
    {
        if (ModelItemId.TryParse(entries[0], out _))
        {
            var (items, notFound) = ItemIdResolution.Resolve(new JArray(entries), id => ModelItemHelper.ResolveModelItemId(id, doc));
            if (notFound.Count > 0)
                throw new InvalidOperationException($"{label}: no model item has the id " + string.Join(", ", notFound.Select(t => (string)t!)) + ".");
            side.Selection.CopyFrom(items);
        }
        else
        {
            var sources = new SelectionSourceCollection();
            foreach (var entry in entries)
                sources.Add(doc.SelectionSets.CreateSelectionSource(GetSelectionSetItemsHandler.ResolveSet(doc, entry)));
            side.Selection.CopyFrom(sources);
        }
        side.PrimitiveTypes = PrimitiveTypes.Triangles;

        var count = side.Selection.GetSelectedItems(doc).Count;
        if (count == 0)
            throw new InvalidOperationException($"{label} has no items now, so the test could never find a clash; check the sets.");
        return count;
    }
}
#endif
