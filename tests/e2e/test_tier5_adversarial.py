"""Tier 5 — White-Box Adversarial Regression Tests (Server, Runtime, Dashboard, Test-Hardening)."""

from __future__ import annotations

import re
import socket
import time
import unittest

from tests.e2e.helpers import (
    DASHBOARD_HTML,
    MSG_ROOM_STATE,
    ManagedArenaServer,
    UdpWireClient,
    extract_cs_method_body,
    http_json,
    read_script,
    strip_cs_comments,
)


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


class TestTier5ServerAdversarial(unittest.TestCase):
    """Live server adversarial probes (S1, S3, S4, S5)."""

    def test_t5_s1_join_room_code_normalization_consistency(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as c1, \
                 UdpWireClient("127.0.0.1", srv.udp_port) as c2, \
                 UdpWireClient("127.0.0.1", srv.udp_port) as c3:
                c1.join_room("s1p1", "P1", code="ROOM-12345")
                c1.recv_json_opcode(MSG_ROOM_STATE)

                c2.join_room("s1p2", "P2", code="ROOM-12345")
                try:
                    st2 = c2.recv_json_opcode(MSG_ROOM_STATE)
                except TimeoutError as exc:
                    self.fail(f"c2 failed to receive ROOM_STATE after joining ROOM-12345: {exc}")
                self.assertEqual(st2["code"], "ROOM1234")
                self.assertIn("s1p2", [p["id"] for p in st2["players"]])

                c3.join_room("s1p3", "P3", code="4829")
                c3.recv_json_opcode(MSG_ROOM_STATE)
                c3.join_room("s1p3", "P3", code="ROOM-12345")
                try:
                    st3 = c3.recv_json_opcode(MSG_ROOM_STATE)
                except TimeoutError as exc:
                    self.fail(f"c3 failed to receive ROOM_STATE after joining ROOM-12345: {exc}")
                self.assertEqual(st3["code"], "ROOM1234")
                self.assertIn("s1p3", [p["id"] for p in st3["players"]])

    def test_t5_s3_same_team_friendly_fire_blocked(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as b1, \
                 UdpWireClient("127.0.0.1", srv.udp_port) as b2:
                b1.join_room("ff01", "Blue1", code="4829", team=0)
                b1.recv_json_opcode(MSG_ROOM_STATE)
                b2.join_room("ff02", "Blue2", code="4829", team=0)
                st = b2.recv_json_opcode(MSG_ROOM_STATE)
                b1_slot = next(p["slot"] for p in st["players"] if p["id"] == "ff01")

                st_start, _, _ = http_json(f"{srv.base_url}/api/rooms/4829/start", method="POST", payload={"countdown": 0})
                self.assertEqual(st_start, 200)
                b2.send_hit(attacker_slot=b1_slot, victim_id="ff02", damage=4, seq=1)
                time.sleep(0.15)

                _, _, snap = http_json(f"{srv.base_url}/api/state?code=4829")
                players = {p["id"]: p for p in snap["players"]}
                self.assertTrue(players["ff02"]["alive"])
                self.assertEqual(players["ff01"]["ko"], 0)
                self.assertEqual(snap["blueScore"], 0)

    def test_t5_s4_pose_seq_resets_across_rejoin(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            with UdpWireClient("127.0.0.1", srv.udp_port) as c1:
                c1.join_room("rej01", "Rejoin1", code="4829", team=0)
                c1.recv_json_opcode(MSG_ROOM_STATE)
                c1.send_pose(0, "rej01", seq=500, head_pos=(1.0, 1.6, 0.0))
                time.sleep(0.08)

                c1.rebind_port()
                c1.join_room("rej01", "Rejoin1", code="4829", team=0)
                c1.recv_json_opcode(MSG_ROOM_STATE)
                c1.send_pose(0, "rej01", seq=1, head_pos=(2.22, 1.6, 0.0))
                time.sleep(0.08)

                _, _, snap = http_json(f"{srv.base_url}/api/state?code=4829")
                p = next(x for x in snap["players"] if x["id"] == "rej01")
                self.assertAlmostEqual(p["headPos"][0], 2.22, places=2)

    def test_t5_s5_chunked_request_does_not_corrupt_keepalive(self) -> None:
        with ManagedArenaServer(default_room="4829") as srv:
            payload = b'{"code":"CHK001"}'
            req1 = (
                b"POST /api/rooms HTTP/1.1\r\n"
                b"Host: 127.0.0.1\r\n"
                b"Content-Type: application/json\r\n"
                b"Transfer-Encoding: chunked\r\n"
                b"\r\n"
                + f"{len(payload):x}\r\n".encode("ascii")
                + payload
                + b"\r\n0\r\n\r\n"
            )
            with socket.create_connection(("127.0.0.1", srv.http_port), timeout=2.0) as sock:
                sock.sendall(req1)
                resp1 = _recv_http_response(sock)
                status_line = resp1.splitlines()[0]
                if " 201 " in status_line:
                    self.assertIn("CHK001", resp1)
                    sock.sendall(b"GET /api/info HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n")
                    resp2 = _recv_http_response(sock)
                    self.assertRegex(resp2.splitlines()[0], r"^HTTP/1\.[01]\s+200\b")
                else:
                    self.assertRegex(status_line, r"^HTTP/1\.[01]\s+(400|411|501)\b")


class TestTier5RuntimeAndDashboardAdversarial(unittest.TestCase):
    """White-box adversarial invariants for Unity C#, dashboard.html, and tightened Tier 1/3 checks."""

    def test_t5_c5_trigger_ultimate_guards_dead_state(self) -> None:
        juice = strip_cs_comments(read_script("ArenaPractice.HadoJuice.cs"))
        body = extract_cs_method_body(juice, r"void\s+TriggerUltimate\s*\(")
        self.assertIn("IsOnlineDead", body, "TriggerUltimate must not drain 100% ultMeter while IsOnlineDead")

    def test_t5_c6_uncharged_pulse_intercepting_enemy_orb_does_not_pierce(self) -> None:
        main = strip_cs_comments(read_script("ArenaPractice.cs"))
        body = extract_cs_method_body(main, r"void\s+AdvancePulses\s*\(")
        self.assertRegex(
            body,
            r"if\s*\(\s*!intercepted\s*\|\|\s*pulse\.Charged\s*\)",
            "AdvancePulses should block uncharged intercepted pulses from also hitting targets behind the orb",
        )

    def test_t5_c7_director_monitor_guards_zero_screen_width_and_includes_preroom_fpv(self) -> None:
        mon = strip_cs_comments(read_script("ArenaDirectorMonitor.cs"))
        mouse_body = extract_cs_method_body(mon, r"bool\s+IsMouseOverPanel\s*\(")
        self.assertRegex(mouse_body, r"Screen\.width\s*<=?\s*0|Mathf\.Max\s*\(\s*1")

        mon_ongui = extract_cs_method_body(mon, r"void\s+OnGUI\s*\(")
        self.assertRegex(mon_ongui, r"Screen\.width\s*<=?\s*0")
        self.assertRegex(mon_ongui, r"Screen\.height\s*<=?\s*0")

        desk = strip_cs_comments(read_script("ArenaPractice.Desktop.cs"))
        desk_ongui = extract_cs_method_body(desk, r"void\s+OnGUI\s*\(")
        self.assertRegex(desk_ongui, r"Screen\.width\s*<=?\s*0")
        self.assertRegex(desk_ongui, r"Screen\.height\s*<=?\s*0")

        poll_body = extract_cs_method_body(mon, r"void\s+PollVisibleFpvFrames\s*\(")
        self.assertIn("devices", poll_body, "MultiWall FPV polling should include pre-room devices with hasFpv")

    def test_t5_d1_dashboard_polling_has_inflight_guard_and_sse_recovery(self) -> None:
        html = DASHBOARD_HTML.read_text(encoding="utf-8")
        m = re.search(r"function startPollingFallback\s*\([^)]*\)\s*\{.*?\n  \}", html, re.DOTALL)
        self.assertIsNotNone(m)
        body = m.group(0)
        self.assertRegex(body, r"(inFlight|pollInFlight|isPolling|setTimeout)")
        self.assertRegex(html, r"clearInterval\(pollTimer\).*connectStream|startPollingFallback[\s\S]*EventSource")

    def test_t5_hardened_tier1_and_tier3_structural_assertions(self) -> None:
        mp = strip_cs_comments(read_script("ArenaPractice.Multiplayer.cs"))
        init_body = extract_cs_method_body(mp, r"void\s+InitLanIfRequested\s*\(")
        self.assertRegex(init_body, r'"-monitor"', "Exact -monitor CLI flag must exist (not just -monitor-screenshot)")

        stage = strip_cs_comments(read_script("PracticeStage.cs"))
        set_score_body = extract_cs_method_body(stage, r"void\s+SetScore\s*\(")
        self.assertIn("SpawnShieldShatterBurst", set_score_body)
