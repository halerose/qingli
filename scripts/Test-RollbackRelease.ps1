$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$global:RollbackFixture = [PSCustomObject]@{
    Calls = [Collections.Generic.List[string]]::new()
    Edits = [Collections.Generic.List[string]]::new()
    MissingInstaller = $false
    FailFallback = $false
}

# The injected function is the only gh implementation the script can call.
function global:RollbackFixtureGh {
    $global:RollbackFixture.Calls.Add(($args -join ' '))
    $global:LASTEXITCODE = 0
    if ($args[0] -cne 'release') { throw 'Unexpected command.' }
    if ($args[1] -ceq 'view') {
        $tag = $args[2]
        if ($tag -cnotin @('v2.0.0', 'v1.9.0')) { $global:LASTEXITCODE = 1; return }
        $assets = if ($tag -ceq 'v1.9.0' -and !$global:RollbackFixture.MissingInstaller) {
            @(@{ name = 'Purge-1.9.0-win-x64-Setup.exe'; size = 100 })
        } else { @() }
        return (@{ tagName = $tag; isDraft = $false; isPrerelease = $false; body = 'Original notes'; assets = $assets } | ConvertTo-Json -Depth 5 -Compress)
    }
    if ($args[1] -ceq 'edit') {
        $global:RollbackFixture.Edits.Add(($args -join ' '))
        if ($args[2] -ceq 'v2.0.0') {
            $index = [Array]::IndexOf($args, '--notes-file')
            if ($index -lt 0 -or (Get-Content -Raw -LiteralPath $args[$index + 1]) -notmatch '(?s)Original notes.*Withdrawn: broken startup') {
                throw 'The original notes and reason were not preserved.'
            }
        }
        if ($args[2] -ceq 'v1.9.0' -and $global:RollbackFixture.FailFallback) { $global:LASTEXITCODE = 1 }
        return
    }
    throw 'Unexpected release operation.'
}

function Assert-Rejected([string]$label, [scriptblock]$action, [string]$expected) {
    $failure = $null
    try { & $action | Out-Null } catch { $failure = $_.ToString() }
    if (!$failure -or $failure -notlike $expected) { throw "$label was not rejected as expected: $failure" }
    Write-Output "PASS: $label."
}

$script = Join-Path $PSScriptRoot 'Rollback-Release.ps1'
$options = @{ BadTag = 'v2.0.0'; FallbackTag = 'v1.9.0'; Reason = 'broken startup'; GhCommand = 'RollbackFixtureGh' }
try {
    $plan = @(& $script @options -DryRun)
    if ($global:RollbackFixture.Edits.Count -ne 0 -or !($plan -match '--draft') -or !($plan -match '--latest')) { throw 'Dry run did not safely preview both edits.' }
    Write-Output 'PASS: dry run does not edit releases.'

    & $script @options | Out-Null
    if ($global:RollbackFixture.Edits.Count -ne 2 -or $global:RollbackFixture.Edits[0] -notlike '*v2.0.0*--draft*' -or $global:RollbackFixture.Edits[1] -notlike '*v1.9.0*--latest*') { throw 'Incorrect edit order or arguments.' }
    Write-Output 'PASS: valid rollback preserves notes and edits releases in order.'

    $global:RollbackFixture.Edits.Clear()
    Assert-Rejected 'same tag' { & $script -BadTag v2.0.0 -FallbackTag v2.0.0 -Reason test -GhCommand RollbackFixtureGh } '*must be different*'
    Assert-Rejected 'invalid tag' { & $script -BadTag '../x' -FallbackTag v1.9.0 -Reason test -GhCommand RollbackFixtureGh } '*format vX.Y.Z*'
    Assert-Rejected 'missing release' { & $script -BadTag v3.0.0 -FallbackTag v1.9.0 -Reason test -GhCommand RollbackFixtureGh } '*Could not inspect*'
    $global:RollbackFixture.MissingInstaller = $true
    Assert-Rejected 'missing installer' { & $script @options } '*no valid installer*'
    if ($global:RollbackFixture.Edits.Count -ne 0) { throw 'Validation failure changed a release.' }
    $global:RollbackFixture.MissingInstaller = $false
    $global:RollbackFixture.FailFallback = $true
    Assert-Rejected 'partial failure' { & $script @options } '*failed to restore*'
    Write-Output 'PASS: all calls used the injected fake gh; no GitHub release was modified.'
    $global:LASTEXITCODE = 0
} finally {
    Remove-Item Function:\RollbackFixtureGh -ErrorAction SilentlyContinue
    Remove-Variable -Name RollbackFixture -Scope Global -ErrorAction SilentlyContinue
}
