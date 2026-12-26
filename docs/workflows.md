# Workflows and Smoke Checklist

## 1. Session Startup and Multi-Instance Pinning

1. Call `nwd_list_available_targets` to enumerate all running Autodesk Navisworks Manage `2022-2027` sessions (`pid`, `host_year`, `window_title`, active document).
2. Confirm the intended Navisworks instance and open file with the user, then pin it with `nwd_switch_target(targetId="pid:<n>", verify=true)`.
3. Call `nwd_health_check(check_updates=true)` once to verify `host_connected: true`, server/plug-in alignment, and any available release update. Keep later routine probes offline (`check_updates=false`).

## 2. Bounded Coordination Model Audit

Large `.nwd`, `.nwf`, and `.nwc` federation models can hold tens of thousands of items. Keep context compact by progressing from summary to targeted extraction:

1. Call `nwd_get_document_info` and `nwd_get_model_statistics` to inspect model count, item count, and active selection size.
2. Inspect top levels with `nwd_get_model_tree` using a small `maxDepth` (for example `2`) and item cap.
3. Search specific disciplines or elements with `nwd_find_items` (category/property filters) or `nwd_find_items_by_name`.
4. Read single-item metadata with `nwd_get_item_properties` or batches with `nwd_batch_get_properties`.
5. When extracting large trees, search matches, or hundreds of item property records, pass `output="file"` to spill cleanly to `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill\` (JSON for `nwd_get_model_tree`, NDJSON for `nwd_find_items_by_name`, SQLite for `nwd_batch_get_properties`) instead of hitting the 1 MiB inline response budget.

## 3. Sets, Selection, Viewpoints, and Visibility Review

1. Enumerate existing coordination sets with `nwd_list_sets`, then inspect items via `nwd_get_selection_set_items` or run a search set via `nwd_execute_search_set`.
2. Navigate saved coordination cameras with `nwd_list_viewpoints`, `nwd_get_current_viewpoint`, and `nwd_goto_viewpoint`.
3. Isolate or hide elements during review using `nwd_hide_items` (always confirm before `nwd_unhide_all`, which clears the prior hidden set).
4. Save a new review camera with `nwd_save_viewpoint` after confirming writes on the active document.
5. Read clash tests with `nwd_list_clash_tests` and `nwd_get_clash_results`; after the user agrees, add one with `nwd_create_clash_test`, run one with `nwd_run_clash_test`, or set status, assignee and comments with `nwd_update_clash_results`.
6. Summarize coordination findings once with `nwd_report_task_result` so the user receives a saved report and toast summary card.

## 4. Governed C# Scripting and ToolBaker Promotion

When a task needs Navisworks API operations not covered by the 34 typed tools (for example custom property aggregation):

1. Run a short, synchronous snippet via `nwd_send_code`, passing variable names/IDs/thresholds in `data` and setting `result_contract="task_v1"` so the script returns `McpTaskResult.Pass(...)` or `McpTaskResult.Fail(...)`.
2. Keep UI-thread scripts brief and avoid `await`; wrap document edits in `using (var t = doc.BeginTransaction("...")) { ...; t.Commit(); }`.
3. When a script pattern repeats across sessions, review suggestions with `nwd_list_bake_suggestions`, promote verified tools with `nwd_accept_bake_suggestion`, and invoke them via `nwd_run_baked_tool` (see [docs/toolbaker.md](toolbaker.md)).

## 5. Manual Smoke Checklist

For step-by-step live host verification (plug-in load, descriptor creation, query/selection/viewpoint/visibility checks, `send_code` toggles, ToolBaker, and multi-instance switching), follow [docs/testing/manual-smoke.md](testing/manual-smoke.md).
