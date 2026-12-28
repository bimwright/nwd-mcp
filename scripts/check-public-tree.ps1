#Requires -Version 7.0
[CmdletBinding()]
param([string]$RepoRoot = (Split-Path -Parent $PSScriptRoot))

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
# Every document in this public repo is listed here. A new one is added on purpose, after a check that it is
# product documentation; notes, plans and raw evidence stay outside the repo.
$publicDocs = @(
    'README.md', 'README.vi.md', 'README.ja.md', 'README.zh-CN.md',
    'CHANGELOG.md', 'CONTRIBUTING.md', 'CODE_OF_CONDUCT.md', 'PRIVACY.md', 'SECURITY.md',
    'ARCHITECTURE.md', 'AGENTS.md',
    'docs/install.md', 'docs/mcp-client-wiring.md', 'docs/tools.md', 'docs/toolbaker.md',
    'docs/configuration.md', 'docs/safety.md', 'docs/host-ui.md', 'docs/workflows.md',
    'docs/readme-contract.json',
    'docs/testing/manual-smoke.md', 'docs/testing/toast-parity.md',
    # Ships in the Setup ZIP as AGENTS.md (the install flow for AI agents).
    'scripts/setup-AGENTS.md'
)
$privatePath = '(^|/)(\.(artifacts[^/]*|worktrees|claude|cursor|kilo|agents|openclaude)|internal-docs|analysis|artifacts|runs|spikes)(/|$)|^docs/(superpowers|design|reviews|research-archive|archive)/|(^|/)codemap\.md$'
$paths = @(& git -c core.quotepath=false -C $RepoRoot ls-files --cached --others --exclude-standard --deduplicate)
if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate the public Git tree.' }
$violations = @(
    foreach ($path in $paths) {
        # A staged or pending deletion must not make a local preflight fail.
        if (-not (Test-Path -LiteralPath (Join-Path $RepoRoot $path))) { continue }
        $allowedDoc = $path -in $publicDocs -or $path -match '^docs/benchmarks/[^/]+\.md$'
        if ($path -match $privatePath -or
            ($path -match '\.(md|mdx|markdown|rst|txt|canvas|docx?|pdf)$' -and -not $allowedDoc) -or
            ($path.StartsWith('docs/', [StringComparison]::OrdinalIgnoreCase) -and -not $allowedDoc)) {
            $path
        }
    }
)
if ($violations.Count) { throw "Files need relocation to private documentation:`n$($violations -join "`n")" }
'Public tree check passed. This path check is not a secret scanner or a history audit.'
