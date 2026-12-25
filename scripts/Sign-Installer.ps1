[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Installer,

    [Parameter(Mandatory)]
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$CertificateThumbprint,

    [Parameter(Mandatory)]
    [uri]$TimestampUrl,

    # Select an SDK version explicitly when the default SignTool cannot use
    # the timestamp service. The URL is never changed by this script.
    [string]$SignToolPath
)

$ErrorActionPreference = 'Stop'
if (!$TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -ine 'https') {
    throw 'TimestampUrl must be an absolute HTTPS URL.'
}

$file = Get-Item -LiteralPath $Installer
if ($file -isnot [IO.FileInfo] -or $file.Extension -ne '.exe') {
    throw 'Installer must be a Windows executable file.'
}

if ($SignToolPath) {
    $toolFile = Get-Item -LiteralPath $SignToolPath
    if ($toolFile -isnot [IO.FileInfo] -or $toolFile.Name -ine 'signtool.exe') {
        throw 'SignToolPath must point to signtool.exe.'
    }
    $signToolExecutable = $toolFile.FullName
} else {
    $signTool = Get-Command signtool.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$signTool) {
        throw 'SignTool was not found. Put the Windows SDK on PATH or pass -SignToolPath to a tested signtool.exe.'
    }
    $signToolExecutable = $signTool.Source
}

# Replace the installer only after signing and verification succeed.
$stagedInstaller = Join-Path $file.DirectoryName ('.qingli-signing-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    Copy-Item -LiteralPath $file.FullName -Destination $stagedInstaller
    & $signToolExecutable sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 $stagedInstaller
    if ($LASTEXITCODE -ne 0) {
        throw "SignTool signing failed (exit code $LASTEXITCODE; tool: $signToolExecutable; timestamp URL: $TimestampUrl). Check the tool output, certificate, network and RFC 3161 endpoint compatibility. Select a tested SDK with -SignToolPath or explicitly supply another approved endpoint; the original installer was not changed."
    }

    & $signToolExecutable verify /pa /tw $stagedInstaller
    if ($LASTEXITCODE -ne 0) { throw "SignTool verification failed (exit code $LASTEXITCODE; tool: $signToolExecutable). The original installer was not changed." }

    [IO.File]::Replace($stagedInstaller, $file.FullName, [NullString]::Value)
    Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256
}
finally {
    if (Test-Path -LiteralPath $stagedInstaller) { Remove-Item -LiteralPath $stagedInstaller }
}
