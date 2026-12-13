param(
    [Parameter(Mandatory)][string]$Dotnet,
    [Parameter(Mandatory)][string]$BaselineDll,
    [Parameter(Mandatory)][string]$CandidateDll,
    [Parameter(Mandatory)][string]$OutputCsv,
    [int]$Repetitions = 5
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputCsv) { throw 'Choose a new output CSV.' }
$header = 'label,scenario,repetition,targets,move_calls,moved,skipped,failed,plan_ms,first_ms,safety_ms,measure_recheck_ms,recycling_ms,rename_ms,execute_ms,rescan_ms,total_ms,cancel_latency_ms,cancel_exception'
[IO.File]::WriteAllText($OutputCsv, $header + [Environment]::NewLine)
for ($n = 1; $n -le $Repetitions; $n++) {
    foreach ($scenario in @('small', 'deep', 'large', 'catalog', 'cancel')) {
        $order = if ($n % 2) { @('baseline', 'candidate') } else { @('candidate', 'baseline') }
        foreach ($label in $order) {
            $dll = if ($label -eq 'baseline') { $BaselineDll } else { $CandidateDll }
            & $Dotnet $dll $scenario $label $n $OutputCsv
            if ($LASTEXITCODE -ne 0) { throw "$label $scenario $n failed with $LASTEXITCODE" }
        }
    }
}
