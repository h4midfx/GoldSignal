# Starts the GoldSignal bot and restarts it if it crashes.
# Run:  powershell -ExecutionPolicy Bypass -File scripts\start-bot.ps1
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
while ($true) {
    Write-Host "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  Starting GoldSignal on http://localhost:5190 ..."
    dotnet run --project src/GoldSignal.Web -c Release -- --urls http://localhost:5190
    Write-Host "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')  GoldSignal stopped (exit code $LASTEXITCODE). Restarting in 15 seconds. Press Ctrl+C to quit."
    Start-Sleep -Seconds 15
}
