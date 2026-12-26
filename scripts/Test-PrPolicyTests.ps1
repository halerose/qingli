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

function Format-DisplayTitle([string]$title) {
    return $title.Replace("`r", '\r').Replace("`n", '\n').Replace("`t", '\t')
}

function Remove-TemporaryDirectory([string]$path) {
    if (!(Test-Path -LiteralPath $path)) { return }
    Get-ChildItem -LiteralPath $path -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            if ($_.Attributes -band [IO.FileAttributes]::ReadOnly) {
                $_.Attributes = $_.Attributes -bxor [IO.FileAttributes]::ReadOnly
            }
        } catch { }
    }
    Remove-Item -LiteralPath $path -Recurse -Force
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('purge-pr-policy-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempRoot | Out-Null

try {
    $env:PR_TITLE = $null

    Assert-Allowed 'clean tracked file list' { & $policyScript -TrackedFiles $cleanFiles }
    Assert-Allowed 'empty tracked file list' { & $policyScript -TrackedFiles @() }

    $allowedEdgePaths = @(
        'docs/.cursor-position',
        'docs/.cursor-position/notes.md',
        '.cursor-position',
        'docs/.cursorrules.example',
        'docs/copilot-instructions.md',
        'docs/instructions/guide.md',
        '.github/workflows/verify.yml',
        '.github/PULL_REQUEST_TEMPLATE.md',
        '.github/instructions.md',
        '.github/prompts.md',
        '.github/instructions',
        '.github/copilot-instructions.md.example',
        'docs/.oil-ui-backup/readme.md'
    )
    foreach ($path in $allowedEdgePaths) {
        Assert-Allowed "allowed edge path '$path'" { & $policyScript -TrackedFiles @('README.md', $path) }
    }

    $validTitles = @(
        'feat: add safe cache preview',
        'fix(cleaner): handle locked files',
        'feat(ui)!: redesign overview tabs',
        'feat!: add safe cache preview',
        'fix(cleaner)!: 支持中文破坏性变更',
        'refactor!: drop legacy settings',
        'docs: 更新发布说明',
        'docs: explain the ! breaking marker',
        'fix: 修',
        'fix(beta): 修复中文摘要与英文摘要 mixed summary',
        'feat(ui/overview): add overview filters'
    )
    foreach ($title in $validTitles) {
        Assert-Allowed "valid PR title '$title'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle $title }
    }
    foreach ($type in @('feat', 'fix', 'docs', 'style', 'refactor', 'perf', 'test', 'build', 'ci', 'chore', 'revert')) {
        Assert-Allowed "valid PR title type '$type'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle "${type}: apply ${type} update" }
    }

    $invalidTitles = @(
        @{ Label = 'summary without type'; Title = 'add pull request template' },
        @{ Label = 'unknown type'; Title = 'feature: add pull request template' },
        @{ Label = 'empty summary'; Title = 'feat: ' },
        @{ Label = 'whitespace summary'; Title = 'feat:    ' },
        @{ Label = 'missing space after colon'; Title = 'feat:' },
        @{ Label = 'leading space'; Title = ' feat: add pull request template' },
        @{ Label = 'missing summary space'; Title = 'feat:add pull request template' },
        @{ Label = 'extra space after colon'; Title = 'feat:  add pull request template' },
        @{ Label = 'title-case type'; Title = 'Feat: add pull request template' },
        @{ Label = 'uppercase type'; Title = 'FEAT: add pull request template' },
        @{ Label = 'mixed-case scoped type'; Title = 'Fix(cleaner): handle locked files' },
        @{ Label = 'trailing newline'; Title = "feat: add safe cache preview`n" },
        @{ Label = 'trailing CRLF'; Title = "feat: add safe cache preview`r`n" },
        @{ Label = 'leading newline'; Title = "`nfeat: add safe cache preview" },
        @{ Label = 'embedded newline'; Title = "feat: add safe cache preview`nsecond line" },
        @{ Label = 'trailing space'; Title = 'feat: add safe cache preview ' },
        @{ Label = 'trailing tab'; Title = "feat: add safe cache preview`t" },
        @{ Label = 'Chinese trailing space'; Title = 'docs: 更新发布说明 ' },
        @{ Label = 'Chinese missing summary space'; Title = 'docs:更新发布说明' },
        @{ Label = 'full-width colon'; Title = 'docs：更新发布说明' },
        @{ Label = 'double breaking marker'; Title = 'feat!!: add safe cache preview' },
        @{ Label = 'space before breaking marker'; Title = 'feat !: add safe cache preview' },
        @{ Label = 'space after breaking marker'; Title = 'feat(ui)! : add safe cache preview' },
        @{ Label = 'empty scope'; Title = 'feat(): add safe cache preview' },
        @{ Label = 'scope with space'; Title = 'feat(bad scope): add safe cache preview' },
        @{ Label = 'breaking marker without type'; Title = '!: add safe cache preview' },
        @{ Label = 'breaking marker without summary'; Title = 'feat!: ' }
    )
    foreach ($case in $invalidTitles) {
        $title = [string]$case.Title
        $display = Format-DisplayTitle $title
        Assert-Rejected "invalid PR title ($($case.Label)): '$display'" { & $policyScript -TrackedFiles $cleanFiles -PrTitle $title } @('Conventional Commits')
    }

    Assert-Rejected 'missing required PR title' { & $policyScript -TrackedFiles $cleanFiles -RequirePrTitle } @('Conventional Commits')
    Assert-Rejected 'empty PR title argument' { & $policyScript -TrackedFiles $cleanFiles -PrTitle '' } @('Conventional Commits')

    $env:PR_TITLE = 'docs: update pull request template'
    Assert-Allowed 'valid PR title from environment' { & $policyScript -TrackedFiles $cleanFiles }
    $env:PR_TITLE = 'update pull request template'
    Assert-Rejected 'invalid PR title from environment' { & $policyScript -TrackedFiles $cleanFiles } @('Conventional Commits')
    $env:PR_TITLE = "docs: update pull request template`n"
    Assert-Rejected 'PR title with trailing newline from environment' { & $policyScript -TrackedFiles $cleanFiles } @('Conventional Commits')
    $env:PR_TITLE = '   '
    Assert-Allowed 'whitespace environment PR title is ignored without requirement' { & $policyScript -TrackedFiles $cleanFiles }
    Assert-Rejected 'whitespace environment PR title with requirement' { & $policyScript -TrackedFiles $cleanFiles -RequirePrTitle } @('Conventional Commits')
    $env:PR_TITLE = $null

    $prohibitedPaths = @(
        'AGENTS.md',
        'sub/CLAUDE.md',
        'docs/nested/GEMINI.md',
        '.commandcode/config.json',
        '.cursorrules',
        'docs/.cursorrules',
        '.cursorignore',
        'docs/.cursorignore',
        '.cursorindexingignore',
        '.cursor/rules/main.mdc',
        'docs/.cursor/settings.json',
        '.agents/skills/x.md',
        '.claude/settings.json',
        '.oil-ui/state.json',
        '.roomodes',
        '.github/copilot-instructions.md',
        'sub/.github/copilot-instructions.md',
        'sub\.github\copilot-instructions.md',
        '.github/instructions/ts.instructions.md',
        'sub/.github/instructions/ts.md',
        '.github/instructions/',
        '.github/prompts/review.prompt.md',
        'sub/.github/prompts/review.prompt.md',
        'sub/.github/prompts/',
        '.github/agents/helper.md',
        'sub/.github/agents/helper.md',
        'sub/.github/agents/',
        'sub/Agents.md'
    )
    foreach ($path in $prohibitedPaths) {
        Assert-Rejected "prohibited path '$path'" { & $policyScript -TrackedFiles @('README.md', $path) } @($path)
    }

    Assert-Rejected 'multiple prohibited paths' {
        & $policyScript -TrackedFiles @('README.md', '.claude/settings.json', 'sub/AGENTS.md', '.commandcode/config.json', 'sub/.github/copilot-instructions.md')
    } @('.claude/settings.json', 'sub/AGENTS.md', '.commandcode/config.json', 'sub/.github/copilot-instructions.md')

    $env:PR_TITLE = $null
    $tempRepository = Join-Path $tempRoot 'repository'
    New-Item -ItemType Directory -Path $tempRepository -Force | Out-Null
    & git -C $tempRepository init -q
    if ($LASTEXITCODE -ne 0) { throw "Could not initialize temporary git repository (exit code $LASTEXITCODE)." }
    & git -C $tempRepository config core.autocrlf false
    if ($LASTEXITCODE -ne 0) { throw "Could not configure temporary git repository (exit code $LASTEXITCODE)." }

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    New-Item -ItemType Directory -Path (Join-Path $tempRepository 'docs/releases') -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $tempRepository 'README.md'), "# Temporary policy fixture`n", $utf8NoBom)
    [IO.File]::WriteAllText((Join-Path $tempRepository 'docs/releases/next.md'), "# Next release`n", $utf8NoBom)
    & git -C $tempRepository add --all
    if ($LASTEXITCODE -ne 0) { throw "Could not stage clean fixture files (exit code $LASTEXITCODE)." }

    Assert-Allowed 'clean temporary git repository' { & $policyScript -RepositoryRoot $tempRepository }
    $cleanRepositoryOutput = @(& $policyScript -RepositoryRoot $tempRepository)
    if (($cleanRepositoryOutput -join "`n").IndexOf('PASS: none of the 2 tracked files are prohibited', [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "Clean temporary git repository reported an unexpected tracked file count: $($cleanRepositoryOutput -join ' | ')"
    }
    Write-Output 'PASS: clean temporary git repository reports exactly 2 tracked files.'

    $emptyRepository = Join-Path $tempRoot 'empty-repository'
    New-Item -ItemType Directory -Path $emptyRepository -Force | Out-Null
    & git -C $emptyRepository init -q
    if ($LASTEXITCODE -ne 0) { throw "Could not initialize empty git repository fixture (exit code $LASTEXITCODE)." }
    $emptyRepositoryOutput = @(& $policyScript -RepositoryRoot $emptyRepository)
    if (($emptyRepositoryOutput -join "`n").IndexOf('PASS: none of the 0 tracked files are prohibited', [StringComparison]::OrdinalIgnoreCase) -lt 0) {
        throw "Empty temporary git repository was not reported as empty: $($emptyRepositoryOutput -join ' | ')"
    }
    Write-Output 'PASS: empty temporary git repository reports 0 tracked files.'

    $chineseDirectory = Join-Path $tempRepository 'docs/中文'
    New-Item -ItemType Directory -Path $chineseDirectory -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $chineseDirectory 'AGENTS.md'), "# Local agent rules`n", $utf8NoBom)
    & git -C $tempRepository add --all
    if ($LASTEXITCODE -ne 0) { throw "Could not stage non-ASCII policy fixture (exit code $LASTEXITCODE)." }

    Assert-Rejected 'non-ASCII AGENTS.md path from real git ls-files -z output' { & $policyScript -RepositoryRoot $tempRepository } @('docs/中文/AGENTS.md')

    $missingRepository = Join-Path $tempRoot 'missing-repository'
    Assert-Rejected 'git ls-files -z non-zero exit' { & $policyScript -RepositoryRoot $missingRepository } @('git ls-files -z', 'exit code')

    # The missing-repository case intentionally leaves git's exit code nonzero.
    # GitHub Actions propagates LASTEXITCODE even after the expected error was caught.
    $global:LASTEXITCODE = 0

    Write-Output 'PASS: all PR policy checks verified.'
} finally {
    [Environment]::SetEnvironmentVariable('PR_TITLE', $savedPrTitle, 'Process')
    Remove-TemporaryDirectory $tempRoot
    if (Test-Path -LiteralPath $tempRoot) {
        throw "Temporary PR policy test directory was not removed: $tempRoot"
    }
}
