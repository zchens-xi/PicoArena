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


# Ensure sibling package `picoarena_server` is importable regardless of cwd/import method
_SERVER_DIR = str(Path(__file__).resolve().parent)
if _SERVER_DIR not in sys.path:
    sys.path.insert(0, _SERVER_DIR)

# ---------------------------------------------------------------------------
# Re-exported Domain, Protocol, Math, Room & Simulation Modules
# (Phase 1-2 modular extraction — backward compatible with `import arena_server`)
# ---------------------------------------------------------------------------

from picoarena_server import (  # noqa: E402
    BEACON_INTERVAL_SEC,
    BLUE_MAX_Z,
    BLUE_MIN_Z,
    COURT_MAX_X,
    COURT_MID_Z,
    COURT_MIN_X,
    COURT_WALL_MAX_Y,
    COURT_WALL_MAX_Z,
    COURT_WALL_MIN_Z,
    DEFAULT_COUNTDOWN_SEC,
    DEFAULT_DISCOVERY_PORT,
    DEFAULT_HTTP_PORT,
    DEFAULT_UDP_PORT,
    DEVICE_TIMEOUT_SEC,
    FIRE_STRUCT,
    FPV_CLIENT_ID_RE,
    FPV_TTL_SEC,
    HEARTBEAT_INTERVAL_SEC,
    HIT_STRUCT,
    KICK_COOLDOWN_SEC,
    MAX_FPV_BYTES,
    MAX_PLAYERS_PER_ROOM,
    MAX_PLAYERS_PER_TEAM,
    MSG_CLIENT_ANNOUNCE,
    MSG_FIRE,
    MSG_HIT,
    MSG_JOIN_ROOM,
    MSG_KICKED,
    MSG_LEAVE_ROOM,
    MSG_LIST_ROOMS,
    MSG_POSE,
    MSG_ROOM_LIST,
    MSG_ROOM_STATE,
    MSG_SWITCH_TEAM,
    PLAYER_TIMEOUT_SEC,
    POSE_STRUCT,
    RED_MAX_Z,
    RED_MIN_Z,
    RESPAWN_DELAY_SEC,
    SPAWN_INVULN_SEC,
    SSE_INTERVAL_SEC,
    STATE_COUNTDOWN,
    STATE_PLAYING,
    STATE_SUMMARY,
    STATE_WAITING,
    SUMMARY_PLAYER_TIMEOUT_SEC,
    TEAM_BLUE,
    TEAM_RED,
    TICK_RATE_HZ,
    ArenaRoom,
    DeviceInfo,
    EnergyOrb,
    FpvSlot,
    ImpactEffect,
    PlayerState,
    RoomRules,
    _safe_float,
    _safe_int,
    clamp,
    default_spawn_pose,
    discover_lan_interfaces,
    encode_client_id_8,
    normalize_client_id,
    quat_from_look_dir,
    quat_from_yaw_pitch,
    quat_mul,
    quat_rotate_vec,
    sanitize_float,
    sanitize_quat,
    sanitize_vec3,
    tick_demo_bots,
    tick_orbs,
)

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

    def _get_or_create_fpv_slot(self, cid: str) -> FpvSlot:
        with self._fpv_lock:
            slot = self._fpv_slots.get(cid)
            if slot is None:
                slot = FpvSlot(cond=threading.Condition())
                self._fpv_slots[cid] = slot
            return slot

    def _matching_fpv_slots(self, cid: str) -> List[FpvSlot]:
        norm_cid = normalize_client_id(cid)
        slots: List[FpvSlot] = []
        seen: Set[int] = set()
        with self._fpv_lock:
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

    def _get_fpv_slot(self, cid: str) -> Optional[FpvSlot]:
        best_slot: Optional[FpvSlot] = None
        best_updated_at = -1.0
        for slot in self._matching_fpv_slots(cid):
            with slot.cond:
                if slot.frame is not None and slot.updated_at >= best_updated_at:
                    best_slot = slot
                    best_updated_at = slot.updated_at
        if best_slot is not None:
            return best_slot
        with self._fpv_lock:
            return self._fpv_slots.get(cid)

    def _get_fpv_meta(self, cid: str, now: float) -> Tuple[bool, float]:
        best_updated_at: Optional[float] = None
        for slot in self._matching_fpv_slots(cid):
            with slot.cond:
                if slot.frame is None or (now - slot.updated_at) > FPV_TTL_SEC:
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
                clean = "".join(ch for ch in str(code).strip() if ch.isalnum())[:8]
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
        with self.lock:
            room = self.rooms.pop(code, None)
            if room is None:
                return False
            for cid, p in list(room.players.items()):
                self.client_room.pop(cid, None)
                self._clear_player_addr(code, p)
                self._sync_device_room_code(cid, "")
            self.log(f"Deleted room {code}")
            return True

    def get_room(self, code: Optional[str] = None) -> Optional[ArenaRoom]:
        with self.lock:
            if code and code in self.rooms:
                return self.rooms[code]
            if not code and self.rooms:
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
        req_code = str(body.get("code") or "").strip()
        raw_team = body.get("team", None)
        req_team = raw_team if (not isinstance(raw_team, bool) and raw_team in (TEAM_BLUE, TEAM_RED)) else None

        with self.lock:
            # Remove from previous room if switching rooms
            prev_code = self.client_room.get(cid)
            if prev_code and prev_code != req_code:
                prev_room = self.rooms.get(prev_code)
                if prev_room is not None:
                    prev_p = prev_room.remove_player(cid)
                    self._clear_player_addr(prev_code, prev_p)
                    self.broadcast_room_state(prev_room)
                self.client_room.pop(cid, None)
                self._sync_device_room_code(cid, "")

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

            player = room.add_or_update_player(cid, name, device, req_team, None, now, is_bot=False)
            if player is not None:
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
                    attacker = cand
            if attacker is None and sender is not None and sender.client_id != victim.client_id:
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
        tick_demo_bots(room, dt, now, on_relay=self._relay_to_others)

    def _tick_orbs(self, room: ArenaRoom, dt: float, now: float) -> bool:
        return tick_orbs(room, dt, now, on_broadcast=self._broadcast_binary)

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

            def _read_json_body(self) -> Dict[str, Any]:
                raw_len = self.headers.get("Content-Length")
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
                raw = self.rfile.read(length)
                if len(raw) != length:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete JSON body", close_conn=True)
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
                    slot = server_ref._get_fpv_slot(cid)
                    frame: Optional[bytes] = None
                    if slot is not None:
                        with slot.cond:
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

                slot = server_ref._get_fpv_slot(cid) or server_ref._get_or_create_fpv_slot(cid)
                last_seq = -1
                try:
                    while not server_ref._stop_event.is_set():
                        frame: Optional[bytes] = None
                        cur_seq = last_seq
                        with slot.cond:
                            slot.cond.wait_for(
                                lambda: (slot.frame is not None and slot.seq != last_seq) or server_ref._stop_event.is_set(),
                                timeout=2.0,
                            )
                            if server_ref._stop_event.is_set():
                                break
                            if slot.frame is not None and slot.seq != last_seq:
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
                    raw_len = self.headers.get("Content-Length")
                    try:
                        if raw_len is None or not str(raw_len).strip():
                            raise ValueError("Missing Content-Length")
                        length = int(str(raw_len).strip())
                    except ValueError:
                        self.close_connection = True
                        self._send_json({"error": "Missing or invalid Content-Length"}, HTTPStatus.BAD_REQUEST)
                        return
                    if length <= 0:
                        self.close_connection = True
                        self._send_json({"error": "Missing or invalid Content-Length"}, HTTPStatus.BAD_REQUEST)
                        return
                    if length > MAX_FPV_BYTES:
                        self.close_connection = True
                        self._send_json({"error": "FPV frame exceeds 256KB limit"}, HTTPStatus.REQUEST_ENTITY_TOO_LARGE)
                        return
                    raw = self.rfile.read(length)
                    if len(raw) != length or len(raw) < 4:
                        self._send_json({"error": "Incomplete FPV payload"}, HTTPStatus.BAD_REQUEST)
                        return
                    if raw[:2] != b"\xff\xd8":
                        self._send_json({"error": "Invalid JPEG data (missing SOI marker)"}, HTTPStatus.BAD_REQUEST)
                        return
                    slot = server_ref._get_or_create_fpv_slot(cid)
                    with slot.cond:
                        slot.frame = raw
                        slot.seq += 1
                        slot.updated_at = time.monotonic()
                        seq = slot.seq
                        slot.cond.notify_all()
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
                    code, action = parts[2], parts[3]
                    now = time.monotonic()
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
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
                    code, pid = parts[2], urllib.parse.unquote(parts[4])
                    target_team = body.get("team", None)
                    if target_team is not None and (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)):
                        self._send_json({"error": "Invalid team"}, HTTPStatus.BAD_REQUEST)
                        return
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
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
                    code = parts[2]
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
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
                    code = parts[2]
                    if not server_ref.delete_room(code):
                        self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self._send_json({"deleted": code})
                    return

                # DELETE /api/rooms/<code>/demo
                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "demo":
                    code = parts[2]
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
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
                    code, pid = parts[2], urllib.parse.unquote(parts[4])
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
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
                        server_ref.broadcast_room_state(room)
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
