using System.Linq;
using Bimwright.Nwd.Shared.Infrastructure;

namespace Bimwright.Nwd.Tests;

public sealed class NwdCommandCatalogTests
{
    private static readonly string[] Expected =
    {
        "health_check","list_recent_files","open_file","import_model","get_document_info","get_model_statistics","get_model_tree",
        "get_item_properties","batch_get_properties","find_items","find_items_by_name",
        "get_current_selection","clear_selection","select_items_by_search",
        "list_sets","get_selection_set_items","execute_search_set",
        "list_clash_tests","get_clash_results","create_clash_test","run_clash_test","update_clash_results",
        "list_viewpoints","get_current_viewpoint","goto_viewpoint","save_viewpoint",
        "hide_items","unhide_all","send_code","run_baked_tool","apply_bake","report_task_result"
    };

    [Fact]
    public void CatalogHasExactlyTheExpectedCommands()
    {
        var names = NwdCommandCatalog.All.Select(c => c.Name).ToArray();
        Assert.Equal(Expected.OrderBy(x => x), names.OrderBy(x => x));
    }

    [Fact]
    public void WriteCommandsAreFlaggedNotReadOnly()
    {
        foreach (var w in new[] { "open_file","import_model","save_viewpoint","hide_items","unhide_all","send_code","run_baked_tool","apply_bake" })
            Assert.False(NwdCommandCatalog.All.Single(c => c.Name == w).IsReadOnly, $"{w} should be write");
    }

    // Q4 / D11: selection and go-to-viewpoint change transient UI state only, so they are read-only like their tools.
    [Fact]
    public void Transient_ui_commands_are_flagged_read_only()
    {
        foreach (var r in new[] { "clear_selection", "select_items_by_search", "goto_viewpoint" })
            Assert.True(NwdCommandCatalog.All.Single(c => c.Name == r).IsReadOnly, $"{r} should be read-only (Q4)");
    }
}
