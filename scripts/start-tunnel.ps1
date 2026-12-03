# Puts the bot running on THIS PC online with a free Cloudflare quick tunnel (no account, no domain needed).
# The address looks like https://random-words.trycloudflare.com and changes every time the tunnel starts;
# this script writes it into appsettings.Local.json as PublicUrl, so subscriber page links follow it.
# It only works while this PC is on and the bot runs. For 24/7 use a server (docs/DEPLOY.md).
#
# Once: install cloudflared yourself:  winget install --id Cloudflare.cloudflared
# Then (bot already running):          powershell -ExecutionPolicy Bypass -File scripts\start-tunnel.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$settingsFile = Join-Path $root "src/GoldSignal.Web/appsettings.Local.json"

if (-not (Get-Command cloudflared -ErrorAction SilentlyContinue)) {
    throw "cloudflared is not installed. Run: winget install --id Cloudflare.cloudflared   (then open a new terminal)"
}
$settings = Get-Content $settingsFile -Raw | ConvertFrom-Json
if (-not $settings.GoldSignal.WebPassword) {
    Write-Warning "No WebPassword: the admin page stays locked from the internet (only the status page and subscriber pages work). Add GoldSignal:WebPassword to open it from outside."
}

function Set-PublicUrl([string]$url) {
    $json = Get-Content $settingsFile -Raw | ConvertFrom-Json
    if ($json.GoldSignal.PSObject.Properties.Name -contains "PublicUrl") { $json.GoldSignal.PublicUrl = $url }
    else { $json.GoldSignal | Add-Member -NotePropertyName PublicUrl -NotePropertyValue $url }
    # The bot reads this file again on change, so the new address is used without a restart.
    $json | ConvertTo-Json -Depth 20 | Set-Content $settingsFile -Encoding utf8
}

$log = Join-Path $env:TEMP "goldsignal-tunnel.log"
Remove-Item $log -ErrorAction SilentlyContinue
Write-Host "Starting the tunnel to http://localhost:5190 ..."
$proc = Start-Process cloudflared -ArgumentList "tunnel", "--no-autoupdate", "--url", "http://localhost:5190" -RedirectStandardError $log -PassThru -NoNewWindow
try {
    $url = $null
    for ($i = 0; $i -lt 60 -and -not $url; $i++) {
        Start-Sleep -Seconds 1
        if (Test-Path $log) {
            $m = Select-String -Path $log -Pattern "https://[a-z0-9-]+\.trycloudflare\.com" | Select-Object -First 1
            if ($m) { $url = $m.Matches[0].Value }
        }
    }
    if (-not $url) { throw "The tunnel did not start; see $log" }
    Set-PublicUrl $url
    Write-Host ""
    Write-Host "Online:  $url"
    Write-Host "Status:  $url/status"
    Write-Host "PublicUrl in appsettings.Local.json set to it (subscriber page links use it now)."
    Write-Host "Keep this window open. Ctrl+C stops the tunnel."
    Wait-Process -Id $proc.Id
}
finally {
    if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
    Set-PublicUrl ""
    Write-Host "Tunnel stopped; PublicUrl cleared."
}
