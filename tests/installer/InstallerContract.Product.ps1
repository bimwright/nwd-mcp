#Requires -Version 5.1
# nwd-mcp values and setup fixture for InstallerContract.Tests.ps1 (BW-INSTALL-001).
# Each gateway has its own copy of this file; the test file itself is shared.

$Product = @{
    Id               = 'nwd-mcp'
    HostProcess      = 'Roamer'
    ServerExe        = 'nwd-mcp.exe'
    PackedYears      = @(2025)
    NotPackedYear    = 2024
    ExtraManagedYear = 2026
    # Pre-rename data root under %LOCALAPPDATA%; $null when the product has none.
    LegacyRoot       = $null
    # Server executable name of releases before the rename; old copies may still run it.
    LegacyServerExe  = 'Bimwright.Nwd.Server.exe'
}

$productRepo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$productTokens = $null; $productErrors = $null
$productAst = [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $productRepo 'scripts/install.ps1'), [ref]$productTokens, [ref]$productErrors)
$saveBundleManifest = $productAst.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Save-BundleManifest' }, $true)
. ([scriptblock]::Create($saveBundleManifest.Extent.Text))

function Get-ProductBundleRoot { Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle' }

# Where the plug-in for one host year lands.
function Get-ProductPluginPath([int]$Year) { Join-Path (Get-ProductBundleRoot) "Contents\$Year" }

# A complete synthetic setup root: scripts from this repo, a fake plug-in
# payload, the stub server and a manifest with every file's checksum.
function New-ProductSetup([string]$Root, [string]$ServerStub) {
    # Windows PowerShell finds LocalApplicationData under USERPROFILE. Without this folder it gets an empty path and
    # writes its module cache (Microsoft\Windows\PowerShell\) into the current folder, which is the repository.
    New-Item -ItemType Directory -Path "$env:USERPROFILE\AppData\Local" -Force | Out-Null
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    foreach ($name in 'install.ps1', 'install-contract.ps1', 'setup-validation.ps1', 'uninstall.ps1', 'uninstall-all.ps1') {
        Copy-Item -LiteralPath (Join-Path $productRepo "scripts/$name") -Destination (Join-Path $Root $name) -Force
    }
    $bundle = Join-Path $Root 'bundle'
    New-Item -ItemType Directory -Path (Join-Path $bundle 'Contents/2025') -Force | Out-Null
    Save-BundleManifest -OutPath (Join-Path $bundle 'PackageContents.xml') -CoverYears @(2025) -TemplatePath (Join-Path $productRepo 'scripts/PackageContents.template.xml')
    foreach ($dll in 'Bimwright.Nwd.Plugin.Navis25.dll', 'Newtonsoft.Json.dll') {
        [IO.File]::WriteAllText((Join-Path $bundle "Contents/2025/$dll"), "fixture $dll")
    }
    New-Item -ItemType Directory -Path (Join-Path $Root 'server') -Force | Out-Null
    Copy-Item -LiteralPath $ServerStub -Destination (Join-Path $Root 'server/nwd-mcp.exe') -Force
    Write-ProductManifest $Root
}

function Write-ProductManifest([string]$Root) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $files = @(Get-ChildItem -LiteralPath $Root -Recurse -File | Where-Object { $_.Name -ne 'manifest.json' } | Sort-Object FullName | ForEach-Object {
        [ordered]@{ path = $_.FullName.Substring($prefix.Length).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash; bytes = $_.Length }
    })
    $manifest = [ordered]@{ name = 'NwdMcp.Setup'; version = '99.0.0'; commit = 'fixture'; dirty = $false; platform = 'win-x64'
        packedYears = @(2025); supportedYears = @(2025); packedNavisworksYears = @(2025); supportedNavisworksYears = @(2025)
        server = [ordered]@{ command = 'server/nwd-mcp.exe'; selfContained = $true; requiresDotnet = $false }; files = $files }
    [IO.File]::WriteAllText((Join-Path $Root 'manifest.json'), ($manifest | ConvertTo-Json -Depth 10))
}

# A plug-in for another year that an older release installed.
function Add-ProductManagedYear([int]$Year) {
    $dir = Get-ProductPluginPath $Year
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $dir ('Bimwright.Nwd.Plugin.Navis{0}.dll' -f ($Year - 2000))), 'older release')
}

# A file inside the setup payload, to tamper with.
function Get-ProductPayloadFile([string]$Root) { Join-Path $Root 'bundle/Contents/2025/Bimwright.Nwd.Plugin.Navis25.dll' }
