# Starts the GoldSignal bot and keeps it running (Phase 63):
#  - restarts it 15 seconds after it crashes or stops,
#  - also restarts it when it hangs (the web page does not answer for 5 minutes in a row),
#  - writes what happened to logs\watchdog.log (the bot's own output stays in this window).
# Run:  powershell -ExecutionPolicy Bypass -File scripts\start-bot.ps1
# Start with Windows:  scripts\install-autostart.ps1
param([int]$Port = 5190)

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$logDir = Join-Path $root "logs"
New-Item -ItemType Directory -Force $logDir | Out-Null
$log = Join-Path $logDir "watchdog.log"

function Write-Log([string]$text) {
    $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  $text"
    Write-Host $line
    Add-Content -Path $log -Value $line -Encoding utf8
}

function Test-Bot {
    try {
        $r = Invoke-WebRequest -Uri "http://localhost:$Port/api/public/status" -UseBasicParsing -TimeoutSec 20
        return $r.StatusCode -eq 200
    } catch { return $false }
}

# Phase 157: touched every minute; the bot tells you in Telegram when it gets old (the watchdog is gone).
$alive = Join-Path $logDir "watchdog-alive.txt"
function Set-Alive { Set-Content -Path $alive -Value (Get-Date).ToUniversalTime().ToString("o") -Encoding ascii }

$restarts = 0
while ($true) {
    Set-Alive
    Write-Log "Building and starting GoldSignal on http://localhost:$Port ..."
    $proc = Start-Process -FilePath "dotnet" -ArgumentList @("run", "--project", "src/GoldSignal.Web", "-c", "Release", "--", "--urls", "http://localhost:$Port") `
        -NoNewWindow -PassThru
    $started = Get-Date
    $failures = 0
    while (-not $proc.HasExited) {
        Start-Sleep -Seconds 60
        Set-Alive
        if ($proc.HasExited) { break }
        if (((Get-Date) - $started).TotalMinutes -lt 3) { continue } # give the build and first run time
        if (Test-Bot) { $failures = 0 }
        else {
            $failures++
            Write-Log "No answer from the bot ($failures/5)"
            if ($failures -ge 5) {
                Write-Log "The bot hangs: stopping it to restart"
                taskkill /PID $proc.Id /T /F | Out-Null
                break
            }
        }
    }
    $restarts++
    Write-Log "GoldSignal stopped (exit code $($proc.ExitCode)). Restart #$restarts in 15 seconds. Press Ctrl+C to quit."
    Start-Sleep -Seconds 15
}
