"""Domain data models for PicoArena rooms, players, devices, FPV slots, and combat entities."""

from __future__ import annotations

import collections
import math
import random
import threading
import time
from dataclasses import dataclass, field
from typing import Any, Deque, Dict, List, Optional, Tuple

from .math3d import quat_from_yaw_pitch
from .protocol import TEAM_BLUE, TICK_RATE_HZ, clamp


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
