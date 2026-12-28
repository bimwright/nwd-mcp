# Privacy and Data Notice

`nwd-mcp` is a local-only, open-source Model Context Protocol (MCP) gateway for Autodesk Navisworks Manage 2022-2027, maintained as an independent open-source project by BIMwright.

## Summary

- **No telemetry or analytics:** `nwd-mcp` does not collect usage metrics, crash reports, license pings, account identifiers, or model contents. BIMwright operates no cloud relay or backend server for `nwd-mcp`.
- **One outbound network destination (GitHub release checks, default ON, opt-out supported):** The only outbound HTTP requests `nwd-mcp` makes go to `https://api.github.com/repos/bimwright/nwd-mcp/...` to check whether a newer stable release is available.
- **Local storage only:** Configuration, session discovery files, reports, optional call logs, spill files, ToolBaker data, and user-saved modules/skills stay under your own Windows user profile (`%LOCALAPPDATA%\Bimwright\nwd-mcp\`).
- **AI client boundary:** Any coordination/BIM model data read by `nwd-mcp` tools is returned to the MCP client (AI app) you connect. Transmission of that data to an LLM provider is controlled solely by your AI app and its provider terms.

## Outbound Network Activity

By default, `nwd-mcp` checks GitHub's public REST API for stable releases through two paths:

1. **Navisworks plug-in (`Bimwright.Nwd.Plugin`):** On Navisworks startup, sends `GET https://api.github.com/repos/bimwright/nwd-mcp/releases/latest` (`User-Agent: nwd-mcp-update-check`, no auth headers, no model or user identifiers) at most once every **24 hours**, and with a **4-hour** cooldown when you open History or Status. Failures are silent and cached in `update-check.json`.
2. **MCP server (`nwd-mcp.exe`):** Offline by default. Sends `GET https://api.github.com/repos/bimwright/nwd-mcp/releases/latest` (plus tag metadata endpoints `/git/ref/tags/<tag>` and `/git/tags/<sha>`) with `User-Agent: nwd-mcp/<version>` only when an AI client calls `nwd_health_check(check_updates=true)`.

GitHub receives the standard HTTPS connection metadata (your public IP address, request timestamp, and User-Agent header) under GitHub's own privacy statement.

### How to Disable All Update Checks

To disable GitHub release checks across **both** the MCP server and the Navisworks plug-in at the same time:

- **Shared config file (recommended):** Add `"disableUpdateCheck": true` to `%LOCALAPPDATA%\Bimwright\nwd-mcp\nwdmcp.config.json` (or in your `--config <path>` JSON file), then restart your MCP client (the plug-in reads `nwdmcp.config.json` automatically).
- **Windows environment variable:** Set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` (also accepts `true`, `yes`, or `on`) in your Windows user or system environment so both `Roamer.exe` and `nwd-mcp.exe` inherit it.
- **Server-only CLI / client env:** Pass `--disable-update-check` to `nwd-mcp.exe`, or set `BIMWRIGHT_DISABLE_UPDATE_CHECK=1` in your MCP client's server `env` block (note: MCP client `env` blocks reach the server process only, not `Roamer.exe`).

Precedence follows standard `nwd-mcp` configuration rules: **CLI** (`--disable-update-check` / `--enable-update-check`) > **environment** (`BIMWRIGHT_DISABLE_UPDATE_CHECK`) > **JSON** (`disableUpdateCheck`). When disabled, `nwd_health_check(check_updates=true)` makes no network request and reports `update.reason = "disabled_by_config"` and `update_guidance.mode = "disabled"`.

## Local Data Stored on Your PC

All runtime files live under `%LOCALAPPDATA%\Bimwright\nwd-mcp\`. None of these files are uploaded by `nwd-mcp`.

| Location | Default | What is stored | Retention and controls |
|---|---|---|---|
| `nwdmcp.config.json` | When preferences change | Plug-in UI settings (toast appearance/position, branding, snooze date, `disableUpdateCheck`, host record fallback, optional `reportsShareFrom` display name if entered in Reports Share dialog) | Kept until edited or purged |
| `navis-<year>-<pid>.json` (and legacy `navis-<year>.json`) | While Navisworks MCP is running | Local PID, loopback TCP port, process start time, per-session random auth token (ACL-restricted to current Windows user) | Removed on clean shutdown; stale files cleaned up |
| `update-check.json` | When update check is ON | Last check timestamp, latest release tag/URL, skipped version | Overwritten in place |
| `ready-shown.txt` | When toasts are ON | Local date stamp for the once-per-day ready notice | Overwritten in place |
| `nwd-mcp-calls.jsonl`, `mcp-calls.jsonl` | **OFF** | Opt-in redacted tool-call records (`--enable-call-log` / `BIMWRIGHT_NWD_ENABLE_CALL_LOG=1`); secrets, PEM blocks, and Windows/UNC/Unix paths are redacted before writing and `send_code`/module/skill source bodies are replaced with length + SHA-256 | 5 MiB rotate, 30 days / 100 MiB per group (unless `BIMWRIGHT_KEEP_ALL_LOGS=1`) |
| `reports\` | When agent sends reports | Local clickable agent reports shown in Navisworks Reports window | Capped at 500 reports unless `BIMWRIGHT_KEEP_ALL_LOGS=1` |
| `spill\` | On `output=file` or oversized `send_code` | Temporary spill files for large read or script outputs | Auto-deleted after 36 hours (`--spill-retention-hours`) |
| `baked\` (`bake.db`, `audit.jsonl`) | When ToolBaker runs | Local ToolBaker registry, suggestions, and audit trail | Disable via `--disable-toolbaker` / `BIMWRIGHT_NWD_ENABLE_TOOLBAKER=0` |
| `modules\`, `skills\` | When user saves them | Local user-created C# helper modules and workflow skills | Kept until deleted |

*Note on in-model clash metadata:* When you explicitly run clash status or clash comment write tools, Navisworks records your Windows username (`Environment.UserName`) as the clash assignee/comment author inside the active Navisworks document, matching native Navisworks behavior.

### Deleting Local Data

To remove all local `nwd-mcp` data:

- **Windows Setup uninstaller:** Open **Windows Settings -> Apps -> Installed apps -> nwd-mcp -> Uninstall** and choose **Delete them as well** (or pass `/PURGE` silently).
- **PowerShell script:** Run `uninstall-all.ps1 -Purge`.
- **Manual cleanup:** Close Navisworks and your MCP clients, then delete `%LOCALAPPDATA%\Bimwright\nwd-mcp\`. Your `.nwd` / `.nwf` / `.nwc` model files are never modified by uninstallation.

## Third-Party AI Clients and Legal Compliance Responsibility

`nwd-mcp` runs strictly on your local machine and acts as a bridge between Autodesk Navisworks Manage and the MCP client you choose (such as Claude, Codex, Antigravity, or a local LLM client).

- **Outbound model data is controlled by your AI client:** When you ask an AI client to inspect model trees, item properties, clash tests, viewpoints, or selection sets, the tool results returned by `nwd-mcp` are sent by your AI client to your configured LLM provider, which may process data outside your country.
- **User and organizational compliance (including Vietnam regulations):** If you use `nwd-mcp` on projects containing personal data, proprietary/regulated building information, or public/critical infrastructure models, you are responsible for ensuring compliance with applicable laws and contractual obligations before connecting a cloud AI provider. For users in Vietnam, this includes evaluating:
  - Cross-border personal data transfer and data-controller obligations under the **Law on Personal Data Protection No. 91/2025/QH15** (and implementing decrees such as Decree 356/2025/ND-CP).
  - Core and important data classification and cross-border transfer controls under the **Law on Data No. 60/2024/QH15** (and Decision 20/2025/QD-TTg).
  - Human-in-the-loop oversight and professional engineering accountability for AI-assisted design/construction workflows under the **Law on Artificial Intelligence No. 134/2025/QH15** (and Decision 33/2026/QD-TTg).
- **Built-in risk-reduction controls:** Use `--read-only` (and `BIMWRIGHT_NWD_PLUGIN_READ_ONLY=1`) to prevent model writes, `--disable-send-code` (and `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`) to block arbitrary C# execution, `"disableUpdateCheck": true` (or `BIMWRIGHT_DISABLE_UPDATE_CHECK=1`) for air-gapped environments, and consider a self-hosted/local LLM endpoint when project data must not leave your network.

## Related Documents

- [SECURITY.md](SECURITY.md): Threat model, token authentication, path policies, and secret masking.
- [docs/safety.md](docs/safety.md): Permissions, 28-tool read-only allowlist, target/document pinning, and `nwd_health_check`.
- [docs/configuration.md](docs/configuration.md): Full CLI, environment variable, and JSON config reference.
- Website privacy policy (for `bimwright.dev` and feedback submissions): https://bimwright.dev/privacy
