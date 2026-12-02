"""Tier 2 — Boundary & Corner Case E2E Tests."""

from __future__ import annotations

import math
import re
import socket
import time
import unittest

from tests.e2e.helpers import (
    MSG_ROOM_STATE,
    ManagedArenaServer,
    UdpWireClient,
    extract_cs_method_body,
    find_free_tcp_port,
    find_free_udp_port,
    http_json,
    http_request,
    listen_for_beacon,
    make_valid_jpeg_bytes,
    read_script,
    strip_cs_comments,
)


class TestTier2Boundaries(unittest.TestCase):
    """Boundary, limit, and error-handling tests against real interfaces."""

    def test_t2_pve_dummy_count_0_to_4_replacement_and_hp_clamp(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("MaxPracticeDummies = 3", pve)
        self.assertIn("MinDummyHp = 1", pve)
        self.assertIn("MaxDummyHp = 8", pve)
        placement_body = extract_cs_method_body(pve, r"void\s+UpdatePracticePlacement\s*\(")
        # 4th dummy replaces oldest (index 0)
        self.assertRegex(placement_body, r"RemoveAt\(0\)|pveOpponents\[0\]")
        # 0 dummies blocks start
        begin_body = extract_cs_method_body(pve, r"void\s+RequestStartPracticeCombat\s*\(")
        self.assertRegex(begin_body, r"pveOpponents\.Count\s*==\s*0|Count\s*<\s*1")
        # HP clamped [1, 8]
        adj_body = extract_cs_method_body(pve, r"void\s+AdjustPracticeDummyHp\s*\(")
        self.assertRegex(adj_body, r"Mathf\.Clamp\s*\(\s*practiceDummyHp\s*\+\s*delta\s*,\s*(1|MinDummyHp)\s*,\s*(8|MaxDummyHp)\s*\)")

    def test_t2_rules_clamping_min_max_extremes(self) -> None:
        with ManagedArenaServer(default_room=None) as srv:
            st, _, created = http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={
                    "code": "9001",
                    "rules": {
                        "maxPetals": 0,
                        "shieldHp": -5,
                        "duration": 1,
                        "orbSpeed": 1.0,
                        "winKo": 0,
                    },
                },
            )
            self.assertEqual(st, 201)
            r = created["rules"]
            self.assertEqual(r["maxPetals"], 1)
            self.assertEqual(r["shieldHp"], 1)
            self.assertEqual(r["duration"], 30)
            self.assertEqual(r["orbSpeed"], 8.0)
            self.assertEqual(r["winKo"], 3)

            st, _, patched = http_json(
                f"{srv.base_url}/api/rooms/9001/rules",
                method="PATCH",
                payload={
                    "maxPetals": 99,
                    "shieldHp": 99,
                    "duration": 999,
                    "orbSpeed": 99.0,
                    "winKo": 99,
                },
            )
            self.assertEqual(st, 200)
            r2 = patched["rules"]
            self.assertEqual(r2["maxPetals"], 8)
            self.assertEqual(r2["shieldHp"], 6)
            self.assertEqual(r2["duration"], 180)
            self.assertEqual(r2["orbSpeed"], 24.0)
            self.assertEqual(r2["winKo"], 15)

    def test_t2_hold_a_boundary_079_vs_080_and_119_vs_120_and_combat_block(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"0\.8f?", "Must define 0.8s initial hold threshold")
        self.assertRegex(probe, r"1\.2f?", "Must define 1.2s recalibrate hold threshold")
        # Threshold comparison must be >= (not >) and reset on release/cancel
        self.assertRegex(probe, r"ChargeProgress\s*>=\s*1f|requiredSeconds")
        self.assertRegex(probe, r"(ChargeProgress\s*=\s*0f?|DecayRatePerSecond)")
        # Must block recalibration during combat
        self.assertRegex(probe, r"(combatActive|CanRecalibrate|AllowRecalibrate|combatBlocked)")

    def test_t2_fpv_payload_exact_256kb_accepted_256kb_plus_1_rejected(self) -> None:
        exact_ok = make_valid_jpeg_bytes(160, 90, (10, 200, 120), exact_size=262144)
        too_big = make_valid_jpeg_bytes(160, 90, (200, 20, 20), exact_size=262145)
        with ManagedArenaServer() as srv:
            st_ok, _, _ = http_json(
                f"{srv.base_url}/api/fpv/bnd00001",
                method="POST",
                raw_body=exact_ok,
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st_ok, 200, f"Exact 262144B JPEG should succeed, got {st_ok}")

            st_big, _, _ = http_json(
                f"{srv.base_url}/api/fpv/bnd00001",
                method="POST",
                raw_body=too_big,
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st_big, 413, f"262145B payload must return 413, got {st_big}")

            # Ensure valid cached 256KB frame was NOT overwritten by rejected 413 frame
            st_get, _, got = http_request(f"{srv.base_url}/api/fpv/bnd00001.jpg")
            self.assertEqual(st_get, 200)
            self.assertEqual(len(got), 262144)

    def test_t2_fpv_non_jpeg_and_404_before_first_frame(self) -> None:
        with ManagedArenaServer() as srv:
            st_404, _, body_404 = http_json(f"{srv.base_url}/api/fpv/no_frame_yet.jpg")
            self.assertEqual(st_404, 404, f"Expected 404 before first frame, got {st_404}: {body_404}")

            st_empty, _, _ = http_request(
                f"{srv.base_url}/api/fpv/bad00001",
                method="POST",
                body=b"",
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st_empty, 400)

            st_json, _, _ = http_request(
                f"{srv.base_url}/api/fpv/bad00001",
                method="POST",
                body=b'{"not":"jpeg"}',
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st_json, 400)

            st_trav, _, _ = http_request(f"{srv.base_url}/api/fpv/..%2Fetc%2Fpasswd.jpg")
            self.assertIn(st_trav, (400, 404))

    def test_t2_demo_invalid_inputs_return_400_not_500(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            bad_payloads = [
                '{"count":"abc"}',
                '{"count":-1}',
                '{"team":9}',
                '{"countdown":"bad"}',
                '{"countdown":-5}',
                "{not-valid-json",
            ]
            for raw in bad_payloads:
                st, _, resp = http_json(
                    f"{srv.base_url}/api/rooms/4829/demo",
                    method="POST",
                    raw_body=raw.encode("utf-8"),
                    headers={"Content-Type": "application/json"},
                )
                self.assertEqual(st, 400, f"Payload {raw!r} expected HTTP 400, got {st}: {resp}")

    def test_t2_udp_http_port_conflict_fallback(self) -> None:
        h_busy = find_free_tcp_port("127.0.0.1")
        u_busy = find_free_udp_port("127.0.0.1")
        disc_port = find_free_udp_port("127.0.0.1")
        tcp_blocker = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        udp_blocker = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            tcp_blocker.bind(("127.0.0.1", h_busy))
            tcp_blocker.listen(1)
            udp_blocker.bind(("127.0.0.1", u_busy))
            with ManagedArenaServer(
                http_port=h_busy,
                udp_port=u_busy,
                discovery_port=disc_port,
            ) as srv:
                self.assertNotEqual(srv.http_port, h_busy, "Must fall back from busy HTTP port")
                self.assertNotEqual(srv.udp_port, u_busy, "Must fall back from busy UDP port")
                beacon = listen_for_beacon(disc_port, timeout=2.5, expected_http_port=srv.http_port)
                self.assertEqual(beacon["udp_port"], srv.udp_port)
                self.assertEqual(beacon["http_port"], srv.http_port)
        finally:
            tcp_blocker.close()
            udp_blocker.close()

    def test_t2_addr_room_rebind_on_fire_and_hit_port_change(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as p1, UdpWireClient("127.0.0.1", srv.udp_port) as p2:
                p1.join_room("rb000001", "P1", code="4829", team=0)
                p2.join_room("rb000002", "P2", code="4829", team=1)
                p1.recv_json_opcode(MSG_ROOM_STATE, timeout=1.5)
                p2.recv_json_opcode(MSG_ROOM_STATE, timeout=1.5)
                http_json(f"{srv.base_url}/api/rooms/4829/start", method="POST", payload={"countdown": 0})
                time.sleep(0.1)

                # Port change followed only by 0x02 FIRE
                p1.rebind_port()
                p1.send_fire(0, "rb000001", team=0)
                try:
                    st1 = p1.recv_json_opcode(MSG_ROOM_STATE, timeout=1.8)
                except TimeoutError as exc:
                    self.fail(f"Server did not rebind addr_room after 0x02 FIRE port change: {exc}")
                self.assertEqual(st1["code"], "4829")

                # Port change on victim followed only by 0x03 HIT
                p2.rebind_port()
                p2.send_hit(0, "rb000002", damage=1)
                try:
                    st2 = p2.recv_json_opcode(MSG_ROOM_STATE, timeout=1.8)
                except TimeoutError as exc:
                    self.fail(f"Server did not rebind addr_room after 0x03 HIT port change: {exc}")
                self.assertEqual(st2["code"], "4829")

    def test_t2_friendly_orb_not_intercepted_in_pulses_or_blast(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        pulses_body = extract_cs_method_body(main, r"void\s+AdvancePulses\s*\(")
        blast_body = extract_cs_method_body(main, r"void\s+TriggerChainBlast\s*\(")
        self.assertIn("es.IsFriendly", pulses_body)
        self.assertIn("es.IsFriendly", blast_body)

    def test_t2_hitbox_exact_radius_boundaries_048_and_032(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        victim_body = extract_cs_method_body(main, r"void\s+AdvanceEnemyShots\s*\(")
        attacker_body = extract_cs_method_body(mp, r"(?:void|bool)\s+TryHitRemotePlayer\s*\(")
        for name, body in (("AdvanceEnemyShots", victim_body), ("TryHitRemotePlayer", attacker_body)):
            self.assertRegex(body, r"Mathf\.Max\(0\.55f,\s*[^)]*-\s*0\.36f\)", f"{name} missing chest y=max(0.55, head.y-0.36)")
            self.assertIn("0.48f", body, f"{name} missing exact 0.48f chest radius")
            self.assertIn("0.32f", body, f"{name} missing exact 0.32f head radius")

    def test_t2_18s_sleep_eviction_vs_summary_pause(self) -> None:
        with ManagedArenaServer(default_room=None) as srv:
            http_json(f"{srv.base_url}/api/rooms", method="POST", payload={"code": "5001", "rules": {"duration": 60}})
            http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={"code": "5002", "rules": {"maxPetals": 1, "duration": 30, "winKo": 3}},
            )
            with (
                UdpWireClient("127.0.0.1", srv.udp_port) as c_play,
                UdpWireClient("127.0.0.1", srv.udp_port) as c_keep,
                UdpWireClient("127.0.0.1", srv.udp_port) as c_sum1,
                UdpWireClient("127.0.0.1", srv.udp_port) as c_sum2,
            ):
                c_play.join_room("slp00001", "Sleeper", code="5001", team=0)
                c_keep.join_room("keep0001", "Keeper", code="5001", team=1)
                c_sum1.join_room("sum00001", "SumSleeper", code="5002", team=0)
                c_sum2.join_room("sum00002", "SumWinner", code="5002", team=1)
                time.sleep(0.15)
                http_json(f"{srv.base_url}/api/rooms/5001/start", method="POST", payload={"countdown": 0})
                http_json(f"{srv.base_url}/api/rooms/5002/start", method="POST", payload={"countdown": 0})
                time.sleep(0.15)
                # Drive room 5002 into SUMMARY via 3 KOs (maxPetals=1; wait 2.0s respawn + 1.5s invuln = 3.65s between KOs)
                for ko_i in range(3):
                    c_sum1.send_hit(1, "sum00001", damage=1)
                    time.sleep(0.15)
                    _, _, snap_5002 = http_json(f"{srv.base_url}/api/state?code=5002")
                    if snap_5002["state"] == "SUMMARY":
                        break
                    if ko_i < 2:
                        time.sleep(3.65)
                _, _, snap_5002 = http_json(f"{srv.base_url}/api/state?code=5002")
                self.assertEqual(snap_5002["state"], "SUMMARY")

                # Keep c_keep alive while c_play and c_sum1 stay silent for 19s
                t_end = time.monotonic() + 19.0
                while time.monotonic() < t_end:
                    c_keep.send_pose(1, "keep0001")
                    time.sleep(1.0)

                _, _, snap_play = http_json(f"{srv.base_url}/api/state?code=5001")
                _, _, snap_sum = http_json(f"{srv.base_url}/api/state?code=5002")
                play_ids = {p["id"] for p in snap_play["players"]}
                sum_ids = {p["id"] for p in snap_sum["players"]}
                self.assertNotIn("slp00001", play_ids, "Silent >18s player in PLAYING must be evicted")
                self.assertIn("keep0001", play_ids)
                self.assertIn("sum00001", sum_ids, "SUMMARY state must pause 18s timeout eviction")

    def test_t2_device_registry_10s_ttl_expiry(self) -> None:
        with ManagedArenaServer() as srv, UdpWireClient("127.0.0.1", srv.udp_port) as cli:
            cli.send_announce("ttl00001", name="TTL-Device")
            time.sleep(0.15)
            st1, _, d1 = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(st1, 200)
            self.assertIn("ttl00001", [d["id"] for d in d1["devices"]])

            time.sleep(10.6)
            st2, _, d2 = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(st2, 200)
            self.assertNotIn("ttl00001", [d["id"] for d in d2["devices"]], "Device silent >10s must expire")

    def test_t2_hit_during_1500ms_spawn_invuln_blocked(self) -> None:
        with ManagedArenaServer(default_room=None) as srv:
            http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={"code": "5010", "rules": {"maxPetals": 2, "winKo": 5}},
            )
            with UdpWireClient("127.0.0.1", srv.udp_port) as c1, UdpWireClient("127.0.0.1", srv.udp_port) as c2:
                c1.join_room("inv00001", "Victim", code="5010", team=0)
                c2.join_room("inv00002", "Attacker", code="5010", team=1)
                time.sleep(0.15)
                http_json(f"{srv.base_url}/api/rooms/5010/start", method="POST", payload={"countdown": 0})
                time.sleep(0.15)
                # KO victim (2 petals) to trigger 2.0s respawn + 1.5s spawn invulnerability
                c1.send_hit(1, "inv00001", damage=2)
                time.sleep(2.2)  # respawned -> invuln_until = respawn + 1.5s (~1.3s left)
                c1.send_hit(1, "inv00001", damage=1)
                time.sleep(0.15)
                _, _, snap1 = http_json(f"{srv.base_url}/api/state?code=5010")
                vic1 = next(p for p in snap1["players"] if p["id"] == "inv00001")
                self.assertEqual(vic1["petals"], 2, "Hit during 1.5s post-respawn invuln must be blocked")

                time.sleep(1.5)
                c1.send_hit(1, "inv00001", damage=1)
                time.sleep(0.15)
                _, _, snap2 = http_json(f"{srv.base_url}/api/state?code=5010")
                vic2 = next(p for p in snap2["players"] if p["id"] == "inv00001")
                self.assertEqual(vic2["petals"], 1, "Hit after 1.5s spawn invuln must apply")

    def test_t2_udp_nan_inf_pose_and_fire_sanitization_and_fifo_dedup(self) -> None:
        # Run live server NaN/Inf UDP sanitization check first so regressions execute immediately
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as c1, UdpWireClient("127.0.0.1", srv.udp_port) as c2:
                c1.join_room("nan00001", "NaNSender", code="4829", team=0)
                c2.join_room("nan00002", "Receiver", code="4829", team=1)
                time.sleep(0.15)
                http_json(f"{srv.base_url}/api/rooms/4829/start", method="POST", payload={"countdown": 0})
                time.sleep(0.1)

                c1.send_pose(
                    0,
                    "nan00001",
                    head_pos=(float("nan"), float("inf"), float("-inf")),
                    head_rot=(0.0, 0.0, 0.0, 0.0),
                )
                c1.send_fire(
                    0,
                    "nan00001",
                    origin=(float("nan"), 1.0, 0.0),
                    direction=(0.0, 0.0, 0.0),
                    team=0,
                )
                time.sleep(0.15)
                _, _, snap = http_json(f"{srv.base_url}/api/state?code=4829")
                p1 = next(p for p in snap["players"] if p["id"] == "nan00001")
                for v in p1["headPos"] + p1["headRot"]:
                    self.assertTrue(math.isfinite(v), f"Non-finite value leaked into state: {v}")
                for orb in snap["orbs"]:
                    for v in orb["pos"] + orb["dir"]:
                        self.assertTrue(math.isfinite(v), f"Non-finite value leaked into orb: {v}")

        # Verify M4 ArenaLanSync 512-entry FIFO sliding window dedup
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertRegex(lan_sync, r"SeenKeyWindow\s*=\s*512\b")
        fire_body = extract_cs_method_body(lan_sync, r"void\s+HandleFirePacket\s*\(")
        hit_body = extract_cs_method_body(lan_sync, r"void\s+HandleHitPacket\s*\(")
        try_mark_body = extract_cs_method_body(lan_sync, r"bool\s+TryMarkSeen\s*\(")
        for name, body in (("HandleFirePacket", fire_body), ("HandleHitPacket", hit_body)):
            self.assertNotIn(".Clear()", body, f"{name} must not clear dedup state")
            self.assertIn("TryMarkSeen(", body, f"{name} must use TryMarkSeen sliding window")
        self.assertNotIn(".Clear()", try_mark_body, "TryMarkSeen must evict FIFO, not .Clear()")
        self.assertRegex(try_mark_body, r"order\.Count\s*>\s*SeenKeyWindow")
        self.assertIn("order.Dequeue()", try_mark_body)
        self.assertRegex(try_mark_body, r"set\.Remove\s*\(")


if __name__ == "__main__":
    unittest.main()
