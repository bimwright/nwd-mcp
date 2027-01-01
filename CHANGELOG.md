# Changelog

## Unreleased

### Changed

- **Status** is now a window with **General**, **Toast** and **About** tabs, laid out like `rvt-mcp`'s Settings. New in it: whether the add-in listens, the time of the last MCP call, the target id and port, whether this Navisworks allows `send_code` and is locked read-only, the config file path, and the version with links to the license, GitHub and bug reports. **Toast duration** (was **Idle duration**) is saved at once, like every other choice, so there is no **Apply** button and no question when the window or Navisworks closes. The gear on the activity card opens the **Toast** tab.
- Removed the **Record** button on the ribbon and **Record tool calls** in Status. Since v1.1.0 they had no effect: every gateway sends its own call-log choice with each call. Use `--enable-call-log` in the MCP client, as before. A saved `recordCalls: true` stays in the config file and still applies to calls from a gateway older than v1.1.0; set it to `false` there to turn it off.

### Fixed

- An open Status window follows changes made with the ribbon buttons.
- Turning notifications or branding on or off in Status says so on its row when the choice cannot be saved.
- Fix large spilled responses still sending a preview of up to about 100 KB on the wire. The preview was cut to 48 KB of UTF-8 text, which could more than double once quotes and non-ASCII characters were JSON-escaped; it is now capped at 16 KB of UTF-8 and 24 KB once escaped across text, JSON, NDJSON, and SQLite spills. The spill file still holds the full response.
- Fix startup call-log maintenance (`BoundedLogFile.Maintain`) skipping `nwd-mcp-calls.jsonl` when `mcp-calls.jsonl` hits a lock timeout or locked archive, and check directory existence before acquiring log-group mutexes.

## v2.6.2 - 2026-12-28

Clash Detective toolsets (45 tools total), .NET 10 LTS and ModelContextProtocol 2.5.0, a lighter dedicated-thread 300 DIP activity toast, selective Navisworks year installs, privacy documentation, unified update-check opt-out, and hardened secret/path redaction.

### Clash Detective

- New `clash` toolset: `nwd_list_clash_tests` lists the document's clash tests (type, status, tolerance, last run, result counts per status) and `nwd_get_clash_results` pages through one test's results (status filter, distance, center, assignee, description, and the two clashing objects with name, type, Revit element id, level and file).
- New `clash_write` toolset: `nwd_create_clash_test` adds a hard, hard conservative, clearance or duplicate test between saved sets or parts of the model, with the tolerance in millimetres; `nwd_run_clash_test` runs one existing test and reports the counts before and after; `nwd_update_clash_results` sets status, assignee and/or adds a comment on up to 500 results, checking every id before it changes anything. All three are hidden under `--read-only`.
- Navisworks 2026 and 2027 use `Assignee` objects and 2027 dropped `DocumentClashTests.Tests`; the plug-in reads tests through `TestsData.Value.TestsRoot` in every year and handles the assignee change per year.
- Catalog counts: default / `--toolsets all` **45** tools, `--read-only` **28** tools, `--disable-send-code` **42** tools (were 40 / 26 / 37).

### Privacy, security, and update checks

- Add `PRIVACY.md` documenting local-only storage, outbound GitHub update-check requests, and AI client data boundaries, linked from all READMEs, `SECURITY.md`, `docs/safety.md`, `docs/configuration.md`, and the Windows Setup wizard.
- Unify GitHub update-check opt-out across the MCP server and the Navisworks plug-in via `--disable-update-check` / `--enable-update-check`, `BIMWRIGHT_DISABLE_UPDATE_CHECK`, and `"disableUpdateCheck": true` in `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json` (precedence CLI > environment > JSON; when disabled, `nwd_health_check(check_updates=true)` makes no network request and reports `update.reason = "disabled_by_config"` and `update_guidance.mode = "disabled"`), and raise the plug-in interactive History/Status update-check cooldown from 30 minutes to 4 hours.
- Harden secret and path redaction in `SecretMasker` and `TextRedactor` to redact full multiline, escaped, and truncated PEM private key blocks, unquoted `password=`/`password:` pairs, and paths in logs.
- Align error and draft redaction across the bimwright family: `ErrorSanitizer` and `CommandDispatcher` now redact forward-slash Windows paths, single-quoted paths and standalone/quoted `.nwd`/`.nwf`/`.nwc` file names (`<model_file>`) on wire errors, and both `ErrorSanitizer` and `BakeRedactor` preserve bare file-type extensions (`.nwd, .nwf, .nwc`, `(.nwd)`, `'.nwf'`, `` `.nwc` ``, `*.nwd`, and JSON strings ending in a bare extension) while using non-greedy segment-based path redaction.

### Other changes

- Make the resting activity toast simpler and 300 DIP wide (was 324 DIP), as in `dwg-mcp` #71 and `rvt-mcp` #189. The resting card shows only the app/agent line, the full tool name and the close button (all 45 Navisworks tool names fit without truncation). Counts appear only in the expanded card, with their words and no dots, and the activity card's tool name no longer shows a tooltip over the open counters.
- Keep the activity toast working while Navisworks is busy loading or updating a model (as in `rvt-mcp` #187 and `dwg-mcp` #70). The card now runs on its own STA thread with no owner window, subscribes to display changes off the toast thread (`.NET Framework 4.8`), and no longer creates the process's WPF `Application`. Status, History, Reports and the update window stay on Navisworks' UI thread.
- `install.ps1 -Years` and the Windows Setup now change only the Navisworks versions you choose, as in rvt-mcp. Until now every version that already had nwd-mcp was updated as well. A version you leave out keeps its plug-in and is reported as `unchanged`, with the warning `MANAGED_YEAR_KEPT` when it does not match the new server. Without `-Years`, all of them are updated as before.
- Move the server to .NET 10 LTS. The Setup ZIP and the Windows Setup include the runtime, so nothing changes for them; the framework-dependent NuGet tool `Bimwright.Nwd.Server` now needs .NET 10. The plug-ins stay on .NET Framework 4.8.
- Update `ModelContextProtocol` and its Skills and Tasks extensions from 2.4.1 to 2.5.0, which no longer supports .NET 8.
- Make the activity toast lighter on Navisworks' UI thread, as in rvt-mcp v2.6.1. Settings, notification text and tools do not change.
  - The card is drawn without blur, drop-shadow effects or opacity masks. The shadow is now two plain layers in a 12 DIP margin (was 24), the colour wave around the card is now a ripple on its status icon, and the highlight that followed the pointer is gone.
  - Expanding and then collapsing the card resizes its window at most twice, instead of on every animation frame.
  - Results that arrive in a burst are painted at most once every 60 ms, and the last one always shows. The first result after a pause, status cards, and turning toasts on or off are painted without that wait, unless a repaint is already waiting; then they show with it. History still records every call.
  - A new result is added to the open timeline without rebuilding the rows already there, and image previews are read and decoded off the UI thread.
  - Motion is off in a Remote Desktop session.
- Finish the look of the activity toast, as in rvt-mcp.
  - The card always names the app and the agent (`Navisworks 2025 · Claude`), above the tool name. Until now a resting card showed `nwd-mcp 2025` for about a second and then only the tool, so toasts from several Autodesk apps were easy to mix up. The tool name now shows at once. The History window is still titled `nwd-mcp 2025`.
  - The rounded top stays when the card opens under the pointer. All four corners used to become smaller; now only the two on the far side do.
  - The card opens downward unless the full card, with a capture, does not fit below it and there is more space above. The place of the card decides, not the corner set in Status, and it is checked again after each drag. A card that opens upward is the mirror image: the header stays under the pointer, and the card no longer flashes too high when it closes.
  - The mark on the card has the colour of the latest result: a green tick for a success, blue for a capture, violet for an agent report and a red cross for anything that failed. It is drawn stroke by stroke; results that come fast show the finished mark at once.
  - A thin streak of light runs once around the card in the last 10 seconds before it closes. A new result takes it away, and it is hidden while the pointer is on the card.
  - The first card slides in from above and out the same way, or from below when it opens upward. It used to slide in from the side.
  - The light, the slide and the drawing of the mark are off when Windows animations are off or over Remote Desktop.
- Show **nwd-mcp is ready** as a toast in the first Navisworks session of each day, on the computer's own clock. It names the Navisworks year and closes after 20 seconds. It does not appear when toasts are off or paused.
- Make the update window in Navisworks much smaller. It no longer lists the release notes: **What's new** opens the release page. The prompt for your AI agent is now four lines: what to update, the installed and latest version, and the release page. The window keeps its bottom right corner when you open the prompt.
- Fix the activity toast opening and closing late under the pointer when the computer is busy. The short hover delay waited until Navisworks' UI thread was idle, which could take seconds; it now runs on time.
- Fix a toast that could appear after the add-in had shut down its toast, when a call finished at that moment.
- Fix the score in a ToolBaker issue draft (`nwd_create_bake_issue_draft`) following the Windows regional format: `4.5` came out as `4,5` on a computer set to Vietnamese, Russian or another format with a decimal comma. It now always uses a dot.

## v2.6.1 - 2026-12-19

Installer fixes and a Windows Setup. The tools are the same as in v2.6.0. If Navisworks did not load the plug-in after an install from a downloaded ZIP, run the v2.6.1 installer over it.

- Add a Windows Setup: `NwdMcp.Setup-v<version>-win-x64.exe` with a `.sha256`, next to the Setup ZIP. The wizard shows the Navisworks versions and AI apps it finds, connects only the apps you tick, and changes nothing before **Install**. nwd-mcp then appears in Windows **Installed apps**, where it can be removed without the downloaded file; your settings and history are kept unless you choose to delete them. It runs the same `install.ps1` and `uninstall-all.ps1` as the ZIP. The file is not code-signed yet.
- `uninstall-all.ps1` also removes the Windows Setup's `setup\` folder and Installed apps entry once everything else is gone (an incomplete removal keeps both, so it can be repeated from there), and `install.ps1` keeps the version shown there up to date. `-Inspect` now gives the reason when a detected client cannot be configured (for example `codex CLI not on PATH`).
- Fix `uninstall-all.ps1 -Purge` stopping at the first file that is in use: it now deletes the rest of the data folder where it can, and the result lists what is left in `data.remaining` instead of an empty list.
- Find the Claude Desktop config where version 19 keeps it on Windows: `%LOCALAPPDATA%\Claude-Data\<package>\`. The installer still read the file that the app left behind, so it could report an old `nwd-mcp` entry that no longer counts, and miss or not remove the real one.
- Fix the plug-in keeping the "downloaded from the internet" mark when the Setup ZIP was downloaded in a browser and extracted with File Explorer. Navisworks could then refuse to load it (`0x80131515`). The installer already cleared the mark from the server and now clears it from the plug-in too. To repair an existing install, run the installer again.

## v2.6.0 - 2026-12-17

MCP SDK 2.4.1, the family installer contract (BW-INSTALL-001), and the security hardening, argument validation, Roslyn reference caching and public docs standardization prepared as v2.5.3. v2.5.3 was not published; its changes ship here.

- Catalog counts: default / `--toolsets all` **40** tools, `--read-only` **26** tools, `--disable-send-code` **37** tools (were 35 / 25 / 34): `nwd_list_code_modules`, `nwd_save_code_module`, `nwd_delete_code_module`, `nwd_save_skill` and `nwd_delete_skill` are new.

### MCP SDK and protocol

- Update `ModelContextProtocol` from `1.1.0` to `2.4.1` and `Microsoft.Extensions.Hosting` from `8.0.1` to `10.0.14` (keeping `net8.0` so all `Microsoft.Extensions.*` packages align cleanly without mixing major versions). The server now negotiates MCP `2026-07-28` (`server/discover`) while still accepting older clients (`initialize`).
- Server instructions and every README carry a static feedback link (`https://bimwright.dev/feedback`). No tool and no network code were added.
- Tighten eager startup tool descriptions (`nwd_list_available_targets`, `nwd_switch_target`, `nwd_health_check`) and move `nwd_report_task_result` to lazy loading (`alwaysLoad` off) with automated byte-budget tests (`<= 1,200 B` per eager tool, `<= 2,800 B` total eager metadata) so multi-gateway clients with tight startup budgets never evict startup tools.
- Bundled MCP Skills (`ModelContextProtocol.Extensions.Skills` 2.4.1): `nwd-getting-started`, `nwd-find-and-inspect`, `nwd-review` and `nwd-change`. Each `SKILL.md` is generated from the tools that register, so `--read-only` and `--toolsets` decide which skills are served and which tools they name (`--read-only` serves the first three). `initialize` and `server/discover` advertise `io.modelcontextprotocol/skills`; the safety rules stay in the server instructions for clients without Skills. With call logging on, `skills/list`, `skills/get` and skill reads are recorded in `nwd-mcp-calls.jsonl`. No tool was added.
- Opt-in MCP Tasks (`ModelContextProtocol.Extensions.Tasks` 2.4.1) for `nwd_find_items` and `nwd_import_model`, the two tools that run long on large models. Only a 2026-07-28 client that sends `io.modelcontextprotocol/tasks` gets a task; every other tool, and every client that does not opt in, gets the synchronous result as before. `initialize` and `server/discover` advertise `io.modelcontextprotocol/tasks` when one of the two tools registers. A task ends with the result the synchronous call returns, refusals such as `HOST_BUSY` or `TARGET_UNCONFIRMED` included. A cancel before the command is sent ends the task `cancelled` and nothing reaches Navisworks; once it is sent, Navisworks cannot stop it, so the task keeps working with a warning to check before resending and ends with the real result. Results are kept for 1 hour after a task ends; the poll interval is 10 s. Tasks live in the server process: after a reconnect to a new server they are unknown and nothing is sent again. With call logging on, task opt-in and lifecycle events are recorded in `nwd-mcp-calls.jsonl`. No tool was added.

### Installer (BW-INSTALL-001)

- The Setup ZIP installer now follows the family installer contract, like dwg-mcp: every file is checked against `manifest.json` before anything changes, Navisworks Manage must be closed (exit 10), the plug-in is installed for every installed Navisworks Manage year the package ships (`-Years` selects years), the bundle and server are rolled back together on any error, and the server is started once with `--help`.
- New `-Inspect` (report the machine state and the install plan, change nothing) and `-ResultPath <file>` (JSON result, schema `bimwright.install/v1`) with fixed exit codes: 0 ok, 1 error, 2 invalid arguments, 10 Navisworks running, 11 blocked, 20 package invalid, 30 no compatible Navisworks year, 40 partial, 50 failed and rolled back, 60 needs repair.
- New `-Client <names>` / `-Client all` configures MCP clients (Claude Code, Codex, Grok, Cursor, VS Code and others); without `-Client` no client config changes, as before. A client named in `-Client` that cannot be configured stops with exit 2 before any change; `-Client all` skips it and reports it. An existing entry that starts an older server copy is repointed. `-ResultPath` inside the Setup folder is refused with exit 2.
- **Behavior change:** `install.ps1 -Uninstall` removes only the plug-in and keeps the server, so client entries keep working; `-Uninstall -Years` removes only those years. `uninstall.ps1` now runs the new `uninstall-all.ps1`: it never prompts (without `-Yes` it lists the plan in the result and exits 2) and with `-Yes` removes the bundle, server, discovery files, spill cache and the `nwd-mcp` client entries, keeping user data unless `-Purge`. Each client config is read back: a missing or failing client CLI does not read as removed, the entry is cut from the file, and one that still remains gives exit 40 with `UNCONFIGURE_CLIENT`. Navisworks running stops it with exit 10 and `CLOSE_HOST`. A plug-in file that cannot be removed gives exit 40.
- An upgrade updates every installed Navisworks year with the server, removes a year the new package no longer ships, and sweeps leftover server copies (rollback copies and `current.backup-*` from 2.5.x) once no client runs them; legacy version-named copies stay until `-PruneOldServers`. The install writes a receipt (`server\current\manifest.json`). The Setup ZIP ships `AGENTS.md`, `install-contract.ps1`, `setup-validation.ps1` and `uninstall-all.ps1`; `manifest.json` adds `packedYears`, `supportedYears` and `dirty`.
- `-PruneOldServers` keeps a server copy that a client still starts, however its entry is written (`env` order, `/` separators, JSONC, TOML, array or object command, launcher arguments). When an entry cannot be read, it keeps every copy and warns.
- **Behavior change:** `uninstall-all.ps1` reports an MCP client whose config file it cannot read (not valid JSON or not a JSON object) as `failed` with the reason and `UNCONFIGURE_CLIENT`, and exits 40, because it cannot confirm the `nwd-mcp` entry is gone; it no longer reports that client as skipped or without an entry. The file is left unchanged, and the plug-in, the server and the other clients' entries are still removed. `install.ps1 -Uninstall -Client <name>` reports such a client the same way, and so do `-WhatIf` (still exit 0) and the plan without `-Yes` (still exit 2), which write nothing. A `nwd-mcp` entry in a config that is not valid JSON as a whole no longer counts as known: `-Inspect` and `-PruneOldServers` warn `CLIENT_REFERENCE_UNKNOWN` and keep every old server copy.
- The installer recognises a running server after its folder was moved, and an old server copy that runs as `Bimwright.Nwd.Server.exe` (the name before the rename): `-Inspect` reports it running, `-PruneOldServers` keeps it, and `uninstall-all.ps1` keeps it whole instead of deleting the files around the running exe. This also works on Windows PowerShell 5.1 when `%TEMP%` holds letters the ANSI code page cannot write (for example a Vietnamese user name on an English Windows): the installer builds its process lookup in memory instead of compiling it with `Add-Type`.
- New `tests/installer/InstallerContract.Tests.ps1` (shared with the other gateways) and a reworked `tests/installer/install.Tests.ps1`, on Windows PowerShell 5.1 and PowerShell 7.

### Security, transport, and policy hardening

Synchronized with the `rvt-mcp v2.5.3` hardening.

- Isolate discovery and call-log locks with per-session `Local\` mutex names instead of machine-wide `Global\` names (`BoundedLogFile.LockMutexName`), paired with owner-only Windows ACLs (`FileAcl.RestrictToCurrentUser`), off-lock temp staging/flushing and 5-attempt atomic replace retries in `TargetDescriptorWriter`, and split-lock `TargetRegistry.List()` (2000 ms lock around snapshot reads only, probing processes outside the mutex) so concurrent multi-client startups do not stall or return false `NO_TARGET`, while preserving `CLIENT_SANDBOXED` detection inside AppContainer sandboxes.
- Fix case-sensitivity policy bypass in command dispatch: `NwdCommandRegistry` now uses `StringComparer.Ordinal`, and `CommandDispatcher` enforces trimmed case-insensitive policy gates (`SEND_CODE_DISABLED`, `TOOLBAKER_DISABLED`, `ADAPTIVE_BAKE_DISABLED`, `READ_ONLY` while preserving D11 transient UI commands).
- Harden `TcpTransportServer`: constant-time token verification (`TokenComparison.FixedTimeEquals`), `15`-second pre-auth idle timeout (`PreAuthReadTimeoutMs`), immediate disconnect on non-JSON frames or invalid tokens (writing `UNAUTHORIZED` first for backward compatibility with `v2.5.2` gateways), cancellation of queued `StartGate` work when a client disconnects before execution starts, and sanitized dispatch error messages. A client thread that fails to start (for example a missing method in an assembly the host loads) now drops that connection instead of ending Navisworks.
- Forward gateway runtime policy flags (`read_only`, `enable_send_code`, `enable_toolbaker`, `enable_adaptive_bake`) on the wire to tighten monotonically per connection (never relax host or prior-frame restrictions), enforce policy locally in `PluginClient` before sending, add host kill switches (`BIMWRIGHT_NWD_PLUGIN_READ_ONLY`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_TOOLBAKER`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_ADAPTIVE_BAKE`), wire `--disable-adaptive-bake` and JSON `enableAdaptiveBake` (default `true` to keep the tool surface backward-compatible), anchor baked tool names with `\A...\z` + DOS reserved device-name checks, and block `System.Linq.Expressions`, `Queryable`/`IQueryProvider`, and Parallel LINQ in `BakeCompilerPolicy`.
- Harden `LocalModelFile` (`nwd_open_file` and `nwd_import_model`) to require drive-rooted local or mapped-drive paths and reject UNC (`\\server\share`, `//server/share`, `\\?\UNC\...`), device/extended (`\\.\`, `\\?\`), wildcard, control-character, trailing-dot, alternate-data-stream (`:`), and symlink/junction paths (allowing Windows Cloud Files placeholders). Also refuse symlinks/junctions in `ResponseSpillWriter` and align its default root with `NwdMcpConfig.DataDirectory`.
- Unify `ErrorSanitizer` with `TextRedactor` so UNC paths, paths with spaces, Unix paths, and secrets are redacted without mangling long exception type names, and sanitize `SPILL_FAILED` error messages.
- The plug-in command catalog classes `clear_selection`, `select_items_by_search` and `goto_viewpoint` as read-only, like the `ReadOnly` annotation of their tools (transient UI state, FC-TST-01). Tools, annotations and catalog counts are unchanged.

### Send code: compile-only, code modules and user skills

- `nwd_send_code` takes `compile_only`: the plug-in compiles the script (with its modules and data) and returns `compiled`, `compile_only`, `executed=false` and `diagnostics[{source, line, column, code, message, severity}]` (`source` is `script` or `module:<name>`). Nothing runs, the Navisworks UI thread is not called, no confirmed document is needed and no `_report` is added. `usage_context` (`project`, `test`, `unknown`) labels the call in the gateway call log only.
- Code modules: `nwd_save_code_module` saves a reusable C# helper (declarations only, at most 64 KiB, `requires` other modules, up to 32 modules and 256 KiB resolved) after a compile-only check on Navisworks; `nwd_list_code_modules` lists them with hash, signatures and `dependency_status`; `nwd_delete_code_module` removes one (`MODULE_IN_USE` while another module requires it). `nwd_send_code` takes `modules`: the gateway resolves them with their dependencies and sends their source with the script, and the plug-in checks each hash again and compiles them together. Optional `expected_hash` on save and delete refuses a stale change with `MODULE_CONFLICT` and changes nothing. Module names, limits and revision hashes match rvt-mcp. Credential-like source is refused (`SCRIPT_SOURCE_NOT_STORABLE`). Stored as one JSON file per module in `%LOCALAPPDATA%\Bimwright\nwd-mcp\modules`, written atomically under a cross-process lock; links and reparse points are refused.
- `compile_only` and `modules` go only to a plug-in that advertises `send_code_v2` in its descriptor. An older plug-in would ignore them and run the script, so the gateway refuses with `SCRIPT_INPUTS_UNSUPPORTED` before anything is sent. Update the server and plug-in together.
- User skills: `nwd_save_skill` and `nwd_delete_skill` keep user Markdown skills in `%LOCALAPPDATA%\Bimwright\nwd-mcp\skills\<name>\SKILL.md` (rvt-mcp rules: name and path checks, bundled skills cannot be overwritten or deleted, 96 KiB, 500-character description, 50 skills, links refused). A saved skill is served after the bundled ones in `skills/list`, `skills/get`, `resources/list` and `resources/read` with a notice that it is user-saved, and leaves them when deleted. Pasted frontmatter declaring `required_toolsets` is refused even when `name` and `description` are omitted, and on-disk `SKILL.md` files declaring `required_toolsets` are skipped rather than served.
- Visibility: `nwd_list_code_modules` is in `meta` and stays under `--read-only` and with send_code off (it reads local storage only). `nwd_save_code_module` and `nwd_delete_code_module` are in `code`, so `--disable-send-code` and `--read-only` remove them; `nwd_save_skill` and `nwd_delete_skill` are removed by `--read-only`. `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0` in Navisworks still blocks every script, including the compile check of a module save. Save and delete tools are annotated destructive (rvt-mcp values).
- Call log: module source, the source of modules sent with `nwd_send_code` and skill content are recorded as length and SHA-256; a listed module's source is left out of the logged result.

### Toast & Appearance

Brings the Navisworks toast to the rvt-mcp glass card. Update the server and plug-in together.

- The card is optical glass that rests as one row and expands on a deliberate hover. Its dock counts Success, Failed, Capture and Report; a click on a counter filters the recent results. Agent reports appear as rows, and a click on a report row opens the Reports window at that report. The expanded footer has **Pause for today** on the left and a gear on the right that opens Status and keeps the card open.
- When a new activity card opens, the resting 1-row capsule briefly shows the host identity (`nwd-mcp <year>`, without agent or PID) and rolls it upward into the latest tool name (skipped on status cards and reduced motion, cancelled immediately on hover or drag); the left status orb reflects the latest call's outcome (`✓` emerald vs `✕` crimson) while the red failed counter keeps the card's total failure count.
- **Behavior change:** a card that holds an agent report keeps the normal idle time; the extra 30 s hold is gone. A click on the card no longer opens History; use History in Status.
- Appearance: `toastTheme` is `light` (default) or `dark`; a legacy `auto` or any other value reads as light. The same setting themes the toast and the Reports window, and both follow a change at once. `toastOpacity` sets the glass opacity, 50-100 % in 2 % steps (default 80 %). Status has an Appearance choice and a Glass opacity slider that previews while it moves and saves when released. A failed save shows an error and keeps the file unchanged.
- New read-only **Reports** window over the reports the server saves in `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports`: list by day, Open document or All documents filter, detail with the Markdown body and the recorded writes, Copy text, and Delete with a confirm step. It has no item or 3D links. Open it from **Reports** in Status or from a report row. Its size, place, view mode and text size are saved as `reportsWindow`. `nwd_report_task_result` now saves the report before it shows the card and sends its `report_id` to the plug-in; an older plug-in ignores it.
- The Reports window does less work on a large report folder. A reload reads only reports that are new or changed since the last load. A report file over 8 MiB is skipped. A hidden window no longer reloads on every new report; it reloads once when shown again. A reload no longer waits forever when Navisworks shuts down during it.
- **Behavior change:** dragging is on by default (`toastDragEnabled` is `true` unless the file sets `false`). A drag that loses the mouse capture or misses the mouse-up keeps the new place. While dragging, the card is not replaced, parked or resized, does not animate and stops its hover timers; a bottom-anchored card no longer jumps when its rows collapse.
- The card can be dragged to any monitor, including mixed DPI and monitors left of or above the main one. A card on a monitor that was unplugged comes back inside the nearest work area.
- Leaving the expanded card always collapses it, also when Windows misses the mouse-leave; the shadow margin no longer takes the hover.
- Captures sit in a 156 px slot with a thin rounded frame and no side bars; the card stays 324 px wide.
- CI runs the WPF toast harness (`tests/Bimwright.Nwd.Toast.Tests`) in a new `toast-wpf` job, required by `ci-ok`.
- Harden `ToastContentBuilder` with type-checked JSON field reads and defensive fallback so tools returning structured objects in fields such as `summary` or `message` never throw `InvalidCastException` during toast rendering, and reject/mask raw prefixed provider tokens (`AKIA`/`ASIA` AWS keys, `gh[pousr]_`/`github_pat_` GitHub tokens, and PEM private key headers) in code-module persistence checks and `SecretMasker`.

### Report sharing

- The Reports window can **Share** a report as a `.bwreport` file (sender, optional note) and **Import** such files, by button or drag and drop: up to 20 files at a time, 2 MiB each. Shared files keep only the agent-written body (omitting the adapter-appended `Recorded writes` section and raw `calls[]`), derive normalized document match names without local directories/tokens, set `source` and `changes` to `null` and `links` to `[]`, and mask structured credentials (`SecretMasker.MaskStructured`) in summary, body, sender and note. A file from another bimwright product, a newer format, or one that fails the report limits is refused and changes nothing. Imported reports live under `reports\imported\` (at most 200), show `Shared` / `From` chips and the plain-text sender note, match the active model by normalized filename for the **Open document** filter, and are never read by `nwd_get_report_history` or deleted by server `Prune()`. Navisworks reports do not carry element deep links in v1, so no rebind skill is added. See [docs/host-ui.md](docs/host-ui.md).

### History: Activities tab

- Redesign the History **Activities** tab ([#37](https://github.com/bimwright/nwd-mcp/pull/37)), as in rvt-mcp: commands are grouped into bursts, and each call shows WHAT (the tool's full description), INPUT (highlighted C# for `nwd_send_code`, typed parameters, baked-tool view), RUN (status, duration, estimated tokens, input and output sizes) and OUTPUT (highlighted JSON, a Table view for row arrays and the local spill receipt). It replaces the previous toast History window.
- A call that times out is now recorded as `TIMEOUT` in History and in the call log.
- History opens only spill files inside the local spill folder (no UNC, relative, out-of-root or reparse paths).

### Argument validation, queries, scripting, and UI

- Add `ToolArgumentGuard` (`BW-ARGS-001` + `rvt-mcp v2.5.3` strict mode): reject missing required fields and unknown arguments on every non-read-only tool (including `nwd_send_code`) and on safety/scope keys (`discardChanges`, `maxDepth`, `maxItems`, `limit`, `hide`, `mode`, `rebind`, `verify`, `select`, `exact`, `output`, `result_contract`, `check_updates`) with `INVALID_ARGUMENT`, `did_you_mean` hints, and key-only call-log redaction (`A9`); attach `_ignored_arguments` for ordinary extra keys on read-only tools.
- Align agent-facing parameter names in tool descriptions, `ServerInstructions`, `ToolBakerWriteTools`, and `ResponseSizePolicy` with the actual MCP schema (`discardChanges`, `maxDepth`, `maxItems`, `itemIds`, `setId`, `paramsJson`) without changing parameter schemas.
- Cache `MetadataReference` instances by `(path, LastWriteTimeUtc, Length)` in `ScriptReferences` to avoid re-reading every loaded assembly on each `nwd_send_code` call, enforce both `100,000`-node and `64`-level nesting depth caps during `ScriptResultToken` serialization and `JToken` validation, and convert malformed or over-depth wire responses in `PluginClient` into structured `API_ERROR` failures.
- Validate `nwd_find_items` and `nwd_select_items_by_search` filter JSON cleanly (`INVALID_ARGUMENT` on malformed JSON) and reject empty `value` on `contains`, `startsWith`, and `endsWith` while keeping empty `value` valid for `equals`.
- Add `units` (`doc.Units`) to `nwd_get_document_info`.
- `nwd_open_file` and `nwd_import_model` accept only `.nwd`, `.nwf`, `.nwc` and the CAD and scan types the Navisworks help lists, and refuse `.txt` and `.asc` (Navisworks reads them as ASCII laser scans; a plain text file left a dialog open and the call waiting 5 minutes). Other types return `INVALID_ARGUMENT` with the accepted list.
- `nwd_open_file` and `nwd_import_model` refuse an empty (0-byte) file with `INVALID_ARGUMENT` before Navisworks reads it. Their descriptions say that a file Navisworks cannot read can leave a dialog open (seen with a text file: the call waited its full 5 minutes).
- Add update-notice window with release notes, smooth scrollbar, and a 30-minute cooldown check when opening History or Status ([#20](https://github.com/bimwright/nwd-mcp/pull/20)).
- A toast card that slides to another corner now always stops in its place. When the last frames of the slide were not drawn (for example while Navisworks was busy), the card stayed where the last drawn frame left it until the next update moved it. Same fix as bimwright/rvt-mcp#136.

### Start-up settings

- An invalid start-up setting (for example a `--target` selector, a config file that is not valid JSON, or response limits out of order) now prints one line, `nwd-mcp: cannot start: <reason>`, to stderr and exits with code `2`, instead of ending with an unhandled exception and a stack trace (BW-TARGET-001 §6.1).
- **Behavior change:** a flag that takes a value (`--config`, `--toolsets`, `--target`, `--timeout-ms`, the byte limits, `--spill-retention-hours`) must be followed by one. The next flag is no longer taken as its value: `--timeout-ms --read-only` used to start a writable gateway. `--timeout-ms` and the byte limits require an integer; an invalid `--spill-retention-hours` value still falls back to 36.
- **Behavior change:** an unknown or malformed option refuses to start and names the option to use. `--read-only=true`, `--READ-ONLY` and `-read-only` used to be ignored and start a writable gateway. Values go in the next argument (`--read-only true`). `--help` (`-h`) now lists the options and exits `0` without starting MCP; the installer's start check relies on it.
- **Behavior change:** invalid environment and config values refuse to start instead of being ignored. Gateway boolean variables accept `1/true/yes/on` and `0/false/no/off`; `BIMWRIGHT_NWD_READ_ONLY=garbage` used to mean false. Integer variables must be integers. A `--config` path that does not exist, an unknown or wrongly cased key (`readonly`), or a value of the wrong type is an error that names the key. `BIMWRIGHT_NWD_SPILL_RETENTION_HOURS` and `spillRetentionHours` still fall back to 36.
- **Behavior change:** an argument no option takes refuses to start. `--enable-send-code false` used to turn send_code on, because the flag takes no value and `false` was ignored; only `--read-only` takes `true` or `false`.
- **Behavior change:** a toolset list (`--toolsets`, `BIMWRIGHT_NWD_TOOLSETS` or `toolsets`) that names no known toolset refuses to start and lists the known ones; `--toolsets querry` used to start a gateway with no tools. Unknown names next to a known one are still dropped, as in the other bimwright gateways. A list that leaves no tools in read-only mode (`--read-only --toolsets code`) also refuses to start and names the toolsets that have read-only tools.
- A zero or negative `timeoutMs` refuses to start; it used to start and fail every call with `INVALID_ARGUMENT`.
- An empty target selector is invalid (BW-TARGET-001 §6.1 has no empty form): `nwd_switch_target` with `""`, a blank string or JSON `null` returns `INVALID_TARGET_SELECTOR` with MCP `isError=true` instead of switching as `auto`; nothing is sent to Navisworks and the binding is unchanged. `{"targetId": null}` used to select the instance as `auto` and, with `verify=true`, confirm its document. `--target ""` or `"target": ""` refuses to start. Start-up with no selector is still `auto`, and an empty `BIMWRIGHT_NWD_TARGET` still counts as unset.

### Targeting and tool errors

- When `nwd_switch_target` is not registered (under `--read-only`, or when `--toolsets` leaves out `meta`), `AMBIGUOUS_TARGET`, `TARGET_LOST` and `TARGET_CHANGED` no longer tell the agent to call it: they say to restart the gateway with `--target pid:<n>`, and `recommended_next_tool` is `nwd_list_available_targets` when that tool is registered, otherwise null (family contract D10).
- `nwd_open_file` with unsaved changes (`DOCUMENT_MODIFIED`) now says to save in Navisworks or pass `discardChanges=true`; it named `discard_changes`, which the argument guard refuses. The READMEs and `docs/tools.md` name `discardChanges` too.
- `nwd_get_model_tree`, `nwd_batch_get_properties`, `nwd_find_items` and `nwd_find_items_by_name` refuse `maxItems` below 1 (and `nwd_get_model_tree` a negative `maxDepth`) with `INVALID_ARGUMENT`; `maxItems: 0` used to return an empty result that read as "nothing matched". A result cut by `maxItems` now carries `truncated: "max_items"`, next to the existing `"deadline"`; an `output=file` receipt repeats it.
- `nwd_hide_items` and `nwd_batch_get_properties` list requested ids that match no item in `not_found`; they used to drop them without a word. `nwd_hide_items` counts an id given twice once in `hidden_count`. An `output=file` receipt gives `not_found_count`.
- Item ids are read strictly. `0::3`, ` 0:6`, `+0:6` and `0:06` used to name real items and `0` named a model root; `nwd_get_item_properties`, `nwd_batch_get_properties` and `nwd_hide_items` now refuse them with `INVALID_ARGUMENT` (a model root is `0:`, as the tools return it).
- `nwd_goto_viewpoint` on a viewpoint folder or animation says so instead of "not found". `nwd_save_viewpoint` refuses a blank name before calling Navisworks (a name of spaces used to save a viewpoint without a visible name). When several saved items share a `path:` identifier, the error says to use their `id:` values, or to rename one in Navisworks when they have none, instead of pointing back to the path that failed.
- A spill receipt (`output=file`, or an auto-spill) no longer carries `_response_warning`; a large receipt was told to "use output=file", which had produced it.
- `nwd_switch_target` with `verify=true` returns a `binding` object read after the document was confirmed; it said `document_confirmed: false` next to the top-level `document_confirmed: true`.
- **Behavior change:** `nwd_switch_target` with `verify=true` moves the binding only once the document open in the named instance is confirmed. When that instance cannot be verified (unreachable, `PAIRING_REQUIRED`, a refused health check, `HOST_BUSY`, `TIMEOUT`, `TARGET_INTERRUPTED`), the binding stays exactly as it was, with its confirmed document and generation, and later commands still go to it; the refusal ends with "The binding was not changed." and every refused switch returns the unchanged `binding`. The switch used to bind the new instance before verifying it, so a failed verification left the gateway on that instance with no confirmed document (family contract FC-TGT-01).
- Timestamps from Navisworks come back as sent. The gateway read the plug-in reply (and a result it adds `_response_warning` or `_ignored_arguments` to, or spills) with Newtonsoft's default date handling, so an ISO value with an offset, such as `"2026-12-10T01:02:03.4567890+00:00"` from the health check, came back in the gateway's local time and trailing zeros were dropped.
- `nwd_get_report_history` returns a report as it was sent. A summary or body that was an ISO date string came back reformatted (`2026-12-10T05:00:00.000Z` as `2026-12-10T05:00:00Z`), and such a body was listed with `has_body: false`.
- `DOCUMENT_UNCONFIRMED` and `DOCUMENT_CHANGED` name the Navisworks process to confirm, for example `nwd_switch_target("pid:1234", verify=true)`, instead of `pid:<n>`.
- `TARGET_REBIND_REQUIRED` says the current instance "was confirmed with nwd_switch_target"; it said "selected explicitly" also when a year selector had chosen it.
- Tool descriptions say what the tools do: `nwd_list_sets` and `nwd_list_viewpoints` include nested folders, `nwd_execute_search_set` also takes a selection set, `nwd_list_recent_files` clamps `limit` to 1-50, property values are text (`Boolean:False` for a typed value), and `nwd_list_bake_suggestions` does not create suggestions yet because this version records no tool usage. `docs/tools.md` and `docs/toolbaker.md` match.
- `nwd_find_items` and `nwd_select_items_by_search` accept one filter object or a non-empty array of filter objects; anything else returns `INVALID_ARGUMENT` before anything is sent to Navisworks. A string, a list with non-objects or an empty list used to search with no condition: `find_items` returned nothing and `select_items_by_search` cleared the selection.
- **Behavior change:** a filter key other than `category`, `property`, `operator` and `value` returns `INVALID_ARGUMENT` and names the right key when only the case differs (`Value`). Unknown keys used to be ignored, so `{"op":"equals",...}` searched with `contains`.
- Task reports are no longer lost when the report file is briefly held open by another reader: replacing the report file now retries up to five times on a transient sharing or access error.

### Call log

- The gateway call log (`nwd-mcp-calls.jsonl`) records the tool's result text instead of the MCP result encoded around it a second time. With that double encoding the path patterns kept folder and file names of escaped drive and UNC paths, and a JSON `password` value was logged in clear (also in v2.5.2).
- A masked JSON secret keeps its key (`"password":"***"`), so the logged result stays valid JSON; it used to replace the whole pair. Connection-string `Password=` and `Pwd=` values are masked too. Agent-facing errors use the same redaction.
- A logged value that is cut at its limit now ends with `…[truncated, N chars]`.

### ToolBaker

- `nwd_create_bake_issue_draft` redacts credentials (`sk-`, `Bearer`, `api_key`/`password`/`token`/`secret` assignments and JSON fields), URLs, Windows and UNC paths, and `.nwd`/`.nwf`/`.nwc` filenames from the suggestion title, description, and payload while keeping suggestion metadata (`id`, `source`, `score`, `tool`) intact.
- `nwd_accept_bake_suggestion` on a suggestion that is already accepted or archived returns `invalid_state` and bakes nothing; it used to compile a second tool from it. Dismiss already had this rule.
- **Behavior change:** `nwd_accept_bake_suggestion` and `nwd_import_model` now advertise `destructiveHint=true`. Besides adding the baked tool, `nwd_accept_bake_suggestion` overwrites the suggestion's state with accepted, which takes the suggestion off `nwd_list_bake_suggestions` for good; no tool undoes this. `nwd_import_model` changes the open document (`mode=merge` combines the file with the models already open), not the file on disk; reopening the saved file with `nwd_open_file(discardChanges=true)` undoes it, together with every other unsaved change. A tool that deletes or overwrites existing data is now marked destructive even when the change can be undone (BW-PERM-001); the other annotations are unchanged, and `nwd_send_code` still carries none, which MCP clients treat as destructive. MCP clients may ask for confirmation more often. Their descriptions, `docs/tools.md` and `docs/safety.md` say so.

### Dependencies, CI, and documentation

- Update `Microsoft.Data.Sqlite` `8.0.11 -> 8.0.34`, `Newtonsoft.Json` `13.0.3 -> 13.0.4` in the gateway and tests, `Microsoft.CodeAnalysis.CSharp.Scripting` `4.8.0 -> 4.13.0`, `xunit` `2.6.2 -> 2.9.3`, `xunit.runner.visualstudio` `2.5.4 -> 2.8.2`, `coverlet.collector` `6.0.0 -> 6.0.4`, and `Microsoft.NET.Test.Sdk` `17.8.0 -> 17.14.2`.
- The plug-ins stay on `Newtonsoft.Json` 13.0.3: Navisworks 2025 loads its own 13.0.3 copy, and plug-ins built against 13.0.4 ended Navisworks 2025 with `MissingMethodException` on the first command. Dependabot no longer bumps Newtonsoft.Json.
- Restore `Bimwright.Nwd.Toast.Tests` build with a host-boundary stub for `UpdateNoticeCoordinator`.
- Standardize multilingual READMEs and modular docs to `BW-DOC-001` ([#21](https://github.com/bimwright/nwd-mcp/pull/21)), update `SECURITY.md` for Private Vulnerability Reporting and current hardening ([#22](https://github.com/bimwright/nwd-mcp/pull/22)), add Dependabot configuration ([#23](https://github.com/bimwright/nwd-mcp/pull/23), [#24](https://github.com/bimwright/nwd-mcp/pull/24), [#26](https://github.com/bimwright/nwd-mcp/pull/26)), and harden CI workflow permissions and timeouts ([#28](https://github.com/bimwright/nwd-mcp/pull/28)).

### Credits

- Security audit: [@hakun96](https://github.com/hakun96) for the private security report on `rvt-mcp` that informed the cross-family hardening synchronized in this release.

## v2.5.2 - 2026-11-26

This release begins an ongoing MCP gateway upgrade focused on cleaner server instructions, tool discovery, and client compatibility.

### Fixed
- An MCP client that runs the gateway inside a Windows AppContainer sandbox (for example Codex Desktop, rvt-mcp#71) no longer gets a silent empty target list or `NO_TARGET`. When the gateway's process token is an AppContainer, or LocalApplicationData resolves under `\Packages\<package>\AC`, and no live Navisworks is found, calls that needed a target return `CLIENT_SANDBOXED` (command not sent), `nwd_list_available_targets` returns `{ "targets": [], "sandbox": {...}, "note": "..." }`, and `nwd_health_check` adds a `sandbox` object (`detected`, `kind`, `evidence`, `data_dir`). The message explains that the sandbox protects the computer, that a person must choose to let this one server run outside it (a per-server exception first), and that agents must not try to bypass it. Outside a sandbox nothing changes; when targets are found inside one, only health's `sandbox` object is added (family contract FC-TGT-07).
- The server instructions were 4,926 characters, so Claude Code (which cuts them at 4,096) never saw the large-result note or the closing **Safety & permissions** block. They are now under 2,048 UTF-8 bytes, in the order product keywords, target -> health -> report, tool index, Safety & permissions. Detail for one tool moved into that tool's description: update-check handling into `nwd_health_check`, target error codes and confirmation into `nwd_switch_target`, the conditional confirmation move into `nwd_open_file` and `nwd_import_model`; `output=file` descriptions now match the 36-hour spill retention default, and `nwd_send_code` already carried its detail. Startup and report tools (`nwd_health_check`, `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`) now set `_meta["anthropic/alwaysLoad"]: true` and `_meta["antigravity/alwaysLoad"]: true` when registered (`nwd_send_code` never does). Tests cap the instructions at 2,048 UTF-8 bytes, every tool description at 4,096 characters/bytes, and every parameter description at 2,048 UTF-8 bytes.

## v2.5.1 - 2026-11-23

Version numbers now follow the shared release number of the four bimwright gateways (rvt-mcp, dwg-mcp, nwd-mcp, ipt-mcp). The jump from v1.1.0 to v2.5.1 does not mark breaking changes; the entries below list what changed since v1.1.0.

### Added
- The toast title names the agent of the latest call from its MCP client name: `nwd-mcp 2025 · Claude` (Claude, Codex, Cline, Cursor, Windsurf, Antigravity, Gemini, Copilot, VS Code; any other client shows its own name, cleaned and capped at 20 characters). The gateway sends the name with every command as `client_name`; it is display text only. Update the gateway and plug-in together; an older gateway leaves the name out.
- The Navisworks process ID (`· PID 12345`) is laid out in the title and fades in when you point at the card, with or without branding.
- **Pause for today**: a button at the foot of the expanded card and a switch in Status hide every card, errors included, in every Navisworks on this computer until local midnight. On the card it turns into **Resume**, so a mis-click is undone at once. **Toasts** on the ribbon and turning toasts on end the pause. The choice is saved as the local date in `toastSnoozedDate`; while paused, `nwd_report_task_result` returns `toast_shown: false`.
- `BIMWRIGHT_KEEP_ALL_LOGS=1` (also `true`, `yes`, `on`) keeps every call log and saved report, for development machines. Set it for the gateway and for Navisworks: call logs still rotate to new timestamped archives, but nothing is pruned by age, by the 100 MiB group budget or by the 500-report cap. It does not turn recording on or change what is recorded. Spill files, ToolBaker data and target descriptors keep their own cleanup. The gateway writes one line to stderr at startup when it is on. Unset, user machines keep the current limits.

### Fixed
- `install.ps1` no longer fails when an MCP client still runs the installed `nwd-mcp.exe`. The new server is moved into `server\current` as before; the previous copy is kept whole in `server\current.backup-<id>` while its exe is in use, reported as `In use  : <path> - restart MCP clients; removed at next install`, and the script exits 0. Before, it exited 1 after the swap and deleted the other files (such as `e_sqlite3.dll`) from under the running server. Each install removes earlier `current.backup-*` folders that are no longer in use. A failed swap now restores the previous server under PowerShell 7 too, where a locked file could leave `current` half-moved.
- `uninstall.ps1 -WhatIf` previewed nothing and really uninstalled: it removed the add-in bundle, `server\` and `spill\`. `-WhatIf` and `-Confirm` now reach `install.ps1 -Uninstall`, and a failed uninstall exits non-zero.
- `nwd_send_code` errors now match rvt-mcp: a compile error lists the first 20 diagnostics and a runtime error gives the cause's type and message (behind aggregate, invocation and type-initializer wrappers), both with Windows paths and secrets masked. Before, a runtime error returned the full exception text with its stack trace, and compile errors were neither capped nor masked.
- Call logs (`nwd-mcp-calls.jsonl` and `mcp-calls.jsonl`) mask secrets and Windows paths in `error` and `result`, and keep `nwd_send_code` `data` only as its byte count and SHA-256, as rvt-mcp does. Before, results, errors and script data were stored as returned.
- An auto-spilled `nwd_send_code` result reports `mutation_applied: null` (rvt-mcp parity): the script may or may not have changed the model.
- The `nwd_send_code` description lists the default imports, shows how to batch edits with `doc.BeginTransaction(...)` and `Commit()`, says that Navisworks cannot roll a transaction back, and says how errors come back.

## v1.1.0 - 2026-11-16

First release since v1.0.0. It also ships the v1.0.1 changes below, which were never published on their own.

### Fixed
- After `nwd_import_model` appended or merged into a saved file, every later write was refused with `DOCUMENT_CHANGED`: Navisworks clears the file name ("Untitled"), which the plug-in reads as a new document. A successful import into the confirmed document now moves the confirmation to it, as `nwd_open_file` does. Found by the v1.1.0 release benchmark.
- `nwd_send_code` no longer fails every compile with CS0009 when a loaded DLL's metadata cannot be read (rvt-mcp #38): such references are left out and listed in `skipped_references`.
- Call logs are bounded: files rotate before an append would exceed 5 MiB, and each filename group keeps at most 100 MiB for 30 days. Gateway and plug-in startup apply retention even when recording is off; append, rotation and pruning share a cross-process lock and never fall back to unbounded writing.
- Local transport is bounded: up to 32 TCP connections, 10 MiB request envelopes (rejected by the gateway before connecting), 120-second idle/incomplete frames and a 30-second response write deadline; file operations keep their 300-second timeout. Stopping the plug-in closes its listener and connected sockets, cancels queued work that has not started, and cannot republish or delete a replacement target. See [local transport limits](README.md#local-transport-limits).
- Empty-document camera reads guard `HasFocalDistance` and return `focal_distance: null` instead of throwing.
- Saved viewpoint/set names containing literal `/` now round-trip. Lists retain `name` and add `id` and `path`; consumers accept these identifiers. Escaped paths start with `path:/`, encode `~` as `~0` and `/` within a segment as `~1`. GUID-less SDK items use the escaped path as their ID. Legacy unambiguous names/paths still work; ambiguous names fail rather than silently selecting the first match.
- Active ToolBaker lists exclude accepted/archived/permanently dismissed suggestions and current snoozes. Dismiss persists a UTC deadline exactly 30 days ahead, reports it, and repeated snooze calls do not extend it. Expired snoozes become effectively open without mutating data during a read-only listing. Legacy dismissed rows without a deadline stay hidden.

### Added
- Tool-call logging is off by default and controlled by `--enable-call-log` / `--disable-call-log` (CLI overrides `BIMWRIGHT_NWD_ENABLE_CALL_LOG` and server JSON `enableCallLog`). The gateway records every MCP call, including local tools and failures, in `nwd-mcp-calls.jsonl`; each forwarded request overrides the matching plug-in's `mcp-calls.jsonl` recording without changing saved host settings. Legacy gateways keep the host toggle fallback. `send_code` parameters retain only script length and SHA-256. The MCPB source profile adds a false-default `call_log` setting; no new bundle is published by this change.
- `nwd_health_check` now reports loaded server/plugin runtime identities, versions, build ids and version/revision alignment. Host failure preserves the running server identity; legacy plugins without identity report unknown evidence. Disk hashes are explicitly scoped to identity capture, not loaded memory or publisher verification.
- Optional `check_updates` (offline by default; recommended once at session start) compares both components with one official stable release and tag revision using a shared 5-second budget and bounded responses. Missing evidence/failures remain unknown. Notifications distinguish new releases, revision review, unverified identity, external lookup failure and informational newer local versions. `protected_components`/reasons and separate `unobserved_components` prevent unsafe full-bundle proposals. Only `update_guidance.mode=prepare_update` with `bundle_update_proposal_allowed=true` returns installation steps and requests authorization; other modes only check/report/review. Health never downloads packages, installs, saves/closes documents or restarts anything.
- Full informational version in `initialize.serverInfo`, per-process health tool runtime metadata in `tools/list`, and `client_verification` evidence for reconnect/cache checks. The server cannot itself verify a client catalog refresh. Health remains available in read-only mode; its open-world annotation is true for the optional GitHub lookup. Tool counts and existing no-argument calls are unchanged.
- Version/revision assembly attributes enabled for all six plugin shells, plus runtime, release comparison and stdio protocol regression tests.
- Response guard settings (family release checklist, rvt-mcp names). `--disable-response-guard` / `--enable-response-guard` (default on; `BIMWRIGHT_NWD_ENABLE_RESPONSE_GUARD`, JSON `enableResponseGuard`) and `--response-warn-bytes`, `--response-strong-warn-bytes`, `--response-budget-bytes` (env `BIMWRIGHT_NWD_RESPONSE_*_BYTES`, JSON `responseWarnBytes`, `responseStrongWarnBytes`, `responseBudgetBytes`; defaults 64 KiB / 256 KiB / 1 MiB). With the guard off there are no warnings and the budget becomes the transport cap `--max-response-bytes`, which stays active.
- `--spill-retention-hours <n>` (1–8760, `BIMWRIGHT_NWD_SPILL_RETENTION_HOURS`, JSON `spillRetentionHours`); a missing or invalid value uses 36.
- The client setup package script writes `<zip>.sha256` (`<hash>  <file name>`) next to the ZIP for the GitHub Release.
- `nwd_send_code` takes `data` (one JSON value; the script reads it as `data["key"]`, a Newtonsoft JToken) and `result_contract` (`legacy` default, or `task_v1`: the script returns `McpTaskResult.Pass(value)` or `McpTaskResult.Fail(code, message, details?)`, the response carries `_task{contract, status, error}`, a failed or missing result sets `ok=false` with `TASK_RESULT_REQUIRED`). rvt-mcp / ipt-mcp parity. Invalid `data` or contract is refused before anything is sent. Only scripts that receive `data` get the variable, and compile errors keep the caller's line numbers.
- `nwd_send_code` returns objects as JSON (ipt-mcp parity): anonymous objects, POCOs, dictionaries and lists in `result` are JSON objects and arrays instead of their `ToString()` text; enums stay names. A return value that contains a Navisworks API object sets `ok=false` with a hint to return a DTO, because such objects reach the whole model tree.
- `nwd_report_task_result` and `nwd_get_report_history` (family contract FC-RPT-01..05, `meta` toolset, read-only). A report shows a card on the Navisworks toast and is saved under `%LOCALAPPDATA%\Bimwright\nwd-mcp\reports` (newest 500 kept) with the write tools run since the previous report, also when Navisworks is not reachable (`toast_shown=false`). Responses of document writes carry `_report` until the agent reports; scripts and baked tools get one conditional reminder. The plug-in answers reports off the UI thread, so a report arrives while Navisworks is busy. Default surface 35 tools, read-only 25.
- Document confirmation before writes (family contract FC-DOC-01..06, FC-PAIR-01..03, capability `document_target_v1`). Writes run only on the document confirmed with the new `nwd_switch_target(..., verify=true)`, which reads the open document with one health check. Before: a write went to whatever file was open, even one the user had opened after the agent looked.
  - Until a document is confirmed, writes return `TARGET_UNCONFIRMED` and are not sent. A new binding starts unconfirmed; selecting the same instance again keeps the confirmation.
  - The plug-in checks again on the Navisworks UI thread right before the handler: another file open now returns `DOCUMENT_CHANGED` and the command does not start.
  - `nwd_open_file` moves the confirmation to the file it opens, if the confirmed file was still open when it started.
  - A server and plug-in from different releases return `PAIRING_REQUIRED` for writes, in both directions. Reads work. `nwd_goto_viewpoint`, `nwd_clear_selection`, `nwd_select_items_by_search` and installing a baked tool (`nwd_accept_bake_suggestion`) need no confirmation.
  - `nwd_get_current_target` and `nwd_switch_target` report `document_confirmed`, `confirmed_document_id` and `confirmed_document_title`. Plug-in responses carry `document_id` / `document_title`, and descriptors list `capabilities`.

### Changed
- Plug-ins for every Navisworks year build without Navisworks installed: each shell compiles against that year's Autodesk-signed API reference assemblies from the `Speckle.Navisworks.API` NuGet package, compile-time only, so they are never copied to the output or the bundle. The setup ZIP now carries all six years (2022–2027), and CI builds each year. The 2022–2024 and 2026–2027 shells also gained the `IsExternalInit` polyfill and the correct `Autodesk.Navisworks.Controls` reference, which they lacked since the 2025 fix. Only Navisworks Manage 2025 has been run live; the other years are build-verified against their real API but not yet tested in Navisworks.
- `nwd_execute_search_set(select=true)` selects the matches in read-only mode too: selection is transient UI state, like `nwd_select_items_by_search` and `nwd_clear_selection` (family contract D11). The gateway no longer forces `select=false` or sends `read_only_enforced`; the plug-in still honours that flag from an older gateway.
- Busy Navisworks returns `HOST_BUSY` (family contract FC-BUSY-01..05, ipt-mcp parity). A modal dialog waiting for the user refuses commands before they are queued, and again on the UI thread, because a dialog's message loop runs queued work. A command the UI thread did not start by its start deadline (timeout minus 2 s) is abandoned and never runs later. Both say the command was not started. `TIMEOUT` now only means a started command with an unknown outcome; the plug-in answers it 1 s before the gateway gives up. `nwd_health_check` answers from the transport thread while Navisworks is busy (`host_busy`, `busy_reason`, `answered_without_ui_thread`), and `nwd_switch_target(verify=true)` then returns `HOST_BUSY` instead of confirming nothing.
- `--read-only` filters tools by their read-only annotation instead of dropping whole toolsets: 23 tools instead of 21. `nwd_goto_viewpoint`, `nwd_clear_selection` and `nwd_select_items_by_search` are now available (they change the view or selection, not the model), and `nwd_switch_target` is removed (family contract D10/D11); pin the target with `--target pid:<n>`.
- Target binding (family contract FC-TGT-01..06). The gateway binds to one Navisworks instance identified by PID and process start time, and never falls through to another one. Before: with no choice it took the newest heartbeat, and a bound instance that exited was silently replaced by another live one, so writes could reach the wrong Navisworks.
  - With two or more matching instances and no choice, commands return `AMBIGUOUS_TARGET` with the candidates instead of picking one.
  - When the bound instance exits: `TARGET_LOST` (explicit choice), `TARGET_CHANGED` (one other instance, proposed but not selected), `AMBIGUOUS_TARGET` or `NO_TARGET`. The command is not sent, and the binding stays lost until `nwd_switch_target` confirms a target. A reused PID is detected by its start time.
  - `nwd_switch_target` accepts `pid:<n>`, `id:<target_id>`, a bare `navis-…` id, a year 2022–2027 or `auto` (also for `--target` / `BIMWRIGHT_NWD_TARGET`, where an invalid selector stops the server). R-codes and malformed selectors return `INVALID_TARGET_SELECTOR`. A year or `auto` never moves an existing binding (`TARGET_REBIND_REQUIRED`); leaving a live, explicitly selected instance needs the new `rebind=true`. Refusals return `{ok:false, error:{code, message, target}}` instead of `{ok:false}`.
  - `nwd_get_current_target` no longer selects a target; it reports `binding`, `binding_state`, `generation`, `bound_pid`, `window_title`, `next_target_id` and `confirmation_required` next to the old fields. `nwd_list_available_targets` adds `target_id`, `host_year`, `pid`, `process_start_utc`, `identity_verified`, `window_title`, `is_current` and `last_heartbeat_utc`.
  - The first selection becomes the binding only once its first request is written; a failed first connect returns `TARGET_UNAVAILABLE` and keeps the state `none`, so an instance opened later is still a first selection, not `TARGET_LOST`.
  - Every tool call pins the binding generation on arrival; a call that was pending across a switch is not sent (`TARGET_CHANGED`). A call that arrived before any binding may go only to the first binding; if the binding moved since, it is not sent either. A connection that closes after the command was written returns `TARGET_INTERRUPTED` (`sent: true`, `outcome: "unknown"`) instead of `TARGET_UNAVAILABLE`.
  - Failed tool results carry the target payload as `error.target` (`sent`, `outcome`, `candidates`, `recommended_next_tool`, `next_step`).
- Discovery descriptors are schema v3 (`schema_version`, `host_app`, `host_year`, `pid`, `process_start_utc`, `transport`) and keep every old field, so older gateways still read them. Liveness no longer uses the heartbeat: a descriptor is live while its process runs with the recorded start time, and the gateway deletes descriptors it has proven dead. Instances sort by year, then newest process start.
- Spill files are kept 36 hours instead of 24, and the 50-file cap is gone: age is the only reason a spill file is deleted, so the file an agent was pointed to is never removed early. With a small budget the spill receipt shrinks (preview, schema, then summary text) but always keeps the file path; before, a receipt over the budget was replaced by a generic success message without the path.
- The server refuses to start when response limits are below 1024 bytes or out of order (warn ≤ strong ≤ budget ≤ `maxResponseBytes`). A `--max-response-bytes` below the 1 MiB default budget now also needs a matching `--response-budget-bytes`.

## v1.0.1 - 2026-10-02 (not published; shipped in v1.1.0)

### Added
- Toast position controls in Status: independent horizontal/vertical alignment for four corners, opt-in title-row dragging, remembered owner-relative DIP offsets and Reset position. Changes apply/save immediately; changing corners clears offsets, disabling drag preserves them. Monitor-work-area clamping, anchored expansion with opposite-side fallback, directional enter/exit and smooth corner changes respect reduced motion. No cross-app collision coordination.
- Latest-tool and activity-row tooltips include sanitized outcome, success/failure, captured completion time and measured duration when available.
- Deliberate-hover activity preview: all outcomes in the current toast card, with tool name, compact result, success/failure and local 24-hour completion time (`HH:mm:ss`). Starts at the newest three compact, individually bordered cards; each shows a title/time line and one ellipsized result line, with the full bounded result in its tooltip. Scroll up through older calls using the thin RVT-style scrollbar. No scroll/refresh instruction footer. Virtualized rows and immutable indexed snapshots keep a growing card compact. Expands with height/fade/slide easing after a 200 ms intent delay and collapses after a short leave grace period. Incoming results append immediately while hovered: follow the latest at the bottom, preserve the scroll position while reading older calls, and resume following when returning to the bottom. A new hover after full collapse starts at the latest; interrupted collapse preserves reading position. One/two-call cards grow without clipping new rows. Independent of branding, reduced-motion aware, no focus stealing or additional call-log persistence. Summaries have bounded text lengths and redact credentials/full paths; raw requests, result JSON and script source are not retained.

### Fixed
- Script failures inside a successful transport envelope now count as Failed instead of Success in the activity card.
- Hide/show, selection and search-set results describe the actual outcome instead of a generic completion. Empty script stdout no longer hides a real result; object/array script results use a bounded summary rather than their raw contents.

## v1.0.0 - 2026-09-30

Client setup ZIP: `NwdMcp.Setup-v1.0.0-win-x64.zip` (self-contained `nwd-mcp.exe`). **Plugin year in this ZIP:** Navisworks Manage **2025**. Source still supports 2022–2027. NuGet `Bimwright.Nwd.Server` 1.0.0 is server-only (no plug-in).

### Changed
- Destructive tools now say what they change and how to undo it: `nwd_open_file` (discarding unsaved changes cannot be undone), `nwd_hide_items`, `nwd_unhide_all`, `nwd_run_baked_tool`, `nwd_dismiss_bake_suggestion`.
- The server instructions end with a **Safety & permissions** paragraph: confirm exact files or items before discarding or changing user files, and do not retry a denied call through a baked tool or `nwd_send_code`.
- The server installs at the fixed path `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe` instead of a versioned folder, matching the other bimwright gateways. Reinstalls swap the whole `current` folder so no stale files remain; earlier `server\<version>` copies are kept and reported — repoint MCP client entries to the new path.

### Added
- Response-size policy on every tool result (rvt-mcp parity, enforced server-side). Over 64 KiB adds a `_response_warning` field to the result JSON (stronger above 256 KiB); past the 1 MiB budget a read tool is rejected with `RESPONSE_TOO_LARGE`, while a completed write returns a compacted success (`ok`, `response_compacted`, `mutation_applied`) instead of a false failure. `nwd_send_code` and `nwd_run_baked_tool` report `mutation_applied: null` when the outcome is indeterminate.
- `output=file` on `nwd_get_model_tree` (JSON), `nwd_batch_get_properties` (SQLite), `nwd_find_items_by_name` (NDJSON) and `nwd_run_baked_tool` (auto-detected format) writes the full result to `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill` and returns its path, schema and a preview. `nwd_send_code` output above 1 MiB auto-spills the same way; there is no `output` parameter on it. Spill files are kept 24 hours, capped at 50, and removed on uninstall. A spill that cannot be written reports `SPILL_FAILED` with `operation_completed` rather than pretending the call failed.
- MCP tool annotations on every tool except `nwd_send_code` (`readOnlyHint`, `destructiveHint`, `idempotentHint`, `openWorldHint=false`) for Claude Code's permission auto mode, and Claude Desktop: the 23 read tools can be allowed once, while `nwd_open_file`, `nwd_hide_items`, `nwd_unhide_all`, `nwd_run_baked_tool`, and `nwd_dismiss_bake_suggestion` always ask. README **Permissions & auto mode** has the `permissions.allow` list of the read-only tools and a warning against `mcp__nwd-mcp__*`. **Migration:** no parameters or defaults changed.
- **Record** switch for every tool call, off by default. The ribbon, Status window, `recordCalls` in `nwdmcp.config.json`, and `BIMWRIGHT_NWD_RECORD_CALLS` share it. While on, calls append to `%LOCALAPPDATA%\Bimwright\nwd-mcp\mcp-calls.jsonl`. `send_code` stores length and SHA-256 instead of the script.
- `nwd_list_recent_files`, `nwd_open_file`, and `nwd_import_model`. A default launch registers every toolset (33 tools). Open refuses unsaved changes unless `discard_changes` is true. Import `append` adds a model; `merge` combines it. Open and import wait up to 5 minutes.
- Live benchmark of all 33 tools on Navisworks Manage 2025 (duration, result size, estimated tokens, size policy, spill-to-file): `docs/benchmarks/2026-09-30-navisworks-manage-2025.md`.

### Fixed
- Item ids below a model root were empty, so `nwd_get_model_tree`, `nwd_find_items`, `nwd_find_items_by_name`, and `nwd_get_current_selection` returned no usable ids and `nwd_hide_items` / `nwd_get_item_properties` could not target them. Ids now look like `0:0:6:3`, and each parent's children are numbered once per call: on a 10,717-item model, `nwd_get_model_tree` depth 6 / 5,000 nodes takes ~0.1 s and `nwd_find_items_by_name` 500 hits ~0.3 s.
- `nwd_get_model_statistics` returns `item_count`, as its description says.
- `nwd_send_code` failed on Navisworks 2025 with `TypeInitializationException` (`PerTypeValues`1`): Navisworks has no binding redirects for the Roslyn dependencies we ship. The plug-in now resolves those assemblies from its own folder. Scripts also ran on a worker thread, where the Navisworks API is not valid; they now compile off the UI thread and run on it, return the last expression as `result`, and report the full exception chain.
- A command that waited in the UI queue past the caller's timeout still ran, and long walks kept Navisworks busy after the caller gave up. Stale commands are now skipped with `TIMEOUT`, and `get_model_tree`, `find_items`, `find_items_by_name`, `batch_get_properties`, and `get_model_statistics` stop at the deadline and mark the result (`truncated: "deadline"`, `item_count_complete: false`).
- The target descriptor always reported no document: the heartbeat read the document off the UI thread. The title and path are now read on the UI thread after each command and on idle.
- When the 10 MB plug-in wire cap rejects a write command's reply, the error now says the command already ran and not to blindly retry it; the generic narrowing hint no longer names specific parameters.
- Failed tool calls (`{"ok":false,...}`) now also set the MCP `isError` flag.
- The server enforces `maxResponseBytes` on plug-in replies, and tool results are compact JSON (about half the size of the previous indented output).
- `contains`, `startsWith`, and `endsWith` filters in `nwd_find_items` and `nwd_select_items_by_search` matched nothing. They now match, case-insensitive.
- A command that reached the plug-in before a UI `SynchronizationContext` was captured ran on a worker thread and could crash Navisworks (0x80131509). It now falls back to the UI `Dispatcher` (PR #1 by @huangting2015).

## v0.1.2 - First GitHub Release

Client setup ZIP: `NwdMcp.Setup-v0.1.2-win-x64.zip` (self-contained `nwd-mcp.exe`). **Plugin year in this ZIP:** Navisworks Manage **2025** (the only Manage install on the pack machine). Source still supports 2022–2027.

### Fixed

- Navisworks 2025 API compatibility for model-tree walk and the host gate.
- Tool dispatch hardened before the public push.

### Changed

- Plugin handlers marked verified against a live Navisworks Manage session (supersedes the v0.1.1 “not live-tested” status line).
- README Install section, locale links, tool counts, and path-sanitization scope.
- Japanese and Simplified Chinese README mirrors.

## v0.1.1 - Handler Layer Completion

### Added
- **Unified ModelItem ID encoding** (`ModelItemHelper.cs`) using deterministic index-path scheme (`modelIndex:childIndex:...`) shared by every handler that produces or consumes item IDs.
- **10 plug-in handlers fully implemented** with real Navisworks .NET API calls:
  `hide_items`, `unhide_all`, `select_items_by_search`, `save_viewpoint`, `goto_viewpoint`,
  `list_viewpoints`, `get_current_viewpoint`, `list_sets`, `get_selection_set_items`, `execute_search_set`.
- **6 existing read handlers updated** to produce/consume consistent ModelItem IDs:
  `find_items`, `find_items_by_name`, `get_model_tree`, `get_item_properties`, `batch_get_properties`, `get_current_selection`.
- `walkthrough.md` documenting what is verified and what awaits live Navisworks testing.

### Changed
- `README.md` — Added "Current Status" section with honest plug-in verification status.

### Fixed
- Resolved all 6 nullable-reference warnings (`ToolCompiler.cs`, `AcceptBakeSuggestionHandler.cs`); the server now builds warning-clean in Debug and Release.
- Extracted the duplicated Navisworks search-filter logic into a shared `SearchConditionBuilder` (used by `find_items` and `select_items_by_search`).

### Removed
- `UnitTest1.cs` — Empty test template file.

### Status
- Server: 0 warnings, 0 errors (Debug + Release).
- Tests: 40 xUnit tests, all passing.
- **Plug-in handlers are written but not compiled/tested against a live Navisworks instance.**

---

## v0.1.0 - Initial Scope Release

Initial release of the Bimwright Navisworks MCP repository (`nwd-mcp`).

### Added
- **MCP gateway server** (.NET 8, stdio, `bimwright-nwd`) targeting Autodesk Navisworks Manage 2022-2027.
- **In-process desktop plug-ins** (net48, versions 2022-2027) with Localhost TCP NDJSON transport, cryptographic token authentication, and UI-thread invocation.
- **21 Navisworks Domain/Meta Commands** in Phase 1:
  - `health_check`
  - `get_document_info`
  - `get_model_statistics`
  - `get_model_tree`
  - `get_item_properties`
  - `batch_get_properties`
  - `find_items`
  - `find_items_by_name`
  - `get_current_selection`
  - `clear_selection`
  - `select_items_by_search`
  - `list_sets`
  - `get_selection_set_items`
  - `execute_search_set`
  - `list_viewpoints`
  - `get_current_viewpoint`
  - `goto_viewpoint`
  - `save_viewpoint`
  - `hide_items`
  - `unhide_all`
  - `send_code` (Roslyn dynamic C# scripting)
- **Bimwright Platform Features**:
  - ToolBaker self-evolution engine (`nwd_list_baked_tools`, `nwd_run_baked_tool`, `nwd_list_bake_suggestions`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion`, `nwd_create_bake_issue_draft`).
  - Strict read-only mode (`--read-only` or `BIMWRIGHT_NWD_READ_ONLY=1`) dropping all write toolsets and forcing safe parameter bounds (e.g. `nwd_execute_search_set select=false`).
  - Cryptographic 32-byte authentication tokens generated per session.
  - Core test suite (40 xUnit tests) verifying configuration overrides, toolset filtering, transport contracts, and registration snapshots against schema golden files.
