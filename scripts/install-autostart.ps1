# Makes Windows start the GoldSignal bot every time you log in (a Task Scheduler task, no admin rights needed).
# Install:  powershell -ExecutionPolicy Bypass -File scripts\install-autostart.ps1
# Remove:   powershell -ExecutionPolicy Bypass -File scripts\install-autostart.ps1 -Remove
param([switch]$Remove)

$name = "GoldSignal bot"
if ($Remove) {
    Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
    Write-Host "Autostart removed."
    return
}

$script = Join-Path $PSScriptRoot "start-bot.ps1"
$action = New-ScheduledTaskAction -Execute "powershell.exe" `
    -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$script`""
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
# Keep running on battery and never stop after a time limit.
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
Register-ScheduledTask -TaskName $name -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Write-Host "Done. GoldSignal now starts by itself when you log in to Windows."
Write-Host "It runs hidden (no window to close by mistake). Its log: logs\watchdog.log. Stop it: Stop-ScheduledTask -TaskName '$name'"
Write-Host "Start it now without logging out:  Start-ScheduledTask -TaskName '$name'"
Write-Host "Your PC must stay on and not sleep. For 24/7 without your PC, see docs\DEPLOY.md."
