# Windows launch smoke gate: run each published exe variant with --smoke-test.
# The app loads the main window, every view and every dialog in an isolated
# temp data directory (no update check / network / scheduled tasks), writes
# smoke-result.txt and exits 0 on success, 1 on any load failure.
# Usage: pwsh tools/smoke-test.ps1 publish/SteamNameHelper.exe publish/SteamNameHelper-self-contained.exe
param(
    [Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)]
    [string[]]$Exes
)

$ErrorActionPreference = "Stop"

foreach ($exe in $Exes) {
    if (-not (Test-Path $exe)) { throw "smoke: exe not found: $exe" }
    $dataDir = Join-Path $env:RUNNER_TEMP ("smoke-" + [IO.Path]::GetFileNameWithoutExtension($exe) + "-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
    $env:STEAMNAMEHELPER_DATA_DIR = $dataDir
    $env:STEAMNAMEHELPER_SMOKE = "1"
    Write-Host "smoke: launching $exe (data dir: $dataDir)"
    $proc = Start-Process -FilePath (Resolve-Path $exe) -ArgumentList "--smoke-test" -PassThru
    if (-not $proc.WaitForExit(120000)) {
        $proc.Kill()
        throw "smoke: $exe did not exit within 120s"
    }
    $resultFile = Join-Path $dataDir "smoke-result.txt"
    $progressFile = Join-Path $dataDir "smoke-progress.txt"
    if (Test-Path $progressFile) { Write-Host "smoke progress:"; Get-Content $progressFile | Write-Host }
    if (Test-Path $resultFile) { Get-Content $resultFile | Write-Host }
    $crashLog = Join-Path $dataDir "crash.log"
    if (Test-Path $crashLog) {
        Get-Content $crashLog | Write-Host
        throw "smoke: $exe wrote crash.log"
    }
    if ($proc.ExitCode -ne 0) {
        throw "smoke: $exe exited with code $($proc.ExitCode)"
    }
    if (-not (Test-Path $resultFile)) {
        throw "smoke: $exe produced no smoke-result.txt"
    }
    Write-Host "smoke: $exe OK"
}
Write-Host "smoke: all variants passed"
