#!/usr/bin/env python3
"""Unit & architectural boundary tests for modular `picoarena_server` package."""

from __future__ import annotations

import ast
import math
import sys
import unittest
from pathlib import Path

SERVER_DIR = Path(__file__).resolve().parent
if str(SERVER_DIR) not in sys.path:
    sys.path.insert(0, str(SERVER_DIR))

from picoarena_server import (
    HIT_STRUCT,
    MSG_HIT,
    STATE_COUNTDOWN,
    STATE_PLAYING,
    STATE_SUMMARY,
    STATE_WAITING,
    TEAM_BLUE,
    TEAM_RED,
    ArenaRoom,
    RoomRules,
    encode_client_id_8,
    normalize_client_id,
    quat_from_look_dir,
    quat_from_yaw_pitch,
    quat_rotate_vec,
    sanitize_quat,
    tick_demo_bots,
    tick_orbs,
)


class TestModularServerArchitecture(unittest.TestCase):
    def test_pure_modules_have_no_transport_imports(self) -> None:
        """Pure domain/protocol/math/simulation modules must not import socket or http."""
        pkg_dir = SERVER_DIR / "picoarena_server"
        forbidden = {"socket", "http", "urllib", "fcntl"}
        pure_files = ["protocol.py", "math3d.py", "models.py", "room.py", "simulation.py"]

        for fname in pure_files:
            tree = ast.parse((pkg_dir / fname).read_text(encoding="utf-8"), filename=fname)
            imported = set()
            for node in ast.walk(tree):
                if isinstance(node, ast.Import):
                    for alias in node.names:
                        imported.add(alias.name.split(".")[0])
                elif isinstance(node, ast.ImportFrom) and node.module:
                    imported.add(node.module.split(".")[0])
            leaked = imported & forbidden
            self.assertEqual(leaked, set(), f"{fname} must remain transport-free, found: {leaked}")

    def test_math3d_look_and_rotate_unit_invariants(self) -> None:
        q_fwd = quat_from_yaw_pitch(0.0, 0.0)
        self.assertAlmostEqual(quat_rotate_vec(q_fwd, (0.0, 0.0, 1.0))[2], 1.0, places=5)

        q_back = quat_from_look_dir(0.0, 0.0, -1.0)
        rot_fwd = quat_rotate_vec(q_back, (0.0, 0.0, 1.0))
        self.assertAlmostEqual(rot_fwd[2], -1.0, places=4)

        q_nan = sanitize_quat((float("nan"), float("inf"), 0.0, 0.0))
        mag = math.sqrt(sum(c * c for c in q_nan))
        self.assertAlmostEqual(mag, 1.0, places=5)

    def test_room_domain_lifecycle_without_sockets(self) -> None:
        room = ArenaRoom("9001", RoomRules(max_petals=2, shield_hp=3, duration=60, orb_speed=16.0, win_ko=1))
        self.assertEqual(room.state, STATE_WAITING)
        p1 = room.add_or_update_player("blue01", "BlueOne", "PICO", TEAM_BLUE, ("127.0.0.1", 50001), now=10.0)
        p2 = room.add_or_update_player("red001", "RedOne", "PC", TEAM_RED, ("127.0.0.1", 50002), now=10.0)
        self.assertIsNotNone(p1)
        self.assertIsNotNone(p2)
        self.assertEqual(room.team_counts(), (1, 1))

        room.start_match(countdown=0.0)
        self.assertEqual(room.state, STATE_PLAYING)

        applied = room.apply_authoritative_hit(p1, p2, damage=2, now=12.0)
        self.assertTrue(applied)
        self.assertEqual(room.blue_score, 1)
        self.assertEqual(room.state, STATE_SUMMARY)
        self.assertEqual(room.winner, TEAM_BLUE)

        room.start_match(countdown=3.0)
        self.assertEqual(room.state, STATE_COUNTDOWN)

    def test_simulation_orb_hit_emits_callback_without_sockets(self) -> None:
        room = ArenaRoom("9002", RoomRules(max_petals=2, shield_hp=2, duration=60, orb_speed=20.0, win_ko=3))
        shooter = room.spawn_demo_bot(now=1.0, team=TEAM_BLUE)
        victim = room.spawn_demo_bot(now=1.0, team=TEAM_RED)
        assert shooter is not None and victim is not None
        room.start_match(countdown=0.0)

        victim.head_pos = [0.0, 1.60, 2.0]
        victim.shield_active = False
        room.spawn_orb(shooter, [0.0, 1.26, 1.8], [0.0, 0.0, 1.0], charged=False, team=TEAM_BLUE, from_bot=True)

        broadcasts = []
        changed = tick_orbs(room, dt=0.02, now=2.0, on_broadcast=lambda r, pkt: broadcasts.append((r.code, pkt)))
        self.assertTrue(changed)
        self.assertEqual(victim.petals, 1)
        self.assertEqual(len(broadcasts), 1)
        code, pkt = broadcasts[0]
        self.assertEqual(code, "9002")
        msg_type, atk_slot, raw_vid, _seq, dmg = HIT_STRUCT.unpack(pkt)
        self.assertEqual(msg_type, MSG_HIT)
        self.assertEqual(atk_slot, shooter.slot)
        self.assertEqual(normalize_client_id(raw_vid), victim.client_id)
        self.assertEqual(dmg, 1)

        # Verify demo bot tick runs cleanly with optional relay callback
        relayed = []
        tick_demo_bots(room, dt=0.033, now=2.5, on_relay=lambda r, cid, p: relayed.append((r.code, cid, len(p))))
        self.assertEqual(encode_client_id_8(shooter.client_id), shooter.client_id.encode("ascii").ljust(8, b" "))

    def test_server_and_unity_mirror_parity(self) -> None:
        mirror_dir = SERVER_DIR.parent / "PicoArena" / "Server"
        if not mirror_dir.is_dir():
            self.skipTest("Mirror directory not present in standalone server run")
        for fname in ("arena_server.py", "dashboard.html", "test_server.py", "test_modular_arch.py"):
            self.assertEqual(
                (SERVER_DIR / fname).read_bytes(),
                (mirror_dir / fname).read_bytes(),
                f"Mirror drift detected for {fname}",
            )
        src_pkg = SERVER_DIR / "picoarena_server"
        dst_pkg = mirror_dir / "picoarena_server"
        self.assertTrue(dst_pkg.is_dir(), "PicoArena/Server/picoarena_server missing")
        src_files = sorted(p.name for p in src_pkg.glob("*.py"))
        dst_files = sorted(p.name for p in dst_pkg.glob("*.py"))
        self.assertEqual(src_files, dst_files)
        for fname in src_files:
            self.assertEqual(
                (src_pkg / fname).read_bytes(),
                (dst_pkg / fname).read_bytes(),
                f"Mirror drift detected for picoarena_server/{fname}",
            )


if __name__ == "__main__":
    unittest.main()
