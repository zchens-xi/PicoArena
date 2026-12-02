#!/usr/bin/env python3
"""
Automated verification suite for HADO MR Arena V2 Server (UDP + Discovery + HTTP + SSE + Demo Bots).
Zero-dependency Python 3 stdlib unittest.
"""

from __future__ import annotations

import http.client
import json
import math
import re
import socket
import struct
import sys
import time
import unittest
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple

sys.path.insert(0, str(Path(__file__).resolve().parent))
import arena_server as srv


def get_free_udp_port() -> int:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


class UdpTestClient:
    """Helper UDP client speaking exact V2 wire protocol."""

    def __init__(self, server_addr: Tuple[str, int], client_id: str, name: str, device: str = "PICO") -> None:
        self.server_addr = server_addr
        self.client_id = client_id
        self.name = name
        self.device = device
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.settimeout(0.25)

    def close(self) -> None:
        try:
            self.sock.close()
        except OSError:
            pass

    def send_ctrl(self, msg_type: int, payload: Dict[str, Any]) -> None:
        raw = bytes([msg_type]) + json.dumps(payload).encode("utf-8")
        self.sock.sendto(raw, self.server_addr)

    def join(self, code: str, team: Optional[int] = None, manual: Optional[bool] = None) -> None:
        body: Dict[str, Any] = {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "code": code,
        }
        if team is not None:
            body["team"] = team
        if manual is not None:
            body["manual"] = manual
        self.send_ctrl(srv.MSG_JOIN_ROOM, body)

    def leave(self) -> None:
        self.send_ctrl(srv.MSG_LEAVE_ROOM, {"id": self.client_id})

    def switch_team(self, team: Optional[int] = None) -> None:
        body: Dict[str, Any] = {"id": self.client_id}
        if team is not None:
            body["team"] = team
        self.send_ctrl(srv.MSG_SWITCH_TEAM, body)

    def list_rooms(self) -> None:
        self.send_ctrl(srv.MSG_LIST_ROOMS, {"id": self.client_id})

    def announce(
        self,
        app_state: str = "Title",
        room_code: str = "",
        petals: int = 4,
        max_petals: int = 4,
        shield_hp: int = 3,
        max_shield_hp: int = 3,
        anchor_located: bool = False,
        fps: float = 90.0,
        mode: str = "Online",
        role: str = "player",
    ) -> None:
        self.send_ctrl(srv.MSG_CLIENT_ANNOUNCE, {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "appState": app_state,
            "roomCode": room_code,
            "petals": petals,
            "maxPetals": max_petals,
            "shieldHp": shield_hp,
            "maxShieldHp": max_shield_hp,
            "anchorLocated": anchor_located,
            "fps": fps,
            "mode": mode,
            "role": role,
        })

    def send_pose(
        self,
        seq: int,
        head_pos: Tuple[float, float, float],
        head_rot: Tuple[float, float, float, float],
        shield_active: int = 0,
        shield_pos: Tuple[float, float, float] = (0.0, 1.3, 0.5),
        shield_rot: Tuple[float, float, float, float] = (0.0, 0.0, 0.0, 1.0),
        petals: int = 4,
        ko: int = 0,
        slot: int = 255,
    ) -> None:
        pkt = srv.POSE_STRUCT.pack(
            srv.MSG_POSE,
            slot,
            srv.encode_client_id_8(self.client_id),
            seq,
            head_pos[0], head_pos[1], head_pos[2],
            head_rot[0], head_rot[1], head_rot[2], head_rot[3],
            shield_active,
            shield_pos[0], shield_pos[1], shield_pos[2],
            shield_rot[0], shield_rot[1], shield_rot[2], shield_rot[3],
            petals,
            ko,
        )
        self.sock.sendto(pkt, self.server_addr)

    def send_fire(
        self,
        seq: int,
        origin: Tuple[float, float, float],
        direction: Tuple[float, float, float],
        charged: int = 0,
        team: int = 0,
        slot: int = 255,
    ) -> None:
        pkt = srv.FIRE_STRUCT.pack(
            srv.MSG_FIRE,
            slot,
            srv.encode_client_id_8(self.client_id),
            seq,
            origin[0], origin[1], origin[2],
            direction[0], direction[1], direction[2],
            charged,
            team,
        )
        self.sock.sendto(pkt, self.server_addr)

    def send_hit(
        self,
        victim_id: str,
        seq: int,
        damage: int = 1,
        attacker_slot: int = 255,
        reporter_id: Optional[str] = None,
    ) -> None:
        pkt = srv.HIT_STRUCT.pack(
            srv.MSG_HIT,
            attacker_slot,
            srv.encode_client_id_8(victim_id),
            seq,
            damage,
        )
        if reporter_id is not None:
            pkt += srv.encode_client_id_8(reporter_id)
        self.sock.sendto(pkt, self.server_addr)

    def drain(self) -> None:
        self.sock.setblocking(False)
        try:
            while True:
                self.sock.recvfrom(4096)
        except OSError:
            pass
        finally:
            self.sock.settimeout(0.25)

    def recv_type(self, expected_type: int, timeout: float = 1.5) -> bytes:
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            rem = max(0.02, deadline - time.monotonic())
            self.sock.settimeout(min(0.25, rem))
            try:
                data, _ = self.sock.recvfrom(4096)
                if data and data[0] == expected_type:
                    return data
            except socket.timeout:
                continue
        raise AssertionError(f"Timed out waiting for UDP msg type 0x{expected_type:02x}")

    def recv_json(self, expected_type: int, timeout: float = 1.5) -> Dict[str, Any]:
        raw = self.recv_type(expected_type, timeout=timeout)
        return json.loads(raw[1:].decode("utf-8"))

    def expect_no_type(self, unexpected_type: int, duration: float = 0.25) -> None:
        deadline = time.monotonic() + duration
        while time.monotonic() < deadline:
            self.sock.settimeout(0.05)
            try:
                data, _ = self.sock.recvfrom(4096)
                if data and data[0] == unexpected_type:
                    raise AssertionError(f"Received unexpected UDP msg type 0x{unexpected_type:02x}")
            except socket.timeout:
                continue


class TestArenaServerV2(unittest.TestCase):
    def setUp(self) -> None:
        self.discovery_port = get_free_udp_port()
        self.server = srv.ArenaServer(
            host="127.0.0.1",
            http_port=0,
            udp_port=0,
            discovery_port=self.discovery_port,
            default_room="4829",
            quiet=True,
        )
        # Keep discovery broadcasts on loopback during isolated tests
        self.server.broadcast_addrs = ["127.0.0.1"]
        self.server.start()
        self.udp_addr = ("127.0.0.1", self.server.udp_port)
        self.http_port = self.server.http_port
        self.clients: List[UdpTestClient] = []

    def tearDown(self) -> None:
        for c in self.clients:
            c.close()
        self.server.stop()

    def make_client(self, cid: str, name: str, device: str = "PICO") -> UdpTestClient:
        c = UdpTestClient(self.udp_addr, cid, name, device)
        self.clients.append(c)
        return c

    def http_req(self, method: str, path: str, body: Optional[Dict[str, Any]] = None) -> Tuple[int, str, bytes]:
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            headers: Dict[str, str] = {}
            raw_body: Optional[bytes] = None
            if body is not None:
                headers["Content-Type"] = "application/json"
                raw_body = json.dumps(body).encode("utf-8")
            conn.request(method, path, body=raw_body, headers=headers)
            resp = conn.getresponse()
            data = resp.read()
            return resp.status, resp.getheader("Content-Type", ""), data
        finally:
            conn.close()

    def http_req_raw(
        self,
        method: str,
        path: str,
        raw_body: Optional[bytes] = None,
        headers: Optional[Dict[str, str]] = None,
    ) -> Tuple[int, Dict[str, str], bytes]:
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            hdrs = dict(headers or {})
            conn.request(method, path, body=raw_body, headers=hdrs)
            resp = conn.getresponse()
            data = resp.read()
            resp_hdrs = {k.lower(): v for k, v in resp.getheaders()}
            return resp.status, resp_hdrs, data
        finally:
            conn.close()

    # 1. Binary wire layout offsets & sizes
    def test_wire_struct_exact_offsets(self) -> None:
        self.assertEqual(srv.POSE_STRUCT.size, 76)
        self.assertEqual(srv.FIRE_STRUCT.size, 40)
        self.assertEqual(srv.HIT_STRUCT.size, 18)

        pose_pkt = srv.POSE_STRUCT.pack(
            0x01, 2, b"abcd1234", 42,
            1.5, 1.62, -0.5,
            0.1, 0.2, 0.3, 0.9,
            1,
            1.5, 1.4, 0.2,
            0.0, 0.707, 0.0, 0.707,
            3, 7,
        )
        self.assertEqual(pose_pkt[0], 0x01)
        self.assertEqual(pose_pkt[1], 2)
        self.assertEqual(pose_pkt[2:10], b"abcd1234")
        self.assertEqual(struct.unpack_from("<i", pose_pkt, 10)[0], 42)
        self.assertAlmostEqual(struct.unpack_from("<f", pose_pkt, 14)[0], 1.5, places=5)
        self.assertAlmostEqual(struct.unpack_from("<f", pose_pkt, 26)[0], 0.1, places=5)
        self.assertEqual(pose_pkt[42], 1)
        self.assertAlmostEqual(struct.unpack_from("<f", pose_pkt, 43)[0], 1.5, places=5)
        self.assertAlmostEqual(struct.unpack_from("<f", pose_pkt, 55)[0], 0.0, places=5)
        self.assertEqual(pose_pkt[71], 3)
        self.assertEqual(struct.unpack_from("<i", pose_pkt, 72)[0], 7)

        fire_pkt = srv.FIRE_STRUCT.pack(0x02, 4, b"efgh5678", 99, 1.0, 1.5, 3.0, 0.0, 0.0, -1.0, 1, 1)
        self.assertEqual(fire_pkt[0], 0x02)
        self.assertEqual(fire_pkt[1], 4)
        self.assertEqual(fire_pkt[2:10], b"efgh5678")
        self.assertEqual(struct.unpack_from("<i", fire_pkt, 10)[0], 99)
        self.assertEqual(fire_pkt[38], 1)
        self.assertEqual(fire_pkt[39], 1)

        hit_pkt = srv.HIT_STRUCT.pack(0x03, 0, b"vict0001", 77, 2)
        self.assertEqual(hit_pkt[0], 0x03)
        self.assertEqual(hit_pkt[1], 0)
        self.assertEqual(hit_pkt[2:10], b"vict0001")
        self.assertEqual(struct.unpack_from("<i", hit_pkt, 10)[0], 77)
        self.assertEqual(struct.unpack_from("<i", hit_pkt, 14)[0], 2)

    # 2. LAN Discovery Beacon V2
    def test_discovery_beacon_v2(self) -> None:
        status, _, _ = self.http_req("POST", "/api/rooms", {"code": "1024", "rules": {"maxPetals": 6, "duration": 60}})
        self.assertEqual(status, 201)

        listener = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        listener.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        listener.bind(("127.0.0.1", self.discovery_port))
        listener.settimeout(2.2)
        try:
            data, _ = listener.recvfrom(2048)
        finally:
            listener.close()

        text = data.decode("utf-8")
        parts = text.split("|")
        self.assertEqual(len(parts), 4)
        self.assertEqual(parts[0], "PICO_SRV_V2")
        self.assertEqual(int(parts[1]), self.server.udp_port)
        self.assertEqual(int(parts[2]), self.http_port)
        entries = set(parts[3].split(";"))
        self.assertIn("4829:0:6:4:80:WAITING", entries)
        self.assertIn("1024:0:6:6:60:WAITING", entries)

    # 3. UDP Control Flow: LIST_ROOMS, JOIN_ROOM (3v3 auto-balance + cap), SWITCH_TEAM, LEAVE_ROOM
    def test_udp_control_and_3v3_roster(self) -> None:
        c0 = self.make_client("pico0001", "PICO-1", "PICO")
        c0.list_rooms()
        rlist = c0.recv_json(srv.MSG_ROOM_LIST)
        self.assertIn("rooms", rlist)
        self.assertEqual(rlist["rooms"][0]["code"], "4829")
        self.assertEqual(rlist["rooms"][0]["max"], 6)
        self.assertEqual(rlist["rooms"][0]["maxPetals"], 4)
        self.assertEqual(rlist["rooms"][0]["duration"], 80)

        # Join 6 players with omitted team -> auto-balances 3 Blue (0,1,2) and 3 Red (3,4,5)
        clients = [c0]
        for i in range(1, 6):
            dev = "PICO" if i % 2 == 0 else "PC"
            clients.append(self.make_client(f"ply0000{i}", f"Player-{i}", dev))

        last_state: Dict[str, Any] = {}
        for c in clients:
            c.join("4829")
            last_state = c.recv_json(srv.MSG_ROOM_STATE)

        self.assertEqual(last_state["code"], "4829")
        self.assertEqual(len(last_state["players"]), 6)
        blue_slots = sorted(p["slot"] for p in last_state["players"] if p["team"] == 0)
        red_slots = sorted(p["slot"] for p in last_state["players"] if p["team"] == 1)
        self.assertEqual(blue_slots, [0, 1, 2])
        self.assertEqual(red_slots, [3, 4, 5])

        # 7th player cannot exceed 6-player 3v3 limit
        c_extra = self.make_client("extra007", "Spectator", "PC")
        c_extra.join("4829")
        full_state = c_extra.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(len(full_state["players"]), 6)
        self.assertFalse(any(p["id"] == "extra007" for p in full_state["players"]))

        # Leave one Red player, then Blue player c0 switches to Red
        red_player = next(p for p in last_state["players"] if p["team"] == 1)
        red_client = next(c for c in clients if c.client_id == red_player["id"])
        c0.drain()
        red_client.leave()
        st_after_leave = c0.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(len(st_after_leave["players"]), 5)

        c0.drain()
        c0.switch_team(1)
        st_after_switch = c0.recv_json(srv.MSG_ROOM_STATE)
        p0 = next(p for p in st_after_switch["players"] if p["id"] == "pico0001")
        self.assertEqual(p0["team"], 1)
        self.assertIn(p0["slot"], (3, 4, 5))

    # 4. 60Hz POSE & FIRE Relay + Deduplication + NaN Safety
    def test_pose_fire_relay_dedup_and_nan_safety(self) -> None:
        c1 = self.make_client("blue0001", "PICO-Blue", "PICO")
        c2 = self.make_client("red00001", "PC-Red", "PC")
        c1.join("4829", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("4829", team=1)
        c2.recv_json(srv.MSG_ROOM_STATE)
        c1.drain()
        c2.drain()

        # Client 1 sends POSE with slot=255 -> Server fills slot=0 and relays to c2 only
        q = (0.0, 0.3827, 0.0, 0.9239)
        c1.send_pose(
            seq=10,
            head_pos=(0.45, 1.65, -0.35),
            head_rot=q,
            shield_active=1,
            shield_pos=(0.45, 1.45, 0.45),
            shield_rot=q,
            petals=4,
            ko=0,
            slot=255,
        )
        relayed = c2.recv_type(srv.MSG_POSE)
        self.assertEqual(len(relayed), 76)
        unpacked = srv.POSE_STRUCT.unpack(relayed)
        self.assertEqual(unpacked[0], srv.MSG_POSE)
        self.assertEqual(unpacked[1], 0)  # Server filled slot=0!
        self.assertEqual(unpacked[2], b"blue0001")
        self.assertEqual(unpacked[3], 10)
        self.assertAlmostEqual(unpacked[4], 0.45, places=4)
        self.assertAlmostEqual(unpacked[8], 0.3827, places=3)
        self.assertEqual(unpacked[11], 1)  # shieldActive
        # Sender must not receive its own pose echo
        c1.expect_no_type(srv.MSG_POSE, duration=0.15)

        # Out-of-order stale pose seq=5 is dropped
        c1.send_pose(seq=5, head_pos=(9.0, 9.0, 9.0), head_rot=(0, 0, 0, 1))
        c2.expect_no_type(srv.MSG_POSE, duration=0.15)

        # NaN pose is sanitized so JSON /api/state never breaks
        c1.send_pose(seq=11, head_pos=(float("nan"), 1.6, 0.0), head_rot=(float("nan"), 0.0, 0.0, 0.0))
        c2.recv_type(srv.MSG_POSE)
        st, _, raw = self.http_req("GET", "/api/state?code=4829")
        self.assertEqual(st, 200)
        snap = json.loads(raw.decode("utf-8"))
        p1_snap = next(p for p in snap["players"] if p["id"] == "blue0001")
        self.assertTrue(all(math.isfinite(x) for x in p1_snap["headPos"]))
        self.assertTrue(all(math.isfinite(x) for x in p1_snap["headRot"]))

        # Client 1 sends FIRE twice with identical seq (UDP reliability duplicate) -> relayed once + 1 orb
        c1.send_fire(seq=55, origin=(0.5, 1.5, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=1, slot=255)
        c1.send_fire(seq=55, origin=(0.5, 1.5, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=1, slot=255)
        fire_pkt = c2.recv_type(srv.MSG_FIRE)
        self.assertEqual(len(fire_pkt), 40)
        fu = srv.FIRE_STRUCT.unpack(fire_pkt)
        self.assertEqual(fu[1], 0)          # authoritative slot
        self.assertEqual(fu[2], b"blue0001")
        self.assertEqual(fu[3], 55)
        self.assertEqual(fu[10], 1)         # charged
        self.assertEqual(fu[11], 0)         # authoritative team=0 (overwrote forged team=1)
        c2.expect_no_type(srv.MSG_FIRE, duration=0.15)

        _, _, raw_orbs = self.http_req("GET", "/api/state?code=4829")
        orbs = json.loads(raw_orbs.decode("utf-8"))["orbs"]
        self.assertEqual(len(orbs), 1)
        self.assertTrue(orbs[0]["charged"])

    # 5. Authoritative HIT, Deduplication, K.O. & Match Victory
    def test_authoritative_hit_ko_and_win(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "7777",
            "rules": {"maxPetals": 2, "shieldHp": 3, "duration": 60, "orbSpeed": 18, "winKo": 3},
        })
        self.assertEqual(st, 201)

        c1 = self.make_client("atk00001", "PICO-Atk", "PICO")
        c2 = self.make_client("vic00001", "PC-Vic", "PC")
        c1.join("7777", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("7777", team=1)
        c2.recv_json(srv.MSG_ROOM_STATE)

        # Start immediately (countdown=0)
        st, _, _ = self.http_req("POST", "/api/rooms/7777/start", {"countdown": 0})
        self.assertEqual(st, 200)
        c1.drain()
        c2.drain()

        # Send HIT damage=1 twice with same seq -> deduplicated to 1 damage (petals 2 -> 1)
        c1.send_hit("vic00001", seq=101, damage=1, attacker_slot=255)
        c1.send_hit("vic00001", seq=101, damage=1, attacker_slot=255)
        hit_pkt = c2.recv_type(srv.MSG_HIT)
        self.assertEqual(len(hit_pkt), 18)
        hu = srv.HIT_STRUCT.unpack(hit_pkt)
        self.assertEqual(hu[1], 0)          # authoritative attackerSlot
        self.assertEqual(hu[2], b"vic00001")
        self.assertEqual(hu[3], 101)
        self.assertEqual(hu[4], 1)

        state1 = c2.recv_json(srv.MSG_ROOM_STATE)
        vic1 = next(p for p in state1["players"] if p["id"] == "vic00001")
        self.assertEqual(vic1["petals"], 1)
        self.assertTrue(vic1["alive"])
        self.assertEqual(state1["blueScore"], 0)

        # Second HIT -> K.O.!
        c2.drain()
        c1.send_hit("vic00001", seq=102, damage=1)
        state2 = c2.recv_json(srv.MSG_ROOM_STATE)
        vic2 = next(p for p in state2["players"] if p["id"] == "vic00001")
        atk2 = next(p for p in state2["players"] if p["id"] == "atk00001")
        self.assertEqual(vic2["petals"], 0)
        self.assertFalse(vic2["alive"])
        self.assertEqual(atk2["ko"], 1)
        self.assertEqual(state2["blueScore"], 1)
        self.assertEqual(state2["state"], "PLAYING")

        # Fast-forward respawn twice to reach winKo=3 -> SUMMARY winner=0 (Blue)
        with self.server.lock:
            room = self.server.rooms["7777"]
            room.players["vic00001"].alive = True
            room.players["vic00001"].petals = 2
        c2.drain()
        c1.send_hit("vic00001", seq=103, damage=2)
        state3 = c2.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(state3["blueScore"], 2)
        self.assertFalse(next(p for p in state3["players"] if p["id"] == "vic00001")["alive"])

        with self.server.lock:
            room.players["vic00001"].alive = True
            room.players["vic00001"].petals = 2
        c2.drain()
        c1.send_hit("vic00001", seq=104, damage=2)
        state_win = c2.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(state_win["blueScore"], 3)
        self.assertEqual(state_win["state"], "SUMMARY")
        self.assertEqual(state_win["winner"], 0)

    # 6. HTTP REST, Rules Clamping, Countdown -> Playing, Reset, Zero-CDN Dashboard
    def test_http_console_rules_countdown_and_zero_cdn(self) -> None:
        st, ctype, html_bytes = self.http_req("GET", "/")
        self.assertEqual(st, 200)
        self.assertIn("text/html", ctype)
        html = html_bytes.decode("utf-8")
        self.assertIn("spectatorCanvas", html)
        self.assertIn("监控", html)
        # Strictly verify ZERO external CDN URLs or remote scripts/stylesheets
        self.assertIsNone(re.search(r"https?://", html), "dashboard.html must not contain external URLs/CDNs!")

        # Rules clamping check
        st, _, raw = self.http_req("POST", "/api/rooms", {
            "code": "9001",
            "rules": {"maxPetals": 99, "shieldHp": 0, "duration": 5, "orbSpeed": 99, "winKo": 1},
        })
        self.assertEqual(st, 201)
        created = json.loads(raw.decode("utf-8"))
        self.assertEqual(created["rules"], {
            "maxPetals": 8, "shieldHp": 1, "duration": 30, "orbSpeed": 24.0, "winKo": 3,
        })

        # Countdown -> Playing transition
        st, _, raw_start = self.http_req("POST", "/api/rooms/9001/start", {"countdown": 0.25})
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw_start.decode("utf-8"))["state"], "COUNTDOWN")
        time.sleep(0.45)
        st, _, raw_play = self.http_req("GET", "/api/state?code=9001")
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw_play.decode("utf-8"))["state"], "PLAYING")

        # Reset -> WAITING
        st, _, raw_reset = self.http_req("POST", "/api/rooms/9001/reset", {})
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw_reset.decode("utf-8"))["state"], "WAITING")

        # Delete room
        st, _, _ = self.http_req("DELETE", "/api/rooms/9001")
        self.assertEqual(st, 200)

    # 7. Demo Bot 3v3 Simulation + 30fps SSE Stream
    def test_sse_stream_and_demo_bots(self) -> None:
        st, _, raw = self.http_req("POST", "/api/rooms/4829/demo", {"fill": True, "autoStart": True, "countdown": 0})
        self.assertEqual(st, 200)
        snap = json.loads(raw.decode("utf-8"))
        self.assertEqual(snap["spawned"], 6)
        self.assertEqual(len(snap["players"]), 6)
        self.assertEqual(snap["state"], "PLAYING")

        # Verify SSE stream emits live 30fps JSON frames cleanly
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        frames: List[Dict[str, Any]] = []
        try:
            conn.request("GET", "/api/stream?code=4829")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)
            self.assertIn("text/event-stream", resp.getheader("Content-Type", ""))
            while len(frames) < 5:
                line = resp.readline().decode("utf-8")
                if line.startswith("data: "):
                    frames.append(json.loads(line[6:].strip()))
        finally:
            conn.close()

        self.assertEqual(len(frames), 5)
        # Verify demo bots actually move between frame 0 and frame 4 and maintain unit quaternions
        p0_first = frames[0]["players"][0]
        p0_last = frames[-1]["players"][0]
        self.assertNotEqual(p0_first["headPos"], p0_last["headPos"])
        q = p0_last["headRot"]
        q_norm = math.sqrt(q[0] ** 2 + q[1] ** 2 + q[2] ** 2 + q[3] ** 2)
        self.assertAlmostEqual(q_norm, 1.0, places=2)

        # Clear demo bots
        st, _, raw_clear = self.http_req("DELETE", "/api/rooms/4829/demo")
        self.assertEqual(st, 200)
        cleared = json.loads(raw_clear.decode("utf-8"))
        self.assertEqual(cleared["removed"], 6)
        self.assertEqual(len(cleared["players"]), 0)

    # 8. Victim-self-reported MSG_HIT (attacker_slot resolution) + 1.5s Spawn Invulnerability
    def test_victim_self_reported_hit_and_spawn_invulnerability(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8811",
            "rules": {"maxPetals": 2, "shieldHp": 3, "duration": 80, "orbSpeed": 16, "winKo": 5},
        })
        self.assertEqual(st, 201)

        c1 = self.make_client("atk00002", "PICO-Blue", "PICO")
        c2 = self.make_client("vic00002", "PICO-Red", "PICO")
        c1.join("8811", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("8811", team=1)
        c2.recv_json(srv.MSG_ROOM_STATE)

        st, _, _ = self.http_req("POST", "/api/rooms/8811/start", {"countdown": 0})
        self.assertEqual(st, 200)
        c1.drain()
        c2.drain()

        # Victim c2 self-reports getting hit by attacker at slot 0 (sent twice for dedup)
        c2.send_hit("vic00002", seq=201, damage=2, attacker_slot=0)
        c2.send_hit("vic00002", seq=201, damage=2, attacker_slot=0)
        hit_pkt = c1.recv_type(srv.MSG_HIT)
        self.assertEqual(len(hit_pkt), 18)
        hu = srv.HIT_STRUCT.unpack(hit_pkt)
        self.assertEqual(hu[1], 0)          # resolved attackerSlot == c1 (Blue slot 0), NOT victim slot 3!
        self.assertEqual(hu[2], b"vic00002")
        self.assertEqual(hu[3], 201)
        self.assertEqual(hu[4], 2)

        state_ko = c1.recv_json(srv.MSG_ROOM_STATE)
        atk_p = next(p for p in state_ko["players"] if p["id"] == "atk00002")
        vic_p = next(p for p in state_ko["players"] if p["id"] == "vic00002")
        self.assertEqual(atk_p["ko"], 1)
        self.assertEqual(state_ko["blueScore"], 1)
        self.assertEqual(state_ko["redScore"], 0)
        self.assertFalse(vic_p["alive"])
        self.assertEqual(vic_p["petals"], 0)

        # Trigger real _tick_room respawn path -> sets invuln_until = now + 1.5s
        c1.drain()
        c2.drain()
        with self.server.lock:
            self.server.rooms["8811"].players["vic00002"].respawn_at = time.monotonic() - 0.01

        # Wait for respawn ROOM_STATE broadcast
        deadline = time.monotonic() + 1.5
        respawned = False
        while time.monotonic() < deadline:
            rs = c2.recv_json(srv.MSG_ROOM_STATE, timeout=0.5)
            vp = next(p for p in rs["players"] if p["id"] == "vic00002")
            if vp["alive"] and vp["petals"] == 2:
                respawned = True
                break
        self.assertTrue(respawned, "Victim did not respawn via _tick_room")

        # Verify /api/state exposes active spawn invulnerability
        st, _, raw = self.http_req("GET", "/api/state?code=8811")
        self.assertEqual(st, 200)
        snap_inv = json.loads(raw.decode("utf-8"))
        vic_snap = next(p for p in snap_inv["players"] if p["id"] == "vic00002")
        self.assertTrue(vic_snap["invuln"])
        self.assertGreater(vic_snap["invulnIn"], 0.8)

        # Hits during 1.5s spawn invulnerability must be completely blocked (both victim-reported & attacker-reported)
        c1.drain()
        c2.drain()
        c2.send_hit("vic00002", seq=202, damage=1, attacker_slot=0)
        c1.send_hit("vic00002", seq=203, damage=1, attacker_slot=0)
        c1.expect_no_type(srv.MSG_HIT, duration=0.25)

        st, _, raw2 = self.http_req("GET", "/api/state?code=8811")
        vic_still = next(p for p in json.loads(raw2.decode("utf-8"))["players"] if p["id"] == "vic00002")
        self.assertEqual(vic_still["petals"], 2)
        self.assertTrue(vic_still["alive"])

        # Wait out remainder of 1.5s spawn invulnerability -> subsequent hit MUST deal damage
        time.sleep(1.45)
        c1.drain()
        c2.send_hit("vic00002", seq=204, damage=1, attacker_slot=0)
        hit_after = c1.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_after)[3], 204)
        state_after = c1.recv_json(srv.MSG_ROOM_STATE)
        vic_after = next(p for p in state_after["players"] if p["id"] == "vic00002")
        self.assertEqual(vic_after["petals"], 1)

    # 9. Pose Gap & Freshness Telemetry in Spectator State + Dashboard Pill
    def test_pose_gap_and_freshness_telemetry(self) -> None:
        c1 = self.make_client("tel00001", "PICO-Tel", "PICO")
        c1.join("4829", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)

        c1.send_pose(seq=1, head_pos=(0.0, 1.6, 0.0), head_rot=(0.0, 0.0, 0.0, 1.0))
        time.sleep(0.045)
        c1.send_pose(seq=2, head_pos=(0.1, 1.6, 0.0), head_rot=(0.0, 0.0, 0.0, 1.0))
        time.sleep(0.03)

        st, _, raw = self.http_req("GET", "/api/state?code=4829")
        self.assertEqual(st, 200)
        snap = json.loads(raw.decode("utf-8"))
        p = next(pl for pl in snap["players"] if pl["id"] == "tel00001")
        self.assertEqual(p["freshness"], "LIVE")
        self.assertGreater(p["lastPoseGapMs"], 15.0)
        self.assertLess(p["lastPoseGapMs"], 250.0)
        self.assertLess(p["lastSeenMs"], 500.0)

        st, _, html_bytes = self.http_req("GET", "/")
        self.assertEqual(st, 200)
        html = html_bytes.decode("utf-8")
        self.assertIn("net-pill", html)
        self.assertIn("lastPoseGapMs", html)

    # 10. Pre-room LAN Device Auto-Discovery (0x14) + /api/devices + SSE devices + 10s TTL
    def test_client_announce_pre_room_discovery_and_ttl(self) -> None:
        c_pico = self.make_client("dev00001", "PICO-Alpha", "PICO")
        c_dir = self.make_client("dir00001", "PC-Director", "PC")

        c_pico.announce(
            app_state="PracticeSetup",
            room_code="",
            petals=4,
            max_petals=4,
            shield_hp=2,
            max_shield_hp=3,
            anchor_located=True,
            fps=89.6,
            mode="Practice",
            role="player",
        )
        c_dir.announce(
            app_state="Monitor",
            room_code="",
            petals=0,
            max_petals=4,
            shield_hp=0,
            max_shield_hp=3,
            anchor_located=False,
            fps=60.0,
            mode="Director",
            role="director",
        )

        # Wait briefly for UDP recv thread
        deadline = time.monotonic() + 1.5
        devices: List[Dict[str, Any]] = []
        while time.monotonic() < deadline:
            st, _, raw = self.http_req("GET", "/api/devices")
            self.assertEqual(st, 200)
            devices = json.loads(raw.decode("utf-8"))["devices"]
            if len(devices) == 2:
                break
            time.sleep(0.03)

        self.assertEqual(len(devices), 2)
        d_pico = next(d for d in devices if d["id"] == "dev00001")
        d_dir = next(d for d in devices if d["id"] == "dir00001")
        self.assertEqual(d_pico["ip"], "127.0.0.1")
        self.assertEqual(d_pico["name"], "PICO-Alpha")
        self.assertEqual(d_pico["appState"], "PracticeSetup")
        self.assertEqual(d_pico["shieldHp"], 2)
        self.assertEqual(d_pico["maxShieldHp"], 3)
        self.assertTrue(d_pico["anchorLocated"])
        self.assertAlmostEqual(d_pico["fps"], 89.6, places=1)
        self.assertEqual(d_pico["role"], "player")
        self.assertFalse(d_pico["hasFpv"])
        self.assertEqual(d_pico["fpvUpdatedMs"], 0.0)
        self.assertEqual(d_dir["role"], "director")

        # SSE emits devices both in an active room and when no_room
        for stream_path, expect_no_room in [("/api/stream?code=4829", False), ("/api/stream?code=NONE99", True)]:
            conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
            try:
                conn.request("GET", stream_path)
                resp = conn.getresponse()
                self.assertEqual(resp.status, 200)
                line = resp.readline().decode("utf-8")
                while not line.startswith("data: "):
                    line = resp.readline().decode("utf-8")
                payload = json.loads(line[6:].strip())
                if expect_no_room:
                    self.assertEqual(payload.get("error"), "no_room")
                self.assertEqual(len(payload["devices"]), 2)
            finally:
                conn.close()

        # Joining and leaving syncs devices[cid].roomCode
        c_pico.join("4829", team=0)
        c_pico.recv_json(srv.MSG_ROOM_STATE)
        _, _, raw = self.http_req("GET", "/api/devices")
        d_joined = next(d for d in json.loads(raw.decode("utf-8"))["devices"] if d["id"] == "dev00001")
        self.assertEqual(d_joined["roomCode"], "4829")

        c_pico.leave()
        time.sleep(0.05)
        _, _, raw = self.http_req("GET", "/api/devices")
        d_left = next(d for d in json.loads(raw.decode("utf-8"))["devices"] if d["id"] == "dev00001")
        self.assertEqual(d_left["roomCode"], "")

        # 10s TTL pruning removes expired device
        with self.server.lock:
            self.server.devices["dir00001"].last_seen = time.monotonic() - (srv.DEVICE_TIMEOUT_SEC + 0.5)
        _, _, raw = self.http_req("GET", "/api/devices")
        ids_after = [d["id"] for d in json.loads(raw.decode("utf-8"))["devices"]]
        self.assertNotIn("dir00001", ids_after)
        self.assertIn("dev00001", ids_after)

    # 11. Real FPV Ingestion, Validation, JPEG Snapshot & Live Multi-Frame MJPEG Stream
    def test_fpv_upload_jpeg_and_mjpeg_stream(self) -> None:
        cid = "fpv00001"
        c_pico = self.make_client(cid, "PICO-FPV", "PICO")
        c_pico.announce(app_state="Playing", room_code="4829")
        c_pico.join("4829", team=0)
        c_pico.recv_json(srv.MSG_ROOM_STATE)

        # 404 before any frame uploaded
        st, _, _ = self.http_req("GET", f"/api/fpv/{cid}.jpg")
        self.assertEqual(st, 404)

        # Validation: invalid client_id, wrong Content-Type, missing/0 Content-Length, >256KB -> 413, non-JPEG -> 400
        st, _, _ = self.http_req_raw("POST", "/api/fpv/bad$id!", b"\xff\xd8\xff\xd9", {"Content-Type": "image/jpeg"})
        self.assertEqual(st, 400)
        st, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", b"\xff\xd8\xff\xd9", {"Content-Type": "text/plain"})
        self.assertEqual(st, 400)
        st, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", b"", {"Content-Type": "image/jpeg", "Content-Length": "0"})
        self.assertEqual(st, 400)
        st, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", b"NOTJPEG", {"Content-Type": "image/jpeg"})
        self.assertEqual(st, 400)
        oversize = b"\xff\xd8" + (b"\x00" * (srv.MAX_FPV_BYTES + 1))
        st, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", oversize, {"Content-Type": "image/jpeg"})
        self.assertEqual(st, 413)

        # Upload valid JPEG frame 1
        frame1 = b"\xff\xd8\xff\xe0\x00\x10JFIF_FRAME_1\xff\xd9"
        st, _, raw = self.http_req_raw("POST", f"/api/fpv/{cid}", frame1, {"Content-Type": "image/jpeg"})
        self.assertEqual(st, 200)
        meta1 = json.loads(raw.decode("utf-8"))
        self.assertTrue(meta1["ok"])
        self.assertEqual(meta1["seq"], 1)

        # GET .jpg returns exact JPEG with no-store
        st, hdrs, jpg_bytes = self.http_req_raw("GET", f"/api/fpv/{cid}.jpg")
        self.assertEqual(st, 200)
        self.assertEqual(hdrs.get("content-type"), "image/jpeg")
        self.assertIn("no-store", hdrs.get("cache-control", ""))
        self.assertEqual(jpg_bytes, frame1)

        # Both /api/devices and /api/state reflect hasFpv=True
        _, _, dev_raw = self.http_req("GET", "/api/devices")
        dev = next(d for d in json.loads(dev_raw.decode("utf-8"))["devices"] if d["id"] == cid)
        self.assertTrue(dev["hasFpv"])
        self.assertGreaterEqual(dev["fpvUpdatedMs"], 0.0)

        _, _, st_raw = self.http_req("GET", "/api/state?code=4829")
        pl = next(p for p in json.loads(st_raw.decode("utf-8"))["players"] if p["id"] == cid)
        self.assertTrue(pl["hasFpv"])
        self.assertGreaterEqual(pl["fpvUpdatedMs"], 0.0)

        # Live MJPEG stream delivers initial frame1 and subsequent frame2
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request("GET", f"/api/fpv/{cid}.mjpg")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)
            self.assertIn("multipart/x-mixed-replace", resp.getheader("Content-Type", ""))

            def read_mjpeg_part() -> bytes:
                boundary = resp.readline()
                while boundary and boundary.strip() != b"--frame":
                    boundary = resp.readline()
                self.assertEqual(boundary.strip(), b"--frame")
                content_len = 0
                while True:
                    hdr_line = resp.readline()
                    if not hdr_line or hdr_line in (b"\r\n", b"\n"):
                        break
                    if hdr_line.lower().startswith(b"content-length:"):
                        content_len = int(hdr_line.split(b":", 1)[1].strip())
                payload = resp.read(content_len)
                resp.readline()  # trailing \r\n
                return payload

            got1 = read_mjpeg_part()
            self.assertEqual(got1, frame1)

            frame2 = b"\xff\xd8\xff\xe0\x00\x10JFIF_FRAME_2_UPDATED\xff\xd9"
            st2, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame2, {"Content-Type": "image/jpeg"})
            self.assertEqual(st2, 200)

            got2 = read_mjpeg_part()
            self.assertEqual(got2, frame2)
        finally:
            conn.close()

    # 12. Director Non-Player Room Creation & Match Management
    def test_director_room_management_without_joining(self) -> None:
        st, _, raw = self.http_req("POST", "/api/rooms", {
            "code": "DIR01",
            "demoCount": 2,
            "rules": {"maxPetals": 5, "shieldHp": 4, "duration": 90, "orbSpeed": 18, "winKo": 6},
        })
        self.assertEqual(st, 201)
        created = json.loads(raw.decode("utf-8"))
        self.assertEqual(created["code"], "DIR01")
        self.assertEqual(len(created["players"]), 2)
        self.assertTrue(all(p["isBot"] for p in created["players"]))

        st, _, raw_patch = self.http_req("PATCH", "/api/rooms/DIR01/rules", {"maxPetals": 6, "winKo": 7})
        self.assertEqual(st, 200)
        patched = json.loads(raw_patch.decode("utf-8"))
        self.assertEqual(patched["rules"]["maxPetals"], 6)
        self.assertEqual(patched["rules"]["winKo"], 7)

        st, _, raw_start = self.http_req("POST", "/api/rooms/DIR01/start", {"countdown": 0})
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw_start.decode("utf-8"))["state"], "PLAYING")

        bot0 = created["players"][0]["id"]
        bot0_team = created["players"][0]["team"]
        st, _, raw_sw = self.http_req("POST", f"/api/rooms/DIR01/players/{bot0}/switch", {"team": 1 - bot0_team})
        self.assertEqual(st, 200)
        sw_pl = next(p for p in json.loads(raw_sw.decode("utf-8"))["players"] if p["id"] == bot0)
        self.assertEqual(sw_pl["team"], 1 - bot0_team)

        st, _, raw_reset = self.http_req("POST", "/api/rooms/DIR01/reset", {})
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw_reset.decode("utf-8"))["state"], "WAITING")

        st, _, raw_kick = self.http_req("DELETE", f"/api/rooms/DIR01/players/{bot0}")
        self.assertEqual(st, 200)
        self.assertEqual(len(json.loads(raw_kick.decode("utf-8"))["players"]), 1)

        st, _, _ = self.http_req("DELETE", "/api/rooms/DIR01")
        self.assertEqual(st, 200)

    # 13. Reconnect & Switch Team from New UDP Port Cleans Stale addr_room
    def test_reconnect_new_port_cleans_stale_addr_room(self) -> None:
        c_old = self.make_client("rec00001", "Reconn", "PICO")
        c_old.join("4829", team=0)
        c_old.recv_json(srv.MSG_ROOM_STATE)
        old_addr = c_old.sock.getsockname()
        with self.server.lock:
            self.assertEqual(self.server.addr_room.get(old_addr), ("4829", "rec00001"))

        # Reconnect same client_id from new UDP socket/port
        c_new = self.make_client("rec00001", "Reconn", "PICO")
        c_new.join("4829", team=0)
        c_new.recv_json(srv.MSG_ROOM_STATE)
        new_addr = c_new.sock.getsockname()
        self.assertNotEqual(old_addr, new_addr)
        with self.server.lock:
            self.assertNotIn(old_addr, self.server.addr_room)
            self.assertEqual(self.server.addr_room.get(new_addr), ("4829", "rec00001"))

        # Switch team from third UDP port cleans previous addr_room
        c_sw = self.make_client("rec00001", "Reconn", "PICO")
        c_sw.switch_team(1)
        c_sw.recv_json(srv.MSG_ROOM_STATE)
        sw_addr = c_sw.sock.getsockname()
        with self.server.lock:
            self.assertNotIn(new_addr, self.server.addr_room)
            self.assertEqual(self.server.addr_room.get(sw_addr), ("4829", "rec00001"))

    # 14. STATE_SUMMARY Extended 45s Timeout & 0x14 Keepalive
    def test_summary_state_extended_timeout_cleanup(self) -> None:
        c1 = self.make_client("sum00001", "SummaryGuy", "PICO")
        c1.announce(app_state="Playing", room_code="4829")
        c1.join("4829", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)

        with self.server.lock:
            room = self.server.rooms["4829"]
            room.finish_match()
            self.assertEqual(room.state, srv.STATE_SUMMARY)
            # Beyond PLAYER_TIMEOUT_SEC (18s) but below SUMMARY_PLAYER_TIMEOUT_SEC (45s) -> MUST survive
            room.players["sum00001"].last_seen = time.monotonic() - (srv.PLAYER_TIMEOUT_SEC + 3.0)
            self.server._tick_room(room, 0.033, time.monotonic())
            self.assertIn("sum00001", room.players)

        # Sending 0x14 refreshes player.last_seen
        c1.announce(app_state="Summary", room_code="4829")
        time.sleep(0.05)
        with self.server.lock:
            age = time.monotonic() - self.server.rooms["4829"].players["sum00001"].last_seen
            self.assertLess(age, 1.0)

        # Beyond SUMMARY_PLAYER_TIMEOUT_SEC (45s) -> MUST clean up completely
        with self.server.lock:
            room = self.server.rooms["4829"]
            room.players["sum00001"].last_seen = time.monotonic() - (srv.SUMMARY_PLAYER_TIMEOUT_SEC + 1.0)
            self.server._tick_room(room, 0.033, time.monotonic())
            self.assertNotIn("sum00001", room.players)
            self.assertNotIn("sum00001", self.server.client_room)
            self.assertEqual(self.server.devices["sum00001"].room_code, "")

    # 15. HTTP Input Validation Returns 400 (Never 500)
    def test_http_demo_and_input_validation_400(self) -> None:
        bad_demo_bodies = [
            {"count": "abc"},
            {"count": True},
            {"count": 0},
            {"count": -2},
            {"count": 1.5},
            {"fill": "yes"},
            {"team": 99},
            {"team": True},
            {"autoStart": True, "countdown": "nan"},
            {"autoStart": True, "countdown": -1.0},
            {"autoStart": True, "countdown": True},
        ]
        for body in bad_demo_bodies:
            st, _, raw = self.http_req("POST", "/api/rooms/4829/demo", body)
            self.assertEqual(st, 400, f"Expected 400 for /demo {body}, got {st}: {raw}")

        for body in [{"countdown": "abc"}, {"countdown": -1}, {"countdown": True}]:
            st, _, _ = self.http_req("POST", "/api/rooms/4829/start", body)
            self.assertEqual(st, 400, f"Expected 400 for /start {body}")

        for body in [{"team": 2}, {"team": True}]:
            st, _, _ = self.http_req("POST", "/api/rooms/4829/players/p1/switch", body)
            self.assertEqual(st, 400)

        for body in [{"demoCount": -1}, {"demoCount": True}, {"demoCount": "two"}]:
            st, _, _ = self.http_req("POST", "/api/rooms", body)
            self.assertEqual(st, 400)

        st, _, _ = self.http_req_raw("POST", "/api/rooms", b"{bad json", {"Content-Type": "application/json"})
        self.assertEqual(st, 400)

    # 16. Port Conflict Fallback (UDP skips discovery_port, HTTP increments) + --no-port-fallback
    def test_port_conflict_fallback_and_no_fallback_flag(self) -> None:
        # Reserve consecutive UDP ports: p_udp and p_udp+1 (which we set as discovery_port!)
        # Note: bind on 127.0.0.1 without SO_REUSEADDR so bind conflict is deterministic
        busy_udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        busy_udp.bind(("127.0.0.1", 0))
        p_udp = busy_udp.getsockname()[1]

        busy_disc = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            busy_disc.bind(("127.0.0.1", p_udp + 1))
            disc_port = p_udp + 1
        except OSError:
            disc_port = get_free_udp_port()

        busy_http = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        busy_http.bind(("127.0.0.1", 0))
        busy_http.listen(1)
        p_http = busy_http.getsockname()[1]

        srv_fb = srv.ArenaServer(
            host="127.0.0.1",
            http_port=p_http,
            udp_port=p_udp,
            discovery_port=disc_port,
            default_room="5555",
            quiet=True,
            allow_port_fallback=True,
        )
        srv_fb.broadcast_addrs = ["127.0.0.1"]
        try:
            srv_fb.start()
            self.assertGreater(srv_fb.udp_port, p_udp)
            self.assertNotEqual(srv_fb.udp_port, disc_port)
            self.assertGreater(srv_fb.http_port, p_http)

            # /api/info & beacon reflect actual bound fallback ports
            conn = http.client.HTTPConnection("127.0.0.1", srv_fb.http_port, timeout=3.0)
            try:
                conn.request("GET", "/api/info")
                info = json.loads(conn.getresponse().read().decode("utf-8"))
                self.assertEqual(info["udpPort"], srv_fb.udp_port)
                self.assertEqual(info["httpPort"], srv_fb.http_port)
            finally:
                conn.close()

            beacon = srv_fb.build_discovery_beacon().decode("utf-8").split("|")
            self.assertEqual(int(beacon[1]), srv_fb.udp_port)
            self.assertEqual(int(beacon[2]), srv_fb.http_port)

            # allow_port_fallback=False fails cleanly and does not leak UDP socket on HTTP bind failure
            srv_no_fb = srv.ArenaServer(
                host="127.0.0.1",
                http_port=p_http,
                udp_port=0,
                discovery_port=disc_port,
                default_room=None,
                quiet=True,
                allow_port_fallback=False,
            )
            with self.assertRaises(OSError):
                srv_no_fb.start()
            self.assertIsNone(srv_no_fb._udp_sock)
        finally:
            srv_fb.stop()
            busy_udp.close()
            busy_disc.close()
            busy_http.close()

    # 17. Dashboard M1 UI Elements & Strict Zero-CDN Check
    def test_dashboard_m1_ui_and_zero_cdn(self) -> None:
        st, _, html_bytes = self.http_req("GET", "/")
        self.assertEqual(st, 200)
        html = html_bytes.decode("utf-8")
        for token in (
            "spectatorCanvas",
            "监控",
            "net-pill",
            "lastPoseGapMs",
            "lanDevicesList",
            "fpvMainImg",
            "fpvWall",
            "btnModeWall",
            "MAX_CONCURRENT_MJPEG",
            "TRANSPARENT_GIF",
        ):
            self.assertIn(token, html)
        self.assertIsNone(re.search(r"https?://|<script[^>]+src|<link[^>]+href|@import", html, re.IGNORECASE))

    # 18. Regression: Empty-Slot .mjpg Waits Without CPU Busy-Spin & Streams Once Posted
    def test_fpv_mjpeg_empty_slot_waits_without_busy_spin(self) -> None:
        cid = "emptycam"
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request("GET", f"/api/fpv/{cid}.mjpg")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)
            self.assertIn("multipart/x-mixed-replace", resp.getheader("Content-Type", ""))

            cpu_start = time.process_time()
            time.sleep(0.32)
            cpu_delta = time.process_time() - cpu_start
            self.assertLess(cpu_delta, 0.05, f"Empty .mjpg busy-spin detected: cpu_delta={cpu_delta:.4f}s")

            frame = b"\xff\xd8\xff\xe0\x00\x10FIRST_DELAYED_FRAME\xff\xd9"
            st, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame, {"Content-Type": "image/jpeg"})
            self.assertEqual(st, 200)

            boundary = resp.readline()
            while boundary and boundary.strip() != b"--frame":
                boundary = resp.readline()
            self.assertEqual(boundary.strip(), b"--frame")
            content_len = 0
            while True:
                hdr_line = resp.readline()
                if not hdr_line or hdr_line in (b"\r\n", b"\n"):
                    break
                if hdr_line.lower().startswith(b"content-length:"):
                    content_len = int(hdr_line.split(b":", 1)[1].strip())
            payload = resp.read(content_len)
            self.assertEqual(payload, frame)
        finally:
            conn.close()

    # 19. Regression: Infinity / 1e309 / "inf" / bool in RoomRules Never Crash with OverflowError
    def test_room_rules_non_finite_and_bool_do_not_crash(self) -> None:
        raw_create = (
            b'{"code":"INF1","rules":{"maxPetals":Infinity,"shieldHp":1e309,'
            b'"duration":"inf","orbSpeed":Infinity,"winKo":true}}'
        )
        st, _, data = self.http_req_raw("POST", "/api/rooms", raw_create, {"Content-Type": "application/json"})
        self.assertEqual(st, 201)
        created = json.loads(data.decode("utf-8"))
        self.assertEqual(created["rules"], {
            "maxPetals": 4,
            "shieldHp": 3,
            "duration": 80,
            "orbSpeed": 16.0,
            "winKo": 5,
        })

        raw_post_rules = b'{"maxPetals":1e309,"winKo":"inf","duration":false,"orbSpeed":true}'
        st2, _, data2 = self.http_req_raw(
            "POST", "/api/rooms/4829/rules", raw_post_rules, {"Content-Type": "application/json"}
        )
        self.assertEqual(st2, 200)
        self.assertEqual(json.loads(data2.decode("utf-8"))["rules"], {
            "maxPetals": 4,
            "shieldHp": 3,
            "duration": 80,
            "orbSpeed": 16.0,
            "winKo": 5,
        })

        raw_patch_rules = b'{"shieldHp":Infinity,"orbSpeed":"-inf","duration":-Infinity}'
        st3, _, data3 = self.http_req_raw(
            "PATCH", "/api/rooms/4829/rules", raw_patch_rules, {"Content-Type": "application/json"}
        )
        self.assertEqual(st3, 200)
        self.assertEqual(json.loads(data3.decode("utf-8"))["rules"], {
            "maxPetals": 4,
            "shieldHp": 3,
            "duration": 80,
            "orbSpeed": 16.0,
            "winKo": 5,
        })

    # 20. Regression: >65536-Byte JSON Body Returns 413 + Connection: close & Does Not Poison Keep-Alive
    def test_oversized_json_body_413_and_no_keepalive_poisoning(self) -> None:
        oversized_json = json.dumps({"code": "BIG1", "pad": "x" * 70000}).encode("utf-8")
        self.assertGreater(len(oversized_json), 65536)

        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request(
                "POST",
                "/api/rooms",
                body=oversized_json,
                headers={"Content-Type": "application/json", "Connection": "keep-alive"},
            )
            resp1 = conn.getresponse()
            body1 = resp1.read()
            self.assertEqual(resp1.status, 413)
            self.assertEqual(resp1.getheader("Connection", "").lower(), "close")
            self.assertIn("error", json.loads(body1.decode("utf-8")))

            conn.request("GET", "/api/info")
            resp2 = conn.getresponse()
            body2 = resp2.read()
            self.assertEqual(resp2.status, 200)
            self.assertEqual(json.loads(body2.decode("utf-8"))["version"], "V2")
        finally:
            conn.close()

        # Raw socket check: server closes socket after 413 so pipelined/reused bytes never become 501
        raw_sock = socket.create_connection(("127.0.0.1", self.http_port), timeout=3.0)
        try:
            req = (
                f"POST /api/rooms HTTP/1.1\r\nHost: 127.0.0.1\r\n"
                f"Content-Type: application/json\r\nContent-Length: {len(oversized_json)}\r\n"
                f"Connection: keep-alive\r\n\r\n"
            ).encode("ascii") + oversized_json + b"GET /api/info HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"
            raw_sock.sendall(req)
            chunks: List[bytes] = []
            while True:
                buf = raw_sock.recv(4096)
                if not buf:
                    break
                chunks.append(buf)
            full_resp = b"".join(chunks).decode("utf-8", errors="replace")
            self.assertIn("413", full_resp)
            self.assertIn("Connection: close", full_resp)
            self.assertNotIn("501", full_resp)
        finally:
            raw_sock.close()

        # Invalid Content-Length returns 400 + Connection: close
        for bad_cl in ("-5", "notanint"):
            raw_sock = socket.create_connection(("127.0.0.1", self.http_port), timeout=3.0)
            try:
                req = (
                    f"POST /api/rooms HTTP/1.1\r\nHost: 127.0.0.1\r\n"
                    f"Content-Type: application/json\r\nContent-Length: {bad_cl}\r\n\r\n"
                ).encode("ascii")
                raw_sock.sendall(req)
                buf = raw_sock.recv(4096).decode("utf-8", errors="replace")
                self.assertIn("400", buf)
                self.assertIn("Connection: close", buf)
            finally:
                raw_sock.close()

    # 21. Regression: /demo Rejects String "false" / Non-Bool autoStart and fill with 400
    def test_demo_strict_bool_validation(self) -> None:
        for bad in (
            {"count": 1, "autoStart": "false"},
            {"count": 1, "autoStart": "true"},
            {"count": 1, "autoStart": 1},
            {"fill": "false"},
            {"fill": 1},
        ):
            st, _, raw = self.http_req("POST", "/api/rooms/4829/demo", bad)
            self.assertEqual(st, 400, f"Expected 400 for {bad}, got {st}: {raw}")

        # Room must still be WAITING (not coerced into COUNTDOWN)
        st_s, _, raw_s = self.http_req("GET", "/api/state?code=4829")
        self.assertEqual(st_s, 200)
        self.assertEqual(json.loads(raw_s.decode("utf-8"))["state"], srv.STATE_WAITING)

        # Explicit None for optional booleans is accepted as False
        st_ok, _, raw_ok = self.http_req("POST", "/api/rooms/4829/demo", {"count": 1, "fill": None, "autoStart": None})
        self.assertEqual(st_ok, 200)
        self.assertEqual(json.loads(raw_ok.decode("utf-8"))["state"], srv.STATE_WAITING)

    # 22. Regression: 0x10 JOIN_ROOM & 0x12 SWITCH_TEAM Ignore Bool team (Never Stored as bool)
    def test_udp_join_and_switch_ignore_bool_team(self) -> None:
        c = self.make_client("bool0001", "BoolUser", "PICO")
        c.send_ctrl(srv.MSG_JOIN_ROOM, {
            "id": "bool0001",
            "name": "BoolUser",
            "device": "PICO",
            "code": "4829",
            "team": True,
        })
        rs1 = c.recv_json(srv.MSG_ROOM_STATE)
        p1 = next(p for p in rs1["players"] if p["id"] == "bool0001")
        self.assertIs(type(p1["team"]), int)
        self.assertEqual(p1["team"], srv.TEAM_BLUE)

        # Bool False in 0x12 must be treated as None (toggle team) and remain int, never bool
        c.send_ctrl(srv.MSG_SWITCH_TEAM, {"id": "bool0001", "team": False})
        rs2 = c.recv_json(srv.MSG_ROOM_STATE)
        p2 = next(p for p in rs2["players"] if p["id"] == "bool0001")
        self.assertIs(type(p2["team"]), int)
        self.assertEqual(p2["team"], srv.TEAM_RED)

        st, _, raw = self.http_req("GET", "/api/state?code=4829")
        self.assertEqual(st, 200)
        p_http = next(p for p in json.loads(raw.decode("utf-8"))["players"] if p["id"] == "bool0001")
        self.assertIs(type(p_http["team"]), int)
        self.assertEqual(p_http["team"], srv.TEAM_RED)

    # 23. Regression: >8-char FPV client_id Matching & FPV_TTL_SEC Expiry
    def test_fpv_long_client_id_matching_and_ttl_expiry(self) -> None:
        long_id = "longclient1234"
        short_id = "longclie"
        frame = b"\xff\xd8\xff\xe0\x00\x10LONG_ID_FRAME\xff\xd9"

        st, _, _ = self.http_req_raw("POST", f"/api/fpv/{long_id}", frame, {"Content-Type": "image/jpeg"})
        self.assertEqual(st, 200)

        c = self.make_client(long_id, "LongClient", "PICO")
        c.announce(app_state="Playing", room_code="4829")
        c.join("4829", team=0)
        c.recv_json(srv.MSG_ROOM_STATE)

        _, _, dev_raw = self.http_req("GET", "/api/devices")
        dev = next(d for d in json.loads(dev_raw.decode("utf-8"))["devices"] if d["id"] == short_id)
        self.assertTrue(dev["hasFpv"])
        self.assertGreaterEqual(dev["fpvUpdatedMs"], 0.0)

        _, _, state_raw = self.http_req("GET", "/api/state?code=4829")
        pl = next(p for p in json.loads(state_raw.decode("utf-8"))["players"] if p["id"] == short_id)
        self.assertTrue(pl["hasFpv"])

        st_jpg, _, jpg_bytes = self.http_req_raw("GET", f"/api/fpv/{short_id}.jpg")
        self.assertEqual(st_jpg, 200)
        self.assertEqual(jpg_bytes, frame)

        # Expire FPV frame beyond FPV_TTL_SEC -> hasFpv becomes False
        with self.server._fpv_lock:
            slot = self.server._fpv_slots[long_id]
        with slot.cond:
            slot.updated_at = time.monotonic() - (srv.FPV_TTL_SEC + 1.0)

        _, _, dev_raw2 = self.http_req("GET", "/api/devices")
        dev2 = next(d for d in json.loads(dev_raw2.decode("utf-8"))["devices"] if d["id"] == short_id)
        self.assertFalse(dev2["hasFpv"])
        self.assertEqual(dev2["fpvUpdatedMs"], 0.0)

        _, _, state_raw2 = self.http_req("GET", "/api/state?code=4829")
        pl2 = next(p for p in json.loads(state_raw2.decode("utf-8"))["players"] if p["id"] == short_id)
        self.assertFalse(pl2["hasFpv"])
        self.assertEqual(pl2["fpvUpdatedMs"], 0.0)

    # 24. Regression: Victim Self-Reported HIT from Rebound UDP Port Updates addr_room & last_seen
    def test_hit_from_rebound_victim_port_rebinds_addr(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8899",
            "rules": {"maxPetals": 3, "shieldHp": 3, "duration": 80, "orbSpeed": 16, "winKo": 5},
        })
        self.assertEqual(st, 201)

        c1 = self.make_client("atk00009", "PICO-Blue", "PICO")
        c2_old = self.make_client("vic00009", "PICO-Red", "PICO")
        c1.join("8899", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2_old.join("8899", team=1)
        rs_init = c2_old.recv_json(srv.MSG_ROOM_STATE)
        atk_slot = next(p["slot"] for p in rs_init["players"] if p["id"] == "atk00009")

        st, _, _ = self.http_req("POST", "/api/rooms/8899/start", {"countdown": 0})
        self.assertEqual(st, 200)
        c1.drain()
        c2_old.drain()

        old_addr = c2_old.sock.getsockname()
        with self.server.lock:
            vic = self.server.rooms["8899"].players["vic00009"]
            vic.last_seen = time.monotonic() - 10.0
            stale_ts = vic.last_seen

        # Victim sends 0x03 HIT from a brand-new UDP socket/port
        c2_new = self.make_client("vic00009", "PICO-Red", "PICO")
        new_addr = c2_new.sock.getsockname()
        self.assertNotEqual(old_addr, new_addr)
        c2_new.send_hit("vic00009", seq=301, damage=1, attacker_slot=atk_slot)

        hit_pkt = c2_new.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt)[3], 301)
        rs_after = c2_new.recv_json(srv.MSG_ROOM_STATE)
        vic_after = next(p for p in rs_after["players"] if p["id"] == "vic00009")
        self.assertEqual(vic_after["petals"], 2)

        with self.server.lock:
            self.assertNotIn(old_addr, self.server.addr_room)
            self.assertEqual(self.server.addr_room.get(new_addr), ("8899", "vic00009"))
            self.assertEqual(self.server.rooms["8899"].players["vic00009"].addr, new_addr)
            self.assertGreater(self.server.rooms["8899"].players["vic00009"].last_seen, stale_ts)

        # Attacker-reported HIT must NEVER rebind victim's addr to attacker's addr
        c1.send_hit("vic00009", seq=302, damage=1, attacker_slot=atk_slot)
        c2_new.recv_type(srv.MSG_HIT)
        with self.server.lock:
            self.assertEqual(self.server.rooms["8899"].players["vic00009"].addr, new_addr)
            self.assertEqual(self.server.addr_room.get(c1.sock.getsockname()), ("8899", "atk00009"))

    # 25. Regression: Huge Integer Countdown (10**400) in /start & /demo Returns 400 (No OverflowError)
    def test_start_and_demo_huge_countdown_overflow_returns_400(self) -> None:
        huge = 10 ** 400
        st1, _, raw1 = self.http_req("POST", "/api/rooms/4829/start", {"countdown": huge})
        self.assertEqual(st1, 400, f"Expected 400 for /start huge countdown, got {st1}: {raw1}")

        st2, _, raw2 = self.http_req("POST", "/api/rooms/4829/demo", {"count": 1, "autoStart": True, "countdown": huge})
        self.assertEqual(st2, 400, f"Expected 400 for /demo huge countdown, got {st2}: {raw2}")

    # 26. Regression: 26-byte 0x03 HIT from Attacker's New Port Must NOT Hijack Victim Addr (While Victim Rebinds)
    def test_hit_26b_reporter_id_prevents_victim_addr_hijack(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8901",
            "rules": {"maxPetals": 4, "shieldHp": 3, "duration": 80, "orbSpeed": 16, "winKo": 5},
        })
        self.assertEqual(st, 201)

        atk = self.make_client("atk00010", "PICO-Blue", "PICO")
        vic = self.make_client("vic00010", "PICO-Red", "PICO")
        atk.join("8901", team=0)
        atk.recv_json(srv.MSG_ROOM_STATE)
        vic.join("8901", team=1)
        rs_init = vic.recv_json(srv.MSG_ROOM_STATE)
        atk_slot = next(p["slot"] for p in rs_init["players"] if p["id"] == "atk00010")

        st, _, _ = self.http_req("POST", "/api/rooms/8901/start", {"countdown": 0})
        self.assertEqual(st, 200)
        atk.drain()
        vic.drain()
        vic_addr = vic.sock.getsockname()

        # Attacker sends 26-byte HIT (with reporter_id=atk00010) from a brand-new UDP socket
        atk_new = self.make_client("atk00010", "PICO-Blue", "PICO")
        atk_new_addr = atk_new.sock.getsockname()
        self.assertNotEqual(atk_new_addr, atk.sock.getsockname())
        atk_new.send_hit("vic00010", seq=401, damage=1, attacker_slot=atk_slot, reporter_id="atk00010")

        hit_pkt = vic.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt)[3], 401)
        with self.server.lock:
            self.assertEqual(self.server.rooms["8901"].players["vic00010"].addr, vic_addr)
            self.assertEqual(self.server.addr_room.get(vic_addr), ("8901", "vic00010"))
            self.assertEqual(self.server.rooms["8901"].players["atk00010"].addr, atk_new_addr)
            self.assertEqual(self.server.addr_room.get(atk_new_addr), ("8901", "atk00010"))

        # Victim sends 26-byte HIT (with reporter_id=vic00010) from a brand-new UDP socket -> victim DOES rebind
        vic_new = self.make_client("vic00010", "PICO-Red", "PICO")
        vic_new_addr = vic_new.sock.getsockname()
        vic_new.send_hit("vic00010", seq=402, damage=1, attacker_slot=atk_slot, reporter_id="vic00010")

        hit_pkt2 = vic_new.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt2)[3], 402)
        with self.server.lock:
            self.assertEqual(self.server.rooms["8901"].players["vic00010"].addr, vic_new_addr)
            self.assertEqual(self.server.addr_room.get(vic_new_addr), ("8901", "vic00010"))

    # 27. Regression: Legacy 18-byte 0x03 HIT Guards Against Bot Rebind, Invalid Slot, and Cross-IP Hijack
    def test_hit_18b_legacy_guards_bot_invalid_slot_and_cross_ip(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8902",
            "demoCount": 1,
            "rules": {"maxPetals": 4, "shieldHp": 3, "duration": 80, "orbSpeed": 16, "winKo": 5},
        })
        self.assertEqual(st, 201)

        p1 = self.make_client("p1000001", "P1", "PICO")
        vic = self.make_client("vic00011", "V1", "PICO")
        p1.join("8902", team=0)
        p1.recv_json(srv.MSG_ROOM_STATE)
        vic.join("8902", team=1)
        rs_init = vic.recv_json(srv.MSG_ROOM_STATE)
        p1_slot = next(p["slot"] for p in rs_init["players"] if p["id"] == "p1000001")
        bot_id = next(p["id"] for p in rs_init["players"] if p["id"].startswith("bot"))

        st, _, _ = self.http_req("POST", "/api/rooms/8902/start", {"countdown": 0})
        self.assertEqual(st, 200)
        p1.drain()
        vic.drain()

        def recv_hit_seq(client: UdpTestClient, expected_seq: int, timeout: float = 1.5) -> bytes:
            deadline = time.monotonic() + timeout
            while time.monotonic() < deadline:
                pkt = client.recv_type(srv.MSG_HIT, timeout=max(0.1, deadline - time.monotonic()))
                if srv.HIT_STRUCT.unpack(pkt)[3] == expected_seq:
                    return pkt
            raise AssertionError(f"Timed out waiting for MSG_HIT seq={expected_seq}")

        stranger = self.make_client("stranger", "Stranger", "PC")
        # 1) Legacy 18B targeting a bot (from both known and unknown ports) must NOT rebind bot.addr
        p1.send_hit(bot_id, seq=500, damage=1, attacker_slot=p1_slot)
        recv_hit_seq(p1, 500)
        stranger.send_hit(bot_id, seq=501, damage=1, attacker_slot=p1_slot)
        time.sleep(0.05)
        with self.server.lock:
            bot_p = self.server.rooms["8902"].players[bot_id]
            self.assertTrue(bot_p.is_bot)
            self.assertIsNone(bot_p.addr)
            self.assertNotIn(stranger.sock.getsockname(), self.server.addr_room)

        # 2) Legacy 18B with invalid attacker_slot=255 must NOT rebind real victim
        vic_addr = vic.sock.getsockname()
        stranger.send_hit("vic00011", seq=502, damage=1, attacker_slot=255)
        recv_hit_seq(p1, 502)
        with self.server.lock:
            self.assertEqual(self.server.rooms["8902"].players["vic00011"].addr, vic_addr)
            self.assertNotIn(stranger.sock.getsockname(), self.server.addr_room)

        # 3) Legacy 18B cross-IP spoof (victim on 10.0.0.99, packet from 127.0.0.1) must NOT rebind victim
        foreign_addr = ("10.0.0.99", 45678)
        with self.server.lock:
            vic_p = self.server.rooms["8902"].players["vic00011"]
            self.server._rebind_player_addr(self.server.rooms["8902"], vic_p, foreign_addr)
        stranger.send_hit("vic00011", seq=503, damage=1, attacker_slot=p1_slot)
        recv_hit_seq(p1, 503)
        with self.server.lock:
            self.assertEqual(self.server.rooms["8902"].players["vic00011"].addr, foreign_addr)
            self.assertEqual(self.server.addr_room.get(foreign_addr), ("8902", "vic00011"))
            self.assertNotIn(stranger.sock.getsockname(), self.server.addr_room)

    # 28. Regression: Director Kick Sends MSG_KICKED (0x22) and Blocks Non-Manual Rejoin During Cooldown
    def test_director_kick_sends_msg_kicked_and_blocks_auto_rejoin_until_manual(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {"code": "8903"})
        self.assertEqual(st, 201)

        kicked = self.make_client("kck00001", "PICO-Kick", "PICO")
        keeper = self.make_client("kpr00001", "PICO-Keep", "PICO")
        kicked.join("8903", team=0)
        kicked.recv_json(srv.MSG_ROOM_STATE)
        keeper.join("8903", team=1)
        keeper.recv_json(srv.MSG_ROOM_STATE)
        kicked.drain()
        keeper.drain()

        st, _, _ = self.http_req("DELETE", "/api/rooms/8903/players/kck00001")
        self.assertEqual(st, 200)

        kick_msg = kicked.recv_json(srv.MSG_KICKED)
        self.assertEqual(kick_msg.get("code"), "8903")
        self.assertEqual(kick_msg.get("id"), "kck00001")
        self.assertEqual(kick_msg.get("reason"), "kicked")
        kicked.drain()

        # Non-manual auto-rejoin during 10s cooldown is rejected and receives MSG_KICKED again
        kicked.join("8903", team=0)
        kick_msg2 = kicked.recv_json(srv.MSG_KICKED)
        self.assertEqual(kick_msg2.get("code"), "8903")
        kicked.expect_no_type(srv.MSG_ROOM_STATE, duration=0.25)

        _, _, state_raw = self.http_req("GET", "/api/state?code=8903")
        ids = [p["id"] for p in json.loads(state_raw.decode("utf-8"))["players"]]
        self.assertNotIn("kck00001", ids)

        # Explicit manual rejoin succeeds and clears cooldown
        kicked.join("8903", team=0, manual=True)
        rs_rejoined = kicked.recv_json(srv.MSG_ROOM_STATE)
        rejoined_ids = [p["id"] for p in rs_rejoined["players"]]
        self.assertIn("kck00001", rejoined_ids)


if __name__ == "__main__":
    unittest.main(verbosity=2)
