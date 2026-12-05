# ===================== Castel Game API bot - settings =====================

# ---- Telegram login (https://my.telegram.org -> "API development tools") ----
# Put your own values into secrets_local.py (see secrets_local.example.py) - never commit them.
try:
    from secrets_local import API_ID, API_HASH, PHONE
except ImportError:
    API_ID, API_HASH, PHONE = 0, "", ""
SESSION_NAME = "castle_session"   # creates castle_session.session = your login. Keep it private!

GAME_BOT = "CastelGame_bot"
GAME_URL = "https://play.castelgame.com/telegram"
API_BASE = "https://api.castelgame.ir/api"

# ---- Safety ----
DRY_RUN = False       # True = only read + log decisions. Set False to really play.

# ---- Timing (seconds) ----
ROUND_PAUSE = (180, 360)       # pause between rounds (random)
ACTION_PAUSE = (2, 6)          # pause between single actions (random)

# ---- Attack (Vikings / Cavalries) ----
ATTACK = True
ATTACK_TARGETS = [   # (type, sub_type, margin, units): attack if power of `units` >= enemy power * margin
    # every attack: send ONLY Eagle Eye (عقاب نظر); its power must be >= 70% of the enemy's
    ("wandering", "vikings", 0.70, ["eagle-eye"]),
    ("teach", "cavalry", 0.70, ["eagle-eye"]),
]
MIN_STAMINA = 5                # one attack costs ~5 stamina
MIN_ATTACK_POWER = 100000      # don't send tiny leftover groups (wait until the army is home)
MAX_MARCH_MINUTES = 20         # skip targets that are too far away
MAX_TARGET_TRIES = 4           # if the best target is too far, try up to 4 levels lower
SEND_SPIES = False             # never send spy units to fight

# ---- Training ----
TRAIN = True
TRAIN_UNITS = ["eagle-eye"]    # only Eagle Eye (add e.g. "soldier" to train more types in turn)
TRAIN_BATCH = 0                # 0 = as many as possible (resources / barracks limit)
KEEP_RESOURCES = {"iron": 5000, "stone": 5000, "wood": 5000, "food": 10000}  # never spend below this

# ---- Buildings ----
UPGRADE = True
# Upgrade order: first matching building that can be upgraded wins. Others follow by lowest level.
UPGRADE_PRIORITY = ["castel", "wall", "barracks", "hospital", "camp", "research",
                    "food", "wood", "stone", "iron", "hideout", "alliance"]
MAX_BUILDING_LEVEL = 20

# ---- Other ----
COLLECT_RESOURCES = True       # press "collect all" for resource buildings
HEAL = True                    # heal wounded troops when the hospital is idle
