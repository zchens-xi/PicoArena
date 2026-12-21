#!/usr/bin/env python3
"""
Automated verification suite for HADO MR Arena V2 Server (UDP + Discovery + HTTP + SSE + Demo Bots).
Zero-dependency Python 3 stdlib unittest.
"""

from __future__ import annotations

import http.client
import json
import math
import os
import re
import shutil
import socket
import sqlite3
import struct
import subprocess
import sys
import tempfile
import threading
import time
import unittest
import uuid
from contextlib import closing
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, Dict, List, Optional, Tuple
from unittest.mock import call, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import arena_server as srv
try:
    import room_codes
except ImportError:
    room_codes = None  # type: ignore[assignment]


def get_free_udp_port() -> int:
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


class UdpTestClient:
    """Helper UDP client using the build hash of this source tree."""

    lan_header = srv.packet_header(srv.load_build_hash())

    def __init__(
        self,
        server_addr: Tuple[str, int],
        client_id: str,
        name: str,
        device: str = "PICO",
        session_key: Optional[str] = None,
    ) -> None:
        self.server_addr = server_addr
        self.client_id = client_id
        self.name = name
        self.device = device
        self.session_key = session_key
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
        self.send_packet(raw)

    def send_packet(self, payload: bytes) -> None:
        self.sock.sendto(self.lan_header + payload, self.server_addr)

    def recv_packet(self) -> bytes:
        data, _ = self.sock.recvfrom(4096 + len(self.lan_header))
        return data[len(self.lan_header):] if data.startswith(self.lan_header) else b""

    def join(self, code: str, team: Optional[int] = None, manual: Optional[bool] = None,
             requires_arena_alignment: bool = False) -> None:
        body: Dict[str, Any] = {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "code": code,
        }
        if self.session_key is not None:
            body["sessionKey"] = self.session_key
        if team is not None:
            body["team"] = team
        if manual is not None:
            body["manual"] = manual
        if requires_arena_alignment:
            body["requiresArenaAlignment"] = True
        self.send_ctrl(srv.MSG_JOIN_ROOM, body)

    def leave(self) -> None:
        self.send_ctrl(srv.MSG_LEAVE_ROOM, {"id": self.client_id})

    def switch_team(self, team: Optional[int] = None) -> None:
        body: Dict[str, Any] = {"id": self.client_id}
        if team is not None:
            body["team"] = team
        self.send_ctrl(srv.MSG_SWITCH_TEAM, body)

    def tracking(self, anchor: str, located: bool, publish: bool = False, **measurement) -> None:
        self.send_ctrl(
            srv.MSG_TRACKING,
            {
                "id": self.client_id,
                "anchorId": anchor,
                "located": located,
                "publish": publish,
                **measurement,
            },
        )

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
        self.send_packet(pkt)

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
        self.send_packet(pkt)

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
        self.send_packet(pkt)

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
                data = self.recv_packet()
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
                data = self.recv_packet()
                if data and data[0] == unexpected_type:
                    raise AssertionError(f"Received unexpected UDP msg type 0x{unexpected_type:02x}")
            except socket.timeout:
                continue


class TestStartupRoom(unittest.TestCase):
    def test_cli_starts_with_four_corner_room(self) -> None:
        def check_room(server):
            room = server.rooms["4829"]
            self.assertTrue(room.anchor_id.startswith("manual:"))
            self.assertFalse(room.ready_to_play(time.monotonic()))

        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        with patch.object(srv, "__file__", str(Path(temp.name) / "arena_server.py")), patch.object(srv.ArenaServer, "serve_forever", autospec=True, side_effect=check_room) as serve:
            with patch.object(srv.signal, "signal"):
                self.assertEqual(srv.main(["--quiet", "--no-mediamtx"]), 0)
            serve.assert_called_once()


class TestMatchSpawn(unittest.TestCase):
    def test_both_teams_spawn_in_mirrored_lanes_facing_each_other(self) -> None:
        for lane, expected_x in enumerate((0.0, -1.45, 1.45)):
            with self.subTest(lane=lane):
                blue_pos, blue_rot = srv.default_spawn_pose(srv.TEAM_BLUE, lane)
                red_pos, red_rot = srv.default_spawn_pose(srv.TEAM_RED, lane + 3)
                self.assertEqual(blue_pos[:2], [expected_x, 1.62])
                self.assertEqual(red_pos[:2], blue_pos[:2])
                self.assertLess(blue_pos[2], srv.COURT_MID_Z)
                self.assertAlmostEqual((blue_pos[2] + red_pos[2]) / 2, srv.COURT_MID_Z)
                self.assertAlmostEqual(abs(blue_rot[3]), 1.0)
                self.assertAlmostEqual(abs(red_rot[1]), 1.0)

    def test_match_start_resets_desktop_pose_and_keeps_headset_tracking(self) -> None:
        room = srv.ArenaRoom("1234")
        now = time.monotonic()
        tracked_pos = [0.4, 1.7, 2.5]
        pc = room.add_or_update_player("desktop1", "PC", "PC", srv.TEAM_BLUE, None, now)
        headset = room.add_or_update_player("headset1", "PICO", "PICO", srv.TEAM_RED, None, now)
        for countdown in (3.0, 0.0):
            with self.subTest(countdown=countdown):
                pc.head_pos = [0.0, 1.85, -1.05]
                pc.shield_active = True
                pc.record_pose_history(now)
                headset.head_pos = tracked_pos

                room.start_match(countdown)

                self.assertEqual((pc.head_pos, pc.head_rot), srv.default_spawn_pose(pc.team, pc.slot))
                self.assertFalse(pc.shield_active)
                self.assertFalse(pc.pose_history)
                self.assertEqual(headset.head_pos, tracked_pos)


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

    def make_client(
        self,
        cid: str,
        name: str,
        device: str = "PICO",
        session_key: Optional[str] = None,
    ) -> UdpTestClient:
        c = UdpTestClient(self.udp_addr, cid, name, device, session_key=session_key)
        self.clients.append(c)
        return c

    def wait_state(self, code: str, predicate, timeout: float = 2.5) -> Dict[str, Any]:
        deadline = time.monotonic() + timeout
        latest: Dict[str, Any] = {}
        while time.monotonic() < deadline:
            status, _, raw = self.http_req("GET", f"/api/state?code={code}")
            self.assertEqual(status, 200)
            latest = json.loads(raw.decode("utf-8"))
            if predicate(latest):
                return latest
            time.sleep(0.02)
        self.fail(f"room {code} did not reach requested state: {latest}")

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
        self.assertEqual(len(parts), 5)
        self.assertEqual(parts[0], "PICO_SRV_HASH")
        _, _, raw_info = self.http_req("GET", "/api/info")
        self.assertEqual(parts[4], json.loads(raw_info)["buildHash"])
        self.assertEqual(parts[4], srv.load_build_hash())
        self.assertEqual(int(parts[1]), self.server.udp_port)
        self.assertEqual(int(parts[2]), self.http_port)
        entries = set(parts[3].split(";"))
        self.assertIn("4829:0:6:4:80:WAITING", entries)
        self.assertIn("1024:0:6:6:60:WAITING", entries)

    def test_other_builds_cannot_register_discover_or_join_via_udp(self) -> None:
        peer = self.make_client("87654321", "Other version")
        bad_hash = bytes([peer.lan_header[0], peer.lan_header[1] ^ 1]) + peer.lan_header[2:]
        body = json.dumps({"id": peer.client_id, "code": "4829", "device": "PC"}).encode("utf-8")
        for header in (b"", bad_hash):
            for msg in (srv.MSG_CLIENT_ANNOUNCE, srv.MSG_LIST_ROOMS, srv.MSG_JOIN_ROOM):
                peer.sock.sendto(header + bytes([msg]) + body, self.udp_addr)
        with self.assertRaises(socket.timeout):
            peer.sock.recvfrom(4096)
        _, _, raw_devices = self.http_req("GET", "/api/devices")
        self.assertEqual(json.loads(raw_devices)["devices"], [])
        _, _, raw_state = self.http_req("GET", "/api/state?code=4829")
        self.assertEqual(json.loads(raw_state)["players"], [])

        peer.join("4829")
        room = peer.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(room["players"][0]["id"], peer.client_id)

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

        # 7th player cannot exceed 6-player 3v3 limit -> receives RoomError
        c_extra = self.make_client("extra007", "Spectator", "PC")
        c_extra.join("4829")
        full_state = c_extra.recv_json(srv.MSG_ROOM_STATE)
        self.assertIn("房间已满", full_state.get("error", ""))
        _, _, st_raw = self.http_req("GET", "/api/state?code=4829")
        st_snap = json.loads(st_raw.decode("utf-8"))
        self.assertEqual(len(st_snap["players"]), 6)
        self.assertFalse(any(p["id"] == "extra007" for p in st_snap["players"]))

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
        self.assertGreater(fu[3], 0)        # server-issued orb_id matching authoritative MSG_HIT
        self.assertEqual(fu[10], 1)         # charged
        self.assertEqual(fu[11], 0)         # authoritative team=0 (overwrote forged team=1)
        c2.expect_no_type(srv.MSG_FIRE, duration=0.15)

        _, _, raw_orbs = self.http_req("GET", "/api/state?code=4829")
        orbs = json.loads(raw_orbs.decode("utf-8"))["orbs"]
        self.assertEqual(len(orbs), 1)
        self.assertTrue(orbs[0]["charged"])

    # 5. Server-Authoritative PvP Orb HIT, Spoof Rejection, Deduplication, K.O. & Match Victory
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
        c1.send_pose(seq=1, head_pos=(0.0, 1.6, -0.5), head_rot=(0.0, 0.0, 0.0, 1.0))
        c2.send_pose(seq=1, head_pos=(0.0, 1.6, 2.5), head_rot=(0.0, 1.0, 0.0, 0.0))
        self.wait_state("7777", lambda s: any(p["id"] == "vic00001" and abs(p["headPos"][2] - 2.5) < 0.05 for p in s["players"]))

        # Start immediately (countdown=0)
        st, _, _ = self.http_req("POST", "/api/rooms/7777/start", {"countdown": 0})
        self.assertEqual(st, 200)
        c1.drain()
        c2.drain()

        # Client-spoofed MSG_HIT must be completely ignored!
        c1.send_hit("vic00001", seq=999, damage=2, attacker_slot=0)
        c2.expect_no_type(srv.MSG_HIT, duration=0.2)
        snap_spoof = self.wait_state("7777", lambda s: True)
        self.assertEqual(next(p["petals"] for p in snap_spoof["players"] if p["id"] == "vic00001"), 2)

        # Send normal FIRE twice with same seq -> deduplicated to 1 orb -> server resolves damage=1 (petals 2 -> 1)
        c1.send_fire(seq=101, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=0, team=0)
        c1.send_fire(seq=101, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=0, team=0)
        hit_pkt = c2.recv_type(srv.MSG_HIT)
        hit_pkt_atk = c1.recv_type(srv.MSG_HIT)
        self.assertEqual(hit_pkt, hit_pkt_atk)
        self.assertEqual(len(hit_pkt), 18)
        hu = srv.HIT_STRUCT.unpack(hit_pkt)
        self.assertEqual(hu[1], 0)          # authoritative attackerSlot
        self.assertEqual(hu[2], b"vic00001")
        self.assertGreater(hu[3], 0)        # server orb_id
        self.assertEqual(hu[4], 1)

        state1 = self.wait_state("7777", lambda s: next(p["petals"] for p in s["players"] if p["id"] == "vic00001") == 1)
        vic1 = next(p for p in state1["players"] if p["id"] == "vic00001")
        self.assertTrue(vic1["alive"])
        self.assertEqual(state1["blueScore"], 0)

        # Second normal orb -> K.O.!
        c1.drain()
        c2.drain()
        c1.send_fire(seq=102, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=0, team=0)
        hit_ko = srv.HIT_STRUCT.unpack(c2.recv_type(srv.MSG_HIT))
        self.assertEqual(hit_ko[4], 1)
        state2 = self.wait_state("7777", lambda s: s["blueScore"] == 1)
        vic2 = next(p for p in state2["players"] if p["id"] == "vic00001")
        atk2 = next(p for p in state2["players"] if p["id"] == "atk00001")
        self.assertEqual(vic2["petals"], 0)
        self.assertFalse(vic2["alive"])
        self.assertEqual(atk2["ko"], 1)
        self.assertEqual(state2["state"], "PLAYING")

        # Fast-forward respawn twice and fire charged orbs (damage=2) to reach winKo=3 -> SUMMARY winner=0 (Blue)
        with self.server.lock:
            room = self.server.rooms["7777"]
            room.players["vic00001"].alive = True
            room.players["vic00001"].petals = 2
            room.players["vic00001"].invuln_until = 0.0
        c1.drain()
        c2.drain()
        c1.send_fire(seq=103, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=0)
        hit_c1 = srv.HIT_STRUCT.unpack(c2.recv_type(srv.MSG_HIT))
        self.assertEqual(hit_c1[4], 2)
        state3 = self.wait_state("7777", lambda s: s["blueScore"] == 2)
        self.assertFalse(next(p for p in state3["players"] if p["id"] == "vic00001")["alive"])

        with self.server.lock:
            room.players["vic00001"].alive = True
            room.players["vic00001"].petals = 2
            room.players["vic00001"].invuln_until = 0.0
        c1.drain()
        c2.drain()
        c1.send_fire(seq=104, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=0)
        hit_c2 = srv.HIT_STRUCT.unpack(c2.recv_type(srv.MSG_HIT))
        self.assertEqual(hit_c2[4], 2)
        state_win = self.wait_state("7777", lambda s: s["state"] == "SUMMARY")
        self.assertEqual(state_win["blueScore"], 3)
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
            "overtimeEnabled": True, "overtimeDuration": 20.0,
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

    # 8. Server-Authoritative PvP Orb KO, Client MSG_HIT Rejection & 1.5s Spawn Invulnerability
    def test_victim_self_reported_hit_and_spawn_invulnerability(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8811",
            "rules": {"maxPetals": 2, "shieldHp": 3, "duration": 80, "orbSpeed": 18, "winKo": 5},
        })
        self.assertEqual(st, 201)

        c1 = self.make_client("atk00002", "PICO-Blue", "PICO")
        c2 = self.make_client("vic00002", "PICO-Red", "PICO")
        c1.join("8811", team=0)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("8811", team=1)
        c2.recv_json(srv.MSG_ROOM_STATE)
        c1.send_pose(seq=1, head_pos=(0.0, 1.6, -0.5), head_rot=(0.0, 0.0, 0.0, 1.0))
        c2.send_pose(seq=1, head_pos=(0.0, 1.6, 2.2), head_rot=(0.0, 1.0, 0.0, 0.0))
        self.wait_state("8811", lambda s: any(p["id"] == "vic00002" and abs(p["headPos"][2] - 2.2) < 0.05 for p in s["players"]))

        st, _, _ = self.http_req("POST", "/api/rooms/8811/start", {"countdown": 0})
        self.assertEqual(st, 200)
        c1.drain()
        c2.drain()

        # Client-sent MSG_HIT (from victim or attacker) is ignored by server-authoritative combat
        c2.send_hit("vic00002", seq=200, damage=2, attacker_slot=0)
        c1.expect_no_type(srv.MSG_HIT, duration=0.2)

        # Server-authoritative charged orb hits c2 for 2 damage -> K.O.!
        c1.send_fire(seq=201, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=0)
        c1.send_fire(seq=201, origin=(0.0, 1.26, 0.0), direction=(0.0, 0.0, 1.0), charged=1, team=0)
        hit_pkt = c1.recv_type(srv.MSG_HIT)
        self.assertEqual(len(hit_pkt), 18)
        hu = srv.HIT_STRUCT.unpack(hit_pkt)
        self.assertEqual(hu[1], 0)          # resolved attackerSlot == c1 (Blue slot 0)
        self.assertEqual(hu[2], b"vic00002")
        self.assertGreater(hu[3], 0)
        self.assertEqual(hu[4], 2)

        state_ko = self.wait_state("8811", lambda s: s["blueScore"] == 1)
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

        snap_inv = self.wait_state(
            "8811",
            lambda s: any(p["id"] == "vic00002" and p["alive"] and p["petals"] == 2 for p in s["players"]),
        )
        vic_snap = next(p for p in snap_inv["players"] if p["id"] == "vic00002")
        self.assertTrue(vic_snap["invuln"])
        self.assertGreater(vic_snap["invulnIn"], 0.8)

        # Orbs hitting during 1.5s spawn invulnerability must deal NO damage and emit NO MSG_HIT
        c1.drain()
        c2.drain()
        c1.send_fire(seq=202, origin=(0.0, 1.26, 0.2), direction=(0.0, 0.0, 1.0), charged=0, team=0)
        c1.expect_no_type(srv.MSG_HIT, duration=0.35)

        st, _, raw2 = self.http_req("GET", "/api/state?code=8811")
        vic_still = next(p for p in json.loads(raw2.decode("utf-8"))["players"] if p["id"] == "vic00002")
        self.assertEqual(vic_still["petals"], 2)
        self.assertTrue(vic_still["alive"])

        # Keep both PICO players fresh while waiting out remainder of 1.5s spawn invulnerability
        time.sleep(0.7)
        c1.send_pose(seq=2, head_pos=(0.0, 1.6, -0.5), head_rot=(0.0, 0.0, 0.0, 1.0))
        c2.send_pose(seq=2, head_pos=(0.0, 1.6, 2.2), head_rot=(0.0, 1.0, 0.0, 0.0))
        time.sleep(0.6)
        c1.drain()
        c2.drain()
        c1.send_fire(seq=204, origin=(0.0, 1.26, 0.2), direction=(0.0, 0.0, 1.0), charged=0, team=0)
        hit_after = c1.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_after)[4], 1)
        state_after = self.wait_state(
            "8811",
            lambda s: next(p["petals"] for p in s["players"] if p["id"] == "vic00002") == 1,
        )
        self.assertEqual(next(p["petals"] for p in state_after["players"] if p["id"] == "vic00002"), 1)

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
            "getDisplayMedia",
            'id="tab-devices"',
            'id="broadcastOutput"',
            'id="sidelineOutput"',
            "fpvCaptureVideo",
            "calibAnchorId",
            "calibPausedBanner",
        ):
            self.assertIn(token, html)
        self.assertIsNone(re.search(r"https?://|<script[^>]+src|<link[^>]+href|@import", html, re.IGNORECASE))

    def test_director_join_requires_local_console_and_client_join(self) -> None:
        client = self.make_client("dirjoin1", "Director join player", "PC")
        token = uuid.uuid4().hex
        announce = {
            "id": "dirjoin1", "name": "Director join player", "device": "PC", "appState": "Title",
            "directorJoinToken": token, "directorJoinReady": True,
        }
        client.send_ctrl(srv.MSG_CLIENT_ANNOUNCE, announce)
        deadline = time.monotonic() + 2
        while True:
            _, _, raw = self.http_req("GET", "/api/devices")
            device = next((d for d in json.loads(raw)["devices"] if d["id"] == "dirjoin1"), None)
            if device:
                break
            self.assertLess(time.monotonic(), deadline)
            time.sleep(0.02)
        self.assertTrue(device["directorJoinReady"])
        self.assertNotIn(token, raw.decode())
        route = "/api/rooms/4829/director-join"
        body = {"id": "dirjoin1", "team": srv.TEAM_RED}
        self.assertEqual(self.http_req_raw("POST", route, json.dumps(body).encode(), {
            "Content-Type": "application/json",
            "Origin": "https://another-origin.invalid",
        })[0], 403)
        self.assertEqual(self.http_req("POST", route, body)[0], 202)
        self.assertFalse(self.wait_state("4829", lambda state: True)["players"])

        client.send_ctrl(srv.MSG_CLIENT_ANNOUNCE, announce)
        offer = client.recv_json(srv.MSG_DIRECTOR_JOIN)
        self.assertEqual((offer["id"], offer["code"], offer["team"], offer["token"]), ("dirjoin1", "4829", srv.TEAM_RED, token))
        join = {
            "id": "dirjoin1", "name": "Director join player", "device": "PC", "code": "4829",
            "team": srv.TEAM_RED, "sessionKey": uuid.uuid4().hex, "directorJoinId": offer["requestId"], "manual": True,
        }
        client.send_ctrl(srv.MSG_JOIN_ROOM, join)
        joined = client.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual((joined["players"][0]["id"], joined["players"][0]["team"]), ("dirjoin1", srv.TEAM_RED))
        self.assertEqual(self.http_req("POST", route, body)[0], 409)
        client.send_ctrl(srv.MSG_JOIN_ROOM, join)
        self.assertEqual(len(self.wait_state("4829", lambda state: len(state["players"]) == 1)["players"]), 1)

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
            "overtimeEnabled": True,
            "overtimeDuration": 20.0,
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
            "overtimeEnabled": True,
            "overtimeDuration": 20.0,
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
            "overtimeEnabled": True,
            "overtimeDuration": 20.0,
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

    # 24. Regression: Spoofed Client MSG_HIT from New Socket Must NOT Deal Damage or Hijack addr_room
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
        # Spoofed client MSG_HIT from a new UDP port is completely ignored (server-authoritative combat)
        c2_new = self.make_client("vic00009", "PICO-Red", "PICO")
        new_addr = c2_new.sock.getsockname()
        self.assertNotEqual(old_addr, new_addr)
        c2_new.send_hit("vic00009", seq=301, damage=1, attacker_slot=atk_slot)
        c1.send_hit("vic00009", seq=302, damage=1, attacker_slot=atk_slot)
        c1.expect_no_type(srv.MSG_HIT, duration=0.2)

        with self.server.lock:
            self.assertEqual(self.server.rooms["8899"].players["vic00009"].petals, 3)
            self.assertEqual(self.server.rooms["8899"].players["vic00009"].addr, old_addr)
            self.assertEqual(self.server.addr_room.get(old_addr), ("8899", "vic00009"))
            self.assertNotIn(new_addr, self.server.addr_room)
            self.assertEqual(self.server.addr_room.get(c1.sock.getsockname()), ("8899", "atk00009"))

    # 25. Regression: Huge Integer Countdown (10**400) in /start & /demo Returns 400 (No OverflowError)
    def test_start_and_demo_huge_countdown_overflow_returns_400(self) -> None:
        huge = 10 ** 400
        st1, _, raw1 = self.http_req("POST", "/api/rooms/4829/start", {"countdown": huge})
        self.assertEqual(st1, 400, f"Expected 400 for /start huge countdown, got {st1}: {raw1}")

        st2, _, raw2 = self.http_req("POST", "/api/rooms/4829/demo", {"count": 1, "autoStart": True, "countdown": huge})
        self.assertEqual(st2, 400, f"Expected 400 for /demo huge countdown, got {st2}: {raw2}")

    # 26. Regression: 26-byte Client 0x03 HIT Is Ignored (No Damage & No Addr Hijack)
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
        atk_addr = atk.sock.getsockname()
        vic_addr = vic.sock.getsockname()

        # Both 26-byte attacker and victim client MSG_HIT packets are rejected
        atk_new = self.make_client("atk00010", "PICO-Blue", "PICO")
        vic_new = self.make_client("vic00010", "PICO-Red", "PICO")
        atk_new.send_hit("vic00010", seq=401, damage=1, attacker_slot=atk_slot, reporter_id="atk00010")
        vic_new.send_hit("vic00010", seq=402, damage=1, attacker_slot=atk_slot, reporter_id="vic00010")
        vic.expect_no_type(srv.MSG_HIT, duration=0.2)

        with self.server.lock:
            self.assertEqual(self.server.rooms["8901"].players["vic00010"].petals, 4)
            self.assertEqual(self.server.rooms["8901"].players["vic00010"].addr, vic_addr)
            self.assertEqual(self.server.rooms["8901"].players["atk00010"].addr, atk_addr)
            self.assertNotIn(atk_new.sock.getsockname(), self.server.addr_room)
            self.assertNotIn(vic_new.sock.getsockname(), self.server.addr_room)

    # 27. Regression: Legacy 18-byte 0x03 HIT Targeting Bots / Invalid Slot / Cross-IP Is Completely Ignored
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
        vic_slot = next(p["slot"] for p in rs_init["players"] if p["id"] == "vic00011")
        bot_id = next(p["id"] for p in rs_init["players"] if p["id"].startswith("bot"))

        st, _, _ = self.http_req("POST", "/api/rooms/8902/start", {"countdown": 0})
        self.assertEqual(st, 200)
        p1.drain()
        vic.drain()

        stranger = self.make_client("stranger", "Stranger", "PC")
        vic_addr = vic.sock.getsockname()

        # 1) Legacy 18B targeting bot & invalid slot & cross-IP spoof are all ignored
        vic.send_hit(bot_id, seq=500, damage=1, attacker_slot=vic_slot)
        stranger.send_hit(bot_id, seq=501, damage=1, attacker_slot=vic_slot)
        stranger.send_hit("vic00011", seq=502, damage=1, attacker_slot=255)
        foreign_addr = ("10.0.0.99", 45678)
        with self.server.lock:
            vic_p = self.server.rooms["8902"].players["vic00011"]
            self.server._rebind_player_addr(self.server.rooms["8902"], vic_p, foreign_addr)
        stranger.send_hit("vic00011", seq=503, damage=1, attacker_slot=p1_slot)
        time.sleep(0.15)

        with self.server.lock:
            bot_p = self.server.rooms["8902"].players[bot_id]
            self.assertTrue(bot_p.is_bot)
            self.assertIsNone(bot_p.addr)
            self.assertEqual(self.server.rooms["8902"].players["vic00011"].petals, 4)
            self.assertEqual(self.server.rooms["8902"].players["vic00011"].addr, foreign_addr)
            self.assertEqual(self.server.addr_room.get(foreign_addr), ("8902", "vic00011"))
            self.assertNotIn(stranger.sock.getsockname(), self.server.addr_room)
            self.assertNotIn(vic_addr, self.server.addr_room)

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
        rs_after_kick = kicked.recv_json(srv.MSG_ROOM_STATE)
        self.assertNotIn("kck00001", [p["id"] for p in rs_after_kick["players"]])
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

    @staticmethod
    def _recv_http_response(sock: socket.socket) -> str:
        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = sock.recv(4096)
            if not chunk:
                break
            buf += chunk
        hdr_end = buf.find(b"\r\n\r\n")
        if hdr_end < 0:
            return buf.decode("latin1")
        hdr_bytes = buf[:hdr_end]
        body_bytes = buf[hdr_end + 4 :]
        content_length = 0
        for line in hdr_bytes.decode("latin1").splitlines()[1:]:
            if line.lower().startswith("content-length:"):
                content_length = int(line.split(":", 1)[1].strip())
                break
        while len(body_bytes) < content_length:
            chunk = sock.recv(4096)
            if not chunk:
                break
            body_bytes += chunk
        return (hdr_bytes + b"\r\n\r\n" + body_bytes).decode("latin1")

    # 29. Tier 5 S1: Join room normalizes punctuation and preserves membership (+ RoomError for missing room)
    def test_s1_join_room_normalizes_punctuation_and_preserves_room_membership(self) -> None:
        st_create, _, _ = self.http_req("POST", "/api/rooms", {"code": "ROOM-12345"})
        self.assertEqual(st_create, 201)

        c1 = self.make_client("s1p1", "P1")
        c1.join("NOPE99")
        err_msg = c1.recv_json(srv.MSG_ROOM_STATE)
        self.assertIn("房间不存在", err_msg.get("error", ""))

        c1.join("ROOM-12345")
        c1.recv_json(srv.MSG_ROOM_STATE)

        c2 = self.make_client("s1p2", "P2")
        c2.join("ROOM-12345")
        st2 = c2.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(st2.get("code"), "ROOM1234")
        self.assertIn("s1p2", [p["id"] for p in st2.get("players", [])])

        c3 = self.make_client("s1p3", "P3")
        c3.join("4829")
        c3.recv_json(srv.MSG_ROOM_STATE)
        c3.join("ROOM-12345")
        st3 = c3.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(st3.get("code"), "ROOM1234")
        self.assertIn("s1p3", [p["id"] for p in st3.get("players", [])])

    # 30. Tier 5 S2: FPV TTL enforced on .jpg and .mjpg does not leak ghost slots
    def test_s2_fpv_ttl_enforced_on_jpg_and_mjpg_does_not_leak_ghost_slots(self) -> None:
        jpeg = b"\xff\xd8\xff\xe0" + b"\x00" * 16 + b"\xff\xd9"
        status, _, _ = self.http_req_raw(
            "POST",
            "/api/fpv/ttlfpv01",
            raw_body=jpeg,
            headers={"Content-Type": "image/jpeg"},
        )
        self.assertEqual(status, 200)

        slot = self.server._get_fpv_slot("ttlfpv01")
        self.assertIsNotNone(slot)
        assert slot is not None
        with slot.cond:
            slot.updated_at = time.monotonic() - (srv.FPV_TTL_SEC + 10.0)

        st_jpg, _, _ = self.http_req("GET", "/api/fpv/ttlfpv01.jpg")
        self.assertEqual(st_jpg, 404, "Expired FPV JPEG older than FPV_TTL_SEC must return 404")

        with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
            sock.sendall(b"GET /api/fpv/ghost999.mjpg HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n")
            sock.settimeout(0.25)
            try:
                sock.recv(1024)
            except socket.timeout:
                pass

        time.sleep(0.1)
        with self.server._fpv_lock:
            self.assertNotIn("ghost999", self.server._fpv_slots)

    # 31. Tier 5 S3: Server-authoritative orbs and spoofed HIT reject same-team friendly fire
    def test_s3_udp_hit_rejects_same_team_friendly_fire(self) -> None:
        c1 = self.make_client("ffblue1", "Blue1")
        c2 = self.make_client("ffblue2", "Blue2")
        c1.join("4829", team=srv.TEAM_BLUE)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("4829", team=srv.TEAM_BLUE)
        st = c2.recv_json(srv.MSG_ROOM_STATE)

        players_by_id = {p["id"]: p for p in st["players"]}
        self.assertEqual(players_by_id["ffblue1"]["team"], srv.TEAM_BLUE)
        self.assertEqual(players_by_id["ffblue2"]["team"], srv.TEAM_BLUE)
        c1.send_pose(1, (0.0, 1.6, -0.5), (0.0, 0.0, 0.0, 1.0))
        c2.send_pose(1, (0.0, 1.6, 0.8), (0.0, 0.0, 0.0, 1.0))

        st_start, _, _ = self.http_req("POST", "/api/rooms/4829/start", {"countdown": 0})
        self.assertEqual(st_start, 200)
        b1_slot = players_by_id["ffblue1"]["slot"]

        # Fire directly through teammate AND send spoofed MSG_HIT
        c1.send_fire(seq=1, origin=(0.0, 1.26, -0.2), direction=(0.0, 0.0, 1.0), charged=1, team=srv.TEAM_BLUE)
        c2.send_hit("ffblue2", seq=1, damage=4, attacker_slot=b1_slot)
        c1.expect_no_type(srv.MSG_HIT, duration=0.25)

        _, _, raw = self.http_req("GET", "/api/state?code=4829")
        snap = json.loads(raw.decode("utf-8"))
        after = {p["id"]: p for p in snap["players"]}
        self.assertTrue(after["ffblue2"]["alive"], "Same-team friendly fire must not KO a teammate")
        self.assertEqual(after["ffblue2"]["petals"], snap["rules"]["maxPetals"])
        self.assertEqual(after["ffblue1"]["ko"], 0)
        self.assertEqual(snap["blueScore"], 0)

    # 32. Tier 5 S4: UDP pose seq resets when client rejoins from new socket
    def test_s4_udp_pose_seq_resets_when_client_rejoins_from_new_socket(self) -> None:
        c1 = self.make_client("rejoin01", "Rejoin1")
        c1.join("4829", team=srv.TEAM_BLUE)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c1.send_pose(500, (1.0, 1.6, 0.0), (0.0, 0.0, 0.0, 1.0))
        time.sleep(0.08)

        c1_re = self.make_client("rejoin01", "Rejoin1")
        c1_re.join("4829", team=srv.TEAM_BLUE)
        c1_re.recv_json(srv.MSG_ROOM_STATE)
        c1_re.send_pose(1, (2.22, 1.6, 0.0), (0.0, 0.0, 0.0, 1.0))
        time.sleep(0.08)

        _, _, raw = self.http_req("GET", "/api/state?code=4829")
        snap = json.loads(raw.decode("utf-8"))
        p = next(item for item in snap["players"] if item["id"] == "rejoin01")
        self.assertAlmostEqual(p["headPos"][0], 2.22, places=2)

    # 33. Tier 5 S5: Chunked POST decodes cleanly or rejects without poisoning keep-alive
    def test_s5_chunked_post_does_not_silently_succeed_or_poison_keepalive(self) -> None:
        body = b'{"code":"CHK001"}'
        chunked_req = (
            b"POST /api/rooms HTTP/1.1\r\n"
            b"Host: 127.0.0.1\r\n"
            b"Content-Type: application/json\r\n"
            b"Transfer-Encoding: chunked\r\n"
            b"\r\n"
            + f"{len(body):x}\r\n".encode("ascii")
            + body
            + b"\r\n0\r\n\r\n"
        )
        with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
            sock.sendall(chunked_req)
            resp1 = self._recv_http_response(sock)
            status_line = resp1.splitlines()[0]
            if " 201 " in status_line:
                self.assertIn("CHK001", resp1)
                sock.sendall(b"GET /api/info HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n")
                resp2 = self._recv_http_response(sock)
                self.assertRegex(resp2.splitlines()[0], r"^HTTP/1\.[01]\s+200\b", resp2)
            else:
                self.assertRegex(status_line, r"^HTTP/1\.[01]\s+(400|411|501)\b")

    # 34. Tier 5 S2 Regression: Open .mjpg stream resumes immediately after TTL prune & re-upload
    def test_s2_mjpeg_resumes_after_ttl_prune_and_reupload(self) -> None:
        cid = "reup01"
        frame1 = b"\xff\xd8\xff\xe0\x00\x10FRAME1_INITIAL\xff\xd9"
        frame2 = b"\xff\xd8\xff\xe0\x00\x10FRAME2_RESUMED\xff\xd9"

        def read_mjpg_frame(resp: http.client.HTTPResponse) -> bytes:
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
            self.assertGreater(content_len, 0)
            return resp.read(content_len)

        st1, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame1, {"Content-Type": "image/jpeg"})
        self.assertEqual(st1, 200)

        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request("GET", f"/api/fpv/{cid}.mjpg")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)
            self.assertEqual(read_mjpg_frame(resp), frame1)

            slot = self.server._get_fpv_slot(cid)
            self.assertIsNotNone(slot)
            assert slot is not None
            with slot.cond:
                slot.updated_at = time.monotonic() - (srv.FPV_TTL_SEC + 10.0)
            self.server.prune_devices(time.monotonic())
            with self.server._fpv_lock:
                self.assertNotIn(cid, self.server._fpv_slots)

            st2, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame2, {"Content-Type": "image/jpeg"})
            self.assertEqual(st2, 200)
            self.assertEqual(read_mjpg_frame(resp), frame2)
        finally:
            conn.close()

    # 35. Tier 5 S4 Regression: Rejoin resets fire seq dedup and server-authoritative orb hits continue cleanly
    def test_s4_rejoin_resets_fire_and_hit_seq_dedup(self) -> None:
        st, _, _ = self.http_req("POST", "/api/rooms", {
            "code": "8904",
            "rules": {"maxPetals": 4, "shieldHp": 3, "duration": 80, "orbSpeed": 18, "winKo": 5},
        })
        self.assertEqual(st, 201)

        c1 = self.make_client("rejoinf1", "RejoinFire1")
        c2 = self.make_client("listen02", "Listener2")
        c1.join("8904", team=srv.TEAM_BLUE)
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.join("8904", team=srv.TEAM_RED)
        c2.recv_json(srv.MSG_ROOM_STATE)
        c1.send_pose(1, (0.0, 1.6, -0.5), (0.0, 0.0, 0.0, 1.0))
        c2.send_pose(1, (0.0, 1.6, 2.0), (0.0, 1.0, 0.0, 0.0))
        self.wait_state("8904", lambda s: any(p["id"] == "listen02" and abs(p["headPos"][2] - 2.0) < 0.05 for p in s["players"]))

        st_start, _, _ = self.http_req("POST", "/api/rooms/8904/start", {"countdown": 0})
        self.assertEqual(st_start, 200)
        c1.drain()
        c2.drain()

        c1.send_fire(seq=1, origin=(0.0, 1.26, -0.2), direction=(0.0, 0.0, 1.0), charged=0, team=srv.TEAM_BLUE)
        fire_pkt1 = c2.recv_type(srv.MSG_FIRE)
        orb1_id = srv.FIRE_STRUCT.unpack(fire_pkt1)[3]
        self.assertGreater(orb1_id, 0)

        hit_pkt1 = c2.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt1)[3], orb1_id)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt1)[4], 1)
        rs1 = self.wait_state("8904", lambda s: next(p["petals"] for p in s["players"] if p["id"] == "listen02") == 3)
        self.assertEqual(next(p["petals"] for p in rs1["players"] if p["id"] == "listen02"), 3)

        # Rejoin from a new UDP socket with the same client_id (client nextSeqId resets to 1)
        c1_re = self.make_client("rejoinf1", "RejoinFire1")
        c1_re.join("8904", team=srv.TEAM_BLUE)
        c1_re.recv_json(srv.MSG_ROOM_STATE)
        c2.drain()

        c1_re.send_fire(seq=1, origin=(0.0, 1.26, -0.2), direction=(0.0, 0.0, 1.0), charged=1, team=srv.TEAM_BLUE)
        fire_pkt2 = c2.recv_type(srv.MSG_FIRE)
        orb2_id = srv.FIRE_STRUCT.unpack(fire_pkt2)[3]
        self.assertGreater(orb2_id, orb1_id)
        self.assertEqual(srv.FIRE_STRUCT.unpack(fire_pkt2)[10], 1)

        hit_pkt2 = c2.recv_type(srv.MSG_HIT)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt2)[3], orb2_id)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit_pkt2)[4], 2)
        rs2 = self.wait_state("8904", lambda s: next(p["petals"] for p in s["players"] if p["id"] == "listen02") == 1)
        self.assertEqual(next(p["petals"] for p in rs2["players"] if p["id"] == "listen02"), 1)

    # 36. Tier 5 S5 Regression: Stacked Transfer-Encoding returns 501 + Connection: close, oversized trailers return 413
    def test_s5_stacked_transfer_encoding_returns_501(self) -> None:
        for te_header in ("gzip, chunked", "chunked, gzip", "chunked, chunked"):
            req = (
                b"POST /api/rooms HTTP/1.1\r\n"
                b"Host: 127.0.0.1\r\n"
                b"Content-Type: application/json\r\n"
                + f"Transfer-Encoding: {te_header}\r\n".encode("ascii")
                + b"\r\n0\r\n\r\n"
            )
            with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
                sock.sendall(req)
                resp = self._recv_http_response(sock)
                status_line = resp.splitlines()[0]
                self.assertRegex(status_line, r"^HTTP/1\.[01]\s+501\b", f"Expected 501 for {te_header}, got {resp}")
                self.assertIn("connection: close", resp.lower())

        # Oversized chunked trailer (>64 lines) must be rejected cleanly with 413 + Connection: close
        excess_trailers = b"".join(f"X-Trailer-{i}: val\r\n".encode("ascii") for i in range(70))
        body = b'{"code":"TRL001"}'
        trailer_req = (
            b"POST /api/rooms HTTP/1.1\r\n"
            b"Host: 127.0.0.1\r\n"
            b"Content-Type: application/json\r\n"
            b"Transfer-Encoding: chunked\r\n\r\n"
            + f"{len(body):x}\r\n".encode("ascii")
            + body
            + b"\r\n0\r\n"
            + excess_trailers
            + b"\r\n"
        )
        with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
            sock.sendall(trailer_req)
            resp = self._recv_http_response(sock)
            status_line = resp.splitlines()[0]
            self.assertRegex(status_line, r"^HTTP/1\.[01]\s+(400|413)\b", resp)
            self.assertIn("connection: close", resp.lower())

    # 37. Tier 5 Iter3 Challenge 1: Concurrent prune_devices() cannot drop FPV frame or wake .mjpg early
    def test_fpv_concurrent_prune_does_not_drop_frame_or_notify_early(self) -> None:
        cid = "racefpv1"
        frame1 = b"\xff\xd8\xff\xe0\x00\x10RACE_FPV_FRAME_1\xff\xd9"
        frame2 = b"\xff\xd8\xff\xe0\x00\x10RACE_FPV_FRAME_2\xff\xd9"

        def read_mjpg_frame(resp: http.client.HTTPResponse) -> bytes:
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
            self.assertGreater(content_len, 0)
            return resp.read(content_len)

        # Verify _fpv_created_cond only fires AFTER slot.frame and slot.updated_at are populated
        cond_cid = "racecond1"
        cond_frame = b"\xff\xd8\xff\xe0\x00\x10COND_ORDER_CHECK\xff\xd9"
        cond_ready = threading.Event()
        cond_observed: Dict[str, Any] = {}

        def wait_created() -> None:
            with self.server._fpv_lock:
                cond_ready.set()
                self.server._fpv_created_cond.wait_for(
                    lambda: cond_cid in self.server._fpv_slots, timeout=2.0
                )
                s = self.server._fpv_slots.get(cond_cid)
                if s is not None:
                    with s.cond:
                        cond_observed["frame"] = s.frame
                        cond_observed["seq"] = s.seq
                        cond_observed["updated_at"] = s.updated_at

        wt = threading.Thread(target=wait_created, daemon=True)
        wt.start()
        self.assertTrue(cond_ready.wait(timeout=1.0))
        st_c, _, _ = self.http_req_raw("POST", f"/api/fpv/{cond_cid}", cond_frame, {"Content-Type": "image/jpeg"})
        self.assertEqual(st_c, 200)
        wt.join(timeout=2.0)
        self.assertEqual(cond_observed.get("frame"), cond_frame)
        self.assertEqual(cond_observed.get("seq"), 1)
        self.assertGreater(cond_observed.get("updated_at", 0.0), 0.0)

        # Open .mjpg stream before any frame exists while prune_devices() hammers concurrently
        stop_prune = threading.Event()
        none_frame_seen: List[str] = []

        def prune_hammer() -> None:
            while not stop_prune.is_set():
                with self.server._fpv_lock:
                    for k, s in self.server._fpv_slots.items():
                        with s.cond:
                            if s.frame is None:
                                none_frame_seen.append(k)
                self.server.prune_devices(time.monotonic())

        pt = threading.Thread(target=prune_hammer, daemon=True)
        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request("GET", f"/api/fpv/{cid}.mjpg")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)

            pt.start()
            st1, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame1, {"Content-Type": "image/jpeg"})
            self.assertEqual(st1, 200)

            st_jpg1, _, jpg1 = self.http_req_raw("GET", f"/api/fpv/{cid}.jpg")
            self.assertEqual(st_jpg1, 200)
            self.assertEqual(jpg1, frame1)
            self.assertEqual(read_mjpg_frame(resp), frame1)

            # Burst of fresh uploads racing with continuous prune_devices()
            for idx in range(15):
                bcid = f"raceb_{idx}"
                bframe = b"\xff\xd8\xff\xe0\x00\x10BURST_" + f"{idx}".encode("ascii") + b"\xff\xd9"
                bst, _, _ = self.http_req_raw("POST", f"/api/fpv/{bcid}", bframe, {"Content-Type": "image/jpeg"})
                self.assertEqual(bst, 200)
                gst, _, gbytes = self.http_req_raw("GET", f"/api/fpv/{bcid}.jpg")
                self.assertEqual(gst, 200, f"Burst frame {bcid} was dropped by concurrent prune_devices")
                self.assertEqual(gbytes, bframe)

            # TTL-boundary re-upload racing with prune_devices()
            slot = self.server._get_fpv_slot(cid)
            self.assertIsNotNone(slot)
            assert slot is not None
            with slot.cond:
                slot.updated_at = time.monotonic() - (srv.FPV_TTL_SEC + 10.0)
            st2, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", frame2, {"Content-Type": "image/jpeg"})
            self.assertEqual(st2, 200)
            st_jpg2, _, jpg2 = self.http_req_raw("GET", f"/api/fpv/{cid}.jpg")
            self.assertEqual(st_jpg2, 200)
            self.assertEqual(jpg2, frame2)
            self.assertEqual(read_mjpg_frame(resp), frame2)
        finally:
            stop_prune.set()
            pt.join(timeout=1.5)
            conn.close()

        self.assertEqual(none_frame_seen, [], f"Found FpvSlot with frame=None in _fpv_slots: {none_frame_seen}")

    # 38. Tier 5 Iter3 Challenge 2a: Split Transfer-Encoding header lines rejected with 501 + Connection: close
    def test_split_transfer_encoding_headers_return_501(self) -> None:
        header_pairs = [
            "Transfer-Encoding: chunked\r\nTransfer-Encoding: gzip\r\n",
            "Transfer-Encoding: gzip\r\nTransfer-Encoding: chunked\r\n",
            "Transfer-Encoding: chunked\r\nTransfer-Encoding: chunked\r\n",
        ]
        body = b'{"code":"SPLT1"}'
        chunked_payload = f"{len(body):x}\r\n".encode("ascii") + body + b"\r\n0\r\n\r\n"

        for hdr_pair in header_pairs:
            for method, path in (("POST", "/api/rooms"), ("PATCH", "/api/rooms/4829/rules")):
                req = (
                    f"{method} {path} HTTP/1.1\r\n"
                    f"Host: 127.0.0.1\r\n"
                    f"Content-Type: application/json\r\n"
                    f"{hdr_pair}\r\n"
                ).encode("ascii") + chunked_payload
                with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
                    sock.sendall(req)
                    resp = self._recv_http_response(sock)
                    status_line = resp.splitlines()[0]
                    self.assertRegex(status_line, r"^HTTP/1\.[01]\s+501\b", f"Expected 501 for {hdr_pair!r}, got {resp}")
                    self.assertIn("connection: close", resp.lower())

    # 39. Tier 5 Iter3 Challenge 2b: POST /api/fpv/<cid> supports chunked JPEG and rejects stacked/split TE with 501
    def test_fpv_chunked_upload_and_stacked_te(self) -> None:
        cid = "chkfpv01"
        jpeg = b"\xff\xd8\xff\xe0\x00\x10CHUNKED_FPV_JPEG_PART1_PART2\xff\xd9"
        part1, part2 = jpeg[:14], jpeg[14:]
        chunked_body = (
            f"{len(part1):x}\r\n".encode("ascii") + part1 + b"\r\n"
            + f"{len(part2):x}\r\n".encode("ascii") + part2 + b"\r\n"
            + b"0\r\n\r\n"
        )
        req1 = (
            f"POST /api/fpv/{cid} HTTP/1.1\r\n"
            f"Host: 127.0.0.1\r\n"
            f"Content-Type: image/jpeg\r\n"
            f"Transfer-Encoding: chunked\r\n\r\n"
        ).encode("ascii") + chunked_body

        with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
            sock.sendall(req1)
            resp1 = self._recv_http_response(sock)
            self.assertRegex(resp1.splitlines()[0], r"^HTTP/1\.[01]\s+200\b", resp1)
            # Keep-alive remains intact after chunked POST /api/fpv/<cid>
            sock.sendall(f"GET /api/fpv/{cid}.jpg HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n".encode("ascii"))
            resp2 = self._recv_http_response(sock)
            self.assertRegex(resp2.splitlines()[0], r"^HTTP/1\.[01]\s+200\b", resp2)
            self.assertIn("CHUNKED_FPV_JPEG_PART1_PART2", resp2)

        # Oversized chunked POST /api/fpv/<cid> (> MAX_FPV_BYTES) -> 413 + Connection: close
        oversize = b"\xff\xd8" + (b"\x00" * (srv.MAX_FPV_BYTES + 1))
        req_over = (
            f"POST /api/fpv/{cid} HTTP/1.1\r\n"
            f"Host: 127.0.0.1\r\n"
            f"Content-Type: image/jpeg\r\n"
            f"Transfer-Encoding: chunked\r\n\r\n"
            f"{len(oversize):x}\r\n"
        ).encode("ascii") + oversize + b"\r\n0\r\n\r\n"
        with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
            sock.sendall(req_over)
            resp_over = self._recv_http_response(sock)
            self.assertRegex(resp_over.splitlines()[0], r"^HTTP/1\.[01]\s+413\b", resp_over)
            self.assertIn("connection: close", resp_over.lower())

        # Stacked & split TE on POST /api/fpv/<cid> -> 501 + Connection: close
        for te_lines in (
            "Transfer-Encoding: chunked\r\nTransfer-Encoding: gzip\r\n",
            "Transfer-Encoding: gzip, chunked\r\n",
        ):
            req_bad = (
                f"POST /api/fpv/{cid} HTTP/1.1\r\n"
                f"Host: 127.0.0.1\r\n"
                f"Content-Type: image/jpeg\r\n"
                f"{te_lines}\r\n0\r\n\r\n"
            ).encode("ascii")
            with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
                sock.sendall(req_bad)
                resp_bad = self._recv_http_response(sock)
                self.assertRegex(resp_bad.splitlines()[0], r"^HTTP/1\.[01]\s+501\b", resp_bad)
                self.assertIn("connection: close", resp_bad.lower())

    # 40. Tier 5 Iter3 Challenge 2c: Stalled Content-Length body returns 408 + Connection: close
    def test_stalled_content_length_returns_408_and_closes(self) -> None:
        orig_timeout = srv.HTTP_BODY_TIMEOUT_SEC
        srv.HTTP_BODY_TIMEOUT_SEC = 0.2
        try:
            cases = [
                ("POST /api/rooms", "application/json", b'{"co'),
                ("POST /api/fpv/stall01", "image/jpeg", b"\xff\xd8\xff\xe0"),
            ]
            for target, ctype, partial in cases:
                req = (
                    f"{target} HTTP/1.1\r\n"
                    f"Host: 127.0.0.1\r\n"
                    f"Content-Type: {ctype}\r\n"
                    f"Content-Length: 100\r\n\r\n"
                ).encode("ascii") + partial
                with socket.create_connection(("127.0.0.1", self.http_port), timeout=2.0) as sock:
                    t0 = time.monotonic()
                    sock.sendall(req)
                    resp = self._recv_http_response(sock)
                    elapsed = time.monotonic() - t0
                    self.assertRegex(resp.splitlines()[0], r"^HTTP/1\.[01]\s+408\b", resp)
                    self.assertIn("connection: close", resp.lower())
                    self.assertLess(elapsed, 1.5)
        finally:
            srv.HTTP_BODY_TIMEOUT_SEC = orig_timeout

    # 41. Tier 5 Iter3 Challenge 3: REST room code normalization consistency
    def test_rest_room_code_normalization_consistency(self) -> None:
        st, _, raw = self.http_req("POST", "/api/rooms", {"code": "ROOM-12345"})
        self.assertEqual(st, 201)
        created = json.loads(raw.decode("utf-8"))
        self.assertEqual(created["code"], "ROOM1234")

        st_s, _, raw_s = self.http_req("GET", "/api/state?code=ROOM-12345")
        self.assertEqual(st_s, 200)
        self.assertEqual(json.loads(raw_s.decode("utf-8"))["code"], "ROOM1234")

        conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
        try:
            conn.request("GET", "/api/stream?code=ROOM-12345")
            resp = conn.getresponse()
            self.assertEqual(resp.status, 200)
            line = resp.readline().decode("utf-8")
            while not line.startswith("data: "):
                line = resp.readline().decode("utf-8")
            self.assertEqual(json.loads(line[6:].strip())["code"], "ROOM1234")
        finally:
            conn.close()

        st_p, _, raw_p = self.http_req("PATCH", "/api/rooms/ROOM-12345/rules", {"maxPetals": 6})
        self.assertEqual(st_p, 200)
        self.assertEqual(json.loads(raw_p.decode("utf-8"))["rules"]["maxPetals"], 6)

        st_d, _, raw_d = self.http_req("POST", "/api/rooms/ROOM-12345/demo", {"count": 1})
        self.assertEqual(st_d, 200)
        demo_snap = json.loads(raw_d.decode("utf-8"))
        self.assertEqual(demo_snap["spawned"], 1)
        bot_id = demo_snap["players"][0]["id"]
        bot_team = demo_snap["players"][0]["team"]

        st_st, _, raw_st = self.http_req("POST", "/api/rooms/ROOM-12345/start", {"countdown": 0})
        self.assertEqual(st_st, 200)
        self.assertEqual(json.loads(raw_st.decode("utf-8"))["state"], "PLAYING")

        st_sw, _, raw_sw = self.http_req("POST", f"/api/rooms/ROOM-12345/players/{bot_id}/switch", {"team": 1 - bot_team})
        self.assertEqual(st_sw, 200)
        self.assertEqual(json.loads(raw_sw.decode("utf-8"))["players"][0]["team"], 1 - bot_team)

        st_rs, _, raw_rs = self.http_req("POST", "/api/rooms/ROOM-12345/reset", {})
        self.assertEqual(st_rs, 200)
        self.assertEqual(json.loads(raw_rs.decode("utf-8"))["state"], "WAITING")

        st_dd, _, raw_dd = self.http_req("DELETE", "/api/rooms/ROOM-12345/demo")
        self.assertEqual(st_dd, 200)
        self.assertEqual(json.loads(raw_dd.decode("utf-8"))["removed"], 1)

        st_del, _, raw_del = self.http_req("DELETE", "/api/rooms/ROOM-12345")
        self.assertEqual(st_del, 200)
        self.assertEqual(json.loads(raw_del.decode("utf-8"))["deleted"], "ROOM1234")

        st_gone, _, _ = self.http_req("GET", "/api/state?code=ROOM-12345")
        self.assertEqual(st_gone, 404)
        st_punct, _, _ = self.http_req("GET", "/api/state?code=---")
        self.assertEqual(st_punct, 404)

    # 42. room_codes.py Reservation, Expiry Pruning & SQLite Connection Closing
    def test_room_codes_reservation_and_sqlite_closing(self) -> None:
        self.assertIsNotNone(room_codes, "room_codes.py must be importable in Server/")
        assert room_codes is not None
        with tempfile.TemporaryDirectory() as tmpdir:
            db_path = os.path.join(tmpdir, "codes.sqlite3")
            closed_flags: List[bool] = []
            orig_connect = sqlite3.connect

            class _TrackedConn:
                def __init__(self, inner: sqlite3.Connection) -> None:
                    self._inner = inner

                def __enter__(self):
                    return self._inner.__enter__()

                def __exit__(self, *args):
                    return self._inner.__exit__(*args)

                def __getattr__(self, name: str):
                    return getattr(self._inner, name)

                def close(self) -> None:
                    closed_flags.append(True)
                    self._inner.close()

            with patch.object(room_codes.sqlite3, "connect", side_effect=lambda *a, **kw: _TrackedConn(orig_connect(*a, **kw))):
                code1 = room_codes.reserve_code(db_path)
                code2 = room_codes.reserve_code(db_path)

            self.assertIsNotNone(code1)
            self.assertIsNotNone(code2)
            assert code1 is not None and code2 is not None
            self.assertRegex(code1, r"^\d{4}$")
            self.assertRegex(code2, r"^\d{4}$")
            self.assertNotEqual(code1, code2)
            self.assertEqual(len(closed_flags), 2, "Every reserve_code() call must close its SQLite connection")

            # Expired leases are pruned and reusable
            with closing(orig_connect(db_path)) as db, db:
                db.execute("UPDATE rooms SET expires = 1 WHERE code = ?", (int(code1),))
            code3 = room_codes.reserve_code(db_path)
            self.assertIsNotNone(code3)
            with closing(orig_connect(db_path)) as db:
                rows = {row[0] for row in db.execute("SELECT code FROM rooms")}
            self.assertIn(int(code2), rows)
            self.assertIn(int(code3), rows)

    # 43. Cloud Room Code HTTP Integration (PICOARENA_ROOM_CODE_URL / PICOARENA_ROOM_CODE_TOKEN)
    def test_cloud_room_code_http_integration(self) -> None:
        # Validation: missing token or non-HTTPS non-localhost URL rejected
        with patch.dict(os.environ, {"PICOARENA_ROOM_CODE_URL": "http://127.0.0.1:8766/v1/room-codes", "PICOARENA_ROOM_CODE_TOKEN": ""}, clear=False):
            with self.assertRaises(ValueError):
                srv.ArenaServer(host="127.0.0.1", http_port=0, udp_port=0, default_room=None, quiet=True)
        with patch.dict(os.environ, {"PICOARENA_ROOM_CODE_URL": "http://example.com/v1/room-codes", "PICOARENA_ROOM_CODE_TOKEN": "tok" * 10}, clear=False):
            with self.assertRaises(ValueError):
                srv.ArenaServer(host="127.0.0.1", http_port=0, udp_port=0, default_room=None, quiet=True)

        expected_token = "secret_cloud_room_token_123456"
        issued = iter(["7391", "8426"])
        seen_auth: List[str] = []
        fail_next = {"flag": False}

        class _MockCloudHandler(BaseHTTPRequestHandler):
            def log_message(self, format: str, *args: Any) -> None:
                return

            def do_POST(self) -> None:
                seen_auth.append(self.headers.get("Authorization", ""))
                if fail_next["flag"] or self.headers.get("Authorization") != f"Bearer {expected_token}":
                    body = json.dumps({"error": "unavailable"}).encode("utf-8")
                    self.send_response(503)
                    self.send_header("Content-Type", "application/json")
                    self.send_header("Content-Length", str(len(body)))
                    self.end_headers()
                    self.wfile.write(body)
                    return
                code = next(issued)
                body = json.dumps({"code": code, "leaseSeconds": 86400}).encode("utf-8")
                self.send_response(201)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)

        cloud_httpd = ThreadingHTTPServer(("127.0.0.1", 0), _MockCloudHandler)
        cloud_port = cloud_httpd.server_address[1]
        cloud_thread = threading.Thread(target=cloud_httpd.serve_forever, kwargs={"poll_interval": 0.1}, daemon=True)
        cloud_thread.start()
        cloud_srv: Optional[srv.ArenaServer] = None
        try:
            env = {
                "PICOARENA_ROOM_CODE_URL": f"http://127.0.0.1:{cloud_port}/v1/room-codes",
                "PICOARENA_ROOM_CODE_TOKEN": expected_token,
            }
            with patch.dict(os.environ, env, clear=False):
                cloud_srv = srv.ArenaServer(
                    host="127.0.0.1",
                    http_port=0,
                    udp_port=0,
                    discovery_port=get_free_udp_port(),
                    default_room=None,
                    quiet=True,
                )
            cloud_srv.broadcast_addrs = ["127.0.0.1"]
            cloud_srv.start()

            def req(method: str, path: str, body: Optional[Dict[str, Any]] = None) -> Tuple[int, Dict[str, Any]]:
                conn = http.client.HTTPConnection("127.0.0.1", cloud_srv.http_port, timeout=3.0)
                try:
                    hdrs = {"Content-Type": "application/json"} if body is not None else {}
                    raw_b = json.dumps(body).encode("utf-8") if body is not None else None
                    conn.request(method, path, body=raw_b, headers=hdrs)
                    resp = conn.getresponse()
                    return resp.status, json.loads(resp.read().decode("utf-8"))
                finally:
                    conn.close()

            st_info, info = req("GET", "/api/info")
            self.assertEqual(st_info, 200)
            self.assertTrue(info["cloudRoomCodes"])

            # Custom room code rejected when cloud room codes are enabled
            st_custom, _ = req("POST", "/api/rooms", {"code": "1234"})
            self.assertEqual(st_custom, 400)

            # Auto code reserves from cloud HTTP endpoint with Bearer token
            st_ok, created = req("POST", "/api/rooms", {})
            self.assertEqual(st_ok, 201)
            self.assertEqual(created["code"], "7391")
            self.assertEqual(seen_auth[-1], f"Bearer {expected_token}")

            # Direct _generate_room_code() also calls cloud service
            self.assertEqual(cloud_srv._generate_room_code(), "8426")

            # Cloud service outage returns 503
            fail_next["flag"] = True
            st_err, err_data = req("POST", "/api/rooms", {})
            self.assertEqual(st_err, 503)
            self.assertIn("error", err_data)
        finally:
            if cloud_srv is not None:
                cloud_srv.stop()
            cloud_httpd.shutdown()
            cloud_httpd.server_close()
            cloud_thread.join(timeout=1.5)

    # 44. Server-Authoritative Oriented Shield Plane Block (damage=0) vs Outer Edge Body Hit (damage=1)
    def test_oriented_shield_plane_block_and_outer_edge_hit(self) -> None:
        identity = [0.0, 0.0, 0.0, 1.0]
        sideways = [0.0, math.sqrt(0.5), 0.0, math.sqrt(0.5)]
        self.assertAlmostEqual(
            srv.ArenaServer._shield_hit([0.0, 0.0, -1.0], [0.0, 0.0, 1.0], [0.0, 0.0, 0.0], identity, 2.0),
            1.0,
        )
        self.assertIsNone(
            srv.ArenaServer._shield_hit([0.0, 0.0, -1.0], [0.0, 0.0, 1.0], [0.0, 0.0, 0.0], sideways, 2.0)
        )

        code = "9123"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        blue = self.make_client("blue9123", "Blue", "PC", session_key=uuid.uuid4().hex)
        red = self.make_client("red09123", "Red", "PC", session_key=uuid.uuid4().hex)
        blue.join(code, srv.TEAM_BLUE)
        red.join(code, srv.TEAM_RED)
        self.wait_state(code, lambda s: len(s["players"]) == 2)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        self.wait_state(code, lambda s: s["state"] == "PLAYING")
        blue.send_pose(1, (0.0, 1.6, 0.0), (0.0, 0.0, 0.0, 1.0))
        red.send_pose(
            1,
            (0.0, 1.6, 3.0),
            (0.0, 0.0, 0.0, 1.0),
            shield_active=1,
            shield_pos=(0.0, 1.26, 2.2),
            shield_rot=(0.0, 0.0, 0.0, 1.0),
        )
        self.wait_state(code, lambda s: any(p["id"] == "red09123" and p["shieldActive"] for p in s["players"]))
        blue.drain()
        red.drain()

        # Center shot hits shield plane -> damage == 0, petals untouched
        blue.send_fire(1, (0.0, 1.26, 0.5), (0.0, 0.0, 1.0), charged=0, team=srv.TEAM_BLUE)
        block = srv.HIT_STRUCT.unpack(blue.recv_type(srv.MSG_HIT))
        self.assertEqual(block[4], 0)
        self.assertEqual(block[2], b"red09123")
        snap_after_block = self.wait_state(code, lambda s: True)
        self.assertEqual(next(p["petals"] for p in snap_after_block["players"] if p["id"] == "red09123"), 4)

        # The visible outer shield face must block, including where it extends past the old radius.
        blue.send_fire(2, (0.5, 1.26, 0.5), (0.0, 0.0, 1.0), charged=0, team=srv.TEAM_BLUE)
        self.assertEqual(srv.HIT_STRUCT.unpack(blue.recv_type(srv.MSG_HIT))[4], 0)
        snap_edge = self.wait_state(code, lambda s: any(i["kind"] == "shield" and i["pos"][0] == 0.5 for i in s["impacts"]))
        self.assertEqual(next(p["petals"] for p in snap_edge["players"] if p["id"] == "red09123"), 4)

        # Move the shield aside. The shot passes outside its face and hits the chest.
        red.send_pose(
            2, (0.0, 1.6, 3.0), tuple(identity), shield_active=1,
            shield_pos=(-0.22, 1.26, 2.2), shield_rot=tuple(identity),
        )
        self.wait_state(code, lambda s: any(p["id"] == "red09123" and p["shieldPos"][0] == -0.22 for p in s["players"]))
        blue.send_fire(3, (0.36, 1.26, 0.5), (0.0, 0.0, 1.0), charged=0, team=srv.TEAM_BLUE)
        self.assertEqual(srv.HIT_STRUCT.unpack(blue.recv_type(srv.MSG_HIT))[4], 1)
        snap_chest = self.wait_state(code, lambda s: next(p["petals"] for p in s["players"] if p["id"] == "red09123") == 3)
        chest_impact = next(i["pos"] for i in snap_chest["impacts"] if i["kind"] == "hit")
        self.assertAlmostEqual(chest_impact[0], 0.36)
        self.assertLess(chest_impact[2], 3.0)

        # A shot above the chest volume still collides with the head.
        red.send_pose(3, (0.0, 1.6, 3.0), tuple(identity))
        self.wait_state(code, lambda s: any(p["id"] == "red09123" and not p["shieldActive"] for p in s["players"]))
        blue.send_fire(4, (0.15, 1.9, 0.5), (0.0, 0.0, 1.0), charged=0, team=srv.TEAM_BLUE)
        self.assertEqual(srv.HIT_STRUCT.unpack(blue.recv_type(srv.MSG_HIT))[4], 1)
        snap_head = self.wait_state(code, lambda s: next(p["petals"] for p in s["players"] if p["id"] == "red09123") == 2)
        self.assertTrue(any(i["kind"] == "hit" and i["pos"][1] == 1.9 for i in snap_head["impacts"]))

    # 45. MSG_TRACKING (0x15) Shared Anchor Publish/Locate, Auto-PAUSE Clock Freeze & Resume Shift
    def test_msg_tracking_0x15_shared_anchor_pause_and_resume(self) -> None:
        self.assertEqual(srv.MSG_CLIENT_ANNOUNCE, 0x14)
        self.assertEqual(srv.MSG_TRACKING, 0x15)

        code = "7281"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        blue_key = uuid.uuid4().hex
        red_key = uuid.uuid4().hex
        blue = self.make_client("pico0001", "蓝方头显", "PICO", session_key=blue_key)
        red = self.make_client("pico0002", "红方头显", "PICO", session_key=red_key)
        anchor = str(uuid.uuid4())

        for i, client in enumerate((blue, red)):
            client.join(code, i)
            client.recv_json(srv.MSG_ROOM_STATE)
            client.send_pose(1, (0.0, 1.6, float(i)), (0.0, 0.0, 0.0, 1.0))

        # Second PICO cannot publish anchor (only first non-bot PICO can)
        red.tracking(str(uuid.uuid4()), True, publish=True)
        time.sleep(0.08)
        self.assertEqual(self.wait_state(code, lambda s: True)["anchorId"], "")

        # First PICO publishes shared anchor -> room.anchorId set
        blue.tracking(anchor, True, publish=True)
        st_pub = self.wait_state(code, lambda s: s["anchorId"] == anchor)
        self.assertEqual(st_pub["anchorOwnerId"], "pico0001")
        self.assertTrue(next(p["located"] for p in st_pub["players"] if p["id"] == "pico0001"))
        self.assertFalse(next(p["located"] for p in st_pub["players"] if p["id"] == "pico0002"))

        # Wrong anchor UUID on red keeps red unlocated and blocks /start with 409
        red.tracking(str(uuid.uuid4()), True)
        time.sleep(0.05)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start")[0], 409)

        # Matching anchor UUID on red marks red located -> /start returns 200
        red.tracking(anchor, True)
        self.wait_state(code, lambda s: s["canStart"])
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        self.wait_state(code, lambda s: s["state"] == "PLAYING")

        # Set a pending invuln_until & respawn_at to verify pause-duration shift on resume
        with self.server.lock:
            room = self.server.rooms[code]
            base_now = time.monotonic()
            room.players["pico0001"].invuln_until = base_now + 2.0
            room.players["pico0002"].alive = False
            room.players["pico0002"].respawn_at = base_now + 5.0
            orig_invuln = room.players["pico0001"].invuln_until
            orig_respawn = room.players["pico0002"].respawn_at

        # Red loses tracking -> match enters PAUSED and freezes timeLeft
        red.tracking("", False)
        paused = self.wait_state(code, lambda s: s["state"] == "PAUSED")
        self.assertTrue(paused["paused"])
        self.assertFalse(next(p["located"] for p in paused["players"] if p["id"] == "pico0002"))
        time.sleep(0.22)
        still_paused = self.wait_state(code, lambda s: s["state"] == "PAUSED")
        self.assertEqual(still_paused["timeLeft"], paused["timeLeft"])

        # Reconnect red from a new UDP port with matching sessionKey + re-locate -> resumes PLAYING!
        rejoined = self.make_client(red.client_id, red.name, "PICO", session_key=red_key)
        rejoined.join(code)
        rejoined.recv_json(srv.MSG_ROOM_STATE)
        blue.tracking(anchor, True)
        blue.send_pose(2, (0.0, 1.6, 0.0), (0.0, 0.0, 0.0, 1.0))
        rejoined.tracking(anchor, True)
        rejoined.send_pose(2, (0.0, 1.6, 1.0), (0.0, 0.0, 0.0, 1.0))
        resumed = self.wait_state(code, lambda s: s["state"] == "PLAYING")
        self.assertFalse(resumed["paused"])
        self.assertTrue(next(p["located"] for p in resumed["players"] if p["id"] == "pico0002"))
        self.assertLessEqual(resumed["timeLeft"], paused["timeLeft"])
        with self.server.lock:
            self.assertGreater(self.server.rooms[code].players["pico0001"].invuln_until, orig_invuln + 0.15)
            self.assertGreater(self.server.rooms[code].players["pico0002"].respawn_at, orig_respawn + 0.15)

    # 46. sessionKey Hijack Protection & RoomError for Started/Missing Rooms
    def test_session_key_hijack_protection_and_room_error(self) -> None:
        code = "7399"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        legit_key = uuid.uuid4().hex
        legit = self.make_client("sec00001", "LegitPICO", "PICO", session_key=legit_key)
        legit.join(code, team=srv.TEAM_BLUE)
        legit.recv_json(srv.MSG_ROOM_STATE)
        legit_addr = legit.sock.getsockname()

        # Hijacker with wrong sessionKey is silently rejected
        hijack_wrong = self.make_client("sec00001", "EvilName", "PC", session_key=uuid.uuid4().hex)
        hijack_wrong.join(code, team=srv.TEAM_RED)
        hijack_wrong.expect_no_type(srv.MSG_ROOM_STATE, duration=0.2)

        # Hijacker omitting sessionKey is also rejected
        hijack_empty = self.make_client("sec00001", "EvilEmpty", "PC", session_key=None)
        hijack_empty.join(code, team=srv.TEAM_RED)
        hijack_empty.expect_no_type(srv.MSG_ROOM_STATE, duration=0.2)

        # Spoofed switch_team / leave / tracking from hijacker socket are rejected
        hijack_wrong.switch_team(srv.TEAM_RED)
        hijack_wrong.tracking(str(uuid.uuid4()), True, publish=True)
        hijack_wrong.leave()
        time.sleep(0.1)

        with self.server.lock:
            p = self.server.rooms[code].players["sec00001"]
            self.assertEqual(p.name, "LegitPICO")
            self.assertEqual(p.team, srv.TEAM_BLUE)
            self.assertEqual(p.addr, legit_addr)
            self.assertEqual(self.server.rooms[code].anchor_id, "")

        # Matching sessionKey from a new socket succeeds
        reconn = self.make_client("sec00001", "LegitPICO", "PICO", session_key=legit_key)
        reconn.join(code, team=srv.TEAM_BLUE)
        rs = reconn.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(rs["code"], code)
        with self.server.lock:
            self.assertEqual(self.server.rooms[code].players["sec00001"].addr, reconn.sock.getsockname())

        # Start match -> new outsider joining already-started room gets RoomError
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        late = self.make_client("late0001", "LatePC", "PC", session_key=uuid.uuid4().hex)
        late.join(code)
        late_err = late.recv_json(srv.MSG_ROOM_STATE)
        self.assertIn("已开始", late_err.get("error", ""))

    # 47. Windows LAN Discovery (os.name == "nt") Fallback & Per-Adapter Beacon Broadcast
    def test_windows_discovery_broadcast_and_lan_fallback(self) -> None:
        with patch.object(srv.os, "name", "nt"):
            with patch.object(srv.socket, "gethostbyname_ex", return_value=("HOST", [], ["127.0.0.1", "169.254.1.9", "192.168.50.12", "10.0.0.8"])):
                lan_ips, _ = srv.discover_lan_interfaces()
        self.assertIn("192.168.50.12", lan_ips)
        self.assertIn("10.0.0.8", lan_ips)
        self.assertNotIn("169.254.1.9", lan_ips)
        self.assertLess(lan_ips.index("192.168.50.12"), lan_ips.index("10.0.0.8"))

        win_srv = srv.ArenaServer(host="0.0.0.0", default_room=None, quiet=True)
        win_srv.lan_ips = ["192.168.44.131", "192.168.43.142"]
        win_srv.broadcast_addrs = ["255.255.255.255"]
        with patch.object(srv.os, "name", "nt"):
            with patch.object(srv.socket, "socket") as socket_factory:
                win_srv._send_discovery_beacon()
        sender = socket_factory.return_value.__enter__.return_value
        self.assertEqual(sender.bind.call_args_list, [call(("192.168.44.131", 0)), call(("192.168.43.142", 0))])
        self.assertEqual(
            sender.sendto.call_args_list,
            [call(win_srv.build_discovery_beacon(), ("255.255.255.255", win_srv.discovery_port))] * 2,
        )

    # 48. Desktop-Only & Bot-Only Rooms Never Falsely Stall in PAUSED
    def test_desktop_and_bot_only_rooms_do_not_pause(self) -> None:
        code = "7455"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code, "demoCount": 1})[0], 201)
        pc = self.make_client("desk7455", "DesktopPC", "PC", session_key=uuid.uuid4().hex)
        pc.join(code, team=srv.TEAM_BLUE)
        pc.recv_json(srv.MSG_ROOM_STATE)

        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        # Simulate PC going quiet past TRACKING_TIMEOUT_SEC (2.5s) -> room with no PICO still stays PLAYING
        with self.server.lock:
            room = self.server.rooms[code]
            room.players["desk7455"].last_seen = time.monotonic() - (srv.TRACKING_TIMEOUT_SEC + 1.0)
            self.server._tick_room(room, 0.033, time.monotonic())
            self.assertEqual(room.state, srv.STATE_PLAYING)
        snap = self.wait_state(code, lambda s: s["state"] == "PLAYING")
        self.assertFalse(snap["paused"])

    # 49. Protocol V3: 0x05 PING / 0x06 PONG RTT + 0x04 POSE_BATCH Snapshot Delivery
    def test_v3_pose_batch_and_rtt_ping_pong(self) -> None:
        code = "7501"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        c1 = self.make_client("v3p00001", "V3-Blue", "PICO")
        c2 = self.make_client("v3p00002", "V3-Red", "PICO")
        c1.send_ctrl(srv.MSG_JOIN_ROOM, {"id": c1.client_id, "name": c1.name, "device": "PICO", "code": code, "team": 0, "proto": 3})
        c2.send_ctrl(srv.MSG_JOIN_ROOM, {"id": c2.client_id, "name": c2.name, "device": "PICO", "code": code, "team": 1, "proto": 3})
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.recv_json(srv.MSG_ROOM_STATE)

        # PING -> PONG with RTT reporting & default fpv_demand == 0
        c1.send_packet(srv.PING_RTT_STRUCT.pack(srv.MSG_PING, 123456, 7, 18))
        pong = c1.recv_type(srv.MSG_PONG, timeout=1.0)
        self.assertEqual(len(pong), srv.PONG_STRUCT.size)
        mtype, echoed_ms, pseq, srv_ms, demand, tfps = srv.PONG_STRUCT.unpack(pong)
        self.assertEqual(mtype, srv.MSG_PONG)
        self.assertEqual(echoed_ms, 123456)
        self.assertEqual(pseq, 7)
        self.assertGreaterEqual(srv_ms, 0)
        self.assertEqual(demand, 0)
        self.assertEqual(tfps, 0)

        # Verify rttMs surfaced in spectator state
        st, _, raw = self.http_req("GET", f"/api/state?code={code}")
        self.assertEqual(st, 200)
        p1_dto = next(p for p in json.loads(raw.decode("utf-8"))["players"] if p["id"] == c1.client_id)
        self.assertAlmostEqual(p1_dto["rttMs"], 18.0, places=1)

        # Send pose from c1 -> c2 receives batched 0x04 POSE_BATCH instead of raw 0x01 POSE
        c1.send_pose(seq=10, head_pos=(0.75, 1.55, -0.5), head_rot=(0.0, 0.0, 0.0, 1.0))
        batch_pkt = c2.recv_type(srv.MSG_POSE_BATCH, timeout=1.0)
        b_type, b_srv_ms, b_count = srv.POSE_BATCH_HEADER_STRUCT.unpack_from(batch_pkt, 0)
        self.assertEqual(b_type, srv.MSG_POSE_BATCH)
        self.assertEqual(b_count, 1)
        self.assertEqual(len(batch_pkt), srv.POSE_BATCH_HEADER_STRUCT.size + srv.POSE_ENTRY_STRUCT.size)
        entry = srv.POSE_ENTRY_STRUCT.unpack_from(batch_pkt, srv.POSE_BATCH_HEADER_STRUCT.size)
        self.assertEqual(srv.normalize_client_id(entry[1]), c1.client_id)
        self.assertEqual(entry[2], 10)
        self.assertAlmostEqual(entry[3], 0.75, places=3)

    # 50. Protocol V3: Timestamped 44B FIRE + Staggered Redundant Delivery for FIRE/HIT
    def test_v3_timestamped_fire_and_staggered_hit_redundancy(self) -> None:
        code = "7502"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        c1 = self.make_client("v3f00001", "V3-Atk", "PC")
        c2 = self.make_client("v3f00002", "V3-Vic", "PC")
        c1.send_ctrl(srv.MSG_JOIN_ROOM, {"id": c1.client_id, "name": c1.name, "device": "PC", "code": code, "team": 0, "proto": 3})
        c2.send_ctrl(srv.MSG_JOIN_ROOM, {"id": c2.client_id, "name": c2.name, "device": "PC", "code": code, "team": 1, "proto": 3})
        c1.recv_json(srv.MSG_ROOM_STATE)
        c2.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)

        c2.send_pose(seq=1, head_pos=(0.0, 1.5, 2.0), head_rot=(0.0, 1.0, 0.0, 0.0))
        time.sleep(0.03)
        c1.send_fire(seq=1, origin=(0.0, 1.5, 0.0), direction=(0.0, 0.0, 1.0), charged=False, team=0)

        # V3 peer receives 44-byte FIRE (40B base + 4B uint32 server_ms) AND staggered redundant retry ~16ms later
        fire1 = c2.recv_type(srv.MSG_FIRE, timeout=1.0)
        fire2 = c2.recv_type(srv.MSG_FIRE, timeout=1.0)
        self.assertEqual(len(fire1), srv.FIRE_STRUCT.size + srv.FIRE_TS_STRUCT.size)
        self.assertEqual(fire1, fire2)

        # Authoritative hit also delivers staggered retry to V3 clients
        hit1 = c2.recv_type(srv.MSG_HIT, timeout=1.0)
        hit2 = c2.recv_type(srv.MSG_HIT, timeout=1.0)
        self.assertEqual(hit1, hit2)
        self.assertEqual(srv.HIT_STRUCT.unpack(hit1)[4], 1)

    # 51. On-Demand FPV Watch Push (0x23 FPV_CTRL) & ETag/If-None-Match 304 Not Modified
    def test_on_demand_fpv_watch_and_etag_304(self) -> None:
        cid = "fpvdem01"
        cli = self.make_client(cid, "PICO-Demand", "PICO")
        cli.send_ctrl(
            srv.MSG_CLIENT_ANNOUNCE,
            {"id": cid, "name": "PICO-Demand", "device": "PICO", "proto": 3, "appState": "Playing"},
        )
        ctrl0 = cli.recv_type(srv.MSG_FPV_CTRL, timeout=1.0)
        self.assertEqual(srv.FPV_CTRL_STRUCT.unpack(ctrl0), (srv.MSG_FPV_CTRL, 0, 0))

        # Director starts watching -> immediate UDP push wakes headset at level 2 (10fps)
        st, _, raw = self.http_req("POST", "/api/fpv-watch", {"ids": [cid], "level": 2, "exclusive": True})
        self.assertEqual(st, 200)
        self.assertEqual(json.loads(raw.decode("utf-8"))["watching"][cid], 2)
        ctrl1 = cli.recv_type(srv.MSG_FPV_CTRL, timeout=1.0)
        self.assertEqual(srv.FPV_CTRL_STRUCT.unpack(ctrl1), (srv.MSG_FPV_CTRL, 2, 10))

        # Director stops watching -> immediate UDP push turns headset FPV off (level 0)
        st_off, _, _ = self.http_req("POST", "/api/fpv-watch", {"ids": [], "level": 0, "exclusive": True})
        self.assertEqual(st_off, 200)
        ctrl2 = cli.recv_type(srv.MSG_FPV_CTRL, timeout=1.0)
        self.assertEqual(srv.FPV_CTRL_STRUCT.unpack(ctrl2), (srv.MSG_FPV_CTRL, 0, 0))

        # Upload JPEG -> GET returns ETag -> second GET with If-None-Match returns 304 empty body
        jpg = b"\xff\xd8\xff\xe0\x00\x10JFIF\x00\x01\x01\x00\x00\x01\x00\x01\x00\x00\xff\xd9"
        st_up, _, _ = self.http_req_raw("POST", f"/api/fpv/{cid}", jpg, {"Content-Type": "image/jpeg"})
        self.assertEqual(st_up, 200)
        st_g1, hdrs1, body1 = self.http_req_raw("GET", f"/api/fpv/{cid}.jpg")
        self.assertEqual(st_g1, 200)
        self.assertEqual(body1, jpg)
        etag = hdrs1.get("etag")
        self.assertTrue(etag)
        st_g2, _, body2 = self.http_req_raw("GET", f"/api/fpv/{cid}.jpg", headers={"If-None-Match": etag})
        self.assertEqual(st_g2, 304)
        self.assertEqual(body2, b"")

    # 52. Lag-Compensated Hit Detection Rewinds Moving Target by Shooter Half-RTT
    def test_lag_compensated_hit_on_moving_target(self) -> None:
        code = "7504"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        atk = self.make_client("lc_atk01", "Atk", "PC")
        vic = self.make_client("lc_vic01", "Vic", "PC")
        atk.join(code, team=0)
        vic.join(code, team=1)
        atk.recv_json(srv.MSG_ROOM_STATE)
        vic.recv_json(srv.MSG_ROOM_STATE)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)

        # Combined one-way delays can rewind up to 400ms.
        with self.server.lock:
            room = self.server.rooms[code]
            p_atk = room.players["lc_atk01"]
            p_vic = room.players["lc_vic01"]
            p_atk.rtt_ms = 800.0
            now = time.monotonic()
            p_vic.head_pos = [0.0, 1.5, 2.0]
            p_vic.pose_history.clear()
            p_vic.record_pose_history(now - .42)
            p_vic.record_pose_history(now - .40)
            p_vic.head_pos = [2.2, 1.5, 2.0]
            p_vic.record_pose_history(now - .10)
            p_vic.record_pose_history(now)
            orb = room.spawn_orb(p_atk, [0.0, 1.5, 1.6], [0.0, 0.0, 1.0], False, srv.TEAM_BLUE, lag_comp_sec=0.4)
            hit_changed = self.server._tick_orbs(room, 0.04, now)
            self.assertTrue(hit_changed, "Lag-compensated orb should register hit at target's 400ms-ago position")
            self.assertEqual(p_vic.petals, room.rules.max_petals - 1)
            self.assertIsNotNone(orb)

    def test_waiting_bot_team_slots_and_real_anchor_gate(self) -> None:
        code = "7622"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        pico = self.make_client("pico7622", "Pico", "PICO")
        pico.join(code, team=0)
        pico.recv_json(srv.MSG_ROOM_STATE)
        base = f"/api/rooms/{code}"
        st, _, raw = self.http_req("POST", base + "/bots", {"action": "fill"})
        self.assertEqual(st, 200)
        snap = json.loads(raw)
        self.assertEqual(snap["spawned"], 5)
        self.assertFalse(snap["canStart"])
        self.assertEqual(sum(p["located"] for p in snap["players"] if p["isBot"]), 5)
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)
        st, _, raw = self.http_req("POST", base + "/bots", {"action": "remove", "team": 1})
        self.assertEqual(st, 200)
        self.assertEqual([p["team"] for p in json.loads(raw)["players"]].count(1), 2)
        self.assertEqual(self.http_req("POST", base + "/bots", {"action": "add", "team": 0})[0], 200)
        self.assertEqual(self.http_req("POST", base + "/bots", {"action": "add", "team": True})[0], 400)
        st, _, raw = self.http_req("POST", base + "/bots", {"action": "clear"})
        self.assertEqual(st, 200)
        self.assertEqual([p["id"] for p in json.loads(raw)["players"]], ["pico7622"])

    def test_bot_shield_and_overdrive_use_match_authority(self) -> None:
        from unittest.mock import patch

        room = srv.ArenaRoom("AI22")
        now = time.monotonic()
        blue = room.spawn_demo_bot(now, team=srv.TEAM_BLUE)
        red = room.spawn_demo_bot(now, team=srv.TEAM_RED)
        room.start_match(countdown=0)
        room.combat_v4 = True
        blue.bot_next_fire = red.bot_next_fire = now + 5
        red.head_pos = [0, 1.60, 3.20]
        red.bot_home_x, red.bot_home_z = 0, 3.20
        room.spawn_orb(blue, [0, 1.24, 2.35], [0, 0, 1], False, srv.TEAM_BLUE)
        with patch.object(srv.random, "random", return_value=0.0):
            self.server._tick_demo_bots(room, .01, now, [])
        self.assertTrue(red.shield_active)
        self.assertEqual(red.shield_raised_at, now)
        self.server._tick_orbs(room, .02, now + .02, [])
        self.assertEqual(red.parries, 1)
        self.assertEqual(red.shield_hp, red.max_shield_hp)
        self.assertEqual(red.energy, 30)
        red.energy = 100
        self.server._tick_demo_bots(room, .01, now + .03, [])
        self.assertEqual(red.energy, 0)
        self.assertAlmostEqual(red.overdrive_until - (now + .03), 6.0)
        self.assertTrue(any(e["kind"] == "overdrive" and e["actorId"] == red.client_id for e in room.events))

    def test_golden_point_expiry_preserves_draw_and_respawn_cap(self) -> None:
        room = srv.ArenaRoom("OT22", srv.RoomRules())
        blue = room.spawn_demo_bot(time.monotonic(), team=srv.TEAM_BLUE)
        red = room.spawn_demo_bot(time.monotonic(), team=srv.TEAM_RED)
        room.start_match(countdown=0)
        room.combat_v4 = True
        room.time_left = .01
        now = time.monotonic()
        red.alive, red.petals, red.respawn_at = False, 0, now + .3
        self.server._tick_room(room, .02, now, [])
        self.assertTrue(room.overtime)
        self.assertEqual((room.time_left, blue.petals, red.petals), (20, 1, 0))
        self.server._tick_room(room, .31, now + .31, [])
        self.assertTrue(red.alive)
        self.assertEqual(red.petals, 1)
        self.assertGreater(blue.energy, 0)
        room.time_left = .01
        self.server._tick_room(room, .02, now + .33, [])
        self.assertEqual((room.state, room.winner, room.decisive_ko), (srv.STATE_SUMMARY, -1, False))

    # 53. Concurrency Stress: 4 Concurrent 30FPS SSE Viewers + 6-Player 60Hz UDP Stay Low Latency
    def test_shared_sse_cache_and_low_udp_rtt_under_load(self) -> None:
        code = "7505"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code, "demoCount": 4})[0], 201)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)

        stop_sse = threading.Event()
        sse_counts = [0, 0, 0, 0]

        def _sse_worker(idx: int) -> None:
            conn = http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3.0)
            try:
                conn.request("GET", f"/api/stream?code={code}")
                resp = conn.getresponse()
                while not stop_sse.is_set() and sse_counts[idx] < 12:
                    line = resp.readline()
                    if not line:
                        break
                    if line.startswith(b"data: "):
                        sse_counts[idx] += 1
            except Exception:
                pass
            finally:
                conn.close()

        threads = [threading.Thread(target=_sse_worker, args=(i,), daemon=True) for i in range(4)]
        for t in threads:
            t.start()

        probe = self.make_client("rtt_prb1", "Probe", "PC")
        probe.send_ctrl(srv.MSG_JOIN_ROOM, {"id": probe.client_id, "name": "Probe", "device": "PC", "code": code, "proto": 3})
        probe.recv_json(srv.MSG_ROOM_STATE)

        rtts_ms: List[float] = []
        for seq in range(1, 21):
            t0 = time.monotonic()
            probe.send_packet(srv.PING_RTT_STRUCT.pack(srv.MSG_PING, seq * 10, seq, 0))
            probe.recv_type(srv.MSG_PONG, timeout=1.0)
            rtts_ms.append((time.monotonic() - t0) * 1000.0)
            time.sleep(0.01)

        stop_sse.set()
        for t in threads:
            t.join(timeout=2.0)

        rtts_ms.sort()
        p95_ms = rtts_ms[int(len(rtts_ms) * 0.95) - 1]
        self.assertLess(p95_ms, 25.0, f"UDP p95 RTT under 4 concurrent SSE viewers too high: {p95_ms:.2f}ms")
        self.assertTrue(all(c >= 5 for c in sse_counts), f"All 4 SSE viewers should stream smoothly: {sse_counts}")

    # 54. PICO 4 Ultra Enterprise Wi-Fi 7 Telemetry + Host NIC Diagnostics
    def test_wifi_telemetry_and_server_net_diagnostics(self) -> None:
        cli = self.make_client("pico7w01", "PICO-4UE-1", "PICO")
        cli.send_ctrl(
            srv.MSG_CLIENT_ANNOUNCE,
            {
                "id": cli.client_id,
                "name": "PICO-4UE-1",
                "device": "PICO",
                "appState": "Playing",
                "proto": 3,
                "rttMs": 2.4,
                "wifiFreqMhz": 6175,
                "wifiRssi": -48,
                "wifiLinkMbps": 2400,
                "wifiStd": 8,
            },
        )
        time.sleep(0.08)

        st_dev, _, raw_dev = self.http_req("GET", "/api/devices")
        self.assertEqual(st_dev, 200)
        devs = json.loads(raw_dev.decode("utf-8"))["devices"]
        me = next((d for d in devs if d["id"] == cli.client_id), None)
        self.assertIsNotNone(me)
        self.assertEqual(me["wifiFreqMhz"], 6175)
        self.assertEqual(me["wifiBand"], "6GHz")
        self.assertEqual(me["wifiRssi"], -48)
        self.assertEqual(me["wifiLinkMbps"], 2400)
        self.assertEqual(me["wifiStd"], 8)
        self.assertEqual(me["wifiStdLabel"], "Wi-Fi 7")
        self.assertAlmostEqual(me["rttMs"], 2.4, places=1)

        st_info, _, raw_info = self.http_req("GET", "/api/info")
        self.assertEqual(st_info, 200)
        info = json.loads(raw_info.decode("utf-8"))
        self.assertIn("serverNet", info)
        self.assertIn("media", info)
        self.assertIn("isWireless", info["serverNet"])
        self.assertIn("ready", info["media"])

    # 55. Fallback ffmpeg Cast Bridge Is Strictly On-Demand (Zero Idle Wi-Fi Pull)
    def test_fallback_cast_worker_is_strictly_on_demand(self) -> None:
        cid = "picoidl1"
        st, _, raw = self.http_req(
            "POST",
            f"/api/fpv/{cid}/cast",
            {"castUrl": "http://192.168.10.21:8080/cast", "rtmpUrl": "rtmp://192.168.10.21:1935/live/vr"},
        )
        self.assertEqual(st, 200)
        body = json.loads(raw.decode("utf-8"))
        self.assertFalse(body["mediaMtxReady"])
        # Because nobody is watching FPV, fallback ffmpeg worker must NOT be spawned
        with self.server._cast_lock:
            self.assertNotIn(cid, self.server._cast_workers)

    # 56. Embedded MediaMTX Zero-Transcoding Integration: Dynamic Path + Sideline + Live RTMP->WHEP
    def test_mediamtx_end_to_end_path_sync_and_whep_proxy(self) -> None:
        mtx_bin = srv._MediaMtxManager.find_binary()
        if not mtx_bin:
            self.skipTest("MediaMTX binary not installed")

        mtx_srv = srv.ArenaServer(
            host="127.0.0.1",
            http_port=0,
            udp_port=0,
            discovery_port=0,
            default_room="7601",
            quiet=True,
            enable_mediamtx=True,
            mediamtx_ephemeral_ports=True,
        )
        mtx_srv.broadcast_addrs = ["127.0.0.1"]
        pub_proc: Optional[subprocess.Popen[bytes]] = None
        try:
            mtx_srv.start()
            self.assertIsNotNone(mtx_srv._mediamtx)
            assert mtx_srv._mediamtx is not None
            self.assertTrue(mtx_srv._mediamtx.is_running())

            def req(method: str, path: str, body: Any = None, content_type: str = "application/json") -> Tuple[int, Dict[str, str], bytes]:
                conn = http.client.HTTPConnection("127.0.0.1", mtx_srv.http_port, timeout=8.0)
                try:
                    hdrs: Dict[str, str] = {}
                    raw_b: Optional[bytes] = None
                    if body is not None:
                        hdrs["Content-Type"] = content_type
                        raw_b = body if isinstance(body, (bytes, bytearray)) else json.dumps(body).encode("utf-8")
                    conn.request(method, path, body=raw_b, headers=hdrs)
                    resp = conn.getresponse()
                    return resp.status, {k.lower(): v for k, v in resp.getheaders()}, resp.read()
                finally:
                    conn.close()

            st_i, _, raw_i = req("GET", "/api/info")
            self.assertEqual(st_i, 200)
            info = json.loads(raw_i.decode("utf-8"))
            self.assertTrue(info["media"]["ready"])
            rtmp_port = info["media"]["rtmpPort"]
            self.assertGreater(rtmp_port, 0)

            # Sideline external camera source validation & registration
            st_bad, _, _ = req("POST", "/api/sideline/source", {"url": "file:///etc/passwd"})
            self.assertEqual(st_bad, 400)
            st_side, _, raw_side = req("POST", "/api/sideline/source", {"url": f"rtmp://127.0.0.1:{rtmp_port}/extcam"})
            self.assertEqual(st_side, 200)
            self.assertEqual(json.loads(raw_side.decode("utf-8"))["whepUrl"], "/api/whep/sideline")

            # Register a PICO Enterprise headset RTMP stream -> zero-transcoding MediaMTX path (no ffmpeg worker!)
            cid = "picoent1"
            src_rtmp = f"rtmp://127.0.0.1:{rtmp_port}/pico_src_1"
            st_c, _, raw_c = req("POST", f"/api/fpv/{cid}/cast", {"castUrl": "http://127.0.0.1:8080/c", "rtmpUrl": src_rtmp})
            self.assertEqual(st_c, 200)
            cdata = json.loads(raw_c.decode("utf-8"))
            self.assertTrue(cdata["mediaMtxReady"])
            self.assertEqual(cdata["whepUrl"], f"/api/whep/{cid}")
            with mtx_srv._cast_lock:
                self.assertEqual(len(mtx_srv._cast_workers), 0, "MediaMTX mode must not spawn ffmpeg workers")

            # Live end-to-end zero-transcoding verification if ffmpeg with libopenh264 is available
            ffmpeg_bin = shutil.which("ffmpeg")
            if ffmpeg_bin:
                pub_proc = subprocess.Popen(
                    [
                        ffmpeg_bin,
                        "-nostdin",
                        "-loglevel", "error",
                        "-re",
                        "-f", "lavfi",
                        "-i", "testsrc=size=320x180:rate=15",
                        "-t", "15",
                        "-pix_fmt", "yuv420p",
                        "-vcodec", "libopenh264",
                        "-b:v", "400k",
                        "-g", "15",
                        "-an",
                        "-f", "flv",
                        src_rtmp,
                    ],
                    stdin=subprocess.DEVNULL,
                    stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL,
                )
                # Wait until synthetic RTMP publisher is online in MediaMTX before triggering on-demand WHEP pull
                pub_ready = False
                deadline = time.monotonic() + 6.0
                while time.monotonic() < deadline:
                    st_p, raw_p = mtx_srv._mediamtx._api_json("GET", "/v3/paths/get/pico_src_1")
                    if st_p == 200 and b'"ready":true' in raw_p.replace(b" ", b""):
                        pub_ready = True
                        break
                    time.sleep(0.15)
                self.assertTrue(pub_ready, "Synthetic RTMP publisher failed to come online in MediaMTX")
                # Minimal valid WebRTC recvonly H.264 SDP Offer for WHEP handshake
                sdp_offer = (
                    "v=0\r\n"
                    "o=- 4611731400430051336 2 IN IP4 127.0.0.1\r\n"
                    "s=-\r\n"
                    "t=0 0\r\n"
                    "a=group:BUNDLE 0\r\n"
                    "a=msid-semantic: WMS\r\n"
                    "m=video 9 UDP/TLS/RTP/SAVPF 96\r\n"
                    "c=IN IP4 0.0.0.0\r\n"
                    "a=rtcp:9 IN IP4 0.0.0.0\r\n"
                    "a=ice-ufrag:pico\r\n"
                    "a=ice-pwd:picoarenalocaltestpassword1234\r\n"
                    "a=ice-options:trickle\r\n"
                    "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF\r\n"
                    "a=setup:actpass\r\n"
                    "a=mid:0\r\n"
                    "a=recvonly\r\n"
                    "a=rtcp-mux\r\n"
                    "a=rtpmap:96 H264/90000\r\n"
                    "a=fmtp:96 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f\r\n"
                ).encode("utf-8")
                st_w, hdrs_w, body_w = req("POST", f"/api/whep/{cid}", sdp_offer, content_type="application/sdp")
                self.assertEqual(st_w, 201, f"WHEP handshake failed: status={st_w}, body={body_w[:200]!r}")
                answer_text = body_w.decode("utf-8", errors="ignore")
                self.assertIn("v=0", answer_text)
                self.assertIn("H264", answer_text)
                loc = hdrs_w.get("location", "")
                self.assertTrue(loc.startswith(f"/api/whep-session/fpv_{cid}/"), f"Unexpected Location: {loc}")
                st_del, _, _ = req("DELETE", loc)
                self.assertIn(st_del, (200, 204))
        finally:
            if pub_proc is not None:
                try:
                    pub_proc.terminate()
                    pub_proc.wait(timeout=2.0)
                except Exception:
                    try:
                        pub_proc.kill()
                    except Exception:
                        pass
            mtx_srv.stop()

    # 57. Offline Enterprise ArUco Marker Anchor (marker:<id>) + Printable Board Route
    def test_minimum_court_two_headsets_can_start_and_restore_after_restart(self):
        with tempfile.TemporaryDirectory() as directory:
            self.server.court_directory = Path(directory)
            code = "7942"
            room = self.server.create_room(code, manual_court=True)
            anchor = room.anchor_id
            for team in (0, 1):
                client = self.make_client(f"small_{team}", f"PICO {team}", "PICO")
                client.join(code, team=team, requires_arena_alignment=True)
                client.recv_json(srv.MSG_ROOM_STATE)
                client.tracking(anchor, True, courtWidth=2.0, courtLength=3.0, courtSampleId=str(team + 1) * 32)
            state = self.wait_state(code, lambda s: len(s["players"]) == 2 and s["canStart"])
            self.assertEqual((state["courtWidth"], state["courtLength"]), (2.0, 3.0))
            self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
            self.wait_state(code, lambda s: s["state"] == "PLAYING")
            fresh = srv.ArenaServer(default_room=None, quiet=True, court_directory=Path(directory))
            restored = fresh.create_room(code, manual_court=True)
            self.assertEqual(restored.anchor_id, anchor)
            self.assertEqual(restored.court_size, (2.0, 3.0))

    def test_c6e19191_court_bounds_and_bot_positions(self):
        room = srv.ArenaRoom("7621")
        for bad in (0, -1, None, True, float("nan"), float("inf"), 21):
            self.assertFalse(room.accept_court_measurement({"courtWidth": bad, "courtLength": 3.0}))
            self.assertFalse(room.accept_court_measurement({"courtWidth": 2.0, "courtLength": bad}))
        self.assertFalse(room.accept_court_measurement({"courtWidth": 1.99, "courtLength": 3.0}))
        self.assertFalse(room.accept_court_measurement({"courtWidth": 2.0, "courtLength": 2.99}))
        self.assertIsNone(room.court_size)
        self.assertTrue(room.accept_court_measurement({"courtWidth": 2.0, "courtLength": 3.0}))
        for team in (0, 1):
            bot = room.add_or_update_player(f"bot{team}", "bot", "PC", team,
                                            ("127.0.0.1", 3304 + team), time.monotonic())
            bot.is_bot = True
            bot.bot_home_x = 4
            bot.bot_home_z = -4
            poses = {p.client_id: tuple(p.head_pos) for p in room.players.values()}
            srv.ArenaServer._move_bot(room, bot, poses, 1, .25, True)
            self.assertTrue(room.court_contains(bot.head_pos))
            self.assertEqual(bot.head_pos[2] > srv.COURT_MID_Z, team == 1)

    def test_four_corners_require_matching_dimensions_and_current_revision(self) -> None:
        code = "7625"
        base = f"/api/rooms/{code}"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        blue = self.make_client("manual_blue", "Blue", "PICO")
        red = self.make_client("manual_red", "Red", "PICO")
        blue.join(code, team=0, requires_arena_alignment=True)
        red.join(code, team=1, requires_arena_alignment=True)
        blue.recv_json(srv.MSG_ROOM_STATE)
        red.recv_json(srv.MSG_ROOM_STATE)
        status, _, raw = self.http_req("POST", base + "/anchor", {"mode": "manual"})
        self.assertEqual(status, 200)
        first = json.loads(raw)["anchorId"]
        self.assertTrue(first.startswith("manual:"))
        blue.tracking(first, True)
        blue.list_rooms()
        blue.recv_json(srv.MSG_ROOM_LIST)
        self.assertFalse(self.wait_state(code, lambda s: len(s["players"]) == 2)["canStart"])
        measured = {"courtWidth": 4.2, "courtLength": 6.1}
        blue.tracking(first, True, **measured)
        self.wait_state(code, lambda s: s["courtWidth"] == 4.2)
        red.tracking(first, True, courtWidth=5.0, courtLength=6.1)
        red.list_rooms()
        red.recv_json(srv.MSG_ROOM_LIST)
        mismatch = self.wait_state(code, lambda s: s["courtConflict"])
        self.assertEqual(mismatch["courtWidth"], 4.2)
        self.assertTrue(all(p["located"] for p in mismatch["players"]))
        self.assertFalse(mismatch["canStart"])
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)
        red.tracking(first, True, **measured)
        self.wait_state(code, lambda s: s["canStart"])
        status, _, raw = self.http_req("POST", base + "/anchor", {"mode": "manual"})
        self.assertEqual(status, 200)
        repeated = json.loads(raw)
        self.assertEqual(repeated["anchorId"], first)
        self.assertTrue(repeated["canStart"])

        restart = {"mode": "restartManual", "expectedAnchorId": first}
        status, _, raw = self.http_req("POST", base + "/anchor", restart)
        self.assertEqual(status, 200)
        self.assertFalse(json.loads(raw)["canStart"])
        self.assertEqual(self.http_req("POST", base + "/anchor", restart)[0], 409)
        current = json.loads(raw)["anchorId"]
        self.assertNotEqual(current, first)

        blue.tracking(current, True, **measured)
        red.tracking(first, True, **measured)
        waiting = self.wait_state(code, lambda s: any(p["located"] for p in s["players"]))
        self.assertFalse(waiting["canStart"])
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)
        red.tracking(current, True, **measured)
        self.wait_state(code, lambda s: s["canStart"])
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 200)
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)
        status, _, raw = self.http_req("POST", base + "/reset", {})
        self.assertEqual(status, 200)
        following = json.loads(raw)
        self.assertEqual(following["anchorId"], current)
        self.assertEqual(following["courtWidth"], 4.2)
        self.assertTrue(following["canStart"])

        with self.server.lock:
            self.server.rooms[code].state = srv.STATE_SUMMARY
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 200)

    def test_manual_corner_nudges_survive_rejoin_and_require_headset_ack(self) -> None:
        code = "7624"
        base = f"/api/rooms/{code}"
        status, _, raw = self.http_req("POST", "/api/rooms", {"code": code, "calibration": "fourCorners"})
        self.assertEqual(status, 201)
        anchor = json.loads(raw)["anchorId"]
        device = self.make_client("corner_blue", "Blue")
        device.join(code, team=0, requires_arena_alignment=True)
        device.recv_json(srv.MSG_ROOM_STATE)
        measured = {"courtWidth": 4.2, "courtLength": 6.1}
        device.tracking(anchor, True, **measured)
        self.wait_state(code, lambda s: s["canStart"])

        offset = {"id": "corner_blue", "axis": "z", "step": -1, "corner": 2, "expectedAnchorId": anchor}
        self.assertEqual(self.http_req("POST", base + "/offset", {**offset, "corner": True})[0], 400)
        self.assertEqual(self.http_req("POST", base + "/offset", {**offset, "expectedAnchorId": ""})[0], 409)
        status, _, raw = self.http_req("POST", base + "/offset", offset)
        self.assertEqual(status, 200)
        pending = json.loads(raw)
        self.assertFalse(pending["canStart"])
        player = pending["players"][0]
        revision = player["offsetRevision"]
        self.assertEqual(player["courtCornerOffsets"], [0, 0, 0, 0, 0, -.01, 0, 0])

        device.tracking(anchor, True, **measured)
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)
        device.tracking(anchor, True, offsetRevision=revision, **measured)
        self.wait_state(code, lambda s: s["canStart"])
        device.leave()
        self.wait_state(code, lambda s: not s["players"])
        device.join(code, team=0, requires_arena_alignment=True)
        rejoined = self.wait_state(code, lambda s: s["players"])
        self.assertFalse(rejoined["canStart"])
        self.assertEqual(rejoined["players"][0]["offsetRevision"], revision)
        self.assertEqual(rejoined["players"][0]["courtCornerOffsets"], player["courtCornerOffsets"])
        device.tracking(anchor, True, offsetRevision=revision, **measured)
        self.wait_state(code, lambda s: s["canStart"])

        reset_status, _, raw = self.http_req("POST", base + "/offset", {**offset, "axis": "reset"})
        self.assertEqual(reset_status, 200)
        self.assertNotIn("courtCornerOffsets", json.loads(raw)["players"][0])
        self.assertEqual(self.http_req("POST", base + "/offset", offset)[0], 200)
        status, _, raw = self.http_req("POST", base + "/anchor", {"mode": "restartManual", "expectedAnchorId": anchor})
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(raw)["players"][0]["offsetRevision"], 0)
        self.assertNotIn("courtCornerOffsets", json.loads(raw)["players"][0])

    def test_current_measurements_do_not_oscillate_or_reuse_history(self):
        room = self.server.create_room("7631", manual_court=True)
        now = time.monotonic()
        devices = []
        for i in range(2):
            addr = ("127.0.0.1", 3360 + i)
            player = room.add_or_update_player(f"dev{i}", "PICO", "PICO", i, addr, now)
            self.server.addr_room[addr] = (room.code, player.client_id)
            devices.append(player)

        def report(i, sample, size):
            player = devices[i]
            body = dict(id=player.client_id, anchorId=room.anchor_id, located=True, headsetWorn=True,
                        courtSampleId=sample * 32, courtWidth=size[0], courtLength=size[1])
            with patch.object(self.server, "_dispatch_udp"):
                self.server._handle_tracking(body, player.addr, time.monotonic())

        old, new = (2.868, 6.496), (3.715, 6.095)
        report(0, "a", old)
        report(1, "b", old)
        report(0, "", (0, 0))
        report(0, "c", new)
        for _ in range(3):
            report(1, "b", old)
            report(0, "c", new)
            report(0, "a", old)
            self.assertEqual(room.court_size, new)
        self.assertTrue(all(p.is_located(room.anchor_id, time.monotonic()) for p in devices))
        self.assertFalse(room.ready_to_play(time.monotonic()))
        report(1, "d", new)
        self.assertTrue(room.ready_to_play(time.monotonic()))

    def test_resurvey_ignores_saved_dimensions_with_another_headset_in_room(self):
        with tempfile.TemporaryDirectory() as directory:
            server = srv.ArenaServer(default_room=None, quiet=True, court_directory=Path(directory))
            room = server.create_room("7623", manual_court=True)
            now = time.monotonic()
            addr = ("127.0.0.1", 3334)
            player = room.add_or_update_player("pico", "PICO", "PICO", 0, addr, now)
            server.addr_room[addr] = (room.code, "pico")
            old_size = (2.181, 3.03)

            def measure(sample, size, **extra):
                report = dict(id="pico", anchorId=room.anchor_id, located=True, headsetWorn=True,
                              courtSampleId=sample * 32, courtWidth=size[0], courtLength=size[1])
                report.update(extra)
                with patch.object(server, "_dispatch_udp"):
                    server._handle_tracking(report, addr, now)

            measure("a", old_size)
            room.add_or_update_player("other", "PICO", "PICO", 1, ("127.0.0.1", 3335), now)
            measure("b", (4.1, 6.1), headsetWorn=False)
            measure("b", (4.1, 6.1), offsetRevision=3)
            measure("b", (4.1, 6.1), anchorId="manual:" + "0" * 32)
            self.assertFalse(player.tracking)
            self.assertEqual(room.court_size, old_size)
            measure("b", (4.1, 6.1))
            self.assertTrue(player.tracking)
            self.assertEqual(room.court_size, (4.1, 6.1))
            self.assertTrue(room.court_contains([2.0, 1.6, srv.COURT_MID_Z]))
            measure("c", (5.0, 7.0), replaceCourt=list(old_size))
            measure("b", (4.1, 6.1))  # Late packet from a superseded measurement.
            self.assertEqual(room.court_size, (5.0, 7.0))
            self.assertEqual(player.court_sample_id, "c" * 32)
            room.state = srv.STATE_PLAYING
            measure("d", (4.2, 6.2))
            self.assertFalse(player.tracking)
            self.assertEqual(room.court_size, (5.0, 7.0))

            restored = srv.ArenaServer(default_room=None, quiet=True, court_directory=Path(directory))
            room = restored.create_room("7623", manual_court=True)
            self.assertEqual(room.court_size, (5.0, 7.0))
            server = restored
            player = room.add_or_update_player("pico", "PICO", "PICO", 0, addr, now)
            server.addr_room[addr] = (room.code, "pico")
            measure("e", (3.715, 6.095))
            self.assertEqual(room.court_size, (3.715, 6.095))
            self.assertTrue(room.ready_to_play(now))

    def test_calibrated_headset_removal_retains_seat_and_saved_sample(self) -> None:
        code = "7622"
        base = f"/api/rooms/{code}"
        status, _, raw = self.http_req("POST", "/api/rooms", {"code": code, "calibration": "fourCorners"})
        self.assertEqual(status, 201)
        anchor = json.loads(raw)["anchorId"]
        device = self.make_client("presence_blue", "PICO Blue")
        device.join(code, team=0, requires_arena_alignment=True)
        device.recv_json(srv.MSG_ROOM_STATE)
        measured = {"courtWidth": 4.2, "courtLength": 6.1, "courtSampleId": "c" * 32}
        device.tracking(anchor, True, headsetWorn=True, **measured)
        self.wait_state(code, lambda s: s["canStart"])

        device.tracking(anchor, True, headsetWorn=False, **measured)
        paused = self.wait_state(code, lambda s: not s["canStart"])
        self.assertFalse(paused["players"][0]["headsetWorn"])
        self.assertFalse(paused["players"][0]["located"])
        self.assertEqual(paused["players"][0]["courtSampleId"], measured["courtSampleId"])
        self.assertEqual(self.http_req("POST", base + "/start", {"countdown": 0})[0], 409)

        with self.server.lock:
            room = self.server.rooms[code]
            player = next(iter(room.players.values()))
            player.last_seen = time.monotonic() - srv.PLAYER_TIMEOUT_SEC - 1
        retained = self.wait_state(code, lambda s: s["players"] and not s["players"][0]["online"])
        self.assertEqual(retained["players"][0]["courtSampleId"], measured["courtSampleId"])

        device.tracking(anchor, True, headsetWorn=True, **measured)
        recovered = self.wait_state(code, lambda s: s["canStart"])
        self.assertTrue(recovered["players"][0]["headsetWorn"])
        self.assertEqual(recovered["players"][0]["courtSampleId"], measured["courtSampleId"])

        device.tracking(anchor, False, headsetWorn=True, courtSampleId="")
        cleared = self.wait_state(code, lambda s: not s["canStart"])
        self.assertEqual(cleared["players"][0]["courtSampleId"], "")

    def test_court_survives_process_restart_but_not_explicit_reset(self) -> None:
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.server.court_directory = Path(tmp.name)
        code = "7611"
        base = f"/api/rooms/{code}"
        room = self.server.create_room(code, manual_court=True)
        anchor = room.anchor_id
        device = self.make_client("old", "PICO")
        device.join(code, team=0, requires_arena_alignment=True)
        device.recv_json(srv.MSG_ROOM_STATE)
        measured = {"courtWidth": 4.2, "courtLength": 6.1, "courtSampleId": "c" * 32}
        device.tracking(anchor, True, **measured)
        self.wait_state(code, lambda snap: snap["canStart"])
        self.assertEqual(self.http_req("POST", base + "/offset", {
            "id": "old", "expectedAnchorId": anchor, "axis": "yaw", "step": 1,
        })[0], 200)

        def restart():
            server = srv.ArenaServer(default_room=None, quiet=True, court_directory=Path(tmp.name))
            return server, server.create_room(code, manual_court=True)

        fresh, restored = restart()
        self.assertEqual(restored.anchor_id, anchor)
        self.assertEqual(restored.court_size, (4.2, 6.1))
        self.assertFalse(restored.players)
        self.assertFalse(restored.ready_to_play(time.monotonic()))
        addr = ("127.0.0.1", 3333)
        player = restored.add_or_update_player("new", "PICO", "PICO", 0, addr, time.monotonic())
        fresh.addr_room[addr] = (code, "new")
        with patch.object(fresh, "_dispatch_udp"):
            report = dict(measured, id="new", anchorId=anchor, located=True)
            fresh._handle_tracking(report, addr, time.monotonic())
            self.assertFalse(player.tracking)
            self.assertEqual(player.calibration, (0, 0, .5))
            fresh._handle_tracking(dict(report, offsetRevision=1), addr, time.monotonic())
            self.assertTrue(player.tracking)
        self.assertEqual(self.http_req("POST", base + "/anchor",
            {"mode": "restartManual", "expectedAnchorId": anchor})[0], 200)
        _, reset = restart()
        self.assertNotEqual(reset.anchor_id, anchor)
        self.assertEqual(reset.anchor_id, room.anchor_id)
        self.assertIsNone(reset.court_size)
        self.assertFalse(reset.sample_offsets)
        self.server.delete_room(code)
        self.assertNotEqual(restart()[1].anchor_id, reset.anchor_id)

    def test_manual_alignment_confirmation_follows_sample_and_revision(self) -> None:
        code = "7623"
        base = f"/api/rooms/{code}"
        status, _, raw = self.http_req("POST", "/api/rooms", {"code": code, "calibration": "fourCorners"})
        self.assertEqual(status, 201)
        anchor = json.loads(raw)["anchorId"]
        device = self.make_client("confirm_blue", "Blue PICO")
        device.join(code, team=0, requires_arena_alignment=True)
        device.recv_json(srv.MSG_ROOM_STATE)
        sample = "a" * 32
        measured = {"courtWidth": 4.2, "courtLength": 6.1}
        device.tracking(anchor, True, courtSampleId=sample, **measured)
        ready = self.wait_state(code, lambda snap: snap["canStart"])
        self.assertFalse(ready["players"][0]["alignmentConfirmed"])
        confirm = {"id": "confirm_blue", "expectedAnchorId": anchor,
                   "expectedOffsetRevision": 0, "expectedSampleId": sample}

        def confirm_at(**changes):
            return self.http_req("POST", base + "/confirm-alignment", {**confirm, **changes})

        self.assertEqual(confirm_at(expectedSampleId="b" * 32)[0], 409)
        status, _, raw = confirm_at()
        self.assertEqual(status, 200)
        self.assertTrue(json.loads(raw)["players"][0]["alignmentConfirmed"])

        device.tracking(anchor, False, courtSampleId=sample, **measured)
        self.wait_state(code, lambda snap: not snap["canStart"])
        device.tracking(anchor, True, courtSampleId=sample, **measured)
        self.wait_state(code, lambda snap: snap["players"][0]["alignmentConfirmed"])

        status, _, raw = self.http_req("POST", base + "/offset", {
            "id": "confirm_blue", "expectedAnchorId": anchor, "axis": "yaw", "step": 1,
        })
        self.assertEqual(status, 200)
        adjusted = json.loads(raw)["players"][0]
        self.assertFalse(adjusted["alignmentConfirmed"])
        self.assertEqual(adjusted["offsetYaw"], .5)
        revision = adjusted["offsetRevision"]
        self.assertEqual(confirm_at(expectedOffsetRevision=revision)[0], 409)

        device.tracking(anchor, True, offsetRevision=revision, courtSampleId=sample, **measured)
        self.wait_state(code, lambda snap: snap["canStart"])
        self.assertEqual(confirm_at()[0], 409)
        self.assertEqual(confirm_at(expectedOffsetRevision=revision)[0], 200)

        new_sample = "b" * 32
        device.tracking(anchor, True, offsetRevision=revision, courtSampleId=new_sample, **measured)
        remeasured = self.wait_state(code, lambda snap: snap["players"][0]["courtSampleId"] == new_sample)
        self.assertFalse(remeasured["players"][0]["alignmentConfirmed"])
        self.assertEqual(confirm_at(expectedOffsetRevision=revision)[0], 409)
        self.assertEqual(confirm_at(expectedOffsetRevision=revision, expectedSampleId=new_sample)[0], 200)

    def test_offline_marker_anchor_and_printable_board(self) -> None:
        st_b, hdrs_b, body_b = self.http_req_raw("GET", "/marker-print")
        self.assertEqual(st_b, 200)
        self.assertIn("text/html", hdrs_b.get("content-type", ""))
        board_html = body_b.decode("utf-8")
        self.assertIn("DICT_4X4_50", board_html)
        self.assertNotIn("https://cdn", board_html)

        code = "7620"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        p1 = self.make_client("picent_a", "PICO-A", "PICO")
        p2 = self.make_client("picent_b", "PICO-B", "PICO")
        p1.join(code, team=0, requires_arena_alignment=True)
        p2.join(code, team=1, requires_arena_alignment=True)
        p1.recv_json(srv.MSG_ROOM_STATE)
        p2.recv_json(srv.MSG_ROOM_STATE)

        # A headset in large-space mode cannot choose the room origin by itself.
        p1.tracking("lbe:origin", True, publish=True)
        p1.list_rooms()
        p1.recv_json(srv.MSG_ROOM_LIST)
        waiting = self.wait_state(code, lambda s: len(s["players"]) == 2)
        self.assertEqual(waiting["anchorId"], "")
        self.assertFalse(waiting["canStart"])
        self.assertFalse(any(p["located"] for p in waiting["players"]))
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start")[0], 409)

        # Invalid marker IDs rejected
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/anchor", {"markerId": -1})[0], 400)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/anchor", {"anchorId": "not-valid-anchor"})[0], 400)

        # Referee binds room to offline marker #0 via REST -> both headsets receive anchorId='marker:0'
        st_set, _, raw_set = self.http_req("POST", f"/api/rooms/{code}/anchor", {"markerId": 0})
        self.assertEqual(st_set, 200)
        self.assertEqual(json.loads(raw_set.decode("utf-8"))["anchorId"], "marker:0")

        # Cannot start match before both PICO headsets lock onto marker:0
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 409)

        # Both headsets scan physical marker #0 and report located=True -> match can start
        p1.tracking("marker:0", True, publish=False)
        p2.tracking("marker:0", True, publish=False)
        st_ready = self.wait_state(code, lambda s: bool(s["canStart"]))
        self.assertTrue(all(p["located"] for p in st_ready["players"]))

        # Clear anchor -> second PICO scanning marker:3 auto-publishes room anchor without cloud UUID
        st_clr, _, raw_clr = self.http_req("POST", f"/api/rooms/{code}/anchor", {"anchorId": ""})
        self.assertEqual(st_clr, 200)
        self.assertEqual(json.loads(raw_clr.decode("utf-8"))["anchorId"], "")
        p2.tracking("marker:3", True, publish=True)
        st_m3 = self.wait_state(code, lambda s: s["anchorId"] == "marker:3")
        self.assertFalse(st_m3["canStart"])
        p1.tracking("marker:4", True, publish=True)
        p1.list_rooms()
        p1.recv_json(srv.MSG_ROOM_LIST)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start")[0], 409)
        p1.tracking("marker:3", True, publish=False)
        self.wait_state(code, lambda s: bool(s["canStart"]))
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        # Anchor cannot be mutated while PLAYING
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/anchor", {"markerId": 1})[0], 409)

    def test_lbe_origin_room_requires_both_headsets_to_report_the_origin(self) -> None:
        code = "7621"
        self.assertEqual(self.http_req("POST", "/api/rooms", {"code": code})[0], 201)
        blue = self.make_client("lbe_blue", "LBE Blue")
        red = self.make_client("lbe_red", "LBE Red")
        blue.join(code, team=0)
        red.join(code, team=1)
        self.wait_state(code, lambda s: len(s["players"]) == 2)

        path = f"/api/rooms/{code}/anchor"
        self.assertEqual(self.http_req("POST", path, {"anchorId": "lbe:other"})[0], 400)
        status, _, body = self.http_req("POST", path, {"anchorId": " LBE:ORIGIN "})
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(body)["anchorId"], "lbe:origin")
        self.assertEqual(self.http_req("POST", path, {"mode": "lbe"})[0], 200)
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/offset", {
            "id": "lbe_blue", "axis": "x", "step": 1,
        })[0], 409)

        blue.tracking("LBE:ORIGIN", True)
        red.tracking("marker:0", True)
        waiting = self.wait_state(code, lambda s: any(p["located"] for p in s["players"]))
        self.assertEqual({p["id"]: p["located"] for p in waiting["players"]}, {
            "lbe_blue": True,
            "lbe_red": False,
        })
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 409)

        red.tracking("lbe:origin", True)
        self.wait_state(code, lambda s: s["canStart"])
        self.assertEqual(self.http_req("POST", f"/api/rooms/{code}/start", {"countdown": 0})[0], 200)
        self.assertEqual(self.http_req("POST", path, {"anchorId": ""})[0], 409)

    # 58. Offline YOLO11n-seg Vendor Assets, MIME Types, Traversal Guard & /api/info Status
    def test_yolo_vendor_assets_and_info_status(self) -> None:
        st, _, raw = self.http_req("GET", "/api/info")
        self.assertEqual(st, 200)
        info = json.loads(raw.decode("utf-8"))
        yolo = info.get("yolo") or {}
        self.assertTrue(yolo.get("ready"), f"Expected yolo.ready=True, got {yolo}")
        self.assertEqual(yolo.get("inputWidth"), 512)
        self.assertEqual(yolo.get("inputHeight"), 288)

        st_js, hdrs_js, body_js = self.http_req_raw("GET", "/yolo_seg_camera.js")
        self.assertEqual(st_js, 200)
        self.assertIn("javascript", hdrs_js.get("content-type", ""))
        self.assertIn(b"YoloSegCameraEngine", body_js)

        for path, expect_mime, min_size in [
            ("/vendor/yolo/ort.all.min.js", "javascript", 100_000),
            ("/vendor/yolo/ort-wasm-simd-threaded.jsep.mjs", "javascript", 10_000),
            ("/vendor/yolo/ort-wasm-simd-threaded.jsep.wasm", "application/wasm", 1_000_000),
            ("/vendor/yolo/yolo11n-seg.onnx", "application/octet-stream", 1_000_000),
        ]:
            st_a, hdrs_a, body_a = self.http_req_raw("GET", path)
            self.assertEqual(st_a, 200, f"Failed GET {path}")
            self.assertIn(expect_mime, hdrs_a.get("content-type", ""), f"Bad MIME for {path}")
            self.assertGreater(len(body_a), min_size, f"Unexpectedly small asset {path}")

        # Path traversal & unknown asset names must be rejected cleanly
        self.assertEqual(self.http_req_raw("GET", "/vendor/yolo/not-allowed.txt")[0], 404)
        self.assertEqual(self.http_req_raw("GET", "/vendor/yolo/..%2Farena_server.py")[0], 404)

    def test_sideline_aruco_origin_projection_and_small_marker_rejection(self) -> None:
        import base64
        import math
        import camera_calibrator as cc
        try:
            import cv2
            import numpy as np
        except ImportError:
            self.skipTest("OpenCV and NumPy are optional sideline dependencies")

        width, height, fov = 1920, 1080, 61.0
        pos = (-1.2, 1.1, -1.6)
        vertical_fov = math.degrees(2 * math.atan(height / width * math.tan(math.radians(fov / 2))))
        reference = np.array(cc.build_dashboard_matrix(pos, 29, 37, 4, vertical_fov, width / height))

        def pixels(matrix, point):
            projected = np.asarray(matrix) @ [point[0] / 3, (point[1] - .75) / 3, (point[2] - 1.25) / 3, 1]
            return (projected[:2] / projected[2] + .5) * [width, height]

        def image(half):
            dictionary = cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
            marker = cv2.aruco.generateImageMarker(dictionary, 7, 240)
            corners = [(-half, 0, half), (half, 0, half), (half, 0, -half), (-half, 0, -half)]
            transform = cv2.getPerspectiveTransform(
                np.float32([[-.5, -.5], [239.5, -.5], [239.5, 239.5], [-.5, 239.5]]),
                np.float32([pixels(reference, point) for point in corners]),
            )
            synthetic = cv2.warpPerspective(marker, transform, (width, height), borderValue=255)
            return base64.b64encode(cv2.imencode(".jpg", synthetic)[1]).decode()

        self.server.get_room("4829").anchor_id = "marker:7"
        request = {"roomCode": "4829", "anchorId": "marker:7", "dictionary": "4x4",
                   "sizeMm": 400, "horizontalFov": fov, "frames": [image(.2)] * 3}
        status, _, raw = self.http_req("POST", "/api/sideline/aruco", request)
        self.assertEqual(status, 200, raw)
        result = json.loads(raw)
        for point in [(0, 0, 0), (0, 1, 0), (.9, 1.3, 2.5), (-1, 0, 2)]:
            error = np.linalg.norm(pixels(result["matrix"], point) - pixels(reference, point))
            self.assertLess(error, 12, (point, error))
        status, _, raw = self.http_req("POST", "/api/sideline/aruco", {**request, "frames": [image(.019)] * 3})
        self.assertEqual(status, 400, raw)
        self.assertIn("太小", json.loads(raw)["error"])
        status, _, _ = self.http_req("POST", "/api/sideline/aruco", {**request, "anchorId": "marker:8"})
        self.assertEqual(status, 400)
        with tempfile.TemporaryDirectory() as temp_dir:
            self.server.sideline_calib_path = Path(temp_dir) / "sideline_calibration.json"
            payload = {**result, "roomCode": "4829", "anchorId": "marker:7", "cameraKey": "test-camera"}
            status, _, raw = self.http_req("POST", "/api/sideline/calibration", payload)
            self.assertEqual(status, 400, raw)  # Unverified single-board previews are not deployable.
            self.assertFalse(result["deployable"])
            self.assertIsNone(self.server._load_sideline_calibration())
            self.server.get_room("4829").anchor_id = "marker:8"
            status, _, _ = self.http_req("POST", "/api/sideline/calibration", payload)
            self.assertEqual(status, 400)

    # 59. Markerless YOLO-Seg 6DoF + FOV + Capture-Latency Calibration API & Unity Bidirectional Sync
    def test_sideline_yolo_markerless_calibration_api_roundtrip(self) -> None:
        import random
        import camera_calibrator as cc

        backup = self.server.get_sideline_calibration()
        temp_dir = tempfile.TemporaryDirectory()
        self.addCleanup(temp_dir.cleanup)
        self.server.sideline_calib_path = Path(temp_dir.name) / "sideline_calibration.json"
        try:
            self.assertEqual(self.http_req("POST", "/api/sideline/calibration", {"clear": True})[0], 200)

            rng = random.Random(101)
            w, h = 1280, 720
            gt_pos = (4.25, 1.95, 1.15)
            gt_pitch, gt_yaw, gt_roll, gt_fov = 11.5, -92.0, 1.5, 58.0
            gt_delay_ms = 120.0
            gt_crown = 0.12
            rx, ry, rz = cc.euler_to_basis(gt_pitch, gt_yaw, gt_roll)
            fy = 0.5 / math.tan(math.radians(gt_fov) * 0.5)
            fx = fy / (w / h)

            pose_track = []
            for i in range(420):
                t_ms = i * (1000.0 / 60.0)
                t_s = t_ms / 1000.0
                x = 1.55 * math.cos(t_s * 0.85)
                z = 1.25 + 2.20 * math.sin(t_s * 0.68)
                y = 1.62 + 0.10 * math.sin(t_s * 1.4)
                pose_track.append({"tMs": round(t_ms, 2), "headPos": [x, y, z]})

            observations = []
            for i in range(84):
                t_vid_ms = 220.0 + i * (1000.0 / 12.0)
                t_s = (t_vid_ms - gt_delay_ms) / 1000.0
                x = 1.55 * math.cos(t_s * 0.85)
                z = 1.25 + 2.20 * math.sin(t_s * 0.68)
                y = 1.62 + 0.10 * math.sin(t_s * 1.4)
                cp = cc.project_pinhole((x, y + gt_crown, z), gt_pos, rx, ry, rz, fx, fy)
                fp = cc.project_pinhole((x, 0.0, z), gt_pos, rx, ry, rz, fx, fy)
                if not cp or not fp:
                    continue
                cu = cp[0] + rng.gauss(0, 3.0 / w)
                cv = cp[1] + rng.gauss(0, 3.0 / h)
                if i % 11 == 0:
                    cv -= 55.0 / h  # raised-hand outlier
                fu = fp[0] + rng.gauss(0, 5.0 / w)
                fv = fp[1] + rng.gauss(0, 4.0 / h)
                observations.append({"tMs": round(t_vid_ms, 2), "crown": [cu, cv], "foot": [fu, fv], "conf": 0.91})

            st, _, raw = self.http_req("POST", "/api/sideline/calibrate", {
                "poseTrack": pose_track,
                "observations": observations,
                "width": w,
                "height": h,
                "roomCode": "4829",
                "anchorId": "lbe:origin",
                "save": True,
            })
            self.assertEqual(st, 200)
            res = json.loads(raw.decode("utf-8"))
            self.assertTrue(res.get("ok"), f"Calibration failed: {res}")
            u = res["unity"]
            pos_err = math.dist(gt_pos, (u["posX"], u["posY"], u["posZ"]))
            self.assertLess(pos_err, 0.20, f"Position error too large: {pos_err}m ({u})")
            self.assertLess(abs(u["fov"] - gt_fov), 2.5, f"FOV mismatch: {u}")
            self.assertLessEqual(abs(res["delayMs"] - gt_delay_ms), 25, f"Delay mismatch: {res['delayMs']}")
            self.assertLess(res["rmsPx"], 10.0)
            self.assertEqual(len(res["matrix"]), 3)

            # GET /api/sideline/calibration serves persisted result to OBS & Unity SidelineAR
            st_g, _, raw_g = self.http_req("GET", "/api/sideline/calibration")
            self.assertEqual(st_g, 200)
            got = json.loads(raw_g.decode("utf-8"))["calibration"]
            self.assertIsNotNone(got)
            self.assertEqual(got["method"], "yolo-seg-markerless")
            self.assertEqual(got["anchorId"], "lbe:origin")
            self.assertAlmostEqual(got["unity"]["fov"], u["fov"], places=2)
            self.assertEqual(self.server._load_sideline_calibration(), got)

            # Reverse sync: Unity posts 6DoF+FOV only -> server synthesizes matching 3x4 dashboard matrix
            st_u, _, raw_u = self.http_req("POST", "/api/sideline/calibration", {
                "method": "unity-sideline-ar",
                "width": 1920,
                "height": 1080,
                "unity": {"posX": -4.0, "posY": 1.8, "posZ": 1.25, "pitch": 10.0, "yaw": 90.0, "roll": 0.0, "fov": 60.0},
            })
            self.assertEqual(st_u, 200)
            cal_u = json.loads(raw_u.decode("utf-8"))["calibration"]
            self.assertEqual(len(cal_u["matrix"]), 3)
            self.assertEqual(len(cal_u["matrix"][0]), 4)
        finally:
            if backup is not None:
                self.server._save_sideline_calibration(backup)
            else:
                self.server._clear_sideline_calibration()

    # 60. Browser yolo_seg_camera.js Multi-Player Silhouette Matching Unit Test
    def test_yolo_seg_camera_js_matching(self) -> None:
        node_bin = shutil.which("node")
        if not node_bin:
            self.skipTest("node not installed")
        js_path = Path(__file__).resolve().parent / "yolo_seg_camera.js"
        script = f"""
        global.window = global;
        require({json.dumps(str(js_path))});
        const E = global.YoloSegCameraEngine;
        if (!E) throw new Error("YoloSegCameraEngine missing");
        const makeMask = (cx, cy) => {{
          const data = new Uint8ClampedArray(128 * 72 * 4);
          for (let y = cy - 10; y <= cy + 10; y++) {{
            for (let x = cx - 6; x <= cx + 6; x++) {{
              if (x >= 0 && x < 128 && y >= 0 && y < 72) {{
                data[(y * 128 + x) * 4 + 3] = 255;
              }}
            }}
          }}
          return data;
        }};
        const persons = [
          {{ conf: 0.92, bboxNorm: [0.15, 0.25, 0.30, 0.80], centerNorm: [0.225, 0.52], maskSrcRect: [0, 0, 128, 72], maskImgData: makeMask(29, 37) }},
          {{ conf: 0.89, bboxNorm: [0.68, 0.20, 0.84, 0.82], centerNorm: [0.76, 0.51], maskSrcRect: [0, 0, 128, 72], maskImgData: makeMask(97, 36) }},
        ];
        const players = [
          {{ id: "blue1", chestUv: [0.23, 0.50], headUv: [0.23, 0.32] }},
          {{ id: "red1", chestUv: [0.75, 0.52], headUv: [0.76, 0.30] }},
          {{ id: "offscreen", chestUv: [0.50, 0.50], headUv: [0.50, 0.30] }},
        ];
        const m = E.matchPersonsToPlayers(persons, players);
        if (m.get("blue1") !== persons[0]) throw new Error("blue1 mismatch");
        if (m.get("red1") !== persons[1]) throw new Error("red1 mismatch");
        if (m.has("offscreen")) throw new Error("offscreen should not match");
        console.log("JS_MATCH_OK");
        """
        proc = subprocess.run([node_bin, "-e", script], capture_output=True, text=True, timeout=10)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertIn("JS_MATCH_OK", proc.stdout)

    # 57. PICO 4 consumer system cast: probe, single consent request, on-demand HTTP-FLV bridge
    def test_pico4_systemcast_probe_consent_and_flv_bridge(self) -> None:
        ffmpeg_bin = shutil.which("ffmpeg")
        if not ffmpeg_bin:
            self.skipTest("ffmpeg not installed")

        calls: List[str] = []
        consented = {"ok": False}

        def flv_popen() -> subprocess.Popen[bytes]:
            return subprocess.Popen(
                [
                    ffmpeg_bin, "-nostdin", "-loglevel", "error",
                    "-re", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10",
                    "-pix_fmt", "yuv420p", "-vcodec", "flv", "-q:v", "5",
                    "-an", "-f", "flv", "-",
                ],
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                stdin=subprocess.DEVNULL,
            )

        class FakeHeadset(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.0"

            def log_message(self, *args: Any) -> None:
                pass

            def _json(self, payload: Dict[str, Any]) -> None:
                raw = json.dumps(payload).encode("utf-8")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length") or 0)
                if length:
                    self.rfile.read(length)
                calls.append(self.path)
                if self.path == "/api/cast_status":
                    self._json({"code": 0, "data": {"device_name": "PICO 4 - W1", "sn": "TESTSN", "app_id": "1024"}, "message": "success"})
                    return
                if self.path == "/api/cast_initiative":
                    consented["ok"] = True
                self._json({"code": 0, "message": "success"})

            def do_GET(self) -> None:
                if self.path != "/test.flv":
                    calls.append("GET " + self.path)
                    self.send_response(404)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                if not consented["ok"]:
                    # The service is probed but streams nothing until the wearer allows it.
                    calls.append("PROBE /test.flv")
                    self.send_response(404)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                calls.append("GET /test.flv")
                proc = flv_popen()
                try:
                    self.send_response(200)
                    self.send_header("Content-Type", "video/x-flv")
                    self.end_headers()
                    assert proc.stdout is not None
                    while True:
                        chunk = proc.stdout.read(8192)
                        if not chunk:
                            break
                        self.wfile.write(chunk)
                        self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError, OSError):
                    pass
                finally:
                    proc.kill()
                    proc.wait(timeout=3)
                    if proc.stdout:
                        proc.stdout.close()

        fake = ThreadingHTTPServer(("127.0.0.1", 0), FakeHeadset)
        fake.daemon_threads = True
        threading.Thread(target=fake.serve_forever, name="fake-pico-cast", daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        port = int(fake.server_address[1])
        cid = "pico4sys"

        # A closed port must not be reported as a working cast endpoint.
        st_dead, _, raw_dead = self.http_req(
            "POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": get_free_udp_port()}
        )
        self.assertEqual(st_dead, 502)
        self.assertFalse(json.loads(raw_dead.decode("utf-8"))["ok"])
        st_badport, _, _ = self.http_req(
            "POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": 70000}
        )
        self.assertEqual(st_badport, 400)
        st_badip, _, _ = self.http_req(
            "POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1/../x", "port": port}
        )
        self.assertEqual(st_badip, 400)

        # Probe + consent: the consumer headset's own page and FLV stream are registered.
        st_ok, _, raw_ok = self.http_req(
            "POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port}
        )
        self.assertEqual(st_ok, 200, raw_ok)
        body = json.loads(raw_ok.decode("utf-8"))
        self.assertTrue(body["ok"])
        self.assertEqual(body["castUrl"], f"http://127.0.0.1:{port}/cast")
        self.assertEqual(body["streamUrl"], f"http://127.0.0.1:{port}/test.flv")
        self.assertEqual(body["sn"], "TESTSN")
        self.assertFalse(body["mediaMtxReady"])
        self.assertIn("/api/cast_status", calls)

        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline and "/api/cast_initiative" not in calls:
            time.sleep(0.05)
        self.assertIn("/api/cast_initiative", calls, "headset was never asked for cast consent")

        # Console re-polling must reuse the session instead of prompting the wearer again.
        self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})
        time.sleep(0.3)
        self.assertEqual(calls.count("/api/cast_initiative"), 1)
        deadline = time.monotonic() + 5.0
        pending = True
        while time.monotonic() < deadline:
            live = self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})[2]
            pending = bool(json.loads(live.decode("utf-8"))["consentPending"])
            if not pending:
                break
            time.sleep(0.2)
        self.assertFalse(pending, "consent was never picked up from the headset")

        # Once the headset authorizes the cast it keeps the FLV open for only a few
        # seconds, so the pull starts immediately instead of waiting for a viewer.
        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline:
            with self.server._cast_lock:
                if cid in self.server._cast_workers:
                    break
            time.sleep(0.1)
        with self.server._cast_lock:
            self.assertIn(cid, self.server._cast_workers, "the authorized cast must be pulled right away")

        # A viewer polling the first-person JPEG wakes the bridge and real frames arrive.
        frame = b""
        deadline = time.monotonic() + 30.0
        while time.monotonic() < deadline:
            st_jpg, _, raw_jpg = self.http_req("GET", f"/api/fpv/{cid}.jpg")
            if st_jpg == 200 and raw_jpg[:2] == b"\xff\xd8":
                frame = raw_jpg
                break
            time.sleep(0.25)
        self.assertTrue(frame.startswith(b"\xff\xd8"), "no JPEG frame was bridged from the headset FLV stream")
        self.assertGreater(len(frame), 200)
        self.assertIn("GET /test.flv", calls)

        deadline = time.monotonic() + 2
        while "/api/cast_succeeded" not in calls and time.monotonic() < deadline:
            time.sleep(0.05)
        self.assertEqual(calls.count("/api/cast_succeeded"), 1)
        self.assertEqual(calls.count("GET /test.flv"), 1)
        self.assertLess(calls.index("GET /test.flv"), calls.index("/api/cast_succeeded"))
        self.assertNotIn("/api/cast_termination", calls)

        # Dropping the viewer clears the demand; the authorized cast keeps its own pull
        # until the headset ends it (a wearer-started cast must never be killed by us).
        self.http_req("POST", "/api/fpv-watch", {"ids": [], "exclusive": True, "level": 0})
        time.sleep(0.5)
        norm_cid = srv.normalize_client_id(cid)
        with self.server._cast_lock:
            session = self.server._system_casts.get(norm_cid)
        self.assertIsNotNone(session)
        assert session is not None
        self.assertTrue(session.consent_ok)
        self.server.stop_system_cast(cid)
        session._thread.join(3)
        self.assertFalse(session.alive)
        self.assertEqual(calls.count("/api/cast_termination"), 1)
        self.assertNotIn(cid, self.server._cast_workers)

    # 58. A rejected cast request surfaces the headset's own reason instead of retrying silently
    def test_pico4_systemcast_consent_rejection_is_reported_and_rate_limited(self) -> None:
        ffmpeg_bin = shutil.which("ffmpeg")
        if not ffmpeg_bin:
            self.skipTest("ffmpeg not installed")
        calls: List[str] = []

        class BusyHeadset(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.0"

            def log_message(self, *args: Any) -> None:
                pass

            def _json(self, payload: Dict[str, Any]) -> None:
                raw = json.dumps(payload).encode("utf-8")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length") or 0)
                if length:
                    self.rfile.read(length)
                calls.append(self.path)
                if self.path == "/api/cast_status":
                    self._json({"code": 0, "data": {"device_name": "PICO 4 - W1", "sn": "BUSYSN"}, "message": "success"})
                elif self.path == "/api/cast_initiative":
                    self._json({"code": -2, "message": "somebody playing"})
                else:
                    self._json({"code": 0, "message": "success"})

        fake = ThreadingHTTPServer(("127.0.0.1", 0), BusyHeadset)
        fake.daemon_threads = True
        threading.Thread(target=fake.serve_forever, name="fake-busy-pico", daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        port = int(fake.server_address[1])
        cid = "pico4busy"

        st, _, raw = self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})
        self.assertEqual(st, 200, raw)

        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline and calls.count("/api/cast_initiative") < 1:
            time.sleep(0.05)
        time.sleep(0.4)
        self.assertEqual(calls.count("/api/cast_initiative"), 1)

        body: Dict[str, Any] = {}
        deadline = time.monotonic() + 6.0
        while time.monotonic() < deadline:
            st2, _, raw2 = self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})
            self.assertEqual(st2, 200)
            body = json.loads(raw2.decode("utf-8"))
            if body.get("consentFailed"):
                break
            time.sleep(0.2)
        self.assertTrue(body.get("consentFailed"), "rejection reason was never surfaced")
        self.assertIn("结束投屏", body["consentError"])
        self.assertGreater(body["retryAfterSec"], 0)
        status = json.loads(self.http_req("GET", f"/api/fpv/{cid}/systemcast")[2])
        self.assertGreater(status["retryAfterSec"], 0)
        self.assertTrue(status["sessionId"])
        # The wearer must not be prompted again while the recent rejection cools down,
        # but the session keeps watching in case the wearer starts casting on the device.
        self.assertEqual(calls.count("/api/cast_initiative"), 1)
        norm_cid = srv.normalize_client_id(cid)
        with self.server._cast_lock:
            session = self.server._system_casts.get(norm_cid)
        self.assertIsNotNone(session)
        assert session is not None
        self.assertFalse(session.failed)
        self.assertFalse(session.consent_ok)

    # 59. A cast the wearer already started is attached without a second consent prompt
    def test_pico4_systemcast_attaches_to_running_cast(self) -> None:
        ffmpeg_bin = shutil.which("ffmpeg")
        if not ffmpeg_bin:
            self.skipTest("ffmpeg not installed")
        calls: List[str] = []

        def flv_popen() -> subprocess.Popen[bytes]:
            return subprocess.Popen(
                [
                    ffmpeg_bin, "-nostdin", "-loglevel", "error",
                    "-re", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10",
                    "-pix_fmt", "yuv420p", "-vcodec", "flv", "-q:v", "5",
                    "-an", "-f", "flv", "-",
                ],
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                stdin=subprocess.DEVNULL,
            )

        class CastingHeadset(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.0"

            def log_message(self, *args: Any) -> None:
                pass

            def _json(self, payload: Dict[str, Any]) -> None:
                raw = json.dumps(payload).encode("utf-8")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length") or 0)
                if length:
                    self.rfile.read(length)
                calls.append(self.path)
                if self.path == "/api/cast_status":
                    self._json({"code": 0, "data": {"device_name": "PICO 4 - W1", "sn": "LIVESN"}, "message": "success"})
                elif self.path == "/api/cast_initiative":
                    self._json({"code": -2, "message": "somebody playing"})
                else:
                    self._json({"code": 0, "message": "success"})

            def do_GET(self) -> None:
                calls.append("GET " + self.path)
                if self.path != "/test.flv":
                    self.send_response(404)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                proc = flv_popen()
                try:
                    self.send_response(200)
                    self.send_header("Content-Type", "video/x-flv")
                    self.end_headers()
                    assert proc.stdout is not None
                    while True:
                        chunk = proc.stdout.read(8192)
                        if not chunk:
                            break
                        self.wfile.write(chunk)
                        self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError, OSError):
                    pass
                finally:
                    proc.kill()
                    proc.wait(timeout=3)
                    if proc.stdout:
                        proc.stdout.close()

        fake = ThreadingHTTPServer(("127.0.0.1", 0), CastingHeadset)
        fake.daemon_threads = True
        threading.Thread(target=fake.serve_forever, name="fake-live-pico", daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        port = int(fake.server_address[1])
        cid = "pico4live"

        st, _, raw = self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})
        self.assertEqual(st, 200, raw)
        body = json.loads(raw.decode("utf-8"))
        self.assertTrue(body["ok"])
        self.assertTrue(body["alreadyCasting"])
        self.assertFalse(body["consentPending"])
        self.assertFalse(body["consentFailed"])

        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline and "GET /test.flv" not in calls:
            time.sleep(0.05)
        self.assertIn("GET /test.flv", calls)
        self.assertNotIn("/api/cast_initiative", calls, "an already running cast must not prompt the wearer again")

        frame = b""
        deadline = time.monotonic() + 30.0
        while time.monotonic() < deadline:
            st_jpg, _, raw_jpg = self.http_req("GET", f"/api/fpv/{cid}.jpg")
            if st_jpg == 200 and raw_jpg[:2] == b"\xff\xd8":
                frame = raw_jpg
                break
            time.sleep(0.25)
        self.assertTrue(frame.startswith(b"\xff\xd8"), "no JPEG frame from an already running headset cast")
        self.assertEqual(calls.count("GET /test.flv"), 1, "reuse the probe connection")
        self.server.stop_system_cast(cid)
        self.assertNotIn("/api/cast_termination", calls)
        self.http_req("POST", "/api/fpv-watch", {"ids": [], "exclusive": True, "level": 0})

    # 60. After a rejection the console keeps watching and attaches once the wearer casts
    def test_pico4_systemcast_attaches_when_wearer_starts_casting_later(self) -> None:
        ffmpeg_bin = shutil.which("ffmpeg")
        if not ffmpeg_bin:
            self.skipTest("ffmpeg not installed")
        calls: List[str] = []
        cast_on = {"live": False}

        def flv_popen() -> subprocess.Popen[bytes]:
            return subprocess.Popen(
                [
                    ffmpeg_bin, "-nostdin", "-loglevel", "error",
                    "-re", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10",
                    "-pix_fmt", "yuv420p", "-vcodec", "flv", "-q:v", "5",
                    "-an", "-f", "flv", "-",
                ],
                stdout=subprocess.PIPE,
                stderr=subprocess.DEVNULL,
                stdin=subprocess.DEVNULL,
            )

        class LateHeadset(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.0"

            def log_message(self, *args: Any) -> None:
                pass

            def _json(self, payload: Dict[str, Any]) -> None:
                raw = json.dumps(payload).encode("utf-8")
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(raw)))
                self.end_headers()
                self.wfile.write(raw)

            def do_POST(self) -> None:
                length = int(self.headers.get("Content-Length") or 0)
                if length:
                    self.rfile.read(length)
                calls.append(self.path)
                if self.path == "/api/cast_status":
                    self._json({"code": 0, "data": {"device_name": "PICO 4 - W1", "sn": "LATESN"}, "message": "success"})
                elif self.path == "/api/cast_initiative":
                    self._json({"code": -2, "message": "Authorization failed"})
                else:
                    self._json({"code": 0, "message": "success"})

            def do_GET(self) -> None:
                if self.path != "/test.flv" or not cast_on["live"]:
                    calls.append("PROBE /test.flv")
                    self.send_response(404)
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                calls.append("GET /test.flv")
                proc = flv_popen()
                try:
                    self.send_response(200)
                    self.send_header("Content-Type", "video/x-flv")
                    self.end_headers()
                    assert proc.stdout is not None
                    while True:
                        chunk = proc.stdout.read(8192)
                        if not chunk:
                            break
                        self.wfile.write(chunk)
                        self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError, OSError):
                    pass
                finally:
                    proc.kill()
                    proc.wait(timeout=3)
                    if proc.stdout:
                        proc.stdout.close()

        fake = ThreadingHTTPServer(("127.0.0.1", 0), LateHeadset)
        fake.daemon_threads = True
        threading.Thread(target=fake.serve_forever, name="fake-late-pico", daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        port = int(fake.server_address[1])
        cid = "pico4late"

        st, _, raw = self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})
        self.assertEqual(st, 200, raw)

        # The wearer has not started casting yet: the console reports the rejection.
        deadline = time.monotonic() + 5.0
        while time.monotonic() < deadline and not json.loads(
            self.http_req("POST", f"/api/fpv/{cid}/systemcast", {"ip": "127.0.0.1", "port": port})[2].decode("utf-8")
        )["consentFailed"]:
            time.sleep(0.2)

        # Now the wearer switches casting on in the headset; the server must attach by itself.
        cast_on["live"] = True
        frame = b""
        deadline = time.monotonic() + 30.0
        while time.monotonic() < deadline:
            st_jpg, _, raw_jpg = self.http_req("GET", f"/api/fpv/{cid}.jpg")
            if st_jpg == 200 and raw_jpg[:2] == b"\xff\xd8":
                frame = raw_jpg
                break
            time.sleep(0.3)
        self.assertTrue(frame.startswith(b"\xff\xd8"), "server did not attach after the wearer started casting")
        self.assertEqual(calls.count("/api/cast_initiative"), 1, "the wearer must not be prompted twice")
        with self.server._cast_lock:
            self.assertNotIn(srv.normalize_client_id(cid), self.server._system_cast_failure)
        self.http_req("POST", "/api/fpv-watch", {"ids": [], "exclusive": True, "level": 0})

    def test_pico4_local_preview_is_explicit_and_local(self) -> None:
        with patch.object(self.server, "start_system_cast") as start:
            self.assertIn(b"/api/cast-preview", self.http_req("GET", "/cast-preview")[2])
            self.assertTrue(json.loads(self.http_req("GET", "/api/cast-preview")[2])["ended"])
            for path in ("/cast-preview", "/api/cast-preview", "/api/cast-preview.mjpg"):
                code, _, _ = self.http_req_raw("GET", path, headers={"Origin": "https://example.org"})
                self.assertEqual(code, 403)
            for bad in ("", "localhost", "127.0.0.1", "8.8.8.8", "192.168.1.8:3342"):
                self.assertEqual(self.http_req("POST", "/api/cast-preview", {"ip": bad})[0], 400)
            self.assertEqual(self.http_req("GET", "/api/fpv/.preview.jpg")[0], 400)
            start.assert_not_called()
            start.return_value = {"ok": True}
            self.assertEqual(self.http_req("POST", "/api/cast-preview", {"ip": "192.168.1.8"})[0], 200)
            start.assert_called_once_with(srv.CAST_PREVIEW_ID, "192.168.1.8")
            self.assertEqual(self.http_req("DELETE", "/api/cast-preview")[0], 200)

    def test_pico4_slow_flv_body_survives_probe_deadline(self) -> None:
        """An authorized HTTP/1.0 viewer may stall beyond the initial probe timeout."""
        class PausedHeadset(BaseHTTPRequestHandler):
            def log_message(self, *args: Any) -> None:
                pass

            def do_GET(self) -> None:
                self.send_response(200)
                self.end_headers()
                self.wfile.write(b"FLV")
                time.sleep(0.7)
                self.wfile.write(b"payload")

        fake = ThreadingHTTPServer(("127.0.0.1", 0), PausedHeadset)
        threading.Thread(target=fake.serve_forever, daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        client = srv._PicoSystemCastClient("127.0.0.1", fake.server_port)
        self.addCleanup(client.close_stream)
        with patch.object(srv, "PICO_SYSTEM_CAST_PROBE_TIMEOUT_SEC", 0.25):
            response = client.open_stream()
            self.assertIsNotNone(response)
            with response:
                self.assertEqual(response.read(7), b"payload")

    def test_retire_cast_preserves_unity_fallback(self) -> None:
        cid = "headset1"
        self.server._store_fpv_frame(cid, b"unity")
        self.server._retire_cast_frame(cid)
        self.assertEqual(self.server._get_fpv_slot(cid).frame, b"unity")

    def test_pico4_systemcast_single_get_h264_mjpeg(self) -> None:
        """Sole IDR at the beginning. Keep HTTP open so EOF cannot flush a broken bridge."""
        ffmpeg = shutil.which("ffmpeg")
        if not ffmpeg:
            self.skipTest("ffmpeg unavailable")
        encoders = subprocess.check_output([ffmpeg, "-hide_banner", "-encoders"], text=True)
        encoder = next((x for x in ("libx264", "libopenh264") if x in encoders.split()), None)
        if not encoder:
            self.skipTest("H.264 test encoder unavailable")
        flv = subprocess.check_output([
            ffmpeg, "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=10",
            "-frames:v", "15", "-c:v", encoder, "-g", "60", "-bf", "0", "-b:v", "650k",
            "-an", "-f", "flv", "-",
        ], timeout=8)
        calls: List[str] = []
        release = threading.Event()

        class OneViewer(BaseHTTPRequestHandler):
            def log_message(self, *args: Any) -> None:
                pass

            def do_POST(self) -> None:
                self.rfile.read(int(self.headers.get("Content-Length", 0)))
                calls.append(self.path)
                self.send_response(200)
                self.end_headers()
                self.wfile.write(b'{"code":0,"data":{}}')

            def do_GET(self) -> None:
                calls.append(self.path)
                if calls.count("/test.flv") != 1:
                    self.send_error(404)
                    return
                self.send_response(200)
                self.send_header("Content-Type", "video/x-flv")
                self.end_headers()
                try:
                    for i in range(0, len(flv), 4096):
                        self.wfile.write(flv[i:i + 4096])
                        time.sleep(0.02)
                    release.wait(5)
                except OSError:
                    pass

        fake = ThreadingHTTPServer(("127.0.0.1", 0), OneViewer)
        threading.Thread(target=fake.serve_forever, daemon=True).start()
        self.addCleanup(fake.server_close)
        self.addCleanup(fake.shutdown)
        self.addCleanup(release.set)
        cid = "singleview"
        url = f"/api/fpv/{cid}"
        params = {"ip": "127.0.0.1", "port": fake.server_port}
        self.assertEqual(self.http_req("POST", url + "/systemcast", params)[0], 200)
        self.addCleanup(self.server.stop_system_cast, cid)
        with closing(http.client.HTTPConnection("127.0.0.1", self.http_port, timeout=3)) as conn:
            conn.request("GET", url + ".mjpg")
            with conn.getresponse() as res:
                frames = set()
                for _ in range(3):
                    self.assertEqual(res.readline().strip(), b"--frame")
                    self.assertIn(b"image/jpeg", res.readline())
                    length = int(res.readline().split(b":")[1])
                    res.readline()
                    frame = res.read(length)
                    self.assertTrue(frame.startswith(b"\xff\xd8") and frame.endswith(b"\xff\xd9"))
                    frames.add(frame)
                    res.readline()
                self.assertEqual(len(frames), 3)
        status = json.loads(self.http_req("GET", url + "/systemcast")[2])
        self.assertTrue(status["castBridgeActive"])
        self.assertGreater(status["flvBytes"], 3)
        self.assertGreaterEqual(status["decodedFrames"], 3)
        self.assertEqual(calls.count("/test.flv"), 1)
        self.assertNotIn("/api/cast_initiative", calls)
        path = url + "/systemcast"
        headers = {"If-Match": f'"{status["sessionId"]}"'}
        self.assertEqual(self.http_req_raw("DELETE", path, headers={"If-Match": '"stale"'})[0], 412)
        self.assertEqual(self.http_req_raw("DELETE", path, headers={**headers, "Origin": "https://other.test"})[0], 403)
        self.assertEqual(self.http_req("DELETE", "/api/fpv/.preview/systemcast")[0], 400)
        self.assertFalse(json.loads(self.http_req("GET", path)[2])["ended"])
        self.assertEqual(self.http_req_raw("DELETE", path, headers=headers)[0], 200)
        self.assertTrue(json.loads(self.http_req("GET", path)[2])["ended"])
        self.assertEqual(self.http_req_raw("DELETE", path, headers=headers)[0], 200)
        self.assertNotIn("/api/cast_termination", calls)
        self.assertEqual(self.http_req("GET", url + ".jpg")[0], 404)
        self.assertEqual(calls.count("/test.flv"), 1)


if __name__ == "__main__":
    unittest.main(verbosity=2)
