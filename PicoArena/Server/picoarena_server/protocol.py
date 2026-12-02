"""Wire Protocol V2+ constants, binary structs, court bounds, and sanitizers.

Zero transport or runtime state dependencies.
"""

from __future__ import annotations

import math
import re
import struct
from typing import Any, List, Optional, Tuple

# ---------------------------------------------------------------------------
# Protocol Constants & Binary Structs (Little-Endian)
# ---------------------------------------------------------------------------

DEFAULT_HTTP_PORT = 8765
DEFAULT_UDP_PORT = 47910
DEFAULT_DISCOVERY_PORT = 47911

MSG_POSE = 0x01
MSG_FIRE = 0x02
MSG_HIT = 0x03

MSG_JOIN_ROOM = 0x10
MSG_LEAVE_ROOM = 0x11
MSG_SWITCH_TEAM = 0x12
MSG_LIST_ROOMS = 0x13
MSG_CLIENT_ANNOUNCE = 0x14

MSG_ROOM_STATE = 0x20
MSG_ROOM_LIST = 0x21
MSG_KICKED = 0x22

# Exact byte-verified structs:
# 0x01 POSE: byte type, byte slot, 8s clientId, int32 seq,
#            3f headPos, 4f headRot, byte shieldActive,
#            3f shieldPos, 4f shieldRot, byte petalsLeft, int32 koCount
POSE_STRUCT = struct.Struct("<BB8si3f4fB3f4fBi")
assert POSE_STRUCT.size == 76, f"POSE_STRUCT size mismatch: {POSE_STRUCT.size}"

# 0x02 FIRE: byte type, byte slot, 8s clientId, int32 seq,
#            3f origin, 3f dir, byte charged, byte team
FIRE_STRUCT = struct.Struct("<BB8si3f3fBB")
assert FIRE_STRUCT.size == 40, f"FIRE_STRUCT size mismatch: {FIRE_STRUCT.size}"

# 0x03 HIT: byte type, byte attackerSlot, 8s victimId, int32 seq, int32 damage
HIT_STRUCT = struct.Struct("<BB8sii")
assert HIT_STRUCT.size == 18, f"HIT_STRUCT size mismatch: {HIT_STRUCT.size}"

MAX_PLAYERS_PER_ROOM = 6
MAX_PLAYERS_PER_TEAM = 3
TEAM_BLUE = 0
TEAM_RED = 1

STATE_WAITING = "WAITING"
STATE_COUNTDOWN = "COUNTDOWN"
STATE_PLAYING = "PLAYING"
STATE_SUMMARY = "SUMMARY"

DEFAULT_COUNTDOWN_SEC = 3.0
RESPAWN_DELAY_SEC = 2.0
SPAWN_INVULN_SEC = 1.5
PLAYER_TIMEOUT_SEC = 18.0
SUMMARY_PLAYER_TIMEOUT_SEC = 45.0
KICK_COOLDOWN_SEC = 10.0
DEVICE_TIMEOUT_SEC = 10.0
MAX_FPV_BYTES = 256 * 1024
FPV_TTL_SEC = 60.0
FPV_CLIENT_ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,32}$")
HEARTBEAT_INTERVAL_SEC = 0.5   # 2 Hz ROOM_STATE heartbeat
BEACON_INTERVAL_SEC = 1.0      # 1 Hz Discovery beacon
TICK_RATE_HZ = 30.0
SSE_INTERVAL_SEC = 1.0 / 30.0  # 30 fps Spectator stream

# HADO Court bounds (matching Unity PracticeStage.CreateRoom left-handed Y-up)
COURT_MIN_X = -3.45
COURT_MAX_X = 3.45
COURT_MID_Z = 1.55
BLUE_MIN_Z = -2.2
BLUE_MAX_Z = 1.15
RED_MIN_Z = 1.95
RED_MAX_Z = 4.65
COURT_WALL_MIN_Z = -3.6
COURT_WALL_MAX_Z = 5.8
COURT_WALL_MAX_Y = 4.2


# ---------------------------------------------------------------------------
# Numeric & Wire Sanitization Helpers
# ---------------------------------------------------------------------------

def clamp(v: float, lo: float, hi: float) -> float:
    return lo if v < lo else (hi if v > hi else v)


def sanitize_float(v: float, default: float = 0.0, limit: float = 1e4) -> float:
    if not math.isfinite(v):
        return default
    return clamp(v, -limit, limit)


def _safe_int(val: Any, default: int, lo: Optional[int] = None, hi: Optional[int] = None) -> int:
    if isinstance(val, bool) or val is None:
        return default
    try:
        num = float(val)
        if not math.isfinite(num):
            return default
        res = int(round(num))
    except (TypeError, ValueError, OverflowError):
        return default
    if lo is not None and res < lo:
        res = lo
    if hi is not None and res > hi:
        res = hi
    return res


def _safe_float(val: Any, default: float, lo: Optional[float] = None, hi: Optional[float] = None) -> float:
    if isinstance(val, bool) or val is None:
        return default
    try:
        res = float(val)
        if not math.isfinite(res):
            return default
    except (TypeError, ValueError, OverflowError):
        return default
    if lo is not None and res < lo:
        res = lo
    if hi is not None and res > hi:
        res = hi
    return res


def sanitize_vec3(xyz: Tuple[float, float, float], default: Tuple[float, float, float] = (0.0, 0.0, 0.0)) -> List[float]:
    return [
        sanitize_float(xyz[0], default[0]),
        sanitize_float(xyz[1], default[1]),
        sanitize_float(xyz[2], default[2]),
    ]


def sanitize_quat(xyzw: Tuple[float, float, float, float]) -> List[float]:
    x = sanitize_float(xyzw[0], 0.0, 10.0)
    y = sanitize_float(xyzw[1], 0.0, 10.0)
    z = sanitize_float(xyzw[2], 0.0, 10.0)
    w = sanitize_float(xyzw[3], 1.0, 10.0)
    mag = math.sqrt(x * x + y * y + z * z + w * w)
    if mag < 1e-6:
        return [0.0, 0.0, 0.0, 1.0]
    inv = 1.0 / mag
    return [x * inv, y * inv, z * inv, w * inv]


def normalize_client_id(raw: Any) -> str:
    if isinstance(raw, (bytes, bytearray)):
        text = raw.decode("ascii", errors="ignore")
    else:
        text = str(raw or "")
    cleaned = text.replace("\x00", "").strip()
    if len(cleaned) > 8:
        cleaned = cleaned[:8]
    return cleaned


def encode_client_id_8(client_id: str) -> bytes:
    clean = normalize_client_id(client_id)
    return clean.encode("ascii", errors="replace")[:8].ljust(8, b" ")
