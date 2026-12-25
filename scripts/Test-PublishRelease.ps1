$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = [IO.Path]::GetFullPath((Join-Path $tempRoot ('qingli-publish-test-' + [Guid]::NewGuid().ToString('N'))))
if (!$testRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $testRoot) -notmatch '^qingli-publish-test-[0-9a-f]{32}$') {
    throw 'Invalid test directory.'
}
$repo = Join-Path $testRoot 'source repository'
$installers = Join-Path $testRoot 'installer inputs'
$publishScript = Join-Path $repo 'scripts/Publish-Release.ps1'
$version = '9.8.7'
$names = @('x64', 'arm64', 'x86' | ForEach-Object { "Purge-$version-win-$_-Setup.exe" })
$global:QingliPublishTest = [PSCustomObject]@{
    GhCalls = [Collections.Generic.List[string]]::new()
    RunScenario = 'success'
    CorruptHash = $false
    HashCalls = 0
    FixtureHead = ''
}

# Shadow gh for the whole test. No test can contact GitHub or create a release.
function gh {
    $global:QingliPublishTest.GhCalls.Add(($args -join ' '))
    if ($args[0] -ceq 'release') { throw 'A release command is forbidden in this test.' }
    if ($args[0] -cne 'run') { throw 'Unexpected gh command.' }
    $global:LASTEXITCODE = 0
    if ($args[1] -ceq 'view') {
        $conclusion = if ($global:QingliPublishTest.RunScenario -eq 'failed-run') { 'failure' } else { 'success' }
        $workflow = if ($global:QingliPublishTest.RunScenario -eq 'wrong-workflow') { 'Other workflow' } else { 'Build Windows installers' }
        $sha = if ($global:QingliPublishTest.RunScenario -eq 'wrong-sha') { '0' * 40 } else { $global:QingliPublishTest.FixtureHead }
        return (@{ headSha = $sha; conclusion = $conclusion; workflowName = $workflow } | ConvertTo-Json -Compress)
    }
    if ($args[1] -ceq 'download') {
        $artifact = $args[[Array]::IndexOf($args, '--name') + 1]
        $directory = $args[[Array]::IndexOf($args, '--dir') + 1]
        $arch = $artifact.Substring('Purge-Setup-win-'.Length).ToLowerInvariant()
        $name = "Purge-$version-win-$arch-Setup.exe"
        if ($global:QingliPublishTest.RunScenario -eq 'bad-artifact' -and $arch -eq 'x64') { $name = 'unexpected.exe' }
        [IO.File]::WriteAllText((Join-Path $directory $name), "fixture-$arch")
        return
    }
    throw 'Unexpected gh run command.'
}

# The fourth hash call is the first verification after writing the manifest.
function Get-FileHash {
    param([string]$LiteralPath, [string]$Algorithm)
    $result = Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $LiteralPath -Algorithm $Algorithm
    if ($global:QingliPublishTest.CorruptHash) {
        $global:QingliPublishTest.HashCalls++
        if ($global:QingliPublishTest.HashCalls -eq 4) { return [PSCustomObject]@{ Hash = '0' * 64 } }
    }
    return $result
}

function Assert-Rejected([string]$label, [scriptblock]$action, [string]$expected) {
    $failure = $null
    try { & $action | Out-Null } catch { $failure = $_.ToString() }
    if (!$failure -or $failure -notlike $expected) { throw "$label was not rejected as expected: $failure" }
    Write-Output "PASS: $label was rejected."
}

function Assert-Output([object[]]$output, [string]$pattern, [string]$message) {
    if (!@($output | Where-Object { [string]$_ -like $pattern }).Count) { throw $message }
}

try {
    foreach ($dir in @($repo, $installers, (Join-Path $repo 'scripts'), (Join-Path $repo 'installer'), (Join-Path $repo 'docs/releases'))) {
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
    }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Publish-Release.ps1') -Destination $publishScript
    [IO.File]::WriteAllText((Join-Path $repo 'scripts/Sign-Installer.ps1'), "throw 'Signing is forbidden in this test.'`n")
    $projectText = "<Project><PropertyGroup><Version>$version</Version></PropertyGroup></Project>`n"
    $setupText = "#define MyAppVersion `"$version`"`n"
    $notesText = "# Purge v$version`n"
    $projectPath = Join-Path $repo 'PurgeWin.csproj'
    $setupPath = Join-Path $repo 'installer/PurgeSetup.iss'
    $notesPath = Join-Path $repo "docs/releases/$version.md"
    [IO.File]::WriteAllText($projectPath, $projectText)
    [IO.File]::WriteAllText($setupPath, $setupText)
    [IO.File]::WriteAllText($notesPath, $notesText)
    foreach ($name in $names) { [IO.File]::WriteAllText((Join-Path $installers $name), "fixture-$name") }

    & git -C $repo init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Could not initialize fixture repository.' }
    & git -C $repo config core.autocrlf false
    & git -C $repo add --all
    if ($LASTEXITCODE -ne 0) { throw 'Could not stage fixture repository.' }
    & git -C $repo -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet -m fixture
    if ($LASTEXITCODE -ne 0) { throw 'Could not commit fixture repository.' }
    & git -C $repo tag "v$version"
    if ($LASTEXITCODE -ne 0) { throw 'Could not tag fixture repository.' }
    $global:QingliPublishTest.FixtureHead = (& git -C $repo rev-parse HEAD).Trim()

    $before = @($names | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $installers $_) -Algorithm SHA256).Hash })
    $output = @(& $publishScript -Version $version -InstallerDirectory $installers -DryRun)
    Assert-Output $output "*'--draft'*'--verify-tag'*'--notes-file'*" 'Dry run did not preview a verified draft with notes.'
    Assert-Output $output '*SHA256SUMS.txt*' 'Dry run omitted SHA256SUMS.txt.'
    foreach ($index in 0..2) {
        Assert-Output $output "*$(($before[$index]).ToLowerInvariant())  $($names[$index])" 'A checksum did not match the installer bytes.'
        if ((Get-FileHash -LiteralPath (Join-Path $installers $names[$index]) -Algorithm SHA256).Hash -cne $before[$index]) { throw 'Dry run changed a source installer.' }
    }
    if ($global:QingliPublishTest.GhCalls.Count -ne 0) { throw 'Local dry run unexpectedly invoked gh.' }
    Write-Output 'PASS: local dry run checks the three inputs and previews a draft without changing files.'

    $output = @(& $publishScript -Version $version -InstallerDirectory $installers -Sign -CertificateThumbprint ('A' * 40) -TimestampUrl 'https://timestamp.example.invalid/' -DryRun)
    Assert-Output $output '*signing is skipped*' 'Dry run did not skip signing.'
    Write-Output 'PASS: signing dry run does not invoke the signing script.'

    $global:QingliPublishTest.GhCalls.Clear()
    $output = @(& $publishScript -Version $version -RunId '123456' -DryRun)
    if ($global:QingliPublishTest.GhCalls.Count -ne 4) { throw 'Expected one run inspection and three artifact downloads.' }
    foreach ($arch in @('x64', 'ARM64', 'x86')) {
        if (!@($global:QingliPublishTest.GhCalls | Where-Object { $_ -clike "*--name Purge-Setup-win-$arch *" }).Count) { throw "Missing $arch artifact download." }
    }
    Assert-Output $output '*SHA256SUMS.txt*' 'CI dry run omitted the checksum asset.'
    Write-Output 'PASS: CI dry run inspects the build and downloads all three expected artifacts through the fake gh.'

    foreach ($scenario in @('failed-run', 'wrong-workflow', 'wrong-sha')) {
        $global:QingliPublishTest.RunScenario = $scenario
        Assert-Rejected "CI $scenario" { & $publishScript -Version $version -RunId '123456' -DryRun } '*successful installer build*'
    }
    $global:QingliPublishTest.RunScenario = 'bad-artifact'
    Assert-Rejected 'unexpected CI artifact' { & $publishScript -Version $version -RunId '123456' -DryRun } '*unexpected installer*'
    $global:QingliPublishTest.RunScenario = 'success'

    Assert-Rejected 'invalid version' { & $publishScript -Version '../9.8.7' -InstallerDirectory $installers -DryRun } '*Version*'
    Assert-Rejected 'invalid run ID' { & $publishScript -Version $version -RunId '12x' -DryRun } '*RunId*'
    Assert-Rejected 'invalid repository' { & $publishScript -Version $version -InstallerDirectory $installers -Repository '../escape' -DryRun } '*Repository*'
    Assert-Rejected 'HTTP timestamp' { & $publishScript -Version $version -InstallerDirectory $installers -Sign -CertificateThumbprint ('A' * 40) -TimestampUrl 'http://example.invalid' -DryRun } '*HTTPS TimestampUrl*'
    Assert-Rejected 'invalid certificate' { & $publishScript -Version $version -InstallerDirectory $installers -Sign -CertificateThumbprint 'bad' -TimestampUrl 'https://example.invalid' -DryRun } '*CertificateThumbprint*'
    Assert-Rejected 'unrequested signing options' { & $publishScript -Version $version -InstallerDirectory $installers -TimestampUrl 'https://example.invalid' -DryRun } '*require -Sign*'

    [IO.File]::WriteAllText($projectPath, '<Project><PropertyGroup><Version>1.2.3</Version></PropertyGroup></Project>')
    Assert-Rejected 'project version mismatch' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Project version*'
    [IO.File]::WriteAllText($projectPath, $projectText)
    [IO.File]::WriteAllText($setupPath, '#define MyAppVersion "1.2.3"')
    Assert-Rejected 'installer version mismatch' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Installer default version*'
    [IO.File]::WriteAllText($setupPath, $setupText)
    [IO.File]::WriteAllText($notesPath, '# Purge v1.2.3')
    Assert-Rejected 'release notes title mismatch' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*notes title*'
    [IO.File]::WriteAllText($notesPath, $notesText)

    $extra = Join-Path $installers 'extra.exe'
    [IO.File]::WriteAllText($extra, 'extra')
    Assert-Rejected 'extra installer' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*exactly 3 installer files*'
    Remove-Item -LiteralPath $extra
    $first = Join-Path $installers $names[0]
    $original = [IO.File]::ReadAllBytes($first)
    [IO.File]::WriteAllBytes($first, [byte[]]@())
    Assert-Rejected 'empty installer' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*empty or unexpected installer*'
    [IO.File]::WriteAllBytes($first, $original)
    $wrong = Join-Path $installers 'wrong.exe'
    Move-Item -LiteralPath $first -Destination $wrong
    Assert-Rejected 'wrong installer name' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*unexpected installer*'
    Move-Item -LiteralPath $wrong -Destination $first

    $global:QingliPublishTest.HashCalls = 0
    $global:QingliPublishTest.CorruptHash = $true
    Assert-Rejected 'checksum mismatch after manifest creation' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Checksum verification failed*'
    $global:QingliPublishTest.CorruptHash = $false

    [IO.File]::AppendAllText($projectPath, ' ')
    Assert-Rejected 'dirty tracked source' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Tracked source files must be clean*'
    [IO.File]::WriteAllText($projectPath, $projectText)
    & git -C $repo -c user.name=Fixture -c user.email=fixture@example.invalid commit --quiet --allow-empty -m 'new source commit'
    if ($LASTEXITCODE -ne 0) { throw 'Could not create a second fixture commit.' }
    Assert-Rejected 'tag pointing to another commit' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Local tag*'
    & git -C $repo tag -d "v$version" | Out-Null
    Assert-Rejected 'missing local tag' { & $publishScript -Version $version -InstallerDirectory $installers -DryRun } '*Local tag*'

    if (@($global:QingliPublishTest.GhCalls | Where-Object { $_ -like 'release *' }).Count) { throw 'A release command was attempted.' }
    Write-Output 'PASS: no GitHub release command was invoked.'
    # The missing-tag case intentionally leaves git's exit code nonzero. GitHub
    # Actions propagates LASTEXITCODE even after the expected error was caught.
    $global:LASTEXITCODE = 0
} finally {
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
    Remove-Variable -Name QingliPublishTest -Scope Global -ErrorAction SilentlyContinue
}
