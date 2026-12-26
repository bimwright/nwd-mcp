using System;
using System.Collections.Generic;

namespace Bimwright.Nwd.Shared.Infrastructure;

public readonly record struct NwdCommandInfo(string Name, bool IsReadOnly);

public static class NwdCommandCatalog
{
    public static readonly IReadOnlyList<NwdCommandInfo> All = new[]
    {
        new NwdCommandInfo("health_check", true),
        new NwdCommandInfo("list_recent_files", true),
        new NwdCommandInfo("open_file", false),
        new NwdCommandInfo("import_model", false),
        new NwdCommandInfo("get_document_info", true),
        new NwdCommandInfo("get_model_statistics", true),
        new NwdCommandInfo("get_model_tree", true),
        new NwdCommandInfo("get_item_properties", true),
        new NwdCommandInfo("batch_get_properties", true),
        new NwdCommandInfo("find_items", true),
        new NwdCommandInfo("find_items_by_name", true),
        new NwdCommandInfo("get_current_selection", true),
        // Transient UI state (D11, Q4): read-only like the tools' ReadOnly annotation (FC-TST-01); the document is unchanged.
        new NwdCommandInfo("clear_selection", true),
        new NwdCommandInfo("select_items_by_search", true),
        new NwdCommandInfo("list_sets", true),
        new NwdCommandInfo("get_selection_set_items", true),
        new NwdCommandInfo("execute_search_set", true),   // read; select handled in wrapper/handler
        new NwdCommandInfo("list_clash_tests", true),
        new NwdCommandInfo("get_clash_results", true),
        new NwdCommandInfo("create_clash_test", false),
        new NwdCommandInfo("run_clash_test", false),
        new NwdCommandInfo("update_clash_results", false),
        new NwdCommandInfo("list_viewpoints", true),
        new NwdCommandInfo("get_current_viewpoint", true),
        new NwdCommandInfo("goto_viewpoint", true),       // D11, Q4: transient UI state
        new NwdCommandInfo("save_viewpoint", false),
        new NwdCommandInfo("hide_items", false),
        new NwdCommandInfo("unhide_all", false),
        new NwdCommandInfo("send_code", false),
        new NwdCommandInfo("run_baked_tool", false),
        new NwdCommandInfo("apply_bake", false),
        new NwdCommandInfo("report_task_result", true),
    };

    // Commands the plug-in runs on the transport thread: send_code compiles there (its script still runs on the UI
    // thread), and report_task_result touches no Navisworks API, so a report arrives while Navisworks is busy.
    private static readonly HashSet<string> OffUiThread = new(StringComparer.Ordinal) { "send_code", "report_task_result" };

    public static bool RunsOffUiThread(string command) => OffUiThread.Contains(command);

    public static bool TryGet(string name, out NwdCommandInfo info)
    {
        foreach (var c in All) if (c.Name == name) { info = c; return true; }
        info = default; return false;
    }
}
