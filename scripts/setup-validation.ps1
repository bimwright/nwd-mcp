#Requires -Version 5.1
# Shared, read-only Setup validation. A checksum is byte evidence, not publisher authentication.
function Assert-SetupPlainPath([string]$Path) {
    for ($at = [IO.Path]::GetFullPath($Path); $at; $at = [IO.Path]::GetDirectoryName($at)) {
        if ((Test-Path -LiteralPath $at) -and (([IO.File]::GetAttributes($at) -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
            throw "Setup refuses linked paths: $at"
        }
    }
}

function Get-SetupSha256([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose(); $stream.Dispose() }
}

function Get-SetupFiles([string]$Root) {
    Assert-SetupPlainPath $Root
    $pending = New-Object 'System.Collections.Generic.Queue[string]'
    $pending.Enqueue([IO.Path]::GetFullPath($Root))
    while ($pending.Count) {
        foreach ($path in [IO.Directory]::GetFileSystemEntries($pending.Dequeue())) {
            Assert-SetupPlainPath $path
            if ([IO.Directory]::Exists($path)) { $pending.Enqueue($path) } else { $path }
        }
    }
}

function Assert-SetupRelativePath([string]$Path) {
    if (-not $Path -or [IO.Path]::IsPathRooted($Path) -or $Path.Contains(':') -or $Path.Contains('\') -or
        @($Path.Split('/') | Where-Object { $_ -in @('', '.', '..') }).Count) {
        throw "Invalid manifest path: $Path"
    }
}

function Assert-SetupManifest([string]$Root, $Manifest) {
    if (-not $Manifest) { throw 'Setup manifest.json is required for a packaged layout.' }
    if ($Manifest.name -ne 'NwdMcp.Setup' -or $Manifest.platform -ne 'win-x64' -or
        $Manifest.version -notmatch '^v?\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Invalid Setup identity/version/platform.' }
    if ($Manifest.server.command -ne 'server/nwd-mcp.exe' -or $Manifest.server.selfContained -isnot [bool] -or
        $Manifest.server.requiresDotnet -isnot [bool] -or $Manifest.server.selfContained -ne $true -or $Manifest.server.requiresDotnet -ne $false) {
        throw 'Setup server contract is invalid.'
    }
    if (-not $Manifest.files) { throw 'Setup manifest has no file checksums.' }
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $listed = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Manifest.files) {
        $relative = [string]$file.path
        if ($file.path -isnot [string] -or ($file.bytes -isnot [int] -and $file.bytes -isnot [long])) { throw 'Invalid manifest file entry types.' }
        Assert-SetupRelativePath $relative
        if ($relative -eq 'manifest.json' -or -not $listed.Add($relative)) { throw "Duplicate/self-referencing manifest path: $relative" }
        $path = [IO.Path]::GetFullPath((Join-Path $Root $relative))
        if (-not $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid manifest path: $relative" }
        Assert-SetupPlainPath $path
        if (-not [IO.File]::Exists($path)) { throw "Setup file missing: $relative" }
        if ($file.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $null -eq $file.bytes -or
            (Get-Item -LiteralPath $path).Length -ne $file.bytes -or (Get-SetupSha256 $path) -ne $file.sha256) {
            throw "Setup checksum/length failed: $relative. Download and extract the setup ZIP again."
        }
    }
    foreach ($path in Get-SetupFiles $Root) {
        $relative = $path.Substring($prefix.Length).Replace('\', '/')
        if ($relative -ne 'manifest.json' -and -not $listed.Contains($relative)) { throw "Unlisted Setup file: $relative" }
    }
    foreach ($required in @('install.ps1', 'install-contract.ps1', 'setup-validation.ps1', 'uninstall-all.ps1', 'server/nwd-mcp.exe', 'bundle/PackageContents.xml')) {
        if (-not $listed.Contains($required)) { throw "Setup manifest omits required file: $required" }
    }
    $years = @(if ($null -ne $Manifest.packedYears) { $Manifest.packedYears } else { $Manifest.packedNavisworksYears })
    if (-not $years.Count -or @($years | Where-Object { $_ -notin (2022..2027) }).Count -or
        @($years | Sort-Object -Unique).Count -ne $years.Count) { throw 'Invalid packed Navisworks years.' }
    $actual = @(Get-ChildItem -LiteralPath (Join-Path $Root 'bundle/Contents') -Directory | ForEach-Object {
        if ($_.Name -notmatch '^202[2-7]$') { throw "Unexpected Navisworks payload directory: $($_.Name)" }; [int]$_.Name
    })
    if (@(Compare-Object @($years | Sort-Object) @($actual | Sort-Object)).Count) { throw 'Setup manifest years differ from included payloads.' }
    [xml]$xml = [IO.File]::ReadAllText((Join-Path $Root 'bundle/PackageContents.xml'))
    if ([string]$xml.ApplicationPackage.ProductCode -ne '{9B3F7B2D-1C4E-4D5F-9A6B-7E8C9D0F1A2B}') { throw 'Foreign Setup bundle ProductCode.' }
    $xmlYears = @($xml.ApplicationPackage.Components | ForEach-Object {
        $module = [string]$_.ComponentEntry.ModuleName
        if ($module -notmatch '^\./Contents/(202[2-7])/Bimwright\.Nwd\.Plugin\.Navis(\d{2})\.dll$' -or
            [int]$Matches[2] -ne ([int]$Matches[1] - 2000)) { throw "Invalid Setup bundle module: $module" }
        [int]$Matches[1]
    })
    if ($xmlYears.Count -ne $years.Count -or @(Compare-Object @($years | Sort-Object) @($xmlYears | Sort-Object)).Count) { throw 'Bundle XML advertises different Navisworks years.' }
}
