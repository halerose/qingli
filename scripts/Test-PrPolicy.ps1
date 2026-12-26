param(
    [string[]]$TrackedFiles,
    [string]$PrTitle,
    [switch]$RequirePrTitle,
    [string]$RepositoryRoot
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($PSBoundParameters.ContainsKey('RepositoryRoot') -and -not [string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    $repoRoot = $RepositoryRoot
    if (![IO.Path]::IsPathRooted($repoRoot)) {
        $repoRoot = Join-Path (Get-Location).ProviderPath $repoRoot
    }
    $repoRoot = [IO.Path]::GetFullPath($repoRoot)
} else {
    $repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}
$conventionalTitlePattern = '^(feat|fix|docs|style|refactor|perf|test|build|ci|chore|revert)(\([a-zA-Z0-9._/-]+\))?!?: \S(?:.*\S)?\z'
$prohibitedFileNames = @('agents.md', 'claude.md', 'gemini.md', 'codex.md', '.cursorrules', '.cursorignore', '.cursorindexingignore', '.roomodes')
$prohibitedDirectoryNames = @('.commandcode', '.oil-ui', '.roo', '.cursor')
$prohibitedNamePrefixes = @('.claude', '.agents', '.codex', '.windsurf', '.aider', '.clinerules')
$prohibitedGitHubFileNames = @('copilot-instructions.md')
$prohibitedGitHubDirectoryNames = @('instructions', 'prompts', 'agents')

function Test-ProhibitedAiPath([string]$path) {
    $normalized = $path.Trim().Replace('\', '/')
    while ($normalized.StartsWith('./')) { $normalized = $normalized.Substring(2) }
    $normalized = $normalized.TrimStart('/')
    if (!$normalized) { return $false }
    $hasTrailingSlash = $normalized.EndsWith('/')

    $segments = @($normalized.ToLowerInvariant().Split('/') | Where-Object { $_ -ne '' })
    for ($index = 0; $index -lt $segments.Count; $index++) {
        $segment = $segments[$index]
        if ($segment -in $prohibitedFileNames) { return $true }
        if ($segment -in $prohibitedDirectoryNames) { return $true }
        foreach ($prefix in $prohibitedNamePrefixes) {
            if ($segment.StartsWith($prefix)) { return $true }
        }
        if ($segment -eq '.github' -and $index + 1 -lt $segments.Count) {
            $nextSegment = $segments[$index + 1]
            if ($nextSegment -in $prohibitedGitHubFileNames) { return $true }
            if ($nextSegment -in $prohibitedGitHubDirectoryNames -and ($index + 2 -lt $segments.Count -or $hasTrailingSlash)) { return $true }
        }
    }
    return $false
}

if ($PSBoundParameters.ContainsKey('TrackedFiles')) {
    $tracked = @($TrackedFiles | Where-Object { $null -ne $_ } | ForEach-Object { [string]$_ })
} else {
    $previousOutputEncoding = [Console]::OutputEncoding
    try {
        [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
        $rawTrackedOutput = @(& git -C $repoRoot ls-files -z)
        $gitExitCode = $LASTEXITCODE
    } finally {
        [Console]::OutputEncoding = $previousOutputEncoding
    }
    if ($gitExitCode -ne 0) {
        throw "Could not list tracked files with git ls-files -z (exit code $gitExitCode)."
    }
    $tracked = @((@($rawTrackedOutput) -join '') -split "`0" | Where-Object { $_ -ne '' })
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
        throw "PR title '$shownTitle' does not follow Conventional Commits. Use '<type>(optional-scope)!: summary' with a non-empty summary, no leading or trailing whitespace, and a space after the colon, for example 'feat(cleaner): add safe cache preview' or 'fix: 修复扫描崩溃'."
    }
    Write-Output "PASS: PR title follows Conventional Commits: $title"
}
