param(
    [Parameter(Mandatory)][string]$BaselineExe,
    [string]$CandidateExe,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [int]$Repetitions = 2,
    [ValidateRange(1, 50000)][int]$LargeRows = 6000,
    [switch]$OnlyLarge
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new output directory.' }
$output = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$csv = Join-Path $output 'measurements.csv'
[IO.File]::WriteAllText($csv, "label,large_rows,selected,trial,move_calls,scan_writes,drive_refreshes,scan_write_ms,refresh_start_ms,outcome_ready_ms,visible_ms,refresh_to_visible_ms,ready_to_visible_ms,done_ms`r`n")
$fixture = New-Item -ItemType Directory -Path (Join-Path $output 'shared-fixture')
$marker = [Guid]::NewGuid().ToString('N')
[IO.File]::WriteAllText((Join-Path $fixture.FullName '.marker'), $marker)
$executables = @{ baseline = (Resolve-Path -LiteralPath $BaselineExe).Path }
if ($CandidateExe) { $executables.candidate = (Resolve-Path -LiteralPath $CandidateExe).Path }
$savedEnv = @{}
foreach ($name in @('PURGE_TEST_DATA_ROOT', 'PURGE_PERF_OUTPUT', 'PURGE_PERF_LABEL', 'PURGE_PERF_LARGE_COUNT', 'PURGE_PERF_SELECTED', 'PURGE_PERF_FIXTURE_MARKER')) {
    $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
try {
    for ($repeat = 1; $repeat -le $Repetitions; $repeat++) {
        foreach ($case in @(@(0, 1), @($LargeRows, 3))) {
            if ($OnlyLarge -and $case[0] -eq 0) { continue }
            $order = if (!$CandidateExe) { @('baseline') } elseif ($repeat % 2) { @('baseline', 'candidate') } else { @('candidate', 'baseline') }
            foreach ($label in $order) {
                $profile = Join-Path $output ("profile-{0}-{1}-{2}" -f $repeat, $case[0], $label)
                New-Item -ItemType Directory -Path $profile | Out-Null
                $settings = @{ SelectedDrive = [IO.Path]::GetPathRoot($profile); Language = 'en'; AutoCheckUpdates = $false; HasCompletedOnboarding = $true }
                [IO.File]::WriteAllText((Join-Path $profile 'settings.json'), ($settings | ConvertTo-Json))
                $env:PURGE_TEST_DATA_ROOT = $profile
                $env:PURGE_PERF_OUTPUT = $csv
                $env:PURGE_PERF_LABEL = "$label-$repeat"
                $env:PURGE_PERF_LARGE_COUNT = $case[0]
                $env:PURGE_PERF_SELECTED = $case[1]
                $env:PURGE_PERF_FIXTURE_MARKER = $marker
                $process = Start-Process -FilePath $executables[$label] -ArgumentList '--selftest', '--refresh-performance-probe' -WindowStyle Hidden -PassThru
                if (!$process.WaitForExit(180000)) { Stop-Process -Id $process.Id; throw "$label probe timed out; profile: $profile" }
                if ($process.ExitCode -ne 0) { throw "$label probe failed: $(Get-Content -Raw -ErrorAction SilentlyContinue ($csv + '.error'))" }
                Write-Output "$label repetition $repeat large rows $($case[0]) finished"
            }
        }
    }
}
finally {
    foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process') }
}
