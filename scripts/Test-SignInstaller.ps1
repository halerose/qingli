$ErrorActionPreference = 'Stop'
# SignTool's warning and failure codes are expected in this test; the production
# script checks them explicitly. Do not let PowerShell convert them into errors.
$PSNativeCommandUseErrorActionPreference = $false
$projectRoot = Split-Path $PSScriptRoot
$fakeProject = Join-Path $PSScriptRoot 'Fixtures\FakeSignTool\FakeSignTool.csproj'
$signScript = Join-Path $PSScriptRoot 'Sign-Installer.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('Purge signing test ' + [Guid]::NewGuid().ToString('N'))
$oldScenario = [Environment]::GetEnvironmentVariable('QINGLI_FAKE_SIGN_SCENARIO', 'Process')
$oldLog = [Environment]::GetEnvironmentVariable('QINGLI_FAKE_SIGN_LOG', 'Process')
$thumbprint = '0123456789ABCDEF0123456789ABCDEF01234567'
$timestamp = 'https://timestamp.example.invalid/'
$originalBytes = [byte[]](0, 1, 2, 42, 127, 128, 255)
$signedBytes = [byte[]](0x53, 0x49, 0x47, 0x4E, 0, 255)

function Assert-Bytes($path, [byte[]]$expected, $message) {
    $actual = [IO.File]::ReadAllBytes($path)
    if ([Convert]::ToBase64String($actual) -cne [Convert]::ToBase64String($expected)) { throw $message }
}

try {
    New-Item -ItemType Directory -Path $testRoot | Out-Null
    $buildRoot = Join-Path $testRoot 'fake build'
    dotnet build $fakeProject --configuration Release --artifacts-path $buildRoot --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build the fake SignTool.' }
    $fakeTool = Join-Path $buildRoot 'bin\FakeSignTool\release\signtool.exe'
    if (!(Test-Path -LiteralPath $fakeTool -PathType Leaf)) { throw "Fake SignTool missing: $fakeTool" }

    $httpDir = Join-Path $testRoot 'http-timestamp'
    New-Item -ItemType Directory -Path $httpDir | Out-Null
    $httpInstaller = Join-Path $httpDir 'test installer.exe'
    $httpLog = Join-Path $httpDir 'calls.log'
    [IO.File]::WriteAllBytes($httpInstaller, $originalBytes)
    $env:QINGLI_FAKE_SIGN_SCENARIO = 'success'
    $env:QINGLI_FAKE_SIGN_LOG = $httpLog
    $httpFailure = $null
    try {
        & $signScript -Installer $httpInstaller -CertificateThumbprint $thumbprint -TimestampUrl 'http://timestamp.example.invalid/' -SignToolPath $fakeTool | Out-Null
    } catch { $httpFailure = $_ }
    if (!$httpFailure -or $httpFailure.ToString() -notlike '*TimestampUrl must be an absolute HTTPS URL.*') {
        throw "An HTTP timestamp URL was not explicitly rejected: $httpFailure"
    }
    Assert-Bytes $httpInstaller $originalBytes 'HTTP timestamp rejection changed the installer.'
    if (Test-Path -LiteralPath $httpLog) { throw 'HTTP timestamp rejection invoked SignTool.' }
    if (Get-ChildItem -LiteralPath $httpDir -Filter '.qingli-signing-*.exe' -Force) {
        throw 'HTTP timestamp rejection left a temporary signing copy.'
    }
    Write-Output 'PASS: HTTP timestamp URLs are explicitly rejected before SignTool runs.'

    foreach ($scenario in @('sign-failure', 'sign-warning', 'verify-failure', 'verify-warning', 'success')) {
        $caseDir = Join-Path $testRoot $scenario
        New-Item -ItemType Directory -Path $caseDir | Out-Null
        $installer = Join-Path $caseDir 'test installer.exe'
        $sentinel = Join-Path $caseDir 'other file.exe'
        $log = Join-Path $caseDir 'calls.log'
        [IO.File]::WriteAllBytes($installer, $originalBytes)
        [IO.File]::WriteAllBytes($sentinel, $originalBytes)
        $env:QINGLI_FAKE_SIGN_SCENARIO = $scenario
        $env:QINGLI_FAKE_SIGN_LOG = $log

        $failure = $null
        try {
            & $signScript -Installer $installer -CertificateThumbprint $thumbprint -TimestampUrl $timestamp -SignToolPath $fakeTool | Out-Null
        } catch { $failure = $_ }

        if ($scenario -eq 'success') {
            if ($failure) { throw "Success case failed: $failure" }
            Assert-Bytes $installer $signedBytes 'Successful signing did not replace the test file with signed bytes.'
        } else {
            $operation = if ($scenario.StartsWith('sign-')) { 'signing' } else { 'verification' }
            $code = if ($scenario.EndsWith('-warning')) { 2 } else { 1 }
            if (!$failure -or $failure.ToString() -notlike "*SignTool $operation failed (exit code $code;*") {
                throw "Expected $operation exit code $code for $scenario; got: $failure"
            }
            Assert-Bytes $installer $originalBytes "Original bytes changed in $scenario."
        }
        Assert-Bytes $sentinel $originalBytes "Another file changed in $scenario."
        if (Get-ChildItem -LiteralPath $caseDir -Filter '.qingli-signing-*.exe' -Force) {
            throw "Temporary signing copy was not cleaned up in $scenario."
        }

        $calls = @(Get-Content -LiteralPath $log)
        $expectedCount = if ($scenario.StartsWith('sign-')) { 1 } else { 2 }
        if ($calls.Count -ne $expectedCount) { throw "Unexpected SignTool call count in $scenario." }
        $signArgs = @($calls[0] -split "`t")
        if ($signArgs.Count -ne 10) { throw "Unexpected sign arguments in $scenario." }
        $staged = $signArgs[9]
        if ((Split-Path -Parent $staged) -ne $caseDir -or
            (Split-Path -Leaf $staged) -notmatch '^\.qingli-signing-[0-9a-f]{32}\.exe$') {
            throw "SignTool did not receive a temporary sibling copy in $scenario."
        }
        $expectedSignArgs = @('sign', '/sha1', $thumbprint, '/fd', 'SHA256', '/tr', $timestamp, '/td', 'SHA256', $staged)
        if (($signArgs -join "`t") -cne ($expectedSignArgs -join "`t")) { throw "Unexpected sign arguments in $scenario." }
        if ($expectedCount -eq 2 -and $calls[1] -cne (@('verify', '/pa', '/tw', $staged) -join "`t")) {
            throw "Unexpected verify arguments in $scenario."
        }
        Write-Output "PASS: $scenario preserved the expected bytes and cleaned the temporary signing copy."
    }
} finally {
    [Environment]::SetEnvironmentVariable('QINGLI_FAKE_SIGN_SCENARIO', $oldScenario, 'Process')
    [Environment]::SetEnvironmentVariable('QINGLI_FAKE_SIGN_LOG', $oldLog, 'Process')
    if (Test-Path -LiteralPath $testRoot) { Remove-Item -LiteralPath $testRoot -Recurse -Force }
}
