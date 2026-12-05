"""
Castel Game auto-player - talks directly to the game API (no AI, no Claude tokens).

Login: Telethon opens the game's web app for your account and takes the fresh
Telegram "initData", which the game uses as its Authorization header.

Each round: collect resources -> collect finished trainings -> heal -> attack
weaker Vikings/Cavalries -> train units -> upgrade a building -> sleep.

Run:   python castle_bot.py          (Ctrl+C to stop)
Once:  python castle_bot.py --once   (one round, then exit - good for testing)
"""
import datetime as dt
import json
import math
import os
import random
import re
import sys
import time
from urllib.parse import parse_qs, unquote, urlparse

# all files (config, login, log, control/status) live next to this script
os.chdir(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, os.getcwd())

import requests  # noqa: E402
from telethon.sync import TelegramClient  # noqa: E402
from telethon.tl.functions.messages import RequestWebViewRequest  # noqa: E402

import config as C  # noqa: E402

LOG_FILE = "castle_bot.log"
CONTROL_FILE = "control.json"   # written by GoldSignal's hidden panel: {"paused": bool, "attack": bool}
STATUS_FILE = "status.json"     # read by the panel
EVENTS_FILE = "events.jsonl"    # one JSON per line; the panel sends them to Telegram
PID_FILE = "castle_bot.pid"


QUIET = "--quiet" in sys.argv   # started by GoldSignal in the background: log file only


def log(msg):
    line = f"[{dt.datetime.now():%Y-%m-%d %H:%M:%S}] {msg}"
    if not QUIET:
        print(line, flush=True)
    with open(LOG_FILE, "a", encoding="utf-8") as f:
        f.write(line + "\n")


def now_iso():
    return dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds")


def event(kind, **data):
    with open(EVENTS_FILE, "a", encoding="utf-8") as f:
        f.write(json.dumps({"time": now_iso(), "kind": kind, **data}, ensure_ascii=False) + "\n")


def read_control():
    try:
        with open(CONTROL_FILE, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return {}


def write_json(path, data):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False)
    os.replace(tmp, path)


def pause(rng):
    time.sleep(random.uniform(*rng))


def march_minutes(v):
    """'48m, 24s' / '1h, 2m' / 2904 (seconds) -> minutes."""
    if v is None:
        return 0.0
    if isinstance(v, (int, float)):
        return v / 60
    total = 0.0
    for num, unit in re.findall(r"(\d+)\s*([hms])", str(v)):
        total += int(num) * {"h": 60, "m": 1, "s": 1 / 60}[unit]
    return total


def parse_time(s):
    return dt.datetime.fromisoformat(s.replace("Z", "+00:00")) if s else None


# --------------------------------------------------------------------------- auth
class Auth:
    """Gets a fresh Telegram initData for the Castel web app."""

    def __init__(self):
        if not C.API_ID or not C.API_HASH:
            sys.exit("Fill in API_ID and API_HASH in config.py first.")
        self.client = TelegramClient(C.SESSION_NAME, C.API_ID, C.API_HASH)
        if QUIET:
            # in the background nobody can type a login code
            self.client.connect()
            if not self.client.is_user_authorized():
                event("error", text="login needed: run python castle_bot.py --once once in a terminal")
                log("not logged in to Telegram -> run it once in a terminal first")
                sys.exit(2)
        else:
            self.client.start(phone=C.PHONE or None)
        self.init_data = None
        self.fetched_at = 0.0

    def get(self, force=False):
        if force or not self.init_data or time.time() - self.fetched_at > 30 * 60:
            bot = self.client.get_input_entity(C.GAME_BOT)
            res = self.client(RequestWebViewRequest(
                peer=bot, bot=bot, platform="android", from_bot_menu=True, url=C.GAME_URL))
            frag = urlparse(res.url).fragment
            raw = parse_qs(frag, keep_blank_values=True).get("tgWebAppData", [""])[0]
            if not raw:
                raise RuntimeError("Could not read tgWebAppData from the web-app URL")
            self.init_data = raw if "auth_date" in raw and "=" in raw else unquote(raw)
            self.fetched_at = time.time()
            log("login: got fresh Telegram initData")
        return self.init_data


# --------------------------------------------------------------------------- api
class GameError(Exception):
    pass


class Api:
    def __init__(self, auth):
        self.auth = auth
        self.s = requests.Session()

    def _headers(self):
        return {
            "Authorization": self.auth.get(),
            "X-Platform": "telegram",
            "Accept": "application/json",
            "Content-Type": "application/json",
            "Origin": "https://play.castelgame.com",
            "Referer": "https://play.castelgame.com/",
        }

    def call(self, method, path, body=None, params=None, _retry=True):
        r = self.s.request(method, C.API_BASE + path, headers=self._headers(),
                           json=body, params=params, timeout=60)
        if r.status_code == 401 and _retry:
            self.auth.get(force=True)
            return self.call(method, path, body, params, _retry=False)
        if r.status_code >= 400:
            try:
                msg = r.json().get("message") or r.text[:300]
            except ValueError:
                msg = r.text[:300]
            raise GameError(f"{method} {path} -> {r.status_code}: {msg}")
        try:
            return r.json()
        except ValueError:
            return {}

    def get(self, path, **params):
        return self.call("GET", path, params=params or None)

    def act(self, method, path, body=None):
        """State-changing call. Skipped in DRY_RUN."""
        if C.DRY_RUN:
            log(f"   DRY_RUN: would {method} {path} {body or ''}")
            return {}
        pause(C.ACTION_PAUSE)
        return self.call(method, path, body)


# --------------------------------------------------------------------------- bot
class Bot:
    def __init__(self, api):
        self.api = api
        cfg = api.get("/game/configurations")["data"]
        self.soldiers_cfg = {s["id"]: s for s in cfg["soldiers"]}
        self.soldier_by_slug = {s["slug"]: s for s in cfg["soldiers"]}
        self.npcs = cfg["npcs"]
        self.building_cfg = {b["type"]: b for b in cfg["buildings"]}
        self.train_turn = 0
        self.max_train = {}   # barracks id -> largest number the server accepted
        self.ctrl = {}        # control.json from the Telegram panel
        log(f"config loaded: {len(self.soldiers_cfg)} soldier types, {len(self.npcs)} NPC levels")

    # ---------- state
    def load(self):
        self.now = parse_time(self.api.get("/game/time")["time"])
        self.profile = self.api.get("/profile")["data"]
        self.troops = self.api.get("/profile/troops")["data"]
        self.buildings = self.api.get("/buildings")["data"]
        self.home = self.api.get("/soldiers")["data"]
        self.res = dict(self.profile.get("resources") or {})
        p = self.profile
        log(f"state: power={p.get('power')} stamina={p['stamina']['current']} "
            f"res={self.res} marches={self.troops['march_queues']} "
            f"injured={self.troops['injureds']}")

    def spendable(self, kind):
        return self.res.get(kind, 0) - C.KEEP_RESOURCES.get(kind, 0)

    def can_pay(self, needed, times=1):
        return all(self.spendable(k) >= float(v) * times for k, v in needed.items() if float(v) > 0)

    def pay(self, needed, times=1):
        for k, v in needed.items():
            self.res[k] = self.res.get(k, 0) - float(v) * times

    def done(self, iso):
        t = parse_time(iso)
        return t is not None and t <= self.now

    # ---------- steps
    def collect(self):
        if C.COLLECT_RESOURCES:
            self.api.act("POST", "/buildings/collect")
            log("collect: resources collected")
        for b in self.buildings:
            tr = b.get("training")
            if tr and self.done(tr.get("end_at")):
                self.api.act("POST", f"/trainings/{b['id']}/collect")
                log(f"collect: finished training in {b['structure']}")
                b["training"] = None

    def heal(self):
        if not C.HEAL:
            return
        hospital = next((b for b in self.buildings if b["type"] == "hospital"), None)
        healing = hospital.get("healing") if hospital else None
        if healing:
            if self.done(healing.get("end_at")):
                self.api.act("POST", "/healing/complete")
                log("heal: collected healed troops")
            else:
                log(f"heal: hospital busy until {healing.get('end_at')}")
            return
        plan = {}
        for s in self.home:
            n = s.get("injureds", 0)
            cfg = self.soldiers_cfg.get(s["id"])
            if n <= 0 or not cfg:
                continue
            need = cfg["heal"]["needed"]
            afford = min([math.floor(self.spendable(k) / float(v)) for k, v in need.items() if float(v) > 0] or [n])
            n = min(n, max(afford, 0))
            if n > 0:
                plan[cfg["slug"]] = n
                self.pay(need, n)
        if plan:
            self.api.act("POST", "/healing/heal", {"soldiers": plan})
            log(f"heal: healing {plan}")
        else:
            log("heal: nobody to heal (or not enough resources)")

    def my_army(self, units=None):
        """Troops at home (optionally only the given slugs) and their power."""
        army, power = [], 0.0
        for s in self.home:
            cfg = self.soldiers_cfg.get(s["id"])
            if not cfg or s.get("number", 0) <= 0:
                continue
            if cfg["type"] == "spy" and not C.SEND_SPIES:
                continue
            if units and cfg["slug"] not in units:
                continue
            army.append({"slug": cfg["slug"], "number": s["number"]})
            power += s["number"] * cfg["power"]
        return army, power

    def attack(self):
        if not C.ATTACK or not self.ctrl.get("attack", True):
            log("attack: turned off")
            return
        q = self.troops["march_queues"]
        if q["used_capacity"] >= q["capacity"]:
            log("attack: all march queues busy -> skip")
            return
        if self.profile["stamina"]["current"] < C.MIN_STAMINA:
            log("attack: not enough stamina -> skip")
            return
        unlocks = self.profile.get("npc_unlocks") or {}
        # every unlocked target we can beat (with the units sent against it), strongest first
        candidates = []
        for typ, sub, margin, units in C.ATTACK_TARGETS:
            army, power = self.my_army(units)
            if not army or power < C.MIN_ATTACK_POWER:
                log(f"attack: {sub}: only {power:.0f} power at home"
                    f"{' (' + ', '.join(units) + ')' if units else ''} -> wait")
                continue
            max_lvl = unlocks.get(f"{typ}-{sub}", 1)
            candidates += [(n, army, power) for n in self.npcs
                           if n["type"] == typ and n["sub_type"] == sub and n["level"] <= max_lvl
                           and power >= n["power"] * margin]
        candidates.sort(key=lambda c: c[0]["power"], reverse=True)
        if not candidates:
            log("attack: no unlocked target I can beat right now -> skip")
            return
        castle = self.profile["castel"]
        for best, army, power in candidates[:C.MAX_TARGET_TRIES]:
            name = f"{best['sub_type']} Lv.{best['level']} (power {best['power']})"
            try:
                pos = self.api.get("/map/search", type=best["type"], sub_type=best["sub_type"],
                                   level=best["level"])["data"]
            except GameError as e:
                log(f"attack: no {name} found on map ({e})")
                continue
            body = {"type": "attack", "soldiers": army,
                    "start_x": castle["x"], "start_y": castle["y"],
                    "end_x": pos["x"], "end_y": pos["y"]}
            log(f"attack: my power {power:.0f} vs {name} at {pos['x']}:{pos['y']}")
            if C.DRY_RUN:
                self.api.act("POST", "/movements/confirm", body)
                return
            preview = self.api.call("POST", "/movements", body).get("data", {})
            minutes = march_minutes(preview.get("remain_time"))
            log(f"attack: cost {preview.get('costs')} stamina {preview.get('stamina')} "
                f"march {preview.get('remain_time')} (~{minutes:.0f} min)")
            if minutes > C.MAX_MARCH_MINUTES:
                log(f"attack: {name} too far (> {C.MAX_MARCH_MINUTES} min) -> try next")
                continue
            self.api.act("POST", "/movements/confirm", body)
            log(f"attack: march started against {name}")
            event("attack", target=best["sub_type"], level=best["level"], enemy=best["power"],
                  power=round(power), minutes=round(minutes), troops=army)
            return
        log("attack: no suitable target close enough this round")

    def train(self):
        if not C.TRAIN:
            return
        free = [b for b in self.buildings
                if b["type"] == "barracks" and not b.get("training") and not b.get("upgrade")]
        if not free:
            ends = [b["training"]["end_at"] for b in self.buildings
                    if b["type"] == "barracks" and b.get("training")]
            log(f"train: all barracks busy (next free {min(ends) if ends else '?'})")
        for b in free:
            slug = C.TRAIN_UNITS[self.train_turn % len(C.TRAIN_UNITS)]
            self.train_turn += 1
            cfg = self.soldier_by_slug.get(slug)
            if not cfg:
                log(f"train: unknown unit '{slug}'")
                continue
            need = cfg["needed"]
            afford = min(math.floor(self.spendable(k) / float(v))
                         for k, v in need.items() if float(v) > 0)
            limit = self.max_train.get(b["id"]) or C.TRAIN_BATCH or afford
            n = min(afford, limit)
            if n < 1:
                log(f"train: not enough resources for {slug}")
                continue
            # try the maximum; if the barracks refuses, halve until it accepts
            while n >= 1:
                try:
                    self.api.act("POST", f"/trainings/{b['id']}/train", {"slug": slug, "number": n})
                    self.pay(need, n)
                    log(f"train: {n} x {slug} in {b['structure']}")
                    if not C.DRY_RUN:
                        event("train", unit=slug, number=n, structure=b["structure"])
                    break
                except GameError as e:
                    m = re.search(r"more than\s+(\d+)", str(e), re.I)
                    new_n = int(m.group(1)) if m and int(m.group(1)) < n else n // 2
                    log(f"train: {n} refused ({e}) -> trying {new_n}")
                    n = new_n
                    self.max_train[b["id"]] = n

    def upgrade(self):
        if not C.UPGRADE:
            return
        builders = 2 if self.profile.get("second_builder") else 1
        busy = sum(1 for b in self.buildings if b.get("upgrade"))
        if busy:
            for b in self.buildings:
                up = b.get("upgrade")
                if up and self.done(up.get("end_at")):
                    self.api.act("POST", f"/buildings/{b['id']}/complete")
                    log(f"upgrade: finished {b['structure']}")
        if busy >= builders:
            log("upgrade: all builders busy -> skip")
            return
        top = {}
        for b in self.buildings:
            top[b["type"]] = max(top.get(b["type"], 0), b["level"])

        def prio(b):
            t = b["type"]
            p = C.UPGRADE_PRIORITY.index(t) if t in C.UPGRADE_PRIORITY else 99
            return (b["level"], p)

        first_reason = None
        for b in sorted(self.buildings, key=prio):
            if b.get("upgrade") or b.get("training") or b["level"] >= C.MAX_BUILDING_LEVEL:
                continue
            levels = self.building_cfg.get(b["type"], {}).get("levels", [])
            nxt = next((l for l in levels if l["level"] == b["level"] + 1), None)
            if not nxt:
                continue
            missing = [f"{r['type']} L{r['level']}" for r in nxt["needed"]["levels"]
                       if top.get(r["type"], 0) < int(r["level"])]
            if missing:
                first_reason = first_reason or f"{b['structure']} needs {', '.join(missing)}"
                continue
            if not self.can_pay(nxt["needed"]["resources"]):
                first_reason = first_reason or \
                    f"{b['structure']} costs {nxt['needed']['resources']} (have {self.res})"
                continue
            try:
                self.api.act("POST", f"/buildings/{b['id']}/upgrade")
                self.pay(nxt["needed"]["resources"])
                log(f"upgrade: {b['structure']} -> level {b['level'] + 1}")
                if not C.DRY_RUN:
                    event("upgrade", building=b["type"], structure=b["structure"], level=b["level"] + 1)
                return
            except GameError as e:
                log(f"upgrade: {b['structure']} refused ({e})")
        log(f"upgrade: nothing possible right now ({first_reason or 'all busy/max'})")

    def write_status(self, paused=False):
        p = self.profile
        home = {self.soldiers_cfg[s["id"]]["slug"]: s["number"] for s in self.home
                if s.get("number", 0) > 0 and s["id"] in self.soldiers_cfg}
        busy = [{"structure": b["structure"], "end_at": b["training"]["end_at"],
                 "number": b["training"].get("number")}
                for b in self.buildings if b["type"] == "barracks" and b.get("training")]
        upgrading = [{"structure": b["structure"], "level": b["level"] + 1,
                      "end_at": (b.get("upgrade") or {}).get("end_at")}
                     for b in self.buildings if b.get("upgrade")]
        write_json(STATUS_FILE, {
            "time": now_iso(), "paused": paused, "dry_run": C.DRY_RUN,
            "attack_on": bool(C.ATTACK and self.ctrl.get("attack", True)),
            "power": p.get("power"), "stamina": p["stamina"]["current"],
            "resources": self.res, "marches": self.troops["march_queues"],
            "injured": self.troops["injureds"], "home": home,
            "eagle_power": round(self.my_army(["eagle-eye"])[1]),
            "training": busy, "upgrading": upgrading, "castle_level": next(
                (b["level"] for b in self.buildings if b["type"] == "castel"), None),
        })

    def round(self):
        self.ctrl = read_control()
        self.load()
        paused = bool(self.ctrl.get("paused"))
        self.write_status(paused)
        if paused:
            log("paused from Telegram panel -> nothing to do")
            return
        for step in (self.collect, self.heal, self.attack, self.train, self.upgrade):
            try:
                step()
            except GameError as e:
                log(f"{step.__name__}: server said {e}")
            except Exception as e:  # noqa: BLE001 - one broken step must not stop the bot
                log(f"{step.__name__}: error {e!r}")
        self.write_status(paused)


def main():
    once = "--once" in sys.argv
    log(f"=== Castel bot starting (DRY_RUN={C.DRY_RUN}) ===")
    with open(PID_FILE, "w") as f:
        f.write(str(os.getpid()))
    bot = Bot(Api(Auth()))
    event("started")
    fails = 0
    while True:
        try:
            bot.round()
            fails = 0
        except Exception as e:  # noqa: BLE001
            fails += 1
            log(f"round failed: {e!r}")
            if fails in (3, 20):   # tell Telegram once it keeps failing, not every round
                event("error", text=str(e)[:300])
        if once:
            break
        wait = random.uniform(*C.ROUND_PAUSE)
        log(f"sleeping {wait:.0f}s")
        time.sleep(wait)


if __name__ == "__main__":
    try:
        main()
    except KeyboardInterrupt:
        log("stopped by user")
    finally:
        try:
            os.remove(PID_FILE)
        except OSError:
            pass
