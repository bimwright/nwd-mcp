#Requires -Version 5.1
<#
.SYNOPSIS
    Remove nwd-mcp from this machine: same as uninstall-all.ps1 (BW-INSTALL-001).
    Without -Yes it prints the plan and changes nothing. Arguments are passed on.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param([switch]$Yes, [switch]$KeepLogs, [switch]$Purge, [string]$ResultPath)
& (Join-Path $PSScriptRoot 'uninstall-all.ps1') @PSBoundParameters
exit $LASTEXITCODE
