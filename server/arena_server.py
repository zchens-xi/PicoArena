#!/usr/bin/env python3
"""
HADO MR Arena V2 Control Server + 3D Spectator Stream Backend.
Zero-dependency Python 3 (stdlib only).

Services:
  - HTTP Console & REST/SSE API : http://0.0.0.0:8765
  - UDP Game & Control Server   : 0.0.0.0:47910
  - UDP LAN Discovery Broadcast : <broadcast>:47911 (1 Hz)

Exact V2 Wire Protocol (Little-Endian):
  Discovery Beacon (UTF-8 ASCII, :47911, 1 Hz):
    PICO_SRV_V2|<udp_port>|<http_port>|<rooms_csv>
    rooms_csv = semicolon-separated code:count:max:hp:dur:state

  Control Packets (UDP :47910, byte[0]=type, byte[1..]=UTF-8 JSON):
    0x10 JOIN_ROOM      (C->S)
    0x11 LEAVE_ROOM     (C->S)
    0x12 SWITCH_TEAM    (C->S)
    0x13 LIST_ROOMS     (C->S)
    0x14 CLIENT_ANNOUNCE (C->S, pre-room & in-room LAN device telemetry)
    0x20 ROOM_STATE     (S->C, on change + 2 Hz heartbeat)
    0x21 ROOM_LIST      (S->C, reply to 0x13)
    0x22 KICKED         (S->C, Director kick notification)

  Real-Time Gameplay Packets (UDP :47910, compact binary):
    0x01 POSE (76 bytes): <BB8si3f4fB3f4fBi
    0x02 FIRE (40 bytes): <BB8si3f3fBB
    0x03 HIT  (18 bytes): <BB8sii
"""

from __future__ import annotations

import argparse
import collections
import fcntl
import json
import math
import os
import random
import re
import signal
import socket
import struct
import sys
import threading
import time
import urllib.parse
from dataclasses import dataclass, field
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, Callable, Deque, Dict, List, Optional, Set, Tuple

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
HTTP_BODY_TIMEOUT_SEC = 10.0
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
# Utility Helpers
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


def normalize_room_code(code: Any) -> str:
    return "".join(ch for ch in str(code or "").strip() if ch.isalnum())[:8]


def encode_client_id_8(client_id: str) -> bytes:
    clean = normalize_client_id(client_id)
    return clean.encode("ascii", errors="replace")[:8].ljust(8, b" ")


def quat_mul(a: Tuple[float, float, float, float], b: Tuple[float, float, float, float]) -> List[float]:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ]


def quat_from_yaw_pitch(yaw_rad: float, pitch_rad: float) -> List[float]:
    """Unity left-handed Y-up Euler(pitch, yaw, 0): q_y * q_x."""
    hy = yaw_rad * 0.5
    hp = pitch_rad * 0.5
    qy = (0.0, math.sin(hy), 0.0, math.cos(hy))
    qx = (math.sin(hp), 0.0, 0.0, math.cos(hp))
    return quat_mul(qy, qx)


def quat_from_look_dir(dx: float, dy: float, dz: float) -> List[float]:
    horiz = math.hypot(dx, dz)
    if horiz < 1e-5 and abs(dy) < 1e-5:
        return [0.0, 0.0, 0.0, 1.0]
    yaw = math.atan2(dx, dz)
    pitch = -math.atan2(dy, max(horiz, 1e-5))
    pitch = clamp(pitch, -1.1, 1.1)
    return quat_from_yaw_pitch(yaw, pitch)


def quat_rotate_vec(q: List[float], v: Tuple[float, float, float]) -> List[float]:
    qx, qy, qz, qw = q
    vx, vy, vz = v
    tx = 2.0 * (qy * vz - qz * vy)
    ty = 2.0 * (qz * vx - qx * vz)
    tz = 2.0 * (qx * vy - qy * vx)
    return [
        vx + qw * tx + (qy * tz - qz * ty),
        vy + qw * ty + (qz * tx - qx * tz),
        vz + qw * tz + (qx * ty - qy * tx),
    ]


def discover_lan_interfaces() -> Tuple[List[str], List[str]]:
    """Return (lan_ips, broadcast_addrs) using Linux stdlib sockets/ioctl with safe fallbacks."""
    lan_ips: List[str] = []
    bcasts: List[str] = ["255.255.255.255"]

    # Primary outbound IP via UDP connect trick (no packets sent)
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            s.connect(("8.8.8.8", 80))
            ip = s.getsockname()[0]
            if ip and not ip.startswith("127.") and ip not in lan_ips:
                lan_ips.append(ip)
        finally:
            s.close()
    except OSError:
        pass

    # Linux ioctl interface enumeration for broadcast addresses
    SIOCGIFADDR = 0x8915
    SIOCGIFBRDADDR = 0x8919
    try:
        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            for _, ifname in socket.if_nameindex():
                if ifname == "lo":
                    continue
                ifreq = struct.pack("256s", ifname[:15].encode("utf-8"))
                try:
                    addr_res = fcntl.ioctl(sock.fileno(), SIOCGIFADDR, ifreq)
                    ip = socket.inet_ntoa(addr_res[20:24])
                    if ip and not ip.startswith("127.") and ip not in lan_ips:
                        lan_ips.append(ip)
                except OSError:
                    continue
                try:
                    brd_res = fcntl.ioctl(sock.fileno(), SIOCGIFBRDADDR, ifreq)
                    brd = socket.inet_ntoa(brd_res[20:24])
                    if brd and brd != "0.0.0.0" and brd not in bcasts:
                        bcasts.append(brd)
                except OSError:
                    pass
        finally:
            sock.close()
    except Exception:
        pass

    if "127.0.0.1" not in bcasts:
        bcasts.append("127.0.0.1")

    # Prefer real RFC1918 LAN IPs (e.g. 192.168.x.x / 10.x.x.x) ahead of virtual TUN ranges (198.18.x.x)
    def _lan_priority(ip_str: str) -> int:
        if ip_str.startswith("192.168."):
            return 0
        if ip_str.startswith("10."):
            return 1
        if ip_str.startswith("172."):
            try:
                second = int(ip_str.split(".")[1])
                if 16 <= second <= 31:
                    return 2
            except ValueError:
                pass
        return 3

    lan_ips.sort(key=_lan_priority)
    return lan_ips, bcasts


# ---------------------------------------------------------------------------
# Data Models
# ---------------------------------------------------------------------------

@dataclass
class RoomRules:
    max_petals: int = 4
    shield_hp: int = 3
    duration: int = 80
    orb_speed: float = 16.0
    win_ko: int = 5

    @classmethod
    def from_dict(cls, data: Optional[Dict[str, Any]], base: Optional["RoomRules"] = None) -> "RoomRules":
        ref = base or cls()
        d = data or {}
        def _int(key: str, default: int, lo: int, hi: int) -> int:
            raw = d.get(key, default)
            if isinstance(raw, bool) or raw is None:
                return int(clamp(default, lo, hi))
            try:
                fval = float(raw)
                if not math.isfinite(fval):
                    return int(clamp(default, lo, hi))
                val = int(round(fval))
            except (TypeError, ValueError, OverflowError):
                val = default
            return int(clamp(val, lo, hi))

        def _flt(key: str, default: float, lo: float, hi: float) -> float:
            raw = d.get(key, default)
            if isinstance(raw, bool) or raw is None:
                return round(clamp(default, lo, hi), 2)
            try:
                val = float(raw)
                if not math.isfinite(val):
                    val = default
            except (TypeError, ValueError, OverflowError):
                val = default
            return round(clamp(val, lo, hi), 2)

        return cls(
            max_petals=_int("maxPetals", ref.max_petals, 1, 8),
            shield_hp=_int("shieldHp", ref.shield_hp, 1, 6),
            duration=_int("duration", ref.duration, 30, 180),
            orb_speed=_flt("orbSpeed", ref.orb_speed, 8.0, 24.0),
            win_ko=_int("winKo", ref.win_ko, 3, 15),
        )

    def to_dict(self) -> Dict[str, Any]:
        return {
            "maxPetals": self.max_petals,
            "shieldHp": self.shield_hp,
            "duration": self.duration,
            "orbSpeed": self.orb_speed,
            "winKo": self.win_ko,
        }


@dataclass
class PlayerState:
    client_id: str
    name: str
    device: str  # "PICO" or "PC"
    team: int    # 0 = Blue, 1 = Red
    slot: int    # 0..2 Blue, 3..5 Red
    addr: Optional[Tuple[str, int]] = None
    is_bot: bool = False

    petals: int = 4
    ko: int = 0
    alive: bool = True
    respawn_at: float = 0.0
    invuln_until: float = 0.0
    hit_flash_until: float = 0.0

    head_pos: List[float] = field(default_factory=lambda: [0.0, 1.60, 0.0])
    head_rot: List[float] = field(default_factory=lambda: [0.0, 0.0, 0.0, 1.0])
    shield_active: bool = False
    shield_pos: List[float] = field(default_factory=lambda: [0.0, 1.35, 0.65])
    shield_rot: List[float] = field(default_factory=lambda: [0.0, 0.0, 0.0, 1.0])

    last_pose_seq: int = -1
    last_pose_at: float = 0.0
    last_pose_gap_ms: float = 0.0
    last_seen: float = field(default_factory=time.monotonic)
    bot_seq: int = 1
    bot_fire_seq: int = 1
    bot_phase: float = field(default_factory=lambda: random.uniform(0.0, math.tau))
    bot_next_fire: float = 0.0
    bot_shield_until: float = 0.0
    bot_shield_cd_until: float = 0.0
    bot_home_x: float = 0.0
    bot_home_z: float = 0.0

    def to_protocol_dict(self) -> Dict[str, Any]:
        return {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "team": self.team,
            "slot": self.slot,
            "petals": self.petals,
            "ko": self.ko,
            "alive": self.alive,
        }

    def to_spectator_dict(
        self,
        now: float,
        max_petals: int,
        has_fpv: bool = False,
        fpv_updated_ms: float = 0.0,
    ) -> Dict[str, Any]:
        flash = 0.0
        if now < self.hit_flash_until:
            flash = round(clamp((self.hit_flash_until - now) / 0.35, 0.0, 1.0), 3)
        respawn_in = 0.0 if self.alive else round(max(0.0, self.respawn_at - now), 2)
        invuln_in = round(max(0.0, self.invuln_until - now), 2) if self.alive else 0.0
        if self.is_bot:
            last_seen_ms = 0.0
            pose_gap_ms = round(1000.0 / TICK_RATE_HZ, 1)
            freshness = "SIM"
        else:
            last_seen_ms = round(max(0.0, (now - self.last_seen) * 1000.0), 1)
            pose_gap_ms = round(self.last_pose_gap_ms, 1) if self.last_pose_at > 0.0 else last_seen_ms
            if last_seen_ms <= 600.0:
                freshness = "LIVE"
            elif last_seen_ms <= 3000.0:
                freshness = "LAG"
            else:
                freshness = "STALE"
        return {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "team": self.team,
            "slot": self.slot,
            "petals": self.petals,
            "maxPetals": max_petals,
            "ko": self.ko,
            "alive": self.alive,
            "respawnIn": respawn_in,
            "invuln": invuln_in > 0.0,
            "invulnIn": invuln_in,
            "isBot": self.is_bot,
            "hitFlash": flash,
            "lastPoseGapMs": pose_gap_ms,
            "lastSeenMs": last_seen_ms,
            "freshness": freshness,
            "hasFpv": bool(has_fpv),
            "fpvUpdatedMs": fpv_updated_ms,
            "headPos": [round(c, 3) for c in self.head_pos],
            "headRot": [round(c, 4) for c in self.head_rot],
            "shieldActive": self.shield_active,
            "shieldPos": [round(c, 3) for c in self.shield_pos],
            "shieldRot": [round(c, 4) for c in self.shield_rot],
        }


@dataclass
class DeviceInfo:
    client_id: str
    ip: str
    name: str
    device: str
    app_state: str
    room_code: str
    petals: int
    max_petals: int
    shield_hp: int
    max_shield_hp: int
    anchor_located: bool
    fps: float
    mode: str
    role: str
    last_seen: float = field(default_factory=time.monotonic)

    def to_dict(self, now: float, has_fpv: bool, fpv_updated_ms: float) -> Dict[str, Any]:
        return {
            "id": self.client_id,
            "ip": self.ip,
            "name": self.name,
            "device": self.device,
            "appState": self.app_state,
            "roomCode": self.room_code,
            "petals": self.petals,
            "maxPetals": self.max_petals,
            "shieldHp": self.shield_hp,
            "maxShieldHp": self.max_shield_hp,
            "anchorLocated": self.anchor_located,
            "fps": self.fps,
            "mode": self.mode,
            "role": self.role,
            "lastSeenMs": round(max(0.0, (now - self.last_seen) * 1000.0), 1),
            "hasFpv": bool(has_fpv),
            "fpvUpdatedMs": fpv_updated_ms,
        }


@dataclass
class FpvSlot:
    cond: threading.Condition
    frame: Optional[bytes] = None
    seq: int = 0
    updated_at: float = 0.0
    retired: bool = False


@dataclass
class EnergyOrb:
    orb_id: int
    owner_id: str
    owner_slot: int
    team: int
    charged: bool
    pos: List[float]
    direction: List[float]
    speed: float
    from_bot: bool = False
    age: float = 0.0
    ttl: float = 2.6
    trail: Deque[List[float]] = field(default_factory=lambda: collections.deque(maxlen=12))

    def to_dict(self) -> Dict[str, Any]:
        return {
            "id": self.orb_id,
            "team": self.team,
            "charged": self.charged,
            "pos": [round(c, 3) for c in self.pos],
            "dir": [round(c, 3) for c in self.direction],
            "trail": [[round(c, 3) for c in pt] for pt in self.trail],
            "age": round(self.age, 3),
        }


@dataclass
class ImpactEffect:
    effect_id: int
    pos: List[float]
    kind: str   # "hit", "ko", "shield"
    team: int
    age: float = 0.0
    ttl: float = 0.55

    def to_dict(self) -> Dict[str, Any]:
        return {
            "id": self.effect_id,
            "pos": [round(c, 3) for c in self.pos],
            "kind": self.kind,
            "team": self.team,
            "age": round(self.age, 3),
            "ttl": round(self.ttl, 3),
        }


def default_spawn_pose(team: int, slot: int) -> Tuple[List[float], List[float]]:
    """Return sensible initial (head_pos, head_rot) for a slot on Blue or Red half-court."""
    lane_idx = slot % 3
    lane_xs = [-1.45, 0.0, 1.45]
    x = lane_xs[lane_idx]
    if team == TEAM_BLUE:
        z = -0.65 if lane_idx == 1 else -0.25
        rot = quat_from_yaw_pitch(0.0, 0.0)
    else:
        z = 3.55 if lane_idx == 1 else 3.15
        rot = quat_from_yaw_pitch(math.pi, 0.0)
    return [x, 1.62, z], rot


class ArenaRoom:
    def __init__(self, code: str, rules: Optional[RoomRules] = None) -> None:
        self.code = code
        self.rules = rules or RoomRules()
        self.state = STATE_WAITING
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1

        self.players: Dict[str, PlayerState] = {}
        self.orbs: List[EnergyOrb] = []
        self.impacts: List[ImpactEffect] = []
        self.events: Deque[Dict[str, Any]] = collections.deque(maxlen=12)

        self._next_orb_id = 1
        self._next_effect_id = 1
        self._bot_counter = 1
        self._seen_fire: Deque[Tuple[str, int]] = collections.deque(maxlen=512)
        self._seen_fire_set: set[Tuple[str, int]] = set()
        self._seen_hit: Deque[Tuple[str, str, int]] = collections.deque(maxlen=512)
        self._seen_hit_set: set[Tuple[str, str, int]] = set()
        self.kicked_until: Dict[str, float] = {}
        self.created_at = time.monotonic()

    def push_event(self, text: str, kind: str = "info") -> None:
        self.events.append({
            "t": round(time.time(), 2),
            "kind": kind,
            "text": text,
        })

    def team_counts(self) -> Tuple[int, int]:
        blue = sum(1 for p in self.players.values() if p.team == TEAM_BLUE)
        red = sum(1 for p in self.players.values() if p.team == TEAM_RED)
        return blue, red

    def find_free_slot(self, team: int) -> Optional[int]:
        used = {p.slot for p in self.players.values()}
        candidates = (0, 1, 2) if team == TEAM_BLUE else (3, 4, 5)
        for s in candidates:
            if s not in used:
                return s
        return None

    def pick_team_and_slot(self, requested_team: Optional[int]) -> Optional[Tuple[int, int]]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED):
            slot = self.find_free_slot(requested_team)
            if slot is not None:
                return requested_team, slot
            # Requested team is full -> fall back to the other team
            other = 1 - requested_team
            slot = self.find_free_slot(other)
            return (other, slot) if slot is not None else None
        blue, red = self.team_counts()
        pref = TEAM_BLUE if blue <= red else TEAM_RED
        slot = self.find_free_slot(pref)
        if slot is not None:
            return pref, slot
        other = 1 - pref
        slot = self.find_free_slot(other)
        return (other, slot) if slot is not None else None

    def add_or_update_player(
        self,
        client_id: str,
        name: str,
        device: str,
        requested_team: Optional[int],
        addr: Optional[Tuple[str, int]],
        now: float,
        is_bot: bool = False,
    ) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        if not cid:
            return None
        dev = "PC" if str(device or "").upper() == "PC" else "PICO"
        clean_name = (str(name or "").strip() or f"{dev}-{cid[:4]}")[:24]

        existing = self.players.get(cid)
        if existing is not None:
            existing.name = clean_name
            existing.device = dev
            if addr is not None:
                existing.addr = addr
            existing.last_seen = now
            existing.last_pose_seq = -1
            existing.last_pose_at = 0.0
            if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED) and requested_team != existing.team:
                new_slot = self.find_free_slot(requested_team)
                if new_slot is not None:
                    existing.team = requested_team
                    existing.slot = new_slot
            return existing

        picked = self.pick_team_and_slot(requested_team)
        if picked is None:
            return None
        team, slot = picked
        head_pos, head_rot = default_spawn_pose(team, slot)
        player = PlayerState(
            client_id=cid,
            name=clean_name,
            device=dev,
            team=team,
            slot=slot,
            addr=addr,
            is_bot=is_bot,
            petals=self.rules.max_petals,
            ko=0,
            alive=True,
            head_pos=head_pos,
            head_rot=head_rot,
            last_seen=now,
            bot_home_x=head_pos[0],
            bot_home_z=head_pos[2],
            bot_next_fire=now + random.uniform(0.6, 1.8),
        )
        self.players[cid] = player
        team_label = "BLUE" if team == TEAM_BLUE else "RED"
        self.push_event(f"{clean_name} ({dev}) joined {team_label} [Slot {slot}]", "join")
        return player

    def remove_player(self, client_id: str) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        player = self.players.pop(cid, None)
        if player is not None:
            self.push_event(f"{player.name} left room {self.code}", "leave")
        return player

    def switch_team(self, client_id: str, target_team: Optional[int] = None) -> bool:
        cid = normalize_client_id(client_id)
        player = self.players.get(cid)
        if player is None:
            return False
        want = (1 - player.team) if (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)) else int(target_team)
        if want == player.team:
            return True
        new_slot = self.find_free_slot(want)
        if new_slot is None:
            return False
        player.team = want
        player.slot = new_slot
        if player.is_bot or self.state == STATE_WAITING:
            pos, rot = default_spawn_pose(want, new_slot)
            player.head_pos = pos
            player.head_rot = rot
            player.bot_home_x = pos[0]
            player.bot_home_z = pos[2]
        team_label = "BLUE" if want == TEAM_BLUE else "RED"
        self.push_event(f"{player.name} switched to {team_label} [Slot {new_slot}]", "info")
        return True

    def find_player_by_addr(self, addr: Tuple[str, int]) -> Optional[PlayerState]:
        for p in self.players.values():
            if not p.is_bot and p.addr == addr:
                return p
        return None

    def find_player_by_slot(self, slot: int) -> Optional[PlayerState]:
        for p in self.players.values():
            if p.slot == slot:
                return p
        return None

    def clear_client_seq_history(self, client_id: str) -> None:
        cid = normalize_client_id(client_id)
        if not cid:
            return
        player = self.players.get(cid)
        if player is not None:
            player.last_pose_seq = -1
            player.last_pose_at = 0.0
        if self._seen_fire:
            kept_fire = [item for item in self._seen_fire if item[0] != cid]
            self._seen_fire.clear()
            self._seen_fire.extend(kept_fire)
            self._seen_fire_set = set(kept_fire)
        if self._seen_hit:
            kept_hit = [item for item in self._seen_hit if item[0] != cid and item[1] != cid]
            self._seen_hit.clear()
            self._seen_hit.extend(kept_hit)
            self._seen_hit_set = set(kept_hit)

    def mark_fire_seen(self, sender_id: str, seq: int) -> bool:
        key = (sender_id, seq)
        if key in self._seen_fire_set:
            return False
        if len(self._seen_fire) == self._seen_fire.maxlen:
            old = self._seen_fire.popleft()
            self._seen_fire_set.discard(old)
        self._seen_fire.append(key)
        self._seen_fire_set.add(key)
        return True

    def mark_hit_seen(self, attacker_key: str, victim_id: str, seq: int) -> bool:
        key = (attacker_key, victim_id, seq)
        if key in self._seen_hit_set:
            return False
        if len(self._seen_hit) == self._seen_hit.maxlen:
            old = self._seen_hit.popleft()
            self._seen_hit_set.discard(old)
        self._seen_hit.append(key)
        self._seen_hit_set.add(key)
        return True

    def spawn_orb(
        self,
        owner: PlayerState,
        origin: List[float],
        direction: List[float],
        charged: bool,
        team: int,
        from_bot: bool = False,
    ) -> EnergyOrb:
        dx, dy, dz = direction
        mag = math.sqrt(dx * dx + dy * dy + dz * dz)
        if mag < 1e-5:
            norm_dir = [0.0, 0.0, 1.0 if team == TEAM_BLUE else -1.0]
        else:
            norm_dir = [dx / mag, dy / mag, dz / mag]
        speed = self.rules.orb_speed * (1.15 if charged else 0.75)
        orb = EnergyOrb(
            orb_id=self._next_orb_id,
            owner_id=owner.client_id,
            owner_slot=owner.slot,
            team=team,
            charged=charged,
            pos=list(origin),
            direction=norm_dir,
            speed=speed,
            from_bot=from_bot,
        )
        orb.trail.append(list(origin))
        self._next_orb_id += 1
        self.orbs.append(orb)
        if len(self.orbs) > 64:
            self.orbs = self.orbs[-64:]
        return orb

    def add_impact(self, pos: List[float], kind: str, team: int, ttl: float = 0.55) -> None:
        eff = ImpactEffect(
            effect_id=self._next_effect_id,
            pos=list(pos),
            kind=kind,
            team=team,
            age=0.0,
            ttl=ttl,
        )
        self._next_effect_id += 1
        self.impacts.append(eff)
        if len(self.impacts) > 32:
            self.impacts = self.impacts[-32:]

    def start_match(self, countdown: float = DEFAULT_COUNTDOWN_SEC) -> None:
        now = time.monotonic()
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.time_left = float(self.rules.duration)
        self.countdown = max(0.0, float(countdown))
        self.orbs.clear()
        self.impacts.clear()
        self._seen_fire.clear()
        self._seen_fire_set.clear()
        self._seen_hit.clear()
        self._seen_hit_set.clear()
        for p in self.players.values():
            p.petals = self.rules.max_petals
            p.ko = 0
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            p.last_seen = now
        self.state = STATE_COUNTDOWN if self.countdown > 0.0 else STATE_PLAYING
        self.push_event(
            f"Match starting ({self.rules.duration}s, {self.rules.max_petals} petals, first to {self.rules.win_ko} K.O.)",
            "match",
        )

    def reset_match(self) -> None:
        now = time.monotonic()
        self.state = STATE_WAITING
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.orbs.clear()
        self.impacts.clear()
        for p in self.players.values():
            p.petals = self.rules.max_petals
            p.ko = 0
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            p.last_seen = now
        self.push_event("Room reset to WAITING", "match")

    def apply_rules(self, new_rules: RoomRules) -> None:
        self.rules = new_rules
        if self.state == STATE_WAITING:
            self.time_left = float(self.rules.duration)
            for p in self.players.values():
                p.petals = self.rules.max_petals
        else:
            for p in self.players.values():
                p.petals = min(p.petals, self.rules.max_petals)
        self.push_event(
            f"Rules updated: {new_rules.max_petals}P / {new_rules.shield_hp}SH / {new_rules.duration}s / {new_rules.orb_speed}m/s / {new_rules.win_ko}KO",
            "info",
        )

    def apply_authoritative_hit(
        self,
        attacker: Optional[PlayerState],
        victim: PlayerState,
        damage: int,
        now: float,
    ) -> bool:
        """Apply damage to victim; returns True if hit took effect."""
        if self.state != STATE_PLAYING:
            return False
        if not victim.alive:
            return False
        if now < victim.invuln_until:
            return False

        dmg = int(clamp(damage, 1, 8))
        victim.petals = max(0, victim.petals - dmg)
        victim.hit_flash_until = now + 0.35

        hit_pos = [victim.head_pos[0], max(0.7, victim.head_pos[1] - 0.32), victim.head_pos[2]]
        attacker_team = attacker.team if attacker is not None else (1 - victim.team)

        if victim.petals <= 0:
            victim.alive = False
            victim.respawn_at = now + RESPAWN_DELAY_SEC
            if attacker is not None:
                attacker.ko += 1
            if attacker_team == TEAM_BLUE:
                self.blue_score += 1
            else:
                self.red_score += 1
            self.add_impact(hit_pos, "ko", attacker_team, ttl=0.85)
            atk_name = attacker.name if attacker else ("BLUE" if attacker_team == TEAM_BLUE else "RED")
            side_tag = "BLUE" if attacker_team == TEAM_BLUE else "RED"
            self.push_event(f"{atk_name} K.O. {victim.name}! (+1 {side_tag})", "ko")

            if self.blue_score >= self.rules.win_ko or self.red_score >= self.rules.win_ko:
                self.finish_match()
        else:
            self.add_impact(hit_pos, "hit", attacker_team, ttl=0.45)

        return True

    def finish_match(self) -> None:
        self.state = STATE_SUMMARY
        if self.blue_score > self.red_score:
            self.winner = TEAM_BLUE
            self.push_event(f"MATCH OVER — BLUE WINS {self.blue_score}:{self.red_score}!", "match")
        elif self.red_score > self.blue_score:
            self.winner = TEAM_RED
            self.push_event(f"MATCH OVER — RED WINS {self.red_score}:{self.blue_score}!", "match")
        else:
            self.winner = -1
            self.push_event(f"MATCH OVER — DRAW {self.blue_score}:{self.red_score}!", "match")

    def spawn_demo_bot(self, now: float, team: Optional[int] = None) -> Optional[PlayerState]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        blue, red = self.team_counts()
        chosen_team = team if team in (TEAM_BLUE, TEAM_RED) else (TEAM_BLUE if blue <= red else TEAM_RED)
        if self.find_free_slot(chosen_team) is None:
            chosen_team = 1 - chosen_team
            if self.find_free_slot(chosen_team) is None:
                return None

        idx = self._bot_counter
        self._bot_counter += 1
        cid = f"bot{self.code[-2:]}{idx:03d}"[:8]
        while cid in self.players:
            idx += 1
            cid = f"b{random.randint(1000000, 9999999)}"[:8]
        device = "PICO" if chosen_team == TEAM_BLUE else "PC"
        side_name = "BLUE" if chosen_team == TEAM_BLUE else "RED"
        name = f"DEMO-{side_name}-{idx}"
        return self.add_or_update_player(cid, name, device, chosen_team, None, now, is_bot=True)

    def clear_demo_bots(self) -> int:
        bot_ids = [cid for cid, p in self.players.items() if p.is_bot]
        for cid in bot_ids:
            self.players.pop(cid, None)
        if bot_ids:
            self.push_event(f"Cleared {len(bot_ids)} demo bot(s)", "info")
        return len(bot_ids)

    def to_protocol_room_state(self) -> Dict[str, Any]:
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        return {
            "code": self.code,
            "state": self.state,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "players": [p.to_protocol_dict() for p in ordered],
        }

    def to_room_list_entry(self) -> Dict[str, Any]:
        return {
            "code": self.code,
            "count": len(self.players),
            "max": MAX_PLAYERS_PER_ROOM,
            "state": self.state,
            "maxPetals": self.rules.max_petals,
            "duration": self.rules.duration,
        }

    def to_spectator_state(
        self,
        now: float,
        fpv_meta_fn: Optional[Callable[[str, float], Tuple[bool, float]]] = None,
    ) -> Dict[str, Any]:
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        players_out = []
        for p in ordered:
            has_fpv, fpv_ms = fpv_meta_fn(p.client_id, now) if fpv_meta_fn is not None else (False, 0.0)
            players_out.append(
                p.to_spectator_dict(now, self.rules.max_petals, has_fpv=has_fpv, fpv_updated_ms=fpv_ms)
            )
        return {
            "code": self.code,
            "state": self.state,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "serverTime": round(time.time(), 3),
            "players": players_out,
            "orbs": [o.to_dict() for o in self.orbs],
            "impacts": [e.to_dict() for e in self.impacts],
            "events": list(self.events),
        }

    def to_beacon_csv_item(self) -> str:
        return f"{self.code}:{len(self.players)}:{MAX_PLAYERS_PER_ROOM}:{self.rules.max_petals}:{self.rules.duration}:{self.state}"


# ---------------------------------------------------------------------------
# Core Arena Server (UDP + Discovery + Simulation + HTTP/SSE)
# ---------------------------------------------------------------------------

class ArenaServer:
    def __init__(
        self,
        host: str = "0.0.0.0",
        http_port: int = DEFAULT_HTTP_PORT,
        udp_port: int = DEFAULT_UDP_PORT,
        discovery_port: int = DEFAULT_DISCOVERY_PORT,
        default_room: Optional[str] = "4829",
        dashboard_path: Optional[Path] = None,
        quiet: bool = False,
        allow_port_fallback: bool = True,
    ) -> None:
        self.host = host
        self.http_port = http_port
        self.udp_port = udp_port
        self.discovery_port = discovery_port
        self.quiet = quiet
        self.allow_port_fallback = allow_port_fallback
        self.dashboard_path = dashboard_path or (Path(__file__).resolve().parent / "dashboard.html")

        self.lock = threading.RLock()
        self.rooms: Dict[str, ArenaRoom] = {}
        self.client_room: Dict[str, str] = {}   # normalized clientId -> room code
        self.addr_room: Dict[Tuple[str, int], Tuple[str, str]] = {}  # addr -> (room_code, client_id)
        self.devices: Dict[str, DeviceInfo] = {}  # normalized clientId -> DeviceInfo

        self._fpv_lock = threading.Lock()
        self._fpv_created_cond = threading.Condition(self._fpv_lock)
        self._fpv_slots: Dict[str, FpvSlot] = {}

        self.started_at = time.monotonic()
        self.lan_ips, self.broadcast_addrs = discover_lan_interfaces()

        self._stop_event = threading.Event()
        self._udp_sock: Optional[socket.socket] = None
        self._http_server: Optional[ThreadingHTTPServer] = None
        self._threads: List[threading.Thread] = []

        if default_room:
            self.create_room(code=default_room)

    def log(self, msg: str) -> None:
        if not self.quiet:
            ts = time.strftime("%H:%M:%S")
            print(f"[{ts}] [HADO-SRV] {msg}", flush=True)

    # ---- FPV & LAN Device Helpers ----

    def _store_fpv_frame(self, cid: str, raw: bytes) -> int:
        now = time.monotonic()
        with self._fpv_lock:
            slot = self._fpv_slots.get(cid)
            if slot is None or slot.retired:
                slot = FpvSlot(
                    cond=threading.Condition(),
                    frame=raw,
                    seq=1,
                    updated_at=now,
                    retired=False,
                )
                self._fpv_slots[cid] = slot
                seq = slot.seq
            else:
                with slot.cond:
                    slot.frame = raw
                    slot.seq += 1
                    slot.updated_at = now
                    seq = slot.seq
                    slot.cond.notify_all()
            self._fpv_created_cond.notify_all()
            return seq

    def _matching_fpv_slots_unlocked(self, cid: str) -> List[FpvSlot]:
        norm_cid = normalize_client_id(cid)
        slots: List[FpvSlot] = []
        seen: Set[int] = set()
        for key in (cid, norm_cid):
            if key:
                s = self._fpv_slots.get(key)
                if s is not None and id(s) not in seen:
                    slots.append(s)
                    seen.add(id(s))
        for slot_cid, s in self._fpv_slots.items():
            if id(s) not in seen and normalize_client_id(slot_cid) == cid:
                slots.append(s)
                seen.add(id(s))
        return slots

    def _matching_fpv_slots(self, cid: str) -> List[FpvSlot]:
        with self._fpv_lock:
            return self._matching_fpv_slots_unlocked(cid)

    def _get_fpv_slot_unlocked(self, cid: str, now: float) -> Optional[FpvSlot]:
        best_slot: Optional[FpvSlot] = None
        best_updated_at = -1.0
        for slot in self._matching_fpv_slots_unlocked(cid):
            with slot.cond:
                if (
                    not slot.retired
                    and slot.frame is not None
                    and (now - slot.updated_at) <= FPV_TTL_SEC
                    and slot.updated_at >= best_updated_at
                ):
                    best_slot = slot
                    best_updated_at = slot.updated_at
        return best_slot

    def _get_fpv_slot(self, cid: str) -> Optional[FpvSlot]:
        now = time.monotonic()
        with self._fpv_lock:
            return self._get_fpv_slot_unlocked(cid, now)

    def _get_fpv_meta(self, cid: str, now: float) -> Tuple[bool, float]:
        best_updated_at: Optional[float] = None
        with self._fpv_lock:
            slots = self._matching_fpv_slots_unlocked(cid)
            for slot in slots:
                with slot.cond:
                    if slot.retired or slot.frame is None or (now - slot.updated_at) > FPV_TTL_SEC:
                        continue
                    if best_updated_at is None or slot.updated_at > best_updated_at:
                        best_updated_at = slot.updated_at
        if best_updated_at is None:
            return False, 0.0
        updated_ms = round(max(0.0, (now - best_updated_at) * 1000.0), 1)
        return True, updated_ms

    def _sync_device_room_code(self, cid: str, room_code: str) -> None:
        dev = self.devices.get(cid)
        if dev is not None:
            dev.room_code = room_code

    def prune_devices(self, now: float) -> None:
        with self.lock:
            stale = [
                cid for cid, d in self.devices.items()
                if (now - d.last_seen) > DEVICE_TIMEOUT_SEC
            ]
            for cid in stale:
                self.devices.pop(cid, None)
        with self._fpv_lock:
            expired_fpv: List[str] = []
            for fcid, slot in self._fpv_slots.items():
                with slot.cond:
                    if slot.frame is None or (now - slot.updated_at) > FPV_TTL_SEC:
                        slot.retired = True
                        slot.cond.notify_all()
                        expired_fpv.append(fcid)
            for fcid in expired_fpv:
                self._fpv_slots.pop(fcid, None)

    def get_devices_snapshot(self, now: float) -> List[Dict[str, Any]]:
        with self.lock:
            self.prune_devices(now)
            ordered = sorted(
                self.devices.values(),
                key=lambda d: (0 if d.role == "player" else 1, d.client_id),
            )
            out: List[Dict[str, Any]] = []
            for d in ordered:
                has_fpv, fpv_ms = self._get_fpv_meta(d.client_id, now)
                out.append(d.to_dict(now, has_fpv=has_fpv, fpv_updated_ms=fpv_ms))
            return out

    def _rebind_player_addr(
        self,
        room: ArenaRoom,
        player: PlayerState,
        addr: Optional[Tuple[str, int]],
    ) -> None:
        if addr is None:
            return
        if player.addr is not None and player.addr != addr:
            if self.addr_room.get(player.addr) == (room.code, player.client_id):
                self.addr_room.pop(player.addr, None)
        prev_owner = self.addr_room.get(addr)
        if prev_owner and prev_owner != (room.code, player.client_id):
            old_rc, old_cid = prev_owner
            old_room = self.rooms.get(old_rc)
            if old_room and old_cid in old_room.players and old_room.players[old_cid].addr == addr:
                old_room.players[old_cid].addr = None
        player.addr = addr
        self.addr_room[addr] = (room.code, player.client_id)

    def _clear_player_addr(self, room_code: str, player: Optional[PlayerState]) -> None:
        if player is not None and player.addr is not None:
            if self.addr_room.get(player.addr) == (room_code, player.client_id):
                self.addr_room.pop(player.addr, None)

    # ---- Room Management ----

    def _generate_room_code(self) -> str:
        for _ in range(200):
            code = f"{random.randint(1000, 9999)}"
            if code not in self.rooms:
                return code
        for n in range(1000, 10000):
            code = f"{n}"
            if code not in self.rooms:
                return code
        raise RuntimeError("No available 4-digit room codes")

    def create_room(
        self,
        code: Optional[str] = None,
        rules_dict: Optional[Dict[str, Any]] = None,
    ) -> ArenaRoom:
        with self.lock:
            if code is not None and str(code).strip():
                clean = normalize_room_code(code)
                if not clean:
                    clean = self._generate_room_code()
                if clean in self.rooms:
                    raise ValueError(f"Room {clean} already exists")
                room_code = clean
            else:
                room_code = self._generate_room_code()

            rules = RoomRules.from_dict(rules_dict)
            room = ArenaRoom(room_code, rules)
            room.push_event(f"Room {room_code} created", "info")
            self.rooms[room_code] = room
            self.log(f"Created room {room_code} (rules={rules.to_dict()})")
            return room

    def delete_room(self, code: str) -> bool:
        clean = normalize_room_code(code)
        if not clean:
            return False
        with self.lock:
            room = self.rooms.pop(clean, None)
            if room is None:
                return False
            for cid, p in list(room.players.items()):
                self.client_room.pop(cid, None)
                self._clear_player_addr(clean, p)
                self._sync_device_room_code(cid, "")
            self.log(f"Deleted room {clean}")
            return True

    def get_room(self, code: Optional[str] = None) -> Optional[ArenaRoom]:
        with self.lock:
            if code is not None and str(code).strip():
                clean = normalize_room_code(code)
                if not clean:
                    return None
                return self.rooms.get(clean)
            if self.rooms:
                return next(iter(self.rooms.values()))
            return None

    def build_discovery_beacon(self) -> bytes:
        with self.lock:
            csv = ";".join(r.to_beacon_csv_item() for r in self.rooms.values())
        text = f"PICO_SRV_V2|{self.udp_port}|{self.http_port}|{csv}"
        return text.encode("utf-8")

    # ---- UDP Send Helpers ----

    def _send_udp(self, data: bytes, addr: Tuple[str, int]) -> None:
        sock = self._udp_sock
        if sock is None:
            return
        try:
            sock.sendto(data, addr)
        except OSError:
            pass

    def broadcast_room_state(self, room: ArenaRoom, extra_addr: Optional[Tuple[str, int]] = None) -> None:
        payload = bytes([MSG_ROOM_STATE]) + json.dumps(
            room.to_protocol_room_state(), separators=(",", ":"), ensure_ascii=False
        ).encode("utf-8")
        sent_addrs: set[Tuple[str, int]] = set()
        for p in room.players.values():
            if not p.is_bot and p.addr is not None:
                self._send_udp(payload, p.addr)
                sent_addrs.add(p.addr)
        if extra_addr is not None and extra_addr not in sent_addrs:
            self._send_udp(payload, extra_addr)

    def send_room_list(self, addr: Tuple[str, int]) -> None:
        with self.lock:
            rooms_payload = [r.to_room_list_entry() for r in self.rooms.values()]
        payload = bytes([MSG_ROOM_LIST]) + json.dumps(
            {"rooms": rooms_payload}, separators=(",", ":"), ensure_ascii=False
        ).encode("utf-8")
        self._send_udp(payload, addr)

    def send_kicked(
        self,
        room_code: str,
        client_id: str,
        addr: Tuple[str, int],
        reason: str = "kicked",
        repeat: int = 1,
    ) -> None:
        payload = bytes([MSG_KICKED]) + json.dumps(
            {"code": room_code, "id": client_id, "reason": reason},
            separators=(",", ":"),
            ensure_ascii=False,
        ).encode("utf-8")
        for _ in range(max(1, repeat)):
            self._send_udp(payload, addr)

    def _relay_to_others(self, room: ArenaRoom, sender_id: str, packet: bytes) -> None:
        for cid, p in room.players.items():
            if cid == sender_id or p.is_bot or p.addr is None:
                continue
            self._send_udp(packet, p.addr)

    def _broadcast_binary(self, room: ArenaRoom, packet: bytes) -> None:
        for p in room.players.values():
            if not p.is_bot and p.addr is not None:
                self._send_udp(packet, p.addr)

    # ---- Incoming UDP Packet Handling ----

    def handle_udp_packet(self, data: bytes, addr: Tuple[str, int]) -> None:
        if not data:
            return
        msg_type = data[0]
        now = time.monotonic()

        if msg_type == MSG_POSE:
            self._handle_pose(data, addr, now)
        elif msg_type == MSG_FIRE:
            self._handle_fire(data, addr, now)
        elif msg_type == MSG_HIT:
            self._handle_hit(data, addr, now)
        elif msg_type in (MSG_JOIN_ROOM, MSG_LEAVE_ROOM, MSG_SWITCH_TEAM, MSG_LIST_ROOMS, MSG_CLIENT_ANNOUNCE):
            try:
                body = json.loads(data[1:].decode("utf-8")) if len(data) > 1 else {}
                if not isinstance(body, dict):
                    return
            except (UnicodeDecodeError, json.JSONDecodeError):
                return
            if msg_type == MSG_JOIN_ROOM:
                self._handle_join_room(body, addr, now)
            elif msg_type == MSG_LEAVE_ROOM:
                self._handle_leave_room(body, addr)
            elif msg_type == MSG_SWITCH_TEAM:
                self._handle_switch_team(body, addr, now)
            elif msg_type == MSG_LIST_ROOMS:
                self.send_room_list(addr)
            elif msg_type == MSG_CLIENT_ANNOUNCE:
                self._handle_client_announce(body, addr, now)

    def _handle_client_announce(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        cid = normalize_client_id(body.get("id"))
        if not cid:
            return
        raw_dev = str(body.get("device") or "PICO").strip()
        device = raw_dev[:24] if raw_dev else "PICO"
        raw_name = str(body.get("name") or "").strip()
        name = raw_name[:24] if raw_name else f"{device}-{cid[:4]}"
        app_state = (str(body.get("appState") or "Title").strip()[:24]) or "Title"
        room_code_in = str(body.get("roomCode") or "").strip()[:12]
        mode = str(body.get("mode") or "").strip()[:24]
        role = "director" if str(body.get("role") or "").strip().lower() == "director" else "player"
        petals = _safe_int(body.get("petals"), 4, 0, 99)
        max_petals = _safe_int(body.get("maxPetals"), 4, 1, 99)
        shield_hp = _safe_int(body.get("shieldHp"), 3, 0, 99)
        max_shield_hp = _safe_int(body.get("maxShieldHp"), 3, 0, 99)
        anchor_located = bool(body.get("anchorLocated", False))
        fps = round(_safe_float(body.get("fps"), 0.0, 0.0, 1000.0), 1)

        with self.lock:
            active_rc = self.client_room.get(cid)
            effective_rc = room_code_in
            if active_rc:
                room = self.rooms.get(active_rc)
                if room is not None and cid in room.players:
                    room.players[cid].last_seen = now
                    effective_rc = active_rc
            self.devices[cid] = DeviceInfo(
                client_id=cid,
                ip=addr[0],
                name=name,
                device=device,
                app_state=app_state,
                room_code=effective_rc,
                petals=petals,
                max_petals=max_petals,
                shield_hp=shield_hp,
                max_shield_hp=max_shield_hp,
                anchor_located=anchor_located,
                fps=fps,
                mode=mode,
                role=role,
                last_seen=now,
            )

    def _handle_join_room(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        cid = normalize_client_id(body.get("id"))
        if not cid:
            cid = f"p{random.randint(1000000, 9999999)}"
        name = str(body.get("name") or f"Player-{cid[:4]}")
        device = str(body.get("device") or "PICO")
        req_code = normalize_room_code(body.get("code"))
        raw_team = body.get("team", None)
        req_team = raw_team if (not isinstance(raw_team, bool) and raw_team in (TEAM_BLUE, TEAM_RED)) else None

        with self.lock:
            prev_code = self.client_room.get(cid)
            room: Optional[ArenaRoom] = None
            if req_code:
                room = self.rooms.get(req_code)
                if room is None:
                    room = self.create_room(code=req_code)
            else:
                # Join first room with capacity or create one
                for r in self.rooms.values():
                    if len(r.players) < MAX_PLAYERS_PER_ROOM:
                        room = r
                        break
                if room is None:
                    room = self.create_room()

            kicked_exp = room.kicked_until.get(cid, 0.0)
            if now < kicked_exp:
                if not bool(body.get("manual", False)):
                    self.send_kicked(room.code, cid, addr, reason="kicked", repeat=1)
                    return
                room.kicked_until.pop(cid, None)
            elif kicked_exp > 0.0:
                room.kicked_until.pop(cid, None)

            if cid not in room.players and len(room.players) >= MAX_PLAYERS_PER_ROOM:
                self.broadcast_room_state(room, extra_addr=addr)
                return

            # Remove from previous room only after target room is validated/available
            if prev_code and prev_code != room.code:
                prev_room = self.rooms.get(prev_code)
                if prev_room is not None:
                    prev_p = prev_room.remove_player(cid)
                    self._clear_player_addr(prev_code, prev_p)
                    self.broadcast_room_state(prev_room)
                self.client_room.pop(cid, None)
                self._sync_device_room_code(cid, "")

            player = room.add_or_update_player(cid, name, device, req_team, None, now, is_bot=False)
            if player is not None:
                room.clear_client_seq_history(cid)
                self._rebind_player_addr(room, player, addr)
                self.client_room[cid] = room.code
                self._sync_device_room_code(cid, room.code)
                self.log(
                    f"JOIN room={room.code} id={cid} name={player.name} "
                    f"dev={player.device} team={player.team} slot={player.slot} addr={addr}"
                )
            self.broadcast_room_state(room, extra_addr=addr)

    def _handle_leave_room(self, body: Dict[str, Any], addr: Tuple[str, int]) -> None:
        cid = normalize_client_id(body.get("id"))
        with self.lock:
            room_code = self.client_room.get(cid) if cid else None
            if not room_code and addr in self.addr_room:
                room_code, cid = self.addr_room[addr]
            if not room_code or not cid:
                return
            room = self.rooms.get(room_code)
            self.client_room.pop(cid, None)
            if self.addr_room.get(addr) == (room_code, cid):
                self.addr_room.pop(addr, None)
            self._sync_device_room_code(cid, "")
            if room is not None:
                removed = room.remove_player(cid)
                self._clear_player_addr(room_code, removed)
                self.log(f"LEAVE room={room.code} id={cid}")
                self.broadcast_room_state(room)

    def _handle_switch_team(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        cid = normalize_client_id(body.get("id"))
        raw_team = body.get("team", None)
        target_team = raw_team if (not isinstance(raw_team, bool) and raw_team in (TEAM_BLUE, TEAM_RED)) else None
        with self.lock:
            room_code = self.client_room.get(cid) if cid else None
            if not room_code and addr in self.addr_room:
                room_code, cid = self.addr_room[addr]
            if not room_code or not cid:
                return
            room = self.rooms.get(room_code)
            if room is None:
                return
            p = room.players.get(cid)
            if p is not None:
                p.last_seen = now
                self._rebind_player_addr(room, p, addr)
            if room.switch_team(cid, target_team):
                self.log(f"SWITCH_TEAM room={room.code} id={cid} -> team={room.players[cid].team} slot={room.players[cid].slot}")
                self.broadcast_room_state(room)

    def _resolve_sender(self, raw_id: bytes, addr: Tuple[str, int]) -> Tuple[Optional[ArenaRoom], Optional[PlayerState]]:
        cid = normalize_client_id(raw_id)
        room_code = self.client_room.get(cid) if cid else None
        if room_code and room_code in self.rooms:
            room = self.rooms[room_code]
            player = room.players.get(cid)
            if player is not None:
                return room, player
        mapped = self.addr_room.get(addr)
        if mapped:
            rc, mapped_cid = mapped
            room = self.rooms.get(rc)
            if room is not None and mapped_cid in room.players:
                return room, room.players[mapped_cid]
        return None, None

    def _handle_pose(self, data: bytes, addr: Tuple[str, int], now: float) -> None:
        if len(data) < POSE_STRUCT.size:
            return
        (
            _msg_type,
            _in_slot,
            raw_id,
            seq,
            hx, hy, hz,
            hrx, hry, hrz, hrw,
            shield_active,
            sx, sy, sz,
            srx, sry, srz, srw,
            _petals_in,
            _ko_in,
        ) = POSE_STRUCT.unpack_from(data, 0)

        with self.lock:
            room, player = self._resolve_sender(raw_id, addr)
            if room is None or player is None:
                return

            player.last_seen = now
            self._rebind_player_addr(room, player, addr)

            # Drop stale out-of-order pose packets
            if player.last_pose_seq >= 0 and seq <= player.last_pose_seq and (player.last_pose_seq - seq) < 10000:
                return
            player.last_pose_seq = seq
            if player.last_pose_at > 0.0:
                gap_ms = clamp((now - player.last_pose_at) * 1000.0, 0.0, 9999.0)
                player.last_pose_gap_ms = gap_ms if player.last_pose_gap_ms <= 0.0 else (player.last_pose_gap_ms * 0.7 + gap_ms * 0.3)
            player.last_pose_at = now

            hpos = sanitize_vec3((hx, hy, hz), tuple(player.head_pos))
            hrot = sanitize_quat((hrx, hry, hrz, hrw))
            spos = sanitize_vec3((sx, sy, sz), tuple(player.shield_pos))
            srot = sanitize_quat((srx, sry, srz, srw))
            s_on = 1 if shield_active else 0

            player.head_pos = hpos
            player.head_rot = hrot
            player.shield_active = bool(s_on)
            player.shield_pos = spos
            player.shield_rot = srot

            # Repack with authoritative slot, canonical 8-byte clientId, petals, and KO count
            relay_pkt = POSE_STRUCT.pack(
                MSG_POSE,
                player.slot,
                encode_client_id_8(player.client_id),
                seq,
                hpos[0], hpos[1], hpos[2],
                hrot[0], hrot[1], hrot[2], hrot[3],
                s_on,
                spos[0], spos[1], spos[2],
                srot[0], srot[1], srot[2], srot[3],
                int(clamp(player.petals, 0, 255)),
                int(player.ko),
            )
            self._relay_to_others(room, player.client_id, relay_pkt)

    def _handle_fire(self, data: bytes, addr: Tuple[str, int], now: float) -> None:
        if len(data) < FIRE_STRUCT.size:
            return
        (
            _msg_type,
            _in_slot,
            raw_id,
            seq,
            ox, oy, oz,
            dx, dy, dz,
            charged,
            _in_team,
        ) = FIRE_STRUCT.unpack_from(data, 0)

        with self.lock:
            room, player = self._resolve_sender(raw_id, addr)
            if room is None or player is None:
                return
            player.last_seen = now
            self._rebind_player_addr(room, player, addr)
            if not room.mark_fire_seen(player.client_id, seq):
                return  # Duplicate UDP fire packet ignored

            origin = sanitize_vec3((ox, oy, oz), tuple(player.head_pos))
            direction = sanitize_vec3((dx, dy, dz), (0.0, 0.0, 1.0 if player.team == TEAM_BLUE else -1.0))
            is_charged = 1 if charged else 0

            room.spawn_orb(player, origin, direction, bool(is_charged), player.team, from_bot=False)

            relay_pkt = FIRE_STRUCT.pack(
                MSG_FIRE,
                player.slot,
                encode_client_id_8(player.client_id),
                seq,
                origin[0], origin[1], origin[2],
                direction[0], direction[1], direction[2],
                is_charged,
                player.team,
            )
            self._relay_to_others(room, player.client_id, relay_pkt)

    def _handle_hit(self, data: bytes, addr: Tuple[str, int], now: float) -> None:
        if len(data) < HIT_STRUCT.size:
            return
        (
            _msg_type,
            in_attacker_slot,
            raw_victim_id,
            seq,
            damage,
        ) = HIT_STRUCT.unpack_from(data, 0)

        victim_id = normalize_client_id(raw_victim_id)
        if not victim_id:
            return

        has_reporter = len(data) >= 26
        reporter_id = normalize_client_id(data[18:26]) if has_reporter else ""

        with self.lock:
            room: Optional[ArenaRoom] = None
            sender: Optional[PlayerState] = None

            if has_reporter and reporter_id:
                r_rc = self.client_room.get(reporter_id)
                if r_rc and r_rc in self.rooms:
                    r_room = self.rooms[r_rc]
                    reporter = r_room.players.get(reporter_id)
                    if reporter is not None and not reporter.is_bot:
                        room = r_room
                        sender = reporter
                        reporter.last_seen = now
                        self._rebind_player_addr(room, reporter, addr)

            if room is None:
                mapped = self.addr_room.get(addr)
                if mapped:
                    rc, sender_id = mapped
                    room = self.rooms.get(rc)
                    if room is not None:
                        sender = room.players.get(sender_id)
            if room is None:
                v_rc = self.client_room.get(victim_id)
                if v_rc:
                    room = self.rooms.get(v_rc)
            if room is None:
                return

            if sender is not None:
                sender.last_seen = now

            victim = room.players.get(victim_id)
            if victim is None:
                return

            if (
                not has_reporter
                and sender is None
                and not victim.is_bot
                and 0 <= in_attacker_slot < MAX_PLAYERS_PER_ROOM
                and in_attacker_slot != victim.slot
                and (victim.addr is None or addr[0] == victim.addr[0])
            ):
                victim.last_seen = now
                self._rebind_player_addr(room, victim, addr)

            # Resolve attacker by explicit attacker_slot first (supports victim-self-reported hits),
            # falling back to sender when slot is unset/invalid (supports attacker-reported hits).
            attacker: Optional[PlayerState] = None
            if 0 <= in_attacker_slot < MAX_PLAYERS_PER_ROOM:
                cand = room.find_player_by_slot(in_attacker_slot)
                if cand is not None and cand.client_id != victim.client_id:
                    if cand.team == victim.team:
                        return
                    attacker = cand
            if attacker is None and sender is not None and sender.client_id != victim.client_id:
                if sender.team == victim.team:
                    return
                attacker = sender

            attacker_key = attacker.client_id if attacker else f"slot{in_attacker_slot}"
            if not room.mark_hit_seen(attacker_key, victim_id, seq):
                return  # Duplicate UDP hit packet ignored

            attacker_slot = attacker.slot if attacker is not None else int(clamp(in_attacker_slot, 0, 255))
            dmg = int(clamp(damage, 1, 8))

            changed = room.apply_authoritative_hit(attacker, victim, dmg, now)
            if changed:
                hit_pkt = HIT_STRUCT.pack(
                    MSG_HIT,
                    attacker_slot,
                    encode_client_id_8(victim.client_id),
                    seq,
                    dmg,
                )
                self._broadcast_binary(room, hit_pkt)
                self.broadcast_room_state(room)

    # ---- Simulation & Background Loops ----

    def _tick_room(self, room: ArenaRoom, dt: float, now: float) -> None:
        state_changed = False

        # 1. Timeout disconnected real players (extended 45s timeout in SUMMARY scoreboard)
        timeout_sec = SUMMARY_PLAYER_TIMEOUT_SEC if room.state == STATE_SUMMARY else PLAYER_TIMEOUT_SEC
        expired_ids = [
            cid for cid, p in room.players.items()
            if (not p.is_bot) and (now - p.last_seen > timeout_sec)
        ]
        for cid in expired_ids:
            removed = room.remove_player(cid)
            self.client_room.pop(cid, None)
            self._clear_player_addr(room.code, removed)
            self._sync_device_room_code(cid, "")
            self.log(f"TIMEOUT room={room.code} id={cid}")
            state_changed = True

        # 2. Match state progression
        if room.state == STATE_COUNTDOWN:
            room.countdown = max(0.0, room.countdown - dt)
            if room.countdown <= 0.0:
                room.state = STATE_PLAYING
                room.push_event("FIGHT!", "match")
                state_changed = True
        elif room.state == STATE_PLAYING:
            room.time_left = max(0.0, room.time_left - dt)
            # Respawn dead players with 1.5s spawn invulnerability
            for p in room.players.values():
                if not p.alive and now >= p.respawn_at:
                    p.alive = True
                    p.petals = room.rules.max_petals
                    p.invuln_until = now + SPAWN_INVULN_SEC
                    room.push_event(f"{p.name} respawned", "info")
                    state_changed = True
            if room.time_left <= 0.0:
                room.finish_match()
                state_changed = True

        # 3. Advance demo bots (smooth movement, head aim quaternion, shields, firing)
        self._tick_demo_bots(room, dt, now)

        # 4. Advance flying energy orbs + bot orb hit detection
        hit_changed = self._tick_orbs(room, dt, now)
        if hit_changed:
            state_changed = True

        # 5. Advance impact shockwave visual effects
        if room.impacts:
            alive_impacts: List[ImpactEffect] = []
            for eff in room.impacts:
                eff.age += dt
                if eff.age < eff.ttl:
                    alive_impacts.append(eff)
            room.impacts = alive_impacts

        if state_changed:
            self.broadcast_room_state(room)

    def _tick_demo_bots(self, room: ArenaRoom, dt: float, now: float) -> None:
        bots = [p for p in room.players.values() if p.is_bot]
        if not bots:
            return

        has_real_clients = any((not p.is_bot and p.addr is not None) for p in room.players.values())

        for bot in bots:
            t = now + bot.bot_phase
            active_play = room.state == STATE_PLAYING and bot.alive

            # Natural HADO strafing + depth weaving + crouch dodge
            strafe_amp = 1.25 if active_play else 0.45
            depth_amp = 0.55 if active_play else 0.20
            x = clamp(bot.bot_home_x + math.sin(t * 1.15) * strafe_amp, -2.55, 2.55)
            if bot.team == TEAM_BLUE:
                z = clamp(bot.bot_home_z + math.cos(t * 0.85) * depth_amp, BLUE_MIN_Z + 0.4, BLUE_MAX_Z)
            else:
                z = clamp(bot.bot_home_z + math.cos(t * 0.85) * depth_amp, RED_MIN_Z, RED_MAX_Z - 0.35)
            crouch = 0.22 * max(0.0, math.sin(t * 1.9 + 0.7)) if active_play else 0.0
            y = 1.62 - crouch + math.sin(t * 2.6) * 0.04
            bot.head_pos = [x, y, z]

            # Pick nearest living opponent to track with full 3D head quaternion
            enemies = [p for p in room.players.values() if p.team != bot.team and p.alive]
            if enemies:
                target = min(
                    enemies,
                    key=lambda e: (e.head_pos[0] - x) ** 2 + (e.head_pos[2] - z) ** 2,
                )
                tx = target.head_pos[0] + math.sin(t * 2.1) * 0.14
                ty = target.head_pos[1] - 0.18 + math.cos(t * 1.7) * 0.08
                tz = target.head_pos[2]
                bot.head_rot = quat_from_look_dir(tx - x, ty - y, tz - z)
            else:
                look_z = 3.2 if bot.team == TEAM_BLUE else -0.6
                bot.head_rot = quat_from_look_dir(math.sin(t * 0.7) * 1.2 - x, -0.06, look_z - z)

            # Periodic holographic shield defense (react to incoming enemy orbs!)
            incoming_threat = False
            if active_play:
                for orb in room.orbs:
                    if orb.team == bot.team:
                        continue
                    odx = bot.head_pos[0] - orb.pos[0]
                    odz = bot.head_pos[2] - orb.pos[2]
                    dist_sq = odx * odx + odz * odz
                    if dist_sq < 6.5 and (odx * orb.direction[0] + odz * orb.direction[2]) > 0.25:
                        incoming_threat = True
                        break

            if active_play and incoming_threat and now >= bot.bot_shield_cd_until and not bot.shield_active:
                bot.shield_active = True
                bot.bot_shield_until = now + 1.35
                bot.bot_shield_cd_until = now + 4.2
            elif bot.shield_active and now >= bot.bot_shield_until:
                bot.shield_active = False

            fwd = quat_rotate_vec(bot.head_rot, (0.0, 0.0, 1.0))
            if bot.shield_active:
                bot.shield_pos = [
                    bot.head_pos[0] + fwd[0] * 0.82,
                    max(0.85, bot.head_pos[1] - 0.12 + fwd[1] * 0.82),
                    bot.head_pos[2] + fwd[2] * 0.82,
                ]
                bot.shield_rot = list(bot.head_rot)

            # Fire energy orbs during PLAYING (or gentle showcase shots in WAITING if bots on both sides)
            if active_play and enemies and now >= bot.bot_next_fire:
                charged = random.random() < 0.28
                right = quat_rotate_vec(bot.head_rot, (1.0, 0.0, 0.0))
                origin = [
                    bot.head_pos[0] + right[0] * 0.22 + fwd[0] * 0.35,
                    bot.head_pos[1] - 0.10 + fwd[1] * 0.35,
                    bot.head_pos[2] + right[2] * 0.22 + fwd[2] * 0.35,
                ]
                # Slight aim spread so matches feel exciting and natural
                aim = [
                    fwd[0] + random.uniform(-0.06, 0.06),
                    fwd[1] + random.uniform(-0.04, 0.04),
                    fwd[2] + random.uniform(-0.06, 0.06),
                ]
                room.spawn_orb(bot, origin, aim, charged, bot.team, from_bot=True)
                bot.bot_next_fire = now + random.uniform(0.95, 1.85)

                if has_real_clients:
                    fseq = bot.bot_fire_seq
                    bot.bot_fire_seq += 1
                    fpkt = FIRE_STRUCT.pack(
                        MSG_FIRE,
                        bot.slot,
                        encode_client_id_8(bot.client_id),
                        fseq,
                        origin[0], origin[1], origin[2],
                        aim[0], aim[1], aim[2],
                        1 if charged else 0,
                        bot.team,
                    )
                    self._relay_to_others(room, bot.client_id, fpkt)

            # Stream bot POSE to real UDP clients so headsets see live bots in 3D!
            if has_real_clients:
                pseq = bot.bot_seq
                bot.bot_seq += 1
                ppkt = POSE_STRUCT.pack(
                    MSG_POSE,
                    bot.slot,
                    encode_client_id_8(bot.client_id),
                    pseq,
                    bot.head_pos[0], bot.head_pos[1], bot.head_pos[2],
                    bot.head_rot[0], bot.head_rot[1], bot.head_rot[2], bot.head_rot[3],
                    1 if bot.shield_active else 0,
                    bot.shield_pos[0], bot.shield_pos[1], bot.shield_pos[2],
                    bot.shield_rot[0], bot.shield_rot[1], bot.shield_rot[2], bot.shield_rot[3],
                    int(clamp(bot.petals, 0, 255)),
                    int(bot.ko),
                )
                self._relay_to_others(room, bot.client_id, ppkt)

    def _tick_orbs(self, room: ArenaRoom, dt: float, now: float) -> bool:
        if not room.orbs:
            return False
        state_changed = False
        remaining: List[EnergyOrb] = []

        for orb in room.orbs:
            orb.age += dt
            if orb.age >= orb.ttl:
                continue

            orb.pos[0] += orb.direction[0] * orb.speed * dt
            orb.pos[1] += orb.direction[1] * orb.speed * dt
            orb.pos[2] += orb.direction[2] * orb.speed * dt
            orb.trail.append(list(orb.pos))

            # Out-of-arena boundary check
            if (
                abs(orb.pos[0]) > 4.6
                or orb.pos[1] < 0.05
                or orb.pos[1] > COURT_WALL_MAX_Y
                or orb.pos[2] < COURT_WALL_MIN_Z
                or orb.pos[2] > COURT_WALL_MAX_Z
            ):
                continue

            consumed = False
            # Check shield blocks & bot hits (for real players vs real players, client sends authoritative 0x03 HIT;
            # for demo bots or orbs hitting demo bots, server resolves collisions seamlessly!)
            for target in room.players.values():
                if target.team == orb.team or not target.alive:
                    continue

                # Check shield intercept
                if target.shield_active:
                    sdx = orb.pos[0] - target.shield_pos[0]
                    sdy = orb.pos[1] - target.shield_pos[1]
                    sdz = orb.pos[2] - target.shield_pos[2]
                    if (sdx * sdx + sdy * sdy + sdz * sdz) <= 0.62 * 0.62:
                        room.add_impact(orb.pos, "shield", target.team, ttl=0.4)
                        consumed = True
                        break

                # Check body hit (resolve if shooter OR target is a demo bot)
                if orb.from_bot or target.is_bot:
                    torso_y = max(0.75, target.head_pos[1] - 0.34)
                    bdx = orb.pos[0] - target.head_pos[0]
                    bdy = orb.pos[1] - torso_y
                    bdz = orb.pos[2] - target.head_pos[2]
                    hit_r = 0.56 if orb.charged else 0.44
                    if (bdx * bdx + bdy * bdy * 0.65 + bdz * bdz) <= hit_r * hit_r:
                        attacker = room.players.get(orb.owner_id)
                        dmg = 2 if orb.charged else 1
                        if room.apply_authoritative_hit(attacker, target, dmg, now):
                            state_changed = True
                            hit_pkt = HIT_STRUCT.pack(
                                MSG_HIT,
                                orb.owner_slot,
                                encode_client_id_8(target.client_id),
                                orb.orb_id,
                                dmg,
                            )
                            self._broadcast_binary(room, hit_pkt)
                        consumed = True
                        break

            if not consumed:
                remaining.append(orb)

        room.orbs = remaining
        return state_changed

    def _udp_recv_loop(self) -> None:
        sock = self._udp_sock
        assert sock is not None
        while not self._stop_event.is_set():
            try:
                data, addr = sock.recvfrom(4096)
            except socket.timeout:
                continue
            except OSError:
                if self._stop_event.is_set():
                    break
                continue
            try:
                self.handle_udp_packet(data, addr)
            except Exception as exc:
                self.log(f"UDP packet error from {addr}: {exc}")

    def _sim_and_broadcast_loop(self) -> None:
        tick_dt = 1.0 / TICK_RATE_HZ
        last_tick = time.monotonic()
        last_heartbeat = last_tick
        last_beacon = last_tick - BEACON_INTERVAL_SEC  # Broadcast immediately on startup

        while not self._stop_event.is_set():
            now = time.monotonic()
            dt = clamp(now - last_tick, 0.001, 0.1)
            last_tick = now

            with self.lock:
                self.prune_devices(now)
                for room in list(self.rooms.values()):
                    self._tick_room(room, dt, now)

                if now - last_heartbeat >= HEARTBEAT_INTERVAL_SEC:
                    last_heartbeat = now
                    for room in list(self.rooms.values()):
                        self.broadcast_room_state(room)

            if now - last_beacon >= BEACON_INTERVAL_SEC:
                last_beacon = now
                beacon = self.build_discovery_beacon()
                for baddr in self.broadcast_addrs:
                    self._send_udp(beacon, (baddr, self.discovery_port))

            elapsed = time.monotonic() - now
            sleep_for = tick_dt - elapsed
            if sleep_for > 0.001:
                self._stop_event.wait(sleep_for)

    # ---- HTTP Handler Factory ----

    def _make_http_handler(self):
        server_ref = self

        class _HttpBodyError(Exception):
            def __init__(self, status: HTTPStatus, message: str, close_conn: bool = False) -> None:
                super().__init__(message)
                self.status = status
                self.message = message
                self.close_conn = close_conn

        class ArenaHTTPHandler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, format: str, *args: Any) -> None:
                return  # Keep console clean (avoid 30fps poll/SSE spam)

            def _send_cors(self) -> None:
                self.send_header("Access-Control-Allow-Origin", "*")
                self.send_header("Access-Control-Allow-Methods", "GET, POST, PATCH, DELETE, OPTIONS")
                self.send_header("Access-Control-Allow-Headers", "Content-Type")

            def _send_json(self, obj: Any, status: int = HTTPStatus.OK) -> None:
                raw = json.dumps(obj, separators=(",", ":"), ensure_ascii=False).encode("utf-8")
                self.send_response(status)
                self._send_cors()
                self.send_header("Content-Type", "application/json; charset=utf-8")
                self.send_header("Cache-Control", "no-cache")
                self.send_header("Content-Length", str(len(raw)))
                if self.close_connection:
                    self.send_header("Connection", "close")
                self.end_headers()
                self.wfile.write(raw)

            def _read_chunked_body(self, max_bytes: int = 65536) -> bytes:
                chunks: List[bytes] = []
                total = 0
                while True:
                    line = self.rfile.readline(4096)
                    if not line:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked body", close_conn=True)
                    if not line.endswith(b"\n"):
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Chunk header too long", close_conn=True)
                    size_str = line.split(b";", 1)[0].strip()
                    if not size_str:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid chunk size", close_conn=True)
                    try:
                        chunk_size = int(size_str, 16)
                    except ValueError as exc:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid chunk size", close_conn=True) from exc
                    if chunk_size < 0:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Negative chunk size", close_conn=True)
                    if chunk_size == 0:
                        max_trailer_lines = 64
                        max_trailer_bytes = 16384
                        trailer_lines = 0
                        trailer_bytes = 0
                        while True:
                            trailer = self.rfile.readline(4096)
                            if not trailer:
                                raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked trailer", close_conn=True)
                            if not trailer.endswith(b"\n"):
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "Chunked trailer line too long",
                                    close_conn=True,
                                )
                            trailer_lines += 1
                            trailer_bytes += len(trailer)
                            if trailer_lines > max_trailer_lines or trailer_bytes > max_trailer_bytes:
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "Chunked trailer too large",
                                    close_conn=True,
                                )
                            if trailer in (b"\r\n", b"\n"):
                                break
                        break
                    total += chunk_size
                    if total > max_bytes:
                        raise _HttpBodyError(
                            HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                            "Request Entity Too Large",
                            close_conn=True,
                        )
                    data = self.rfile.read(chunk_size)
                    if len(data) != chunk_size:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked data", close_conn=True)
                    chunks.append(data)
                    crlf = self.rfile.read(2)
                    if crlf != b"\r\n":
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Malformed chunk terminator", close_conn=True)
                return b"".join(chunks)

            def _parse_transfer_encoding(self) -> Tuple[bool, List[str], str]:
                values = self.headers.get_all("Transfer-Encoding") or []
                if not values:
                    return False, [], ""
                tokens: List[str] = []
                for val in values:
                    for part in str(val).split(","):
                        tok = part.strip().lower()
                        if tok:
                            tokens.append(tok)
                return True, tokens, ", ".join(str(v).strip() for v in values)

            def _read_chunked_with_timeout(self, max_bytes: int) -> bytes:
                prev_timeout = self.connection.gettimeout()
                try:
                    self.connection.settimeout(HTTP_BODY_TIMEOUT_SEC)
                    return self._read_chunked_body(max_bytes)
                except (TimeoutError, socket.timeout) as exc:
                    raise _HttpBodyError(HTTPStatus.REQUEST_TIMEOUT, "Request body timeout", close_conn=True) from exc
                finally:
                    try:
                        self.connection.settimeout(prev_timeout)
                    except OSError:
                        pass

            def _read_fixed_body(self, length: int, incomplete_msg: str) -> bytes:
                prev_timeout = self.connection.gettimeout()
                try:
                    self.connection.settimeout(HTTP_BODY_TIMEOUT_SEC)
                    raw = self.rfile.read(length)
                except (TimeoutError, socket.timeout) as exc:
                    raise _HttpBodyError(HTTPStatus.REQUEST_TIMEOUT, "Request body timeout", close_conn=True) from exc
                finally:
                    try:
                        self.connection.settimeout(prev_timeout)
                    except OSError:
                        pass
                if len(raw) != length:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, incomplete_msg, close_conn=True)
                return raw

            def _read_json_body(self) -> Dict[str, Any]:
                has_te, tokens, te_desc = self._parse_transfer_encoding()
                if has_te:
                    if tokens == ["chunked"]:
                        raw = self._read_chunked_with_timeout(65536)
                        if not raw:
                            return {}
                        parsed = json.loads(raw.decode("utf-8"))
                        if not isinstance(parsed, dict):
                            raise ValueError("JSON body must be an object")
                        return parsed
                    raise _HttpBodyError(
                        HTTPStatus.NOT_IMPLEMENTED,
                        f"Unsupported Transfer-Encoding: {te_desc}",
                        close_conn=True,
                    )

                cl_values = self.headers.get_all("Content-Length") or []
                if len(cl_values) > 1:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Multiple Content-Length headers", close_conn=True)
                raw_len = cl_values[0] if cl_values else None
                if raw_len is None or not str(raw_len).strip():
                    length = 0
                else:
                    try:
                        length = int(str(raw_len).strip())
                    except ValueError as exc:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid Content-Length", close_conn=True) from exc
                    if length < 0:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid Content-Length", close_conn=True)
                if length <= 0:
                    return {}
                if length > 65536:
                    raise _HttpBodyError(
                        HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                        "Request Entity Too Large",
                        close_conn=True,
                    )
                raw = self._read_fixed_body(length, "Incomplete JSON body")
                if not raw:
                    return {}
                parsed = json.loads(raw.decode("utf-8"))
                if not isinstance(parsed, dict):
                    raise ValueError("JSON body must be an object")
                return parsed

            def do_OPTIONS(self) -> None:
                self.send_response(HTTPStatus.NO_CONTENT)
                self._send_cors()
                self.send_header("Content-Length", "0")
                self.end_headers()

            def do_GET(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                path = parsed.path
                query = urllib.parse.parse_qs(parsed.query)
                parts = [p for p in path.strip("/").split("/") if p]

                if path in ("/", "/index.html", "/dashboard.html"):
                    try:
                        html = server_ref.dashboard_path.read_bytes()
                    except OSError:
                        self._send_json({"error": "dashboard.html not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", "text/html; charset=utf-8")
                    self.send_header("Cache-Control", "no-cache")
                    self.send_header("Content-Length", str(len(html)))
                    self.end_headers()
                    self.wfile.write(html)
                    return

                if path == "/api/info":
                    self._send_json({
                        "version": "V2",
                        "udpPort": server_ref.udp_port,
                        "httpPort": server_ref.http_port,
                        "discoveryPort": server_ref.discovery_port,
                        "lanIps": server_ref.lan_ips,
                        "uptime": round(time.monotonic() - server_ref.started_at, 1),
                    })
                    return

                if path == "/api/devices":
                    now = time.monotonic()
                    self._send_json({
                        "devices": server_ref.get_devices_snapshot(now),
                        "serverTime": round(time.time(), 3),
                    })
                    return

                if path == "/api/rooms":
                    with server_ref.lock:
                        rooms_data = [
                            {
                                "code": r.code,
                                "count": len(r.players),
                                "max": MAX_PLAYERS_PER_ROOM,
                                "state": r.state,
                                "rules": r.rules.to_dict(),
                                "blueScore": r.blue_score,
                                "redScore": r.red_score,
                                "timeLeft": round(r.time_left, 1),
                            }
                            for r in server_ref.rooms.values()
                        ]
                    self._send_json({"rooms": rooms_data})
                    return

                if path == "/api/state":
                    code = (query.get("code") or [None])[0]
                    now = time.monotonic()
                    with server_ref.lock:
                        room = server_ref.get_room(code)
                        if room is None:
                            self._send_json({"error": "Room not found", "rooms": []}, HTTPStatus.NOT_FOUND)
                            return
                        snap = room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta)
                    self._send_json(snap)
                    return

                if path == "/api/stream":
                    code = (query.get("code") or [None])[0]
                    self._handle_sse_stream(code)
                    return

                # GET /api/fpv/<client_id>.jpg
                if len(parts) == 3 and parts[:2] == ["api", "fpv"] and parts[2].endswith(".jpg"):
                    cid = urllib.parse.unquote(parts[2][:-4])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    now = time.monotonic()
                    slot = server_ref._get_fpv_slot(cid)
                    frame: Optional[bytes] = None
                    if slot is not None:
                        with slot.cond:
                            if slot.frame is not None and (now - slot.updated_at) <= FPV_TTL_SEC:
                                frame = slot.frame
                    if frame is None:
                        self._send_json({"error": "No FPV frame"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", "image/jpeg")
                    self.send_header("Cache-Control", "no-store")
                    self.send_header("Content-Length", str(len(frame)))
                    self.end_headers()
                    self.wfile.write(frame)
                    return

                # GET /api/fpv/<client_id>.mjpg
                if len(parts) == 3 and parts[:2] == ["api", "fpv"] and parts[2].endswith(".mjpg"):
                    cid = urllib.parse.unquote(parts[2][:-5])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    self._handle_fpv_mjpeg(cid)
                    return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

            def _handle_fpv_mjpeg(self, cid: str) -> None:
                self.close_connection = True
                self.send_response(HTTPStatus.OK)
                self._send_cors()
                self.send_header("Content-Type", "multipart/x-mixed-replace; boundary=frame")
                self.send_header("Cache-Control", "no-store, no-cache")
                self.send_header("Connection", "close")
                self.send_header("X-Accel-Buffering", "no")
                self.end_headers()

                last_seq = -1
                active_slot: Optional[FpvSlot] = None
                try:
                    while not server_ref._stop_event.is_set():
                        with server_ref._fpv_lock:
                            slot = server_ref._get_fpv_slot_unlocked(cid, time.monotonic())
                            if slot is None:
                                active_slot = None
                                last_seq = -1
                                server_ref._fpv_created_cond.wait(timeout=0.5)
                                continue
                        if slot is not active_slot:
                            active_slot = slot
                            last_seq = -1
                        frame: Optional[bytes] = None
                        cur_seq = last_seq
                        with slot.cond:
                            slot.cond.wait_for(
                                lambda: (
                                    slot.frame is not None
                                    and slot.seq != last_seq
                                    and (time.monotonic() - slot.updated_at) <= FPV_TTL_SEC
                                )
                                or slot.retired
                                or server_ref._stop_event.is_set(),
                                timeout=2.0,
                            )
                            if server_ref._stop_event.is_set():
                                break
                            if slot.retired:
                                continue
                            now = time.monotonic()
                            if slot.frame is not None and slot.seq != last_seq and (now - slot.updated_at) <= FPV_TTL_SEC:
                                frame = slot.frame
                                cur_seq = slot.seq
                        if frame is not None:
                            last_seq = cur_seq
                            hdr = (
                                b"--frame\r\n"
                                b"Content-Type: image/jpeg\r\n"
                                + f"Content-Length: {len(frame)}\r\n\r\n".encode("ascii")
                            )
                            self.wfile.write(hdr + frame + b"\r\n")
                            self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError, OSError):
                    return

            def _handle_sse_stream(self, code: Optional[str]) -> None:
                self.close_connection = True
                self.send_response(HTTPStatus.OK)
                self._send_cors()
                self.send_header("Content-Type", "text/event-stream; charset=utf-8")
                self.send_header("Cache-Control", "no-cache")
                self.send_header("Connection", "keep-alive")
                self.send_header("X-Accel-Buffering", "no")
                self.end_headers()

                try:
                    while not server_ref._stop_event.is_set():
                        now = time.monotonic()
                        with server_ref.lock:
                            devices_list = server_ref.get_devices_snapshot(now)
                            room = server_ref.get_room(code)
                            if room is None:
                                payload = json.dumps(
                                    {"error": "no_room", "devices": devices_list},
                                    separators=(",", ":"),
                                    ensure_ascii=False,
                                )
                            else:
                                snap = room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta)
                                snap["devices"] = devices_list
                                payload = json.dumps(snap, separators=(",", ":"), ensure_ascii=False)
                        chunk = f"data: {payload}\n\n".encode("utf-8")
                        self.wfile.write(chunk)
                        self.wfile.flush()
                        if server_ref._stop_event.wait(SSE_INTERVAL_SEC):
                            break
                except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError, OSError):
                    return

            def do_POST(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                parts = [p for p in parsed.path.strip("/").split("/") if p]

                # POST /api/fpv/<client_id> (must execute BEFORE _read_json_body!)
                if len(parts) == 3 and parts[:2] == ["api", "fpv"]:
                    cid = urllib.parse.unquote(parts[2])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self.close_connection = True
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    ctype = (self.headers.get("Content-Type") or "").split(";", 1)[0].strip().lower()
                    if ctype and ctype not in ("image/jpeg", "image/jpg", "application/octet-stream"):
                        self.close_connection = True
                        self._send_json({"error": "Unsupported Content-Type; expected image/jpeg"}, HTTPStatus.BAD_REQUEST)
                        return
                    try:
                        has_te, tokens, te_desc = self._parse_transfer_encoding()
                        if has_te:
                            if tokens != ["chunked"]:
                                raise _HttpBodyError(
                                    HTTPStatus.NOT_IMPLEMENTED,
                                    f"Unsupported Transfer-Encoding: {te_desc}",
                                    close_conn=True,
                                )
                            raw = self._read_chunked_with_timeout(MAX_FPV_BYTES)
                        else:
                            cl_values = self.headers.get_all("Content-Length") or []
                            if len(cl_values) > 1:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Multiple Content-Length headers",
                                    close_conn=True,
                                )
                            raw_len = cl_values[0] if cl_values else None
                            try:
                                if raw_len is None or not str(raw_len).strip():
                                    raise ValueError("Missing Content-Length")
                                length = int(str(raw_len).strip())
                            except ValueError as exc:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Missing or invalid Content-Length",
                                    close_conn=True,
                                ) from exc
                            if length <= 0:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Missing or invalid Content-Length",
                                    close_conn=True,
                                )
                            if length > MAX_FPV_BYTES:
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "FPV frame exceeds 256KB limit",
                                    close_conn=True,
                                )
                            raw = self._read_fixed_body(length, "Incomplete FPV payload")
                    except _HttpBodyError as exc:
                        if exc.close_conn:
                            self.close_connection = True
                        self._send_json({"error": exc.message}, exc.status)
                        return
                    if len(raw) < 4:
                        self._send_json({"error": "Incomplete FPV payload"}, HTTPStatus.BAD_REQUEST)
                        return
                    if raw[:2] != b"\xff\xd8":
                        self._send_json({"error": "Invalid JPEG data (missing SOI marker)"}, HTTPStatus.BAD_REQUEST)
                        return
                    seq = server_ref._store_fpv_frame(cid, raw)
                    self._send_json({"ok": True, "id": cid, "seq": seq, "bytes": len(raw)})
                    return

                try:
                    body = self._read_json_body()
                except _HttpBodyError as exc:
                    if exc.close_conn:
                        self.close_connection = True
                    self._send_json({"error": exc.message}, exc.status)
                    return
                except (ValueError, UnicodeDecodeError):
                    self._send_json({"error": "Invalid JSON body"}, HTTPStatus.BAD_REQUEST)
                    return

                # POST /api/rooms
                if parts == ["api", "rooms"]:
                    raw_dc = body.get("demoCount", None)
                    demo_count = 0
                    if raw_dc is not None:
                        if isinstance(raw_dc, bool) or not isinstance(raw_dc, int) or raw_dc < 0 or raw_dc > MAX_PLAYERS_PER_ROOM:
                            self._send_json({"error": "Invalid demoCount"}, HTTPStatus.BAD_REQUEST)
                            return
                        demo_count = raw_dc

                    req_code = body.get("code")
                    rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                    try:
                        room = server_ref.create_room(code=req_code, rules_dict=rules_in)
                    except ValueError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.CONFLICT)
                        return
                    now = time.monotonic()
                    with server_ref.lock:
                        for _ in range(demo_count):
                            if room.spawn_demo_bot(now) is None:
                                break
                        snap = room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta)
                    self._send_json(snap, HTTPStatus.CREATED)
                    return

                # POST /api/rooms/<code>/<action>
                if len(parts) == 4 and parts[0] == "api" and parts[1] == "rooms":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    action = parts[3]
                    now = time.monotonic()
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                            return

                        if action == "start":
                            if "countdown" in body and body["countdown"] is not None:
                                cd_raw = body["countdown"]
                                if isinstance(cd_raw, bool):
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                try:
                                    cd_val = float(cd_raw)
                                except (TypeError, ValueError, OverflowError):
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                if not math.isfinite(cd_val) or cd_val < 0.0:
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                cd_val = clamp(cd_val, 0.0, 60.0)
                            else:
                                cd_val = DEFAULT_COUNTDOWN_SEC
                            room.start_match(countdown=cd_val)
                            server_ref.broadcast_room_state(room)
                            self._send_json(room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta))
                            return

                        if action == "reset":
                            room.reset_match()
                            server_ref.broadcast_room_state(room)
                            self._send_json(room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta))
                            return

                        if action == "rules":
                            rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                            new_rules = RoomRules.from_dict(rules_in, base=room.rules)
                            room.apply_rules(new_rules)
                            server_ref.broadcast_room_state(room)
                            self._send_json(room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta))
                            return

                        if action == "demo":
                            if "fill" in body and body["fill"] is not None:
                                fill_raw = body["fill"]
                                if not isinstance(fill_raw, bool):
                                    self._send_json({"error": "Invalid fill flag"}, HTTPStatus.BAD_REQUEST)
                                    return
                                fill = fill_raw
                            else:
                                fill = False

                            if fill:
                                count = MAX_PLAYERS_PER_ROOM
                            else:
                                raw_count = body.get("count", 1)
                                if isinstance(raw_count, bool) or not isinstance(raw_count, int) or raw_count <= 0:
                                    self._send_json({"error": "Invalid count"}, HTTPStatus.BAD_REQUEST)
                                    return
                                count = int(clamp(raw_count, 1, MAX_PLAYERS_PER_ROOM))

                            req_team = body.get("team", None)
                            if not fill and req_team is not None:
                                if isinstance(req_team, bool) or req_team not in (TEAM_BLUE, TEAM_RED):
                                    self._send_json({"error": "Invalid team"}, HTTPStatus.BAD_REQUEST)
                                    return

                            if "autoStart" in body and body["autoStart"] is not None:
                                auto_start_raw = body["autoStart"]
                                if not isinstance(auto_start_raw, bool):
                                    self._send_json({"error": "Invalid autoStart"}, HTTPStatus.BAD_REQUEST)
                                    return
                                auto_start = auto_start_raw
                            else:
                                auto_start = False
                            cd_val = 2.0
                            if "countdown" in body and body["countdown"] is not None:
                                cd_raw = body["countdown"]
                                if isinstance(cd_raw, bool):
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                try:
                                    cd_val = float(cd_raw)
                                except (TypeError, ValueError, OverflowError):
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                if not math.isfinite(cd_val) or cd_val < 0.0:
                                    self._send_json({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    return
                                cd_val = clamp(cd_val, 0.0, 60.0)

                            spawned = 0
                            for _ in range(count):
                                bot = room.spawn_demo_bot(now, team=req_team if not fill else None)
                                if bot is None:
                                    break
                                spawned += 1
                            if auto_start and room.state in (STATE_WAITING, STATE_SUMMARY):
                                room.start_match(countdown=cd_val)
                            server_ref.broadcast_room_state(room)
                            snap = room.to_spectator_state(now, fpv_meta_fn=server_ref._get_fpv_meta)
                            snap["spawned"] = spawned
                            self._send_json(snap)
                            return

                # POST /api/rooms/<code>/players/<pid>/switch
                if len(parts) == 6 and parts[:2] == ["api", "rooms"] and parts[3] == "players" and parts[5] == "switch":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    pid = urllib.parse.unquote(parts[4])
                    target_team = body.get("team", None)
                    if target_team is not None and (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)):
                        self._send_json({"error": "Invalid team"}, HTTPStatus.BAD_REQUEST)
                        return
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                            return
                        ok = room.switch_team(pid, target_team)
                        if not ok:
                            self._send_json({"error": "Cannot switch team (player missing or target team full)"}, HTTPStatus.CONFLICT)
                            return
                        server_ref.broadcast_room_state(room)
                        self._send_json(room.to_spectator_state(time.monotonic(), fpv_meta_fn=server_ref._get_fpv_meta))
                        return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

            def do_PATCH(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                parts = [p for p in parsed.path.strip("/").split("/") if p]
                try:
                    body = self._read_json_body()
                except _HttpBodyError as exc:
                    if exc.close_conn:
                        self.close_connection = True
                    self._send_json({"error": exc.message}, exc.status)
                    return
                except (ValueError, UnicodeDecodeError):
                    self._send_json({"error": "Invalid JSON body"}, HTTPStatus.BAD_REQUEST)
                    return

                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "rules":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                            return
                        rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                        new_rules = RoomRules.from_dict(rules_in, base=room.rules)
                        room.apply_rules(new_rules)
                        server_ref.broadcast_room_state(room)
                        self._send_json(room.to_spectator_state(time.monotonic(), fpv_meta_fn=server_ref._get_fpv_meta))
                        return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

            def do_DELETE(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                parts = [p for p in parsed.path.strip("/").split("/") if p]

                # DELETE /api/rooms/<code>
                if len(parts) == 3 and parts[:2] == ["api", "rooms"]:
                    raw_code = urllib.parse.unquote(parts[2])
                    clean_code = normalize_room_code(raw_code)
                    if not server_ref.delete_room(raw_code):
                        self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self._send_json({"deleted": clean_code})
                    return

                # DELETE /api/rooms/<code>/demo
                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "demo":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                            return
                        removed = room.clear_demo_bots()
                        server_ref.broadcast_room_state(room)
                        snap = room.to_spectator_state(time.monotonic(), fpv_meta_fn=server_ref._get_fpv_meta)
                        snap["removed"] = removed
                    self._send_json(snap)
                    return

                # DELETE /api/rooms/<code>/players/<pid>
                if len(parts) == 5 and parts[:2] == ["api", "rooms"] and parts[3] == "players":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    pid = urllib.parse.unquote(parts[4])
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                            return
                        removed = room.remove_player(pid)
                        if removed is None:
                            self._send_json({"error": "Player not found"}, HTTPStatus.NOT_FOUND)
                            return
                        kick_now = time.monotonic()
                        room.kicked_until[removed.client_id] = kick_now + KICK_COOLDOWN_SEC
                        if not removed.is_bot and removed.addr is not None:
                            server_ref.send_kicked(room.code, removed.client_id, removed.addr, reason="kicked", repeat=3)
                        server_ref.client_room.pop(removed.client_id, None)
                        server_ref._clear_player_addr(room.code, removed)
                        server_ref._sync_device_room_code(removed.client_id, "")
                        server_ref.broadcast_room_state(room, extra_addr=None if removed.is_bot else removed.addr)
                        self._send_json(room.to_spectator_state(kick_now, fpv_meta_fn=server_ref._get_fpv_meta))
                    return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

        return ArenaHTTPHandler

    # ---- Lifecycle ----

    def start(self) -> None:
        self._stop_event.clear()

        # Bind UDP game socket (also used to send discovery beacons)
        udp_sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        udp_sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        udp_sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
        requested_udp = self.udp_port
        try:
            if requested_udp == 0:
                udp_sock.bind((self.host, 0))
            else:
                bound_udp = False
                last_udp_exc: Optional[OSError] = None
                max_offset = 25 if self.allow_port_fallback else 1
                for offset in range(max_offset):
                    cand = requested_udp + offset
                    if offset > 0 and self.discovery_port > 0 and cand == self.discovery_port:
                        continue
                    try:
                        udp_sock.bind((self.host, cand))
                        bound_udp = True
                        break
                    except OSError as exc:
                        last_udp_exc = exc
                        if not self.allow_port_fallback:
                            raise
                if not bound_udp:
                    assert last_udp_exc is not None
                    raise last_udp_exc
        except OSError:
            try:
                udp_sock.close()
            except OSError:
                pass
            raise

        udp_sock.settimeout(0.2)
        self.udp_port = udp_sock.getsockname()[1]
        self._udp_sock = udp_sock
        if requested_udp != 0 and self.udp_port != requested_udp:
            self.log(f"UDP port {requested_udp} busy; fell back to {self.udp_port}")

        # Bind HTTP console server
        class ReusableThreadingHTTPServer(ThreadingHTTPServer):
            allow_reuse_address = True
            daemon_threads = True

            def handle_error(self, request: Any, client_address: Any) -> None:
                exc_type, _, _ = sys.exc_info()
                if exc_type is not None and issubclass(
                    exc_type, (BrokenPipeError, ConnectionResetError, ConnectionAbortedError)
                ):
                    return
                super().handle_error(request, client_address)

        requested_http = self.http_port
        httpd: Optional[ThreadingHTTPServer] = None
        try:
            if requested_http == 0:
                httpd = ReusableThreadingHTTPServer((self.host, 0), self._make_http_handler())
            else:
                last_http_exc: Optional[OSError] = None
                max_offset = 20 if self.allow_port_fallback else 1
                for offset in range(max_offset):
                    cand = requested_http + offset
                    try:
                        httpd = ReusableThreadingHTTPServer((self.host, cand), self._make_http_handler())
                        break
                    except OSError as exc:
                        last_http_exc = exc
                        if not self.allow_port_fallback:
                            raise
                if httpd is None:
                    assert last_http_exc is not None
                    raise last_http_exc
        except OSError:
            if self._udp_sock is not None:
                try:
                    self._udp_sock.close()
                except OSError:
                    pass
                self._udp_sock = None
            raise

        self.http_port = httpd.server_address[1]
        self._http_server = httpd
        if requested_http != 0 and self.http_port != requested_http:
            self.log(f"HTTP port {requested_http} busy; fell back to {self.http_port}")

        t_udp = threading.Thread(target=self._udp_recv_loop, name="hado-udp-recv", daemon=True)
        t_sim = threading.Thread(target=self._sim_and_broadcast_loop, name="hado-sim-loop", daemon=True)
        t_http = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.2}, name="hado-http", daemon=True)
        self._threads = [t_udp, t_sim, t_http]
        for t in self._threads:
            t.start()

        ips_str = ", ".join(self.lan_ips) if self.lan_ips else "127.0.0.1"
        self.log(f"HADO MR Arena V2 Server READY!")
        self.log(f"  Web Console : http://localhost:{self.http_port}  (LAN: http://{ips_str.split(',')[0].strip()}:{self.http_port})")
        self.log(f"  UDP Game    : {self.host}:{self.udp_port}")
        self.log(f"  LAN Beacon  : UDP broadcast :{self.discovery_port} (1 Hz)")

    def stop(self) -> None:
        self._stop_event.set()
        with self._fpv_lock:
            self._fpv_created_cond.notify_all()
            slots = list(self._fpv_slots.values())
        for slot in slots:
            with slot.cond:
                slot.cond.notify_all()
        if self._http_server is not None:
            try:
                self._http_server.shutdown()
                self._http_server.server_close()
            except Exception:
                pass
            self._http_server = None
        if self._udp_sock is not None:
            try:
                self._udp_sock.close()
            except Exception:
                pass
            self._udp_sock = None
        for t in self._threads:
            t.join(timeout=1.5)
        self._threads.clear()

    def serve_forever(self) -> None:
        self.start()
        try:
            while not self._stop_event.is_set():
                time.sleep(0.25)
        except KeyboardInterrupt:
            pass
        finally:
            self.log("Shutting down HADO MR Arena V2 Server...")
            self.stop()


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="HADO MR Arena V2 Control Server + 3D Spectator Console")
    parser.add_argument("--host", default="0.0.0.0", help="Bind host (default: 0.0.0.0)")
    parser.add_argument("--http-port", type=int, default=DEFAULT_HTTP_PORT, help=f"HTTP console port (default: {DEFAULT_HTTP_PORT})")
    parser.add_argument("--udp-port", type=int, default=DEFAULT_UDP_PORT, help=f"UDP game port (default: {DEFAULT_UDP_PORT})")
    parser.add_argument("--discovery-port", type=int, default=DEFAULT_DISCOVERY_PORT, help=f"UDP LAN discovery port (default: {DEFAULT_DISCOVERY_PORT})")
    parser.add_argument("--default-room", default="4829", help="Initial 4-digit room code (empty to skip)")
    parser.add_argument("--no-default-room", action="store_true", help="Do not create a default room on startup")
    parser.add_argument("--no-port-fallback", action="store_true", help="Fail instead of falling back to another port when UDP/HTTP port is busy")
    parser.add_argument("--quiet", action="store_true", help="Suppress stdout server logs")
    args = parser.parse_args(argv)

    default_room = None if (args.no_default_room or not args.default_room) else args.default_room
    server = ArenaServer(
        host=args.host,
        http_port=args.http_port,
        udp_port=args.udp_port,
        discovery_port=args.discovery_port,
        default_room=default_room,
        quiet=args.quiet,
        allow_port_fallback=not args.no_port_fallback,
    )

    def _handle_sig(_signum: int, _frame: Any) -> None:
        server._stop_event.set()

    signal.signal(signal.SIGTERM, _handle_sig)
    signal.signal(signal.SIGINT, _handle_sig)

    try:
        server.serve_forever()
    except OSError as exc:
        print(f"HADO MR Arena V2 Server failed to bind/start: {exc}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
