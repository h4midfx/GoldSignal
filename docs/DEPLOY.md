# Running GoldSignal 24/7 on a server

On your own PC the bot only works while the PC is on and the app is running.
To get signals day and night, run it on a small Linux server (VPS).

> You create the server account and pay for it yourself (about 4–6 € a month).
> Everything after that can be done for you.

## 1. Get a server

Any small Linux VPS works, for example Hetzner (CX22), Contabo or DigitalOcean:

* Ubuntu 24.04, 2 GB RAM is enough
* Location: Germany or another EU country
* You get an IP address and a root password or SSH key

## 2. Install .NET on the server

```bash
sudo apt update && sudo apt install -y dotnet-runtime-10.0 aspnetcore-runtime-10.0
```

## 3. Copy the app

On your PC, in the GoldSignal folder:

```powershell
dotnet publish src/GoldSignal.Web -c Release -o publish
scp -r publish root@YOUR-SERVER-IP:/opt/goldsignal
scp src/GoldSignal.Web/appsettings.Local.json root@YOUR-SERVER-IP:/opt/goldsignal/
```

**Before copying, add a web password** to `appsettings.Local.json`, because the page can change your risk settings:

```json
"WebPassword": "a-long-password-only-you-know"
```

## 4. Start it as a service (starts again after a reboot or crash)

Create `/etc/systemd/system/goldsignal.service`:

```ini
[Unit]
Description=GoldSignal
After=network-online.target

[Service]
WorkingDirectory=/opt/goldsignal
ExecStart=/usr/bin/dotnet /opt/goldsignal/GoldSignal.Web.dll --urls http://0.0.0.0:5190
Restart=always
RestartSec=10
User=www-data
Environment=ASPNETCORE_ENVIRONMENT=Production

[Install]
WantedBy=multi-user.target
```

```bash
sudo chown -R www-data /opt/goldsignal
sudo systemctl enable --now goldsignal
sudo systemctl status goldsignal
```

The web page is then at `http://YOUR-SERVER-IP:5190` (with your password).
For `https://` with your own domain, put Caddy in front (`sudo apt install caddy`, one line in its config).

## 5. Important

* **Only one copy of the bot may run at a time.** Stop the app on your PC when the server runs it,
  otherwise both answer Telegram and both send signals.
* Data (signals, journal, settings) lives in `/opt/goldsignal/data`. Copy it to keep a backup.
* Update: publish again, copy the files, `sudo systemctl restart goldsignal`.
