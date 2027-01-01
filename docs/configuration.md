# Configuration, Response Budgets, and Logging

Configuration precedence for every gateway setting is:

1. CLI flags (highest)
2. Environment variables
3. JSON config file passed via `--config <path>` (lowest)

## Gateway Switches

| Setting | CLI Flag | Environment Variable | JSON Key | Default |
|---|---|---|---|---|
| Read-only mode | `--read-only` | `BIMWRIGHT_NWD_READ_ONLY` | `readOnly` | `false` |
| Read-only mode (plug-in) | (host env only) | `BIMWRIGHT_NWD_PLUGIN_READ_ONLY` | (none) | `false` |
| C# scripting (server) | `--enable-send-code` / `--disable-send-code` | `BIMWRIGHT_NWD_ENABLE_SEND_CODE` | `enableSendCode` | `true` |
| C# scripting (plug-in) | (host env only) | `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE` | (none) | `true` (unset = on) |
| Tool-call logging | `--enable-call-log` / `--disable-call-log` | `BIMWRIGHT_NWD_ENABLE_CALL_LOG` | `enableCallLog` | `false` |
| ToolBaker (server) | `--disable-toolbaker` | `BIMWRIGHT_NWD_ENABLE_TOOLBAKER` | `enableToolBaker` | `true` |
| ToolBaker (plug-in) | (host env only) | `BIMWRIGHT_NWD_PLUGIN_ENABLE_TOOLBAKER` | (none) | `true` (unset = on) |
| Adaptive bake (server) | `--enable-adaptive-bake` / `--disable-adaptive-bake` | `BIMWRIGHT_NWD_ENABLE_ADAPTIVE_BAKE` | `enableAdaptiveBake` | `true` |
| Adaptive bake (plug-in) | (host env only) | `BIMWRIGHT_NWD_PLUGIN_ENABLE_ADAPTIVE_BAKE` | (none) | `true` (unset = on) |
| Disable GitHub update checks (server and plug-in) | `--disable-update-check` / `--enable-update-check` | `BIMWRIGHT_DISABLE_UPDATE_CHECK` | `disableUpdateCheck` | `false` |
| Toolset filter | `--toolsets <csv>` | `BIMWRIGHT_NWD_TOOLSETS` | `toolsets` | all 15 toolsets |
| Initial target | `--target <selector>` | `BIMWRIGHT_NWD_TARGET` | `target` | auto |
| Command timeout (ms) | `--timeout-ms <n>` | `BIMWRIGHT_NWD_TIMEOUT_MS` | `timeoutMs` | `30000` (must be >= `1`) |
| Transport cap (bytes) | `--max-response-bytes <n>` | `BIMWRIGHT_NWD_MAX_RESPONSE_BYTES` | `maxResponseBytes` | `10485760` (10 MiB) |
| Response guard | `--enable-response-guard` / `--disable-response-guard` | `BIMWRIGHT_NWD_ENABLE_RESPONSE_GUARD` | `enableResponseGuard` | `true` |
| Warn threshold (bytes) | `--response-warn-bytes <n>` | `BIMWRIGHT_NWD_RESPONSE_WARN_BYTES` | `responseWarnBytes` | `65536` (64 KiB) |
| Strong warn (bytes) | `--response-strong-warn-bytes <n>` | `BIMWRIGHT_NWD_RESPONSE_STRONG_WARN_BYTES` | `responseStrongWarnBytes` | `262144` (256 KiB) |
| Budget cap (bytes) | `--response-budget-bytes <n>` | `BIMWRIGHT_NWD_RESPONSE_BUDGET_BYTES` | `responseBudgetBytes` | `1048576` (1 MiB) |
| Spill retention (hours) | `--spill-retention-hours <n>` | `BIMWRIGHT_NWD_SPILL_RETENTION_HOURS` | `spillRetentionHours` | `36` (valid `1..8760`) |
| Keep all logs (dev) | (env only) | `BIMWRIGHT_KEEP_ALL_LOGS` | (none) | `false` |

Gateway boolean environment variables (`BIMWRIGHT_NWD_*`) accept `1`, `true`, `yes`, `on` and `0`, `false`, `no`, `off` (case-insensitive); an empty variable counts as unset, and any other value refuses to start. `BIMWRIGHT_KEEP_ALL_LOGS` is shared with the plug-in and keeps its own rule: the values above turn it on or off, and any other value means off. Plug-in variables (`BIMWRIGHT_NWD_PLUGIN_*`) treat `1`, `true`, `yes`, `on` as true and any other value as false.

The JSON config file accepts only the keys in the table (case-sensitive): an unknown key, a boolean that is not `true`/`false`, a number that is not an integer, `toolsets` that is not an array of strings, or a `--config` path that does not exist refuses to start.

### Start-up errors

An invalid setting stops the server before it serves MCP: it writes one line, `nwd-mcp: cannot start: <reason>`, to stderr and exits with code `2`. Examples: an unknown or malformed option (`--read-only=true`, `--READ-ONLY`; the message names the option to use), an invalid `--target` selector, a config file that is not valid JSON, response limits out of order, a value flag with no value after it (the next flag is never taken as its value), a value that is not an integer for `--timeout-ms` or a byte limit, an argument no option takes (`--enable-send-code false`: only `--read-only` takes `true`/`false`), a toolset list that names no known toolset (`--toolsets querry`; unknown names next to a known one are dropped), or one that leaves no tools in read-only mode (`--read-only --toolsets code`).

Values go in the next argument: `--read-only true`, `--timeout-ms 60000`. `nwd-mcp --help` lists the options and exits `0` without starting MCP. MCP clients usually show this line in their server log.

## Response Budgets and Output Artifacts

Tool results are compact JSON. The response-size guard is on by default:

- Above `64 KiB` (`responseWarnBytes`): adds `_response_warning` to the result.
- Above `256 KiB` (`responseStrongWarnBytes`): stronger warning.
- Above `1 MiB` (`responseBudgetBytes`): read calls fail with `RESPONSE_TOO_LARGE`; completed write calls return a compacted success summary (`response_compacted`, `mutation_applied`) instead of a false failure.
- Threshold validation: all four byte limits must be integers >= `1024` ordered `warn <= strong <= budget <= max`, or the server refuses to start.
- `--disable-response-guard` turns off warnings and the 1 MiB budget, while `--max-response-bytes` (default 10 MiB) still caps the transport frame.

### Spill to Local File (`output=file`)

Four tools accept `output=file` to write the full dataset to a local same-machine file and return its path, schema, and preview:

| Tool | Spill Format |
|---|---|
| `nwd_get_model_tree` | JSON |
| `nwd_batch_get_properties` | SQLite |
| `nwd_find_items_by_name` | NDJSON |
| `nwd_run_baked_tool` | Auto-detected |

`nwd_send_code` has no `output` parameter and automatically spills results above `1 MiB` to a local file in the same way.

Spill files are stored under `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill\` and removed on uninstall. Each file is retained for `36` hours by default (configurable `1..8760` hours; missing or invalid values fall back to `36`). Age is the only deletion rule; there is no file-count cap.

## Call Logging and Retention

Call logging is **off by default**.

- `--enable-call-log` writes every MCP tool call (including local tools and failures) to `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwd-mcp-calls.jsonl`; forwarded commands also record native outcomes in `mcp-calls.jsonl` in the same folder. The gateway log also records MCP Skills requests (`skills/list`, `skills/get`, skill reads) with the method in `tool` and only the skill count, a bundled skill URI or `(user)` for a saved user skill, the session and the client name in `params`, and MCP Tasks events (`tasks/eligible`, `tasks/create`, `tasks/dispatch`, `tasks/get`, `tasks/cancel`, `tasks/complete`, `tasks/fail`) with the task id the gateway created (any other id as `(unknown)`), the status, stage or mode, and for `tasks/eligible` the tool, protocol version, session and client name.
- `--disable-call-log` prevents creation or appending of both logs for this gateway.
- Each request carries the gateway's call-log choice to the matching plug-in, overriding `recordCalls` in the config file and `BIMWRIGHT_NWD_RECORD_CALLS` without changing those settings or other gateways. The two settings are only a fallback for old gateways that omit the choice; there is no switch for them in Navisworks.
- `send_code` log entries record `code_length` and `code_sha256` instead of script source code. The same holds for the source of modules sent with a script (`resolved_modules`), `nwd_save_code_module` source and `nwd_save_skill` content; `nwd_list_code_modules` results are logged without module source.
- Errors and results are logged with Windows, UNC, and Unix paths replaced by `<path>`, and with bearer tokens, `sk-` / `AKIA` / GitHub keys, full multiline/escaped/truncated PEM private key blocks, the values of JSON/escaped-JSON `password`/`token`/`secret`/`api_key`/`authorization` fields, unquoted `password=`/`password:` pairs, and connection-string `Password=`/`Pwd=` values replaced by `***`. The gateway log records the tool's result text (its JSON), not the MCP envelope around it. A result over 4,000 characters (an error over 2,000) is cut and ends with `…[truncated, N chars]`. See [PRIVACY.md](../PRIVACY.md) for the full local data inventory and update-check opt-out details.

Rotation and retention:

- Active log files rotate before an append would exceed `5 MiB`.
- Each filename group retains at most `100 MiB` for `30` days as unique timestamped `.jsonl` archives beside the active file.
- Gateway and plug-in startup apply retention even when recording is off; disabled recording still creates and appends nothing.
- Oversized legacy files are archived intact and subject to the same age and group budgets.
- Append, rotation, and pruning use a cross-process lock; an unwritable log never alters a tool outcome.
- Set `BIMWRIGHT_KEEP_ALL_LOGS=1` (for both gateway and Navisworks) on development machines to disable age, 100 MiB, and 500-report pruning. Files still rotate, disk usage is unbounded, and the gateway logs a one-line notice to stderr at startup. Spill files, ToolBaker data, and target descriptors keep their own cleanup.

## Transport Limits and Listener Shutdown

- The Navisworks plug-in accepts up to `32` concurrent loopback TCP connections.
- A request envelope (including parameters) may contain up to `10 MiB` of UTF-8 data; larger requests are rejected by the gateway before connecting.
- Unauthenticated connections expire after `15` seconds; authenticated idle or incomplete request frames expire after `120` seconds, and a stalled response reader hits a `30`-second write deadline. Non-JSON frames and invalid tokens close the connection immediately.
- If a client disconnects while a request is still queued waiting for the Navisworks UI thread, the queued work is abandoned and never executes late.
- Discovery and call-log locks use per-session `Local\` mutexes, and discovery files receive owner-only Windows ACLs.
- IO deadlines do not shorten a running command's timeout; file operations (`nwd_open_file`, `nwd_import_model`) keep a `300`-second timeout.
- Response frames are bounded by `maxResponseBytes` while reading, before allocating the response string.
- Stopping the plug-in closes its listener and sockets, cancels queued work that has not started, prevents the old lifetime from overwriting a replacement target descriptor, and allows already-running host work to finish.
