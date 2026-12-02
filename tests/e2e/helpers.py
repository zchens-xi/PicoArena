"""Shared opaque-box E2E harness for PicoArena (Tiers 1-4)."""

from __future__ import annotations

import collections
import http.client
import io
import json
import os
import re
import shutil
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path
from typing import Any, Deque, Dict, List, Optional, Tuple

from PIL import Image

PROJECT_ROOT = Path(__file__).resolve().parents[2]
SERVER_DIR = PROJECT_ROOT / "server"
ARENA_SERVER_PY = SERVER_DIR / "arena_server.py"
DASHBOARD_HTML = SERVER_DIR / "dashboard.html"
SERVER_TEST_PY = SERVER_DIR / "test_server.py"

PICO_ARENA_DIR = PROJECT_ROOT / "PicoArena"
PICO_ARENA_SCRIPTS_DIR = PICO_ARENA_DIR / "Assets" / "Scripts"
PICO_ARENA_EDITOR_DIR = PICO_ARENA_DIR / "Assets" / "Editor"
PICO_ARENA_SHADERS_DIR = PICO_ARENA_DIR / "Assets" / "Shaders"
PICO_ARENA_TESTS_EDITMODE_DIR = PICO_ARENA_DIR / "Assets" / "Tests" / "EditMode"
PICO_ARENA_RESOURCES_DIR = PICO_ARENA_DIR / "Assets" / "Resources"
PICO_ARENA_MANIFEST = PICO_ARENA_DIR / "Packages" / "manifest.json"
PICO_ARENA_SERVER_MIRROR = PICO_ARENA_DIR / "Server"

PICO_ARENA_LINUX_DIR = PROJECT_ROOT / "PicoArenaLinux"
PICO_ARENA_PROJ_DIR = PROJECT_ROOT / "PicoArenaProj"
LINUX_PLAYER_BIN = PICO_ARENA_LINUX_DIR / "Builds" / "Linux" / "PicoArena.x86_64"
LINUX_UNITY_PLAYER_SO = PICO_ARENA_LINUX_DIR / "Builds" / "Linux" / "UnityPlayer.so"
ANDROID_APK_PATH = PICO_ARENA_PROJ_DIR / "Builds" / "PicoArena-MR.apk"

TOOLS_DIR = PROJECT_ROOT / "tools"
UNITY_SH = TOOLS_DIR / "unity.sh"
XVFB_SH = TOOLS_DIR / "xvfb.sh"
SYNC_PROJECTS_SH = TOOLS_DIR / "sync_projects.sh"

REPO_DIR = PROJECT_ROOT / "repo"
CI_WORKFLOW_PATH = PROJECT_ROOT / ".github" / "workflows" / "ci.yml"
REPO_CI_WORKFLOW_PATH = REPO_DIR / ".github" / "workflows" / "ci.yml"

# Wire Protocol V2+ Constants (Little-Endian)
MSG_POSE = 0x01
MSG_FIRE = 0x02
MSG_HIT = 0x03

MSG_JOIN_ROOM = 0x10
MSG_LEAVE_ROOM = 0x11
MSG_SWITCH_TEAM = 0x12
MSG_LIST_ROOMS = 0x13
MSG_CLIENT_ANNOUNCE = 0x14

MSG_ROOM_STATE = 0x20
MSG_ROOM_LIST = 0x21

POSE_STRUCT = struct.Struct("<BB8si3f4fB3f4fBi")  # 76 B
FIRE_STRUCT = struct.Struct("<BB8si3f3fBB")       # 40 B
HIT_STRUCT = struct.Struct("<BB8sii")             # 18 B


def find_free_tcp_port(host: str = "127.0.0.1") -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
        s.bind((host, 0))
        return int(s.getsockname()[1])


def find_free_udp_port(host: str = "127.0.0.1") -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.bind((host, 0))
        return int(s.getsockname()[1])


def encode_cid(cid: str) -> bytes:
    return cid.encode("ascii", errors="ignore")[:8].ljust(8, b" ")


def decode_cid(raw: bytes) -> str:
    return raw.decode("ascii", errors="replace").strip()


def http_request(
    url: str,
    method: str = "GET",
    body: Optional[bytes] = None,
    headers: Optional[Dict[str, str]] = None,
    timeout: float = 5.0,
) -> Tuple[int, Dict[str, str], bytes]:
    req_headers = dict(headers or {})
    req = urllib.request.Request(url, data=body, headers=req_headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            hdrs = {k.lower(): v for k, v in resp.headers.items()}
            return int(resp.status), hdrs, resp.read()
    except urllib.error.HTTPError as err:
        hdrs = {k.lower(): v for k, v in err.headers.items()} if err.headers else {}
        return int(err.code), hdrs, err.read()


def http_json(
    url: str,
    method: str = "GET",
    payload: Optional[Any] = None,
    raw_body: Optional[bytes] = None,
    headers: Optional[Dict[str, str]] = None,
    timeout: float = 5.0,
) -> Tuple[int, Dict[str, str], Any]:
    req_headers = dict(headers or {})
    data = raw_body
    if payload is not None:
        data = json.dumps(payload).encode("utf-8")
        req_headers.setdefault("Content-Type", "application/json")
    status, hdrs, raw = http_request(url, method=method, body=data, headers=req_headers, timeout=timeout)
    text = raw.decode("utf-8", errors="replace")
    try:
        parsed = json.loads(text) if text else None
    except json.JSONDecodeError:
        parsed = text
    return status, hdrs, parsed


def read_sse_events(
    url: str,
    max_events: int = 3,
    timeout: float = 4.0,
) -> List[Dict[str, Any]]:
    parsed_url = urllib.parse.urlparse(url)
    path = parsed_url.path or "/"
    if parsed_url.query:
        path = f"{path}?{parsed_url.query}"
    conn = http.client.HTTPConnection(parsed_url.hostname, parsed_url.port, timeout=timeout)
    events: List[Dict[str, Any]] = []
    try:
        conn.request("GET", path, headers={"Accept": "text/event-stream"})
        resp = conn.getresponse()
        if resp.status != 200:
            raise AssertionError(f"SSE {url} returned HTTP {resp.status}")
        ct = (resp.getheader("Content-Type") or "").lower()
        if "text/event-stream" not in ct:
            raise AssertionError(f"SSE unexpected Content-Type: {ct}")
        deadline = time.monotonic() + timeout
        buf = b""
        while len(events) < max_events and time.monotonic() < deadline:
            line = resp.fp.readline()
            if not line:
                break
            buf += line
            if line in (b"\n", b"\r\n"):
                text = buf.decode("utf-8", errors="replace")
                buf = b""
                for raw_line in text.splitlines():
                    if raw_line.startswith("data:"):
                        data_str = raw_line[5:].strip()
                        if data_str:
                            events.append(json.loads(data_str))
                            if len(events) >= max_events:
                                break
        return events
    finally:
        conn.close()


def read_mjpg_frames(
    url: str,
    max_frames: int = 2,
    timeout: float = 5.0,
) -> Tuple[int, str, List[bytes]]:
    parsed_url = urllib.parse.urlparse(url)
    path = parsed_url.path or "/"
    if parsed_url.query:
        path = f"{path}?{parsed_url.query}"
    conn = http.client.HTTPConnection(parsed_url.hostname, parsed_url.port, timeout=timeout)
    frames: List[bytes] = []
    try:
        conn.request("GET", path)
        resp = conn.getresponse()
        status = int(resp.status)
        ct = resp.getheader("Content-Type") or ""
        if status != 200:
            return status, ct, frames
        deadline = time.monotonic() + timeout
        while len(frames) < max_frames and time.monotonic() < deadline:
            line = resp.fp.readline()
            if not line:
                break
            s = line.decode("ascii", errors="ignore").strip()
            if s.startswith("--"):
                content_len: Optional[int] = None
                while time.monotonic() < deadline:
                    hdr_line = resp.fp.readline()
                    if not hdr_line or hdr_line in (b"\n", b"\r\n"):
                        break
                    hdr_str = hdr_line.decode("ascii", errors="ignore").strip()
                    if hdr_str.lower().startswith("content-length:"):
                        content_len = int(hdr_str.split(":", 1)[1].strip())
                if content_len is not None and content_len > 0:
                    payload = resp.fp.read(content_len)
                    if len(payload) == content_len:
                        frames.append(payload)
        return status, ct, frames
    finally:
        conn.close()


def make_valid_jpeg_bytes(
    width: int = 160,
    height: int = 90,
    color: Tuple[int, int, int] = (20, 140, 220),
    exact_size: Optional[int] = None,
) -> bytes:
    img = Image.new("RGB", (width, height), color=color)
    buf = io.BytesIO()
    img.save(buf, format="JPEG", quality=80)
    data = buf.getvalue()
    if exact_size is None:
        return data
    if exact_size < len(data):
        raise ValueError(f"Base JPEG ({len(data)} B) exceeds requested exact_size={exact_size}")
    remaining = exact_size - len(data)
    if remaining == 0:
        return data
    # Insert valid JPEG COM (0xFF 0xFE) segments right after SOI (0xFF 0xD8)
    assert data[:2] == b"\xff\xd8"
    segments: List[bytes] = []
    while remaining > 0:
        if remaining < 4:
            # Adjust slightly by changing quality or padding previous segment?
            raise ValueError("Cannot pad <4 bytes cleanly after loop; choose smaller image")
        chunk = min(remaining - 4, 65000)
        if 0 < remaining - (chunk + 4) < 4:
            chunk -= 4
        seg_len = chunk + 2
        segments.append(b"\xff\xfe" + struct.pack(">H", seg_len) + (b"P" * chunk))
        remaining -= (chunk + 4)
    out = b"\xff\xd8" + b"".join(segments) + data[2:]
    assert len(out) == exact_size
    return out


def parse_discovery_beacon(payload: bytes) -> Dict[str, Any]:
    text = payload.decode("utf-8", errors="replace").strip()
    parts = text.split("|")
    if len(parts) < 4 or parts[0] != "PICO_SRV_V2":
        raise ValueError(f"Invalid discovery beacon: {text!r}")
    rooms = []
    if parts[3]:
        for entry in parts[3].split(";"):
            cols = entry.split(":")
            if len(cols) >= 6:
                rooms.append(
                    {
                        "code": cols[0],
                        "count": int(cols[1]),
                        "max": int(cols[2]),
                        "maxPetals": int(cols[3]),
                        "duration": int(cols[4]),
                        "state": cols[5],
                    }
                )
    return {
        "prefix": parts[0],
        "udp_port": int(parts[1]),
        "http_port": int(parts[2]),
        "rooms_raw": parts[3],
        "rooms": rooms,
        "raw": text,
    }


def listen_for_beacon(port: int, timeout: float = 2.5, expected_http_port: Optional[int] = None) -> Dict[str, Any]:
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    try:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        if hasattr(socket, "SO_REUSEPORT"):
            try:
                sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEPORT, 1)
            except OSError:
                pass
        sock.bind(("0.0.0.0", port))
        sock.settimeout(0.25)
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            try:
                data, addr = sock.recvfrom(4096)
            except socket.timeout:
                continue
            if data.startswith(b"PICO_SRV_V2|"):
                parsed = parse_discovery_beacon(data)
                if expected_http_port is None or parsed["http_port"] == expected_http_port:
                    parsed["from_addr"] = addr
                    return parsed
        raise TimeoutError(f"No matching PICO_SRV_V2 beacon on UDP :{port} within {timeout}s")
    finally:
        sock.close()


class ManagedArenaServer:
    """Starts server/arena_server.py in an isolated subprocess and cleans up reliably."""

    def __init__(
        self,
        host: str = "127.0.0.1",
        http_port: Optional[int] = None,
        udp_port: Optional[int] = None,
        discovery_port: Optional[int] = None,
        default_room: Optional[str] = "4829",
        quiet: bool = False,
        extra_args: Optional[List[str]] = None,
        startup_timeout: float = 6.0,
    ) -> None:
        self.host = host
        self.http_port = find_free_tcp_port(host) if http_port is None else http_port
        self.udp_port = find_free_udp_port(host) if udp_port is None else udp_port
        self.discovery_port = find_free_udp_port(host) if discovery_port is None else discovery_port
        self.default_room = default_room
        self.quiet = quiet
        self.extra_args = list(extra_args or [])
        self.startup_timeout = startup_timeout
        self.proc: Optional[subprocess.Popen[str]] = None
        self.logs: Deque[str] = collections.deque(maxlen=400)
        self._reader_thread: Optional[threading.Thread] = None

    @property
    def base_url(self) -> str:
        return f"http://{self.host}:{self.http_port}"

    def _read_output(self) -> None:
        assert self.proc is not None and self.proc.stdout is not None
        for line in self.proc.stdout:
            s = line.rstrip("\r\n")
            self.logs.append(s)
            m_http = re.search(r"http://[^:]+:(\d+)", s)
            if m_http:
                self.http_port = int(m_http.group(1))
            m_udp = re.search(r"UDP Game\s*:\s*[^:]+:(\d+)", s)
            if m_udp:
                self.udp_port = int(m_udp.group(1))

    def __enter__(self) -> "ManagedArenaServer":
        cmd = [
            sys.executable,
            "-u",
            str(ARENA_SERVER_PY),
            "--host",
            self.host,
            "--http-port",
            str(self.http_port),
            "--udp-port",
            str(self.udp_port),
            "--discovery-port",
            str(self.discovery_port),
        ]
        if self.default_room is None:
            cmd.append("--no-default-room")
        else:
            cmd.extend(["--default-room", self.default_room])
        if self.quiet:
            cmd.append("--quiet")
        cmd.extend(self.extra_args)

        self.proc = subprocess.Popen(
            cmd,
            cwd=str(PROJECT_ROOT),
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            bufsize=1,
        )
        self._reader_thread = threading.Thread(target=self._read_output, daemon=True)
        self._reader_thread.start()

        deadline = time.monotonic() + self.startup_timeout
        last_err: Optional[Exception] = None
        while time.monotonic() < deadline:
            if self.proc.poll() is not None:
                joined = "\n".join(self.logs)
                raise RuntimeError(
                    f"arena_server.py exited prematurely with code {self.proc.returncode}:\n{joined}"
                )
            if self.http_port > 0:
                try:
                    status, _, data = http_json(f"{self.base_url}/api/info", timeout=0.5)
                    if status == 200 and isinstance(data, dict):
                        self.http_port = int(data["httpPort"])
                        self.udp_port = int(data["udpPort"])
                        self.discovery_port = int(data["discoveryPort"])
                        return self
                except Exception as exc:
                    last_err = exc
            time.sleep(0.05)

        joined = "\n".join(self.logs)
        self.__exit__(None, None, None)
        raise TimeoutError(f"ManagedArenaServer did not become ready ({last_err}). Logs:\n{joined}")

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        if self.proc is not None:
            if self.proc.poll() is None:
                self.proc.terminate()
                try:
                    self.proc.wait(timeout=3.0)
                except subprocess.TimeoutExpired:
                    self.proc.kill()
                    self.proc.wait(timeout=2.0)
            if self.proc.stdout is not None:
                try:
                    self.proc.stdout.close()
                except Exception:
                    pass
        if self._reader_thread is not None:
            self._reader_thread.join(timeout=1.0)


class UdpWireClient:
    """Real UDP V2+ wire protocol client."""

    def __init__(self, host: str = "127.0.0.1", udp_port: int = 47910) -> None:
        self.target = (host, udp_port)
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind(("127.0.0.1", 0))
        self.sock.settimeout(0.5)
        self.seq = 1

    def __enter__(self) -> "UdpWireClient":
        return self

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        try:
            self.sock.close()
        except Exception:
            pass

    @property
    def local_port(self) -> int:
        return int(self.sock.getsockname()[1])

    def rebind_port(self) -> int:
        old_port = self.local_port
        self.sock.close()
        for _ in range(10):
            s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            s.bind(("127.0.0.1", 0))
            s.settimeout(0.5)
            self.sock = s
            if self.local_port != old_port:
                return self.local_port
            s.close()
        return self.local_port

    def next_seq(self) -> int:
        val = self.seq
        self.seq += 1
        return val

    def send_raw(self, data: bytes) -> None:
        self.sock.sendto(data, self.target)

    def send_json_packet(self, opcode: int, payload: Dict[str, Any]) -> None:
        raw = bytes([opcode]) + json.dumps(payload, separators=(",", ":")).encode("utf-8")
        self.send_raw(raw)

    def join_room(
        self,
        cid: str,
        name: str,
        code: Optional[str] = None,
        device: str = "PICO",
        team: Optional[int] = None,
    ) -> None:
        msg: Dict[str, Any] = {"id": cid, "name": name, "device": device}
        if code is not None:
            msg["code"] = code
        if team is not None:
            msg["team"] = team
        self.send_json_packet(MSG_JOIN_ROOM, msg)

    def leave_room(self, cid: str) -> None:
        self.send_json_packet(MSG_LEAVE_ROOM, {"id": cid})

    def switch_team(self, cid: str, team: Optional[int] = None) -> None:
        msg: Dict[str, Any] = {"id": cid}
        if team is not None:
            msg["team"] = team
        self.send_json_packet(MSG_SWITCH_TEAM, msg)

    def list_rooms(self, cid: str) -> None:
        self.send_json_packet(MSG_LIST_ROOMS, {"id": cid})

    def send_announce(
        self,
        cid: str,
        name: str = "PICO-Node",
        device: str = "PICO 4 Ultra",
        app_state: str = "ModeSelect",
        room_code: str = "",
        petals: int = 4,
        max_petals: int = 4,
        shield_hp: int = 3,
        max_shield_hp: int = 3,
        anchor_located: bool = False,
        fps: float = 90.0,
        mode: str = "Practice",
        role: str = "player",
    ) -> None:
        self.send_json_packet(
            MSG_CLIENT_ANNOUNCE,
            {
                "id": cid,
                "name": name,
                "device": device,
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
            },
        )

    @staticmethod
    def pack_pose(
        slot: int,
        cid: str,
        seq: int,
        head_pos: Tuple[float, float, float] = (0.0, 1.6, -1.0),
        head_rot: Tuple[float, float, float, float] = (0.0, 0.0, 0.0, 1.0),
        shield_active: int = 0,
        shield_pos: Tuple[float, float, float] = (0.0, 1.2, -0.7),
        shield_rot: Tuple[float, float, float, float] = (0.0, 0.0, 0.0, 1.0),
        petals: int = 4,
        ko: int = 0,
    ) -> bytes:
        return POSE_STRUCT.pack(
            MSG_POSE,
            slot,
            encode_cid(cid),
            seq,
            *head_pos,
            *head_rot,
            shield_active,
            *shield_pos,
            *shield_rot,
            petals,
            ko,
        )

    @staticmethod
    def unpack_pose(data: bytes) -> Dict[str, Any]:
        vals = POSE_STRUCT.unpack(data)
        return {
            "type": vals[0],
            "slot": vals[1],
            "id": decode_cid(vals[2]),
            "seq": vals[3],
            "headPos": vals[4:7],
            "headRot": vals[7:11],
            "shieldActive": vals[11],
            "shieldPos": vals[12:15],
            "shieldRot": vals[15:19],
            "petals": vals[19],
            "ko": vals[20],
        }

    @staticmethod
    def pack_fire(
        slot: int,
        cid: str,
        seq: int,
        origin: Tuple[float, float, float] = (0.0, 1.3, -0.8),
        direction: Tuple[float, float, float] = (0.0, 0.0, 1.0),
        charged: int = 0,
        team: int = 0,
    ) -> bytes:
        return FIRE_STRUCT.pack(
            MSG_FIRE,
            slot,
            encode_cid(cid),
            seq,
            *origin,
            *direction,
            charged,
            team,
        )

    @staticmethod
    def unpack_fire(data: bytes) -> Dict[str, Any]:
        vals = FIRE_STRUCT.unpack(data)
        return {
            "type": vals[0],
            "slot": vals[1],
            "id": decode_cid(vals[2]),
            "seq": vals[3],
            "origin": vals[4:7],
            "dir": vals[7:10],
            "charged": vals[10],
            "team": vals[11],
        }

    @staticmethod
    def pack_hit(attacker_slot: int, victim_id: str, seq: int, damage: int = 1) -> bytes:
        return HIT_STRUCT.pack(MSG_HIT, attacker_slot, encode_cid(victim_id), seq, damage)

    @staticmethod
    def unpack_hit(data: bytes) -> Dict[str, Any]:
        vals = HIT_STRUCT.unpack(data)
        return {
            "type": vals[0],
            "attackerSlot": vals[1],
            "victimId": decode_cid(vals[2]),
            "seq": vals[3],
            "damage": vals[4],
        }

    def send_pose(self, slot: int, cid: str, **kwargs: Any) -> int:
        seq = kwargs.pop("seq", self.next_seq())
        self.send_raw(self.pack_pose(slot, cid, seq, **kwargs))
        return seq

    def send_fire(self, slot: int, cid: str, **kwargs: Any) -> int:
        seq = kwargs.pop("seq", self.next_seq())
        self.send_raw(self.pack_fire(slot, cid, seq, **kwargs))
        return seq

    def send_hit(self, attacker_slot: int, victim_id: str, damage: int = 1, seq: Optional[int] = None) -> int:
        s = self.next_seq() if seq is None else seq
        self.send_raw(self.pack_hit(attacker_slot, victim_id, s, damage))
        return s

    def recv_packets(self, timeout: float = 0.6, max_packets: int = 32) -> List[bytes]:
        out: List[bytes] = []
        deadline = time.monotonic() + timeout
        old_to = self.sock.gettimeout()
        try:
            while len(out) < max_packets:
                rem = deadline - time.monotonic()
                if rem <= 0:
                    break
                self.sock.settimeout(min(0.15, rem))
                try:
                    data, _ = self.sock.recvfrom(65535)
                    out.append(data)
                except socket.timeout:
                    if out:
                        break
        finally:
            self.sock.settimeout(old_to)
        return out

    def recv_json_opcode(self, expected_opcode: int, timeout: float = 1.5) -> Dict[str, Any]:
        deadline = time.monotonic() + timeout
        while time.monotonic() < deadline:
            for pkt in self.recv_packets(timeout=min(0.4, max(0.05, deadline - time.monotonic()))):
                if pkt and pkt[0] == expected_opcode:
                    return json.loads(pkt[1:].decode("utf-8"))
        raise TimeoutError(f"Timed out waiting for UDP opcode 0x{expected_opcode:02x}")


class XvfbDisplay:
    """Ensures private Xvfb (:83) is active without ever touching primary :0."""

    def __init__(self, display: str = ":83") -> None:
        if display in (":0", "0"):
            raise ValueError("Refusing to run on primary desktop display :0")
        self.display = display if display.startswith(":") else f":{display}"

    @staticmethod
    def _display_num(disp: str) -> Optional[str]:
        if ":" in disp:
            tail = disp.rsplit(":", 1)[1].split(".", 1)[0]
            if tail.isdigit():
                return tail
        return None

    @classmethod
    def _probe_display(cls, disp: str) -> bool:
        xdpy = shutil.which("xdpyinfo")
        if xdpy:
            try:
                r = subprocess.run(
                    [xdpy, "-display", disp],
                    capture_output=True,
                    text=True,
                    timeout=5,
                )
                return r.returncode == 0
            except (subprocess.SubprocessError, OSError):
                return False
        xset = shutil.which("xset")
        if xset:
            try:
                r = subprocess.run(
                    [xset, "-display", disp, "q"],
                    capture_output=True,
                    text=True,
                    timeout=5,
                )
                return r.returncode == 0
            except (subprocess.SubprocessError, OSError):
                return False
        num = cls._display_num(disp)
        if num is None:
            return False
        sock_path = Path(f"/tmp/.X11-unix/X{num}")
        if sock_path.exists():
            with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as s:
                s.settimeout(2.0)
                try:
                    s.connect(str(sock_path))
                    return True
                except OSError:
                    return False
        port = 6000 + int(num)
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as s:
            s.settimeout(2.0)
            try:
                s.connect(("127.0.0.1", port))
                return True
            except OSError:
                return False

    def _start_xvfb(self) -> str:
        res = subprocess.run(
            ["bash", str(XVFB_SH), "start", self.display],
            cwd=str(PROJECT_ROOT),
            capture_output=True,
            text=True,
            timeout=15,
            check=True,
        )
        return res.stdout.strip().splitlines()[-1].strip() if res.stdout.strip() else self.display

    def __enter__(self) -> str:
        disp = self._start_xvfb()
        if not self._probe_display(disp):
            subprocess.run(
                ["bash", str(XVFB_SH), "stop", self.display],
                cwd=str(PROJECT_ROOT),
                capture_output=True,
                text=True,
                timeout=10,
                check=False,
            )
            time.sleep(0.2)
            num = self._display_num(self.display)
            if num and num != "0":
                sock_path = Path(f"/tmp/.X11-unix/X{num}")
                if sock_path.exists():
                    can_connect = False
                    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as s:
                        s.settimeout(1.0)
                        try:
                            s.connect(str(sock_path))
                            can_connect = True
                        except OSError:
                            can_connect = False
                    if not can_connect:
                        try:
                            sock_path.unlink()
                        except OSError:
                            pass
            disp = self._start_xvfb()
            ready = False
            for _ in range(10):
                if self._probe_display(disp):
                    ready = True
                    break
                time.sleep(0.2)
            if not ready:
                raise RuntimeError(f"Xvfb display {disp} failed readiness probe after restart")
        self.display = disp
        return self.display

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        # Leave :83 running safely so back-to-back Xvfb tests avoid restart churn.
        return None


class UnityPlayerProcess:
    """Runs PicoArena.x86_64 isolated inside Xvfb (:83) with log capture & cleanup."""

    def __init__(
        self,
        args: List[str],
        display: str = ":83",
        log_path: Optional[Path] = None,
        screen_width: int = 1280,
        screen_height: int = 720,
    ) -> None:
        if not LINUX_PLAYER_BIN.is_file():
            raise FileNotFoundError(f"Missing Linux player binary: {LINUX_PLAYER_BIN}")
        self.args = list(args)
        self.display = display
        self.screen_width = screen_width
        self.screen_height = screen_height
        self._tmpdir: Optional[tempfile.TemporaryDirectory[str]] = None
        if log_path is None:
            self._tmpdir = tempfile.TemporaryDirectory(prefix="picoarena_e2e_log_")
            self.log_path = Path(self._tmpdir.name) / "player.log"
        else:
            self.log_path = Path(log_path)
        self.proc: Optional[subprocess.Popen[str]] = None

    def __enter__(self) -> "UnityPlayerProcess":
        env = dict(os.environ)
        env["DISPLAY"] = self.display
        env.pop("WAYLAND_DISPLAY", None)
        cmd = [
            str(LINUX_PLAYER_BIN),
            "-screen-width",
            str(self.screen_width),
            "-screen-height",
            str(self.screen_height),
            "-logFile",
            str(self.log_path),
            *self.args,
        ]
        self.proc = subprocess.Popen(
            cmd,
            cwd=str(LINUX_PLAYER_BIN.parent),
            env=env,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            start_new_session=True,
        )
        return self

    def wait(self, timeout: float = 45.0) -> int:
        assert self.proc is not None
        return int(self.proc.wait(timeout=timeout))

    def read_log(self) -> str:
        if self.log_path.is_file():
            return self.log_path.read_text(encoding="utf-8", errors="replace")
        return ""

    def terminate(self) -> None:
        if self.proc is not None and self.proc.poll() is None:
            try:
                os.killpg(os.getpgid(self.proc.pid), signal.SIGTERM)
            except ProcessLookupError:
                pass
            try:
                self.proc.wait(timeout=3.0)
            except subprocess.TimeoutExpired:
                try:
                    os.killpg(os.getpgid(self.proc.pid), signal.SIGKILL)
                except ProcessLookupError:
                    pass
                self.proc.wait(timeout=2.0)

    def assert_no_fatal_errors(self) -> str:
        log = self.read_log()
        for bad in ("NullReferenceException", "Unhandled Exception", "Segmentation fault", "Assertion failed on expression"):
            if bad in log:
                raise AssertionError(f"Fatal Unity player error {bad!r} in {self.log_path}:\n{log[-1500:]}")
        return log

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        self.terminate()
        if self._tmpdir is not None:
            self._tmpdir.cleanup()


def _skip_cs_interp_expr(src: str, idx: int) -> int:
    """Skip inside a C# interpolation {...} expression starting after '{' until matching '}'."""
    n = len(src)
    depth = 1
    j = idx
    while j < n and depth > 0:
        end = _scan_cs_string_or_char(src, j)
        if end is not None:
            j = end
            continue
        c = src[j]
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return j + 1
        j += 1
    return n


def _scan_cs_string_or_char(src: str, idx: int) -> Optional[int]:
    """If src[idx:] starts a C# string or char literal, return end index (exclusive); else None."""
    n = len(src)
    ch = src[idx]
    if ch in ("@", "$"):
        if idx + 1 < n and src[idx + 1] == '"':
            is_verbatim = ch == "@"
            is_interp = ch == "$"
            j = idx + 2
        elif idx + 2 < n and src[idx : idx + 3] in ('$@"', '@$"'):
            is_verbatim = True
            is_interp = True
            j = idx + 3
        else:
            return None
    elif ch == '"':
        is_verbatim = False
        is_interp = False
        j = idx + 1
    elif ch == "'":
        j = idx + 1
        while j < n:
            c = src[j]
            if c == "\\":
                j += 2
                continue
            if c == "'":
                return j + 1
            if c == "\n":
                return j
            j += 1
        return n
    else:
        return None

    while j < n:
        c = src[j]
        if is_verbatim:
            if c == '"':
                if j + 1 < n and src[j + 1] == '"':
                    j += 2
                    continue
                return j + 1
            if is_interp and c == "{":
                if j + 1 < n and src[j + 1] == "{":
                    j += 2
                    continue
                j = _skip_cs_interp_expr(src, j + 1)
                continue
            j += 1
        else:
            if c == "\\":
                j += 2
                continue
            if c == '"':
                return j + 1
            if is_interp and c == "{":
                if j + 1 < n and src[j + 1] == "{":
                    j += 2
                    continue
                j = _skip_cs_interp_expr(src, j + 1)
                continue
            if c == "\n":
                return j
            j += 1
    return n


def strip_cs_comments(src: str) -> str:
    """Strip C# // and /* */ comments while preserving string/char literals."""
    out: List[str] = []
    i = 0
    n = len(src)
    while i < n:
        end = _scan_cs_string_or_char(src, i)
        if end is not None:
            out.append(src[i:end])
            i = end
            continue
        if src[i : i + 2] == "//":
            nl = src.find("\n", i + 2)
            if nl < 0:
                break
            i = nl
            continue
        if src[i : i + 2] == "/*":
            close = src.find("*/", i + 2)
            if close < 0:
                break
            out.append("\n" * src[i : close + 2].count("\n"))
            i = close + 2
            continue
        out.append(src[i])
        i += 1
    return "".join(out)


def read_script(filename: str) -> str:
    path = PICO_ARENA_SCRIPTS_DIR / filename
    if not path.is_file():
        matches = sorted(PICO_ARENA_SCRIPTS_DIR.rglob(filename))
        if matches:
            path = matches[0]
        else:
            raise AssertionError(f"Required C# script missing: {path}")
    return path.read_text(encoding="utf-8", errors="replace")


def read_all_scripts_concat() -> str:
    if not PICO_ARENA_SCRIPTS_DIR.is_dir():
        return ""
    parts = []
    for p in sorted(PICO_ARENA_SCRIPTS_DIR.rglob("*.cs")):
        parts.append(f"// FILE: {p.relative_to(PICO_ARENA_SCRIPTS_DIR)}\n" + p.read_text(encoding="utf-8", errors="replace"))
    return "\n".join(parts)


def extract_cs_method_body(src: str, method_pattern: str) -> str:
    m = re.search(method_pattern, src)
    if not m:
        raise AssertionError(f"Method matching {method_pattern!r} not found")
    brace_start = src.find("{", m.end() - 1)
    if brace_start < 0:
        raise AssertionError(f"Opening brace not found for {method_pattern!r}")
    depth = 0
    idx = brace_start
    n = len(src)
    while idx < n:
        end = _scan_cs_string_or_char(src, idx)
        if end is not None:
            idx = end
            continue
        if src[idx : idx + 2] == "//":
            nl = src.find("\n", idx + 2)
            idx = n if nl < 0 else nl + 1
            continue
        if src[idx : idx + 2] == "/*":
            close = src.find("*/", idx + 2)
            idx = n if close < 0 else close + 2
            continue
        ch = src[idx]
        if ch == "{":
            depth += 1
        elif ch == "}":
            depth -= 1
            if depth == 0:
                return src[brace_start : idx + 1]
        idx += 1
    raise AssertionError(f"Unbalanced braces for {method_pattern!r}")


_EDITMODE_CACHE: Optional[Tuple[int, Dict[str, Any], str]] = None


def run_unity_editmode_tests_once(timeout: float = 240.0) -> Tuple[int, Dict[str, Any], str]:
    """Run real Unity EditMode CLI once per test run after validating prerequisites."""
    global _EDITMODE_CACHE
    if _EDITMODE_CACHE is not None:
        return _EDITMODE_CACHE

    if not PICO_ARENA_MANIFEST.is_file():
        raise AssertionError(f"Missing Unity manifest: {PICO_ARENA_MANIFEST}")
    manifest = json.loads(PICO_ARENA_MANIFEST.read_text(encoding="utf-8"))
    deps = manifest.get("dependencies", {})
    if "com.unity.test-framework" not in deps:
        raise AssertionError(
            "Unity EditMode prerequisite missing: com.unity.test-framework is not in PicoArena/Packages/manifest.json"
        )

    asmdefs = list((PICO_ARENA_DIR / "Assets").rglob("*.asmdef"))
    if not asmdefs:
        raise AssertionError("Unity EditMode prerequisite missing: no .asmdef files found under PicoArena/Assets/")

    if not PICO_ARENA_TESTS_EDITMODE_DIR.is_dir() or not list(PICO_ARENA_TESTS_EDITMODE_DIR.glob("*.cs")):
        raise AssertionError(
            f"Unity EditMode prerequisite missing: no C# tests in {PICO_ARENA_TESTS_EDITMODE_DIR}"
        )

    if not SYNC_PROJECTS_SH.is_file() or not UNITY_SH.is_file():
        raise AssertionError("Missing tools/sync_projects.sh or tools/unity.sh")

    subprocess.run(["bash", str(SYNC_PROJECTS_SH)], cwd=str(PROJECT_ROOT), check=True, timeout=60)

    with tempfile.TemporaryDirectory(prefix="picoarena_editmode_") as tmpdir:
        results_xml = Path(tmpdir) / "editmode-results.xml"
        log_file = Path(tmpdir) / "editmode.log"
        cmd = [
            "bash",
            str(UNITY_SH),
            "-batchmode",
            "-nographics",
            "-projectPath",
            str(PICO_ARENA_LINUX_DIR),
            "-runTests",
            "-testPlatform",
            "EditMode",
            "-testResults",
            str(results_xml),
            "-logFile",
            str(log_file),
        ]
        proc = subprocess.run(cmd, cwd=str(PROJECT_ROOT), capture_output=True, text=True, timeout=timeout)
        log_text = log_file.read_text(encoding="utf-8", errors="replace") if log_file.is_file() else ""
        if not results_xml.is_file():
            raise AssertionError(
                f"Unity EditMode exited {proc.returncode} without producing {results_xml}.\nLog tail:\n{log_text[-2000:]}"
            )
        import xml.etree.ElementTree as ET

        tree = ET.parse(results_xml)
        root = tree.getroot()
        summary = {
            "total": int(root.attrib.get("total", "0")),
            "passed": int(root.attrib.get("passed", "0")),
            "failed": int(root.attrib.get("failed", "0")),
            "skipped": int(root.attrib.get("skipped", "0")),
            "result": root.attrib.get("result", ""),
            "testcases": [tc.attrib.get("fullname", tc.attrib.get("name", "")) for tc in root.iter("test-case")],
            "failures": [
                (
                    tc.attrib.get("fullname", tc.attrib.get("name", "")),
                    (tc.findtext(".//message") or "").strip(),
                )
                for tc in root.iter("test-case")
                if tc.attrib.get("result") == "Failed"
            ],
        }
        _EDITMODE_CACHE = (proc.returncode, summary, log_text)
        return _EDITMODE_CACHE
