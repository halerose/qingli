$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Run this test on a disposable GitHub-hosted Windows runner.'
}
$inputDir = Join-Path $env:RUNNER_TEMP 'purge-test-inputs'
$outputDir = Join-Path $env:RUNNER_TEMP 'purge-test-results'
$work = Join-Path $env:RUNNER_TEMP 'Purge Upgrade Probe'
New-Item -ItemType Directory -Path $inputDir,$outputDir,$work | Out-Null
$repo = Split-Path -Parent $PSScriptRoot
$source = Join-Path $work 'source'
New-Item -ItemType Directory -Path "$source/Assets" -Force | Out-Null
Copy-Item -LiteralPath "$repo/installer" -Destination "$source/installer" -Recurse
Copy-Item -LiteralPath "$repo/Assets/AppIcon.ico" -Destination "$source/Assets"
Copy-Item -LiteralPath "$repo/LICENSE" -Destination $source
$compiler = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (!$compiler) { $compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe' }

function Get-ReleaseFixture([string]$Version, [string]$Sha256) {
    $name = "Purge-$Version-win-x64-Setup.exe"
    $path = Join-Path $inputDir $name
    Invoke-WebRequest -Uri "https://github.com/halerose/qingli/releases/download/v$Version/$name" -OutFile $path
    if ((Get-FileHash -LiteralPath $path).Hash -ine $Sha256) {
        throw "Fixture checksum mismatch: $name"
    }
}
Get-ReleaseFixture '1.1.0' '5e2307a477e3de64eea7a0913e062fe98a04c33ac06a581531cb98c378ba2c0d'
Get-ReleaseFixture '2.0.3' 'd44a5ca388b2aa277c63d3bbcc7274ae3e5a018f224ec14b027266a35f4bbc61'

function Check([string]$Message, [bool]$Condition) {
    if (!$Condition) { throw $Message }
    "PASS: $Message"
}

function Invoke-TestSetup([string]$Path, [string]$Label, [string]$Directory) {
    $log = Join-Path $outputDir "$Label-install.log"
    $flags = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/CURRENTUSER','/NOICONS', ('/LOG="{0}"' -f $log))
    if ($Directory) { $flags += ('/DIR="{0}"' -f $Directory) }
    $process = Start-Process -FilePath $Path -ArgumentList $flags -PassThru -Wait -WindowStyle Hidden
    if ($process.ExitCode -ne 0) { throw "Installer $Label exited with code $($process.ExitCode)." }
}

function Build-TestSetup([string]$Version, [string]$Payload) {
    & $compiler "/DMyAppVersion=$Version" '/DMyArch=x64' "/DSourceDir=$Payload" "$source/installer/PurgeSetup.iss" |
        Out-File -LiteralPath "$outputDir/$Version-build.log"
    if ($LASTEXITCODE -ne 0) {
        Get-Content -LiteralPath "$outputDir/$Version-build.log" -Tail 20
        throw "Compiling test installer $Version failed."
    }
}

$install = Join-Path $work 'installed'
$profile = Join-Path $env:LOCALAPPDATA 'Purge'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E6C34A2-7F19-4C8B-A540-9D31E20B1045}_is1'
Check 'runner has a clean test profile' (!(Test-Path -LiteralPath $key) -and !(Test-Path -LiteralPath $profile))
Invoke-TestSetup "$inputDir/Purge-1.1.0-win-x64-Setup.exe" 'older' $install
Invoke-TestSetup "$inputDir/Purge-2.0.3-win-x64-Setup.exe" 'released' ''
$installed = Get-ItemProperty -LiteralPath $key
Check 'official installers used the same directory' ($installed.DisplayVersion -eq '2.0.3' -and $installed.InstallLocation.TrimEnd('\') -eq $install)
Check 'prior official version has no inventory' (!$installed.PSObject.Properties['PurgeInstalledFiles'])
$legacy = Join-Path $install 'mscordaccore_amd64_amd64_10.0.1526.53008.dll'
Check 'official upgrade reproduced the exact obsolete runtime' ((Get-FileHash -LiteralPath $legacy).Hash -ieq '3eb536b8bd054c0b4a19332d25ffc90787f307b0367bae4dc222417d8107d247')

$payload = Join-Path $work 'payload'
New-Item -ItemType Directory -Path "$payload/Fixtures/Linked",$profile | Out-Null
Copy-Item -LiteralPath "$install/Purge.exe","$install/Purge.dll" -Destination $payload
foreach ($name in 'obsolete.dll','edited.dll','locked.dll','kept.dll') {
    Set-Content -LiteralPath "$payload/Fixtures/$name" -Value "Fixture: $name"
}
Set-Content -LiteralPath "$payload/Fixtures/Linked/file.dll" -Value 'Directory junction test fixture'
$sentinels = @{
    "$profile/settings.json" = '{"test": "keep settings"}'
    "$profile/history.json" = '{"test": "keep history"}'
    "$install/user-notes.txt" = 'Keep this user file.'
}
foreach ($file in $sentinels.Keys) { Set-Content -LiteralPath $file -Value $sentinels[$file] }
$hashes = @{}
foreach ($file in $sentinels.Keys) { $hashes[$file] = (Get-FileHash -LiteralPath $file).Hash }

Build-TestSetup '2.0.4' $payload
Invoke-TestSetup "$source/dist/Purge-2.0.4-win-x64-Setup.exe" 'first' ''
$installed = Get-ItemProperty -LiteralPath $key
Check 'same-directory upgrade registered test version 2.0.4' ($installed.DisplayVersion -eq '2.0.4' -and $installed.InstallLocation.TrimEnd('\') -eq $install)
Check 'known legacy component was removed on the first managed upgrade' (!(Test-Path -LiteralPath $legacy))
Check 'inventory includes a delivered file' ($installed.PurgeInstalledFiles -match '\|Fixtures\\obsolete\.dll')

Set-Content -LiteralPath "$install/Fixtures/edited.dll" -Value 'User changed this old component.'
$hashes["$install/Fixtures/edited.dll"] = (Get-FileHash -LiteralPath "$install/Fixtures/edited.dll").Hash
$outside = Join-Path $work 'unmanaged'
Move-Item -LiteralPath "$install/Fixtures/Linked" -Destination $outside
New-Item -ItemType Junction -Path "$install/Fixtures/Linked" -Target $outside | Out-Null
$hashes["$outside/file.dll"] = (Get-FileHash -LiteralPath "$outside/file.dll").Hash
Remove-Item -LiteralPath "$payload/Fixtures/Linked/file.dll"
Remove-Item -LiteralPath "$payload/Fixtures/Linked"
foreach ($name in 'obsolete.dll','edited.dll','locked.dll') { Remove-Item -LiteralPath "$payload/Fixtures/$name" }
Build-TestSetup '2.0.5' $payload
$lock = [IO.File]::Open("$install/Fixtures/locked.dll", 'Open', 'Read', 'Read')
try {
    Invoke-TestSetup "$source/dist/Purge-2.0.5-win-x64-Setup.exe" 'second-locked' ''
    Check 'unused installer-owned file was removed' (!(Test-Path -LiteralPath "$install/Fixtures/obsolete.dll"))
    Check 'still-shipped file was retained' (Test-Path -LiteralPath "$install/Fixtures/kept.dll")
    Check 'locked file was retained for retry' ((Test-Path -LiteralPath "$install/Fixtures/locked.dll") -and (Get-ItemProperty -LiteralPath $key).PurgeInstalledFiles -match '\|Fixtures\\locked\.dll')
} finally {
    $lock.Dispose()
}
Invoke-TestSetup "$source/dist/Purge-2.0.5-win-x64-Setup.exe" 'retry' ''
Check 'retry removed the now-unlocked unused component' (!(Test-Path -LiteralPath "$install/Fixtures/locked.dll"))
foreach ($file in $hashes.Keys) {
    Check "preserved file: $file" ((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $hashes[$file])
}
Check 'Purge was not launched and no scheduled task was registered' (!(Get-Process Purge -ErrorAction SilentlyContinue) -and !(Get-ScheduledTask -TaskName PurgeSafeCleanup -ErrorAction SilentlyContinue))
