#Requires -Version 5.1
# nwd-mcp installer regression tests. No Pester dependency: each case prints
# PASS/FAIL, -ResultPath writes a JSON report, and any failure exits non-zero.
# install.ps1 / uninstall.ps1 run as child processes of the same shell from a
# synthetic setup folder (the layout of the client setup ZIP, built by
# InstallerContract.Product.ps1). APPDATA, LOCALAPPDATA, USERPROFILE, TEMP and
# PATH point into a disposable test root, so the scripts never reach the real
# add-in, server, client configs or user data of this machine.
# The shared contract cases are in InstallerContract.Tests.ps1; these cover the
# server swap while a client still runs the old server (BW-INSTALL-001 IC-HST-03).
[CmdletBinding()]
param([string]$ResultPath, [string]$TestRootParent = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'InstallerContract.Product.ps1')

$testRoot = Join-Path $TestRootParent ('nwd-installer-tests-' + [guid]::NewGuid().ToString('N'))
$profileRoot = Join-Path $testRoot 'profile'
$saved = @{}
foreach ($name in 'APPDATA', 'LOCALAPPDATA', 'USERPROFILE', 'TEMP', 'TMP', 'PATH', 'CODEX_HOME', 'ProgramData') { $saved[$name] = [Environment]::GetEnvironmentVariable($name) }
$env:APPDATA = Join-Path $profileRoot 'appdata'
$env:LOCALAPPDATA = Join-Path $profileRoot 'localappdata'
$env:USERPROFILE = Join-Path $profileRoot 'user'
$env:TEMP = Join-Path $profileRoot 'temp'; $env:TMP = $env:TEMP
$env:ProgramData = Join-Path $profileRoot 'programdata'
$env:CODEX_HOME = Join-Path $env:USERPROFILE '.codex'
$env:PATH = (Join-Path $env:WINDIR 'System32') + ';' + $env:WINDIR

if (@(Get-Process -Name Roamer -ErrorAction SilentlyContinue).Count) {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    throw 'A Roamer process (Navisworks, or the fake host of a parallel contract test run) is running. Close it before running the installer tests.'
}

$shell = (Get-Process -Id $PID).Path
$bundleDir = Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\Bimwright.Nwd.bundle'
$dataRoot = Join-Path $env:LOCALAPPDATA 'Bimwright\nwd-mcp'
$serverParent = Join-Path $dataRoot 'server'
$currentDir = Join-Path $serverParent 'current'
$leftoverPattern = '^current\.nwdmcp-rollback-[0-9a-f]{32}$|^current\.backup-[0-9a-f]{32}$'

# Stub server: exits 0 for --help (the installer's smoke test) and keeps
# running with --sleep, the way a client keeps the server exe in use. While it
# runs it holds its own exe open (read, share read+delete) like the .NET
# single-file host of the real server: the exe can be renamed, its folder cannot.
New-Item -ItemType Directory -Path $testRoot, $env:TEMP, "$env:USERPROFILE\AppData\Local" -Force | Out-Null
$stubExe = Join-Path $testRoot 'stub.exe'
$stubSource = Join-Path $testRoot 'stub.cs'
[IO.File]::WriteAllText($stubSource, 'class P { static int Main(string[] a) { if (a.Length > 0 && a[0] == "--sleep") { using (new System.IO.FileStream(System.Reflection.Assembly.GetEntryAssembly().Location, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read | System.IO.FileShare.Delete)) System.Threading.Thread.Sleep(120000); } return 0; } }')
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:exe "/out:$stubExe" $stubSource | Out-Null
if (-not (Test-Path -LiteralPath $stubExe)) { throw 'Could not build the stub server' }
# A server that fails the installer's start check (exit 1), to force a rollback.
$failingStubExe = Join-Path $testRoot 'stub-fail.exe'
$failingStubSource = Join-Path $testRoot 'stub-fail.cs'
[IO.File]::WriteAllText($failingStubSource, 'class P { static int Main() { return 1; } }')
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:exe "/out:$failingStubExe" $failingStubSource | Out-Null
if (-not (Test-Path -LiteralPath $failingStubExe)) { throw 'Could not build the failing stub server' }

$results = New-Object System.Collections.Generic.List[object]
function Assert($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Test([string]$Name, [scriptblock]$Body) {
    Reset-Sandbox
    try { & $Body; $results.Add([pscustomobject]@{name=$Name;passed=$true}); Write-Host "PASS $Name" }
    catch { $results.Add([pscustomobject]@{name=$Name;passed=$false;error=$_.Exception.Message}); Write-Host "FAIL $Name : $_" }
}

function Reset-Sandbox {
    if (Test-Path -LiteralPath $profileRoot) { Remove-Item -LiteralPath $profileRoot -Recurse -Force }
    # AppData\Local: without it Windows PowerShell writes its module cache into the current folder.
    foreach ($dir in $env:APPDATA, $env:LOCALAPPDATA, "$env:USERPROFILE\AppData\Local", $env:TEMP, $env:ProgramData) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
}

# A setup folder shaped like the client setup ZIP. version.txt in server\ and
# bundle\ tells which release is installed; e_sqlite3.dll stands in for a native dependency.
function New-Setup([string]$Version, [string]$ServerStub = $stubExe) {
    $setup = Join-Path $testRoot ('setup-' + $Version + '-' + [guid]::NewGuid().ToString('N'))
    New-ProductSetup $setup $ServerStub
    Set-Content "$setup\bundle\Contents\2025\version.txt" $Version
    Set-Content "$setup\server\e_sqlite3.dll" 'native'
    Set-Content "$setup\server\version.txt" $Version
    Write-ProductManifest $setup
    return $setup
}

# Runs a setup script in a child process of this shell. Refuses unless the
# profile folders it inherits are inside the test root.
function Invoke-Setup([string]$Script, [string[]]$Arguments = @()) {
    $root = [IO.Path]::GetFullPath($testRoot).TrimEnd('\') + '\'
    foreach ($p in $env:APPDATA, $env:LOCALAPPDATA, $env:USERPROFILE) {
        if (-not [IO.Path]::GetFullPath($p).StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Profile env is not sandboxed ($p); refusing to run $Script"
        }
    }
    $ErrorActionPreference = 'Continue'
    $resultFile = Join-Path $testRoot ('result-' + [guid]::NewGuid().ToString('N') + '.json')
    $output = & $shell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Script @Arguments -ResultPath $resultFile 2>&1 | Out-String
    $result = if (Test-Path -LiteralPath $resultFile) { Get-Content -Raw -LiteralPath $resultFile | ConvertFrom-Json } else { $null }
    return [pscustomobject]@{ExitCode=$LASTEXITCODE; Output=$output; Result=$result}
}

function Install([string]$Setup, [string[]]$Arguments = @()) { Invoke-Setup (Join-Path $Setup 'install.ps1') (@('-Years', '2025') + $Arguments) }

function Get-Leftovers {
    if (-not (Test-Path -LiteralPath $serverParent)) { return @() }
    return @(Get-ChildItem -LiteralPath $serverParent -Directory | Where-Object { $_.Name -match $leftoverPattern })
}

function Get-InstalledVersion { (Get-Content -LiteralPath "$currentDir\version.txt" -Raw).Trim() }

# Starts the installed stub so its exe is in use the way a running MCP server is.
# Claude Desktop starts the server with its own folder as the working directory:
# that folder cannot be renamed or deleted while the server runs.
function Start-Stub([string]$Exe) {
    $proc = Start-Process -FilePath $Exe -ArgumentList '--sleep' -WorkingDirectory (Split-Path -Parent $Exe) -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 500
    Assert (-not $proc.HasExited) 'Stub process did not keep running'
    return $proc
}
function Stop-Stub($Proc) {
    if ($Proc) { Stop-Process -Id $Proc.Id -Force -ErrorAction SilentlyContinue; $null = $Proc.WaitForExit(10000) }
}

function Assert-Ok($Run, [string]$What) {
    Assert ($Run.ExitCode -eq 0) ("{0} exited {1}: {2}" -f $What, $Run.ExitCode, $Run.Output)
}

try {
    $v1 = New-Setup '1.0.0'
    $v2 = New-Setup '2.0.0'
    $v3Failing = New-Setup '3.0.0' $failingStubExe

    Test 'Fresh install places bundle and server and exits 0' {
        $run = Install $v1
        Assert-Ok $run 'install'
        Assert (Test-Path -LiteralPath "$bundleDir\PackageContents.xml") 'Bundle not installed'
        Assert (Test-Path -LiteralPath "$currentDir\nwd-mcp.exe") 'Server exe not installed'
        Assert ((Get-InstalledVersion) -eq '1.0.0') 'Wrong server version installed'
        Assert ((Get-Leftovers).Count -eq 0) 'Backup folder left after a fresh install'
        Assert ($run.Result.mcp_entry.command -eq "$currentDir\nwd-mcp.exe") 'MCP command missing from the result'
        Assert ($run.Output -notmatch 'In use\s*:') 'Fresh install reported an in-use copy'
    }

    Test 'install.ps1 -WhatIf changes nothing' {
        $run = Install $v1 @('-WhatIf')
        Assert-Ok $run 'install -WhatIf'
        Assert (-not (Test-Path -LiteralPath $bundleDir)) 'Bundle written under -WhatIf'
        Assert (-not (Test-Path -LiteralPath $serverParent)) 'Server written under -WhatIf'
    }

    Test 'Upgrade with no running server swaps current and removes the backup' {
        Assert-Ok (Install $v1) 'install v1'
        $run = Install $v2
        Assert-Ok $run 'install v2'
        Assert ((Get-InstalledVersion) -eq '2.0.0') 'Server not upgraded'
        Assert ((Get-Content -LiteralPath "$bundleDir\Contents\2025\version.txt" -Raw).Trim() -eq '2.0.0') 'Bundle not upgraded'
        Assert ((Get-Leftovers).Count -eq 0) 'Backup kept although the old server was not running'
        Assert ($run.Output -notmatch 'In use\s*:') 'In-use copy reported although none was running'
    }

    Test 'IC-YRS-02 -Years changes only those years; without it every installed year follows the package' {
        # Both packages ship 2025 and 2027.
        $setups = foreach ($version in '1.0.0', '2.0.0', '3.0.0') {
            $setup = New-Setup $version
            Copy-Item -LiteralPath "$setup\bundle\Contents\2025" -Destination "$setup\bundle\Contents\2027" -Recurse
            Move-Item -LiteralPath "$setup\bundle\Contents\2027\Bimwright.Nwd.Plugin.Navis25.dll" -Destination "$setup\bundle\Contents\2027\Bimwright.Nwd.Plugin.Navis27.dll"
            Save-BundleManifest -OutPath "$setup\bundle\PackageContents.xml" -CoverYears @(2025, 2027) -TemplatePath (Join-Path $productRepo 'scripts/PackageContents.template.xml')
            Write-ProductManifest $setup
            $json = Get-Content -LiteralPath "$setup\manifest.json" -Raw | ConvertFrom-Json
            foreach ($field in 'packedYears', 'supportedYears', 'packedNavisworksYears', 'supportedNavisworksYears') { $json.$field = @(2025, 2027) }
            [IO.File]::WriteAllText("$setup\manifest.json", ($json | ConvertTo-Json -Depth 10))
            $setup
        }
        $installed = { @(2025, 2027 | ForEach-Object { (Get-Content -LiteralPath "$bundleDir\Contents\$_\version.txt" -Raw).Trim() }) -join ',' }
        $run = Invoke-Setup "$($setups[0])\install.ps1" @('-Years', '2025,2027')
        Assert ($run.ExitCode -eq 0 -and (& $installed) -eq '1.0.0,1.0.0') "First install: $($run.Output)"
        # Mark the installed 2027 entry, so a copy from the package shows.
        $xmlPath = "$bundleDir\PackageContents.xml"
        [IO.File]::WriteAllText($xmlPath, [IO.File]::ReadAllText($xmlPath).Replace('SeriesMax="Nw24"', 'SeriesMax="Nw99"'))
        $run = Invoke-Setup "$($setups[1])\install.ps1" @('-Years', '2025')
        Assert ($run.ExitCode -eq 0 -and (& $installed) -eq '2.0.0,1.0.0') "2025 only: $(& $installed) $($run.Output)"
        Assert ((@($run.Result.plugins | ForEach-Object { "$($_.year) $($_.action)" }) -join ', ') -eq '2025 updated, 2027 unchanged') "Plugins: $($run.Result.plugins | ConvertTo-Json -Compress)"
        Assert (@($run.Result.warnings | Where-Object { $_.code -eq 'MANAGED_YEAR_KEPT' -and $_.message -match '2027' }).Count -eq 1) 'No warning about 2027'
        [xml]$xml = [IO.File]::ReadAllText($xmlPath)
        $entries = @($xml.ApplicationPackage.Components | ForEach-Object { '{0} {1}' -f $_.ComponentEntry.AppName, $_.RuntimeRequirements.SeriesMax } | Sort-Object) -join '; '
        Assert ($entries -eq 'Bimwright.Nwd.Plugin.Navis25 Nw22; Bimwright.Nwd.Plugin.Navis27 Nw99') "PackageContents.xml: $entries"
        $run = Invoke-Setup "$($setups[2])\install.ps1"
        Assert ($run.ExitCode -eq 0 -and (& $installed) -eq '3.0.0,3.0.0') "Without -Years: $(& $installed) $($run.Output)"
    }
    Test 'IC-HST-03 Upgrade while the old server runs exits 0, keeps the old copy whole and reports it; next install sweeps it' {
        Assert-Ok (Install $v1) 'install v1'
        $proc = Start-Stub "$currentDir\nwd-mcp.exe"
        try {
            $run = Install $v2
            Assert-Ok $run 'install v2 while the old server runs'
            Assert ((Get-InstalledVersion) -eq '2.0.0') 'New server not in place'
            $kept = @(Get-Leftovers)
            Assert ($kept.Count -eq 1) ("Expected one kept copy, found {0}" -f $kept.Count)
            $backup = $kept[0].FullName
            foreach ($name in 'nwd-mcp.exe', 'e_sqlite3.dll', 'version.txt') {
                Assert (Test-Path -LiteralPath (Join-Path $backup $name)) "Kept copy lost $name"
            }
            Assert ((Get-Content -LiteralPath "$backup\version.txt" -Raw).Trim() -eq '1.0.0') 'Kept copy is not the old server'
            Assert ($run.Output -match ('In use\s*:\s*' + [regex]::Escape($backup))) "In-use line missing: $($run.Output)"
            Assert (@($run.Result.next_steps | Where-Object { $_.code -eq 'RESTART_CLIENT' }).Count -eq 1) 'No RESTART_CLIENT step'

            # Still running: a second install keeps it and removes its own free copy.
            $run = Install $v2
            Assert-Ok $run 'second install while the old server runs'
            $kept = @(Get-Leftovers)
            Assert ($kept.Count -eq 1 -and $kept[0].FullName -eq $backup) 'Running copy not kept, or the free copy of the second install not removed'
            Assert (Test-Path -LiteralPath "$backup\e_sqlite3.dll") 'Running copy lost files on the second install'
            Assert ($run.Output -match 'In use\s*:') 'Running copy not reported on the second install'
        } finally { Stop-Stub $proc }

        $run = Install $v2
        Assert-Ok $run 'install after the old server stopped'
        Assert ((Get-Leftovers).Count -eq 0) 'Released copy not swept'
        Assert ($run.Output -notmatch 'In use\s*:') 'In-use reported after the server stopped'
        Assert ((Get-InstalledVersion) -eq '2.0.0') 'Server wrong after the sweep'
    }

    Test 'IC-HST-03 A failed upgrade while the old server runs from server\current puts it back in place and exits 50' {
        Assert-Ok (Install $v1) 'install v1'
        $proc = Start-Stub "$currentDir\nwd-mcp.exe"
        try {
            $run = Install $v3Failing
            Assert ($run.ExitCode -eq 50) "Failed upgrade exited $($run.ExitCode): $($run.Output)"
            # The swap itself worked; the start check of the new server failed and undid it.
            Assert ($run.Output -match 'could not start \(exit code 1\)') "Failed for another reason: $($run.Output)"
            Assert ((Get-InstalledVersion) -eq '1.0.0') 'Old server not back in server\current'
            foreach ($name in 'nwd-mcp.exe', 'e_sqlite3.dll', 'version.txt') {
                Assert (Test-Path -LiteralPath (Join-Path $currentDir $name)) "server\current lost $name"
            }
            Assert ((Get-Leftovers).Count -eq 0) 'Backup folder left after the rollback'
            Assert (-not $proc.HasExited) 'The running server stopped'
        } finally { Stop-Stub $proc }
    }

    Test 'Leftover copies from earlier runs (2.5.x current.backup-* too) are swept, running ones skipped, other folders kept' {
        Assert-Ok (Install $v1) 'install v1'
        $free1 = Join-Path $serverParent ('current.backup-' + [guid]::NewGuid().ToString('N'))
        $free2 = Join-Path $serverParent ('current.nwdmcp-rollback-' + [guid]::NewGuid().ToString('N'))
        $locked = Join-Path $serverParent ('current.backup-' + [guid]::NewGuid().ToString('N'))
        $versioned = Join-Path $serverParent '0.9.0'
        $other = Join-Path $serverParent 'current.backup-mine'
        New-Item -ItemType Directory -Path $free1, $free2, $locked, $versioned, $other -Force | Out-Null
        Copy-Item -LiteralPath $stubExe -Destination "$free1\nwd-mcp.exe"
        Set-Content "$free1\e_sqlite3.dll" 'native'
        Set-Content "$free2\leftover.txt" 'no exe'
        Copy-Item -LiteralPath $stubExe -Destination "$locked\nwd-mcp.exe"
        Set-Content "$locked\e_sqlite3.dll" 'native'
        Set-Content "$versioned\nwd-mcp.exe" 'old'
        Set-Content "$other\keep.txt" 'keep'
        $proc = Start-Stub "$locked\nwd-mcp.exe"
        try {
            $run = Install $v2
            Assert-Ok $run 'install with leftovers'
            Assert (-not (Test-Path -LiteralPath $free1)) 'Free 2.5.x leftover not swept'
            Assert (-not (Test-Path -LiteralPath $free2)) 'Free rollback leftover not swept'
            Assert (Test-Path -LiteralPath "$locked\e_sqlite3.dll") 'Running leftover lost files'
            Assert ($run.Output -match ('In use\s*:\s*.*' + [regex]::Escape($locked))) 'Running leftover not reported in use'
            Assert (Test-Path -LiteralPath "$versioned\nwd-mcp.exe") 'Versioned server copy removed'
            Assert (Test-Path -LiteralPath "$other\keep.txt") 'Folder outside the leftover pattern removed'
            Assert ((Get-InstalledVersion) -eq '2.0.0') 'Server not upgraded'
        } finally { Stop-Stub $proc }
    }

    Test 'A failed swap restores the previous server, exits 50 and leaves no staging folder' {
        Assert-Ok (Install $v1) 'install v1'
        # An open handle without delete sharing blocks the rename of current itself.
        $handle = [IO.File]::Open("$currentDir\e_sqlite3.dll", 'Open', 'Read', 'None')
        try { $run = Install $v2 } finally { $handle.Dispose() }
        Assert ($run.ExitCode -eq 50) "Failed swap exited $($run.ExitCode): $($run.Output)"
        Assert ((Get-InstalledVersion) -eq '1.0.0') 'Previous server not intact after the failed swap'
        Assert (Test-Path -LiteralPath "$currentDir\nwd-mcp.exe") 'Previous server exe missing after the failed swap'
        Assert ((Get-Leftovers).Count -eq 0) 'Backup folder left after the failed swap'
        Assert (@(Get-ChildItem -LiteralPath $env:TEMP -Directory -Filter 'nwdmcp-install-*').Count -eq 0) 'Staging folder left after the failed swap'
    }

    $userData = @('nwdmcp.config.json', 'reports\r1.json', 'baked\tool.cs', 'logs\a.log', 'nwd-mcp-calls.jsonl')
    function New-InstalledWithData {
        Assert-Ok (Install $v1) 'install v1'
        New-Item -ItemType Directory -Path "$dataRoot\spill", "$dataRoot\reports", "$dataRoot\baked", "$dataRoot\logs" -Force | Out-Null
        Set-Content "$dataRoot\spill\x.json" '{}'
        foreach ($f in $userData) { Set-Content (Join-Path $dataRoot $f) 'data' }
    }

    Test 'uninstall.ps1 -WhatIf changes nothing' {
        New-InstalledWithData
        $run = Invoke-Setup (Join-Path $v1 'uninstall.ps1') @('-WhatIf')
        Assert-Ok $run 'uninstall -WhatIf'
        Assert (Test-Path -LiteralPath "$bundleDir\PackageContents.xml") 'Bundle removed under -WhatIf'
        Assert (Test-Path -LiteralPath "$currentDir\nwd-mcp.exe") 'Server removed under -WhatIf'
        Assert (Test-Path -LiteralPath "$dataRoot\spill\x.json") 'Spill removed under -WhatIf'
    }

    Test 'IC-PAR-03 uninstall.ps1 without -Yes prints the plan, exits 2 and removes nothing' {
        New-InstalledWithData
        $run = Invoke-Setup (Join-Path $v1 'uninstall.ps1')
        Assert ($run.ExitCode -eq 2) "uninstall without -Yes exited $($run.ExitCode)"
        Assert (Test-Path -LiteralPath "$bundleDir\PackageContents.xml") 'Bundle removed without confirmation'
        Assert (Test-Path -LiteralPath "$currentDir\nwd-mcp.exe") 'Server removed without confirmation'
        Assert (Test-Path -LiteralPath "$dataRoot\spill\x.json") 'Spill removed without confirmation'
    }

    Test 'uninstall.ps1 -Yes removes bundle, server and spill and keeps user data' {
        New-InstalledWithData
        $run = Invoke-Setup (Join-Path $v1 'uninstall.ps1') @('-Yes')
        Assert-Ok $run 'uninstall -Yes'
        Assert (-not (Test-Path -LiteralPath $bundleDir)) 'Bundle not removed'
        Assert (-not (Test-Path -LiteralPath $serverParent)) 'Server not removed'
        Assert (-not (Test-Path -LiteralPath "$dataRoot\spill")) 'Spill not removed'
        foreach ($f in $userData) { Assert (Test-Path -LiteralPath (Join-Path $dataRoot $f)) "User data removed: $f" }
    }

    Test 'IC-UNI-01 install.ps1 -Uninstall removes the bundle and keeps the server' {
        Assert-Ok (Install $v1) 'install v1'
        $run = Invoke-Setup (Join-Path $v1 'install.ps1') @('-Uninstall')
        Assert-Ok $run 'install -Uninstall'
        Assert (-not (Test-Path -LiteralPath $bundleDir)) 'Bundle not removed'
        Assert (Test-Path -LiteralPath "$currentDir\nwd-mcp.exe") 'Server removed by -Uninstall'
    }
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
    $report = [ordered]@{
        powershell = $PSVersionTable.PSVersion.ToString()
        results = @($results.ToArray())
    }
    if ($ResultPath) { $report | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $ResultPath -Encoding UTF8 }
    # Only remove the uniquely named test folder under the temp root.
    $resolved = [IO.Path]::GetFullPath($testRoot)
    $tempRoot = [IO.Path]::GetFullPath($TestRootParent).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe test cleanup path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
}
$failed = @($results | Where-Object { -not $_.passed }).Count
Write-Host ("{0} passed, {1} failed" -f ($results.Count - $failed), $failed)
if ($failed) { exit 1 }
