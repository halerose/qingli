$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$policyScript = Join-Path $PSScriptRoot 'Test-PrPolicy.ps1'
$cleanFiles = @('README.md', 'docs/releases/next.md', 'scripts/Test-PrPolicy.ps1', 'Services/AppCache.cs')
$savedPrTitle = [Environment]::GetEnvironmentVariable('PR_TITLE', 'Process')

function Assert-Allowed([string]$label, [scriptblock]$action) {
    try {
        $output = @(& $action)
    } catch {
        throw "$label was rejected unexpectedly: $($_.Exception.Message)"
    }
    if (!@($output | Where-Object { [string]$_ -like 'PASS:*' }).Count) { throw "$label did not report a PASS result." }
    Write-Output "PASS: $label."
}

function Assert-Rejected([string]$label, [scriptblock]$action, [string[]]$expectedSubstrings) {
    $failure = $null
    try { & $action | Out-Null } catch { $failure = $_.ToString() }
    if (!$failure) { throw "$label was not rejected." }
    foreach ($expected in $expectedSubstrings) {
        if ($failure.IndexOf($expected, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
            throw "$label was rejected without '$expected': $failure"
        }
    }
    Write-Output "PASS: $label was rejected."
}

try {
    $env:PR_TITLE = $null

    Assert-Allowed 'clean tracked file list' { & $policyScript -TrackedFiles $cleanFiles }
    Assert-Allowed 'empty tracked file list' { & $policyScript -TrackedFiles @() }

    $validTitles = @(
        'feat: add safe cache preview',
        'fix(cleaner): handle locked files',
        'feat(ui)!: redesign overview tabs',
        'refactor!: drop legacy settings',
        'docs: 更新发布说明',
        'fix(beta): 修复中文摘要与英文摘要 mixed summary'
    )
    foreach ($title in $validTitles) {
        Assert-Allowed "valid PR title '$title'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle $title }
    }
    foreach ($type in @('feat', 'fix', 'docs', 'style', 'refactor', 'perf', 'test', 'build', 'ci', 'chore', 'revert')) {
        Assert-Allowed "valid PR title type '$type'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle "${type}: apply ${type} update" }
    }

    $invalidTitles = @(
        'add pull request template',
        'feature: add pull request template',
        'feat: ',
        'feat:    ',
        'feat:',
        ' feat: add pull request template',
        'feat:add pull request template',
        'Feat: add pull request template',
        'feat(bad scope): add pull request template'
    )
    foreach ($title in $invalidTitles) {
        Assert-Rejected "invalid PR title '$title'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle $title } @('Conventional Commits')
    }

    Assert-Rejected 'missing required PR title' { & $policyScript -TrackedFiles $cleanFiles -RequirePrTitle } @('Conventional Commits')
    Assert-Rejected 'empty PR title argument' { & $policyScript -TrackedFiles $cleanFiles -PrTitle '' } @('Conventional Commits')

    $env:PR_TITLE = 'docs: update pull request template'
    Assert-Allowed 'valid PR title from environment' { & $policyScript -TrackedFiles $cleanFiles }
    $env:PR_TITLE = 'update pull request template'
    Assert-Rejected 'invalid PR title from environment' { & $policyScript -TrackedFiles $cleanFiles } @('Conventional Commits')
    $env:PR_TITLE = '   '
    Assert-Allowed 'whitespace environment PR title is ignored without requirement' { & $policyScript -TrackedFiles $cleanFiles }
    $env:PR_TITLE = $null

    $prohibitedPaths = @(
        'AGENTS.md',
        'sub/CLAUDE.md',
        'docs/nested/GEMINI.md',
        '.commandcode/config.json',
        '.cursorrules',
        '.agents/skills/x.md',
        '.claude/settings.json',
        '.cursor/rules/main.mdc',
        '.oil-ui/state.json',
        '.github/copilot-instructions.md',
        'sub/Agents.md'
    )
    foreach ($path in $prohibitedPaths) {
        Assert-Rejected "prohibited path '$path'" { & $policyScript -TrackedFiles @('README.md', $path) } @($path)
    }

    Assert-Rejected 'multiple prohibited paths' {
        & $policyScript -TrackedFiles @('README.md', '.claude/settings.json', 'sub/AGENTS.md', '.commandcode/config.json')
    } @('.claude/settings.json', 'sub/AGENTS.md', '.commandcode/config.json')

    Write-Output 'PASS: all PR policy checks verified.'
} finally {
    [Environment]::SetEnvironmentVariable('PR_TITLE', $savedPrTitle, 'Process')
}
