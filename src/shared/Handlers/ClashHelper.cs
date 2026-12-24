#if NAVIS2022 || NAVIS2023 || NAVIS2024 || NAVIS2025 || NAVIS2026 || NAVIS2027
using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Clash;
using Bimwright.Nwd.Shared.Infrastructure;
using Newtonsoft.Json.Linq;

namespace Bimwright.Nwd.Shared.Handlers;

/// <summary>
/// Clash Detective access shared by the clash handlers. The tests are read through TestsData.Value.TestsRoot, the
/// one path every year 2022-2027 has (2027 dropped DocumentClashTests.Tests). Assignees are strings up to 2025 and
/// <c>Assignee</c> objects from 2026.
/// </summary>
internal static class ClashHelper
{
    /// <summary>One clash result as the tools list it: the result, and the group it sits in (null at test level).</summary>
    internal readonly struct ResultEntry
    {
        public ResultEntry(ClashResult result, ClashResultGroup? group) { Result = result; Group = group; }
        public ClashResult Result { get; }
        public ClashResultGroup? Group { get; }
    }

    public static DocumentClashTests? TestsData(Document doc) => doc.GetClash()?.TestsData;

    public static IEnumerable<SavedItem> RootItems(DocumentClashTests data)
        => data.Value?.TestsRoot?.Children ?? Enumerable.Empty<SavedItem>();

    /// <summary>Each test with its escaped folder path (folders are walked, tests are not descended into).</summary>
    public static IEnumerable<(ClashTest Test, string Folder)> AllTests(DocumentClashTests data)
    {
        var stack = new Stack<(IEnumerable<SavedItem> Items, string Folder)>();
        stack.Push((RootItems(data), ""));
        while (stack.Count > 0)
        {
            var (items, folder) = stack.Pop();
            foreach (var item in items)
            {
                if (item is ClashTest test) yield return (test, folder);
                else if (item is GroupItem g) stack.Push((g.Children, folder + "/" + SavedItemResolver.Escape(g.DisplayName)));
            }
        }
    }

    /// <summary>The test named by id:, path: or display name; throws InvalidOperationException when ambiguous.</summary>
    public static ClashTest? ResolveTest(DocumentClashTests data, string query)
        => SavedItemResolver.Resolve<SavedItem>(RootItems(data), query, i => i.DisplayName,
            i => i is GroupItem g && !(i is ClashTest) ? g.Children : Enumerable.Empty<SavedItem>(),
            i => i.Guid) as ClashTest;

    /// <summary>Every result of a test, groups flattened, in Navisworks order.</summary>
    public static IEnumerable<ResultEntry> Results(ClashTest test)
    {
        foreach (var child in test.Children)
        {
            if (child is ClashResult r) yield return new ResultEntry(r, null);
            else if (child is ClashResultGroup g)
                foreach (var gc in g.Children)
                    if (gc is ClashResult gr) yield return new ResultEntry(gr, g);
        }
    }

    public static string Status(ClashResultStatus status) => status.ToString().ToLowerInvariant();

    public static ClashResultStatus ParseStatus(string canonical)
        => (ClashResultStatus)Enum.Parse(typeof(ClashResultStatus), canonical, ignoreCase: true);

    public static JObject StatusCounts(ClashTest test)
    {
        var counts = new JObject();
        foreach (var s in ClashArguments.ResultStatuses) counts[s] = 0;
        foreach (var e in Results(test)) counts[Status(e.Result.Status)] = (int)counts[Status(e.Result.Status)]! + 1;
        return counts;
    }

    public static string ItemId(SavedItem item) => SavedItemResolver.Id(item.Guid, "/" + SavedItemResolver.Escape(item.DisplayName));

#if NAVIS2026 || NAVIS2027
    public static string? AssigneeText(Assignee? a) => a is null || !a.Assigned ? null : a.DisplayName;
#else
    public static string? AssigneeText(string? a) => string.IsNullOrEmpty(a) ? null : a;
#endif

    public static void EditStatus(DocumentClashTests data, ClashResult result, ClashResultStatus status)
    {
#if NAVIS2026 || NAVIS2027
        data.TestsEditResultStatus(result, status, new Assignee(Environment.UserName));
#else
        data.TestsEditResultStatus(result, status);
#endif
    }

    /// <summary>Sets the assignee; an empty name clears it.</summary>
    public static void EditAssignedTo(DocumentClashTests data, ClashResult result, string name)
    {
#if NAVIS2026 || NAVIS2027
        data.TestsEditResultAssignedTo(result, name.Length == 0 ? new Assignee() : new Assignee(name));
#else
        data.TestsEditResultAssignedTo(result, name);
#endif
    }

    public static void AddComment(DocumentClashTests data, ClashResult result, string body)
    {
        var comments = result.Comments != null ? new CommentCollection(result.Comments) : new CommentCollection();
#if NAVIS2027
        comments.Add(new Comment(body, CommentStatus.New, new Assignee(Environment.UserName)));
#else
        comments.Add(new Comment(body, CommentStatus.New, Environment.UserName));
#endif
        data.TestsEditResultComments(result, comments);
    }

    /// <summary>
    /// The object a clash item belongs to (the pipe, not its solid): id, name, type, Revit element id, layer (the level in
    /// a Revit model) and file. An element id is only unique in its own file, so an element of a Revit link names the link.
    /// </summary>
    public static JObject? Item(ModelItem? item, ModelItemIdMap ids)
    {
        if (item is null) return null;
        var obj = item.FindFirstObjectAncestor() ?? item;
        var link = obj.Ancestors.FirstOrDefault(a => a.ClassName == "LcRevitLink");
        return new JObject
        {
            ["id"] = ids.IdOf(obj),
            ["name"] = obj.DisplayName,
            ["type"] = obj.ClassDisplayName,
            ["element_id"] = ClashItemText.ElementId(Property(obj, "LcRevitData_Element", "LcRevitPropertyElementId")),
            ["layer"] = Property(obj, "LcOaNode", "LcOaNodeLayer"),
            ["file"] = ClashItemText.LinkFile(link?.DisplayName) ?? Property(obj, "LcOaNode", "LcOaNodeSourceFile")
        };
    }

    // Internal names, so the answer is the same in every Navisworks language.
    private static string? Property(ModelItem item, string category, string property)
    {
        var value = item.PropertyCategories.FindPropertyByName(category, property)?.Value;
        return value is null ? null : value.IsDisplayString ? value.ToDisplayString() : value.ToString();
    }

    public static JObject? Point(Point3D? p)
        => p is null ? null : new JObject { ["x"] = p.X, ["y"] = p.Y, ["z"] = p.Z };

    public static string? Time(DateTime? t) => t?.ToUniversalTime().ToString("o");
}
#endif
