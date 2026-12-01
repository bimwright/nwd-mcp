# Installation, Upgrade, and Uninstall

## Setup ZIP (Recommended)

Download the client setup ZIP from [GitHub Releases](https://github.com/bimwright/nwd-mcp/releases/latest). Each release archive (`NwdMcp.Setup-<tag>-win-x64.zip`) bundles the self-contained `.NET 8` MCP gateway (`nwd-mcp.exe`) and the prebuilt `net48` Navisworks Manage plug-ins for years `2022-2027` (listed in `manifest.json`). Only 2025 has been run live; 2022-2024, 2026, and 2027 are build-verified against their Autodesk API reference assemblies.

Close Autodesk Navisworks Manage before installing or upgrading because Navisworks locks the add-in DLLs.

```powershell
$tag = (Invoke-RestMethod https://api.github.com/repos/bimwright/nwd-mcp/releases/latest).tag_name
$zip = "$env:TEMP\NwdMcp.Setup-$tag-win-x64.zip"
$dir = "$env:TEMP\NwdMcp.Setup-$tag-win-x64"
Invoke-WebRequest "https://github.com/bimwright/nwd-mcp/releases/download/$tag/NwdMcp.Setup-$tag-win-x64.zip" -OutFile $zip
Expand-Archive $zip -DestinationPath $dir -Force

# Preview first, then install:
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1"
```

What `install.ps1` deploys:

- Plug-in bundle: `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle\`
- Gateway executable (fixed path): `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\nwd-mcp.exe`

`install.ps1` does not edit MCP client configuration files. Point your MCP client at the printed `MCP command:` path (see [docs/mcp-client-wiring.md](mcp-client-wiring.md)), then restart Navisworks Manage and your AI client.

## Upgrade

Update the gateway and the Navisworks plug-in together from the same Setup ZIP release. A version mismatch returns `PAIRING_REQUIRED` for write tools.

1. Close Navisworks Manage.
2. Back up `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle\` and `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\current\`. The installer swaps `server\current\` atomically via staging and backup folders, but does not provide an atomic bundle+server rollback across both locations.
3. Run `install.ps1 -WhatIf` and then `install.ps1` from the new Setup ZIP.
4. Restart Navisworks Manage and reconnect your MCP client, then verify `initialize`, `tools/list`, and `nwd_health_check`.

An upgrade preserves user settings (`nwdmcp.config.json`), call logs, saved reports, and ToolBaker data under `%LOCALAPPDATA%\Bimwright\nwd-mcp\`. Older versioned copies under `server\<version>\` stay untouched; repoint client entries to `server\current\nwd-mcp.exe`. If an upgrade fails, restore your backups instead of running uninstall.

## Uninstall

Close Navisworks Manage, then preview and run `-Uninstall` (or `scripts\uninstall.ps1`):

```powershell
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Uninstall -WhatIf
powershell -ExecutionPolicy Bypass -File "$dir\install.ps1" -Uninstall
```

Uninstall removes:

- `%APPDATA%\Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle\`
- `%LOCALAPPDATA%\Bimwright\nwd-mcp\server\`
- `%LOCALAPPDATA%\Bimwright\nwd-mcp\spill\`

Uninstall keeps user settings, call logs, saved reports, ToolBaker data (`baked\`), and MCP client configuration entries. Remove client entries manually if you no longer use `nwd-mcp`.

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
```
