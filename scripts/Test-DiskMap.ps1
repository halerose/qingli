param(
    [string]$Dotnet = 'dotnet',
    [string]$Configuration = 'DiskMapProbe',
    [switch]$HostSummary,
    [switch]$Isolated
)

$ErrorActionPreference = 'Stop'
$workspace = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifacts = Join-Path $workspace 'artifacts/disk-map-layout'
$profile = Join-Path $artifacts 'probe-profile'
$fixtureId = [Guid]::NewGuid().ToString('N')
$fixture = Join-Path $profile "fixture-$fixtureId"
New-Item -ItemType Directory -Path $fixture -Force | Out-Null
[IO.File]::WriteAllText((Join-Path $fixture '.purge-disk-map-fixture'), $fixtureId)

& $Dotnet build (Join-Path $workspace 'PurgeWin.csproj') -c $Configuration -r win-x64 -p:Platform=x64 -p:UxTest=true
if ($LASTEXITCODE -ne 0) { throw 'Disk map probe build failed.' }

$usedLetters = [IO.DriveInfo]::GetDrives().Name
$drive = 90..68 | ForEach-Object { ([string][char]$_) + ':' } |
    Where-Object { $usedLetters -notcontains ($_ + '\') } | Select-Object -First 1
if (!$drive) { throw 'The disk map probe needs a free drive letter.' }
& subst.exe $drive $fixture
if ($LASTEXITCODE -ne 0) { throw 'Could not mount the disposable fixture drive.' }

$originalProfile = $env:PURGE_TEST_DATA_ROOT
$root = $drive + '\'
try {
    $env:PURGE_TEST_DATA_ROOT = $profile
    # Keep the old size threshold in the fixture to verify that it is ignored.
    $settings = @{ SelectedDrive = $root; Language = 'zh'; Appearance = 'dark'; HasCompletedOnboarding = $true; SmallFileThresholdBytes = 100000000 }
    [IO.File]::WriteAllText((Join-Path $profile 'settings.json'), ($settings | ConvertTo-Json))
    $exe = Join-Path $workspace "bin/x64/$Configuration/net10.0-windows10.0.19041.0/win-x64/Purge.exe"
    $launchArguments = @('--selftest', '--disk-map-probe')
    if ($HostSummary) { $launchArguments += '--disk-map-host-summary' }
    $timeoutMs = if ($env:PURGE_TEST_INTERACTIVE -eq '1') { 210000 } else { 45000 }
    if ($Isolated) {
        if ($env:PURGE_TEST_INTERACTIVE -eq '1') { throw 'The isolated desktop probe does not support interactive input.' }
        Add-Type -TypeDefinition ([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'IsolatedProbeLauncher.cs.txt')))
        $exitCode = [IsolatedProbeLauncher]::Run($exe, ($launchArguments -join ' '), $workspace, $timeoutMs)
    }
    else {
        $probe = Start-Process -FilePath $exe -ArgumentList $launchArguments -WindowStyle Hidden -PassThru
        if (!$probe.WaitForExit($timeoutMs)) {
            Stop-Process -Id $probe.Id
            throw "The disk map probe did not exit within $timeoutMs milliseconds."
        }
        $exitCode = $probe.ExitCode
    }
    Get-Content -Encoding UTF8 -LiteralPath (Join-Path $profile 'disk-map-probe.txt')
    Get-Content -Encoding UTF8 -LiteralPath (Join-Path $profile 'disk-map-clicks.txt')
    if ($exitCode -ne 0) { throw "Disk map probe failed with exit code $exitCode." }
}
finally {
    $env:PURGE_TEST_DATA_ROOT = $originalProfile
    $mountedMarker = Join-Path $root '.purge-disk-map-fixture'
    if ((Test-Path -LiteralPath $mountedMarker) -and [IO.File]::ReadAllText($mountedMarker) -eq $fixtureId) {
        & subst.exe $drive /D
    }
}
