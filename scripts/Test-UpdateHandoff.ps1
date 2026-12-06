$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$testExe = Join-Path $projectRoot 'Tests\bin\Debug\net10.0-windows\UpdateTests.exe'
$installer = Join-Path $projectRoot 'artifacts\handoff-test\HandoffTest.exe'
$target = Join-Path $projectRoot 'artifacts\handoff-test\installed'
$marker = Join-Path $target 'restarted.txt'
if (Test-Path -LiteralPath $marker) { Remove-Item -LiteralPath $marker }
# This fixture has no uninstaller, registry entries, shortcuts or real Purge files.
$ready = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, 'Local\PurgeUpdateHandoffTest_Ready')
$parent = Start-Process -FilePath $testExe -ArgumentList '--wait-for-update' -PassThru -WindowStyle Hidden
$timer = [Diagnostics.Stopwatch]::StartNew()
try {
    if (!$ready.WaitOne(5000)) { throw 'The test parent did not acquire its mutex.' }
    $setup = Start-Process -FilePath $installer -ArgumentList @('/SP-', '/SILENT', '/NORESTART',
        '/PURGEUPDATE=1', "/PURGEPID=$($parent.Id)") -PassThru -WindowStyle Hidden
    if (!$setup.WaitForExit(45000)) { throw 'Test installer timed out.' }
    if ($setup.ExitCode -ne 0) { throw "Test installer failed with code $($setup.ExitCode)." }
    $parent.Refresh()
    if (!$parent.HasExited -or $timer.Elapsed.TotalSeconds -lt 4) { throw 'Installer did not wait for parent exit.' }
    if (!(Test-Path -LiteralPath $marker)) { throw 'Updated application was not restarted.' }
    Write-Output 'PASS: Inno Setup waited for the parent and its mutex, installed into the isolated directory and restarted the updated fixture.'

    $parent.Dispose()
    $ready.Reset() | Out-Null
    $parent = Start-Process -FilePath $testExe -ArgumentList '--wait-for-update-timeout' -PassThru -WindowStyle Hidden
    if (!$ready.WaitOne(5000)) { throw 'The timeout test parent did not acquire its mutex.' }
    Remove-Item -LiteralPath $marker -ErrorAction SilentlyContinue
    $setup = Start-Process -FilePath $installer -ArgumentList @('/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART',
        '/PURGEUPDATE=1', "/PURGEPID=$($parent.Id)") -PassThru -WindowStyle Hidden
    if (!$setup.WaitForExit(40000)) { throw 'The timeout test installer did not stop.' }
    $parent.Refresh()
    if ($setup.ExitCode -eq 0 -or $parent.HasExited -or (Test-Path -LiteralPath $marker)) {
        throw 'Timeout must stop the update and leave the parent running.'
    }
    Write-Output 'PASS: A parent that does not exit stops the update and remains running.'
    $parent.Kill(); $parent.WaitForExit()

    foreach ($badPid in @(0, 4)) {
        Remove-Item -LiteralPath $marker -ErrorAction SilentlyContinue
        $setup = Start-Process -FilePath $installer -ArgumentList @('/SP-', '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART',
            '/PURGEUPDATE=1', "/PURGEPID=$badPid") -PassThru -WindowStyle Hidden
        if (!$setup.WaitForExit(35000)) { throw "Installer timed out for protected/invalid PID $badPid." }
        if ($setup.ExitCode -eq 0 -or (Test-Path -LiteralPath $marker)) { throw "Unsafe handoff accepted PID $badPid." }
        Write-Output "PASS: Invalid or protected PID $badPid stopped the update without restarting the fixture."
    }
}
finally {
    if (!$parent.HasExited) { $parent.Kill(); $parent.WaitForExit() }
    $parent.Dispose()
    $ready.Dispose()
}
