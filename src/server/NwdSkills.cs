using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Bimwright.Nwd.Server;

#pragma warning disable MCPEXP005
/// <summary>
/// Bundled MCP Skills (SEP-2640; BW-MCP-UPGRADE-001 SKILL-ROLES, SKILL-BUNDLED, SKILL-FALLBACK, SKILL-PROMPT-LOG).
/// nwd-mcp has no MCP prompts, so these procedures are their only source (SKILL-ROLES). Each SKILL.md is generated
/// from the tools that register for the gateway's configuration (--toolsets, --read-only, send_code): a step names
/// only registered tools, and a skill whose tools are all missing is not served. Safety rules, target binding and
/// error handling stay in <see cref="ServerInstructions"/>, so clients without Skills still get them (SKILL-FALLBACK).
/// </summary>
internal static class NwdSkills
{
    internal sealed record Definition(
        string Name,
        string Description,
        Func<RegisteredTools, bool> IsOffered,
        Func<RegisteredTools, IEnumerable<string?>> Steps)
    {
        internal string Uri => "skill://" + Name + "/" + SkillsProtocol.SkillFileName;
    }

    /// <summary>The tool names one gateway configuration registers.</summary>
    internal sealed class RegisteredTools
    {
        private readonly HashSet<string> _names;

        internal RegisteredTools(IEnumerable<string> names) => _names = new HashSet<string>(names, StringComparer.Ordinal);

        internal static RegisteredTools For(NwdMcpConfig config)
            => new(Program.ResolveToolMethodsForRegistration(config)
                .Select(m => m.GetCustomAttribute<McpServerToolAttribute>()!.Name!));

        internal bool Has(string name) => _names.Contains(name);

        internal bool Any(params string[] names) => names.Any(Has);

        /// <summary>The step text when every tool it names is registered, otherwise null (the step is left out).</summary>
        internal string? Step(string text, params string[] tools) => tools.All(Has) ? text : null;

        /// <summary>The registered tools among <paramref name="tools"/> as "a", "a or b", "a, b or c"; null when none.</summary>
        internal string? Either(params string[] tools) => Either(tools.Select(tool => (tool, tool)).ToArray());

        /// <summary>The text of the entries whose tool is registered, joined like <see cref="Either(string[])"/>.</summary>
        internal string? Either(params (string Tool, string Text)[] items)
        {
            var present = items.Where(i => Has(i.Tool)).Select(i => i.Text).ToArray();
            return present.Length switch
            {
                0 => null,
                1 => present[0],
                _ => string.Join(", ", present.Take(present.Length - 1)) + " or " + present[^1],
            };
        }
    }

    // Write tools that change the open document (nwd_switch_target and the local ToolBaker store do not).
    private static readonly string[] DocumentWriteTools =
    {
        "nwd_open_file", "nwd_import_model", "nwd_save_viewpoint", "nwd_hide_items", "nwd_unhide_all",
        "nwd_create_clash_test", "nwd_run_clash_test", "nwd_update_clash_results", "nwd_run_baked_tool", "nwd_send_code",
    };

    internal static readonly IReadOnlyList<Definition> All = new[]
    {
        new Definition("nwd-getting-started",
            "Read-only orientation for the connected Navisworks Manage: target, versions, open document, loaded models and units. Safe first step before other Navisworks work.",
            t => t.Any("nwd_health_check", "nwd_get_document_info"),
            GettingStartedSteps),
        new Definition("nwd-find-and-inspect",
            "Find Navisworks model items by name, property search or saved set and read their properties, keeping results bounded on large models.",
            t => t.Any("nwd_find_items", "nwd_find_items_by_name", "nwd_get_model_tree", "nwd_list_sets",
                "nwd_get_item_properties", "nwd_batch_get_properties"),
            FindAndInspectSteps),
        new Definition("nwd-review",
            "Coordination review in Navisworks: read clash test results, move through saved viewpoints, select the items under review, isolate them where this gateway allows, and summarize findings per view.",
            t => t.Any("nwd_list_viewpoints", "nwd_goto_viewpoint", "nwd_get_current_selection", "nwd_select_items_by_search",
                "nwd_hide_items", "nwd_list_clash_tests", "nwd_get_clash_results"),
            ReviewSteps),
        new Definition("nwd-change",
            "Change the open Navisworks document safely: confirm the file, survey, agree the smallest change, make it, read it back and report.",
            t => t.Has("nwd_switch_target") && t.Any(DocumentWriteTools),
            ChangeSteps),
    };

    private static IEnumerable<string?> GettingStartedSteps(RegisteredTools t)
    {
        yield return t.Step("Call nwd_list_available_targets. If several Navisworks instances run, ask the user which one to use; pid and window_title tell them apart.",
            "nwd_list_available_targets");
        yield return t.Has("nwd_switch_target")
            ? "Pin it with nwd_switch_target(targetId=\"pid:<n>\"); reading needs no verify=true."
            : t.Step("Call nwd_get_current_target to see which instance and document this gateway is bound to.", "nwd_get_current_target");
        yield return t.Step("Unless this session already did, call nwd_health_check(check_updates=true); report host_connected, the server and plug-in versions, and update.notification when there is one.",
            "nwd_health_check");
        yield return t.Step("Call nwd_get_document_info for the title, path, units and number of models.", "nwd_get_document_info");
        yield return t.Step("Call nwd_get_model_statistics for the item, model and selection counts.", "nwd_get_model_statistics");
        yield return t.Step("Call nwd_get_model_tree(maxDepth=0) to name the loaded models without reading the whole tree.", "nwd_get_model_tree");
        yield return "Summarize what is open and what the user should know before working. Do not open, change or save anything.";
    }

    private static IEnumerable<string?> FindAndInspectSteps(RegisteredTools t)
    {
        yield return t.Step("Start with nwd_list_sets: a saved selection or search set may already hold the items the user means.", "nwd_list_sets");
        yield return t.Step("Resolve a set with nwd_execute_search_set(setId) to get its item ids; a search set runs its search again now.",
            "nwd_execute_search_set");
        yield return t.Step("Find items by display name at any depth with nwd_find_items_by_name(name); exact=true matches the whole name.",
            "nwd_find_items_by_name");
        yield return t.Step("Match a property with nwd_find_items(filtersJson), for example [{\"category\":\"Item\",\"property\":\"Type\",\"operator\":\"contains\",\"value\":\"Pipe\"}]. It returns the top-most matches, not their children.",
            "nwd_find_items");
        yield return t.Step("Browse the structure with nwd_get_model_tree(maxDepth, maxItems) and go deeper only where needed.", "nwd_get_model_tree");
        yield return t.Step("Read one item with nwd_get_item_properties(itemId).", "nwd_get_item_properties");
        yield return t.Step("Read many items with nwd_batch_get_properties(itemIds); ids that match no item come back in not_found. For hundreds of items pass output=file and work from the file it names.",
            "nwd_batch_get_properties");
        yield return "A result with truncated set (max_items or deadline) is incomplete: narrow the search or raise maxItems before drawing conclusions.";
        yield return "Answer with item ids, names and the values asked for, and list items that lack a property separately.";
    }

    private static IEnumerable<string?> ReviewSteps(RegisteredTools t)
    {
        yield return t.Step("For a clash review, list the tests with nwd_list_clash_tests; status old means the model or the test changed since the last run.",
            "nwd_list_clash_tests");
        yield return t.Step("Page through one test with nwd_get_clash_results(testId, statuses, maxItems, offset) and count distinct item pairs: one pair can give several results.",
            "nwd_get_clash_results");
        yield return t.Step("List saved viewpoints and folders with nwd_list_viewpoints.", "nwd_list_viewpoints");
        yield return t.Step("Read the active camera with nwd_get_current_viewpoint so you can say where the review started.", "nwd_get_current_viewpoint");
        yield return t.Step("Go to each viewpoint under review with nwd_goto_viewpoint(viewpointId); it moves the camera only.", "nwd_goto_viewpoint");
        yield return t.Step("Read what the user has selected with nwd_get_current_selection.", "nwd_get_current_selection");
        yield return t.Step("Select the items under review with nwd_select_items_by_search(filtersJson); selecting does not change the model.",
            "nwd_select_items_by_search");
        yield return t.Step("To select a saved set, call nwd_execute_search_set(setId, select=true).", "nwd_execute_search_set");
        yield return t.Step("Clear the selection with nwd_clear_selection when the review moves on.", "nwd_clear_selection");
        yield return t.Step("To isolate items, hide what is in the way with nwd_hide_items(itemIds) and keep those ids; show them again with nwd_hide_items(itemIds, hide=false).",
            "nwd_hide_items");
        yield return t.Step("Prefer showing the ids you hid over nwd_unhide_all, which also shows items the user had hidden.",
            "nwd_hide_items", "nwd_unhide_all");
        yield return t.Step("Save a review position with nwd_save_viewpoint(name) only when the user asks; it adds a viewpoint to the document.",
            "nwd_save_viewpoint");
        yield return "For each viewpoint, summarize which items you looked at, what the issue is and what the user should check.";
    }

    private static IEnumerable<string?> ChangeSteps(RegisteredTools t)
    {
        yield return "Confirm the file: call nwd_switch_target(targetId=\"pid:<n>\", verify=true) and check with the user that confirmed_document_title is the file to change.";
        if (t.Either("nwd_get_document_info", "nwd_find_items_by_name", "nwd_batch_get_properties", "nwd_list_viewpoints") is { } survey)
            yield return "Survey before writing: read the file, items or viewpoints involved with " + survey + ".";
        yield return "Propose the smallest change (file, item ids or viewpoint names, the state before and after) and wait for the user's agreement.";
        if (t.Either(
                ("nwd_hide_items", "nwd_hide_items for visibility"),
                ("nwd_unhide_all", "nwd_unhide_all to show everything"),
                ("nwd_save_viewpoint", "nwd_save_viewpoint for viewpoints"),
                ("nwd_update_clash_results", "nwd_update_clash_results for clash status, assignee and comments"),
                ("nwd_create_clash_test", "nwd_create_clash_test to add a clash test between two sets or parts of the model"),
                ("nwd_run_clash_test", "nwd_run_clash_test to run a clash test again"),
                ("nwd_import_model", "nwd_import_model to append or merge a model"),
                ("nwd_open_file", "nwd_open_file to open another file"),
                ("nwd_run_baked_tool", "nwd_run_baked_tool for a baked workflow")) is { } tools)
            yield return "Make the change with the dedicated tool: " + tools + ".";
        yield return t.Step("Before nwd_run_baked_tool, read what the tool does in nwd_list_baked_tools.", "nwd_run_baked_tool", "nwd_list_baked_tools");
        yield return t.Step("Use nwd_send_code only when no tool covers the change.", "nwd_send_code");
        if (t.Either("nwd_get_document_info", "nwd_batch_get_properties", "nwd_list_viewpoints", "nwd_get_clash_results") is { } readBack)
            yield return "Read the result back with " + readBack + " and compare it with the proposal.";
        yield return t.Step("Finish with nwd_report_task_result: the outcome, a one-line summary, and a body that lists what changed and what to check.",
            "nwd_report_task_result");
        yield return "This gateway has no save tool: the change stays in the open document until the user saves it in Navisworks. Tell the user.";
    }

    internal static IReadOnlyList<Definition> Offered(RegisteredTools tools) => All.Where(d => d.IsOffered(tools)).ToArray();

    internal static string RenderBody(Definition def, RegisteredTools tools)
        => string.Join("\n", def.Steps(tools).Where(s => s is not null).Select((s, i) => (i + 1) + ". " + s));

    internal static string BuildMarkdown(Definition def, RegisteredTools tools)
    {
        var description = def.Description.Replace("\\", "\\\\").Replace("\"", "\\\"");
        return "---\nname: " + def.Name + "\ndescription: \"" + description + "\"\n---\n\n" + RenderBody(def, tools) + "\n";
    }

    internal static McpServerSkillPackage[] CreatePackages(RegisteredTools tools)
        => Offered(tools)
            .Select(def => McpServerSkillPackage.Create(
                new[] { McpServerSkillFile.FromText(SkillsProtocol.SkillFileName, BuildMarkdown(def, tools)) },
                new McpServerSkillPackageCreateOptions { Uri = def.Uri }))
            .ToArray();

    internal static bool TryFindByUri(string? uri, [NotNullWhen(true)] out Definition? definition)
    {
        definition = string.IsNullOrWhiteSpace(uri)
            ? null
            : All.FirstOrDefault(d => string.Equals(d.Uri, uri.Trim(), StringComparison.OrdinalIgnoreCase));
        return definition is not null;
    }

    /// <summary>
    /// Serves the skills for <paramref name="config"/> and logs skills/list, skills/get and skill reads
    /// (SKILL-PROMPT-LOG). A configuration that offers no bundled skill registers nothing, so Skills is not advertised.
    /// User-saved skills (Q9 9.3, <see cref="UserSkillStore"/>) are served after the bundled ones in skills/list,
    /// skills/get, resources/list and resources/read, read from disk on every request, so a save or delete shows at once.
    /// </summary>
    internal static IMcpServerBuilder Register(IMcpServerBuilder mcp, NwdMcpConfig config)
    {
        var packages = CreatePackages(RegisteredTools.For(config));
        if (packages.Length == 0)
            return mcp;

        var log = config.EnableCallLog;
        var userSkills = new UserSkillStore(config.SkillDirectory);
        mcp.WithSkillPackages(packages);
        mcp.WithSkills(options =>
        {
            options.ListSkillsHandler = (request, ct) => ValueTask.FromResult(new ListSkillsResult
            {
                Skills = userSkills.ListAll().Select(record => UserSkillStore.BuildPackage(record).Skill.ProtocolSkill!).ToList()
            });
            options.GetSkillHandler = (request, ct) => userSkills.TryFindByUri(request.Params?.Uri, out var record)
                ? ValueTask.FromResult(new GetSkillResult { Skill = UserSkillStore.BuildPackage(record).Skill.ProtocolSkill! })
                : throw new McpProtocolException($"Skill not found: {request.Params?.Uri}", McpErrorCode.ResourceNotFound);
            options.ListSkillsFilters.Add(next => async (request, ct) =>
            {
                var clock = Stopwatch.StartNew();
                var count = -1;
                try
                {
                    var result = await next(request, ct);
                    // Bundled skills first, in their defined order, then user skills by URI.
                    if (result?.Skills is { Count: > 1 } skills)
                    {
                        var ordered = skills.OrderBy(s => Order(s.Uri)).ThenBy(s => s.Uri, StringComparer.Ordinal).ToList();
                        skills.Clear();
                        foreach (var skill in ordered) skills.Add(skill);
                    }
                    count = result?.Skills?.Count ?? 0;
                    return result!;
                }
                finally
                {
                    McpFeatureLogging.LogSkillList(log, count, clock.ElapsedMilliseconds, request.Server, request.JsonRpcRequest);
                }
            });
            options.GetSkillFilters.Add(next => async (request, ct) =>
            {
                var clock = Stopwatch.StartNew();
                var ok = false;
                try
                {
                    var result = await next(request, ct);
                    ok = true;
                    return result;
                }
                finally
                {
                    McpFeatureLogging.LogSkillGet(log, request.Params?.Uri, ok, clock.ElapsedMilliseconds, request.Server, request.JsonRpcRequest, userSkills);
                }
            });
        });
        mcp.WithRequestFilters(filters =>
        {
            filters.AddReadResourceFilter(next => async (request, ct) =>
            {
                var clock = Stopwatch.StartNew();
                var ok = false;
                try
                {
                    var result = userSkills.TryFindByUri(request.Params?.Uri, out var record)
                        ? new ReadResourceResult
                        {
                            Contents = new List<ResourceContents>
                            {
                                new TextResourceContents { Uri = record.SkillUri, MimeType = "text/markdown", Text = UserSkillStore.BuildServedMarkdown(record) }
                            }
                        }
                        : await next(request, ct);
                    ok = true;
                    return result;
                }
                finally
                {
                    McpFeatureLogging.LogSkillRead(log, request.Params?.Uri, ok, clock.ElapsedMilliseconds, request.Server, request.JsonRpcRequest, userSkills);
                }
            });
            filters.AddListResourcesFilter(next => async (request, ct) =>
            {
                var result = await next(request, ct);
                // User skills follow the bundled resources on the first page only (ipt-mcp parity).
                if (request.Params?.Cursor is not null) return result;
                foreach (var record in userSkills.ListAll())
                    if (!result.Resources.Any(r => string.Equals(r.Uri, record.SkillUri, StringComparison.OrdinalIgnoreCase)))
                        result.Resources.Add(new Resource { Uri = record.SkillUri, Name = record.Name, Description = record.Description, MimeType = "text/markdown" });
                return result;
            });
        });
        return mcp;
    }

    private static int Order(string? uri)
    {
        for (var i = 0; i < All.Count; i++)
            if (string.Equals(All[i].Uri, uri, StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;
    }
}
#pragma warning restore MCPEXP005
