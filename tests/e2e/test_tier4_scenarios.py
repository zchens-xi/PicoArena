"""Tier 4 — Real-World End-to-End Application Scenarios (>=5 scenarios)."""

from __future__ import annotations

import subprocess
import tempfile
import time
import unittest
import zipfile
from pathlib import Path

import yaml
from PIL import Image, ImageStat

from tests.e2e.helpers import (
    ANDROID_APK_PATH,
    CI_WORKFLOW_PATH,
    LINUX_PLAYER_BIN,
    LINUX_UNITY_PLAYER_SO,
    MSG_ROOM_STATE,
    PICO_ARENA_SERVER_MIRROR,
    REPO_CI_WORKFLOW_PATH,
    REPO_DIR,
    SERVER_DIR,
    ManagedArenaServer,
    UdpWireClient,
    UnityPlayerProcess,
    XvfbDisplay,
    find_free_udp_port,
    http_json,
    http_request,
    listen_for_beacon,
    make_valid_jpeg_bytes,
    read_mjpg_frames,
    read_script,
    read_sse_events,
    run_unity_editmode_tests_once,
    strip_cs_comments,
)


class TestTier4Scenarios(unittest.TestCase):
    """End-to-end multi-process, Xvfb Linux player, and release-gate scenarios."""

    def test_t4_s01_full_3v3_tournament_match_lifecycle(self) -> None:
        """Scenario 1: Director creates room -> 6 clients announce & join 3v3 -> combat KO -> SUMMARY -> reset."""
        with ManagedArenaServer(default_room=None) as srv:
            st, _, created = http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={"code": "8101", "rules": {"maxPetals": 1, "shieldHp": 2, "duration": 45, "winKo": 3}},
            )
            self.assertEqual(st, 201)
            self.assertEqual(len(created["players"]), 0)

            clients = [UdpWireClient("127.0.0.1", srv.udp_port) for _ in range(6)]
            try:
                for i, cli in enumerate(clients):
                    cid = f"tr8101_{i}"
                    cli.send_announce(cid, name=f"Pro{i}", app_state="OnlineRoomWait", room_code="8101")
                    cli.join_room(cid, f"Pro{i}", code="8101", team=0 if i < 3 else 1)
                time.sleep(0.2)

                st_start, _, snap_cd = http_json(
                    f"{srv.base_url}/api/rooms/8101/start",
                    method="POST",
                    payload={"countdown": 0.4},
                )
                self.assertEqual(st_start, 200)
                self.assertEqual(snap_cd["state"], "COUNTDOWN")

                time.sleep(0.6)
                for i, cli in enumerate(clients):
                    cli.send_pose(i, f"tr8101_{i}", head_pos=(-1.0 + i * 0.4, 1.6, -1.0 if i < 3 else 4.0))
                clients[0].send_fire(0, "tr8101_0", team=0)

                # Drive 3 KOs on Red team (slot 3, maxPetals=1) to win for Blue (winKo=3)
                for _ko in range(3):
                    clients[3].send_hit(0, "tr8101_3", damage=1)
                    time.sleep(0.15)
                    _, _, cur = http_json(f"{srv.base_url}/api/state?code=8101")
                    if cur["state"] == "SUMMARY":
                        break
                    time.sleep(3.65)  # 2.0s respawn + 1.5s spawn invulnerability

                events = read_sse_events(f"{srv.base_url}/api/stream?code=8101", max_events=2, timeout=3.0)
                self.assertTrue(events)
                self.assertEqual(events[-1]["state"], "SUMMARY")
                self.assertEqual(events[-1]["winner"], 0)
                self.assertGreaterEqual(events[-1]["blueScore"], 3)

                st_rst, _, snap_rst = http_json(f"{srv.base_url}/api/rooms/8101/reset", method="POST", payload={})
                self.assertEqual(st_rst, 200)
                self.assertEqual(snap_rst["state"], "WAITING")
                self.assertEqual(snap_rst["blueScore"], 0)
                self.assertEqual(snap_rst["redScore"], 0)
            finally:
                for cli in clients:
                    cli.__exit__(None, None, None)

    def test_t4_s02_pve_practice_flow_and_linux_rendered_smoke(self) -> None:
        """Scenario 2: Rendered Xvfb -arena-preview + PvE setup/combat/48kHz audio/VFX contract verification."""
        with XvfbDisplay(":83") as disp, tempfile.TemporaryDirectory(prefix="pico_t4_pve_") as tmpdir:
            tmp = Path(tmpdir)
            png_path = tmp / "pve_preview.png"
            frames_dir = tmp / "frames"
            frames_dir.mkdir(parents=True, exist_ok=True)
            log_path = tmp / "pve_preview.log"
            with UnityPlayerProcess(
                ["-arena-preview", str(png_path), "-arena-frames", str(frames_dir)],
                display=disp,
                log_path=log_path,
            ) as player:
                rc = player.wait(timeout=45)
                log = player.assert_no_fatal_errors()

            self.assertEqual(rc, 0, f"Linux -arena-preview exited {rc}:\n{log[-1000:]}")
            self.assertTrue(png_path.is_file())
            with Image.open(png_path) as img:
                stat = ImageStat.Stat(img.convert("RGB"))
                self.assertGreater(sum(stat.stddev), 5.0)
            self.assertEqual(len(list(frames_dir.glob("frame-*.jpg"))), 38)
            self.assertIn("[PicoArena] Verified", log)

        # Contract verification for full R1/R3/R4/R5 PvE experience
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        self.assertIn("MaxPracticeDummies = 3", pve)
        self.assertRegex(probe, r"0\.8f?")
        self.assertRegex(audio, r"SampleRate\s*=\s*48000\b")

    def test_t4_s03_director_ar_monitor_and_multi_fpv_lifecycle(self) -> None:
        """Scenario 3: Multi-client FPV streams + Director room control + Linux -monitor under Xvfb :83."""
        with ManagedArenaServer(default_room=None) as srv, XvfbDisplay(":83") as disp:
            st, _, _ = http_json(f"{srv.base_url}/api/rooms", method="POST", payload={"code": "8102"})
            self.assertEqual(st, 201)
            st_demo, _, snap_demo = http_json(
                f"{srv.base_url}/api/rooms/8102/demo",
                method="POST",
                payload={"count": 2, "autoStart": True, "countdown": 0},
            )
            self.assertEqual(st_demo, 200)
            self.assertEqual(len(snap_demo["players"]), 2)

            with (
                UdpWireClient("127.0.0.1", srv.udp_port) as c1,
                UdpWireClient("127.0.0.1", srv.udp_port) as c2,
                UnityPlayerProcess(
                    [
                        "-lan-peer",
                        "127.0.0.1",
                        "-server-port",
                        str(srv.udp_port),
                        "-http-port",
                        str(srv.http_port),
                        "-room",
                        "8102",
                        "-monitor",
                    ],
                    display=disp,
                ) as monitor_proc,
            ):
                c1.send_announce("fpv8102a", name="PlayerA", room_code="8102", app_state="Playing")
                c2.send_announce("fpv8102b", name="PlayerB", room_code="8102", app_state="Playing")
                jpg_a = make_valid_jpeg_bytes(160, 90, (220, 60, 60))
                jpg_b = make_valid_jpeg_bytes(160, 90, (60, 60, 220))
                st_a, _, _ = http_request(f"{srv.base_url}/api/fpv/fpv8102a", method="POST", body=jpg_a, headers={"Content-Type": "image/jpeg"})
                st_b, _, _ = http_request(f"{srv.base_url}/api/fpv/fpv8102b", method="POST", body=jpg_b, headers={"Content-Type": "image/jpeg"})
                self.assertEqual(st_a, 200)
                self.assertEqual(st_b, 200)

                st_m, ct_m, frames_a = read_mjpg_frames(f"{srv.base_url}/api/fpv/fpv8102a.mjpg", max_frames=1, timeout=3.0)
                self.assertEqual(st_m, 200)
                self.assertIn("multipart/x-mixed-replace", ct_m)
                self.assertEqual(len(frames_a), 1)

                deadline = time.monotonic() + 12.0
                while time.monotonic() < deadline:
                    st_poll, _, devs_poll = http_json(f"{srv.base_url}/api/devices")
                    if st_poll == 200 and isinstance(devs_poll, dict):
                        poll_by_id = {d["id"]: d for d in devs_poll.get("devices", [])}
                        if (
                            poll_by_id.get("fpv8102a", {}).get("hasFpv") is True
                            and poll_by_id.get("fpv8102b", {}).get("hasFpv") is True
                            and any(d.get("role") == "director" for d in devs_poll.get("devices", []))
                        ):
                            break
                    time.sleep(0.25)

                monitor_proc.assert_no_fatal_errors()

                # Verify Director never occupied a combatant slot and devices list reflects FPV + director
                _, _, snap_after = http_json(f"{srv.base_url}/api/state?code=8102")
                self.assertEqual(len(snap_after["players"]), 2)
                st_dev, _, devs = http_json(f"{srv.base_url}/api/devices")
                self.assertEqual(st_dev, 200)
                dev_by_id = {d["id"]: d for d in devs["devices"]}
                self.assertTrue(dev_by_id["fpv8102a"]["hasFpv"])
                self.assertTrue(dev_by_id["fpv8102b"]["hasFpv"])
                self.assertTrue(
                    any(d.get("role") == "director" for d in devs["devices"]),
                    "Linux -monitor client must announce role='director' via 0x14 (awaiting M4 build)",
                )

    def test_t4_s04_lan_auto_discovery_and_18s_sleep_recovery(self) -> None:
        """Scenario 4: LAN beacon discovery + Linux player join + 18s sleep eviction & recovery."""
        disc_port = find_free_udp_port("127.0.0.1")
        with ManagedArenaServer(discovery_port=disc_port, default_room="8103") as srv, XvfbDisplay(":83") as disp:
            beacon = listen_for_beacon(disc_port, timeout=2.5, expected_http_port=srv.http_port)
            self.assertEqual(beacon["udp_port"], srv.udp_port)
            self.assertTrue(any(r["code"] == "8103" for r in beacon["rooms"]))

            with (
                UnityPlayerProcess(
                    ["-lan-peer", "127.0.0.1", "-server-port", str(srv.udp_port), "-room", "8103", "-name", "LinuxLive", "-team", "0"],
                    display=disp,
                ) as linux_cli,
                UdpWireClient("127.0.0.1", srv.udp_port) as sleeper,
            ):
                sleeper.join_room("slp8103", "SleepHeadset", code="8103", team=1)
                deadline = time.monotonic() + 12.0
                both_present = False
                while time.monotonic() < deadline:
                    _, _, snap = http_json(f"{srv.base_url}/api/state?code=8103")
                    names = {p["name"] for p in snap.get("players", [])}
                    if {"LinuxLive", "SleepHeadset"}.issubset(names):
                        both_present = True
                        break
                    time.sleep(0.3)
                self.assertTrue(both_present, "Both Linux player and simulated headset should join room 8103")

                http_json(f"{srv.base_url}/api/rooms/8103/start", method="POST", payload={"countdown": 0})
                # Let sleeper go silent for 18.8s while LinuxLive keeps streaming POSE
                time.sleep(18.8)
                linux_cli.assert_no_fatal_errors()
                _, _, snap_after = http_json(f"{srv.base_url}/api/state?code=8103")
                ids_after = {p["id"] for p in snap_after.get("players", [])}
                self.assertNotIn("slp8103", ids_after, "Silent sleeper must be evicted after 18s")
                self.assertTrue(any(p["name"] == "LinuxLive" for p in snap_after.get("players", [])))

                # Sleeper wakes up and re-joins cleanly
                sleeper.join_room("slp8103", "SleepHeadset", code="8103", team=1)
                st_rejoin = sleeper.recv_json_opcode(MSG_ROOM_STATE, timeout=1.5)
                self.assertEqual(st_rejoin["code"], "8103")

    def test_t4_s05_ci_workflow_and_dual_platform_gate_dry_validation(self) -> None:
        """Scenario 5: Server unit tests + Server mirror parity + CI YAML + Linux/Android artifact gate + EditMode."""
        # 1. Server unit suite
        srv_res = subprocess.run(
            ["python3", "-m", "unittest", "discover", "-s", str(SERVER_DIR), "-p", "test_*.py"],
            capture_output=True,
            text=True,
            timeout=60,
        )
        self.assertEqual(srv_res.returncode, 0, f"server/test_server.py failed:\n{srv_res.stdout}\n{srv_res.stderr}")

        # 2. Server mirror parity
        for fname in ("arena_server.py", "dashboard.html", "test_server.py"):
            self.assertEqual((SERVER_DIR / fname).read_bytes(), (PICO_ARENA_SERVER_MIRROR / fname).read_bytes())

        # 3. Gitee remote cleanliness
        git_rem = subprocess.run(["git", "-C", str(REPO_DIR), "remote", "-v"], capture_output=True, text=True, check=True)
        self.assertIn("gitee.com", git_rem.stdout)
        self.assertNotIn("github.com", git_rem.stdout)

        # 4. Linux & Android build artifacts
        self.assertTrue(LINUX_PLAYER_BIN.is_file())
        self.assertTrue(LINUX_UNITY_PLAYER_SO.is_file())
        self.assertTrue(ANDROID_APK_PATH.is_file())
        with zipfile.ZipFile(ANDROID_APK_PATH, "r") as zf:
            names = set(zf.namelist())
            self.assertIn("lib/arm64-v8a/libil2cpp.so", names)
            self.assertIn("AndroidManifest.xml", names)

        # 5. CI workflow YAML schema & jobs
        wf_path = CI_WORKFLOW_PATH if CI_WORKFLOW_PATH.is_file() else REPO_CI_WORKFLOW_PATH
        self.assertTrue(wf_path.is_file(), f"Missing CI workflow at {CI_WORKFLOW_PATH} or {REPO_CI_WORKFLOW_PATH}")
        wf_data = yaml.safe_load(wf_path.read_text(encoding="utf-8"))
        self.assertIsInstance(wf_data, dict)
        self.assertIn("jobs", wf_data)

        # 6. Unity EditMode CLI gate
        rc, summary, log = run_unity_editmode_tests_once()
        self.assertEqual(rc, 0, f"EditMode failed:\n{log[-1200:]}")
        self.assertGreater(summary["total"], 0)
        self.assertEqual(summary["failed"], 0, f"EditMode failures: {summary['failures']}")
        self.assertEqual(summary["skipped"], 0, f"EditMode skipped: {summary['skipped']}")
        self.assertEqual(summary["passed"], summary["total"], f"EditMode passed {summary['passed']}/{summary['total']}")


if __name__ == "__main__":
    unittest.main()
