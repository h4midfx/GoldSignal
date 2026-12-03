# Publishes GoldSignal for Linux (self-contained: the server needs no .NET) and copies it to your server.
#
# First time (fresh Ubuntu server, with your domain pointing at it):
#   powershell -ExecutionPolicy Bypass -File scripts\deploy-server.ps1 -Server 1.2.3.4 -Setup -Domain gold.example.com -CopySettings -CopyData
# Updates later:
#   powershell -ExecutionPolicy Bypass -File scripts\deploy-server.ps1 -Server 1.2.3.4
#
# -Setup        runs scripts/server-setup.sh on the server (service, https with Caddy, firewall)
# -Domain       your domain for https (optional; without it the page is http://IP:5190)
# -CopySettings copies appsettings.Local.json (your keys). It must contain a WebPassword and the PublicUrl.
# -CopyData     copies the data folder (signals, journal, subscribers). STOP THE BOT ON YOUR PC FIRST.
# Needs OpenSSH (built into Windows 10/11: ssh and scp).
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [string]$User = "root",
    [string]$Domain = "",
    [switch]$Setup,
    [switch]$CopySettings,
    [switch]$CopyData
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "publish/linux"
$app = "/opt/goldsignal"
$target = "$User@$Server"

if ($CopySettings) {
    $local = Get-Content (Join-Path $root "src/GoldSignal.Web/appsettings.Local.json") -Raw | ConvertFrom-Json
    if (-not $local.GoldSignal.WebPassword) { throw "Add GoldSignal:WebPassword to appsettings.Local.json first: the admin page is locked from the internet without it." }
    if (-not $local.GoldSignal.PublicUrl) { Write-Warning "No GoldSignal:PublicUrl in appsettings.Local.json: subscribers get no private page link. Example: https://$Domain" }
}

Write-Host "1/4 Building for Linux..."
dotnet publish (Join-Path $root "src/GoldSignal.Web") -c Release -r linux-x64 --self-contained true -o $out
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Remove-Item (Join-Path $out "appsettings.Local.json") -ErrorAction SilentlyContinue

if ($Setup) {
    Write-Host "2/4 Setting up the server..."
    scp (Join-Path $root "scripts/server-setup.sh") "${target}:/tmp/server-setup.sh"
    ssh $target "bash /tmp/server-setup.sh $Domain"
} else {
    Write-Host "2/4 (server already set up)"
}

Write-Host "3/4 Copying..."
ssh $target "systemctl stop goldsignal || true; mkdir -p $app"
# The data folder on the server is never overwritten, unless -CopyData.
scp -r "$out/*" "${target}:$app/"
if ($CopySettings) { scp (Join-Path $root "src/GoldSignal.Web/appsettings.Local.json") "${target}:$app/" }
if ($CopyData) { scp -r (Join-Path $root "src/GoldSignal.Web/data") "${target}:$app/" }

Write-Host "4/4 Starting..."
ssh $target "chmod +x $app/GoldSignal.Web && chown -R goldsignal:goldsignal $app && systemctl restart goldsignal && sleep 3 && systemctl --no-pager status goldsignal | head -5"
Write-Host ""
Write-Host "Done. The bot now runs on the server. STOP IT ON YOUR PC (Ctrl+C), so only one copy answers Telegram."
if ($Domain) { Write-Host "Admin page: https://$Domain   Status page: https://$Domain/status" }
