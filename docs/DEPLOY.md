# Putting GoldSignal online

There are two ways. Both keep your keys in `appsettings.Local.json`, which is never committed.

| | Tunnel on your PC | Server (VPS) |
|---|---|---|
| Cost | free | about 4–6 € a month |
| Runs when your PC is off | ❌ | ✅ 24/7 |
| Address | `https://random-words.trycloudflare.com` (changes every start) | your domain, `https://gold.example.com` |
| Good for | testing the subscriber pages today | real use |

**Before anything goes online, add a web password** to `appsettings.Local.json`:

```json
"GoldSignal": { "WebPassword": "a-long-password-only-you-know", "PublicUrl": "https://gold.example.com" }
```

Without `WebPassword` the admin page is **locked** for every visitor from the internet (it can change risk settings
and delete the journal). The public status page (`/status`), the EA feed and the subscribers' private pages (`/me/…`)
work either way. After 10 wrong passwords in 15 minutes, an address must wait.

---

## A. Tunnel on this PC (free, for testing)

1. Install cloudflared once: `winget install --id Cloudflare.cloudflared` (then open a new terminal).
2. Start the bot as usual, then in a second terminal:

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\start-tunnel.ps1
   ```

3. It prints the address and writes it into `PublicUrl`, so «👤 My account» in Telegram now shows each subscriber their page link.
   Ctrl+C stops the tunnel and clears `PublicUrl`.

The address changes every time, so old page links stop working after a restart. For a fixed address use a server, or a
named Cloudflare tunnel with your own domain (a free Cloudflare account).

---

## B. Server (24/7)

### 1. Get a server and a domain (you do this, it costs money)

* A small Linux VPS: Hetzner CX22, DigitalOcean, Contabo… **Ubuntu 24.04**, 2 GB RAM, in the EU.
  You get an IP address and a root password or SSH key.
* Optional but recommended: a domain (or a free subdomain, e.g. DuckDNS). Point its DNS **A record** at the server's IP.
  With a domain you get **https** automatically; without one the page is `http://IP:5190` (do not log in over plain http
  from public Wi-Fi).

### 2. One command from your PC

In the GoldSignal folder, with `WebPassword` and `PublicUrl` in `appsettings.Local.json`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\deploy-server.ps1 -Server 1.2.3.4 -Setup -Domain gold.example.com -CopySettings -CopyData
```

* **Stop the bot on your PC first** (Ctrl+C), so the newest signals and subscribers are copied with `-CopyData`.
* It builds a Linux version that needs no .NET on the server, and runs `scripts/server-setup.sh` there:
  a `goldsignal` service (starts on boot, restarts after a crash), Caddy for https, and the firewall.
* Leave out `-Domain` for http on port 5190.

### 3. Only one copy at a time

Telegram talks to **one** running bot. When the server runs it, keep it off on your PC
(turn off the autostart from `install-autostart.ps1` too), otherwise both send signals.

### Updates

```powershell
powershell -ExecutionPolicy Bypass -File scripts\deploy-server.ps1 -Server 1.2.3.4
```

The server's data folder is kept. Useful commands on the server:

```bash
systemctl status goldsignal            # running?
journalctl -u goldsignal -f            # live log
systemctl restart goldsignal
```

Backups: the bot already writes a daily copy into `/opt/goldsignal/data/backups`. Copy that folder off the server now and then:
`scp -r root@1.2.3.4:/opt/goldsignal/data/backups .`
