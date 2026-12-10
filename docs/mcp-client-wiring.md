# MCP Client Wiring and Multi-Instance Targeting

After running `install.ps1`, the gateway executable lives at a fixed path:

`%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`

## Standard MCP Client Configuration

Use this stdio entry in `.mcp.json`, Claude Desktop (`claude_desktop_config.json`), Claude Code, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, or any other stdio MCP client:

```json
{
  "mcpServers": {
    "nwd-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\nwd-mcp\\server\\current\\nwd-mcp.exe",
      "args": []
    }
  }
}
```

### Configure clients with the installer

`install.ps1 -Client <names>` (or `-Client all` for every detected client) adds this entry for you: Claude Code (`claude mcp add -s user`), Codex, Grok (`grok mcp add --scope user`), Cursor, VS Code, Cline, Gemini, Windsurf and others. Each edit keeps the other entries and comments and writes a `.bak` first. Without `-Client` no client config changes. With `-Client all`, a detected client that cannot be configured is skipped and reported; a client named in `-Client` that cannot be configured (not detected, CLI not on PATH, config not valid JSON) stops the install with exit 2 before anything changes. An entry that starts an older `nwd-mcp` server copy is repointed; one that starts your own launcher is left unchanged and reported as skipped. A project or local entry that may shadow the user entry is reported, never removed. Claude Desktop uses the `.mcpb` extension; `-Client claude-desktop` is refused.

### Pin an Initial Navisworks Manage Instance

Pass `--target` (or set `BIMWRIGHT_NWD_TARGET`) when multiple Navisworks Manage sessions may run at once:

```json
{
  "mcpServers": {
    "nwd-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\nwd-mcp\\server\\current\\nwd-mcp.exe",
      "args": ["--target", "pid:12345"]
    }
  }
}
```

### Read-Only Client Profile

Under `--read-only`, `nwd_switch_target` is removed, so pin the target at startup with `--target pid:<n>` (or `--target 2025`):

```json
{
  "mcpServers": {
    "nwd-mcp": {
      "command": "C:\\Users\\<user>\\AppData\\Local\\Bimwright\\nwd-mcp\\server\\current\\nwd-mcp.exe",
      "args": ["--read-only", "--target", "pid:12345"]
    }
  }
}
```

Restart your MCP client after changing its config so it reloads `initialize` and `tools/list`.

## Session Target and Document Confirmation

The gateway pins one Navisworks Manage instance (identified by PID and process start time) and never silently moves to another instance.

1. Call `nwd_list_available_targets` to inspect running Manage sessions (`target_id`, `host_year`, `pid`, `process_start_utc`, `window_title`, `document`, `is_current`).
2. Call `nwd_switch_target(targetId="pid:<n>", verify=true)` to bind the intended process and confirm the open document for writes. Always check with the user that the reported document is the one to change.
3. Call `nwd_health_check(check_updates=true)` once at session start; keep later routine probes offline (`check_updates=false`).

Selectors accepted by `nwd_switch_target` and `--target`:

- `pid:<n>` (preferred when multiple sessions or same-year instances are open)
- `id:<target_id>` (for example `id:navis-2025-12345`)
- A 4-digit calendar year `2022` through `2027` (never legacy R-codes)
- `auto` (initial selection only when unambiguous)

Important binding and error rules:

- `nwd_list_available_targets` and `nwd_get_current_target` never select or change a binding.
- `AMBIGUOUS_TARGET`, `NO_TARGET`, `TARGET_LOST`, `TARGET_CHANGED`, `TARGET_UNAVAILABLE`, `TARGET_REBIND_REQUIRED`, `TARGET_UNCONFIRMED`, `DOCUMENT_CHANGED`, and `PAIRING_REQUIRED` all mean the command was not sent or started.
- A year or `auto` selector never moves an existing binding (`TARGET_REBIND_REQUIRED`). Leaving a live instance confirmed with `nwd_switch_target` (with any selector) requires `rebind=true`.
- Writes require `verify=true` on the active document. If another file is opened outside the gateway, writes return `DOCUMENT_CHANGED` until confirmed again. `nwd_open_file` and `nwd_import_model` move confirmation to the updated document when the confirmed file was still open at call start.
- A server and plug-in from different releases return `PAIRING_REQUIRED` for writes while reads continue to work.
- `HOST_BUSY` means a modal dialog waits for the user or the UI thread did not become free in time: the command was not started and will not run later, so check `nwd_health_check` (`host_busy`, `busy_reason`) and retry once free.
- `TIMEOUT` or `TARGET_INTERRUPTED` means the command may already have started and its outcome is unknown: inspect the document before retrying a write.
