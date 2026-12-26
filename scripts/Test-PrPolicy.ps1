param(
    [string[]]$TrackedFiles,
    [string]$PrTitle,
    [switch]$RequirePrTitle
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$conventionalTitlePattern = '^(feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(\([a-zA-Z0-9._/-]+\))?!?: \S.*$'
$prohibitedFileNames = @('agents.md', 'claude.md', 'gemini.md', 'codex.md', '.cursorrules', '.roomodes')
$prohibitedDirectoryNames = @('.commandcode', '.oil-ui', '.roo')
$prohibitedNamePrefixes = @('.cursor', '.claude', '.agents', '.codex', '.windsurf', '.aider', '.clinerules')
$prohibitedGitHubFiles = @('.github/copilot-instructions.md')
$prohibitedGitHubDirectories = @('.github/instructions', '.github/prompts', '.github/agents')

function Test-ProhibitedAiPath([string]$path) {
    $normalized = $path.Trim().Replace('\', '/')
    while ($normalized.StartsWith('./')) { $normalized = $normalized.Substring(2) }
    $normalized = $normalized.TrimStart('/')
    if (!$normalized) { return $false }

    $lowerPath = $normalized.ToLowerInvariant()
    if ($lowerPath -in $prohibitedGitHubFiles) { return $true }
    foreach ($directory in $prohibitedGitHubDirectories) {
        if ($lowerPath.StartsWith($directory + '/')) { return $true }
    }

    foreach ($segment in $lowerPath.Split('/')) {
        if (!$segment) { continue }
        if ($segment -in $prohibitedFileNames) { return $true }
        if ($segment -in $prohibitedDirectoryNames) { return $true }
        foreach ($prefix in $prohibitedNamePrefixes) {
            if ($segment.StartsWith($prefix)) { return $true }
        }
    }
    return $false
}

if ($PSBoundParameters.ContainsKey('TrackedFiles')) {
    $tracked = @($TrackedFiles | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_ })
} else {
    $tracked = @(& git -C $repoRoot ls-files)
    if ($LASTEXITCODE -ne 0) {
        throw "Could not list tracked files with git ls-files (exit code $LASTEXITCODE)."
    }
}

$violations = @($tracked | Where-Object { Test-ProhibitedAiPath $_ })
if ($violations.Count -gt 0) {
    throw "Prohibited AI rule or local tool files must not be tracked: $($violations -join ', '). Remove these paths from the branch and keep them local."
}
Write-Output "PASS: none of the $($tracked.Count) tracked files are prohibited AI rule or local tool files."

$hasTitleArgument = $PSBoundParameters.ContainsKey('PrTitle')
$environmentTitle = $env:PR_TITLE
$shouldCheckTitle = $RequirePrTitle -or $hasTitleArgument -or -not [string]::IsNullOrWhiteSpace($environmentTitle)
if ($shouldCheckTitle) {
    $title = $environmentTitle
    if ($hasTitleArgument) { $title = $PrTitle }
    if ([string]::IsNullOrWhiteSpace($title) -or ![Regex]::IsMatch($title, $conventionalTitlePattern)) {
        $shownTitle = if ($null -eq $title) { '' } else { $title }
        throw "PR title '$shownTitle' does not follow Conventional Commits. Use '<type>(optional-scope)!: summary' with a non-empty summary and a space after the colon, for example 'feat(cleaner): add safe cache preview' or 'fix: 修复扫描崩溃'."
    }
    Write-Output "PASS: PR title follows Conventional Commits: $title"
}
