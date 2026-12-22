# Installation, Upgrade, and Uninstall

Each release has a Windows Setup (`.exe`, see [Windows Setup](#windows-setup-exe)) and a Setup ZIP with the same files.

## Setup ZIP (Recommended)

Download the client setup ZIP from [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest). Each release archive (`NwdMcp.Setup-<tag>-win-x64.zip`) bundles the self-contained `.NET 10` MCP gateway (`nwd-mcp.exe`) and the prebuilt `net48` Navisworks Manage plug-ins for years `2022-2027` (listed in `manifest.json`). Only 2025 and 2027 have been run live; 2022-2024 and 2026 are build-verified against their Autodesk API reference assemblies.

Close Autodesk Navisworks Manage before installing or upgrading because Navisworks locks the add-in DLLs.

```powershell
$tag = (Invoke-RestMethod https://api.github.com/repos/bimwright/nwd-mcp/releases/latest).tag_name
$zip = "$env:TEMP\NwdMcp.Setup-$tag-win-x64.zip"
$dir = "$env:TEMP\NwdMcp.Setup-$tag-win-x64"
Invoke-WebRequest "https://github.com/bimwright/nwd-mcp/releases/download/$tag/NwdMcp.Setup-$tag-win-x64.zip" -OutFile $zip
Expand-Archive $zip -DestinationPath $dir -Force

# Preview first, then install:
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Client claude,codex
```

What `install.ps1` deploys:

- Plug-in bundle: `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle\`
- Gateway executable (fixed path): `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`

`install.ps1` checks every file of the Setup ZIP against `manifest.json` before it changes anything, requires Navisworks Manage to be closed, installs the plug-in for every installed Navisworks Manage year the package ships (`-Years 2025,2027` selects years), and rolls back the bundle and server together on any error. The server is started once with `--help` to prove it can run.

MCP client configs change only for the clients named with `-Client <names>` (`all` = every detected client). Without `-Client`, point your MCP client at `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe` yourself (see [docs/mcp-client-wiring.md](mcp-client-wiring.md)). Claude Desktop uses the `.mcpb` extension. Then restart Navisworks Manage and your AI client.

### For agents: `-Inspect`, `-ResultPath` and exit codes

`install.ps1 -Inspect -ResultPath $env:TEMP\nwd-mcp-plan.json` reports the Navisworks years found, the years in the package, what is installed now, the MCP clients found and the install plan, and changes nothing. Every run with `-ResultPath <file>` writes a JSON result (schema `bimwright.install/v1`) with per-plug-in, server and client outcomes and `next_steps`. Exit codes: 0 done, 1 unexpected error or a parameter PowerShell could not bind (no result file), 2 invalid arguments (`uninstall.ps1` without `-Yes`, whose result lists the plan; a client named in `-Client` that cannot be configured; a result path inside the Setup folder, which writes no result file), 10 Navisworks running, 11 blocked by the machine, 20 damaged Setup ZIP, 30 no Navisworks year to install, 40 partly done, 50 failed and rolled back, 60 rollback incomplete. Codes 2-30 and 50 mean nothing changed. Keep the result file outside the Setup folder: a file left there fails the next install's package check. The same flow is in `AGENTS.md` inside the Setup ZIP.

## Windows Setup (.exe)

From v2.6.1, `NwdMcp.Setup-v<version>-win-x64.exe` is the same package with a wizard in front. Every step is done by the `install.ps1` and `uninstall-all.ps1` described on this page, so the result, the checks and the rollback are the same.

1. Compare the file with its `.sha256` asset: `Get-FileHash .\NwdMcp.Setup-v<version>-win-x64.exe`. The file is not code-signed yet, so Windows SmartScreen may show a warning.
2. Close Navisworks Manage and run the file as your normal Windows user. It needs no administrator rights.
3. Choose the Navisworks versions to add or update. A version you leave unticked stays as it is. If it already has nwd-mcp, its older plug-in then runs with the newer server, and some tools may not work there until you update it too.
4. Tick the AI apps to connect. None is ticked for you, and an app that already starts this server needs no tick. Claude Desktop uses the [`.mcpb` extension](#claude-desktop-extension-mcpb) instead.
5. Check the plan and click **Install**. Nothing changes before that. The last page says what is left to do; "installed" does not mean that Navisworks and your AI app are connected yet, so finish with the verification step of the [README quick start](../README.md#quick-start).

**Update:** run the newer `.exe`, or let an agent run the newer ZIP. Both update the same installation.

**Remove:** open **Windows Settings > Apps > Installed apps > nwd-mcp > Uninstall**. The downloaded `.exe` is not needed. It removes the same parts as `uninstall-all.ps1 -Yes` and asks whether to keep your settings and history; keeping them is the default.

Switches for an unattended run, for example by an IT administrator for the signed-in user:

| Command | Effect |
|---|---|
| `NwdMcp.Setup-v<version>-win-x64.exe /VERYSILENT /SUPPRESSMSGBOXES` | Install for every detected Navisworks version; connect no AI app |
| `... /YEARS=2025,2026` | Only these Navisworks versions; another one that already has nwd-mcp stays as it is |
| `... /CLIENTS=codex,vscode` | Also connect these AI apps, with the names `install.ps1 -Client` takes |
| `... /LOG="C:\path\setup.log"` | Write the log there instead of `%TEMP%` |
| `"%LOCALAPPDATA%\Bimwright\nwd-mcp\setup\unins000.exe" /VERYSILENT /SUPPRESSMSGBOXES` | Remove nwd-mcp and keep user data; add `/PURGE` to delete user data too |

A silent install that cannot finish (Navisworks Manage is open, an AI app cannot be configured) ends with a non-zero exit code and changes nothing. A silent removal also changes nothing while Navisworks Manage is open; if another program still uses a file, it removes the rest, ends with a non-zero exit code and stays in Installed apps, so run it again after closing that program. AI agents should keep using the ZIP, which reports a JSON result.

## Upgrade

Update the gateway and the Navisworks plug-in together from the same Setup ZIP release. A version mismatch returns `PAIRING_REQUIRED` for write tools.

1. Close Navisworks Manage.
2. Run `install.ps1 -WhatIf` and then `install.ps1` from the new Setup ZIP. A failed upgrade restores the previous bundle and server together (exit 50).
3. Restart Navisworks Manage and reconnect your MCP client, then verify `initialize`, `tools/list`, and `nwd_health_check`.

An upgrade preserves user settings (`nwdmcp.config.json`), call logs, saved reports, and ToolBaker data under `%LOCALAPPDATA%\Bimwright\nwd-mcp\`. Every Navisworks year already installed is updated with it, and a year the new package no longer ships is removed and reported; with `-Years` only those years change and the others stay as they are. A server copy an MCP client still runs is kept whole and removed by a later install. Older versioned copies under `server\<version>\` stay untouched; `-Inspect` reports clients that still point at them (`REPOINT_CLIENT`), and `-PruneOldServers` removes them.

## Uninstall

If you installed with the Windows Setup, use **Windows Settings > Apps > Installed apps > nwd-mcp**. The script below works for both kinds of installation and removes that entry as well.

Close Navisworks Manage, then preview and run `uninstall.ps1` (same as `uninstall-all.ps1`). Without `-Yes` it prints the plan and changes nothing:

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\uninstall.ps1" -Yes
```

`uninstall.ps1 -Yes` removes:

- `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle\`
- `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\` (a copy an MCP client still runs is kept and reported)
- discovery files and `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill\`
- the `nwd-mcp` entry in every MCP client that has one (other entries stay). When a client CLI is missing or fails, the entry is removed from the config file directly; an entry that still cannot be removed is reported with exit 40

It keeps user settings, call logs, saved reports and ToolBaker data (`baked\`); `-Purge` deletes them too. `install.ps1 -Uninstall [-Years <years>]` removes only the plug-in and keeps the server, so client entries keep working.

## NuGet (Gateway Only)

The NuGet package `Bimwright.Nwd.Server` contains only the MCP server and does **not** include the Navisworks plug-in bundle.

```powershell
dotnet tool install -g Bimwright.Nwd.Server
```

Use the global tool (`bimwright-nwd`) only if the plug-in bundle is already installed from the matching Setup ZIP release.

## Claude Desktop Extension (MCPB)

If you use the optional `.mcpb` bundle for Claude Desktop, keep either the MCPB extension or a manual `claude_desktop_config.json` entry active, not both. The MCPB `call_log` checkbox defaults to `false` and passes `--enable-call-log` or `--disable-call-log` to the gateway.

## Build From Source (Developer)

Autodesk Navisworks API DLLs are not redistributed in this repository. Each plug-in project compiles against its year's Autodesk-signed API reference assemblies from the `Speckle.Navisworks.API` NuGet package (compile-time only; never copied to the output or bundle).

```powershell
# Run host-free server tests (no Navisworks install needed)
dotnet test tests\Bimwright.Nwd.Tests\Bimwright.Nwd.Tests.csproj -c Release

# Build a single Navisworks year plug-in and deploy its bundle locally
dotnet build src\plugin-navis25\Bimwright.Nwd.Plugin.Navis25.csproj -c Release
powershell -ExecutionPolicy Bypass -File .\scripts\install-bundle.ps1 -Year 2025 -Configuration Release

# Package a full Setup ZIP containing the self-contained server and all 6 years (2022-2027)
powershell -ExecutionPolicy Bypass -File .\scripts\package-client-setup.ps1 -Config Release

# Then the Windows Setup (.exe) from the same files
pwsh -NoProfile -File .\scripts\package-windows-setup.ps1
pwsh -NoProfile -File .\tests\installer\verify-windows-setup.ps1 -Setup .\build\client-setup\NwdMcp.Setup-v<x.y.z>-win-x64.exe
```

`package-windows-setup.ps1` needs [Inno Setup](https://jrsoftware.org/isinfo.php) 6.5.2 or a later 6.x. It builds the Windows Setup from the stage folder that `package-client-setup.ps1` left behind, so run it right after that script; the `.exe` and the ZIP of a release must come from the same run. `verify-windows-setup.ps1` installs into a disposable profile but registers the Installed apps name of that `.exe` for a moment; on a machine you use, build a second `.exe` with `-OutputDir <temp> -AppId <test name>` and pass the same `-AppId` and `-Stage` to the verifier. The wizard (`scripts/windows-setup/`) holds no install logic: change `install.ps1` or `uninstall-all.ps1` instead.
