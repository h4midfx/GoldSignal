#!/usr/bin/env bash
# One-time setup of a fresh Ubuntu/Debian server for GoldSignal. deploy-server.ps1 -Setup runs it for you.
#   sudo bash server-setup.sh                 -> the bot on http://SERVER-IP:5190 (no https)
#   sudo bash server-setup.sh gold.example.com -> https://gold.example.com with a free certificate (Caddy)
# The domain's DNS "A" record must point at this server before you run it with a domain.
set -euo pipefail
DOMAIN="${1:-}"
APP=/opt/goldsignal

echo "== 1/4 user and folder"
id goldsignal >/dev/null 2>&1 || useradd --system --home "$APP" --shell /usr/sbin/nologin goldsignal
mkdir -p "$APP/data"
chown -R goldsignal:goldsignal "$APP"

echo "== 2/4 service (starts on boot, restarts after a crash)"
if [ -n "$DOMAIN" ]; then LISTEN="http://127.0.0.1:5190"; else LISTEN="http://0.0.0.0:5190"; fi
cat > /etc/systemd/system/goldsignal.service <<EOF
[Unit]
Description=GoldSignal (XAUUSD signals + Telegram bot)
After=network-online.target
Wants=network-online.target

[Service]
WorkingDirectory=$APP
ExecStart=$APP/GoldSignal.Web --urls $LISTEN
Restart=always
RestartSec=10
User=goldsignal
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=DOTNET_gcServer=0
NoNewPrivileges=true
ProtectSystem=full
ReadWritePaths=$APP

[Install]
WantedBy=multi-user.target
EOF
systemctl daemon-reload
systemctl enable goldsignal >/dev/null

echo "== 3/4 https"
if [ -n "$DOMAIN" ]; then
  apt-get update -qq
  apt-get install -y -qq caddy
  cat > /etc/caddy/Caddyfile <<EOF
$DOMAIN {
    encode gzip
    reverse_proxy 127.0.0.1:5190
}
EOF
  systemctl restart caddy
  echo "   https://$DOMAIN (the certificate is made on the first visit)"
else
  echo "   skipped (no domain): the page is http://SERVER-IP:5190 - use a domain for https before you log in from outside"
fi

echo "== 4/4 firewall"
if command -v ufw >/dev/null; then
  ufw allow OpenSSH >/dev/null
  if [ -n "$DOMAIN" ]; then ufw allow 80/tcp >/dev/null; ufw allow 443/tcp >/dev/null; else ufw allow 5190/tcp >/dev/null; fi
  ufw --force enable >/dev/null
  echo "   ufw on"
fi
echo "Setup done."
