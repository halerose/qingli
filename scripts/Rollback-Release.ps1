<#
.SYNOPSIS
Withdraw a broken release and restore a known stable release as latest.
.DESCRIPTION
Use -DryRun first. The fallback must already be a published stable release
with a nonempty Purge installer asset. This script never deletes releases.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BadTag,
    [Parameter(Mandatory)][string]$FallbackTag,
    [string]$Repo = 'halerose/qingli',
    [Parameter(Mandatory)][string]$Reason,
    [switch]$DryRun,
    [string]$GhCommand = 'gh'
)

$ErrorActionPreference = 'Stop'
if ($BadTag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$' -or
    $FallbackTag -cnotmatch '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Both tags must have the format vX.Y.Z.'
}
if ($BadTag -ceq $FallbackTag) { throw 'BadTag and FallbackTag must be different.' }
if ($Repo -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$' -or $Repo -match '(^|/)\.\.?(/|$)') { throw 'Invalid Repo.' }
if ([string]::IsNullOrWhiteSpace($Reason)) { throw 'Reason must not be empty.' }

function Get-Release([string]$tag) {
    $json = & $GhCommand release view $tag --repo $Repo --json 'tagName,isDraft,isPrerelease,body,assets'
    if ($LASTEXITCODE -ne 0) { throw "Could not inspect release $tag." }
    try { $release = $json | ConvertFrom-Json } catch { throw "Invalid release metadata for $tag." }
    if (!$release -or $release.tagName -cne $tag) { throw "Release $tag was not found." }
    return $release
}

$bad = Get-Release $BadTag
$fallback = Get-Release $FallbackTag
if ($fallback.isDraft -ne $false -or $fallback.isPrerelease -ne $false) {
    throw 'Fallback release must be published and stable.'
}
$version = [regex]::Escape($FallbackTag.Substring(1))
$installers = @($fallback.assets | Where-Object {
    $_.name -cmatch "^Purge-$version-win-(x64|x86|arm64)-Setup\.exe$" -and $_.size -gt 0
})
if (!$installers.Count) { throw 'Fallback release has no valid installer asset.' }

$notice = "`n`n---`nWithdrawn: $($Reason.Trim())`n"
if ($DryRun) {
    Write-Output "Plan: gh release edit $BadTag --repo $Repo --draft --notes-file <original notes plus withdrawal reason>"
    Write-Output "Plan: gh release edit $FallbackTag --repo $Repo --latest"
    Write-Output "Withdrawal reason: $($Reason.Trim())"
    return
}

$notesFile = Join-Path ([IO.Path]::GetTempPath()) ("purge-rollback-$([Guid]::NewGuid().ToString('N')).md")
try {
    [IO.File]::WriteAllText($notesFile, ([string]$bad.body + $notice), [Text.UTF8Encoding]::new($false))
    & $GhCommand release edit $BadTag --repo $Repo --draft --notes-file $notesFile
    if ($LASTEXITCODE -ne 0) { throw "Failed to withdraw $BadTag; check both releases before retrying." }
    & $GhCommand release edit $FallbackTag --repo $Repo --latest
    if ($LASTEXITCODE -ne 0) { throw "Withdrawn $BadTag, but failed to restore $FallbackTag as latest; restore it immediately." }
    Write-Output "Withdrawn $BadTag and restored $FallbackTag as latest."
} finally {
    if (Test-Path -LiteralPath $notesFile) { Remove-Item -LiteralPath $notesFile -Force }
}
