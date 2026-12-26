#Requires -Version 5.1
# Exercise the shipped Windows PowerShell updater with non-executable fixtures.
# Both the app directory and the child process's TEMP and log paths are isolated.
$ErrorActionPreference = 'Stop'
$workspace = Join-Path (Split-Path $PSScriptRoot -Parent) '.tmp'
$fixture = Join-Path $workspace ('update-lock-test-' + [guid]::NewGuid().ToString('N'))
$updater = Join-Path $PSScriptRoot 'invoke-update.ps1'
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$originalTemp = $env:TEMP
$originalTmp = $env:TMP
$originalLocal = $env:LOCALAPPDATA
$files = @('Performix.exe', 'Performix.dll', 'PerformixMcp.exe', 'PerformixMcp.dll',
    'PerformixMcp.deps.json', 'PerformixMcp.runtimeconfig.json', 'Performix.Core.dll')
try {
    $payload = Join-Path $fixture 'payload'
    New-Item -ItemType Directory -Path $payload -Force | Out-Null
    $env:LOCALAPPDATA = $env:TEMP = $env:TMP = $fixture
    foreach ($file in $files) { [IO.File]::WriteAllText((Join-Path $payload $file), 'new') }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $fixture 'package.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip)
    $sha = (Get-FileHash -LiteralPath $zip).Hash
    foreach ($canRename in @($false, $true)) {
        $target = Join-Path $fixture ('app-' + $canRename)
        New-Item -ItemType Directory -Path $target | Out-Null
        foreach ($file in $files) { [IO.File]::WriteAllText((Join-Path $target $file), 'old') }
        $config = Join-Path $target 'preysense.json'
        [IO.File]::WriteAllText($config, '{}')
        $share = [IO.FileShare]::Read
        if ($canRename) { $share = $share -bor [IO.FileShare]::Delete }
        # The last file in the bridge set forces a full rollback in the denial case.
        $reader = [IO.File]::Open((Join-Path $target 'Performix.Core.dll'), 'Open', 'Read', $share)
        try {
            & $powershell -NoProfile -ExecutionPolicy Bypass -File $updater -Zip $zip -Target $target -ProcessId 2147483000 -Sha256 $sha -NoRestart
            $exitCode = $LASTEXITCODE
            $expectedCode = if ($canRename) { 0 } else { 2 }
            if ($exitCode -ne $expectedCode) { throw "Expected $expectedCode, got $exitCode" }
            if ($reader.ReadByte() -ne [int][char]'o') { throw 'Existing reader lost its original file' }
            $expected = if ($canRename) { 'new' } else { 'old' }
            foreach ($file in $files) {
                if ([IO.File]::ReadAllText((Join-Path $target $file)) -ne $expected) { throw "Unexpected contents of $file" }
            }
            if ([IO.File]::ReadAllText($config) -ne '{}') { throw 'User preferences changed' }
        } finally { $reader.Dispose() }
    }
    Write-Host 'PASS: live reader, denied rename, rollback, config preservation'
} finally {
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
    $env:LOCALAPPDATA = $originalLocal
    if (Test-Path -LiteralPath $fixture) {
        $resolved = (Resolve-Path -LiteralPath $fixture).ProviderPath
        if ((Split-Path $resolved -Parent) -eq (Resolve-Path -LiteralPath $workspace).ProviderPath -and
            (Split-Path $resolved -Leaf) -match '^update-lock-test-[a-f0-9]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
