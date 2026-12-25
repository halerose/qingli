param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [string]$PreviousInstaller
)

$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Run this installer test on a disposable GitHub-hosted Windows runner.'
}

$testDir = Join-Path $env:RUNNER_TEMP 'Purge installed test'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E6C34A2-7F19-4C8B-A540-9D31E20B1045}_is1'
$dataDir = Join-Path $env:LOCALAPPDATA 'Purge'
if ((Test-Path -LiteralPath $uninstallKey) -or (Test-Path -LiteralPath $dataDir)) {
    throw 'The runner already has a Purge installation or profile.'
}

function Invoke-Installer([string]$Path, [string]$Log, [string]$Directory) {
    $arguments = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/CURRENTUSER', '/TASKS=desktopicon', '/LANG=english', "/LOG=`"$Log`"")
    if ($Directory) { $arguments += "/DIR=`"$Directory`"" }
    $process = Start-Process -FilePath (Resolve-Path -LiteralPath $Path).Path -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Tail 30 }
        throw "Installer exited with code $($process.ExitCode)."
    }
}

$installArguments = @{ Directory = $testDir }
$profileHashes = @{}
if ($PreviousInstaller) {
    Invoke-Installer -Path $PreviousInstaller -Log (Join-Path $env:RUNNER_TEMP 'purge-previous-install.log') -Directory $testDir
    $old = Get-ItemProperty -LiteralPath $uninstallKey
    if ($old.DisplayVersion -ne '1.0.14' -or $old.InstallLocation.TrimEnd('\') -ne $testDir) {
        throw 'The upstream installer did not register the expected version and directory.'
    }
    New-Item -ItemType Directory -Path $dataDir | Out-Null
    Set-Content -LiteralPath (Join-Path $dataDir 'settings.json') -Value '{"Language":"zh","AutoCheckUpdates":true,"HasCompletedOnboarding":true}'
    Set-Content -LiteralPath (Join-Path $dataDir 'history.json') -Value '{"Entries":[]}'
    foreach ($file in Get-ChildItem -LiteralPath $dataDir -File) {
        $profileHashes[$file.FullName] = (Get-FileHash -LiteralPath $file.FullName).Hash
    }
    $installArguments.Clear()
}

$installLog = Join-Path $env:RUNNER_TEMP 'purge-install.log'
Invoke-Installer -Path $Installer -Log $installLog @installArguments
$installed = Get-ItemProperty -LiteralPath $uninstallKey
if ($installed.DisplayVersion -ne $ExpectedVersion -or $installed.InstallLocation.TrimEnd('\') -ne $testDir) {
    throw 'The installer did not register the expected version and directory.'
}
foreach ($file in $profileHashes.Keys) {
    if ((Get-FileHash -LiteralPath $file).Hash -ne $profileHashes[$file]) {
        throw "Installer modified the existing profile file: $file"
    }
}
if ($PreviousInstaller) { Write-Output 'PASS: The x64 upgrade preserved the installation directory, settings and history.' }

$executable = Join-Path $testDir 'Purge.exe'
$installedIcon = Join-Path $testDir 'Assets/AppIcon.ico'
$sourceIcon = Join-Path $PSScriptRoot '../Assets/AppIcon.ico'
if ((Get-FileHash -LiteralPath $installedIcon).Hash -ne (Get-FileHash -LiteralPath $sourceIcon).Hash) {
    throw 'The installed Purge icon differs from the repository icon.'
}
$shell = New-Object -ComObject WScript.Shell
foreach ($folder in 'Programs', 'DesktopDirectory') {
    $path = Join-Path ([Environment]::GetFolderPath($folder)) 'Purge.lnk'
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing Purge shortcut: $path" }
    $shortcut = $shell.CreateShortcut($path)
    if ($shortcut.TargetPath -ne $executable -or $shortcut.IconLocation -ne "$installedIcon,0") {
        throw "Wrong target or icon in Purge shortcut: $path"
    }
}
Write-Output 'PASS: The Start menu and desktop shortcuts use the installed Purge icon.'
$repairPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Repair Purge.lnk'
if (!(Test-Path -LiteralPath $repairPath -PathType Leaf)) { throw "Missing repair shortcut: $repairPath" }
$repairShortcut = $shell.CreateShortcut($repairPath)
if ($repairShortcut.TargetPath -ne $executable -or $repairShortcut.Arguments -ne '--recover' -or $repairShortcut.IconLocation -ne "$installedIcon,0") {
    throw "Wrong target, arguments or icon in repair shortcut: $repairPath"
}
Write-Output 'PASS: The Start menu repair shortcut opens the recovery entry.'
$logText = Get-Content -LiteralPath $installLog -Raw
foreach ($name in @('Purge.exe', 'AppIcon.ico')) {
    if (!$logText.Contains("Requested Windows icon refresh for $name")) {
        throw "The installer did not request a Windows icon refresh for $name."
    }
}
Write-Output 'PASS: The installer requested Windows icon refreshes for the application and icon file.'
& (Join-Path $PSScriptRoot 'Test-Startup.ps1') -Executable $executable -ExpectedVersion "$ExpectedVersion.0"
