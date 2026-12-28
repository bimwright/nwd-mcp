# Security Policy

## Supported Versions

Security updates are provided for the latest stable release series only. Development builds must be identified by source commit and server/plugin build identity when reporting a problem.

## Threat Model

`nwd-mcp` runs locally only over `stdio` between the MCP client and `nwd-mcp.exe`, and over loopback TCP (`127.0.0.1`) NDJSON between `nwd-mcp.exe` and each in-process Navisworks Manage plug-in (`2022-2027`). The attack surface is:

- Local processes that can read the discovery files (`%LOCALAPPDATA%\Bimwright\nwd-mcp\navis-2022-*.json`..`navis-2027-*.json`). The session token does not isolate other software running as the same Windows user.
- Local processes that can connect to the local TCP port. On a shared Windows machine (Switch User, Remote Desktop Services), loopback TCP ports are machine-wide, so this includes processes of other signed-in users.
- Caller-supplied model file paths passed to `nwd_open_file` and `nwd_import_model`.
- Code executed via `nwd_send_code` or materialized by the ToolBaker engine.

## Mitigations in place

### Per-session token authentication
- Each Navisworks session generates a 32-byte cryptographic random hexadecimal token.
- The token is persisted alongside the ephemeral loopback port in the discovery file.
- Every request must include the valid token; invalid tokens receive an `UNAUTHORIZED` response and the plug-in closes the connection immediately.
- Constant-time string comparison (`TokenComparison.FixedTimeEquals`) prevents timing attacks.

### Discovery file ACL
- Discovery files are written atomically (exclusive temp file, flushed to disk) and restricted to the current Windows user SID (`FileAcl.RestrictToCurrentUser`, inheritance disabled, `FullControl` for the current user only, best-effort).
- Descriptor swaps retry transiently locked files and refuse symlinks or directory junctions.

### Input validation and transport limits
- `--target` validated: `auto`, a 4-digit calendar year (`2022-2027`), `pid:<n>`, `id:<target_id>`, or a bare `navis-<year>-<pid>` id. Legacy R-codes are rejected (`INVALID_TARGET_SELECTOR`).
- `ToolArgumentGuard` validates top-level MCP tool arguments before dispatch: missing required fields fail with `INVALID_ARGUMENT`; undeclared keys are rejected on every non-read-only tool (including `nwd_send_code`) and when matching safety/scope parameters on read-only tools, with `did_you_mean` hints and key-only call-log redaction.
- Local TCP request frame limit: `10 MiB` UTF-8 per message (enforced by byte count on both gateway and plug-in).
- Unauthenticated connections expire after `15` seconds (`PreAuthReadTimeoutMs`); authenticated idle connections expire after `120` seconds. Non-JSON frames drop the connection immediately.
- If a client disconnects while a request is still queued waiting for the Navisworks UI thread, `StartGate` abandons the queued work so it never executes late.
- Search filters in `nwd_find_items` and `nwd_select_items_by_search` validate JSON syntax and reject empty values on `contains`, `startsWith`, and `endsWith`.

### File paths supplied by the caller
- `nwd_open_file` and `nwd_import_model` validate every path through `LocalModelFile` before Navisworks touches it.
- Paths must be drive-rooted (`C:\...` or mapped drive letters). UNC (`\\server\share`, `//server/share`, `\\?\UNC\...`), device and extended (`\\.\`, `\\?\`), wildcard, control-character, trailing-dot, and alternate-data-stream (`:`) paths are rejected, preventing outbound SMB/NTLM authentication from a path argument.
- Symbolic links and directory junctions along the path are rejected (Windows Cloud Files placeholders remain allowed).
- Spill files under `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill\` refuse symbolic links and junctions on write and cleanup.

### Configuration files
- If `--config <path>` points to a JSON file that cannot be read or parsed, `nwd-mcp` fails closed on startup rather than falling back to defaults.
- Plug-in UI settings (`%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json`) store UI preferences only (toast, branding, snooze, host record fallback) and refuse to overwrite a malformed file.

### Shared-machine isolation
- Discovery and call-log locks use per-session `Local\` mutex names instead of machine-wide `Global\` names, so another Windows session cannot hold or block them.

### Secret masking
- `SecretMasker`, `ErrorSanitizer`, and `TextRedactor` strip Windows, UNC, spaced, and Unix absolute paths and redact API keys (`sk-*`, `AKIA*`/`ASIA*`, `gh[pousr]_*`/`github_pat_*`), Bearer tokens, full multiline/JSON-escaped/truncated PEM private key blocks, passwords (JSON, escaped JSON, and unquoted key-value/connection strings), and authentication tokens from errors and logs while preserving exception type names and bare extensions. See [PRIVACY.md](PRIVACY.md) for local storage and outbound update-check controls.

### Network binding
- TCP listener binds strictly to `127.0.0.1` on an OS-assigned ephemeral port (no LAN bind option).
- MCP client transport is **stdio only** (no HTTP listener).
- Because Navisworks Manage `2022-2027` plug-ins target `.NET Framework 4.8`, the server communicates over loopback TCP and does not verify which process owns the loopback port before sending the session token. The port is ephemeral and published only in the user's ACL-protected discovery file; on shared multi-user Windows hosts (RDS / Switch User), take extra care with concurrent user sessions.

### Dynamic code paths (`nwd_send_code`, ToolBaker)
- `nwd_send_code` is on by default. Turn it off with `--disable-send-code` or `BIMWRIGHT_NWD_ENABLE_SEND_CODE=0` on the server, and `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0` in the Navisworks process. Either side off blocks execution, and command names are matched case-sensitively (`Ordinal`) with defense-in-depth policy checks in `CommandDispatcher`. `--read-only` also removes the tool.
- Gateway policy flags (`--read-only`, `--disable-send-code`, `--disable-toolbaker`, `--disable-adaptive-bake`) are enforced locally before sending and forwarded per request to tighten (never relax) the plug-in session. Host environment switches (`BIMWRIGHT_NWD_PLUGIN_READ_ONLY`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_TOOLBAKER`, `BIMWRIGHT_NWD_PLUGIN_ENABLE_ADAPTIVE_BAKE`) lock down the plug-in process itself against direct same-user connections.
- ToolBaker supports only `preset` and `macro` records constrained by `BakedToolDispatchAuthorizer`'s read-only query allowlist (no startup C# compilation). Baked tool names must match `\A[a-z][a-z0-9_]{2,63}\z` and reject Windows reserved device names; `BakeCompilerPolicy` also blocks `System.Linq.Expressions`, `Queryable`/`IQueryProvider`, and Parallel LINQ.
- Platform note (`net48`): dynamic assemblies compiled by `nwd_send_code` remain loaded in the Navisworks `AppDomain` until Navisworks exits (`.NET Framework 4.8` has no collectible `AssemblyLoadContext`). `ScriptReferences` caches read metadata references across compiles, and `ScriptResultToken` bounds depth (`64`) and node count (`100,000`).
- Tool-call recording is off by default. `send_code` source is replaced with its length and SHA-256, its `data` with its byte count and SHA-256, and calls rejected by `ToolArgumentGuard` record key names only. Errors and results are redacted before writing.
- Treat `nwd_send_code` and baked tools as trusted-operator-only.

## Reporting a vulnerability

**Please do not open a public GitHub issue for security-sensitive reports.**

Report vulnerabilities privately using [GitHub Private Vulnerability Reporting](https://github.com/bimwright/nwd-mcp/security/advisories/new) (Security tab -> Report a vulnerability).

Include:
- Version and build identity (server + plugin) and Navisworks year.
- Reproduction steps.
- Impact assessment (local vs remote, auth required, user interaction).

Do not publish proof-of-concept exploits in public channels until a fix has shipped.

## Disclosure timeline

- Acknowledgement within 72 hours of report.
- Assessment + fix target within 14 days for high-severity issues (auth bypass, RCE).
- Coordinated disclosure via GitHub Security Advisory with CVE assignment where applicable.

Solo-maintained project - timelines are best-effort, not contractual.
