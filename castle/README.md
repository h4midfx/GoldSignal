# Castle player (private)

Plays Castel Game (@CastelGame_bot) through the game API. GoldSignal starts it in the background and shows a
hidden Persian panel in your own Telegram chat when you type the password (`CastlePassword` in
`src/GoldSignal.Web/appsettings.Local.json`). Nothing about it appears in any menu.

## Setup on a new PC
```
python -m pip install telethon requests
```
1. Copy `secrets_local.example.py` to `secrets_local.py` and fill in api_id / api_hash (my.telegram.org) and phone.
2. Log in once in a terminal: `python castle_bot.py --once` (type the Telegram code).
3. Set `"CastlePassword": "..."` in `appsettings.Local.json` and start GoldSignal.

Rules live in `config.py`. Private / runtime files (`secrets_local.py`, `*.session`, logs, `control.json`,
`status.json`, `events.jsonl`) are git-ignored.
