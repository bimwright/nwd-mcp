# Tool Reference (45 Tools)

`nwd-mcp` exposes **45 tools** across **15 toolsets**. A default launch enables all 15 toolsets (45 tools). Passing `--read-only` (or `BIMWRIGHT_NWD_READ_ONLY=1`) filters tools by their `ReadOnly` annotation and registers **28 tools**. With `nwd_send_code` off (`--disable-send-code`), the code toolset is removed: 42 tools.

Every tool uses the `nwd_*` prefix. Lengths are reported in the model's display units.

Four startup and reporting tools carry `alwaysLoad` metadata (`nwd_health_check`, `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`) so clients using deferred Tool Search keep them immediately callable.

## 1. Meta Toolset (8 tools, default-on, 5 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_available_targets` | Yes | List live Navisworks Manage instances (`target_id`, `host_year`, `pid`, `window_title`, document) |
| `nwd_get_current_target` | Yes | Report the currently bound Navisworks instance and document pin |
| `nwd_report_task_result` | Yes | Record a finished task once (`completed`, `failed`, `cancelled`) to the toast card and local reports store |
| `nwd_get_report_history` | Yes | List saved reports from `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports` or read one by `report_id` |
| `nwd_switch_target` | No | Pin the gateway to a Navisworks instance (`pid:<n>`, `id:<id>`, year, `auto`) and verify the open document |
| `nwd_list_code_modules` | Yes | List saved `nwd_send_code` helper modules from local storage (hash, description, requires, signatures, `dependency_status`; `include_code` adds the source); no Navisworks needed |
| `nwd_save_skill` | No | Save a user Markdown skill to `%LOCALAPPDATA%\Bimwright\nwd-mcp\skills\<name>\SKILL.md`; served after the bundled skills in MCP Skills and `resources/list`, marked as user-saved. Bundled skills cannot be overwritten (destructive) |
| `nwd_delete_skill` | No | Delete a user skill from local storage; bundled skills cannot be deleted (destructive) |

## 2. Files Toolset (1 tool, default-on, 1 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_recent_files` | Yes | List recent files for the running Manage year in File menu order; `limit` 1-50 (default 25), values outside are clamped |

## 3. Files Write Toolset (2 tools, default-on, 0 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_open_file` | No | Open a model file (destructive; refuses with unsaved changes unless `discardChanges=true`; refuses an empty file; 300s timeout) |
| `nwd_import_model` | No | Append (default) or merge another model into the open document (destructive; changes the open document, not the file on disk: undo by reopening the saved file with `nwd_open_file(discardChanges=true)`; refuses an empty file; 300s timeout) |

Both tools accept `.nwd`, `.nwf`, `.nwc` and the CAD and scan types listed in the Navisworks help (for example `.ifc`, `.rvt`, `.dwg`, `.dgn`, `.rcp`); the refusal lists them all. `.txt` and `.asc` are refused: Navisworks reads them as ASCII laser scans, and other text left a dialog open. Open scan files of those types in Navisworks itself.

A file Navisworks cannot read can leave a Navisworks dialog open. The call then waits for its timeout, and `nwd_health_check` reports `busy_reason: modal_dialog` until the user closes the dialog.

## 4. Query Toolset (8 tools, default-on, 8 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_health_check` | Yes | Probe host/document state, busy state, loaded identities; optional `check_updates=true` release check |
| `nwd_get_document_info` | Yes | Retrieve active document title, file path, and model count |
| `nwd_get_model_statistics` | Yes | Retrieve counts of elements, models, and current selection |
| `nwd_get_model_tree` | Yes | Retrieve a depth-bounded model tree hierarchy; supports `output=file` (JSON) |
| `nwd_get_item_properties` | Yes | Retrieve property categories and properties for one model item; each value is text (the display string, or `type:value` such as `Boolean:False`) |
| `nwd_batch_get_properties` | Yes | Retrieve properties for multiple items in one call; supports `output=file` (SQLite) |
| `nwd_find_items` | Yes | Query model items using structured category/property filters |
| `nwd_find_items_by_name` | Yes | Search model items by display name; supports `output=file` (NDJSON) |

`maxItems` must be at least `1` and `maxDepth` at least `0`. A result cut by `maxItems` carries `truncated: "max_items"`; one cut by the command deadline carries `truncated: "deadline"`. `nwd_batch_get_properties` lists requested ids that match no item in `not_found`. With `output=file` the receipt repeats `truncated` and gives `not_found_count`; the `not_found` list is in the file. `nwd_find_items_by_name` reads on past `maxItems` until it finds one more match (or reaches the deadline), so `truncated: "max_items"` means more matches exist.

Item ids come from these tools: `<model>:` is a model root (`0:`), `<model>:<child>[:<child>...]` an item below it (`0:6:3`). Each index is `0` or a number without a leading zero, sign or space. `nwd_get_item_properties`, `nwd_batch_get_properties` and `nwd_hide_items` refuse a malformed id with `INVALID_ARGUMENT` and send nothing to Navisworks.

## 5. Selection Toolset (1 tool, default-on, 1 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_get_current_selection` | Yes | Retrieve item IDs of the active user selection |

## 6. Selection Write Toolset (2 tools, default-on, 2 read-only)

Both tools change transient UI selection state rather than the saved model, so they remain available under `--read-only`.

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_clear_selection` | Yes | Clear the active selection in Navisworks |
| `nwd_select_items_by_search` | Yes | Select model items matching name or property search criteria |

## 7. Sets Toolset (3 tools, default-on, 3 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_sets` | Yes | Enumerate selection sets and search sets recursively across folders |
| `nwd_get_selection_set_items` | Yes | Retrieve item IDs inside a saved selection set or search set |
| `nwd_execute_search_set` | Yes | Resolve a saved selection set or search set (a search set runs now) and optionally select matches (`select=true`) |

## 8. Clash Toolset (2 tools, default-on, 2 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_clash_tests` | Yes | List Clash Detective tests, including those in folders: id, name, folder, type, status, tolerance (document units), `last_run`, `result_count` and counts per result status |
| `nwd_get_clash_results` | Yes | List the results of one test (`testId`: id or name), groups flattened: status, distance and center (document units), the two objects `item1`/`item2` (id, name, type, Revit `element_id`, layer or level, and the file or Revit link they are in), assignee, description, comment count; `statuses` filter, `maxItems` 1-1000 (default 100) and `offset` paging |

## 9. Clash Write Toolset (3 tools, default-on, 0 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_create_clash_test` | No | Add a test between `selectionA` and `selectionB`: saved sets (the test follows them) or model item ids, one kind per side. `type` hard, hardconservative, clearance or duplicate; `toleranceMm` in millimetres for any model units (default 1, required for clearance). Not run yet; refused when the name is taken or a side has no items |
| `nwd_run_clash_test` | No | Run one existing clash test and return its status, `last_run`, `elapsed_ms` and result counts before and after; assignees, comments and active, reviewed or approved statuses are kept, a clash no longer found turns resolved (or is removed when the test's settings were changed); 300 s timeout (destructive) |
| `nwd_update_clash_results` | No | Set status, `assignedTo` (empty clears) and/or add a comment on up to 500 results of one test; every id is checked first and nothing changes if one is unknown or ambiguous (destructive) |

Result statuses are `new`, `active`, `reviewed`, `approved` and `resolved`. The description of a result is read-only here: Navisworks uses it to recognize the clash on the next run, and an edited one comes back as a new clash without its approval. Put notes in a comment. These tools change the open document only; save it to keep the change. On Navisworks 2026 and later, a status change and a new comment record the Windows user name. Rules, and editing or deleting an existing test, are not covered; use Clash Detective or `nwd_send_code` for that.

## 10. View Toolset (2 tools, default-on, 2 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_viewpoints` | Yes | Enumerate saved viewpoints and viewpoint folders, including nested ones |
| `nwd_get_current_viewpoint` | Yes | Retrieve current viewport camera and display state |

## 11. View Write Toolset (2 tools, default-on, 1 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_goto_viewpoint` | Yes | Move the viewport camera to a saved viewpoint ID (transient UI change; stays in `--read-only`) |
| `nwd_save_viewpoint` | No | Save the active viewport state under a given viewpoint name (a blank name is refused) |

## 12. Visibility Toolset (2 tools, default-on, 0 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_hide_items` | No | Hide (or show when `hide=false`) specified item IDs in the model view (destructive); `hidden_count` counts each item once and `not_found` lists ids that match no item |
| `nwd_unhide_all` | No | Show every hidden item in the model view without preserving the previous hidden set (destructive) |

## 13. Code Toolset (3 tools, default-on, 0 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_send_code` | No | Execute a synchronous Roslyn C# script on the Navisworks UI thread with `doc`, optional `data`, `modules` (saved helper modules compiled with the script) and `result_contract` (`legacy` or `task_v1`); `compile_only=true` returns `compiled`, `executed=false` and `diagnostics` without running anything; `usage_context` (`project`, `test`, `unknown`) is a call-log label; auto-spills output over 1 MiB |
| `nwd_save_code_module` | No | Save a reusable C# helper module (declarations only, 64 KiB, `requires` other modules) after a compile-only check on Navisworks; optional `expected_hash` refuses a stale replace with `MODULE_CONFLICT` (destructive) |
| `nwd_delete_code_module` | No | Delete a saved module; refused with `MODULE_IN_USE` while another module requires it; optional `expected_hash` (destructive) |

`compile_only` and `modules` need a plug-in of the same release (descriptor capability `send_code_v2`); an older plug-in gets `SCRIPT_INPUTS_UNSUPPORTED` and nothing is sent. Modules are stored in `%LOCALAPPDATA%\Bimwright\nwd-mcp\modules\<name>.json`; source that looks like a credential is refused (`SCRIPT_SOURCE_NOT_STORABLE`). The save and delete tools are hidden under `--read-only` and when `nwd_send_code` is off on the server; `nwd_list_code_modules` stays, because it only reads local storage. `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0` in Navisworks still blocks every script, including the compile check of a module save.

## 14. ToolBaker Toolset (3 tools, default-on, 3 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_list_baked_tools` | Yes | List verified compiled reusable tools registered in `bake.db` |
| `nwd_list_bake_suggestions` | Yes | List active suggestions in the local bake store; this version does not record tool usage yet, so it creates no new suggestions |
| `nwd_create_bake_issue_draft` | Yes | Generate a draft GitHub issue for a requested reusable tool |

## 15. ToolBaker Write Toolset (3 tools, default-on, 0 read-only)

| Tool | Read-only | Purpose |
|---|---:|---|
| `nwd_run_baked_tool` | No | Run an accepted compiled baked tool by name with parameters (destructive; supports `output=file`) |
| `nwd_accept_bake_suggestion` | No | Validate, compile, register, and deploy a suggested tool into ToolBaker; the suggestion is marked accepted for good (destructive) |
| `nwd_dismiss_bake_suggestion` | No | Snooze an active bake suggestion for 30 days (destructive) |

For ToolBaker compiler policy and dispatch rules, see [docs/toolbaker.md](toolbaker.md). For response budgets and `output=file` spill formats, see [docs/configuration.md](configuration.md).
