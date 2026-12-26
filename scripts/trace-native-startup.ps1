# Run a single local repro under an already installed Sysinternals ProcDump.
# Do not run this as part of the normal install, update or test workflow.
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$ProcDumpPath,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\outputs\native-crash')
)

$ErrorActionPreference = 'Stop'
$app = Get-Item -LiteralPath $AppPath
$monitor = Get-Item -LiteralPath $ProcDumpPath
if ($app.PSIsContainer -or $app.Name -ne 'Performix.exe') {
    throw 'AppPath must point to Performix.exe.'
}
if ($monitor.PSIsContainer -or $monitor.Name -notin 'procdump64.exe', 'procdump.exe') {
    throw 'ProcDumpPath must point to a local Sysinternals ProcDump executable.'
}
if (Get-Process -Name Performix -ErrorAction SilentlyContinue) {
    throw 'Quit the existing Performix instance from the tray before tracing startup.'
}
if (-not $PSCmdlet.ShouldProcess($app.FullName, 'Run one startup under ProcDump with a local mini dump on unhandled exception')) {
    return
}

$target = [System.IO.Directory]::CreateDirectory(
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
Write-Warning 'Mini dumps may contain private data. Keep the dump and diagnostic logs local.'
Write-Host "Dump folder: $($target.FullName)"
Write-Host "Stage log: $(Join-Path $app.DirectoryName 'crashdiag.log')"
# -x starts a new process. No system-wide debugger, automatic EULA acceptance,
# registry changes to WER, uploads, full dumps or deliberate test crashes.
& $monitor.FullName -mm -n 1 -e -x $target.FullName $app.FullName --crashdiag --update-no-auto
if ($LASTEXITCODE -ne 0) { throw "ProcDump exited with code $LASTEXITCODE." }
