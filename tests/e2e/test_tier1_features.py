"""Tier 1 — Opaque-Box Feature Coverage Tests (F1-F20)."""

from __future__ import annotations

import json
import os
import re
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
    DASHBOARD_HTML,
    LINUX_PLAYER_BIN,
    LINUX_UNITY_PLAYER_SO,
    MSG_FIRE,
    MSG_HIT,
    MSG_POSE,
    MSG_ROOM_LIST,
    MSG_ROOM_STATE,
    PICO_ARENA_DIR,
    PICO_ARENA_EDITOR_DIR,
    PICO_ARENA_MANIFEST,
    PICO_ARENA_RESOURCES_DIR,
    PICO_ARENA_SCRIPTS_DIR,
    PICO_ARENA_SERVER_MIRROR,
    PICO_ARENA_SHADERS_DIR,
    PICO_ARENA_TESTS_EDITMODE_DIR,
    PROJECT_ROOT,
    REPO_CI_WORKFLOW_PATH,
    REPO_DIR,
    SERVER_DIR,
    SYNC_PROJECTS_SH,
    ManagedArenaServer,
    UdpWireClient,
    UnityPlayerProcess,
    XvfbDisplay,
    extract_cs_method_body,
    http_json,
    http_request,
    make_valid_jpeg_bytes,
    read_all_scripts_concat,
    read_mjpg_frames,
    read_script,
    read_sse_events,
    run_unity_editmode_tests_once,
    strip_cs_comments,
)


class TestF1MrTransparentAndUnbounded(unittest.TestCase):
    """F1 (R1.1): MR video passthrough transparent & PICO MR Safeguard disabled."""

    def test_f1_pxr_project_setting_mr_safeguard_disabled(self) -> None:
        asset = PICO_ARENA_RESOURCES_DIR / "PXR_ProjectSetting.asset"
        self.assertTrue(asset.is_file(), f"Missing {asset}")
        text = asset.read_text(encoding="utf-8")
        self.assertRegex(text, r"(?m)^\s*videoSeeThrough:\s*1\b")
        self.assertRegex(text, r"(?m)^\s*spatialAnchor:\s*1\b")
        self.assertRegex(text, r"(?m)^\s*mrSafeguard:\s*0\b", "mrSafeguard must be 0 for unbounded MR")

    def test_f1_setup_script_sets_mr_safeguard_false(self) -> None:
        setup_cs = (PICO_ARENA_EDITOR_DIR / "PicoArenaSetup.cs").read_text(encoding="utf-8")
        clean = strip_cs_comments(setup_cs)
        self.assertIn("videoSeeThrough = true", clean)
        self.assertIn("spatialAnchor = true", clean)
        self.assertRegex(clean, r"mrSafeguard\s*=\s*false", "PicoArenaSetup.cs must set mrSafeguard = false")

    def test_f1_arena_probe_disables_guardian_and_enables_vst(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertIn("EnableVideoSeeThrough", probe)
        self.assertIn("SetVisible(false)", probe)
        self.assertIn("SetGuardianSystemDisable(true)", probe)

    def test_f1_arena_probe_pause_resume_vst_restore(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertIn("OnApplicationPause", probe)
        self.assertIn("OnApplicationFocus", probe)
        self.assertIn("VstDisplayStatusChanged", probe)

    def test_f1_camera_clear_color_transparent_in_mr(self) -> None:
        src = strip_cs_comments(
            read_script("ArenaProbe.cs") + "\n" + read_script("ArenaPractice.cs") + "\n" + read_script("PracticeStage.cs")
        )
        self.assertIn("CameraClearFlags.SolidColor", src)
        self.assertIn("Color.clear", src)


class TestF2HoldAChargeRingAndGuidance(unittest.TestCase):
    """F2 (R1.2): Long-press Right-A (0.8s initial / 1.2s recalibrate) charge ring & Chinese guidance."""

    def test_f2_hold_a_initial_threshold_08s(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"0\.8f?", "ArenaProbe.cs must define 0.8s initial hold-A threshold")

    def test_f2_hold_a_recalibrate_threshold_12s(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"1\.2f?", "ArenaProbe.cs must define 1.2s recalibration hold-A threshold")

    def test_f2_hold_a_early_release_resets_progress(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertNotIn("if (pressed && !buttonWasPressed && !anchorRequested)", probe)
        if re.search(r"HoldDeployAction\s+Advance\s*\(", probe):
            body = extract_cs_method_body(probe, r"HoldDeployAction\s+Advance\s*\(")
            # Extract post-hold release section after `if (buttonHeld) { ... }`
            m_hold = re.search(r"if\s*\(\s*buttonHeld\s*\)", body)
            self.assertIsNotNone(m_hold, "HoldDeployTracker.Advance must check buttonHeld")
            hold_block = extract_cs_method_body(body[m_hold.start() :], r"if\s*\(\s*buttonHeld\s*\)")
            release_tail = body[m_hold.start() + len(hold_block) :]
            self.assertRegex(
                release_tail,
                r"(ChargeProgress\s*=\s*(?:0f?|Mathf\.Max\s*\(\s*0f?\s*,\s*ChargeProgress\s*-)|HoldDeployAction\.Canceled)",
                "Release path after buttonHeld must reset or decay ChargeProgress",
            )
        else:
            body = extract_cs_method_body(probe, r"void\s+(?:UpdateAnchorHold|Update)\s*\(")
            self.assertRegex(body, r"!\s*pressed|else\b")
            self.assertRegex(
                body,
                r"(ChargeProgress|holdElapsed)\s*=\s*(?:0f?|Mathf\.Max\s*\(\s*0f?)",
                "Hold-A update must reset/decay progress on release",
            )

    def test_f2_hold_a_ground_charge_ring_created(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"(ProgressRing|TrackRing|chargeIndicatorRoot|ChargeRing|HoldRing)", re.IGNORECASE)

    def test_f2_hold_a_chinese_guidance_text(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"[\u4e00-\u9fff]+", "ArenaProbe.cs must render Chinese hold-A guidance text")
        self.assertIn("TextMesh", probe)


class TestF3SpatialAnchorAndDomainVfx(unittest.TestCase):
    """F3 (R1.3): Spatial anchor at y=0 and HADO domain expansion VFX."""

    def test_f3_anchor_created_at_floor_y0_horizontal_yaw(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertIn("CreateSpatialAnchorAsync", probe)
        self.assertRegex(probe, r"new Vector3\([^)]*,\s*0f\s*,[^)]*\)")

    def test_f3_domain_vfx_center_pillar_shockwave(self) -> None:
        src = strip_cs_comments(read_script("ArenaProbe.cs") + "\n" + read_script("PracticeStage.cs"))
        self.assertRegex(src, r"(DomainPillar|EnergyPillar|Shockwave|pillar|光柱)", re.IGNORECASE)

    def test_f3_domain_vfx_expanding_ground_scan_rings(self) -> None:
        src = strip_cs_comments(read_script("ArenaProbe.cs") + "\n" + read_script("PracticeStage.cs"))
        self.assertRegex(src, r"(ScanRing|DomainRing|ExpandRing|scanRing)", re.IGNORECASE)

    def test_f3_domain_vfx_corner_markers_and_perimeter(self) -> None:
        src = strip_cs_comments(read_script("ArenaProbe.cs") + "\n" + read_script("PracticeStage.cs"))
        self.assertRegex(src, r"(Corner|Perimeter|Boundary|domainExpand)", re.IGNORECASE)

    def test_f3_domain_expand_audio_triggered(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertIn("PlayHoldDeployComplete", src)


class TestF4AnchorRecalibrationAndSync(unittest.TestCase):
    """F4 (R1.4): Non-combat 1.2s anchor recalibration and dummy anchor sync."""

    def test_f4_recalibrate_destroys_old_anchor_and_creates_new(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertIn("DestroyAnchor", probe)
        self.assertIn("CreateSpatialAnchorAsync", probe)

    def test_f4_recalibrate_blocked_during_active_combat(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertRegex(src, r"(CanRecalibrate|AllowRecalibrate|isCombat|FlowState\.Playing)")

    def test_f4_recalibrate_preserves_anchor_relative_pve_dummies(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("op.Home", pve)
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"(OnAnchorRecalibrated|OnAnchorUpdated|SyncAnchor|Recalibrate)")

    def test_f4_recalibrate_preserves_saved_dummy_spots(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("savedDummySpots", pve)
        self.assertIn("SetParent(stage.Root", pve)

    def test_f4_recalibrate_replays_domain_expansion_vfx(self) -> None:
        probe = strip_cs_comments(read_script("ArenaProbe.cs"))
        self.assertRegex(probe, r"(PlayDomainDeployVfx|TriggerDomainExpansion|PlayDomainExpansion|StartDomainExpand)")


class TestF5LanDeviceAutoDiscovery(unittest.TestCase):
    """F5 (R2.1): Pre-room 0x14 LAN announce, /api/devices, SSE devices, dashboard & Unity."""

    def test_f5_udp_0x14_announce_registers_pre_room_device(self) -> None:
        with ManagedArenaServer() as srv, UdpWireClient("127.0.0.1", srv.udp_port) as cli:
            cli.send_announce("pico0001", name="PICO-Alpha", app_state="ModeSelect", role="player")
            time.sleep(0.15)
            status, _, data = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(status, 200, f"/api/devices returned HTTP {status}: {data}")
            ids = {d["id"]: d for d in data["devices"]}
            self.assertIn("pico0001", ids)
            self.assertEqual(ids["pico0001"]["appState"], "ModeSelect")
            self.assertEqual(ids["pico0001"]["role"], "player")
            self.assertEqual(ids["pico0001"]["ip"], "127.0.0.1")

    def test_f5_get_api_devices_schema_fields(self) -> None:
        required_fields = {
            "id",
            "ip",
            "name",
            "device",
            "appState",
            "roomCode",
            "petals",
            "maxPetals",
            "shieldHp",
            "maxShieldHp",
            "anchorLocated",
            "fps",
            "mode",
            "role",
            "lastSeenMs",
            "hasFpv",
            "fpvUpdatedMs",
        }
        with ManagedArenaServer() as srv, UdpWireClient("127.0.0.1", srv.udp_port) as cli:
            cli.send_announce("dev12345", name="PICO-Schema", anchor_located=True, fps=89.5)
            time.sleep(0.15)
            status, _, data = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(status, 200)
            self.assertTrue(data.get("devices"), "Expected announced device in /api/devices")
            dev = data["devices"][0]
            missing = required_fields - set(dev.keys())
            self.assertFalse(missing, f"Missing fields in /api/devices entry: {sorted(missing)}")

    def test_f5_sse_stream_includes_devices_array(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv, UdpWireClient("127.0.0.1", srv.udp_port) as cli:
            cli.send_announce("sse00001", name="SSE-PICO", app_state="Title")
            time.sleep(0.1)
            events = read_sse_events(f"{srv.base_url}/api/stream?code=4829", max_events=2, timeout=3.0)
            self.assertTrue(events)
            self.assertIn("devices", events[-1], "SSE /api/stream payload must include 'devices'")
            ids = [d["id"] for d in events[-1]["devices"]]
            self.assertIn("sse00001", ids)

    def test_f5_dashboard_html_renders_lan_devices_panel(self) -> None:
        with ManagedArenaServer() as srv:
            status, _, raw = http_request(f"{srv.base_url}/")
            self.assertEqual(status, 200)
            html = raw.decode("utf-8")
            self.assertNotRegex(html, r"https?://", "dashboard.html must have zero external CDN URLs")
            self.assertIn("/api/devices", html)
            self.assertIn("devices", html)

    def test_f5_unity_client_sends_0x14_announce(self) -> None:
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertRegex(lan_sync, r"0x14|MsgClientAnnounce", "ArenaLanSync.cs must send 0x14 LAN announce")
        self.assertIn("appState", lan_sync)


class TestF6RealFpvCaptureAndPlayback(unittest.TestCase):
    """F6 (R2.2): FPV JPEG upload, .jpg/.mjpg serving, device hasFpv, dashboard & ArenaFpvCapture."""

    def test_f6_post_fpv_jpeg_and_get_jpg_roundtrip(self) -> None:
        jpeg = make_valid_jpeg_bytes(160, 90, (30, 180, 250))
        with ManagedArenaServer() as srv:
            st, _, post_res = http_json(
                f"{srv.base_url}/api/fpv/ply00001",
                method="POST",
                raw_body=jpeg,
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st, 200, f"POST /api/fpv failed: {st} {post_res}")
            self.assertTrue(post_res.get("ok"))

            st_get, hdrs, got = http_request(f"{srv.base_url}/api/fpv/ply00001.jpg")
            self.assertEqual(st_get, 200)
            self.assertIn("image/jpeg", hdrs.get("content-type", ""))
            self.assertIn("no-store", hdrs.get("cache-control", ""))
            self.assertEqual(got, jpeg)

    def test_f6_get_fpv_mjpg_multipart_stream(self) -> None:
        jpeg1 = make_valid_jpeg_bytes(160, 90, (255, 40, 40))
        jpeg2 = make_valid_jpeg_bytes(160, 90, (40, 255, 40))
        with ManagedArenaServer() as srv:
            st, _, _ = http_request(
                f"{srv.base_url}/api/fpv/plymjpg1",
                method="POST",
                body=jpeg1,
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st, 200)
            # Trigger second frame shortly after stream opens
            import threading

            def _push_second() -> None:
                time.sleep(0.25)
                http_request(
                    f"{srv.base_url}/api/fpv/plymjpg1",
                    method="POST",
                    body=jpeg2,
                    headers={"Content-Type": "image/jpeg"},
                )

            t = threading.Thread(target=_push_second, daemon=True)
            t.start()
            status, ct, frames = read_mjpg_frames(f"{srv.base_url}/api/fpv/plymjpg1.mjpg", max_frames=2, timeout=4.0)
            t.join(timeout=1.0)
            self.assertEqual(status, 200)
            self.assertIn("multipart/x-mixed-replace", ct)
            self.assertGreaterEqual(len(frames), 2)
            self.assertTrue(frames[0].startswith(b"\xff\xd8"))
            self.assertTrue(frames[1].startswith(b"\xff\xd8"))

    def test_f6_fpv_updates_device_hasFpv_flag(self) -> None:
        jpeg = make_valid_jpeg_bytes(128, 72, (90, 90, 240))
        with ManagedArenaServer() as srv, UdpWireClient("127.0.0.1", srv.udp_port) as cli:
            cli.send_announce("fpvdev01", name="PICO-FPV")
            time.sleep(0.1)
            st, _, _ = http_request(
                f"{srv.base_url}/api/fpv/fpvdev01",
                method="POST",
                body=jpeg,
                headers={"Content-Type": "image/jpeg"},
            )
            self.assertEqual(st, 200)
            st_dev, _, dev_data = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(st_dev, 200)
            devs = {d["id"]: d for d in dev_data["devices"]}
            self.assertIn("fpvdev01", devs)
            self.assertTrue(devs["fpvdev01"]["hasFpv"])
            self.assertGreaterEqual(devs["fpvdev01"]["fpvUpdatedMs"], 0)

    def test_f6_dashboard_html_fpv_mjpg_player_tags(self) -> None:
        html = DASHBOARD_HTML.read_text(encoding="utf-8")
        self.assertIn("/api/fpv/", html)
        self.assertIn(".mjpg", html)

    def test_f6_unity_fpv_capture_async_readback_exists(self) -> None:
        fpv_cs = strip_cs_comments(read_script("ArenaFpvCapture.cs"))
        self.assertIn("AsyncGPUReadback", fpv_cs)
        self.assertIn("RenderTexture", fpv_cs)
        self.assertIn("/api/fpv/", fpv_cs)


class TestF7DirectorRoomAndArMonitor(unittest.TestCase):
    """F7 (R2.3): Non-player Director room APIs and ArenaDirectorMonitor AR viewfinder."""

    def test_f7_director_create_room_non_player_isolation(self) -> None:
        with ManagedArenaServer(default_room=None) as srv, UdpWireClient("127.0.0.1", srv.udp_port) as dir_cli:
            dir_cli.send_announce("dir00001", name="PC-Director", app_state="Monitor", role="director")
            st, _, created = http_json(
                f"{srv.base_url}/api/rooms",
                method="POST",
                payload={"code": "7701", "rules": {"maxPetals": 5, "shieldHp": 4, "duration": 60}},
            )
            self.assertEqual(st, 201, f"Director room create failed: {st} {created}")
            self.assertEqual(created["code"], "7701")
            self.assertEqual(len(created["players"]), 0, "Director must NOT occupy a room.players slot")
            st_dev, _, devs = http_json(f"{srv.base_url}/api/devices")
            self.assertEqual(st_dev, 200)
            self.assertEqual(devs["devices"][0]["role"], "director")

    def test_f7_director_room_rules_start_reset_demo_delete(self) -> None:
        with ManagedArenaServer(default_room=None) as srv:
            st, _, _ = http_json(f"{srv.base_url}/api/rooms", method="POST", payload={"code": "7702"})
            self.assertEqual(st, 201)
            st, _, r = http_json(
                f"{srv.base_url}/api/rooms/7702/rules",
                method="PATCH",
                payload={"maxPetals": 6, "shieldHp": 2},
            )
            self.assertEqual(st, 200)
            self.assertEqual(r["rules"]["maxPetals"], 6)
            st, _, d = http_json(
                f"{srv.base_url}/api/rooms/7702/demo",
                method="POST",
                payload={"count": 2, "autoStart": False},
            )
            self.assertEqual(st, 200)
            self.assertEqual(len(d["players"]), 2)
            st, _, s = http_json(f"{srv.base_url}/api/rooms/7702/start", method="POST", payload={"countdown": 0.5})
            self.assertEqual(st, 200)
            self.assertEqual(s["state"], "COUNTDOWN")
            st, _, rst = http_json(f"{srv.base_url}/api/rooms/7702/reset", method="POST", payload={})
            self.assertEqual(st, 200)
            self.assertEqual(rst["state"], "WAITING")
            st, _, deleted = http_json(f"{srv.base_url}/api/rooms/7702", method="DELETE")
            self.assertEqual(st, 200)
            self.assertEqual(deleted["deleted"], "7702")

    def test_f7_director_monitor_class_and_4_camera_modes(self) -> None:
        mon = strip_cs_comments(read_script("ArenaDirectorMonitor.cs"))
        for mode_kw in ("Free", "Fpv", "Shoulder", "Multi"):
            self.assertRegex(mon, re.compile(mode_kw, re.IGNORECASE), f"Missing camera mode matching {mode_kw}")

    def test_f7_director_ar_viewfinder_overlays(self) -> None:
        mon = strip_cs_comments(read_script("ArenaDirectorMonitor.cs"))
        self.assertRegex(mon, r"(Frustum|Fov|Pyramid)", re.IGNORECASE)
        self.assertRegex(mon, r"(SightRay|GazeRay|LookRay|LineRenderer)", re.IGNORECASE)
        self.assertRegex(mon, r"(LockRing|TacticalRing|FloorRing)", re.IGNORECASE)

    def test_f7_director_cli_and_menu_entry(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        flow = strip_cs_comments(read_script("ArenaPractice.Flow.cs"))
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        self.assertRegex(src, r"-monitor|-director")
        self.assertRegex(src, r"FlowState\.(?:Monitor|DirectorMonitor)")
        init_body = extract_cs_method_body(mp, r"void\s+InitLanIfRequested\s*\(")
        self.assertRegex(init_body, r'"-monitor"')
        self.assertIn("EnterDirectorMonitor", init_body)
        self.assertIn("EnterDirectorMonitor", extract_cs_method_body(flow, r"void\s+BuildModeSelectMenu\s*\("))
        self.assertIn('"Monitor"', extract_cs_method_body(mp, r"void\s+UpdateLanMultiplayer\s*\("))


class TestF8SciFiMechAndDummy3dMeshes(unittest.TestCase):
    """F8 (R3.1): HadoMeshFactory procedural sci-fi humanoid armor meshes."""

    def test_f8_hado_mesh_factory_exists_and_generates_armor(self) -> None:
        factory = strip_cs_comments(read_script("HadoMeshFactory.cs"))
        self.assertIn("class HadoMeshFactory", factory)
        self.assertIn("new Mesh", factory)
        self.assertRegex(factory, r"(Visor|Chest|Pauldron|Torso)", re.IGNORECASE)

    def test_f8_humanoid_visual_preserves_rig_and_signature(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        self.assertIn("CreateHumanoidVisual(", stage)
        for bone in ("UpperBody", "LeftLeg", "RightLeg", "RightArm", "LeftArm", "HandChargeOrb", "Ground Anchor"):
            self.assertIn(bone, stage)

    def test_f8_humanoid_mesh_vertex_complexity_above_primitive(self) -> None:
        factory = strip_cs_comments(read_script("HadoMeshFactory.cs"))
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        self.assertIn("HadoMeshFactory", stage)
        self.assertIn("RecalculateNormals", factory)

    def test_f8_dummy_hit_flash_preserves_core_and_anchor(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("ApplyHitRecoil", pve)
        self.assertIn("RestoreFlash", pve)

    def test_f8_humanoid_animate_crouch_and_stride(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        body = extract_cs_method_body(stage, r"void\s+AnimateHumanoid\s*\(")
        self.assertIn("UpperBody", body)
        self.assertIn("LeftLeg", body)
        self.assertIn("RightLeg", body)


class TestF9HadoOrbAndChargeVfx(unittest.TestCase):
    """F9 (R3.2): Palm vortex, bright core + dual rings, flow ribbon trail, arc burst."""

    def test_f9_orb_has_core_and_dual_counter_rotating_rings(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        body = extract_cs_method_body(stage, r"AttachOrbRings\s*\(")
        self.assertIn("OrbRingA", body)
        self.assertIn("OrbRingB", body)
        self.assertIn("OrbRingSpinner", body)

    def test_f9_orb_trail_uses_procedural_ribbon_not_bare_cube(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs") + "\n" + read_script("PracticeStage.cs"))
        # Must not spawn a bare PrimitiveType.Cube for Pulse Trail
        m = re.search(r"PrimitiveType\.Cube[^;]*Pulse Trail|Pulse Trail[^;]*PrimitiveType\.Cube", src)
        self.assertIsNone(m, "Pulse Trail must use procedural tapered/ribbon mesh, not PrimitiveType.Cube")
        self.assertRegex(src, r"(CreateOrbTrailMesh|TrailRenderer|CreateRibbon|HadoMeshFactory)", re.IGNORECASE)

    def test_f9_palm_charge_vortex_vfx_present(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertRegex(src, r"(ChargeVortex|PalmVortex|chargeVortex|VortexRing)", re.IGNORECASE)

    def test_f9_orb_impact_and_cancel_arc_burst_vfx(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertRegex(src, r"(ArcBurst|ImpactArc|ElectricArc|SpawnHitImpact)", re.IGNORECASE)

    def test_f9_orb_rings_dispose_cleanly(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs"))
        body = extract_cs_method_body(src, r"void\s+ClearEffects\s*\(")
        self.assertIn("Destroy(", body)


class TestF10GeodesicHexHoneycombShield(unittest.TestCase):
    """F10 (R3.3): Curved geodesic hex shield, HadoHexShield.shader, ripple, cracks, shatter."""

    def test_f10_hado_hex_shield_shader_exists_and_compiles(self) -> None:
        shader_path = PICO_ARENA_SHADERS_DIR / "HadoHexShield.shader"
        self.assertTrue(shader_path.is_file(), f"Missing shader: {shader_path}")
        txt = shader_path.read_text(encoding="utf-8")
        clean = strip_cs_comments(txt)
        self.assertRegex(clean, r'(?m)^\s*Shader\s+"[^"]+"\s*\{', "Invalid ShaderLab header")
        self.assertRegex(clean, r"\bSubShader\b", "ShaderLab missing SubShader block")
        self.assertRegex(clean, r"\bPass\b", "ShaderLab missing Pass block")
        # Verify balanced curly braces across ShaderLab file
        depth = 0
        for ch in clean:
            if ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                self.assertGreaterEqual(depth, 0, "Unmatched closing '}' in HadoHexShield.shader")
        self.assertEqual(depth, 0, "Unbalanced '{' / '}' braces in HadoHexShield.shader")
        has_cg = "CGPROGRAM" in clean and "ENDCG" in clean
        has_hlsl = "HLSLPROGRAM" in clean and "ENDHLSL" in clean
        self.assertTrue(has_cg or has_hlsl, "Shader must contain balanced CGPROGRAM/ENDCG or HLSLPROGRAM/ENDHLSL")
        if has_cg:
            self.assertEqual(clean.count("CGPROGRAM"), clean.count("ENDCG"))
        if has_hlsl:
            self.assertEqual(clean.count("HLSLPROGRAM"), clean.count("ENDHLSL"))
        self.assertRegex(clean, r"(?m)^\s*#pragma\s+vertex\s+\w+")
        self.assertRegex(clean, r"(?m)^\s*#pragma\s+fragment\s+\w+")
        self.assertIn("UNITY_VERTEX_OUTPUT_STEREO", clean)
        self.assertIn("multi_compile_instancing", clean)

    def test_f10_shield_mesh_is_curved_geodesic_hex_dome(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        factory = strip_cs_comments(read_script("HadoMeshFactory.cs"))
        src = stage + "\n" + factory
        self.assertRegex(src, r"Hado\s*Hex\s*Shield")
        self.assertRegex(src, r"(Geodesic|Dome|HexDome|CurvedHex)", re.IGNORECASE)
        self.assertIn("CreateCurvedHexDomeShieldMesh", src)
        self.assertIn("CreateCurvedHexDomeFrameMesh", src)
        create_shield = extract_cs_method_body(stage, r"GameObject\s+CreateShieldVisual\s*\(")
        self.assertIn("hexShieldMesh", create_shield)
        self.assertIn("hexFrameMesh", create_shield)

    def test_f10_shield_color_and_crack_progression_with_hp(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        body = extract_cs_method_body(stage, r"void\s+UpdateShieldColor\s*\(")
        self.assertRegex(body, r"(_Crack|_Damage|_ShieldRatio|SetFloat)", re.IGNORECASE)

    def test_f10_shield_hit_ripple_triggered_on_block(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertRegex(src, r"(_HitTime|_Ripple|TriggerShieldRipple|SetVector)", re.IGNORECASE)

    def test_f10_shield_shatter_crystal_scatter_on_break(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        self.assertRegex(src, r"(ShieldShatter|SpawnShieldShatter|ShatterShard)", re.IGNORECASE)


class TestF11SpatialUiAndArenaDetails(unittest.TestCase):
    """F11 (R3.4): Desktop ShowCallout, Chinese holographic UI, 3D petals, floor chevrons, hint board."""

    def test_f11_desktop_show_callout_renders_visibly(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        stage_callout_body = extract_cs_method_body(stage, r"void\s+ShowCallout\s*\(")
        self.assertIn("callout", stage_callout_body)
        if "if (!desktop)" not in stage:
            return
        # M2 OnGUI desktop callout path: ArenaPractice.ShowCallout populates desktopCalloutText & OnGUI draws it
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        desktop = strip_cs_comments(read_script("ArenaPractice.Desktop.cs"))
        ap_callout = extract_cs_method_body(main, r"void\s+ShowCallout\s*\(")
        self.assertIn("desktopCalloutText", ap_callout)
        self.assertIn("desktopCalloutTimer", ap_callout)
        self.assertRegex(ap_callout, r"isDesktop\s*&&\s*!isCapturing")
        ongui = extract_cs_method_body(desktop, r"void\s+OnGUI\s*\(")
        self.assertIn("desktopCalloutText", ongui)
        self.assertRegex(ongui, r"(Label|GUI\.Label)\s*\([^;]*desktopCalloutText")

    def test_f11_chinese_spatial_ui_titles_and_buttons(self) -> None:
        flow = strip_cs_comments(read_script("ArenaPractice.Flow.cs"))
        self.assertIn("ChineseFont", read_script("PracticeStage.cs"))
        self.assertRegex(flow, r"[\u4e00-\u9fff]+")
        self.assertIn("SpatialButton", flow)

    def test_f11_3d_petal_crystals_around_chest(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        self.assertIn("HADO Petals", stage)
        self.assertIn("Cyber Crystal", stage)

    def test_f11_tactical_floor_chevrons_and_bounds(self) -> None:
        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        self.assertRegex(stage, r"(Chevron|TacticalLine|ArenaGrid|CourtMark)", re.IGNORECASE)

    def test_f11_practice_setup_right_hint_board_always_visible(self) -> None:
        flow = strip_cs_comments(read_script("ArenaPractice.Flow.cs"))
        self.assertRegex(flow, r"PracticeSetup")
        enter_body = extract_cs_method_body(flow, r"void\s+EnterPracticePlacement\s*\(")
        self.assertIn("BuildPracticeSetupPanel", enter_body)
        self.assertIn("PositionPracticeSetupPanel", enter_body)
        self.assertIn("practiceSetupRoot.gameObject.SetActive(true)", enter_body)
        self.assertRegex(flow, r"(hint|提示|提醒|操作|操控)", re.IGNORECASE)
        refresh_body = extract_cs_method_body(flow, r"void\s+RefreshPracticeSetupPanel\s*\(")
        self.assertIn("左手 X", refresh_body)
        self.assertIn("右手 B", refresh_body)


class TestF12Audio48kHzSpatialSystem(unittest.TestCase):
    """F12 (R4.1): 48 kHz procedural synth, 3.2-5.5 kHz dip, soft attack, 3D spatial pool, Android guard."""

    def test_f12_arena_audio_sample_rate_is_48khz(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        self.assertRegex(audio, r"SampleRate\s*=\s*48000\b", "ArenaAudio SampleRate must be 48000 Hz")

    def test_f12_audio_3200_5500hz_attenuation_applied(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        self.assertRegex(
            audio,
            r"(EarCanal|Notch|Biquad|BandStop|DipFilter|Attenuat(?:e|ion))",
            "ArenaAudio.cs must implement an ear-canal / notch / biquad attenuation filter",
        )
        self.assertRegex(
            audio,
            r"(Mathf\.Cos|Mathf\.Sin|Mathf\.Pow|b0|a1|omega|alpha)",
            "ArenaAudio.cs must compute DSP filter coefficients for 3.2-5.5 kHz attenuation",
        )
        finalize_sig_m = re.search(r"FinalizeClip\s*\([^)]*\)", audio)
        self.assertIsNotNone(finalize_sig_m, "ArenaAudio.cs missing FinalizeClip")
        finalize_body = extract_cs_method_body(audio, r"AudioClip\s+FinalizeClip\s*\(")
        m_dip = re.search(
            r"ApplyEarCanalDip\s*\(\s*[^,]+,\s*(\d+(?:\.\d+)?)\s*f?\s*,\s*[^,]+,\s*([^)]+)\)",
            finalize_body,
        )
        self.assertIsNotNone(m_dip, "FinalizeClip must invoke ApplyEarCanalDip with target frequency and gain")
        freq_hz = float(m_dip.group(1))
        self.assertTrue(
            3200.0 <= freq_hz <= 5500.0,
            f"Ear-canal dip frequency {freq_hz} Hz must lie in 3200-5500 Hz range",
        )
        gain_arg = m_dip.group(2).strip()
        if re.fullmatch(r"-\d+(?:\.\d+)?[fd]?", gain_arg):
            self.assertLess(float(gain_arg.rstrip("fd")), 0.0)
        else:
            m_def = re.search(rf"\b{re.escape(gain_arg)}\s*=\s*(-\d+(?:\.\d+)?)[fd]?", finalize_sig_m.group(0))
            self.assertIsNotNone(m_def, f"Ear-canal dip gain argument {gain_arg!r} must default to negative dB")
            self.assertLess(float(m_def.group(1)), 0.0)

    def test_f12_audio_soft_attack_envelope_no_click(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        sig_m = re.search(r"AudioClip\s+FinalizeClip\s*\(([^)]*)\)", audio)
        self.assertIsNotNone(sig_m, "ArenaAudio.cs missing FinalizeClip")
        atk_m = re.search(r"attackMs\s*=\s*(\d+(?:\.\d+)?)[fd]?", sig_m.group(1))
        self.assertIsNotNone(atk_m, "FinalizeClip must define positive default attackMs")
        self.assertGreater(float(atk_m.group(1)), 0.0)
        body = extract_cs_method_body(audio, r"AudioClip\s+FinalizeClip\s*\(")
        self.assertIn("Mathf.Cos", body, "FinalizeClip must apply raised-cosine soft attack/release ramp")
        self.assertRegex(body, r"data\[0\]\s*=\s*0f\s*;", "FinalizeClip must enforce zero-crossing start sample")

    def test_f12_audio_3d_spatial_pool_and_clamped_doppler(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        self.assertRegex(audio, r"spatialBlend\s*=\s*1(\.0)?f")
        self.assertRegex(audio, r"dopplerLevel\s*=")

    @staticmethod
    def _branch_requires_unity_android(expr: str) -> bool:
        py_expr = expr.replace("&&", " and ").replace("||", " or ").replace("!", " not ")
        syms = sorted(set(re.findall(r"\b[A-Za-z_][A-Za-z0-9_]*\b", py_expr)) - {"and", "or", "not", "True", "False", "true", "false"})
        if "UNITY_ANDROID" not in syms:
            return False
        other_syms = [s for s in syms if s != "UNITY_ANDROID"][:6]
        # Every assignment with UNITY_ANDROID=False must evaluate False
        for mask in range(1 << len(other_syms)):
            env = {"UNITY_ANDROID": False, "true": True, "false": False}
            for bit, sym in enumerate(other_syms):
                env[sym] = bool((mask >> bit) & 1)
            try:
                if bool(eval(py_expr, {"__builtins__": {}}, env)):
                    return False
            except Exception:
                return False
        return True

    def test_f12_audio_android_pico_spatializer_guard(self) -> None:
        clean = strip_cs_comments(read_script("ArenaAudio.cs"))
        stack: list[list[str]] = []
        for lineno, line in enumerate(clean.splitlines(), start=1):
            stripped = line.strip()
            if stripped.startswith("#if "):
                stack.append([stripped[4:].strip()])
                continue
            if stripped.startswith("#elif "):
                if stack:
                    prior = " || ".join(f"({e})" for e in stack[-1])
                    cur = stripped[6:].strip()
                    stack[-1].append(f"!({prior}) && ({cur})")
                continue
            if stripped.startswith("#else"):
                if stack:
                    prior = " || ".join(f"({e})" for e in stack[-1])
                    stack[-1].append(f"!({prior})")
                continue
            if stripped.startswith("#endif"):
                if stack:
                    stack.pop()
                continue
            android_active = any(self._branch_requires_unity_android(frame[-1]) for frame in stack)
            if re.search(r"\b(?:PXR_Audio|Spatializer)\b", line):
                self.assertTrue(
                    android_active,
                    f"ArenaAudio.cs:{lineno} uses PXR_Audio/Spatializer outside active #if UNITY_ANDROID guard: {stripped}",
                )
        self.assertRegex(clean, r"spatialize", re.IGNORECASE)


class TestF13CompleteHadoSoundCoverage(unittest.TestCase):
    """F13 (R4.2): All V2 + Contract 2 sound cue methods in ArenaAudio.cs."""

    def test_f13_audio_preserves_all_v2_public_methods(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        for method in (
            "PlayShot",
            "PlayHit",
            "PlayShieldBlock",
            "PlayShieldBreak",
            "PlayCountdown",
            "PlayVictory",
            "PlayDefeat",
            "PlayDomainExpand",
            "ToggleBattlePulse",
            "Dispose",
        ):
            self.assertIn(method, audio)

    def test_f13_audio_implements_hold_deploy_cues(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        for method in ("PlayHoldDeployTick", "PlayHoldDeployComplete", "PlayHoldDeployCancel"):
            self.assertIn(method, audio)

    def test_f13_audio_implements_orb_and_pve_cues(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        for method in ("PlayOrbFlightWhoosh", "PlayPveDummyPlace", "PlayPveSpawn", "PlayPveTelegraph"):
            self.assertIn(method, audio)

    def test_f13_audio_implements_combat_and_cover_cues(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        for method in ("PlayCoverHit", "PlayCoverBreak", "PlayPlayerHit", "PlayPetalDrop", "PlayDash", "PlayKO"):
            self.assertIn(method, audio)

    def test_f13_audio_implements_ui_and_voice_cues(self) -> None:
        audio = strip_cs_comments(read_script("ArenaAudio.cs"))
        for method in ("PlayUiHover", "PlayUiSlider", "PlayVoiceCue"):
            self.assertIn(method, audio)


class TestF14ZeroRegressionPveAndFlow(unittest.TestCase):
    """F14 (R5.1): Startup Title -> ModeSelect -> PracticeSetup, <=3 locked dummies, HP 1..8, Right B start."""

    def test_f14_startup_enters_title_then_mode_select(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        flow = strip_cs_comments(read_script("ArenaPractice.Flow.cs"))
        self.assertIn("EnterTitle()", main)
        self.assertIn("EnterModeSelect()", flow)

    def test_f14_pve_left_x_places_max_3_dummies_never_starts(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        self.assertIn("MaxPracticeDummies = 3", pve)
        self.assertIn("SpawnPracticeDummy", pve)
        spawn_body = extract_cs_method_body(pve, r"void\s+SpawnPracticeDummy\s*\(")
        for forbidden in ("RequestStartPracticeCombat", "BeginPracticeCombat", "FlowState.Countdown", "FlowState.Playing"):
            self.assertNotIn(forbidden, spawn_body)

        update_body = extract_cs_method_body(pve, r"void\s+UpdatePracticePlacement\s*\(")
        place_block = extract_cs_method_body(update_body, r"if\s*\(\s*placePressed\b[^)]*\)")
        for forbidden in ("RequestStartPracticeCombat", "BeginPracticeCombat", "FlowState.Countdown", "FlowState.Playing"):
            self.assertNotIn(
                forbidden,
                place_block,
                f"UpdatePracticePlacement placePressed branch must never invoke {forbidden}",
            )

        # Verify ReadControllerInput does not map Left-X (placeDown) to start combat
        ctrl_body = extract_cs_method_body(main, r"void\s+ReadControllerInput\s*\(")
        self.assertRegex(
            ctrl_body,
            r"UpdatePracticePlacement\s*\(\s*Time\.deltaTime\s*,\s*aimRay\s*,\s*placeDown\s*,\s*startDown",
            "ReadControllerInput must pass placeDown (Left X) separately from startDown (Right B)",
        )
        self.assertNotRegex(
            ctrl_body,
            r"if\s*\([^)]*(?:leftX|placeDown)[^)]*\)[^{;]*(?:RequestStartPracticeCombat|BeginPracticeCombat|FlowState\.(?:Countdown|Playing))",
        )

    def test_f14_pve_dummies_anchor_locked_never_follow_player(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("op.Home", pve)
        self.assertIn("stage.Root", pve)

    def test_f14_pve_ai_hp_range_1_to_8_and_difficulty(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("MinDummyHp = 1", pve)
        self.assertIn("MaxDummyHp = 8", pve)
        adj_body = extract_cs_method_body(pve, r"void\s+AdjustPracticeDummyHp\s*\(")
        self.assertRegex(adj_body, r"Mathf\.Clamp\s*\(\s*practiceDummyHp\s*\+\s*delta\s*,\s*(1|MinDummyHp)\s*,\s*(8|MaxDummyHp)\s*\)")
        self.assertIn("PracticeDifficulty", pve)

    def test_f14_pve_right_b_explicit_start_countdown(self) -> None:
        pve = strip_cs_comments(read_script("ArenaPractice.Pve.cs"))
        self.assertIn("RequestStartPracticeCombat", pve)
        self.assertIn("0.45f", pve)


class TestF15DesktopControlsAndDeadlocks(unittest.TestCase):
    """F15 (R5.2): Universal WASD/Space/Shift, Escape & focus-loss cursor/charge reset, LookRotation guards."""

    def test_f15_desktop_wasd_movement_and_bounds(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs") + "\n" + read_script("ArenaPractice.Multiplayer.cs"))
        self.assertIn("KeyCode.W", src)
        self.assertIn("KeyCode.A", src)
        self.assertIn("KeyCode.S", src)
        self.assertIn("KeyCode.D", src)
        self.assertIn("2.75f", src)
        self.assertIn("4.55f", src)

    def test_f15_desktop_space_jump_and_shift_crouch(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs") + "\n" + read_script("ArenaPractice.Multiplayer.cs"))
        self.assertIn("KeyCode.Space", src)
        self.assertIn("FpsJumpSpeed", src)
        self.assertIn("KeyCode.LeftShift", src)
        self.assertIn("FpsCrouchHeight", src)

    def test_f15_desktop_escape_and_focus_loss_unlock_cursor(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs") + "\n" + read_script("ArenaPractice.Desktop.cs"))
        self.assertIn("KeyCode.Escape", src)
        self.assertIn("OnApplicationFocus", src)
        self.assertIn("CursorLockMode.None", src)

    def test_f15_desktop_focus_loss_resets_charge_deadlock(self) -> None:
        src = strip_cs_comments(read_script("ArenaPractice.cs") + "\n" + read_script("ArenaPractice.Desktop.cs"))
        focus_body = extract_cs_method_body(src, r"void\s+OnApplicationFocus\s*\(")
        if "ReleaseDesktopInputState" in focus_body:
            rel_body = extract_cs_method_body(src, r"void\s+ReleaseDesktopInputState\s*\(")
            self.assertIn("charging = false", rel_body)
            self.assertIn("chargeElapsed = 0f", rel_body)
        else:
            self.assertIn("charging = false", focus_body)
            self.assertIn("chargeElapsed = 0f", focus_body)

    def test_f15_look_rotation_zero_vector_guards(self) -> None:
        src = strip_cs_comments(read_all_scripts_concat())
        matches = list(re.finditer(r"Quaternion\.LookRotation\s*\(", src))
        self.assertTrue(matches)
        for m in matches:
            window = src[max(0, m.start() - 360) : m.start()]
            self.assertRegex(
                window,
                r"(sqrMagnitude|magnitude|==\s*Vector3\.zero|!=\s*Vector3\.zero|SafeLookRotation)",
                f"Unguarded Quaternion.LookRotation near offset {m.start()}",
            )
        space = strip_cs_comments(read_script("ArenaSpace.cs"))
        safe_body = extract_cs_method_body(
            space,
            r"Quaternion\s+SafeLookRotation\s*\(\s*Vector3\s+forward\s*,\s*Vector3\s+upwards\s*,\s*Quaternion\s+fallback",
        )
        self.assertIn("sqrMagnitude", safe_body)
        self.assertIn("IsInfinity", safe_body)
        self.assertIn("Vector3.Dot", safe_body)


class TestF16CombatAndRulesBugFixes(unittest.TestCase):
    """F16 (R5.3): !es.IsFriendly orb skip, symmetrical 0.48/0.32 hitbox, shield cap, localPetals."""

    def test_f16_friendly_orb_skipped_in_advance_pulses(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        body = extract_cs_method_body(main, r"void\s+AdvancePulses\s*\(")
        self.assertIn("IsFriendly", body, "AdvancePulses must skip es.IsFriendly orbs")

    def test_f16_friendly_orb_skipped_in_trigger_chain_blast(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        body = extract_cs_method_body(main, r"void\s+TriggerChainBlast\s*\(")
        self.assertIn("IsFriendly", body, "TriggerChainBlast must skip es.IsFriendly orbs")

    def test_f16_unified_chest_head_hitbox_symmetry(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        victim_body = extract_cs_method_body(main, r"void\s+AdvanceEnemyShots\s*\(")
        attacker_body = extract_cs_method_body(mp, r"(?:void|bool)\s+TryHitRemotePlayer\s*\(")
        for name, body in (("AdvanceEnemyShots", victim_body), ("TryHitRemotePlayer", attacker_body)):
            self.assertIn("0.36f", body, f"{name} must use chest offset headPos.y - 0.36f")
            self.assertIn("0.48f", body, f"{name} must use chest radius 0.48f")
            self.assertIn("0.32f", body, f"{name} must use head radius 0.32f")

    def test_f16_online_shield_hp_capped_to_room_rule(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        flow = strip_cs_comments(read_script("ArenaPractice.Flow.cs"))
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))

        # 1. Inspect EffectiveMaxShield in ArenaPractice.cs
        eff_m = re.search(r"\bint\s+EffectiveMaxShield\s*(?:=>[^;]+;|\{)", main, flags=re.DOTALL)
        self.assertIsNotNone(eff_m, "EffectiveMaxShield property missing in ArenaPractice.cs")
        eff_src = eff_m.group(0)
        if eff_src.endswith("{"):
            eff_src = extract_cs_method_body(main, r"\bint\s+EffectiveMaxShield\b")
        self.assertIn("onlineShieldHp", eff_src, "EffectiveMaxShield must respect onlineShieldHp room rule")
        self.assertNotRegex(
            eff_src,
            r"Mathf\.Max\s*\(\s*(?:onlineShieldHp|CurrentMaxShield)\s*,\s*(?:CurrentMaxShield|onlineShieldHp)\s*\)",
            "EffectiveMaxShield must cap to room rule onlineShieldHp, not Mathf.Max(onlineShieldHp, CurrentMaxShield)",
        )

        # 2. Inspect ApplyServerRoomState in ArenaPractice.Multiplayer.cs
        apply_body = extract_cs_method_body(mp, r"void\s+ApplyServerRoomState\s*\(")
        self.assertNotRegex(
            apply_body,
            r"Mathf\.Max\s*\(\s*(?:shieldHp|onlineShieldHp|CurrentMaxShield)\s*,\s*(?:onlineShieldHp|shieldHp|CurrentMaxShield)\s*\)",
            "ApplyServerRoomState respawn must cap shieldHp to room rule, not Mathf.Max(shieldHp, onlineShieldHp)",
        )
        self.assertRegex(
            apply_body,
            r"shieldHp\s*=\s*[^;]*(?:EffectiveMaxShield|onlineShieldHp)",
            "ApplyServerRoomState must set/cap shieldHp using EffectiveMaxShield or onlineShieldHp",
        )

        # 3. Inspect BeginOnlineMatchCountdown & BeginOnlineMatchPlaying
        flow_mp = flow + "\n" + mp
        for fn in (r"void\s+BeginOnlineMatchCountdown\s*\(", r"void\s+BeginOnlineMatchPlaying\s*\("):
            body = extract_cs_method_body(flow_mp, fn)
            self.assertNotRegex(
                body,
                r"Mathf\.Max\s*\(\s*(?:onlineShieldHp|shieldHp|CurrentMaxShield)\s*,\s*(?:CurrentMaxShield|onlineShieldHp|shieldHp)\s*\)",
            )
            self.assertRegex(body, r"ResetMatchCounters\s*\([^;]*(?:EffectiveMaxShield|onlineShieldHp)")

    def test_f16_midmatch_local_petals_and_powerup_restore(self) -> None:
        juice = strip_cs_comments(read_script("ArenaPractice.HadoJuice.cs"))
        try_hit_body = extract_cs_method_body(juice, r"bool\s+TryHitPowerUp\s*\(")
        restore_branch = extract_cs_method_body(try_hit_body, r"if\s*\(\s*powerUpKind\s*==\s*PowerUpKind\.Restore\s*\)")
        self.assertIsNone(
            re.search(r"\blocalPetals\s*=\s*\d+\s*;", restore_branch),
            "PowerUpKind.Restore must NOT hardcode localPetals to a constant literal",
        )
        self.assertRegex(
            restore_branch,
            r"\blocalPetals\s*=[^;]*(?:onlineMaxPetals|CurrentMaxPetals|MaxPetals|EffectiveMaxPetals)",
            "PowerUpKind.Restore must restore localPetals toward dynamic max petals",
        )


class TestF17ServerAndNetReliability(unittest.TestCase):
    """F17 (R5.4): Wire structs, endpoint pinning, 512 FIFO dedup, addr_room rebind, 18s sleep recovery."""

    def test_f17_wire_structs_and_3v3_protocol_baseline(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            clients = [UdpWireClient("127.0.0.1", srv.udp_port) for _ in range(7)]
            try:
                for idx in range(6):
                    cid = f"p{idx:07d}"
                    clients[idx].join_room(cid, f"P{idx}", code="4829")
                    st = clients[idx].recv_json_opcode(0x20, timeout=1.5)
                    self.assertEqual(st["code"], "4829")
                # 7th client joins -> should not enter 6-player room 4829
                clients[6].join_room("p0000006", "Overflow", code="4829")
                time.sleep(0.15)
                _, _, snap = http_json(f"{srv.base_url}/api/state?code=4829")
                self.assertEqual(len(snap["players"]), 6)
                teams = [p["team"] for p in snap["players"]]
                self.assertEqual(teams.count(0), 3)
                self.assertEqual(teams.count(1), 3)
            finally:
                for c in clients:
                    c.__exit__(None, None, None)

    def test_f17_endpoint_pinning_ignores_foreign_beacon(self) -> None:
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertRegex(
            lan_sync,
            r"(serverPinned|IsServerPinned|endpointPinned|pinnedServer|hasExplicitServer)",
            "ArenaLanSync must pin explicit -server",
        )
        disc_body = extract_cs_method_body(lan_sync, r"void\s+DrainDiscovery\s*\(")
        self.assertRegex(
            disc_body,
            r"if\s*\(\s*serverPinned\s*\)\s*\{[^}]*!sameEndpoint[^}]*continue\s*;",
            "DrainDiscovery must ignore foreign beacons when pinned",
        )
        game_body = extract_cs_method_body(lan_sync, r"void\s+DrainGame\s*\(")
        self.assertRegex(
            game_body,
            r"serverPinned\s*\|\|\s*InRoom[^;]*continue\s*;",
            "DrainGame must drop packets from non-pinned endpoints",
        )

    def test_f17_sliding_window_dedup_fifo_512(self) -> None:
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertRegex(lan_sync, r"SeenKeyWindow\s*=\s*512\b")
        fire_body = extract_cs_method_body(lan_sync, r"void\s+HandleFirePacket\s*\(")
        hit_body = extract_cs_method_body(lan_sync, r"void\s+HandleHitPacket\s*\(")
        mark_body = extract_cs_method_body(lan_sync, r"bool\s+TryMarkSeen\s*\(")
        self.assertNotIn(".Clear()", fire_body, "HandleFirePacket must use 512 FIFO sliding window, not .Clear()")
        self.assertNotIn(".Clear()", hit_body, "HandleHitPacket must use 512 FIFO sliding window, not .Clear()")
        self.assertIn("TryMarkSeen", fire_body)
        self.assertIn("TryMarkSeen", hit_body)
        self.assertIn("SeenKeyWindow", mark_body)
        self.assertIn("Dequeue()", mark_body)

    def test_f17_addr_room_rebind_on_udp_port_change(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as c1, UdpWireClient("127.0.0.1", srv.udp_port) as c2:
                c1.join_room("rebind01", "Mover", code="4829", team=0)
                c2.join_room("rebind02", "Watcher", code="4829", team=1)
                c1.recv_json_opcode(0x20, timeout=1.5)
                c2.recv_json_opcode(0x20, timeout=1.5)
                http_json(f"{srv.base_url}/api/rooms/4829/start", method="POST", payload={"countdown": 0})
                time.sleep(0.1)

                # Simulate NAT/port change on c1 and immediately send 0x02 FIRE (without 0x01 POSE)
                c1.rebind_port()
                c1.send_fire(0, "rebind01", team=0)
                # Server must rebind c1's addr_room and deliver 0x20 ROOM_STATE heartbeat to the new port
                st_after = c1.recv_json_opcode(MSG_ROOM_STATE, timeout=1.8)
                self.assertEqual(st_after["code"], "4829")

    def test_f17_sleep_18s_eviction_and_client_recovery(self) -> None:
        lan_sync = strip_cs_comments(read_script("ArenaLanSync.cs"))
        self.assertIn("InRoomSilenceRejoinSec", lan_sync)
        poll_body = extract_cs_method_body(lan_sync, r"void\s+Poll\s*\(")
        self.assertIn("InRoomSilenceRejoinSec", poll_body)
        self.assertIn("pendingRoomCode", poll_body)
        room_state_body = extract_cs_method_body(lan_sync, r"void\s+HandleRoomState\s*\(")
        self.assertIn("!foundSelf", room_state_body)
        self.assertIn("wasInThisRoom", room_state_body)
        self.assertIn("pendingRoomCode", room_state_body)
        resume_body = extract_cs_method_body(lan_sync, r"void\s+NotifyApplicationResumed\s*\(")
        self.assertIn("SendJoinPacket", resume_body)
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        self.assertIn("NotifyApplicationResumed", main)
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        self.assertIn("ApplyServerRoomState", mp)


class TestF18UnityTestFrameworkAndEditMode(unittest.TestCase):
    """F18 (R6.1): com.unity.test-framework, .asmdef layout, EditMode scripts, and CLI execution."""

    def test_f18_manifest_contains_unity_test_framework(self) -> None:
        manifest = json.loads(PICO_ARENA_MANIFEST.read_text(encoding="utf-8"))
        self.assertIn("com.unity.test-framework", manifest.get("dependencies", {}))

    def test_f18_asmdef_files_present_and_valid_json(self) -> None:
        expected = {
            "PicoArena.asmdef": PICO_ARENA_SCRIPTS_DIR / "PicoArena.asmdef",
            "PicoArena.Editor.asmdef": PICO_ARENA_EDITOR_DIR / "PicoArena.Editor.asmdef",
            "PicoArena.Tests.EditMode.asmdef": PICO_ARENA_TESTS_EDITMODE_DIR / "PicoArena.Tests.EditMode.asmdef",
        }
        for name, path in expected.items():
            self.assertTrue(path.is_file(), f"Missing {name} at {path}")
            data = json.loads(path.read_text(encoding="utf-8"))
            self.assertIn("name", data)
            if name == "PicoArena.Tests.EditMode.asmdef":
                self.assertEqual(data.get("includePlatforms"), ["Editor"])

    def test_f18_editmode_test_scripts_exist(self) -> None:
        self.assertTrue(PICO_ARENA_TESTS_EDITMODE_DIR.is_dir(), f"Missing {PICO_ARENA_TESTS_EDITMODE_DIR}")
        cs_files = list(PICO_ARENA_TESTS_EDITMODE_DIR.glob("*.cs"))
        self.assertGreater(len(cs_files), 0, "Expected >=1 EditMode C# test file")

    def test_f18_editmode_tests_exist_and_pass(self) -> None:
        rc, summary, log = run_unity_editmode_tests_once()
        self.assertEqual(rc, 0, f"Unity EditMode exited {rc}:\n{log[-1500:]}")
        self.assertGreater(summary["total"], 0, "Expected >0 Unity EditMode tests executed")
        self.assertEqual(summary["failed"], 0, f"Unity EditMode failures: {summary['failures']}")
        self.assertEqual(summary["skipped"], 0, f"Unity EditMode skipped tests: {summary['skipped']}")
        self.assertEqual(
            summary["passed"],
            summary["total"],
            f"Expected all EditMode tests to pass ({summary['passed']}/{summary['total']})",
        )

    def test_f18_sync_projects_preserves_packages_and_tests(self) -> None:
        txt = SYNC_PROJECTS_SH.read_text(encoding="utf-8")
        self.assertIn("Assets/", txt)
        self.assertIn("manifest.json", txt)


class TestF19GitHubMirrorAndActionsCi(unittest.TestCase):
    """F19 (R6.2): .github/workflows/ci.yml schema & jobs, Gitee remote untouched, GitHub mirror."""

    def _find_ci_workflow(self) -> Path:
        if CI_WORKFLOW_PATH.is_file():
            return CI_WORKFLOW_PATH
        if REPO_CI_WORKFLOW_PATH.is_file():
            return REPO_CI_WORKFLOW_PATH
        raise AssertionError(f"Missing CI workflow at {CI_WORKFLOW_PATH} or {REPO_CI_WORKFLOW_PATH}")

    def test_f19_ci_workflow_yaml_exists_and_valid(self) -> None:
        wf = self._find_ci_workflow()
        data = yaml.safe_load(wf.read_text(encoding="utf-8"))
        self.assertIsInstance(data, dict)
        self.assertIn("jobs", data)
        self.assertTrue(data["jobs"])

    def test_f19_ci_workflow_covers_python_editmode_linux_android(self) -> None:
        wf = self._find_ci_workflow()
        data = yaml.safe_load(wf.read_text(encoding="utf-8"))
        self.assertIsInstance(data, dict)
        jobs = data.get("jobs")
        self.assertIsInstance(jobs, dict)
        self.assertTrue(jobs, "ci.yml must define at least one job")

        step_texts: list[str] = []
        for job in jobs.values():
            if not isinstance(job, dict):
                continue
            steps = job.get("steps") or []
            if not isinstance(steps, list):
                continue
            for step in steps:
                if not isinstance(step, dict):
                    continue
                parts: list[str] = []
                run_val = step.get("run")
                if isinstance(run_val, str):
                    # Strip shell # comments so commented-out lines cannot satisfy CI step checks
                    parts.append(re.sub(r"(?m)(?:^|\s)#[^\n]*", "", run_val))
                uses_val = step.get("uses")
                if isinstance(uses_val, str):
                    parts.append(uses_val)
                with_val = step.get("with")
                if isinstance(with_val, dict):
                    parts.append(json.dumps(with_val, ensure_ascii=False))
                combined = "\n".join(parts).strip()
                if combined:
                    step_texts.append(combined)

        self.assertTrue(step_texts, "ci.yml jobs must contain executable steps")
        self.assertTrue(
            any(re.search(r"test_server\.py|unittest.*server", s) for s in step_texts),
            "ci.yml must have a real job step executing Python server tests",
        )
        self.assertTrue(
            any(re.search(r"EditMode", s, re.IGNORECASE) for s in step_texts),
            "ci.yml must have a real job step executing Unity EditMode tests",
        )
        self.assertTrue(
            any(re.search(r"(xvfb|PicoArena\.x86_64|StandaloneLinux64|build_linux\.sh|BuildLinux)", s, re.IGNORECASE) for s in step_texts),
            "ci.yml must have a real job step covering Linux build / Xvfb E2E",
        )
        self.assertTrue(
            any(re.search(r"(Android|StandaloneAndroid|BuildAndroid|build_android\.sh|\.apk)", s, re.IGNORECASE) for s in step_texts),
            "ci.yml must have a real job step covering Android APK build",
        )

    def test_f19_gitee_remotes_unmodified(self) -> None:
        res = subprocess.run(
            ["git", "-C", str(REPO_DIR), "remote", "-v"],
            capture_output=True,
            text=True,
            check=True,
            timeout=10,
        )
        lines = [ln.strip() for ln in res.stdout.splitlines() if ln.strip()]
        self.assertTrue(any("gitee.com/walker_zjl/working-directory.git" in ln for ln in lines))
        self.assertFalse(any("github.com" in ln for ln in lines), "Gitee repo remotes must NOT point to GitHub")

    def test_f19_no_credentials_or_private_push_scripts_in_repo(self) -> None:
        forbidden = (
            "ghp" + "_",
            "github_" + "pat_",
            "gitee" + ".env",
            "Unity_" + "lic.ulf",
        )
        scan_exts = {".cs", ".py", ".sh", ".yml", ".yaml", ".json", ".html", ".ps1", ".bat", ".env"}
        skip_dirs = {"Library", "Temp", "Obj", "Builds", "__pycache__", "hub", "xvfb", "compat-libs", ".git"}
        roots = [
            PICO_ARENA_DIR,
            SERVER_DIR,
            PROJECT_ROOT / "tools",
            PROJECT_ROOT / ".github",
            REPO_DIR / ".github",
            PROJECT_ROOT / "tests" / "e2e",
        ]
        files_to_scan: list[Path] = []
        for root in roots:
            if not root.exists():
                continue
            for dirpath, dirnames, filenames in os.walk(root):
                dirnames[:] = [d for d in dirnames if d not in skip_dirs]
                dp = Path(dirpath)
                for fn in filenames:
                    p = dp / fn
                    if p.suffix.lower() in scan_exts or p.name.endswith(".env"):
                        files_to_scan.append(p)
        for top in (PROJECT_ROOT, REPO_DIR):
            if top.is_dir():
                for p in top.iterdir():
                    if p.is_file() and (p.suffix.lower() in {".sh", ".py", ".ps1", ".bat", ".env"} or "push" in p.name.lower()):
                        files_to_scan.append(p)

        for p in files_to_scan:
            txt = p.read_text(encoding="utf-8", errors="replace")
            for pat in forbidden:
                self.assertNotIn(pat, txt, f"Sensitive pattern {pat!r} leaked in {p}")

    def test_f19_github_mirror_repo_and_actions_configured(self) -> None:
        res = subprocess.run(
            ["gh", "repo", "view", "zchens-xi/PicoArena", "--json", "name,url,isPrivate"],
            capture_output=True,
            text=True,
            timeout=15,
        )
        self.assertEqual(res.returncode, 0, f"GitHub mirror repo zchens-xi/PicoArena not found: {res.stderr}")
        sec = subprocess.run(
            ["gh", "secret", "list", "-R", "zchens-xi/PicoArena"],
            capture_output=True,
            text=True,
            timeout=15,
        )
        self.assertEqual(sec.returncode, 0, f"Failed listing GitHub secrets: {sec.stderr}")
        self.assertIn("UNITY_LICENSE", sec.stdout)


class TestF20BuildParityLinuxPreviewAndApkGate(unittest.TestCase):
    """F20 (Acceptance): Server mirror parity, Linux shared libs + Xvfb smoke, Android APK manifest."""

    def test_f20_server_and_unity_server_mirror_identical(self) -> None:
        for fname in ("arena_server.py", "dashboard.html", "test_server.py"):
            src = (SERVER_DIR / fname).read_bytes()
            dst = (PICO_ARENA_SERVER_MIRROR / fname).read_bytes()
            self.assertEqual(src, dst, f"server/{fname} differs from PicoArena/Server/{fname}")

    def test_f20_linux_binary_present_and_shared_libs_resolved(self) -> None:
        self.assertTrue(LINUX_PLAYER_BIN.is_file(), f"Missing {LINUX_PLAYER_BIN}")
        self.assertTrue(LINUX_UNITY_PLAYER_SO.is_file(), f"Missing {LINUX_UNITY_PLAYER_SO}")
        res = subprocess.run(
            ["ldd", str(LINUX_PLAYER_BIN), str(LINUX_UNITY_PLAYER_SO)],
            capture_output=True,
            text=True,
            check=True,
            timeout=10,
        )
        self.assertNotIn("not found", res.stdout)

    def test_f20_linux_arena_preview_xvfb_smoke(self) -> None:
        with XvfbDisplay(":83") as disp, tempfile.TemporaryDirectory(prefix="pico_preview_") as tmpdir:
            tmp = Path(tmpdir)
            png_path = tmp / "preview.png"
            frames_dir = tmp / "frames"
            frames_dir.mkdir(parents=True, exist_ok=True)
            log_path = tmp / "preview.log"
            with UnityPlayerProcess(
                ["-arena-preview", str(png_path), "-arena-frames", str(frames_dir)],
                display=disp,
                log_path=log_path,
            ) as player:
                rc = player.wait(timeout=45)
                log = player.assert_no_fatal_errors()
            self.assertEqual(rc, 0, f"PicoArena -arena-preview exited {rc}:\n{log[-1200:]}")
            self.assertTrue(png_path.is_file(), "Preview PNG was not generated")
            with Image.open(png_path) as img:
                rgb = img.convert("RGB")
                self.assertEqual(rgb.size, (1280, 720))
                stat = ImageStat.Stat(rgb)
                self.assertGreater(sum(stat.stddev), 5.0, "Preview PNG appears blank/solid")
            frames = sorted(frames_dir.glob("frame-*.jpg"))
            self.assertEqual(len(frames), 38, f"Expected 38 frames, got {len(frames)}")
            self.assertIn("[PicoArena] Verified", log)

    def test_f20_android_apk_present_with_il2cpp_and_spatial_data(self) -> None:
        self.assertTrue(ANDROID_APK_PATH.is_file(), f"Missing {ANDROID_APK_PATH}")
        self.assertGreater(ANDROID_APK_PATH.stat().st_size, 1024 * 1024)
        with zipfile.ZipFile(ANDROID_APK_PATH, "r") as zf:
            names = set(zf.namelist())
            self.assertIn("lib/arm64-v8a/libil2cpp.so", names)
            self.assertIn("AndroidManifest.xml", names)
            manifest = zf.read("AndroidManifest.xml")
            has_perm = (
                b"SPATIAL_DATA" in manifest
                or b"S\x00P\x00A\x00T\x00I\x00A\x00L\x00_\x00D\x00A\x00T\x00A" in manifest
            )
            self.assertTrue(has_perm, "AndroidManifest.xml missing com.picovr.permission.SPATIAL_DATA")

    def test_f20_unity_editmode_and_e2e_gate_ready(self) -> None:
        # Gate check: server unit tests pass & EditMode prerequisites exist
        srv_res = subprocess.run(
            ["python3", "-m", "unittest", "discover", "-s", str(SERVER_DIR), "-p", "test_*.py"],
            cwd=str(PROJECT_ROOT),
            capture_output=True,
            text=True,
            timeout=60,
        )
        self.assertEqual(srv_res.returncode, 0, f"server/test_server.py failed:\n{srv_res.stdout}\n{srv_res.stderr}")
        self.assertTrue(PICO_ARENA_TESTS_EDITMODE_DIR.is_dir(), "EditMode tests directory must exist for final gate")


if __name__ == "__main__":
    unittest.main()
