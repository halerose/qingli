$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$failures = [Collections.Generic.List[string]]::new()

function Add-Failure([string]$message) {
    $script:failures.Add($message)
    Write-Output "FAIL: $message"
}

function Get-MarkdownLinesWithoutCode([string]$path) {
    $lines = [IO.File]::ReadAllText($path) -split "`r?`n", 0
    $visibleLines = [Collections.Generic.List[string]]::new()
    $fenceCharacter = $null
    $fenceLength = 0

    foreach ($line in $lines) {
        if ($fenceCharacter) {
            $closingPattern = '^\s{0,3}' + [Regex]::Escape([string]$fenceCharacter) + '{' + $fenceLength + ',}\s*$'
            if ($line -match $closingPattern) {
                $fenceCharacter = $null
                $fenceLength = 0
            }
            $visibleLines.Add('')
            continue
        }

        $opening = [Regex]::Match($line, '^\s{0,3}(?<fence>`{3,}|~{3,})')
        if ($opening.Success) {
            $fence = $opening.Groups['fence'].Value
            $fenceCharacter = $fence[0]
            $fenceLength = $fence.Length
            $visibleLines.Add('')
            continue
        }

        $characters = $line.ToCharArray()
        for ($index = 0; $index -lt $characters.Length; $index++) {
            if ($characters[$index] -ne '`') { continue }
            $runStart = $index
            while ($index + 1 -lt $characters.Length -and $characters[$index + 1] -eq '`') { $index++ }
            $runLength = $index - $runStart + 1
            $before = $runStart - 1
            $escaped = $before -ge 0 -and $characters[$before] -eq '\'
            if ($escaped) { continue }

            $closingStart = -1
            $search = $index + 1
            while ($search -lt $characters.Length) {
                if ($characters[$search] -ne '`') { $search++; continue }
                $candidateStart = $search
                while ($search + 1 -lt $characters.Length -and $characters[$search + 1] -eq '`') { $search++ }
                $candidateLength = $search - $candidateStart + 1
                $leftIsTick = $candidateStart -gt 0 -and $characters[$candidateStart - 1] -eq '`'
                $rightIsTick = $search + 1 -lt $characters.Length -and $characters[$search + 1] -eq '`'
                if ($candidateLength -eq $runLength -and !$leftIsTick -and !$rightIsTick) {
                    $closingStart = $candidateStart
                    break
                }
                $search++
            }

            if ($closingStart -lt 0) { continue }
            for ($position = $runStart; $position -le $search; $position++) { $characters[$position] = ' ' }
            $index = $runStart
        }
        $visibleLines.Add((-join $characters))
    }

    return $visibleLines.ToArray()
}

function Get-MarkdownDestinations([string]$line) {
    $destinations = [Collections.Generic.List[string]]::new()
    $inlinePattern = '!?\[[^\]]*\]\((?<inside>(?:\\.|[^)])*)\)'
    foreach ($match in [Regex]::Matches($line, $inlinePattern)) {
        $inside = $match.Groups['inside'].Value.Trim()
        if (!$inside) { continue }
        if ($inside.StartsWith('<')) {
            $closingAngle = $inside.IndexOf('>')
            if ($closingAngle -gt 0) { $destinations.Add($inside.Substring(1, $closingAngle - 1)) }
            continue
        }

        $destinationMatch = [Regex]::Match($inside, '^(?<target>(?:\\.|[^\s])+)')
        if ($destinationMatch.Success) { $destinations.Add($destinationMatch.Groups['target'].Value) }
    }

    $reference = [Regex]::Match($line, '^\s*\[[^\]]+\]:\s*(?<inside>\S+)')
    if ($reference.Success) {
        $target = $reference.Groups['inside'].Value
        if ($target.StartsWith('<') -and $target.EndsWith('>')) { $target = $target.Substring(1, $target.Length - 2) }
        $destinations.Add($target)
    }

    return $destinations
}

function Test-LocalMarkdownDestination([string]$destination, [string]$documentPath, [string]$relativeDocumentPath, [int]$lineNumber) {
    $destination = [System.Net.WebUtility]::HtmlDecode($destination.Trim())
    if (!$destination -or $destination.StartsWith('//')) { return }
    if ($destination -match '^[A-Za-z][A-Za-z0-9+.-]*:') { return }

    $pathPart = ($destination -split '[?#]', 2)[0]
    if (!$pathPart) { return }
    $pathPart = [Uri]::UnescapeDataString($pathPart)
    $pathPart = [Regex]::Replace($pathPart, '\\([\s()\[\]])', '$1')
    try {
        if ($pathPart.StartsWith('/')) {
            $targetPath = [IO.Path]::GetFullPath((Join-Path $repoRoot $pathPart.TrimStart('/')))
        } else {
            $targetPath = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $documentPath) $pathPart))
        }
    } catch {
        Add-Failure "$relativeDocumentPath`:$lineNumber has an invalid local Markdown path '$destination'."
        return
    }

    $rootPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $isRepositoryPath = $targetPath.Equals($repoRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $targetPath.StartsWith($rootPrefix, [StringComparison]::OrdinalIgnoreCase)
    if (!$isRepositoryPath) {
        Add-Failure "$relativeDocumentPath`:$lineNumber points outside the repository: '$destination'."
        return
    }
    if (!(Test-Path -LiteralPath $targetPath)) {
        Add-Failure "$relativeDocumentPath`:$lineNumber links to a missing path: '$destination'."
    }
}

$projectPath = Join-Path $repoRoot 'PurgeWin.csproj'
$installerPath = Join-Path $repoRoot 'installer/PurgeSetup.iss'
try {
    [xml]$project = [IO.File]::ReadAllText($projectPath)
    $versionNodes = @($project.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })
    $projectVersion = [string]$versionNodes[0]
    if (!$projectVersion) { throw 'PurgeWin.csproj has no Version property.' }

    $installerText = [IO.File]::ReadAllText($installerPath)
    $installerVersionMatch = [Regex]::Match($installerText, '(?m)^\s*#ifndef\s+MyAppVersion\s*\r?\n\s*#define\s+MyAppVersion\s+"(?<version>[^"]+)"')
    if (!$installerVersionMatch.Success) { throw 'Could not find the default MyAppVersion define in installer/PurgeSetup.iss.' }
    $installerVersion = $installerVersionMatch.Groups['version'].Value
    if ($projectVersion -cne $installerVersion) {
        Add-Failure "Version mismatch: PurgeWin.csproj=$projectVersion; installer default=$installerVersion."
    } else {
        $releasePath = Join-Path $repoRoot "docs/releases/$projectVersion.md"
        if (!(Test-Path -LiteralPath $releasePath -PathType Leaf)) {
            Add-Failure "Missing release notes for version $projectVersion at docs/releases/$projectVersion.md."
        } else {
            $firstLine = [IO.File]::ReadAllLines($releasePath)[0]
            if ($firstLine -cne "# Purge v$projectVersion") {
                Add-Failure "docs/releases/$projectVersion.md must start with '# Purge v$projectVersion'."
            } else {
                Write-Output "PASS: version $projectVersion matches the installer default and release notes."
            }
        }
    }
} catch {
    Add-Failure "Version and release-note check failed: $($_.Exception.Message)"
}

$readmePaths = @('README.md', 'README.zh-CN.md', 'README.fr.md') | ForEach-Object { Join-Path $repoRoot $_ }
$readmeCounts = @()
foreach ($readmePath in $readmePaths) {
    if (!(Test-Path -LiteralPath $readmePath -PathType Leaf)) {
        Add-Failure "Missing README: $([IO.Path]::GetFileName($readmePath))."
        continue
    }
    $visible = Get-MarkdownLinesWithoutCode $readmePath
    $readmeCounts += @(@($visible | Where-Object { $_ -match '^##\s+' }).Count)
}
if ($readmeCounts.Count -eq 3) {
    if ($readmeCounts | Select-Object -Unique | Measure-Object | Select-Object -ExpandProperty Count | Where-Object { $_ -ne 1 }) {
        Add-Failure "README section counts differ: $($readmeCounts -join ', ')."
    } else {
        Write-Output "PASS: all three README files have $($readmeCounts[0]) second-level sections."
    }
}

$markdownPaths = @(
    (Join-Path $repoRoot 'README.md'),
    (Join-Path $repoRoot 'README.zh-CN.md'),
    (Join-Path $repoRoot 'README.fr.md'),
    (Join-Path $repoRoot 'AGENTS.md')
)
$docsRoot = Join-Path $repoRoot 'docs'
if (Test-Path -LiteralPath $docsRoot -PathType Container) {
    $markdownPaths += @(Get-ChildItem -LiteralPath $docsRoot -Filter '*.md' -File -Recurse | ForEach-Object { $_.FullName })
}

foreach ($documentPath in $markdownPaths | Select-Object -Unique) {
    if (!(Test-Path -LiteralPath $documentPath -PathType Leaf)) { continue }
    $relativeDocumentPath = $documentPath.Substring($repoRoot.Length).TrimStart([char[]]@('\', '/')).Replace('\', '/')
    $visibleLines = Get-MarkdownLinesWithoutCode $documentPath
    for ($lineIndex = 0; $lineIndex -lt $visibleLines.Count; $lineIndex++) {
        foreach ($destination in Get-MarkdownDestinations $visibleLines[$lineIndex]) {
            Test-LocalMarkdownDestination $destination $documentPath $relativeDocumentPath ($lineIndex + 1)
        }
    }
}

if ($failures.Count -gt 0) {
    throw "Repository consistency check failed with $($failures.Count) issue(s)."
}
Write-Output "PASS: checked $($markdownPaths.Count) Markdown files for local links and image paths."
