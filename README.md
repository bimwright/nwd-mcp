<!-- mcp-name: io.github.bimwright/nwd-mcp -->

<p align="center">
  <img src="https://raw.githubusercontent.com/bimwright/.github/master/assets/logos/nwd-mcp.png" alt="nwd-mcp" width="160" />
</p>

<h1 align="center">nwd-mcp</h1>

<p align="center">
  Local Model Context Protocol (MCP) gateway for Autodesk Navisworks Manage 2022-2027.
</p>

<p align="center">
  <a href="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml"><img src="https://github.com/bimwright/nwd-mcp/actions/workflows/build.yml/badge.svg" alt="build" /></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-blue.svg" alt="license" /></a>
  <a href="#supported-versions"><img src="https://img.shields.io/badge/Navisworks%20Manage-2022--2027-2D9B9B" alt="Navisworks Manage 2022-2027" /></a>
  <a href="#tools"><img src="https://img.shields.io/badge/MCP-45%20tools-6C47FF" alt="MCP 45 tools" /></a>
  <a href="https://github.com/bimwright/nwd-mcp/releases/latest"><img src="https://img.shields.io/github/v/release/bimwright/nwd-mcp" alt="latest release" /></a>
  <a href="https://bimwright.dev"><img src="https://img.shields.io/badge/website-bimwright.dev-0B5FFF" alt="website: bimwright.dev" /></a>
</p>

<p align="center">
  English | <a href="README.vi.md">Tiếng Việt</a> | <a href="README.zh-CN.md">简体中文</a> | <a href="README.ja.md">日本語</a>
</p>

## Overview

`nwd-mcp` connects MCP-capable AI clients (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, and other stdio MCP clients) directly to a local Autodesk Navisworks Manage 2022-2027 session through its native .NET API. Inspect federated BIM coordination models (`.nwd`, `.nwf`, `.nwc`), query model trees and properties, manage sets, selections, viewpoints, and visibility, and run governed C# scripts locally with no cloud relay.

| Aspect | Details |
|---|---|
| Host application | Autodesk Navisworks Manage 2022-2027 (Windows; Freedom and Simulate not supported) |
| Architecture | .NET 10 MCP stdio server + in-process `net48` per-year Navisworks plug-in |
| Local transport | Loopback TCP NDJSON across all years (2022-2027), 32-byte token-authenticated |
| Tool surface | 45 typed tools across 15 toolsets (all on by default), plus C# scripting and ToolBaker |
| Safety controls | `--read-only` mode (28 read-only tools), PID/document pinning, `HOST_BUSY` protection |
| MCP protocol | MCP stdio (ModelContextProtocol SDK 2.4.1, MCP 2026-07-28, bundled MCP Skills, opt-in MCP Tasks for `nwd_find_items` and `nwd_import_model`, explicit permission annotations, response budgets) |
| License | Apache-2.0 |

## Capabilities

| Area | What you can do |
|---|---|
| Model query and audit | Inspect document info, model statistics, depth-bounded model trees, single or batched item properties, and structured name/property searches with `output=file` spill to JSON, NDJSON, or SQLite. |
| Selection and sets | Read, search-select, or clear active UI selections; enumerate selection/search sets recursively, read set members, and execute search sets. |
| Viewpoints and visibility | List saved viewpoints and folders, inspect the active camera, jump to or save viewpoints, and hide or restore model items. |
| Files and federation | List recent Manage files, open models with unsaved-change protection (`discardChanges` defaults to `false`), and append or merge models. |
| C# scripting and ToolBaker | Run synchronous Roslyn C# snippets on the Navisworks UI thread with structured `data` and `result_contract="task_v1"`, and promote recurring workflows into verified ToolBaker tools. |
| Host UI and reporting | Monitor live non-activating activity toasts, hover timeline, Pause for today, 1,000-call session history, and saved agent task reports (`nwd_report_task_result`). |

## Showcase

Verified across all 35 tools (116/116 calls passed, including 1 MiB response-budget and `output=file` spill checks) on Navisworks Manage 2025: [2026-11-16 benchmark record](docs/benchmarks/2026-11-16-navisworks-manage-2025.md).

Example prompts you can try immediately:

- "Inspect the active Navisworks Manage model, summarize model statistics and top-level tree nodes, and list all saved viewpoints."
- "Find every item whose name contains `Valve`, spill their properties to a local SQLite file with `output=file`, and summarize missing asset tags."
- "Run the `MEP-Structural` search set, select matching elements, navigate to viewpoint `Level 02 Coordination`, and report findings via `nwd_report_task_result`."
- "Open my latest recent `.nwf` file (only if no unsaved changes exist), inspect loaded models, and save a viewpoint named `Agent Review`."

## Quick Start

### Option 1: Agent-assisted install

Paste this prompt into an AI agent with local terminal access (Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw, ...):

```text
Check the current version of Navisworks Manage in this PC and install the BIMwright nwd-mcp latest release for me
```

### Option 2: Manual install (Windows Setup or PowerShell ZIP)

**Windows Setup (.exe, from v2.6.1):** download `NwdMcp.Setup-<tag>-win-x64.exe` from [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest), close Navisworks Manage, run the file, then choose your Navisworks versions and the AI apps to connect. No administrator rights are needed. The file is not code-signed yet, so compare it with its `.sha256` file if Windows asks before running it. To remove it later, use **Windows Settings -> Apps -> Installed apps -> nwd-mcp**.

**PowerShell Setup ZIP:**

1. **Download latest release:** open [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest), download `NwdMcp.Setup-<tag>-win-x64.zip`, and extract it to a folder.
2. **Run the installer:** close Navisworks Manage, open PowerShell in the extracted folder, preview with `-WhatIf`, then install:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -WhatIf
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Client claude,codex
```

`-Client` names the MCP clients to configure; without it no client config changes.

3. **Or build from source:** clone this repo, build a plug-in year against its Autodesk API reference package, and deploy locally:

```powershell
git clone https://github.com/bimwright/nwd-mcp.git
cd nwd-mcp
dotnet build src\plugin-navis25\Bimwright.Nwd.Plugin.Navis25.csproj -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\install-bundle.ps1 -Year 2025 -Configuration Release
```

**Verify:** point your MCP client at `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`, restart your client and Navisworks Manage, open a model, and ask your agent to run `nwd_get_document_info`.

Full setup details (upgrade, uninstall, NuGet, Claude Desktop MCPB, per-client wiring): [docs/install.md](docs/install.md) | [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md).

## Architecture

```text
AI Client (Claude / Antigravity / Codex / Grok Build / Pi / OpenCode / ...)
  |  MCP over stdio
  v
Bimwright.Nwd.Server (.NET 10 console gateway)
  |  Loopback TCP NDJSON (2022-2027) + 32-byte session token
  v
Bimwright.Nwd.Plugin.NavisYY (net48 per-year add-in inside Navisworks Manage)
  |  NavisworksUiThreadInvoker (main UI thread dispatch)
  v
Autodesk.Navisworks.Api (2022-2027)
```

- Two local processes: the `.NET 10` server has no Navisworks SDK dependency and builds/tests on any machine without Navisworks installed.
- Uniform transport and runtime: all six plug-in shells target `net48` and communicate over loopback TCP NDJSON (no Named Pipe split).
- Full design, discovery descriptors, and liveness rules: [ARCHITECTURE.md](ARCHITECTURE.md).

## Supported Versions

| Version | Target Framework | Transport | Verification Status |
|---|---|---|---|
| 2022-2024 | `net48` | Loopback TCP | Build-verified against Autodesk Navisworks API reference assemblies |
| 2025 | `net48` | Loopback TCP | Live-verified (35/35 tools, 116/116 calls) |
| 2026-2027 | `net48` | Loopback TCP | Build-verified against Autodesk Navisworks API reference assemblies |

Autodesk Navisworks Manage only (Freedom and Simulate are not supported). Release Setup ZIPs pack prebuilt plug-ins for all six years (`2022-2027`), verified in `manifest.json`.

## Tools

| Toolset | Default | Read-only | Count | Examples |
|---|---:|---:|---:|---|
| `meta` | Yes | 5 | 8 | `nwd_list_available_targets`, `nwd_switch_target`, `nwd_report_task_result`, `nwd_save_skill` |
| `files` | Yes | 1 | 1 | `nwd_list_recent_files` |
| `files_write` | Yes | 0 | 2 | `nwd_open_file`, `nwd_import_model` |
| `query` | Yes | 8 | 8 | `nwd_health_check`, `nwd_get_document_info`, `nwd_get_model_tree`, `nwd_batch_get_properties` |
| `selection` | Yes | 1 | 1 | `nwd_get_current_selection` |
| `selection_write` | Yes | 2 | 2 | `nwd_clear_selection`, `nwd_select_items_by_search` |
| `sets` | Yes | 3 | 3 | `nwd_list_sets`, `nwd_get_selection_set_items`, `nwd_execute_search_set` |
| `clash` | Yes | 2 | 2 | `nwd_list_clash_tests`, `nwd_get_clash_results` |
| `clash_write` | Yes | 0 | 3 | `nwd_create_clash_test`, `nwd_run_clash_test`, `nwd_update_clash_results` |
| `view` | Yes | 2 | 2 | `nwd_list_viewpoints`, `nwd_get_current_viewpoint` |
| `view_write` | Yes | 1 | 2 | `nwd_goto_viewpoint`, `nwd_save_viewpoint` |
| `visibility` | Yes | 0 | 2 | `nwd_hide_items`, `nwd_unhide_all` |
| `code` | Yes | 0 | 3 | `nwd_send_code`, `nwd_save_code_module`, `nwd_delete_code_module` |
| `toolbaker` | Yes | 3 | 3 | `nwd_list_baked_tools`, `nwd_list_bake_suggestions`, `nwd_create_bake_issue_draft` |
| `toolbaker_write` | Yes | 0 | 3 | `nwd_run_baked_tool`, `nwd_accept_bake_suggestion`, `nwd_dismiss_bake_suggestion` |

Default launch enables all 15 toolsets (**45 tools**). Pass `--read-only` to filter by `ReadOnly` annotations (**28 tools**, keeping transient camera/selection navigation while removing writes and `nwd_send_code`).
Complete tool catalog: [docs/tools.md](docs/tools.md). Benchmark: [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md).

## Safety and Permissions

- Local-only loopback TCP transport authenticated by a per-session random 32-byte hex token, with sanitized error paths.
- Explicit PID and active-document confirmation required before writes (`nwd_switch_target(..., verify=true)`); `HOST_BUSY` guarantees unstarted commands on modal dialogs or busy UI threads.
- `--read-only` strips all write tools, target switching, and `nwd_send_code` at registration time.
- `nwd_send_code` is on by default and can be disabled from either side (`--disable-send-code` / `BIMWRIGHT_NWD_ENABLE_SEND_CODE=0` or `BIMWRIGHT_NWD_PLUGIN_ENABLE_SEND_CODE=0`).
- Never approve broad `mcp__nwd-mcp__*` wildcards; use the test-verified 28-tool read-only allowlist in [docs/safety.md](docs/safety.md).
- Detailed security, response budgets, call logging, and health verification: [docs/safety.md](docs/safety.md) | [docs/configuration.md](docs/configuration.md).

## Documentation

| Document | Topic |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) | Process model, `net48` plug-ins, loopback TCP NDJSON, discovery |
| [AGENTS.md](AGENTS.md) | Agent installation and operating instructions |
| [docs/install.md](docs/install.md) | Setup ZIP, upgrades, uninstall, NuGet, Claude Desktop MCPB, build from source |
| [docs/mcp-client-wiring.md](docs/mcp-client-wiring.md) | Configuration for Claude, Antigravity, Codex, Grok Build, Pi, OpenCode, Devin, Kilo, Hermes, OpenClaw |
| [docs/tools.md](docs/tools.md) | Full reference for all 45 MCP tools across 15 toolsets |
| [docs/configuration.md](docs/configuration.md) | CLI flags, environment variables, response budgets, spill files, call logging |
| [docs/safety.md](docs/safety.md) | Target pinning, 28-tool read-only allowlist, permissions, C# scripting, health checks |
| [PRIVACY.md](PRIVACY.md) | Zero-telemetry architecture, GitHub update-check opt-out, local data inventory, AI client boundary |
| [docs/host-ui.md](docs/host-ui.md) | Activity toast, Pause for today, ribbon controls, session history, agent reports |
| [docs/workflows.md](docs/workflows.md) | Recommended coordination workflows and manual smoke checklist |
| [docs/toolbaker.md](docs/toolbaker.md) | ToolBaker compiler safety policy and dispatch authorization |
| [docs/benchmarks/2026-11-16-navisworks-manage-2025.md](docs/benchmarks/2026-11-16-navisworks-manage-2025.md) | Public 35-tool benchmark on Navisworks Manage 2025 |
| [CHANGELOG.md](CHANGELOG.md) | Version history and release notes |

Problems or feedback: <https://bimwright.dev/feedback>

## The bimwright Family

| Repository | Scope | License |
|---|---|---|
| [rvt-mcp](https://github.com/bimwright/rvt-mcp) | Autodesk Revit 2022-2027 MCP gateway | Apache-2.0 |
| [dwg-mcp](https://github.com/bimwright/dwg-mcp) | Autodesk AutoCAD 2022-2027 MCP gateway | Apache-2.0 |
| [nwd-mcp](https://github.com/bimwright/nwd-mcp) | Autodesk Navisworks Manage 2022-2027 MCP gateway (this repository) | Apache-2.0 |
| [ipt-mcp](https://github.com/bimwright/ipt-mcp) | Autodesk Inventor 2022-2027 MCP gateway | Apache-2.0 |
| [bim-wiki](https://github.com/bimwright/bim-wiki) | Bilingual BIM knowledge base (ISO 19650 and Vietnam BIM regulations) | CC-BY-SA 4.0 |

## License

[Apache License 2.0](LICENSE). Autodesk and Navisworks are registered trademarks of Autodesk, Inc.; bimwright is an independent open-source project and is not affiliated with, sponsored by, or endorsed by Autodesk, Inc.
