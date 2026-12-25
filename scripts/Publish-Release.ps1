<#
.SYNOPSIS
    Prepare three installer assets and create a GitHub release draft.
.DESCRIPTION
    Run from the clean source commit named by the existing version tag. For a
    workflow run, its successful build and source commit are also checked.
    Local installers must already come from that same release build. Assets
    are copied to a temporary directory; the supplied files are never signed
    or changed in place. DryRun never signs files or creates a release.

    If signing is omitted, verify the existing signatures before publishing
    the resulting draft. Review the draft and signed assets before publishing.
.PARAMETER Version
    Version in X.Y.Z form, matching the project, installer and release notes.
.PARAMETER InstallerDirectory
    Directory containing exactly the three workflow-named installer files.
.PARAMETER RunId
    ID of a successful Build Windows installers workflow run to download.
.PARAMETER Repository
    GitHub owner/repository; defaults to halerose/qingli.
.PARAMETER Sign
    Sign the temporary installer copies before generating their checksums.
.PARAMETER CertificateThumbprint
    Forty hexadecimal characters identifying the signing certificate.
.PARAMETER TimestampUrl
    HTTPS RFC 3161 timestamp service used by Sign-Installer.ps1.
.PARAMETER SignToolPath
    Optional path to the Windows SDK signtool.exe.
.PARAMETER DryRun
    Verify inputs, preview signing, checksums and gh arguments without signing
    or creating a release. A RunId still downloads the selected CI artifacts.
.EXAMPLE
    .\scripts\Publish-Release.ps1 -Version 2.1.2 -InstallerDirectory C:\release-files -DryRun
.EXAMPLE
    .\scripts\Publish-Release.ps1 -Version 2.1.2 -RunId 123456 -Sign -CertificateThumbprint '<40 hex characters>' -TimestampUrl 'https://timestamp.example.com'
#>
[CmdletBinding(DefaultParameterSetName = 'Local')]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version,

    [Parameter(Mandatory, ParameterSetName = 'Local')]
    [string]$InstallerDirectory,

    [Parameter(Mandatory, ParameterSetName = 'Run')]
    [ValidatePattern('^[1-9][0-9]*$')]
    [string]$RunId,

    [ValidatePattern('^[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/(?!\.{1,2}$)[A-Za-z0-9_.-]+$')]
    [string]$Repository = 'halerose/qingli',
    [switch]$Sign,
    [string]$CertificateThumbprint,
    [uri]$TimestampUrl,
    [string]$SignToolPath,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$notes = Join-Path $root "docs/releases/$Version.md"
$projectFile = Join-Path $root 'PurgeWin.csproj'
$installerFile = Join-Path $root 'installer/PurgeSetup.iss'
$signScript = Join-Path $PSScriptRoot 'Sign-Installer.ps1'
$tag = "v$Version"
$architectures = @('x64', 'ARM64', 'x86')
$expectedNames = @($architectures | ForEach-Object { "Purge-$Version-win-$($_.ToLowerInvariant())-Setup.exe" })

if ($Sign) {
    if ($CertificateThumbprint -notmatch '^[0-9a-fA-F]{40}$') { throw 'Sign requires a 40-character hexadecimal CertificateThumbprint.' }
    if (!$TimestampUrl -or !$TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -ine 'https') {
        throw 'Sign requires an absolute HTTPS TimestampUrl.'
    }
    if ($SignToolPath -and (!(Test-Path -LiteralPath $SignToolPath -PathType Leaf) -or (Split-Path -Leaf $SignToolPath) -ine 'signtool.exe')) {
        throw 'SignToolPath must point to signtool.exe.'
    }
} elseif ($CertificateThumbprint -or $TimestampUrl -or $SignToolPath) {
    throw 'Signing parameters require -Sign.'
}

foreach ($path in @($projectFile, $installerFile, $notes, $signScript)) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required source file not found: $path" }
}
$project = [xml][IO.File]::ReadAllText($projectFile)
$projectVersions = @($project.SelectNodes('/Project/PropertyGroup/Version') | ForEach-Object { $_.InnerText.Trim() })
if ($projectVersions.Count -ne 1 -or $projectVersions[0] -cne $Version) { throw 'Project version does not match Version.' }
$definitions = [regex]::Matches([IO.File]::ReadAllText($installerFile), '(?m)^\s*#define\s+MyAppVersion\s+"([^"\r\n]+)"\s*$')
if ($definitions.Count -ne 1 -or $definitions[0].Groups[1].Value -cne $Version) { throw 'Installer default version does not match Version.' }
$noteLines = [IO.File]::ReadAllLines($notes, [Text.Encoding]::UTF8)
if ($noteLines.Count -eq 0 -or $noteLines[0].Trim() -cne "# Purge $tag") { throw 'Release notes title does not match Version.' }

$head = @(& git -C $root rev-parse --verify HEAD)
if ($LASTEXITCODE -ne 0 -or $head.Count -ne 1 -or $head[0] -notmatch '^[0-9a-f]{40,64}$') { throw 'Cannot determine the source commit.' }
$tagCommit = @(& git -C $root rev-parse --verify --quiet "refs/tags/$tag`^{commit}")
if ($LASTEXITCODE -ne 0 -or $tagCommit.Count -ne 1 -or $tagCommit[0] -cne $head[0]) {
    throw "Local tag $tag must point to the current source commit."
}
$dirty = @(& git -C $root status --porcelain --untracked-files=no)
if ($LASTEXITCODE -ne 0 -or $dirty.Count -ne 0) { throw 'Tracked source files must be clean before preparing a release.' }
foreach ($relativePath in @('PurgeWin.csproj', 'installer/PurgeSetup.iss', "docs/releases/$Version.md", 'scripts/Publish-Release.ps1', 'scripts/Sign-Installer.ps1')) {
    & git -C $root ls-files --error-unmatch -- $relativePath *> $null
    if ($LASTEXITCODE -ne 0) { throw "Required source file is not tracked: $relativePath" }
}

function Assert-InstallerDirectory([string]$directory, [string[]]$names) {
    if (!(Test-Path -LiteralPath $directory -PathType Container)) { throw "Installer directory not found: $directory" }
    $items = @(Get-ChildItem -LiteralPath $directory -Force)
    if ($items.Count -ne $names.Count) { throw "Expected exactly $($names.Count) installer files in $directory." }
    foreach ($name in $names) {
        $matches = @($items | Where-Object { $_.Name -ceq $name })
        if ($matches.Count -ne 1 -or $matches[0] -isnot [IO.FileInfo] -or $matches[0].Length -eq 0 -or
            ($matches[0].Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Missing, empty or unexpected installer: $name"
        }
    }
}

function Assert-Checksums([string]$directory, [string[]]$names) {
    $lines = @(Get-Content -LiteralPath (Join-Path $directory 'SHA256SUMS.txt') -Encoding Ascii)
    if ($lines.Count -ne $names.Count) { throw 'Checksum file must contain exactly three entries.' }
    foreach ($name in $names) {
        $digest = (Get-FileHash -LiteralPath (Join-Path $directory $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        $expectedLine = "$digest  $name"
        if (@($lines | Where-Object { $_ -ceq $expectedLine }).Count -ne 1) { throw "Checksum verification failed: $name" }
        Write-Output "Verified SHA256: $expectedLine"
    }
}

$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$stage = [IO.Path]::GetFullPath((Join-Path $tempRoot ('qingli-release-' + [Guid]::NewGuid().ToString('N'))))
if (!$stage.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $stage) -notmatch '^qingli-release-[0-9a-f]{32}$') {
    throw 'Invalid temporary release directory.'
}
try {
    $assets = Join-Path $stage 'assets'
    New-Item -ItemType Directory -Path $assets -Force | Out-Null
    if ($PSCmdlet.ParameterSetName -eq 'Run') {
        $runJson = & gh run view $RunId --repo $Repository --json headSha,conclusion,workflowName
        if ($LASTEXITCODE -ne 0) { throw "Could not inspect workflow run $RunId." }
        $run = $runJson | ConvertFrom-Json
        if ($run.conclusion -cne 'success' -or $run.workflowName -cne 'Build Windows installers' -or $run.headSha -cne $head[0]) {
            throw 'Workflow run must be a successful installer build for the tagged source commit.'
        }
        foreach ($arch in $architectures) {
            $download = Join-Path $stage "download-$arch"
            New-Item -ItemType Directory -Path $download | Out-Null
            & gh run download $RunId --repo $Repository --name "Purge-Setup-win-$arch" --dir $download
            if ($LASTEXITCODE -ne 0) { throw "Could not download the $arch installer artifact." }
            $name = "Purge-$Version-win-$($arch.ToLowerInvariant())-Setup.exe"
            Assert-InstallerDirectory $download @($name)
            Copy-Item -LiteralPath (Join-Path $download $name) -Destination (Join-Path $assets $name)
        }
    } else {
        $source = (Resolve-Path -LiteralPath $InstallerDirectory).Path
        Assert-InstallerDirectory $source $expectedNames
        foreach ($name in $expectedNames) {
            Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $assets $name)
        }
    }
    Assert-InstallerDirectory $assets $expectedNames

    if ($Sign -and !$DryRun) {
        foreach ($name in $expectedNames) {
            $signParameters = @{ Installer = (Join-Path $assets $name); CertificateThumbprint = $CertificateThumbprint; TimestampUrl = $TimestampUrl }
            if ($SignToolPath) { $signParameters.SignToolPath = $SignToolPath }
            & $signScript @signParameters | Out-Null
        }
    } elseif ($Sign) {
        Write-Output 'DRY RUN: signing is skipped; the displayed checksums are for the current, unsigned or pre-signed inputs.'
    } else {
        Write-Output 'Signing was not requested; verify existing signatures before publishing the draft.'
    }

    $sums = foreach ($name in $expectedNames) {
        '{0}  {1}' -f (Get-FileHash -LiteralPath (Join-Path $assets $name) -Algorithm SHA256).Hash.ToLowerInvariant(), $name
    }
    $manifest = Join-Path $assets 'SHA256SUMS.txt'
    [IO.File]::WriteAllLines($manifest, [string[]]$sums, [Text.Encoding]::ASCII)
    Assert-Checksums $assets $expectedNames

    $releaseArgs = @('release', 'create', $tag, '--repo', $Repository, '--draft', '--verify-tag', '--title', "Purge $tag", '--notes-file', $notes)
    $releaseArgs += @($expectedNames | ForEach-Object { Join-Path $assets $_ })
    $releaseArgs += $manifest
    if ($DryRun) {
        $preview = @($releaseArgs | Select-Object -Skip 2 | ForEach-Object { "'" + $_.Replace("'", "''") + "'" }) -join ' '
        Write-Output "DRY RUN (temporary asset paths): gh release create $preview"
        Write-Output 'The remote tag is checked against the source commit before a real draft is created.'
    } else {
        $remoteRefs = @(& git ls-remote --tags "https://github.com/$Repository.git" "refs/tags/$tag" "refs/tags/$tag`^{}")
        if ($LASTEXITCODE -ne 0) { throw 'Could not verify the remote release tag.' }
        $remoteCommit = $null
        foreach ($line in $remoteRefs) {
            $parts = $line -split "`t", 2
            if ($parts.Count -eq 2 -and $parts[1] -ceq "refs/tags/$tag") { $remoteCommit = $parts[0] }
        }
        foreach ($line in $remoteRefs) {
            $parts = $line -split "`t", 2
            if ($parts.Count -eq 2 -and $parts[1] -ceq "refs/tags/$tag`^{}") { $remoteCommit = $parts[0] }
        }
        if ($remoteCommit -cne $head[0]) { throw "Remote tag $tag does not point to the current source commit." }
        Assert-Checksums $assets $expectedNames
        & gh @releaseArgs
        if ($LASTEXITCODE -ne 0) { throw 'Draft creation failed; check whether the release already exists before retrying.' }
    }
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
