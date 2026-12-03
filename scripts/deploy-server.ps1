# Publishes GoldSignal and copies it to your Linux server, then restarts it.
# First time: follow docs\DEPLOY.md steps 1, 2 and 4 on the server (install .NET, create the service).
# Run:  powershell -ExecutionPolicy Bypass -File scripts\deploy-server.ps1 -Server 1.2.3.4
# Needs OpenSSH (built into Windows 10/11: ssh and scp commands).
param(
    [Parameter(Mandatory = $true)][string]$Server,
    [string]$User = "root",
    [string]$Path = "/opt/goldsignal",
    [switch]$CopySettings
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "publish"

Write-Host "1/3 Building..."
dotnet publish (Join-Path $root "src/GoldSignal.Web") -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

Write-Host "2/3 Copying to $User@${Server}:$Path ..."
ssh "$User@$Server" "mkdir -p $Path"
# The data folder (signals, journal, subscribers) on the server is never overwritten.
scp -r "$out/*" "$User@${Server}:$Path/"
if ($CopySettings) {
    scp (Join-Path $root "src/GoldSignal.Web/appsettings.Local.json") "$User@${Server}:$Path/"
}

Write-Host "3/3 Restarting the service..."
ssh "$User@$Server" "chown -R www-data $Path && systemctl restart goldsignal && systemctl --no-pager status goldsignal | head -5"
Write-Host "Done. Stop the bot on your PC now, so only one copy answers Telegram."
