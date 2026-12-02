"""Tier 3 — Cross-Feature Pairwise Integration E2E Tests."""

from __future__ import annotations

import re
import socket
import time
import unittest

from tests.e2e.helpers import (
    DASHBOARD_HTML,
    ManagedArenaServer,
    PICO_ARENA_SHADERS_DIR,
    UdpWireClient,
    UnityPlayerProcess,
    XvfbDisplay,
    extract_cs_method_body,
    find_free_tcp_port,
    find_free_udp_port,
    http_json,
    http_request,
    listen_for_beacon,
    make_valid_jpeg_bytes,
    read_mjpg_frames,
    read_script,
    read_sse_events,
    strip_cs_comments,
)


class TestTier3Pairwise(unittest.TestCase):
    """Cross-feature pairwise combinations using live server, Xvfb Linux player & contract checks."""

    def test_t3_p01_director_room_clients_0x14_fpv_3v3_sse_mjpg_dashboard(self) -> None:
        with ManagedArenaServer(default_room=None) as srv:
            st, _, created = http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={"code": "6102", "rules": {"maxPetals": 3, "shieldHp": 2, "winKo": 2}},
            )
            self.assertEqual(st, 201)
            self.assertEqual(len(created["players"]), 0)

            clients = [UdpWireClient("127.0.0.1", srv.udp_port) for _ in range(6)]
            try:
                for idx, cli in enumerate(clients):
                    cid = f"t3c{idx:05d}"
                    team = 0 if idx < 3 else 1
                    cli.send_announce(cid, name=f"BotP{idx}", app_state="OnlineRoomWait", room_code="6102", role="player")
                    cli.join_room(cid, f"BotP{idx}", code="6102", team=team)
                    jpg = make_valid_jpeg_bytes(160, 90, (40 * idx, 120, 220))
                    st_fpv, _, _ = http_request(
                        f"{srv.base_url}/api/fpv/{cid}",
                        method="POST",
                        body=jpg,
                        headers={"Content-Type": "image/jpeg"},
                    )
                    self.assertEqual(st_fpv, 200, f"FPV upload failed for {cid}: HTTP {st_fpv}")

                http_json(f"{srv.base_url}/api/rooms/6102/start", method="POST", payload={"countdown": 0})
                time.sleep(0.15)
                clients[0].send_pose(0, "t3c00000", head_pos=(0.2, 1.5, -1.0))
                clients[3].send_pose(3, "t3c00003", head_pos=(-0.2, 1.5, 4.0))
                clients[0].send_fire(0, "t3c00000", origin=(0.2, 1.3, -0.8), direction=(0.0, 0.0, 1.0), team=0)

                events = read_sse_events(f"{srv.base_url}/api/stream?code=6102", max_events=2, timeout=3.0)
                self.assertTrue(events)
                ev = events[-1]
                self.assertEqual(ev["state"], "PLAYING")
                self.assertEqual(len(ev["players"]), 6)
                self.assertIn("devices", ev)
                dev_map = {d["id"]: d for d in ev["devices"]}
                self.assertTrue(dev_map["t3c00000"]["hasFpv"])

                st_mjpg, ct_mjpg, frames = read_mjpg_frames(f"{srv.base_url}/api/fpv/t3c00000.mjpg", max_frames=1, timeout=3.0)
                self.assertEqual(st_mjpg, 200)
                self.assertIn("multipart/x-mixed-replace", ct_mjpg)
                self.assertEqual(len(frames), 1)

                html = DASHBOARD_HTML.read_text(encoding="utf-8")
                self.assertIn("/api/devices", html)
                self.assertIn("/api/fpv/", html)
            finally:
                for cli in clients:
                    cli.__exit__(None, None, None)

    def test_t3_p02_linux_player_connects_registers_pose_and_0x14_telemetry(self) -> None:
        with ManagedArenaServer(default_room="6201") as srv, XvfbDisplay(":83") as disp:
            with UnityPlayerProcess(
                [
                    "-lan-peer",
                    "127.0.0.1",
                    "-server-port",
                    str(srv.udp_port),
                    "-room",
                    "6201",
                    "-name",
                    "LinuxNode1",
                    "-team",
                    "0",
                ],
                display=disp,
            ) as player:
                deadline = time.monotonic() + 18.0
                joined = False
                pose_moved = False
                announced = False
                while time.monotonic() < deadline:
                    _, _, snap = http_json(f"{srv.base_url}/api/state?code=6201")
                    if isinstance(snap, dict) and snap.get("players"):
                        p = snap["players"][0]
                        if p.get("name") == "LinuxNode1":
                            joined = True
                            if p.get("freshness") == "LIVE" and any(abs(v) > 1e-4 for v in p.get("headPos", [])):
                                pose_moved = True
                    st_dev, _, devs = http_json(f"{srv.base_url}/api/devices")
                    if st_dev == 200 and isinstance(devs, dict):
                        if any(d.get("name") == "LinuxNode1" for d in devs.get("devices", [])):
                            announced = True
                    if joined and pose_moved and announced:
                        break
                    time.sleep(0.35)

                log = player.assert_no_fatal_errors()
                self.assertTrue(joined, f"Linux player failed to join room 6201. Log tail:\n{log[-1000:]}")
                self.assertTrue(pose_moved, f"Linux player failed to stream 0x01 POSE. Log tail:\n{log[-1000:]}")
                self.assertTrue(
                    announced,
                    "Linux player did not emit 0x14 LAN announce into /api/devices (awaiting M4 build)",
                )

    def test_t3_p03_linux_monitor_director_telemetry_no_player_slot(self) -> None:
        with ManagedArenaServer(default_room="6202") as srv, XvfbDisplay(":83") as disp:
            with UnityPlayerProcess(
                [
                    "-lan-peer",
                    "127.0.0.1",
                    "-server-port",
                    str(srv.udp_port),
                    "-room",
                    "6202",
                    "-monitor",
                    "-name",
                    "DirectorLinux",
                ],
                display=disp,
            ) as mon:
                deadline = time.monotonic() + 15.0
                seen_director = False
                while time.monotonic() < deadline:
                    st_dev, _, devs = http_json(f"{srv.base_url}/api/devices")
                    if st_dev == 200 and isinstance(devs, dict):
                        for d in devs.get("devices", []):
                            if d.get("role") == "director":
                                seen_director = True
                                break
                    if seen_director:
                        break
                    time.sleep(0.35)
                mon.assert_no_fatal_errors()
                _, _, snap = http_json(f"{srv.base_url}/api/state?code=6202")
                self.assertEqual(
                    len(snap["players"]),
                    0,
                    "Monitor/Director Linux client must NOT consume a combatant slot in room.players",
                )
                self.assertTrue(
                    seen_director,
                    "Linux -monitor client did not announce role='director' via 0x14 (awaiting M4 build)",
                )

    def test_t3_p04_hold_a_recalibration_with_3_anchor_locked_pve_dummies(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertRegex(probe, r"1\.2f?")
        self.assertRegex(probe, r"(OnAnchorRecalibrated|OnAnchorUpdated|SyncAnchor|Recalibrate)")
        self.assertIn("MaxPracticeDummies = 3", pve)
        self.assertIn("op.Home", pve)
        self.assertIn("savedDummySpots", pve)
        self.assertIn("SetParent(stage.Root", pve)

    def test_t3_p05_desktop_shift_crouch_and_unified_hitbox(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        fps_src = main + "\n" + mp
        self.assertIn("KeyCode.LeftShift", fps_src)
        self.assertIn("FpsCrouchHeight", fps_src)
        victim_body = extract_cs_method_body(main, r"void\s+AdvanceEnemyShots\s*\(")
        attacker_body = extract_cs_method_body(mp, r"(?:void|bool)\s+TryHitRemotePlayer\s*\(")
        self.assertIn("0.36f", victim_body)
        self.assertIn("0.36f", attacker_body)
        self.assertIn("0.48f", victim_body)
        self.assertIn("0.48f", attacker_body)

    def test_t3_p06_hex_shield_crack_shatter_with_48khz_audio(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        self.assertTrue((PICO_ARENA_SHADERS_DIR / "HadoHexShield.shader").is_file())
        self.assertRegex(stage, r'Shader\.Find\("PicoArena/Hado\s*Hex\s*Shield"\)')
        set_score_body = extract_cs_method_body(stage, r"void\s+SetScore\s*\(")
        self.assertIn("SpawnShieldShatterBurst", set_score_body)
        self.assertRegex(stage, r"(_Crack|_Damage|_HitTime|_ShieldRatio)", re.IGNORECASE)
        self.assertRegex(audio, r"SampleRate\s*=\s*48000\b")
        self.assertIn("PlayShieldBlock", audio)
        self.assertIn("PlayShieldBreak", audio)

    def test_t3_p07_port_fallback_beacon_discovery_vs_server_pinning(self) -> None:
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertRegex(
            lan_sync,
            r"(serverPinned|IsServerPinned|endpointPinned|pinnedServer|hasExplicitServer)",
        )
        disc_body = extract_cs_method_body(lan_sync, r"void\s+DrainDiscovery\s*\(")
        game_body = extract_cs_method_body(lan_sync, r"void\s+DrainGame\s*\(")
        self.assertRegex(disc_body, r"if\s*\(\s*serverPinned\s*\)\s*\{[^}]*!sameEndpoint[^}]*continue\s*;")
        self.assertRegex(game_body, r"serverPinned\s*\|\|\s*InRoom[^;]*continue\s*;")
        h_busy = find_free_tcp_port("127.0.0.1")
        u_busy = find_free_udp_port("127.0.0.1")
        disc = find_free_udp_port("127.0.0.1")
        tb = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        ub = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            tb.bind(("127.0.0.1", h_busy))
            tb.listen(1)
            ub.bind(("127.0.0.1", u_busy))
            with ManagedArenaServer(
                http_port=h_busy,
                udp_port=u_busy,
                discovery_port=disc,
            ) as srv:
                beacon = listen_for_beacon(disc, timeout=2.5, expected_http_port=srv.http_port)
                self.assertEqual(beacon["udp_port"], srv.udp_port)
                self.assertEqual(beacon["http_port"], srv.http_port)
        finally:
            tb.close()
            ub.close()

    def test_t3_p08_pve_titan_charged_orb_dual_rings_vs_hard_dummies(self) -> None:
        juice = strip_cs_comments(read_script("ArenaPractice.HadoJuice.cs"))
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        self.assertIn("Titan", juice)
        self.assertIn("PracticeDifficulty.Hard", pve)
        self.assertIn("OrbRingA", stage)
        self.assertIn("OrbRingB", stage)
        self.assertIn("FlowState.Summary", pve + "\n" + read_script("ArenaPractice.Flow.cs"))


if __name__ == "__main__":
    unittest.main()
