# Safety, Permissions, Scripting, and Health

## Security Model

- **Local-only transport:** Loopback TCP (`127.0.0.1`) NDJSON across all supported Navisworks Manage years (`2022-2027`), with `15`-second pre-auth idle timeout, immediate disconnect on non-JSON or bad-token frames, and queued-work cancellation on client disconnect. Never expose the plug-in port to a network.
- **Per-session authentication token and owner-only ACL:** Generated as a cryptographically random 32-byte hexadecimal `auth_token` on plug-in startup, verified in constant time on every request, and written to a user-SID ACL-protected discovery file using per-session `Local\` mutexes.
- **Argument and path validation:** `ToolArgumentGuard` rejects missing required arguments and unknown keys on write tools (and safety/scope keys on read tools) with `did_you_mean` hints before dispatch. `LocalModelFile` requires drive-rooted paths and rejects UNC, device/extended, wildcard, alternate-data-stream, and symlink/junction paths before Navisworks opens or imports a file.
- **Error sanitization and secret masking:** Windows, UNC, spaced, and Unix absolute paths and sensitive values are redacted before errors return to the model.
- **Explicit target and document confirmation:** Writes require a verified PID and active document (`nwd_switch_target(targetId="pid:<n>", verify=true)`). Unconfirmed writes fail with `TARGET_UNCONFIRMED`; switching files outside the gateway fails with `DOCUMENT_CHANGED` without starting the command.
- **Busy host protection:** When Navisworks shows a modal dialog or the UI thread is busy past the start deadline, commands return `HOST_BUSY` without starting, so they are safe to retry once `nwd_health_check` reports `host_busy: false`. `TIMEOUT` or `TARGET_INTERRUPTED` means execution may have started; inspect the document before retrying a write.

## Read-Only Mode (`--read-only`)

Strict read-only mode is enforced with `--read-only` or `BIMWRIGHT_NWD_READ_ONLY=1`:

- Only tools annotated `ReadOnly = true` register (**25 tools** total).
- Three transient UI tools stay available because they change viewport camera or UI selection rather than the saved model: `nwd_goto_viewpoint`, `nwd_clear_selection`, and `nwd_select_items_by_search` (and `nwd_execute_search_set(select=true)` also updates UI selection).
- `nwd_switch_target`, `nwd_send_code`, `nwd_open_file`, `nwd_import_model`, `nwd_save_viewpoint`, `nwd_hide_items`, `nwd_unhide_all`, `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, and `nwd_dismiss_bake_suggestion` are removed at registration time.
- Pin the target at startup with `--target pid:<n>` because `nwd_switch_target` is absent under `--read-only`.

## Permissions and Auto Mode

Every tool except `nwd_send_code` declares explicit MCP annotations (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint`). `openWorldHint` is `false` for every annotated tool except `nwd_health_check`, whose optional `check_updates=true` contacts GitHub. Destructive tools (`nwd_open_file`, `nwd_import_model`, `nwd_hide_items`, `nwd_unhide_all`, `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion`) always require approval in clients that honor MCP hints. A tool that deletes or overwrites existing data is marked destructive even when the change can be undone.

For Claude Code auto mode, add the exact 28 read-only tools below to `permissions.allow` in `.claude/settings.json` (replace `nwd-mcp` if your MCP entry uses another name):

<!-- read-only-allowlist:start -->
```json
{
  "permissions": {
    "allow": [
      "mcp__nwd-mcp__nwd_batch_get_properties",
      "mcp__nwd-mcp__nwd_clear_selection",
      "mcp__nwd-mcp__nwd_create_bake_issue_draft",
      "mcp__nwd-mcp__nwd_execute_search_set",
      "mcp__nwd-mcp__nwd_find_items",
      "mcp__nwd-mcp__nwd_find_items_by_name",
      "mcp__nwd-mcp__nwd_get_clash_results",
      "mcp__nwd-mcp__nwd_get_current_selection",
      "mcp__nwd-mcp__nwd_get_current_target",
      "mcp__nwd-mcp__nwd_get_current_viewpoint",
      "mcp__nwd-mcp__nwd_get_document_info",
      "mcp__nwd-mcp__nwd_get_item_properties",
      "mcp__nwd-mcp__nwd_get_model_statistics",
      "mcp__nwd-mcp__nwd_get_model_tree",
      "mcp__nwd-mcp__nwd_get_report_history",
      "mcp__nwd-mcp__nwd_get_selection_set_items",
      "mcp__nwd-mcp__nwd_goto_viewpoint",
      "mcp__nwd-mcp__nwd_health_check",
      "mcp__nwd-mcp__nwd_list_available_targets",
      "mcp__nwd-mcp__nwd_list_bake_suggestions",
      "mcp__nwd-mcp__nwd_list_baked_tools",
      "mcp__nwd-mcp__nwd_list_clash_tests",
      "mcp__nwd-mcp__nwd_list_code_modules",
      "mcp__nwd-mcp__nwd_list_recent_files",
      "mcp__nwd-mcp__nwd_list_sets",
      "mcp__nwd-mcp__nwd_list_viewpoints",
      "mcp__nwd-mcp__nwd_report_task_result",
      "mcp__nwd-mcp__nwd_select_items_by_search"
    ]
  }
}
```
<!-- read-only-allowlist:end -->

Do **not** allow `mcp__nwd-mcp__*`: the wildcard also approves `nwd_send_code` and every write tool without any check. Start the agent in the project folder holding your models, and name the exact file when asking it to open or change one.

## C# Scripting (`nwd_send_code`) and ToolBaker

`nwd_send_code` runs inline synchronous Roslyn C# on the Navisworks UI thread with `doc` as the active `Document`. It is **on by default** and has dual off switches (either side off blocks execution):

- **Server switches:** `--disable-send-code` (`BIMWRIGHT_NWD_ENABLE_SEND_CODE=0`), `--disable-toolbaker` (`BIMWRIGHT_NWD_ENABLE_TOOLBAKER=0`), `--disable-adaptive-bake` (`BIMWRIGHT_NWD_ENABLE_ADAPTIVE_BAKE=0`), and `--read-only` are enforced locally and forwarded to tighten (never relax) the plug-in session.
- **Plug-in host switches:** `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`, `BIMWRIGHT_NWD_PLUGIN_READ_ONLY=1`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_TOOLBAKER=0`, and `BIMWRIGHT_NWD_PLUGIN_ENABLE_ADAPTIVE_BAKE=0` in the Navisworks process environment lock down the plug-in independently.
- **Compile-only and code modules:** `compile_only=true` compiles and never runs the script. Saved modules (`nwd_save_code_module`) are full-trust C# like the script that loads them; their save and delete tools are removed with `--disable-send-code` and `--read-only`, and the plug-in switch also blocks the compile check of a save. A plug-in that does not advertise `send_code_v2` never receives `compile_only` or modules (`SCRIPT_INPUTS_UNSUPPORTED`, nothing sent).
- **User skills:** `nwd_save_skill` stores Markdown guidance only. It is served marked as user-saved and does not change these rules or any permission.

Navisworks transactions require `Commit()` and cannot roll back edits made before an exception. Pass variable inputs via `data` (`JToken`) rather than string interpolation, and use `result_contract="task_v1"` (`McpTaskResult.Pass` / `McpTaskResult.Fail`) for structured pass/fail receipts. On `.NET Framework 4.8`, dynamic assemblies compiled by `nwd_send_code` remain loaded until Navisworks exits; metadata references are cached across compiles and serialized return graphs are capped at depth `64` and `100,000` nodes.

ToolBaker persistence (`bake.db` and `audit.jsonl`) lives under `%LOCALAPPDATA%\Bimwright\nwd-mcp\baked\`. Compiler banned APIs and dispatch rules are documented in [docs/toolbaker.md](toolbaker.md).

## Runtime Health and Update Verification

Start each session by selecting the target and calling `nwd_health_check(check_updates=true)` once; keep routine probes offline (`check_updates=false`, the default).

- `setup_gateway` and `setup_plugin` report loaded informational versions, MVIDs, and disk `artifact_sha256` captured at startup. Version/revision alignment is not proof of compatibility or publisher trust.
- `check_updates=true` compares both `update.components.server` and `update.components.plugin` against one official stable release within a 5-second shared network budget. Unavailable evidence remains `unknown`.
- Follow `update.notification` (`NEW_RELEASE_AVAILABLE`, `RELEASE_REVIEW_REQUIRED`, `RELEASE_IDENTITY_UNVERIFIED`, `UPDATE_CHECK_UNAVAILABLE`, `LOCAL_VERSION_AHEAD`) and `agent_action`. Preserve `protected_components` and `protected_component_reasons`; never downgrade an `ahead_of_release` component or replace development builds automatically.
- Only `update_guidance.mode = "prepare_update"` with `bundle_update_proposal_allowed = true` proposes an installation via Setup ZIP and requires user authorization. Health never downloads packages, installs, saves/closes documents, or restarts processes.
- After upgrading and restarting Navisworks and the MCP client, verify `initialize.serverInfo`, fresh `tools/list` metadata/schema/annotations, and `nwd_health_check`'s `client_verification` on the same new connection.
- Separately, the Navisworks plug-in checks `api.github.com` at most once per 24 hours on startup (and with a 4-hour cooldown when opening History or Status) to show a non-blocking update window. To disable GitHub release checks in **both** the server and the plug-in, set `"disableUpdateCheck": true` in `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json` (or your `--config` file) or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your Windows user environment (or pass `--disable-update-check` for the server). When disabled, `nwd_health_check(check_updates=true)` makes no network call and returns `update.reason = "disabled_by_config"` with `update_guidance.mode = "disabled"`. See [PRIVACY.md](../PRIVACY.md).
