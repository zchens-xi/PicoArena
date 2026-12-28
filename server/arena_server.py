#!/usr/bin/env python3
"""
HADO MR Arena V2 Control Server + 3D Spectator Stream Backend.
Zero-dependency Python 3 (stdlib only).

Services:
  - HTTP Console & REST/SSE API : http://0.0.0.0:8765
  - UDP Game & Control Server   : 0.0.0.0:47910
  - UDP LAN Discovery Broadcast : <broadcast>:47911 (1 Hz)

LAN wire protocol (little-endian gameplay payloads):
  Discovery Beacon (UTF-8 ASCII, :47911, 1 Hz):
    PICO_SRV_HASH|<udp_port>|<http_port>|<rooms_csv>|<sha256_hex>
    rooms_csv = semicolon-separated code:count:max:hp:dur:state

  Every game datagram starts with 0xfa and the 32 raw bytes of the build hash.
  Offsets below describe the payload after that header.

  Control Packets (UDP :47910, byte[0]=type, byte[1..]=UTF-8 JSON):
    0x10 JOIN_ROOM      (C->S)
    0x11 LEAVE_ROOM     (C->S)
    0x12 SWITCH_TEAM    (C->S)
    0x13 LIST_ROOMS     (C->S)
    0x14 CLIENT_ANNOUNCE (C->S, pre-room & in-room LAN device telemetry)
    0x15 TRACKING       (C->S, shared spatial anchor & tracking status)
    0x20 ROOM_STATE     (S->C, on change + 2 Hz heartbeat)
    0x21 ROOM_LIST      (S->C, reply to 0x13)
    0x22 KICKED         (S->C, Director kick notification)

  Real-Time Gameplay Packets (UDP :47910, compact binary):
    0x01 POSE (76 bytes): <BB8si3f4fB3f4fBi
    0x02 FIRE (40 bytes): <BB8si3f3fBB
    0x03 HIT  (18 bytes, S->C authoritative): <BB8sii
"""

from __future__ import annotations

import argparse
import collections
import hmac
import http.client
import ipaddress
import json
import math
import os
import random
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
import uuid
import secrets
from dataclasses import dataclass, field
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any, Callable, Deque, Dict, List, Optional, Set, Tuple

_SERVER_DIR = str(Path(__file__).resolve().parent)
if _SERVER_DIR not in sys.path:
    sys.path.insert(0, _SERVER_DIR)
from arena_build_hash import load_build_hash, packet_header

try:
    import camera_calibrator as _camera_calibrator
except Exception:
    _camera_calibrator = None  # type: ignore[assignment]
try:
    import eight_point_camera
except ImportError:
    eight_point_camera = None  # type: ignore[assignment]
try:
    import room_scan
except ImportError:
    room_scan = None  # type: ignore[assignment]
try:
    import sideline_aruco
    from aruco_field import load_field_profile
except ImportError:
    sideline_aruco = None  # type: ignore[assignment]


@dataclass
class SidelineRoomScan:
    owner: str
    anchor: str
    scan_id: str = field(default_factory=lambda: uuid.uuid4().hex)
    token: str = field(default_factory=lambda: uuid.uuid4().hex)
    started: float = field(default_factory=time.monotonic)
    frames: list = field(default_factory=list)
    scene_map: Optional["room_scan.RoomMap"] = None
    previous_map: Optional["room_scan.RoomMap"] = None
    previous_at: float = 0.
    building: bool = False
    map_error: str = ""
    working: threading.Lock = field(default_factory=threading.Lock)

    @property
    def ready(self) -> bool:
        return self.scene_map is not None

YOLO_VENDOR_MIME = {
    "ort.all.min.js": "application/javascript; charset=utf-8",
    "ort-wasm-simd-threaded.jsep.mjs": "application/javascript; charset=utf-8",
    "ort-wasm-simd-threaded.jsep.wasm": "application/wasm",
    "yolo11n-seg.onnx": "application/octet-stream",
}
YOLO_MODEL_INPUT_W = 512
YOLO_MODEL_INPUT_H = 288

# ---------------------------------------------------------------------------
# Protocol Constants & Binary Structs (Little-Endian)
# ---------------------------------------------------------------------------

DEFAULT_HTTP_PORT = 8765
DEFAULT_UDP_PORT = 47910
DEFAULT_DISCOVERY_PORT = 47911
DEFAULT_MEDIAMTX_API_PORT = 9997
DEFAULT_MEDIAMTX_WEBRTC_PORT = 8889
DEFAULT_MEDIAMTX_WEBRTC_UDP_PORT = 8189
DEFAULT_MEDIAMTX_RTMP_PORT = 1935
DEFAULT_MEDIAMTX_RTSP_PORT = 8554
DEFAULT_MEDIAMTX_SRT_PORT = 8890

MSG_POSE = 0x01
MSG_FIRE = 0x02
MSG_HIT = 0x03
MSG_POSE_BATCH = 0x04
MSG_PING = 0x05
MSG_PONG = 0x06
MSG_POSE_BATCH_V4 = 0x07
MSG_FIRE_REJECT = 0x08

MSG_JOIN_ROOM = 0x10
MSG_LEAVE_ROOM = 0x11
MSG_SWITCH_TEAM = 0x12
MSG_LIST_ROOMS = 0x13
MSG_CLIENT_ANNOUNCE = 0x14
MSG_TRACKING = 0x15
MSG_OVERDRIVE = 0x16
MSG_CREW_CALL = 0x17  # optional, allies only; no changes to score or combat rules

MSG_ROOM_STATE = 0x20
MSG_ROOM_LIST = 0x21
MSG_KICKED = 0x22
MSG_FPV_CTRL = 0x23
MSG_DIRECTOR_JOIN = 0x24

DIRECTOR_JOIN_TIMEOUT_SEC = 12.0
DIRECTOR_JOIN_READY_STATES = frozenset({"Title", "ModeSelect", "OnlineRoomBrowse"})

# Exact byte-verified structs:
# 0x01 POSE: byte type, byte slot, 8s clientId, int32 seq,
#            3f headPos, 4f headRot, byte shieldActive,
#            3f shieldPos, 4f shieldRot, byte petalsLeft, int32 koCount
POSE_STRUCT = struct.Struct("<BB8si3f4fB3f4fBi")
assert POSE_STRUCT.size == 76, f"POSE_STRUCT size mismatch: {POSE_STRUCT.size}"

# 0x04 POSE_BATCH (V3 S->C): header <BIB (type, server_ms, count) + count * POSE_ENTRY_STRUCT (75B)
POSE_BATCH_HEADER_STRUCT = struct.Struct("<BIB")
POSE_ENTRY_STRUCT = struct.Struct("<B8si3f4fB3f4fBi")
assert POSE_ENTRY_STRUCT.size == 75, f"POSE_ENTRY_STRUCT size mismatch: {POSE_ENTRY_STRUCT.size}"

# 0x02 FIRE: byte type, byte slot, 8s clientId, int32 seq,
#            3f origin, 3f dir, byte charged, byte team
FIRE_STRUCT = struct.Struct("<BB8si3f3fBB")
assert FIRE_STRUCT.size == 40, f"FIRE_STRUCT size mismatch: {FIRE_STRUCT.size}"
FIRE_TS_STRUCT = struct.Struct("<I")

# 0x03 HIT: byte type, byte attackerSlot, 8s victimId, int32 seq, int32 damage
HIT_STRUCT = struct.Struct("<BB8sii")
assert HIT_STRUCT.size == 18, f"HIT_STRUCT size mismatch: {HIT_STRUCT.size}"

# 0x05 PING (C->S): <BII (9B) or <BIIH (11B with client measured rtt_ms)
PING_STRUCT = struct.Struct("<BII")
PING_RTT_STRUCT = struct.Struct("<BIIH")
# 0x06 PONG (S->C): <BIIIBB (15B: type, client_ms, seq, server_ms, fpv_demand, target_fps)
PONG_STRUCT = struct.Struct("<BIIIBB")
# 0x23 FPV_CTRL (S->C): <BBB (3B: type, demand_level 0..2, target_fps)
FPV_CTRL_STRUCT = struct.Struct("<BBB")

PROTO_V2 = 2
PROTO_V3 = 3
PROTO_V4 = 4

# V4 extensions append to legacy player pose / FIRE / HIT fields.
HAND_STRUCT = struct.Struct("<7hBBBB")  # cm position, signed normalized quaternion, charge, fire pulse, build, tracked
FIRE_V4_STRUCT = struct.Struct("<iff")  # originating client sequence, authoritative speed and radius
HIT_V4_STRUCT = struct.Struct("<BBI3f")  # event kind, shield HP, shield revision and contact point
FIRE_REJECT_STRUCT = struct.Struct("<Bi")
HIT_BODY, HIT_BLOCK, HIT_PARRY, HIT_SHATTER, HIT_PROTECTED = range(5)

SHIELD_RECHARGE_SEC = 4.0
CROSSFIRE_SEC = 1.2
CROSSFIRE_MAX_DOT = math.cos(math.radians(30.0))
SHIELD_OVERLOAD_SEC = 1.8
SHIELD_OVERLOAD_INTERVAL = 1.4
GUARDIAN_RANGE = 2.2
OVERDRIVE_SEC = 6.0
OVERDRIVE_INTERVAL = 0.65
OVERTIME_SEC = 20.0
OVERTIME_ENERGY_PER_SEC = 12.0
PARRY_WINDOW_SEC = 0.38
HIT_PROTECTION_SEC = 0.35
SHIELDED_SHOT_MULTIPLIER = 1.8
ORB_TTL_SEC = 2.6
CHARGED_SPEED_MULTIPLIER = 0.88
# Rapid, Titan, Aegis, and the room's standardized profile.
BUILD_PROFILES = (
    (25.0, 0.14, 0.058, 0.135),
    (15.5, 0.34, 0.098, 0.195),
    (19.5, 0.23, 0.058, 0.135),
    (19.5, 0.23, 0.058, 0.135),
)

MAX_PLAYERS_PER_ROOM = 6
MAX_PLAYERS_PER_TEAM = 3
TEAM_BLUE = 0
TEAM_RED = 1

STATE_WAITING = "WAITING"
STATE_COUNTDOWN = "COUNTDOWN"
STATE_PLAYING = "PLAYING"
STATE_PAUSED = "PAUSED"
STATE_SUMMARY = "SUMMARY"

DEFAULT_COUNTDOWN_SEC = 3.0
RESPAWN_DELAY_SEC = 2.0
SPAWN_INVULN_SEC = 1.5
# Match the shield face and the head/chest volumes in the Unity client.
SHIELD_BLOCK_RADIUS_M = 0.54
CHEST_RADIUS_M = 0.48
HEAD_RADIUS_M = 0.32
NORMAL_ORB_RADIUS_M = 0.058
CHARGED_ORB_RADIUS_M = 0.135
PLAYER_TIMEOUT_SEC = 18.0
CALIBRATED_LOBBY_TIMEOUT_SEC = 60.0
SUMMARY_PLAYER_TIMEOUT_SEC = 45.0
TRACKING_TIMEOUT_SEC = 2.5
KICK_COOLDOWN_SEC = 10.0
DEVICE_TIMEOUT_SEC = 10.0
MAX_FPV_BYTES = 256 * 1024
FPV_TTL_SEC = 60.0
FPV_DEMAND_TTL_SEC = 5.0
FPV_CLIENT_ID_RE = re.compile(r"^[A-Za-z0-9_-]{1,32}$")
# PICO 4 consumer headsets ship a cast web service on this port (page at /cast,
# HTTP-FLV video at /test.flv).  The page drives the same control API we use here.
# The dot keeps this local slot outside the public FPV client ID grammar.
CAST_PREVIEW_ID = ".preview"
PICO_SYSTEM_CAST_PORT = 3342
PICO_SYSTEM_CAST_PROBE_TIMEOUT_SEC = 2.0
PICO_SYSTEM_CAST_STALL_SEC = 8.0
PICO_SYSTEM_CAST_CONSENT_TIMEOUT_SEC = 75.0
PICO_SYSTEM_CAST_SESSION_IDLE_SEC = 45.0
PICO_SYSTEM_CAST_FAIL_COOLDOWN_SEC = 15.0
PICO_SYSTEM_CAST_ATTACH_WINDOW_SEC = 12.0
CAST_HOST_RE = re.compile(r"^[A-Za-z0-9.\-]{1,64}$")
MARKER_ANCHOR_RE = re.compile(r"^marker:([0-9]{1,4})$", re.IGNORECASE)
MEDIAMTX_PATH_RE = re.compile(r"^(sideline|fpv_[A-Za-z0-9_-]{1,32})$")
MEDIAMTX_SESSION_RE = re.compile(r"^[A-Za-z0-9._-]{1,128}$")
MAX_SDP_BYTES = 65536
HTTP_BODY_TIMEOUT_SEC = 10.0
HEARTBEAT_INTERVAL_SEC = 0.5   # 2 Hz ROOM_STATE heartbeat
BEACON_INTERVAL_SEC = 1.0      # 1 Hz Discovery beacon
PRUNE_INTERVAL_SEC = 1.0       # 1 Hz device/FPV pruning (off critical path)
TICK_RATE_HZ = 60.0            # 60 Hz authoritative combat & V3 batched pose snapshot tick
SSE_INTERVAL_SEC = 1.0 / 30.0  # 30 fps Spectator stream (shared cached snapshot)
POSE_BATCH_REFRESH_SEC = 0.25  # Periodic full V3 pose refresh even when stationary
STAGGERED_RETRY_SEC = 0.016    # 1-tick staggered redundant UDP delivery for V3 FIRE/HIT
LAG_COMP_MAX_SEC = 0.4
POSE_HISTORY_SEC = LAG_COMP_MAX_SEC + 2.0 / TICK_RATE_HZ
POSE_HISTORY_MAXLEN = 32
UDP_SOCKET_BUF_BYTES = 1024 * 1024
UDP_DSCP_EF_TOS = 0xB8         # DSCP EF (46) -> WMM AC_VO low-latency Wi-Fi queue

# HADO Court bounds (matching Unity PracticeStage.CreateRoom left-handed Y-up)
COURT_MIN_X = -3.45
COURT_MAX_X = 3.45
COURT_MID_Z = 1.55
LIVE_COURT_TOLERANCE = 0.30
BLUE_MIN_Z = -2.2
BLUE_MAX_Z = 1.15
RED_MIN_Z = 1.95
RED_MAX_Z = 4.65
COURT_WALL_MIN_Z = -3.6
COURT_WALL_MAX_Z = 5.8
COURT_WALL_MAX_Y = 4.2


# ---------------------------------------------------------------------------
# Utility Helpers
# ---------------------------------------------------------------------------

def clamp(v: float, lo: float, hi: float) -> float:
    return lo if v < lo else (hi if v > hi else v)


def sanitize_float(v: float, default: float = 0.0, limit: float = 1e4) -> float:
    if not math.isfinite(v):
        return default
    return clamp(v, -limit, limit)


def _safe_int(val: Any, default: int, lo: Optional[int] = None, hi: Optional[int] = None) -> int:
    if isinstance(val, bool) or val is None:
        return default
    try:
        num = float(val)
        if not math.isfinite(num):
            return default
        res = int(round(num))
    except (TypeError, ValueError, OverflowError):
        return default
    if lo is not None and res < lo:
        res = lo
    if hi is not None and res > hi:
        res = hi
    return res


def _safe_float(val: Any, default: float, lo: Optional[float] = None, hi: Optional[float] = None) -> float:
    if isinstance(val, bool) or val is None:
        return default
    try:
        res = float(val)
        if not math.isfinite(res):
            return default
    except (TypeError, ValueError, OverflowError):
        return default
    if lo is not None and res < lo:
        res = lo
    if hi is not None and res > hi:
        res = hi
    return res


def sanitize_vec3(xyz: Tuple[float, float, float], default: Tuple[float, float, float] = (0.0, 0.0, 0.0)) -> List[float]:
    return [
        sanitize_float(xyz[0], default[0]),
        sanitize_float(xyz[1], default[1]),
        sanitize_float(xyz[2], default[2]),
    ]


def sanitize_quat(xyzw: Tuple[float, float, float, float]) -> List[float]:
    x = sanitize_float(xyzw[0], 0.0, 10.0)
    y = sanitize_float(xyzw[1], 0.0, 10.0)
    z = sanitize_float(xyzw[2], 0.0, 10.0)
    w = sanitize_float(xyzw[3], 1.0, 10.0)
    mag = math.sqrt(x * x + y * y + z * z + w * w)
    if mag < 1e-6:
        return [0.0, 0.0, 0.0, 1.0]
    inv = 1.0 / mag
    return [x * inv, y * inv, z * inv, w * inv]


def normalize_client_id(raw: Any) -> str:
    if isinstance(raw, (bytes, bytearray)):
        text = raw.decode("ascii", errors="ignore")
    else:
        text = str(raw or "")
    cleaned = text.replace("\x00", "").strip()
    if len(cleaned) > 8:
        cleaned = cleaned[:8]
    return cleaned


def normalize_room_code(code: Any) -> str:
    return "".join(ch for ch in str(code or "").strip() if ch.isalnum())[:8]


def encode_client_id_8(client_id: str) -> bytes:
    clean = normalize_client_id(client_id)
    return clean.encode("ascii", errors="replace")[:8].ljust(8, b" ")


def quat_mul(a: Tuple[float, float, float, float], b: Tuple[float, float, float, float]) -> List[float]:
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    return [
        aw * bx + ax * bw + ay * bz - az * by,
        aw * by - ax * bz + ay * bw + az * bx,
        aw * bz + ax * by - ay * bx + az * bw,
        aw * bw - ax * bx - ay * by - az * bz,
    ]


def quat_from_yaw_pitch(yaw_rad: float, pitch_rad: float) -> List[float]:
    """Unity left-handed Y-up Euler(pitch, yaw, 0): q_y * q_x."""
    hy = yaw_rad * 0.5
    hp = pitch_rad * 0.5
    qy = (0.0, math.sin(hy), 0.0, math.cos(hy))
    qx = (math.sin(hp), 0.0, 0.0, math.cos(hp))
    return quat_mul(qy, qx)


def quat_from_look_dir(dx: float, dy: float, dz: float) -> List[float]:
    horiz = math.hypot(dx, dz)
    if horiz < 1e-5 and abs(dy) < 1e-5:
        return [0.0, 0.0, 0.0, 1.0]
    yaw = math.atan2(dx, dz)
    pitch = -math.atan2(dy, max(horiz, 1e-5))
    pitch = clamp(pitch, -1.1, 1.1)
    return quat_from_yaw_pitch(yaw, pitch)


def quat_rotate_vec(q: List[float], v: Tuple[float, float, float]) -> List[float]:
    qx, qy, qz, qw = q
    vx, vy, vz = v
    tx = 2.0 * (qy * vz - qz * vy)
    ty = 2.0 * (qz * vx - qx * vz)
    tz = 2.0 * (qx * vy - qy * vx)
    return [
        vx + qw * tx + (qy * tz - qz * ty),
        vy + qw * ty + (qz * tx - qx * tz),
        vz + qw * tz + (qx * ty - qy * tx),
    ]


def discover_lan_interfaces() -> Tuple[List[str], List[str]]:
    """Return (lan_ips, broadcast_addrs) using cross-platform stdlib sockets/ioctl with safe fallbacks."""
    lan_ips: List[str] = []
    bcasts: List[str] = ["255.255.255.255"]

    # Primary outbound IP via UDP connect trick (no packets sent)
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            s.connect(("8.8.8.8", 80))
            ip = s.getsockname()[0]
            if ip and not ip.startswith("127.") and ip not in lan_ips:
                lan_ips.append(ip)
        finally:
            s.close()
    except OSError:
        pass

    if os.name == "nt":
        try:
            for ip in socket.gethostbyname_ex(socket.gethostname())[2]:
                if ip not in lan_ips and not ip.startswith(("127.", "169.254.")):
                    lan_ips.append(ip)
        except OSError:
            pass

    # Linux ioctl interface enumeration for broadcast addresses
    SIOCGIFADDR = 0x8915
    SIOCGIFBRDADDR = 0x8919
    interface_ips = set()
    try:
        import fcntl

        sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            for _, ifname in socket.if_nameindex():
                if ifname == "lo":
                    continue
                ifreq = struct.pack("256s", ifname[:15].encode("utf-8"))
                try:
                    addr_res = fcntl.ioctl(sock.fileno(), SIOCGIFADDR, ifreq)
                    ip = socket.inet_ntoa(addr_res[20:24])
                    interface_ips.add(ip)
                    if ip and not ip.startswith("127.") and ip not in lan_ips:
                        lan_ips.append(ip)
                except OSError:
                    continue
                try:
                    brd_res = fcntl.ioctl(sock.fileno(), SIOCGIFBRDADDR, ifreq)
                    brd = socket.inet_ntoa(brd_res[20:24])
                    if brd and brd != "0.0.0.0" and brd not in bcasts:
                        bcasts.append(brd)
                except OSError:
                    pass
        finally:
            sock.close()
    except Exception:
        pass

    if os.name == "posix" and interface_ips:
        lan_ips = [ip for ip in lan_ips if ip in interface_ips]

    if "127.0.0.1" not in bcasts:
        bcasts.append("127.0.0.1")

    # Prefer real RFC1918 LAN IPs (e.g. 192.168.x.x / 10.x.x.x) ahead of virtual TUN ranges (198.18.x.x)
    def _lan_priority(ip_str: str) -> int:
        if ip_str.startswith("192.168."):
            return 0
        if ip_str.startswith("10."):
            return 1
        if ip_str.startswith("172."):
            try:
                second = int(ip_str.split(".")[1])
                if 16 <= second <= 31:
                    return 2
            except ValueError:
                pass
        return 3

    lan_ips.sort(key=_lan_priority)
    return lan_ips, bcasts


def _classify_wifi_band(freq_mhz: int) -> str:
    if freq_mhz >= 5925:
        return "6GHz"
    if freq_mhz >= 4900:
        return "5GHz"
    if freq_mhz >= 2400:
        return "2.4GHz"
    return ""


def _classify_wifi_std(std: int) -> str:
    if std == 8:
        return "Wi-Fi 7"
    if std == 6:
        return "Wi-Fi 6"
    if std == 5:
        return "Wi-Fi 5"
    if std == 4:
        return "Wi-Fi 4"
    return ""


LBE_ORIGIN_ANCHOR_ID = "lbe:origin"


def normalize_anchor_id(raw: Any) -> Optional[str]:
    """Accept empty string, enterprise LBE origin ('lbe:origin'), offline ArUco marker IDs ('marker:<0..9999>'), or cloud UUID anchors."""
    if raw is None or raw == "":
        return ""
    if not isinstance(raw, str):
        return None
    text = raw.strip()
    if not text:
        return ""
    if text.lower() == LBE_ORIGIN_ANCHOR_ID:
        return LBE_ORIGIN_ANCHOR_ID
    if re.fullmatch(r"manual:[0-9a-f]{32}", text):
        return text
    m = MARKER_ANCHOR_RE.match(text)
    if m:
        return f"marker:{int(m.group(1))}"
    try:
        return str(uuid.UUID(text))
    except ValueError:
        return None


def inspect_server_network(lan_ips: List[str]) -> Dict[str, Any]:
    """Detect whether the host referee PC is on wired Ethernet or Wi-Fi (LBE double-hop hazard)."""
    primary_ip = lan_ips[0] if lan_ips else "127.0.0.1"
    iface_name = ""
    is_wireless = False
    link_mbps = 0

    if os.name == "posix" and Path("/sys/class/net").is_dir():
        try:
            import fcntl
            sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            try:
                for entry in sorted(os.listdir("/sys/class/net")):
                    if entry == "lo":
                        continue
                    try:
                        ifreq = struct.pack("256s", entry.encode("utf-8")[:15])
                        ip_bytes = fcntl.ioctl(sock.fileno(), 0x8915, ifreq)[20:24]  # SIOCGIFADDR
                        if socket.inet_ntoa(ip_bytes) == primary_ip:
                            iface_name = entry
                            break
                    except OSError:
                        continue
            finally:
                sock.close()
        except Exception:
            pass

        if iface_name:
            net_dir = Path("/sys/class/net") / iface_name
            is_wireless = (net_dir / "wireless").is_dir() or iface_name.lower().startswith(("wl", "wifi"))
            speed_file = net_dir / "speed"
            if speed_file.is_file():
                try:
                    raw_speed = int(speed_file.read_text(encoding="utf-8").strip())
                    if raw_speed > 0:
                        link_mbps = raw_speed
                except Exception:
                    pass

    warning = ""
    if is_wireless:
        warning = "裁判服务器正通过 Wi-Fi 联网，会导致空口双跳与抖动，请改用有线网线直连路由器/AP"
    elif link_mbps > 0 and link_mbps < 1000:
        warning = f"服务器网口协商速率仅 {link_mbps} Mbps，建议检查网线或升级千兆/2.5G 交换机"

    return {
        "interface": iface_name or ("lan" if primary_ip != "127.0.0.1" else "loopback"),
        "ip": primary_ip,
        "isWireless": bool(is_wireless),
        "linkMbps": int(link_mbps),
        "warning": warning,
    }


def _allocate_local_port(preferred: int, kind: int = socket.SOCK_STREAM, allow_fallback: bool = True) -> int:
    """Return preferred port if bindable on 0.0.0.0, else allocate a free ephemeral port."""
    if preferred > 0:
        sock = socket.socket(socket.AF_INET, kind)
        try:
            sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            sock.bind(("0.0.0.0", preferred))
            return preferred
        except OSError:
            if not allow_fallback:
                raise
        finally:
            sock.close()
    sock = socket.socket(socket.AF_INET, kind)
    try:
        sock.bind(("127.0.0.1", 0))
        return int(sock.getsockname()[1])
    finally:
        sock.close()


def _allocate_rtp_rtcp_pair(preferred_even: int = 8000, allow_fallback: bool = True) -> Tuple[int, int]:
    """Allocate an RFC 3550 (even RTP, odd RTCP = RTP + 1) UDP port pair."""
    candidates: List[int] = []
    if preferred_even > 0 and preferred_even % 2 == 0:
        candidates.append(preferred_even)
    if allow_fallback or preferred_even <= 0:
        base = random.randrange(20000, 58000, 2)
        candidates.extend(base + i * 2 for i in range(64))
    for rtp_p in candidates:
        rtcp_p = rtp_p + 1
        s1 = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s2 = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            s1.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            s2.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
            s1.bind(("0.0.0.0", rtp_p))
            s2.bind(("0.0.0.0", rtcp_p))
            return rtp_p, rtcp_p
        except OSError:
            continue
        finally:
            s1.close()
            s2.close()
    raise OSError("Unable to allocate an even/odd UDP RTP/RTCP port pair")


# ---------------------------------------------------------------------------
# Data Models
# ---------------------------------------------------------------------------

@dataclass
class RoomRules:
    max_petals: int = 4
    shield_hp: int = 3
    duration: int = 80
    orb_speed: float = 16.0
    win_ko: int = 5
    standard_mode: bool = False
    overtime_enabled: bool = True

    @classmethod
    def from_dict(cls, data: Optional[Dict[str, Any]], base: Optional["RoomRules"] = None) -> "RoomRules":
        ref = base or cls()
        d = data or {}
        def _int(key: str, default: int, lo: int, hi: int) -> int:
            raw = d.get(key, default)
            if isinstance(raw, bool) or raw is None:
                return int(clamp(default, lo, hi))
            try:
                fval = float(raw)
                if not math.isfinite(fval):
                    return int(clamp(default, lo, hi))
                val = int(round(fval))
            except (TypeError, ValueError, OverflowError):
                val = default
            return int(clamp(val, lo, hi))

        def _flt(key: str, default: float, lo: float, hi: float) -> float:
            raw = d.get(key, default)
            if isinstance(raw, bool) or raw is None:
                return round(clamp(default, lo, hi), 2)
            try:
                val = float(raw)
                if not math.isfinite(val):
                    val = default
            except (TypeError, ValueError, OverflowError):
                val = default
            return round(clamp(val, lo, hi), 2)

        return cls(
            max_petals=_int("maxPetals", ref.max_petals, 1, 8),
            shield_hp=_int("shieldHp", ref.shield_hp, 1, 6),
            duration=_int("duration", ref.duration, 30, 180),
            orb_speed=_flt("orbSpeed", ref.orb_speed, 8.0, 24.0),
            win_ko=_int("winKo", ref.win_ko, 3, 15),
            standard_mode=d.get("standardMode") if isinstance(d.get("standardMode"), bool) else ref.standard_mode,
            overtime_enabled=d["overtimeEnabled"] if isinstance(d.get("overtimeEnabled"), bool) else ref.overtime_enabled,
        )

    def to_dict(self) -> Dict[str, Any]:
        return {
            "maxPetals": self.max_petals,
            "shieldHp": self.shield_hp,
            "duration": self.duration,
            "orbSpeed": self.orb_speed,
            "winKo": self.win_ko,
            "overtimeEnabled": self.overtime_enabled,
            "overtimeDuration": OVERTIME_SEC,
            **({"standardMode": True} if self.standard_mode else {}),
        }


@dataclass
class CombatPose:
    time: float
    head: List[float]
    chest: List[float]
    shield_active: bool
    shield_pos: List[float]
    shield_rot: List[float]
    shield_raised_at: float


@dataclass
class PlayerState:
    client_id: str
    name: str
    device: str  # "PICO" or "PC"
    team: int    # 0 = Blue, 1 = Red
    slot: int    # 0..2 Blue, 3..5 Red
    addr: Optional[Tuple[str, int]] = None
    is_bot: bool = False

    petals: int = 4
    ko: int = 0
    alive: bool = True
    respawn_at: float = 0.0
    invuln_until: float = 0.0
    hit_flash_until: float = 0.0
    damage_protected_until: float = 0.0
    shield_hp: int = 3
    shield_revision: int = 0
    max_shield_hp: int = 3
    shield_broken_until: float = 0.0
    shield_raised_at: float = -math.inf
    shield_hold: bool = False
    build: int = 0
    effective_build: int = 0
    last_crew_at: float = -math.inf
    last_fire_at: float = -math.inf
    hand_wire: Tuple[int, ...] = (0, 0, 0, 0, 0, 0, 32767, 0, 0, 0, 0)
    fire_pulse: int = 0
    energy: float = 0.0
    overdrive_until: float = 0.0
    overload_until: float = 0.0
    last_strike: Optional[Tuple[str, float, float, float]] = None
    hits: int = 0
    breaks: int = 0
    parries: int = 0
    saves: int = 0
    calibration: Tuple[float, float, float] = (0.0, 0.0, 0.0)
    calibration_revision: int = 0
    court_corner_offsets: Tuple[float, ...] = ()
    court_sample_id: str = ""
    measured_court: Optional[Tuple[float, float]] = None
    last_valid_sample: str = ""
    retired_samples: Deque[str] = field(default_factory=lambda: collections.deque(maxlen=32))
    headset_worn: Optional[bool] = None

    head_pos: List[float] = field(default_factory=lambda: [0.0, 1.60, 0.0])
    head_rot: List[float] = field(default_factory=lambda: [0.0, 0.0, 0.0, 1.0])
    shield_active: bool = False
    shield_pos: List[float] = field(default_factory=lambda: [0.0, 1.35, 0.65])
    shield_rot: List[float] = field(default_factory=lambda: [0.0, 0.0, 0.0, 1.0])

    last_pose_seq: int = -1
    last_pose_at: float = 0.0
    last_pose_gap_ms: float = 0.0
    proto_version: int = PROTO_V2
    rtt_ms: float = 0.0
    pose_dirty: bool = True
    pose_history: Deque[CombatPose] = field(
        default_factory=lambda: collections.deque(maxlen=POSE_HISTORY_MAXLEN)
    )
    tracking: bool = False
    anchor_id: str = ""
    requires_arena_alignment: bool = False
    session_key: str = ""
    last_seen: float = field(default_factory=time.monotonic)
    bot_seq: int = 1
    bot_fire_seq: int = 1
    bot_phase: float = field(default_factory=lambda: random.uniform(0.0, math.tau))
    bot_next_fire: float = 0.0
    bot_shield_until: float = 0.0
    bot_shield_cd_until: float = 0.0
    bot_home_x: float = 0.0
    bot_home_z: float = 0.0
    bot_charge: float = 0.0
    bot_heavy_next: bool = False
    bot_threat_id: int = -1

    def set_shield(self, requested: bool, now: float) -> None:
        # Only a real up-edge opens a parry window. Holding through recharge still raises the shield.
        active = requested and self.alive and self.shield_hp > 0
        if active and not self.shield_active:
            self.shield_raised_at = now if not self.shield_hold else -math.inf
        self.shield_hold = requested
        self.shield_active = active

    def reset_defense(self, capacity: int) -> None:
        self.max_shield_hp = self.shield_hp = capacity
        self.shield_revision += 1
        self.shield_broken_until = 0.0
        self.shield_active = self.shield_hold = False
        self.shield_raised_at = -math.inf
        self.damage_protected_until = 0.0
        self.last_fire_at = -math.inf
        self.overload_until = 0.0
        self.bot_charge = 0.0
        self.bot_threat_id = -1
        self.bot_shield_until = self.bot_shield_cd_until = 0.0
        self.last_strike = None
        self.pose_history.clear()
        self.pose_dirty = True

    def combat_snapshot(self, now: float) -> Dict[str, Any]:
        return {
            "shieldHp": self.shield_hp,
            "shieldRevision": self.shield_revision,
            "maxShieldHp": self.max_shield_hp,
            "shieldRechargeIn": round(max(0.0, self.shield_broken_until - now), 3),
            "build": self.effective_build,
            "damageProtectionIn": round(max(0.0, self.damage_protected_until - now), 3),
            "energy": int(self.energy),
            "overdriveIn": round(max(0.0, self.overdrive_until - now), 3),
            "overloadIn": round(max(0.0, self.overload_until - now), 3),
            "hits": self.hits, "breaks": self.breaks, "parries": self.parries, "saves": self.saves,
            "offsetX": self.calibration[0], "offsetZ": self.calibration[1], "offsetYaw": self.calibration[2],
            "offsetRevision": self.calibration_revision,
            **({"courtCornerOffsets": self.court_corner_offsets} if self.court_corner_offsets else {}),
        }

    def gain_energy(self, amount: float) -> None:
        self.energy = min(100.0, self.energy + amount)

    def normal_interval(self, now: float) -> float:
        interval = BUILD_PROFILES[self.effective_build][1]
        if self.shield_active:
            interval *= SHIELDED_SHOT_MULTIPLIER
        if now < self.overload_until:
            interval *= SHIELD_OVERLOAD_INTERVAL
        if now < self.overdrive_until:
            interval *= OVERDRIVE_INTERVAL
        return interval

    def can_fire(self, now: float, charged: bool) -> bool:
        wrong_half = self.device == "PICO" and (
            self.head_pos[2] > COURT_MID_Z if self.team == TEAM_BLUE else self.head_pos[2] < COURT_MID_Z)
        return (self.alive and not wrong_half and
                (not self.shield_active if charged else now - self.last_fire_at >= self.normal_interval(now) - .010))

    def combat_pose(self, now: float) -> CombatPose:
        x, y, z = self.head_pos
        return CombatPose(now, list(self.head_pos), [x, max(0.55, y - 0.36), z],
                          self.shield_active, list(self.shield_pos), list(self.shield_rot), self.shield_raised_at)

    def record_pose_history(self, now: float) -> None:
        self.pose_history.append(self.combat_pose(now))
        while self.pose_history[0].time < now - POSE_HISTORY_SEC:
            self.pose_history.popleft()

    def sample_pose_at(self, target_time: float, now: float) -> CombatPose:
        hist = self.pose_history
        if not hist or hist[-1].time < now - POSE_HISTORY_SEC:
            return self.combat_pose(now)
        if target_time >= hist[-1].time:
            return hist[-1]
        if target_time <= hist[0].time:
            return hist[0]
        prev = hist[0]
        for cur in hist:
            if cur.time == target_time:
                return cur
            if cur.time > target_time:
                alpha = (target_time - prev.time) / (cur.time - prev.time)
                def lerp(a: List[float], b: List[float]) -> List[float]:
                    return [x + (y - x) * alpha for x, y in zip(a, b)]
                dot = sum(a * b for a, b in zip(prev.shield_rot, cur.shield_rot))
                rotation = lerp(prev.shield_rot, [-x for x in cur.shield_rot] if dot < 0.0 else cur.shield_rot)
                return CombatPose(target_time, lerp(prev.head, cur.head), lerp(prev.chest, cur.chest),
                                  prev.shield_active, lerp(prev.shield_pos, cur.shield_pos),
                                  sanitize_quat(tuple(rotation)), prev.shield_raised_at)
            prev = cur
        return self.combat_pose(now)

    def is_online(self, now: float) -> bool:
        return self.is_bot or (now - self.last_seen) <= TRACKING_TIMEOUT_SEC

    def is_located(self, room_anchor: str, now: float) -> bool:
        if self.is_bot:
            return True
        if not self.is_online(now):
            return False
        if self.device != "PICO":
            return True
        if self.headset_worn is False:
            return False
        if not room_anchor:
            return not self.requires_arena_alignment
        pose_ok = self.last_pose_at <= 0.0 or (now - self.last_pose_at) <= TRACKING_TIMEOUT_SEC
        return pose_ok and self.tracking and self.anchor_id == room_anchor

    def to_protocol_dict(self, room_anchor: str = "", now: Optional[float] = None) -> Dict[str, Any]:
        ts = time.monotonic() if now is None else now
        return {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "team": self.team,
            "slot": self.slot,
            "petals": self.petals,
            "ko": self.ko,
            "alive": self.alive,
            "online": self.is_online(ts),
            "located": self.is_located(room_anchor, ts),
            "isBot": self.is_bot,
            **self.combat_snapshot(ts),
        }

    def to_spectator_dict(
        self,
        now: float,
        max_petals: int,
        has_fpv: bool = False,
        fpv_updated_ms: float = 0.0,
        room_anchor: str = "",
    ) -> Dict[str, Any]:
        flash = 0.0
        if now < self.hit_flash_until:
            flash = round(clamp((self.hit_flash_until - now) / 0.35, 0.0, 1.0), 3)
        respawn_in = 0.0 if self.alive else round(max(0.0, self.respawn_at - now), 2)
        invuln_in = round(max(0.0, self.invuln_until - now), 2) if self.alive else 0.0
        if self.is_bot:
            last_seen_ms = 0.0
            pose_gap_ms = round(1000.0 / TICK_RATE_HZ, 1)
            freshness = "SIM"
        else:
            last_seen_ms = round(max(0.0, (now - self.last_seen) * 1000.0), 1)
            pose_gap_ms = round(self.last_pose_gap_ms, 1) if self.last_pose_at > 0.0 else last_seen_ms
            if last_seen_ms <= 600.0:
                freshness = "LIVE"
            elif last_seen_ms <= 3000.0:
                freshness = "LAG"
            else:
                freshness = "STALE"
        return {
            "id": self.client_id,
            "name": self.name,
            "device": self.device,
            "team": self.team,
            "slot": self.slot,
            "petals": self.petals,
            "maxPetals": max_petals,
            "ko": self.ko,
            "alive": self.alive,
            "online": self.is_online(now),
            "located": self.is_located(room_anchor, now),
            "anchorId": self.anchor_id,
            "respawnIn": respawn_in,
            "invuln": invuln_in > 0.0,
            "invulnIn": invuln_in,
            "isBot": self.is_bot,
            "hitFlash": flash,
            "lastPoseGapMs": pose_gap_ms,
            "lastSeenMs": last_seen_ms,
            "rttMs": round(self.rtt_ms, 1),
            "freshness": freshness,
            "hasFpv": bool(has_fpv),
            "fpvUpdatedMs": fpv_updated_ms,
            "headPos": [round(c, 3) for c in self.head_pos],
            "headRot": [round(c, 4) for c in self.head_rot],
            **self.combat_snapshot(now),
            "chestPos": [round(self.head_pos[0], 3), round(max(0.55, self.head_pos[1] - 0.36), 3), round(self.head_pos[2], 3)],
            "rightHandPos": [point / 100.0 for point in self.hand_wire[:3]],
            "rightHandRot": sanitize_quat(tuple(point / 32767.0 for point in self.hand_wire[3:7])),
            "rightHandTracked": bool(self.hand_wire[10]),
            "chargeRatio": self.hand_wire[7] if self.alive and not self.shield_active else 0,
            "firePulse": self.fire_pulse,
            "shieldActive": self.shield_active,
            "shieldPos": [round(c, 3) for c in self.shield_pos],
            "shieldRot": [round(c, 4) for c in self.shield_rot],
        }


@dataclass
class DeviceInfo:
    client_id: str
    ip: str
    name: str
    device: str
    app_state: str
    room_code: str
    petals: int
    max_petals: int
    shield_hp: int
    max_shield_hp: int
    anchor_located: bool
    fps: float
    mode: str
    role: str
    last_seen: float = field(default_factory=time.monotonic)
    udp_addr: Optional[Tuple[str, int]] = None
    rtt_ms: float = 0.0
    wifi_freq_mhz: int = 0
    wifi_rssi: int = 0
    wifi_link_mbps: int = 0
    wifi_std: int = 0
    director_join_token: str = ""
    director_join_ready: bool = False

    def to_dict(
        self,
        now: float,
        has_fpv: bool,
        fpv_updated_ms: float,
        cast_url: str = "",
        rtmp_url: str = "",
        fpv_source: str = "",
        cast_bridge_active: bool = False,
        whep_url: str = "",
        cast_mode: str = "",
    ) -> Dict[str, Any]:
        return {
            "id": self.client_id,
            "ip": self.ip,
            "name": self.name,
            "device": self.device,
            "appState": self.app_state,
            "roomCode": self.room_code,
            "petals": self.petals,
            "maxPetals": self.max_petals,
            "shieldHp": self.shield_hp,
            "maxShieldHp": self.max_shield_hp,
            "anchorLocated": self.anchor_located,
            "fps": self.fps,
            "mode": self.mode,
            "role": self.role,
            "lastSeenMs": round(max(0.0, (now - self.last_seen) * 1000.0), 1),
            "rttMs": round(self.rtt_ms, 1),
            "wifiFreqMhz": int(self.wifi_freq_mhz),
            "wifiBand": _classify_wifi_band(self.wifi_freq_mhz),
            "wifiRssi": int(self.wifi_rssi),
            "wifiLinkMbps": int(self.wifi_link_mbps),
            "wifiStd": int(self.wifi_std),
            "wifiStdLabel": _classify_wifi_std(self.wifi_std),
            "hasFpv": bool(has_fpv or whep_url),
            "fpvUpdatedMs": fpv_updated_ms,
            "fpvSource": fpv_source or ("webrtc" if whep_url else ""),
            "castUrl": cast_url,
            "rtmpUrl": rtmp_url,
            "castBridgeActive": bool(cast_bridge_active),
            "whepUrl": whep_url,
            "castMode": cast_mode,
            "directorJoinSupported": bool(self.director_join_token),
            "directorJoinReady": self.director_join_ready,
        }


@dataclass
class DirectorJoin:
    request_id: str
    room: str
    room_ref: "ArenaRoom"
    team: Optional[int]
    device_token: str
    deadline: float
    status: str = "pending"
    error: str = ""

    def to_dict(self) -> Dict[str, Any]:
        return {"room": self.room, "team": self.team, "status": self.status, "error": self.error}


@dataclass
class FpvSlot:
    cond: threading.Condition
    frame: Optional[bytes] = None
    seq: int = 0
    updated_at: float = 0.0
    retired: bool = False
    source: str = "unity"
    cast_updated_at: float = 0.0


class _PicoSystemCastClient:
    """Talks to the cast web service that PICO 4 consumer headsets expose on port 3342.

    The headset serves a browser page at /cast and an HTTP-FLV stream at /test.flv.
    That page drives a tiny control API (cast_status / cast_initiative / cast_succeeded /
    cast_termination) which we call directly, so no browser window and no
    screen-share picker is needed on the referee PC.
    """

    def __init__(self, host: str, port: int = PICO_SYSTEM_CAST_PORT) -> None:
        self.host = host
        self.port = int(port)
        self.device_name = ""
        self._stream_connection: Optional[http.client.HTTPConnection] = None

    @property
    def base_url(self) -> str:
        return f"http://{self.host}:{self.port}"

    @property
    def cast_url(self) -> str:
        return f"{self.base_url}/cast"

    @property
    def stream_url(self) -> str:
        return f"{self.base_url}/test.flv"

    def _post(self, path: str, timeout: float) -> Optional[Dict[str, Any]]:
        payload = {"deviceName": self.device_name} if self.device_name else {}
        conn = http.client.HTTPConnection(self.host, self.port, timeout=timeout)
        try:
            conn.request("POST", path, json.dumps(payload), {
                "Content-Type": "application/json", "Referer": self.cast_url,
                "Origin": self.base_url,
            })
            with conn.getresponse() as response:
                if response.status != 200:
                    return None
                raw = response.read(65536)
        except (http.client.HTTPException, OSError, ValueError):
            return None
        finally:
            conn.close()
        try:
            body = json.loads(raw.decode("utf-8", "replace"))
        except ValueError:
            return {}
        return body if isinstance(body, dict) else {}

    @staticmethod
    def _ok(body: Optional[Dict[str, Any]]) -> bool:
        if not body:
            return False
        return str(body.get("code", 0)).strip() == "0"

    def status(self) -> Optional[Dict[str, Any]]:
        """Probe the cast service; returns reported device info or None when unavailable."""
        body = self._post("/api/cast_status", PICO_SYSTEM_CAST_PROBE_TIMEOUT_SEC)
        if body is None or not self._ok(body):
            return None
        data = body.get("data")
        if isinstance(data, dict):
            self.device_name = str(data.get("device_name", ""))[:64]
            return data
        return {}

    def initiate(self) -> Tuple[bool, str]:
        """Ask the headset to start casting; blocks until the wearer allows it."""
        body = self._post("/api/cast_initiative", PICO_SYSTEM_CAST_CONSENT_TIMEOUT_SEC)
        if body is None:
            return False, "头显无响应，请确认头显已唤醒并已开启「投至浏览器」"
        if self._ok(body):
            return True, ""
        reason = str(body.get("message", "")).strip()
        if reason == "somebody playing":
            return False, "头显里上一路投屏还没结束，请在头显内点「结束投屏」后重试"
        return False, (f"头显拒绝投屏：{reason}" if reason else "头显拒绝投屏")

    def open_stream(self) -> Optional[http.client.HTTPResponse]:
        """Keep the successful GET. Closing a probe can end the only authorized viewer."""
        conn = http.client.HTTPConnection(self.host, self.port, timeout=PICO_SYSTEM_CAST_PROBE_TIMEOUT_SEC)
        response = None
        try:
            conn.request("GET", "/test.flv", headers={"Referer": self.cast_url, "Connection": "close"})
            # HTTP/1.0 and Connection: close detach the socket in getresponse().
            # Keep the short timeout only for the probe, not for the whole match.
            stream_socket = conn.sock
            response = conn.getresponse()
            if response.status == 200 and response.read(3) == b"FLV":
                if stream_socket is not None:
                    stream_socket.settimeout(PICO_SYSTEM_CAST_STALL_SEC)
                self._stream_connection = conn
                stream, response = response, None
                return stream
        except (http.client.HTTPException, OSError, ValueError):
            pass
        finally:
            if response is not None:
                response.close()
            if self._stream_connection is not conn:
                conn.close()
        return None

    def close_stream(self) -> None:
        if self._stream_connection:
            self._stream_connection.close()
            self._stream_connection = None

    def succeeded(self) -> None:
        self._post("/api/cast_succeeded", 2.0)

    def terminate(self) -> None:
        self._post("/api/cast_termination", 4.0)


class _PicoSystemCastSession:
    """One request per session, one live HTTP reader, no competing ffmpeg probe."""

    def __init__(self, server: "ArenaServer", cid: str, client: _PicoSystemCastClient,
                 stream: Optional[http.client.HTTPResponse]) -> None:
        self._server = server
        self.cid = cid
        self.client = client
        self.session_id = uuid.uuid4().hex
        self.attached = self.consent_ok = stream is not None
        self.failed = False
        self.error = ""
        self.last_touch = time.monotonic()
        self._stop = threading.Event()
        self._thread = threading.Thread(target=self._run, args=(stream,),
                                        name=f"picocast-session-{cid}", daemon=True)

    @property
    def alive(self) -> bool:
        return self._thread.is_alive()

    def start(self) -> None:
        self._thread.start()

    def touch(self) -> None:
        self.last_touch = time.monotonic()

    def stop(self) -> None:
        self._stop.set()

    def _run(self, stream: Optional[http.client.HTTPResponse]) -> None:
        server = self._server
        owned = False
        worker = None
        try:
            if stream is None:
                owned, self.error = self.client.initiate()
                if self._stop.is_set():
                    return
                self.consent_ok = owned
                if not owned:
                    server._record_system_cast_failure(self.cid, self.error)
                    server.log(f"[PICO-CAST] {self.cid}: {self.error}")
                # No second prompt. A wearer can also start a cast on the headset.
                deadline = time.monotonic() + PICO_SYSTEM_CAST_ATTACH_WINDOW_SEC
                while not self._stop.is_set() and time.monotonic() < deadline:
                    stream = self.client.open_stream()
                    if stream is not None:
                        break
                    self._stop.wait(0.25 if owned else 1.0)
                if stream is None:
                    self.error = self.error or "头显已授权，但未收到 FLV 视频流"
                    return

            self.touch()
            self.attached = not owned
            self.consent_ok = True
            self.error = ""
            server._clear_system_cast_failure(self.cid)
            with server._cast_lock:
                if self._stop.is_set() or server._system_casts.get(self.cid) is not self:
                    return
                worker = _PicoCastBridgeWorker(server, self.cid, self.client.stream_url, stream)
                stream = None  # ownership transferred
                server._cast_workers[self.cid] = worker
            server.log(f"[PICO-CAST] {self.cid}: FLV header received, waiting for JPEG")
            started = time.monotonic()
            reported = False
            while not self._stop.wait(0.1):
                now = time.monotonic()
                if worker.last_frame_at and not reported:
                    reported = True
                    server.log(f"[PICO-CAST] {self.cid}: first JPEG in {now - started:.2f}s")
                    self.client.succeeded()
                if not worker.alive or now - (worker.last_frame_at or started) > PICO_SYSTEM_CAST_STALL_SEC:
                    self.error = worker.input_error or ("头显视频流中断" if reported else "收到 FLV 但未解出首帧，请检查 FFmpeg")
                    server.log(f"[PICO-CAST] {self.cid}: {self.error} "
                               f"(FLV bytes={worker.input_bytes}, JPEG frames={worker.frame_count})")
                    break
                if now - self.last_touch > PICO_SYSTEM_CAST_SESSION_IDLE_SEC:
                    if server._get_fpv_demand(self.cid, now)[0] == 0:
                        break
                    self.touch()
                with server._cast_lock:
                    info = server._cast_info.get(self.cid)
                    if info and info.get("streamUrl") == self.client.stream_url:
                        info["updatedAt"] = now
        finally:
            if stream is not None:
                stream.close()
            if worker is not None:
                worker.stop()
            self.client.close_stream()
            if owned:
                self.client.terminate()
            self.failed = bool(self.error)
            if not self._stop.is_set():
                server._drop_system_cast(self.cid, self, self.error)


class _PicoCastBridgeWorker:
    """Pulls a PICO Cast RTMP/RTSP/HTTP-FLV stream via ffmpeg and feeds JPEG frames into ArenaServer."""

    def __init__(self, server: "ArenaServer", cid: str, stream_url: str,
                 stream: Optional[http.client.HTTPResponse] = None) -> None:
        self._stream = stream
        self._server = server
        self.cid = cid
        self.stream_url = stream_url
        self._stop = threading.Event()
        self._proc: Optional[subprocess.Popen[bytes]] = None
        self._proc_lock = threading.Lock()
        self.last_frame_at: float = 0.0
        self.frame_count = 0
        self.input_bytes = 0
        self.input_error = ""
        self._thread = threading.Thread(
            target=self._run, name=f"picocast-bridge-{cid}", daemon=True
        )
        self._thread.start()

    @property
    def alive(self) -> bool:
        return self._thread.is_alive()

    def _pump(self, proc: subprocess.Popen[bytes]) -> None:
        assert self._stream is not None and proc.stdin is not None
        try:
            with self._stream, proc.stdin as pipe:
                pipe.write(b"FLV")  # signature consumed by open_stream
                self.input_bytes = 3
                while not self._stop.is_set():
                    try:
                        data = self._stream.read1(65536)
                    except TimeoutError:
                        self.input_error = "头显视频读取超时"
                        break
                    except (OSError, http.client.HTTPException) as exc:
                        self.input_error = f"头显视频读取中断 ({type(exc).__name__})"
                        break
                    if not data:
                        self.input_error = "头显已关闭视频流"
                        break
                    self.input_bytes += len(data)
                    pipe.write(data)
                    pipe.flush()
        except (OSError, ValueError, http.client.HTTPException):
            pass

    def is_live(self, now: float) -> bool:
        return self.last_frame_at > 0.0 and (now - self.last_frame_at) <= 3.5

    def stop(self) -> None:
        self._stop.set()
        with self._proc_lock:
            proc = self._proc
            self._proc = None
        if proc is not None:
            try:
                proc.terminate()
                proc.wait(timeout=1.0)
            except Exception:
                try:
                    proc.kill()
                except Exception:
                    pass

    def _drain_stderr(self, proc: subprocess.Popen[bytes]) -> None:
        """Log the first ffmpeg complaint per attempt: silent failures hid decode issues."""
        if proc.stderr is None:
            return
        logged = 0
        try:
            for raw in proc.stderr:
                if logged >= 2 or self._stop.is_set():
                    continue
                line = raw.decode("utf-8", "replace").strip()
                if not line:
                    continue
                logged += 1
                self._server.log(f"[PICO-CAST] {self.cid}: ffmpeg {line[:160]}")
        except (OSError, ValueError):
            pass

    def _run(self) -> None:
        ffmpeg_bin = shutil.which("ffmpeg")
        if not ffmpeg_bin or self._stop.is_set():
            if self._stream is not None:
                self._stream.close()
            return
        while not self._stop.is_set():
            pull_http = self.stream_url.lower().startswith(("http://", "https://"))
            cmd = [ffmpeg_bin, "-nostdin", "-loglevel", "error", "-flags", "low_delay"]
            if pull_http:
                # nobuffer discards the IDR consumed during stream probing.
                cmd += ["-threads", "1", "-f", "flv", "-analyzeduration", "1", "-probesize", "32768"]
            else:
                cmd += ["-fflags", "nobuffer", "-avioflags", "direct",
                        "-probesize", "32768", "-analyzeduration", "0"]
            cmd += [
                "-i", "pipe:0" if self._stream is not None else self.stream_url,
                "-map", "0:v:0", "-an",
                # Cap work without duplicating a stale frame across timestamp gaps.
                "-vf", "select='isnan(prev_selected_t)+gte(t-prev_selected_t,0.08)',"
                       "scale=640:360:force_original_aspect_ratio=decrease:out_range=full",
                "-pix_fmt", "yuvj420p", "-threads", "1", "-fps_mode", "passthrough",
                "-q:v",
                "6",
                "-f",
                "image2pipe",
                "-vcodec",
                "mjpeg",
                "-",
            ]
            proc: Optional[subprocess.Popen[bytes]] = None
            try:
                proc = subprocess.Popen(
                    cmd,
                    stdout=subprocess.PIPE,
                    stderr=subprocess.PIPE,
                    stdin=subprocess.PIPE if self._stream is not None else subprocess.DEVNULL,
                )
                if self._stream is not None:
                    threading.Thread(target=self._pump, args=(proc,),
                                     name=f"picocast-feed-{self.cid}", daemon=True).start()
                with self._proc_lock:
                    if self._stop.is_set():
                        proc.terminate()
                        return
                    self._proc = proc
                if proc.stderr is not None:
                    threading.Thread(
                        target=self._drain_stderr,
                        args=(proc,),
                        name=f"picocast-stderr-{self.cid}",
                        daemon=True,
                    ).start()
                assert proc.stdout is not None
                buf = bytearray()
                while not self._stop.is_set():
                    chunk = proc.stdout.read1(16384)
                    if not chunk:
                        break
                    buf.extend(chunk)
                    while True:
                        soi = buf.find(b"\xff\xd8")
                        if soi < 0:
                            if len(buf) > 2:
                                del buf[:-2]
                            break
                        if soi > 0:
                            del buf[:soi]
                        eoi = buf.find(b"\xff\xd9", 2)
                        if eoi < 0:
                            if len(buf) > MAX_FPV_BYTES * 2:
                                buf.clear()
                            break
                        jpg = bytes(buf[: eoi + 2])
                        del buf[: eoi + 2]
                        if not self._stop.is_set() and 4 <= len(jpg) <= MAX_FPV_BYTES:
                            self.frame_count += 1
                            self.last_frame_at = time.monotonic()
                            self._server._store_fpv_frame(self.cid, jpg, source="cast")
            except (OSError, ValueError) as exc:
                if proc is None and self._stream is not None:
                    self._stream.close()
                self._server.log(f"[PICO-CAST] {self.cid}: ffmpeg {type(exc).__name__}")
            finally:
                with self._proc_lock:
                    if self._proc is proc:
                        self._proc = None
                if proc is not None:
                    try:
                        proc.terminate()
                        proc.wait(timeout=0.5)
                    except Exception:
                        try:
                            proc.kill()
                        except Exception:
                            pass
                    for pipe in (proc.stdout, proc.stderr):
                        if pipe is not None:
                            pipe.close()
            if self._stream is not None or self._stop.wait(0.5):
                break


class _MediaMtxManager:
    """Manages an embedded MediaMTX process for zero-transcoding RTMP/RTSP/SRT -> WebRTC (WHEP)."""

    def __init__(
        self,
        log_fn: Callable[[str], None],
        lan_ips: List[str],
        binary_path: Optional[str] = None,
        api_port: int = DEFAULT_MEDIAMTX_API_PORT,
        webrtc_port: int = DEFAULT_MEDIAMTX_WEBRTC_PORT,
        webrtc_udp_port: int = DEFAULT_MEDIAMTX_WEBRTC_UDP_PORT,
        rtmp_port: int = DEFAULT_MEDIAMTX_RTMP_PORT,
        rtsp_port: int = DEFAULT_MEDIAMTX_RTSP_PORT,
        srt_port: int = DEFAULT_MEDIAMTX_SRT_PORT,
        allow_port_fallback: bool = True,
    ) -> None:
        self._log = log_fn
        self._lan_ips = list(lan_ips)
        self._explicit_binary = binary_path or ""
        self._req_api_port = api_port
        self._req_webrtc_port = webrtc_port
        self._req_webrtc_udp_port = webrtc_udp_port
        self._req_rtmp_port = rtmp_port
        self._req_rtsp_port = rtsp_port
        self._req_srt_port = srt_port
        self._allow_port_fallback = allow_port_fallback

        self.api_port = 0
        self.webrtc_port = 0
        self.webrtc_udp_port = 0
        self.webrtc_tcp_port = 0
        self.rtmp_port = 0
        self.rtsp_port = 0
        self.rtp_port = 0
        self.rtcp_port = 0
        self.srt_port = 0
        self.version = ""
        self.binary = ""
        self.ready = False

        self._lock = threading.Lock()
        self._proc: Optional[subprocess.Popen[bytes]] = None
        self._tmpdir: Optional[tempfile.TemporaryDirectory[str]] = None
        self._paths: Dict[str, str] = {}
        self._sideline_source = ""
        # Always bypass system HTTP proxy when calling local MediaMTX API/WHEP endpoints
        self._opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))

    @classmethod
    def find_binary(cls, explicit_path: str = "") -> str:
        candidates: List[str] = []
        if explicit_path:
            candidates.append(explicit_path)
        env_bin = os.getenv("PICOARENA_MEDIAMTX_BIN", "").strip()
        if env_bin:
            candidates.append(env_bin)
        exe_name = "mediamtx.exe" if os.name == "nt" else "mediamtx"
        here = Path(__file__).resolve().parent
        candidates.append(str(here / "bin" / exe_name))
        candidates.append(str(here.parent / "Server" / "bin" / exe_name))
        for cand in candidates:
            if cand and Path(cand).is_file():
                return str(Path(cand).resolve())
        found = shutil.which("mediamtx")
        return found or ""

    def start(self) -> bool:
        bin_path = self.find_binary(self._explicit_binary)
        if not bin_path:
            self._log("MediaMTX binary not found (run Server/install_mediamtx.sh to enable zero-transcoding WebRTC)")
            return False

        self.binary = bin_path
        try:
            ver_out = subprocess.check_output([bin_path, "--version"], timeout=3.0, stderr=subprocess.STDOUT)
            self.version = ver_out.decode("utf-8", errors="ignore").strip()[:32]
        except Exception:
            self.version = "unknown"

        try:
            self.api_port = _allocate_local_port(self._req_api_port, socket.SOCK_STREAM, self._allow_port_fallback)
            self.webrtc_port = _allocate_local_port(self._req_webrtc_port, socket.SOCK_STREAM, self._allow_port_fallback)
            self.webrtc_udp_port = _allocate_local_port(self._req_webrtc_udp_port, socket.SOCK_DGRAM, self._allow_port_fallback)
            self.webrtc_tcp_port = _allocate_local_port(self._req_webrtc_udp_port, socket.SOCK_STREAM, self._allow_port_fallback)
            self.rtmp_port = _allocate_local_port(self._req_rtmp_port, socket.SOCK_STREAM, self._allow_port_fallback)
            self.rtsp_port = _allocate_local_port(self._req_rtsp_port, socket.SOCK_STREAM, self._allow_port_fallback)
            pref_rtp = 0 if self._req_rtsp_port == 0 else 8000
            self.rtp_port, self.rtcp_port = _allocate_rtp_rtcp_pair(pref_rtp, self._allow_port_fallback)
            self.srt_port = _allocate_local_port(self._req_srt_port, socket.SOCK_DGRAM, self._allow_port_fallback)
        except OSError as exc:
            self._log(f"MediaMTX port allocation failed: {exc}")
            return False

        self._tmpdir = tempfile.TemporaryDirectory(prefix="picoarena-mtx-")
        cfg_path = Path(self._tmpdir.name) / "mediamtx.yml"
        extra_hosts = [ip for ip in self._lan_ips if ip and ip != "127.0.0.1"][:4]
        hosts_yaml = ", ".join(f'"{ip}"' for ip in extra_hosts)
        cfg_text = (
            "logLevel: warn\n"
            "api: yes\n"
            f"apiAddress: 127.0.0.1:{self.api_port}\n"
            "rtsp: yes\n"
            f"rtspAddress: :{self.rtsp_port}\n"
            "rtspTransports: [udp, tcp]\n"
            f"rtpAddress: :{self.rtp_port}\n"
            f"rtcpAddress: :{self.rtcp_port}\n"
            "rtmp: yes\n"
            f"rtmpAddress: :{self.rtmp_port}\n"
            "hls: no\n"
            "moq: no\n"
            "srt: yes\n"
            f"srtAddress: :{self.srt_port}\n"
            "webrtc: yes\n"
            f"webrtcAddress: :{self.webrtc_port}\n"
            "webrtcAllowOrigins: ['*']\n"
            f"webrtcLocalUDPAddress: :{self.webrtc_udp_port}\n"
            f"webrtcLocalTCPAddress: :{self.webrtc_tcp_port}\n"
            f"webrtcAdditionalHosts: [{hosts_yaml}]\n"
            "webrtcICEServers2: []\n"
            "paths:\n"
            "  all_others:\n"
        )
        cfg_path.write_text(cfg_text, encoding="utf-8")

        try:
            proc = subprocess.Popen(
                [bin_path, str(cfg_path)],
                cwd=self._tmpdir.name,
                stdin=subprocess.DEVNULL,
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
            )
            self._proc = proc
        except Exception as exc:
            self._log(f"MediaMTX failed to start: {exc}")
            self.stop()
            return False

        deadline = time.monotonic() + 4.0
        while time.monotonic() < deadline:
            if proc.poll() is not None:
                self._log(f"MediaMTX exited early with code {proc.returncode}")
                self.stop()
                return False
            try:
                req = urllib.request.Request(f"http://127.0.0.1:{self.api_port}/v3/paths/list", method="GET")
                with self._opener.open(req, timeout=0.6) as resp:
                    if resp.status == 200:
                        self.ready = True
                        return True
            except Exception:
                time.sleep(0.1)

        self._log("MediaMTX API timed out during startup")
        self.stop()
        return False

    def is_running(self) -> bool:
        proc = self._proc
        return bool(self.ready and proc is not None and proc.poll() is None)

    def _api_json(self, method: str, path: str, payload: Optional[Dict[str, Any]] = None) -> Tuple[int, bytes]:
        url = f"http://127.0.0.1:{self.api_port}{path}"
        data = json.dumps(payload).encode("utf-8") if payload is not None else None
        headers = {"Content-Type": "application/json"} if data is not None else {}
        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with self._opener.open(req, timeout=2.5) as resp:
                return int(resp.status), resp.read()
        except urllib.error.HTTPError as exc:
            try:
                err_body = exc.read()
            except Exception:
                err_body = b""
            finally:
                try:
                    exc.close()
                except Exception:
                    pass
            return int(exc.code), err_body
        except Exception:
            return 0, b""

    def upsert_pull_path(
        self,
        path_name: str,
        source_url: str,
        on_demand: bool = True,
        close_after: str = "8s",
    ) -> bool:
        if not self.is_running() or not MEDIAMTX_PATH_RE.match(path_name):
            return False
        with self._lock:
            if self._paths.get(path_name) == source_url:
                return True
        cfg = {
            "source": source_url,
            "sourceOnDemand": bool(on_demand),
            "sourceOnDemandStartTimeout": "10s",
            "sourceOnDemandCloseAfter": close_after,
        }
        status, _ = self._api_json("PATCH", f"/v3/config/paths/patch/{path_name}", cfg)
        if status == 404:
            status, _ = self._api_json("POST", f"/v3/config/paths/add/{path_name}", cfg)
        if 200 <= status < 300:
            with self._lock:
                self._paths[path_name] = source_url
                if path_name == "sideline":
                    self._sideline_source = source_url
            return True
        return False

    def remove_path(self, path_name: str) -> None:
        if not MEDIAMTX_PATH_RE.match(path_name):
            return
        with self._lock:
            had = self._paths.pop(path_name, None) is not None
            if path_name == "sideline":
                self._sideline_source = ""
        if had and self.is_running():
            self._api_json("DELETE", f"/v3/config/paths/delete/{path_name}")

    def has_path(self, path_name: str) -> bool:
        if not self.is_running():
            return False
        with self._lock:
            return path_name in self._paths

    def proxy_whep(
        self,
        method: str,
        upstream_path: str,
        body: bytes = b"",
        content_type: str = "",
        if_match: str = "",
    ) -> Tuple[int, Dict[str, str], bytes]:
        if not self.is_running():
            return int(HTTPStatus.SERVICE_UNAVAILABLE), {}, b"MediaMTX unavailable"
        url = f"http://127.0.0.1:{self.webrtc_port}{upstream_path}"
        headers: Dict[str, str] = {}
        if content_type:
            headers["Content-Type"] = content_type
        if if_match:
            headers["If-Match"] = if_match
        req = urllib.request.Request(
            url,
            data=(body if method in ("POST", "PATCH", "PUT") else None),
            headers=headers,
            method=method,
        )
        try:
            with self._opener.open(req, timeout=8.0) as resp:
                resp_headers = {k.lower(): v for k, v in resp.headers.items()}
                return int(resp.status), resp_headers, resp.read()
        except urllib.error.HTTPError as exc:
            try:
                err_body = exc.read()
            except Exception:
                err_body = b""
            resp_headers = {k.lower(): v for k, v in (exc.headers.items() if exc.headers else [])}
            try:
                exc.close()
            except Exception:
                pass
            return int(exc.code), resp_headers, err_body
        except Exception as exc:
            return int(HTTPStatus.BAD_GATEWAY), {}, str(exc).encode("utf-8", errors="ignore")

    def get_status(self) -> Dict[str, Any]:
        running = self.is_running()
        with self._lock:
            path_count = len(self._paths)
            sideline_src = self._sideline_source
        return {
            "ready": running,
            "engine": "mediamtx" if running else "fallback",
            "version": self.version if running else "",
            "webrtcPort": self.webrtc_port if running else 0,
            "webrtcUdpPort": self.webrtc_udp_port if running else 0,
            "rtmpPort": self.rtmp_port if running else 0,
            "rtspPort": self.rtsp_port if running else 0,
            "srtPort": self.srt_port if running else 0,
            "managedPaths": path_count if running else 0,
            "sidelineSource": sideline_src if running else "",
            "sidelineWhepUrl": "/api/whep/sideline" if running else "",
        }

    def stop(self) -> None:
        self.ready = False
        proc = self._proc
        self._proc = None
        if proc is not None:
            try:
                proc.terminate()
                proc.wait(timeout=2.0)
            except Exception:
                try:
                    proc.kill()
                    proc.wait(timeout=1.0)
                except Exception:
                    pass
        with self._lock:
            self._paths.clear()
            self._sideline_source = ""
        if self._tmpdir is not None:
            try:
                self._tmpdir.cleanup()
            except Exception:
                pass
            self._tmpdir = None


@dataclass
class EnergyOrb:
    orb_id: int
    owner_id: str
    owner_slot: int
    team: int
    charged: bool
    pos: List[float]
    direction: List[float]
    speed: float
    from_bot: bool = False
    lag_comp_sec: float = 0.0
    age: float = 0.0
    ttl: float = ORB_TTL_SEC
    radius: float = NORMAL_ORB_RADIUS_M
    damage: int = 1
    trail: Deque[List[float]] = field(default_factory=lambda: collections.deque(maxlen=12))

    def to_dict(self) -> Dict[str, Any]:
        return {
            "id": self.orb_id,
            "team": self.team,
            "charged": self.charged,
            "pos": [round(c, 3) for c in self.pos],
            "dir": [round(c, 3) for c in self.direction],
            "trail": [[round(c, 3) for c in pt] for pt in self.trail],
            "age": round(self.age, 3),
            "radius": self.radius,
        }


@dataclass
class ImpactEffect:
    effect_id: int
    pos: List[float]
    kind: str   # "hit", "ko", "shield"
    team: int
    age: float = 0.0
    ttl: float = 0.55
    incoming: Tuple[Tuple[float, ...], ...] = ()

    def to_dict(self) -> Dict[str, Any]:
        return {
            "id": self.effect_id,
            **({"incoming": self.incoming} if self.incoming else {}),
            "pos": [round(c, 3) for c in self.pos],
            "kind": self.kind,
            "team": self.team,
            "age": round(self.age, 3),
            "ttl": round(self.ttl, 3),
        }


def default_spawn_pose(team: int, slot: int, court: Optional[Tuple[float, float]] = None) -> Tuple[List[float], List[float]]:
    """Return the slot's head pose, matching OnlineSpawnPosition in ArenaPractice."""
    lane = slot % 3
    x = (0.0, -1.45, 1.45)[lane]
    depth = 2.2 if lane == 0 else 1.8
    if court is not None:
        x *= court[0] / 5.8
        depth *= court[1] / 6.3
    z = COURT_MID_Z + (depth if team == TEAM_RED else -depth)
    yaw = math.pi if team == TEAM_RED else 0.0
    return [x, 1.62, z], quat_from_yaw_pitch(yaw, 0.0)


def box_profile(raw):
    """Distances in metres relative to the midpoint of the two tracked grips."""
    if not isinstance(raw, dict) or raw.get("face") not in ("plain","back", "top"):
        raise ValueError("请选择白盒、盒背竖贴或盒盖平贴")
    result = {"face":raw["face"]}
    if raw["face"]=="plain":
        for key in ("width","depth"):
            v=raw.get(key)
            if type(v) not in (float,int) or not .08<=v<=1.5:
                raise ValueError("请填写合盖后盒子的实测宽度和深度")
            result[key]=round(v,4)
        result["measureFloor"]=True
    elif raw.get("measureFloor") is True:
        result["measureFloor"]=True
    for key,lo,hi in (("height",.05,2.5), ("right",-.6,.6), ("forward",-.6,.6),
                      ("gripHeight",0,2.5), ("x",-10,10), ("z",-10,10)):
        value=raw.get(key,0)
        if type(value) not in (float,int) or not lo <= value <= hi:
            raise ValueError("盒子高度、偏移或中心位置超出范围")
        result[key]=round(value,4)
    if raw["face"]=="plain":
        if result["height"]>=min(result["depth"],result["width"]) or abs(result["width"]-result["depth"])<.02:
            raise ValueError("白盒应平放，高度最短，宽和深至少相差 2 厘米")
        if abs(result["right"])>result["width"]/2 or abs(result["forward"])>result["depth"]/2:
            raise ValueError("双柄中点须位于盒子内")
    rev=raw.get("rev",1)
    if type(rev) is not int or not 1<=rev<2147483647:
        raise ValueError("无效场地版本")
    return {**result,"rev":rev}


class ArenaRoom:
    def __init__(self, code: str, rules: Optional[RoomRules] = None) -> None:
        self.code = code
        self.rules = rules or RoomRules()
        self.combat_v4 = False
        self.bot_training = False
        self.state = STATE_WAITING
        self.anchor_id = ""
        self.court_size: Optional[Tuple[float, float]] = None
        self.court_source = ""
        self.touch_court = False
        self.box = None
        self.camera_pin = ""
        self.mobile_frame = None
        self.manual_offsets: Dict[str, Tuple[Tuple[float, float, float], int, Tuple[float, ...]]] = {}
        # A client ID lasts one process. Only a recovered survey can identify its corrections after restart.
        self.sample_offsets: Dict[str, Tuple[Tuple[float, float, float], int, Tuple[float, ...]]] = {}
        self.manual_confirmations: Dict[str, Tuple[int, str]] = {}
        self.sideline_scan: Optional[SidelineRoomScan] = None
        self.paused_from = STATE_WAITING
        self.paused_at = 0.0
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.overtime = False
        self.decisive_ko = False
        self.decisive_orb: Optional[Dict[str, Any]] = None
        self.tactical_events: Deque[Dict[str, Any]] = collections.deque(maxlen=8)
        self._event_serial = 0
        self._snapshot_serial = 0

        self.crew_calls = {}  # team -> (serial, sender, expiry)
        self.crew_seq = 0
        self.players: Dict[str, PlayerState] = {}
        self.orbs: List[EnergyOrb] = []
        self.impacts: List[ImpactEffect] = []
        self.events: Deque[Dict[str, Any]] = collections.deque(maxlen=12)

        self._next_orb_id = 1
        self._next_effect_id = 1
        self._bot_counter = 1
        self._seen_fire: Deque[Tuple[str, int]] = collections.deque(maxlen=512)
        self._seen_fire_set: set[Tuple[str, int]] = set()
        self._seen_hit: Deque[Tuple[str, str, int]] = collections.deque(maxlen=512)
        self._seen_hit_set: set[Tuple[str, str, int]] = set()
        self.kicked_until: Dict[str, float] = {}
        self.created_at = time.monotonic()
        self.last_batch_refresh_at: float = 0.0

    def configure_build(self, player: PlayerState, reset: bool = False) -> None:
        player.effective_build = 3 if self.rules.standard_mode else player.build
        capacity = min(6, self.rules.shield_hp + (2 if self.combat_v4 and player.effective_build == 2 else 0))
        if reset:
            player.reset_defense(capacity)
        else:
            if player.max_shield_hp != capacity:
                player.shield_revision += 1
            player.max_shield_hp = capacity
            player.shield_hp = min(player.shield_hp, capacity)

    def has_pico_players(self) -> bool:
        return any((not p.is_bot) and p.device == "PICO" for p in self.players.values())

    def anchor_owner_id(self) -> str:
        return next(
            (p.client_id for p in self.players.values() if p.device == "PICO" and not p.is_bot),
            "",
        )

    def court_contains(self, position: List[float]) -> bool:
        return self.court_size is None or (
            abs(position[0]) <= self.court_size[0] / 2
            and abs(position[2] - COURT_MID_Z) <= self.court_size[1] / 2
        )

    def accept_court_measurement(self, body: Dict[str, Any], *,
                                 player: Optional[PlayerState] = None) -> bool:
        width, length = body.get("courtWidth"), body.get("courtLength")
        if type(width) not in (float, int) or type(length) not in (float, int):
            return False
        if not (2.0 <= width <= 20.0 and 3.0 <= length <= 20.0):
            return False
        size = (width, length)
        if self.touch_court:
            if not self.court_size or any(abs(v-ref) > .001 for v,ref in zip(size,self.court_size)):
                return False
            if player is not None:
                if not re.fullmatch(r"[0-9a-f]{32}", str(body.get("courtSampleId", ""))):
                    return False
                player.measured_court = self.court_size
            return True
        if self.state != STATE_WAITING:
            # Freeze the playing area during a match, including pauses.
            return self.court_size is not None and all(
                abs(v - ref) <= LIVE_COURT_TOLERANCE + 1e-6 for v, ref in zip(size, self.court_size))

        if player is not None:
            # A saved size has no live owner. The first valid report replaces it.
            # Later heartbeats from other headsets must never alternate the bounds.
            source = self.players.get(self.court_source)
            sample = body.get("courtSampleId")
            resurvey = (sample != player.last_valid_sample if sample else player.measured_court != size)
            resurvey = player.measured_court is not None and resurvey
            player.measured_court = size
            if source is not None and source is not player and source.tracking and not resurvey:
                return True
            self.court_source = player.client_id

        if self.court_size != size:
            self.court_size = size
            if player is not None:
                self.push_event(f"四角实测场地尺寸已更新为 {width:.2f} × {length:.2f} 米", "info", actor=player)
        return True

    def live_court_conflict(self, now: float) -> bool:
        if not self.anchor_id.startswith("manual:"):
            return False
        sizes = [p.measured_court for p in self.players.values()
                 if p.device == "PICO" and not p.is_bot and p.measured_court is not None
                 and p.is_located(self.anchor_id, now)]
        return any(max(axis) - min(axis) > LIVE_COURT_TOLERANCE + 1e-6 for axis in zip(*sizes))

    def ready_to_play(self, now: float) -> bool:
        if self.anchor_id.startswith("manual:") and (self.court_size is None or not self.players):
            return False
        if self.bot_training and self.has_pico_players() and not self.anchor_id:
            return False
        if not self.players:
            return True
        return (all(p.is_located(self.anchor_id, now) for p in self.players.values())
                and not self.live_court_conflict(now))

    def push_event(self, text: str, kind: str = "info", *, actor: Optional[PlayerState] = None,
                   team: Optional[int] = None) -> None:
        event = {"t": round(time.time(), 2), "kind": kind, "text": text}
        if actor is not None:
            event["actorId"] = actor.client_id
            event["team"] = actor.team
        elif team is not None:
            event["team"] = team
        self.events.append(event)

    @property
    def max_petals(self) -> int:
        return 1 if self.overtime else self.rules.max_petals

    def tactical(self, kind: str, actor: PlayerState, target: Optional[PlayerState], pos: List[float], now: float,
                 *, incoming: Tuple[Tuple[float, ...], ...] = ()) -> None:
        self._event_serial += 1
        self.tactical_events.append({
            "serial": self._event_serial, "kind": kind, "actor": actor.client_id, "target": target.client_id if target else "",
            "team": actor.team, "pos": [round(c, 3) for c in pos],
        })
        label = {"crossfire": "交叉破击", "guardian": "掩护格挡", "overdrive": "OVERDRIVE",
                 "shieldBreak": "破盾", "parry": "完美弹反"}[kind]
        self.push_event(f"{actor.name} · {label}" + (f" · {target.name}" if target else ""), kind, actor=actor)
        if kind in ("crossfire", "guardian", "overdrive"):
            self.add_impact(pos, kind, actor.team, incoming=incoming)

    def crossfire(self, attacker: Optional[PlayerState], victim: PlayerState, direction: List[float],
                  pos: List[float], now: float) -> int:
        if attacker is None or attacker.team == victim.team:
            return 0
        length = math.hypot(direction[0], direction[2])
        if length < 1e-5:
            victim.last_strike = None
            return 0
        x, z = direction[0] / length, direction[2] / length
        prior = victim.last_strike
        victim.last_strike = (attacker.client_id, now, x, z)
        if prior is None or prior[0] == attacker.client_id or now - prior[1] > CROSSFIRE_SEC:
            return 0
        teammate = self.players.get(prior[0])
        if teammate is None or teammate.team != attacker.team or x * prior[2] + z * prior[3] > CROSSFIRE_MAX_DOT + 1e-7:
            return 0
        attacker.gain_energy(15)
        teammate.gain_energy(15)
        self.tactical("crossfire", attacker, victim, pos, now, incoming=((prior[2], 0.0, prior[3]), (x, 0.0, z)))
        return 1

    def begin_overtime(self) -> None:
        self.overtime = True
        self.time_left = OVERTIME_SEC
        self.orbs.clear()
        for p in self.players.values():
            if p.alive:
                p.petals = 1
            p.last_strike = None
        self.push_event("GOLDEN POINT · 20 秒决胜加时", "match")

    def mvp_id(self) -> str:
        if self.state != STATE_SUMMARY or not self.players:
            return ""
        ranks = sorted(self.players.values(), key=lambda p: (-p.ko, -p.hits, -p.breaks, -p.parries - p.saves, p.slot))
        return ranks[0].client_id

    def team_counts(self) -> Tuple[int, int]:
        blue = sum(1 for p in self.players.values() if p.team == TEAM_BLUE)
        red = sum(1 for p in self.players.values() if p.team == TEAM_RED)
        return blue, red

    def find_free_slot(self, team: int) -> Optional[int]:
        used = {p.slot for p in self.players.values()}
        candidates = (0, 1, 2) if team == TEAM_BLUE else (3, 4, 5)
        for s in candidates:
            if s not in used:
                return s
        return None

    def pick_team_and_slot(self, requested_team: Optional[int]) -> Optional[Tuple[int, int]]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED):
            slot = self.find_free_slot(requested_team)
            if slot is not None:
                return requested_team, slot
            # Requested team is full -> fall back to the other team
            other = 1 - requested_team
            slot = self.find_free_slot(other)
            return (other, slot) if slot is not None else None
        blue, red = self.team_counts()
        pref = TEAM_BLUE if blue <= red else TEAM_RED
        slot = self.find_free_slot(pref)
        if slot is not None:
            return pref, slot
        other = 1 - pref
        slot = self.find_free_slot(other)
        return (other, slot) if slot is not None else None

    def add_or_update_player(
        self,
        client_id: str,
        name: str,
        device: str,
        requested_team: Optional[int],
        addr: Optional[Tuple[str, int]],
        now: float,
        is_bot: bool = False,
    ) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        if not cid:
            return None
        dev = "PC" if str(device or "").upper() == "PC" else "PICO"
        clean_name = (str(name or "").strip() or f"{dev}-{cid[:4]}")[:24]

        existing = self.players.get(cid)
        if existing is not None:
            existing.name = clean_name
            existing.device = dev
            if addr is not None:
                existing.addr = addr
            existing.last_seen = now
            existing.last_pose_seq = -1
            existing.last_pose_at = 0.0
            if not isinstance(requested_team, bool) and requested_team in (TEAM_BLUE, TEAM_RED) and requested_team != existing.team:
                new_slot = self.find_free_slot(requested_team)
                if new_slot is not None:
                    existing.team = requested_team
                    existing.slot = new_slot
            return existing

        picked = self.pick_team_and_slot(requested_team)
        if picked is None:
            return None
        team, slot = picked
        head_pos, head_rot = default_spawn_pose(team, slot, self.court_size)
        player = PlayerState(
            client_id=cid,
            name=clean_name,
            device=dev,
            team=team,
            slot=slot,
            addr=addr,
            is_bot=is_bot,
            petals=self.rules.max_petals,
            ko=0,
            alive=True,
            head_pos=head_pos,
            head_rot=head_rot,
            last_seen=now,
            bot_home_x=head_pos[0],
            bot_home_z=head_pos[2],
            bot_next_fire=now + random.uniform(0.6, 1.8),
        )
        saved_offset = self.manual_offsets.get(cid)
        if saved_offset is not None and dev == "PICO" and not is_bot:
            player.calibration, player.calibration_revision, player.court_corner_offsets = saved_offset
        self.configure_build(player, reset=True)
        self.players[cid] = player
        team_label = "BLUE" if team == TEAM_BLUE else "RED"
        self.push_event(f"{clean_name} ({dev}) joined {team_label} [Slot {slot}]", "join")
        return player

    def remove_player(self, client_id: str) -> Optional[PlayerState]:
        cid = normalize_client_id(client_id)
        player = self.players.pop(cid, None)
        if player is not None:
            if self.court_source == cid:
                self.court_source = ""
                if self.state == STATE_WAITING:
                    for other in self.players.values():
                        if other.tracking and other.measured_court is not None:
                            self.court_source = other.client_id
                            self.court_size = other.measured_court
                            break
            self.push_event(f"{player.name} left room {self.code}", "leave")
        return player

    def switch_team(self, client_id: str, target_team: Optional[int] = None) -> bool:
        cid = normalize_client_id(client_id)
        player = self.players.get(cid)
        if player is None:
            return False
        want = (1 - player.team) if (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)) else int(target_team)
        if want == player.team:
            return True
        new_slot = self.find_free_slot(want)
        if new_slot is None:
            return False
        player.team = want
        player.slot = new_slot
        if player.is_bot or self.state == STATE_WAITING:
            pos, rot = default_spawn_pose(want, new_slot, self.court_size)
            player.head_pos = pos
            player.head_rot = rot
            player.bot_home_x = pos[0]
            player.bot_home_z = pos[2]
        team_label = "BLUE" if want == TEAM_BLUE else "RED"
        self.push_event(f"{player.name} switched to {team_label} [Slot {new_slot}]", "info")
        return True

    def find_player_by_addr(self, addr: Tuple[str, int]) -> Optional[PlayerState]:
        for p in self.players.values():
            if not p.is_bot and p.addr == addr:
                return p
        return None

    def find_player_by_slot(self, slot: int) -> Optional[PlayerState]:
        for p in self.players.values():
            if p.slot == slot:
                return p
        return None

    def clear_client_seq_history(self, client_id: str) -> None:
        cid = normalize_client_id(client_id)
        if not cid:
            return
        player = self.players.get(cid)
        if player is not None:
            player.last_pose_seq = -1
            player.last_pose_at = 0.0
        if self._seen_fire:
            kept_fire = [item for item in self._seen_fire if item[0] != cid]
            self._seen_fire.clear()
            self._seen_fire.extend(kept_fire)
            self._seen_fire_set = set(kept_fire)
        if self._seen_hit:
            kept_hit = [item for item in self._seen_hit if item[0] != cid and item[1] != cid]
            self._seen_hit.clear()
            self._seen_hit.extend(kept_hit)
            self._seen_hit_set = set(kept_hit)

    def mark_fire_seen(self, sender_id: str, seq: int) -> bool:
        key = (sender_id, seq)
        if key in self._seen_fire_set:
            return False
        if len(self._seen_fire) == self._seen_fire.maxlen:
            old = self._seen_fire.popleft()
            self._seen_fire_set.discard(old)
        self._seen_fire.append(key)
        self._seen_fire_set.add(key)
        return True

    def mark_hit_seen(self, attacker_key: str, victim_id: str, seq: int) -> bool:
        key = (attacker_key, victim_id, seq)
        if key in self._seen_hit_set:
            return False
        if len(self._seen_hit) == self._seen_hit.maxlen:
            old = self._seen_hit.popleft()
            self._seen_hit_set.discard(old)
        self._seen_hit.append(key)
        self._seen_hit_set.add(key)
        return True

    def spawn_orb(
        self,
        owner: PlayerState,
        origin: List[float],
        direction: List[float],
        charged: bool,
        team: int,
        from_bot: bool = False,
        lag_comp_sec: float = 0.0,
    ) -> EnergyOrb:
        dx, dy, dz = direction
        mag = math.sqrt(dx * dx + dy * dy + dz * dz)
        if mag < 1e-5:
            norm_dir = [0.0, 0.0, 1.0 if team == TEAM_BLUE else -1.0]
        else:
            norm_dir = [dx / mag, dy / mag, dz / mag]
        if self.combat_v4:
            base_speed, _, normal_radius, charged_radius = BUILD_PROFILES[owner.effective_build]
            speed = base_speed * (self.rules.orb_speed / 16.0) * (CHARGED_SPEED_MULTIPLIER if charged else 1.0)
            radius = charged_radius if charged else normal_radius
            damage = (2 if charged else 1) + int(owner.effective_build == 1)
        else:
            speed = self.rules.orb_speed * (1.15 if charged else 0.75)
            radius = CHARGED_ORB_RADIUS_M if charged else NORMAL_ORB_RADIUS_M
            damage = 2 if charged else 1
        orb = EnergyOrb(
            orb_id=self._next_orb_id,
            owner_id=owner.client_id,
            owner_slot=owner.slot,
            team=team,
            charged=charged,
            pos=list(origin),
            direction=norm_dir,
            speed=speed,
            radius=radius,
            damage=damage,
            from_bot=from_bot,
            lag_comp_sec=clamp(lag_comp_sec, 0.0, LAG_COMP_MAX_SEC),
        )
        orb.trail.append(list(origin))
        self._next_orb_id += 1
        self.orbs.append(orb)
        if len(self.orbs) > 64:
            self.orbs = self.orbs[-64:]
        return orb

    def add_impact(self, pos: List[float], kind: str, team: int, ttl: float = 0.55,
                   *, incoming: Tuple[Tuple[float, ...], ...] = ()) -> None:
        eff = ImpactEffect(
            effect_id=self._next_effect_id,
            incoming=incoming,
            pos=list(pos),
            kind=kind,
            team=team,
            age=0.0,
            ttl=ttl,
        )
        self._next_effect_id += 1
        self.impacts.append(eff)
        if len(self.impacts) > 32:
            self.impacts = self.impacts[-32:]

    def start_match(self, countdown: float = DEFAULT_COUNTDOWN_SEC) -> None:
        self.crew_calls.clear()
        now = time.monotonic()
        self.combat_v4 |= any(p.proto_version >= PROTO_V4 for p in self.players.values())
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.overtime = self.decisive_ko = False
        self.decisive_orb = None
        self.events.clear()
        self.tactical_events.clear()
        self.paused_from = STATE_WAITING
        self.paused_at = 0.0
        self.time_left = float(self.rules.duration)
        self.countdown = max(0.0, float(countdown))
        self.orbs.clear()
        self.impacts.clear()
        self._seen_fire.clear()
        self._seen_fire_set.clear()
        self._seen_hit.clear()
        self._seen_hit_set.clear()
        for p in self.players.values():
            if p.device == "PC" or p.is_bot:
                p.head_pos, p.head_rot = default_spawn_pose(p.team, p.slot, self.court_size)
                p.shield_active = False
                p.pose_history.clear()
                p.pose_dirty = True
            self.configure_build(p, reset=True)
            p.petals = self.rules.max_petals
            p.ko = p.hits = p.breaks = p.parries = p.saves = 0
            p.energy = p.overdrive_until = 0.0
            if p.is_bot:
                p.bot_home_x, _, p.bot_home_z = p.head_pos
                p.bot_heavy_next = bool(p.slot % 2)
                p.bot_next_fire = now + self.countdown + .65 + .12 * (p.slot % 3)
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            p.last_seen = now
        self.state = STATE_COUNTDOWN if self.countdown > 0.0 else STATE_PLAYING
        self.push_event(
            f"Match starting ({self.rules.duration}s, {self.rules.max_petals} petals, first to {self.rules.win_ko} K.O.)",
            "match",
        )

    def reset_match(self) -> None:
        self.crew_calls.clear()
        refresh_last_seen = not self.anchor_id.startswith("manual:")
        now = time.monotonic()
        self.state = STATE_WAITING
        self.paused_from = STATE_WAITING
        self.paused_at = 0.0
        self.countdown = 0.0
        self.time_left = float(self.rules.duration)
        self.blue_score = 0
        self.red_score = 0
        self.winner = -1
        self.overtime = self.decisive_ko = False
        self.decisive_orb = None
        self.events.clear()
        self.tactical_events.clear()
        self.orbs.clear()
        self.impacts.clear()
        for p in self.players.values():
            self.configure_build(p, reset=True)
            p.petals = self.rules.max_petals
            p.ko = p.hits = p.breaks = p.parries = p.saves = 0
            p.energy = p.overdrive_until = 0.0
            p.alive = True
            p.respawn_at = 0.0
            p.invuln_until = 0.0
            p.hit_flash_until = 0.0
            if refresh_last_seen:
                p.last_seen = now
        self.push_event("Room reset to WAITING", "match")

    def apply_rules(self, new_rules: RoomRules) -> None:
        self.rules = new_rules
        if self.state == STATE_WAITING:
            self.time_left = float(self.rules.duration)
            for p in self.players.values():
                p.petals = self.rules.max_petals
                self.configure_build(p, reset=True)
        else:
            for p in self.players.values():
                p.petals = min(p.petals, self.max_petals)
                self.configure_build(p)
        self.push_event(
            f"Rules updated: {new_rules.max_petals}P / {new_rules.shield_hp}SH / {new_rules.duration}s / {new_rules.orb_speed}m/s / {new_rules.win_ko}KO",
            "info",
        )

    def apply_authoritative_hit(
        self,
        attacker: Optional[PlayerState],
        victim: PlayerState,
        damage: int,
        now: float,
        hit_pos: List[float],
    ) -> bool:
        """Apply damage at the projectile contact; return True if it took effect."""
        if self.state != STATE_PLAYING:
            return False
        if not victim.alive:
            return False
        if now < max(victim.invuln_until, victim.damage_protected_until):
            return False

        dmg = int(clamp(damage, 1, 8))
        victim.petals = max(0, victim.petals - dmg)
        victim.hit_flash_until = now + 0.35
        if self.combat_v4:
            victim.damage_protected_until = now + HIT_PROTECTION_SEC

        attacker_team = attacker.team if attacker is not None else (1 - victim.team)

        if attacker is not None and self.combat_v4:
            attacker.hits += 1
            attacker.gain_energy(18)

        if victim.petals <= 0:
            victim.alive = False
            if self.combat_v4:
                victim.set_shield(False, now)
            victim.respawn_at = now + RESPAWN_DELAY_SEC
            if attacker is not None:
                attacker.ko += 1
            if attacker_team == TEAM_BLUE:
                self.blue_score += 1
            else:
                self.red_score += 1
            self.add_impact(hit_pos, "ko", attacker_team, ttl=0.85)
            atk_name = attacker.name if attacker else ("BLUE" if attacker_team == TEAM_BLUE else "RED")
            side_tag = "BLUE" if attacker_team == TEAM_BLUE else "RED"
            self.push_event(f"{atk_name} K.O. {victim.name}! (+1 {side_tag})", "ko", actor=attacker, team=attacker_team)

            if self.overtime or self.blue_score >= self.rules.win_ko or self.red_score >= self.rules.win_ko:
                self.decisive_ko = True
                self.finish_match()
        else:
            self.add_impact(hit_pos, "hit", attacker_team, ttl=0.45)

        return True

    def finish_match(self) -> None:
        self.state = STATE_SUMMARY
        if self.blue_score > self.red_score:
            self.winner = TEAM_BLUE
            self.push_event(f"MATCH OVER — BLUE WINS {self.blue_score}:{self.red_score}!", "match")
        elif self.red_score > self.blue_score:
            self.winner = TEAM_RED
            self.push_event(f"MATCH OVER — RED WINS {self.red_score}:{self.blue_score}!", "match")
        else:
            self.winner = -1
            self.push_event(f"MATCH OVER — DRAW {self.blue_score}:{self.red_score}!", "match")

    def activate_overdrive(self, player: PlayerState, now: float) -> bool:
        if (not self.combat_v4 or self.state != STATE_PLAYING or not player.alive or
                player.energy < 100 or now < player.overdrive_until):
            return False
        player.energy = 0.0
        player.overdrive_until = now + OVERDRIVE_SEC
        self.tactical("overdrive", player, None, player.head_pos, now)
        return True

    def spawn_demo_bot(self, now: float, team: Optional[int] = None) -> Optional[PlayerState]:
        if len(self.players) >= MAX_PLAYERS_PER_ROOM:
            return None
        blue, red = self.team_counts()
        chosen_team = team if team in (TEAM_BLUE, TEAM_RED) else (TEAM_BLUE if blue <= red else TEAM_RED)
        if self.find_free_slot(chosen_team) is None:
            return None

        idx = self._bot_counter
        self._bot_counter += 1
        cid = f"bot{self.code[-2:]}{idx:03d}"[:8]
        while cid in self.players:
            idx += 1
            cid = f"b{random.randint(1000000, 9999999)}"[:8]
        side_name = "BLUE" if chosen_team == TEAM_BLUE else "RED"
        return self.add_or_update_player(cid, f"AI-{side_name}-{idx}", "PICO", chosen_team, None, now, is_bot=True)

    def clear_demo_bots(self, team: Optional[int] = None, count: int = MAX_PLAYERS_PER_ROOM) -> int:
        bots = sorted((p for p in self.players.values() if p.is_bot and (team is None or p.team == team)),
                      key=lambda p: p.slot, reverse=True)
        bot_ids = [p.client_id for p in bots[:count]]
        for cid in bot_ids:
            self.players.pop(cid, None)
        if not any(p.is_bot for p in self.players.values()):
            self.bot_training = False
        if bot_ids:
            self.push_event(f"Cleared {len(bot_ids)} demo bot(s)", "info")
        return len(bot_ids)

    def to_protocol_room_state(self) -> Dict[str, Any]:
        now = time.monotonic()
        self._snapshot_serial += 1
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        return {
            "code": self.code,
            "stateSerial": self._snapshot_serial,
            "state": self.state,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "combatVersion": PROTO_V4 if self.combat_v4 else PROTO_V3,
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "overtime": self.overtime,
            "maxPetals": self.max_petals,
            "decisiveKo": self.decisive_ko,
            "mvpId": self.mvp_id(),
            "anchorId": self.anchor_id,
            "anchorOwnerId": self.anchor_owner_id(),
            "touchCourt": self.touch_court,
            **({"box": dict(self.box)} if self.box else {}),
            "courtWidth": self.court_size[0] if self.court_size else 0,
            "courtLength": self.court_size[1] if self.court_size else 0,
            "canStart": self.ready_to_play(now),
            "players": [p.to_protocol_dict(self.anchor_id, now) for p in ordered],
            "tactics": list(self.tactical_events),
        }

    def to_room_list_entry(self) -> Dict[str, Any]:
        return {
            "code": self.code,
            "count": len(self.players),
            "max": MAX_PLAYERS_PER_ROOM,
            "state": self.state,
            "maxPetals": self.rules.max_petals,
            "duration": self.rules.duration,
        }

    def to_spectator_state(
        self,
        now: float,
        fpv_meta_fn: Optional[Callable[[str, float], Tuple[bool, float]]] = None,
    ) -> Dict[str, Any]:
        ordered = sorted(self.players.values(), key=lambda p: p.slot)
        players_out = []
        for p in ordered:
            has_fpv, fpv_ms = fpv_meta_fn(p.client_id, now) if fpv_meta_fn is not None else (False, 0.0)
            snapshot = p.to_spectator_dict(
                now, self.max_petals, has_fpv=has_fpv, fpv_updated_ms=fpv_ms, room_anchor=self.anchor_id,
            )
            if p.device == "PICO" and not p.is_bot:
                snapshot["headsetWorn"] = p.headset_worn
                if self.anchor_id.startswith("manual:"):
                    snapshot["courtSampleId"] = p.court_sample_id
                    snapshot["alignmentConfirmed"] = (snapshot["located"] and
                        self.manual_confirmations.get(p.client_id) == (p.calibration_revision, p.court_sample_id))
            players_out.append(snapshot)
        return {
            "code": self.code,
            "state": self.state,
            "paused": self.state == STATE_PAUSED,
            "countdown": round(self.countdown, 2),
            "timeLeft": round(self.time_left, 2),
            "rules": self.rules.to_dict(),
            "combatVersion": PROTO_V4 if self.combat_v4 else PROTO_V3,
            "blueScore": self.blue_score,
            "redScore": self.red_score,
            "winner": self.winner,
            "overtime": self.overtime,
            "maxPetals": self.max_petals,
            "decisiveKo": self.decisive_ko,
            "mvpId": self.mvp_id(),
            "anchorId": self.anchor_id,
            "anchorOwnerId": self.anchor_owner_id(),
            "touchCourt": self.touch_court,
            **({"box": dict(self.box)} if self.box else {}),
            "courtWidth": self.court_size[0] if self.court_size else 0,
            "courtLength": self.court_size[1] if self.court_size else 0,
            "canStart": self.ready_to_play(now),
            "courtConflict": self.live_court_conflict(now),
            "mobileLive": bool(self.mobile_frame and now - self.mobile_frame[0] < 2),
            "shieldRadius": SHIELD_BLOCK_RADIUS_M,
            "midZ": COURT_MID_Z,
            "serverTime": round(time.time(), 3),
            "players": players_out,
            "orbs": [o.to_dict() for o in self.orbs],
            "decisiveOrb": self.decisive_orb,
            "impacts": [e.to_dict() for e in self.impacts],
            "events": list(self.events),
        }

    def to_beacon_csv_item(self) -> str:
        return f"{self.code}:{len(self.players)}:{MAX_PLAYERS_PER_ROOM}:{self.rules.max_petals}:{self.rules.duration}:{self.state}"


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
        enable_mediamtx: Optional[bool] = None,
        mediamtx_bin: Optional[str] = None,
        mediamtx_ephemeral_ports: bool = False,
        build_hash_file: Optional[Path] = None,
        court_directory: Optional[Path] = None,
    ) -> None:
        self.court_directory = court_directory
        self.build_hash = load_build_hash(build_hash_file)
        self._lan_header = packet_header(self.build_hash)
        self.host = host
        self.http_port = http_port
        self.udp_port = udp_port
        self.discovery_port = discovery_port
        self.quiet = quiet
        self.allow_port_fallback = allow_port_fallback
        # Auto-enable MediaMTX for real runtime servers (http_port != 0); ephemeral unit tests opt-in explicitly
        self.enable_mediamtx = (http_port != 0) if enable_mediamtx is None else bool(enable_mediamtx)
        self.mediamtx_bin = mediamtx_bin or ""
        self.mediamtx_ephemeral_ports = bool(mediamtx_ephemeral_ports)
        self.room_code_url = os.getenv("PICOARENA_ROOM_CODE_URL", "").strip()
        self.room_code_token = os.getenv("PICOARENA_ROOM_CODE_TOKEN", "")
        if self.room_code_url and not self.room_code_token:
            raise ValueError("设置云端发号地址后必须设置 PICOARENA_ROOM_CODE_TOKEN")
        parsed_url = urllib.parse.urlsplit(self.room_code_url)
        if self.room_code_url and parsed_url.scheme != "https" and parsed_url.hostname not in ("127.0.0.1", "localhost"):
            raise ValueError("云端发号服务必须使用 HTTPS")
        self.dashboard_path = dashboard_path or (Path(__file__).resolve().parent / "dashboard.html")
        self.scan_demo_path = Path(os.getenv("PICOARENA_SCAN_DEMO_FILE") or
                                   (Path.home() / ".local/share/picoarena/scan-demo.html"))
        self.marker_board_path = self.dashboard_path.parent / "marker_board.html"
        self.yolo_script_path = self.dashboard_path.parent / "yolo_seg_camera.js"
        self.yolo_vendor_dir = self.dashboard_path.parent / "vendor" / "yolo"
        self.sideline_calib_path = self.dashboard_path.parent / "sideline_calibration.json"
        self._sideline_calib_lock = threading.Lock()
        self.aruco_profiles_path = self.dashboard_path.parent / "sideline_field_profiles.json"
        self._aruco_pending = None  # Latest one-time draft; never trust a client-supplied projection.
        self._sideline_calibration: Optional[Dict[str, Any]] = self._load_sideline_calibration()

        self.lock = threading.RLock()
        self.rooms: Dict[str, ArenaRoom] = {}
        self.client_room: Dict[str, str] = {}   # normalized clientId -> room code
        self.addr_room: Dict[Tuple[str, int], Tuple[str, str]] = {}  # addr -> (room_code, client_id)
        self.devices: Dict[str, DeviceInfo] = {}  # normalized clientId -> DeviceInfo
        self.director_joins: Dict[str, DirectorJoin] = {}

        self._fpv_lock = threading.Lock()
        self._fpv_created_cond = threading.Condition(self._fpv_lock)
        self._fpv_slots: Dict[str, FpvSlot] = {}
        self._fpv_demand_lock = threading.Lock()
        self._fpv_mjpeg_viewers: Dict[str, int] = {}
        self._fpv_watch_until: Dict[str, Tuple[float, int]] = {}  # norm_cid -> (expires_at, level 1..2)
        self._cast_lock = threading.Lock()
        self._cast_start_lock = threading.Lock()
        self._cast_info: Dict[str, Dict[str, Any]] = {}
        self._cast_workers: Dict[str, _PicoCastBridgeWorker] = {}
        self._system_casts: Dict[str, _PicoSystemCastSession] = {}
        self._system_cast_failure: Dict[str, Tuple[float, str]] = {}
        self._mediamtx: Optional[_MediaMtxManager] = None

        # Shared SSE serialization cache (builds JSON once per 30Hz interval outside self.lock)
        self._sse_cache_lock = threading.Lock()
        self._sse_cache: Dict[str, Tuple[float, bytes]] = {}
        self._delayed_sends: List[Tuple[float, bytes, Tuple[str, int]]] = []
        self._win_bcast_socks: Dict[str, socket.socket] = {}
        self._win_timer_active: bool = False

        self.started_at = time.monotonic()
        self.lan_ips, self.broadcast_addrs = discover_lan_interfaces()
        self._server_net_info: Dict[str, Any] = inspect_server_network(self.lan_ips)
        self._server_net_checked_at: float = self.started_at

        self._stop_event = threading.Event()
        self._udp_sock: Optional[socket.socket] = None
        self._http_server: Optional[ThreadingHTTPServer] = None
        self._threads: List[threading.Thread] = []

        if default_room:
            self.create_room(code=default_room)

    def _get_media_status(self) -> Dict[str, Any]:
        mtx = self._mediamtx
        if mtx is not None:
            return mtx.get_status()
        return {
            "ready": False,
            "engine": "fallback",
            "version": "",
            "webrtcPort": 0,
            "webrtcUdpPort": 0,
            "rtmpPort": 0,
            "rtspPort": 0,
            "srtPort": 0,
            "managedPaths": 0,
            "sidelineSource": "",
            "sidelineWhepUrl": "",
        }

    def _get_yolo_status(self) -> Dict[str, Any]:
        vdir = self.yolo_vendor_dir
        required = list(YOLO_VENDOR_MIME.keys())
        present = [name for name in required if (vdir / name).is_file()]
        script_ok = self.yolo_script_path.is_file()
        ready = len(present) == len(required) and script_ok and (_camera_calibrator is not None)
        return {
            "ready": ready,
            "model": "yolo11n-seg.onnx",
            "modelUrl": "/vendor/yolo/yolo11n-seg.onnx",
            "ortUrl": "/vendor/yolo/ort.all.min.js",
            "wasmPaths": "/vendor/yolo/",
            "inputWidth": YOLO_MODEL_INPUT_W,
            "inputHeight": YOLO_MODEL_INPUT_H,
            "missing": [name for name in required if name not in present],
        }

    def handle_sideline_scan(self, code: str, action: str, body: dict, ip: str) -> dict:
        if action not in {"start", "frame", "finish", "mesh", "cancel", "align", "align-marked"}:
            raise room_scan.ScanError("未知的扫场标定操作。")
        aligning = action in {"align", "align-marked"}
        now = time.monotonic()
        with self.lock:
            room = self.rooms.get(code)
            if not room or room.state != STATE_WAITING:
                raise room_scan.ScanError("请在房间等待开赛时完成扫场标定。")
            scan = room.sideline_scan
            if scan:
                if scan.anchor != room.anchor_id or (scan.ready and now - scan.started > 14400):
                    room.sideline_scan = scan = None
                elif not scan.ready and now - scan.started > 180:
                    if scan.previous_map is not None and now - scan.previous_at <= 14400:
                        room.sideline_scan = scan = SidelineRoomScan(
                            scan.owner, scan.anchor, started=scan.previous_at, scene_map=scan.previous_map)
                    else:
                        room.sideline_scan = scan = None
            if not aligning:
                player = room.players.get(str(body.get("clientId", "")))
                if (not player or player.device != "PICO" or player.is_bot or not player.addr
                        or player.addr[0] != ip or not player.is_online(now)):
                    raise room_scan.ScanError("请在已入房的 PICO 上操作扫场。")
                if action not in {"cancel", "finish"} and not player.is_located(room.anchor_id, now):
                    raise room_scan.ScanError("PICO 尚未完成当前房间的场地定位。")
            if action == "start":
                room_scan.vision()
                if scan and not scan.ready and scan.owner != player.client_id:
                    raise room_scan.ScanError("当前房间已有一台头显在扫场。")
                next_scan = SidelineRoomScan(player.client_id, room.anchor_id)
                if scan:
                    next_scan.previous_map = scan.scene_map if scan.ready else scan.previous_map
                    next_scan.previous_at = scan.started if scan.ready else scan.previous_at
                room.sideline_scan = next_scan
                return {"ok": True, "token": room.sideline_scan.token}
            if scan is None:
                raise room_scan.ScanError("当前房间没有有效的扫场数据，请先在 PICO 内扫场。")
            if not aligning:
                token = body.get("token")
                if not isinstance(token, str) or not token.isascii() or scan.owner != player.client_id or not hmac.compare_digest(scan.token, token):
                    raise room_scan.ScanError("扫场会话已失效，请重新开始。")
            if action == "cancel":
                if not scan.ready:
                    if scan.previous_map is None or now - scan.previous_at > 14400:
                        room.sideline_scan = None
                    else:
                        room.sideline_scan = SidelineRoomScan(
                            scan.owner, scan.anchor, started=scan.previous_at, scene_map=scan.previous_map)
                return {"ok": True}
            if action == "finish":
                if scan.ready:
                    return {"ok": True, "frames": len(scan.scene_map.views), "points": len(scan.scene_map.points)}
                if scan.building:
                    return {"ok": True, "building": True, "frames": len(scan.frames)}
                if scan.map_error:
                    raise room_scan.ScanError(scan.map_error)
                if not room_scan.can_finish(scan.frames):
                    raise room_scan.ScanError("请继续从不同站位扫场，需要至少约半米的移动。")
                scan.building = True
                threading.Thread(target=self._build_sideline_scan_map, args=(room, scan, tuple(scan.frames)),
                                 name="pico-room-scan-map", daemon=True).start()
                return {"ok": True, "building": True, "frames": len(scan.frames)}
            if action == "frame" and (scan.ready or scan.building or len(scan.frames) >= room_scan.MAX_KEYFRAMES):
                raise room_scan.ScanError("扫场采集已满，请结束扫场。")
            if action == "mesh" and (scan.ready or scan.building or scan.frames):
                raise room_scan.ScanError("本次扫场已接收其他数据，请重新开始。")
            if aligning and not scan.ready:
                raise room_scan.ScanError("请先在 PICO 内结束扫场。")
            if action == "align-marked" and body.get("mapId") != scan.scene_map.map_id:
                raise room_scan.ScanError("扫场地图已更新。请在新图上重新选点。")

        # Image decoding and vision must run outside the lock used by the game loop.
        if not scan.working.acquire(blocking=False):
            raise room_scan.ScanError("上一帧仍在处理，请稍后重试。")
        try:
            if action == "mesh":
                mesh_map = room_scan.import_spatial_mesh(body.get("meshPoints"), body.get("meshViews"))
                with self.lock:
                    if (self.rooms.get(code) is not room or room.sideline_scan is not scan
                            or scan.anchor != room.anchor_id or room.state != STATE_WAITING or scan.ready):
                        raise room_scan.ScanError("扫场期间房间已切换，请重新开始。")
                    scan.scene_map = mesh_map
                    scan.previous_map = None
                return {"ok": True, "frames": len(mesh_map.views), "points": len(mesh_map.points)}
            if action == "frame":
                frame = room_scan.make_keyframe(body)
                with self.lock:
                    if (self.rooms.get(code) is not room or room.sideline_scan is not scan
                            or scan.anchor != room.anchor_id or scan.ready or scan.building):
                        raise room_scan.ScanError("扫场期间房间已切换，请重新开始。")
                    scan.frames.append(frame)
                    scan.map_error = ""
                return {"ok": True, "frames": len(scan.frames)}

            if action == "align-marked":
                result = room_scan.locate_marked_camera(body, scan.scene_map)
            else:
                result = room_scan.locate_camera(body.get("image"), scan.scene_map)
            with self.lock:
                if self.rooms.get(code) is not room or room.sideline_scan is not scan or scan.anchor != room.anchor_id or room.state != STATE_WAITING:
                    raise room_scan.ScanError("解算期间房间或场地原点改变，未采用结果。")
            result["anchorId"] = scan.anchor
            result["roomCode"] = code
            result["mapId"] = scan.scene_map.map_id
            return result
        finally:
            scan.working.release()

    def _build_sideline_scan_map(self, room: ArenaRoom, scan: SidelineRoomScan, frames: tuple) -> None:
        try:
            scene_map, error = room_scan.build_map(frames), ""
        except room_scan.ScanError as exc:
            scene_map, error = None, str(exc)
        except Exception as exc:
            self.log(f"扫场建图失败: {exc}")
            scene_map, error = None, "建图失败，请重新扫场。"
        with self.lock:
            if (self.rooms.get(room.code) is room and room.sideline_scan is scan
                    and scan.anchor == room.anchor_id and scan.building):
                scan.scene_map = scene_map
                scan.building = False
                scan.map_error = error
                if scene_map is not None:
                    scan.frames.clear()
                    scan.previous_map = None

    def sideline_scan_map_snapshot(self, code: str) -> dict:
        with self.lock:
            room = self.rooms.get(code)
            scan = room.sideline_scan if room else None
            now = time.monotonic()
            if not scan or scan.anchor != room.anchor_id:
                return {"status": "empty"}
            scene_map = scan.scene_map if now - scan.started <= 14400 else None
            previous = scene_map is None and scan.previous_map is not None and now - scan.previous_at <= 14400
            if previous:
                scene_map = scan.previous_map
            if scene_map is None:
                if now - scan.started > 180:
                    return {"status": "empty"}
                status = "building" if scan.building else "failed" if scan.map_error else "scanning"
                return {"status": status, "frames": len(scan.frames), "error": scan.map_error}
            anchor = scan.anchor
        # Export with the same Y-up, meter-scale axes the game uses.
        axes = [1, -1, 1]
        return {"status": "ready", "anchorId": anchor, "mapId": scene_map.map_id, "frames": len(scene_map.views),
                "previous": previous,
                "source": "mesh" if scene_map.descriptors is None else "rgb",
                "points": (scene_map.points * axes).round(4).tolist(),
                "views": (scene_map.views * axes).round(4).tolist()}

    def sideline_scan_progress(self, code: str) -> dict:
        now = time.monotonic()
        with self.lock:
            room = self.rooms.get(code)
            scan = room.sideline_scan if room else None
            if (not scan or room.state != STATE_WAITING or scan.anchor != room.anchor_id
                    or now - scan.started > (14400 if scan.ready else 180)):
                return {"status": "empty"}
            if scan.ready:
                status = "ready"
            elif scan.building:
                status = "building"
            else:
                status = "scanning"
            return {"status": status, "id": scan.scan_id, "owner": scan.owner, "anchorId": scan.anchor}

    def _load_sideline_calibration(self) -> Optional[Dict[str, Any]]:
        try:
            if not self.sideline_calib_path.is_file():
                return None
            raw = json.loads(self.sideline_calib_path.read_text(encoding="utf-8"))
            if isinstance(raw, dict) and isinstance(raw.get("matrix"), list) and len(raw["matrix"]) == 3:
                if raw.get("method") == "aruco-origin" and raw.get("verification", {}).get("status") != "verified":
                    return None  # Old unchecked saves are retained on disk, not applied.
                if raw.get("method") == "8-point-shared-height":
                    if eight_point_camera is None or not isinstance(raw.get("measurement"), dict):
                        return None
                    measurement = raw["measurement"]
                    if measurement.get("version") != 1:
                        return None
                    # Restore the physical pose from the saved source observations;
                    # don't apply a stale matrix from a partial or malformed file.
                    verified_pose = eight_point_camera.solve_eight_point({
                        **measurement, "width": raw.get("width"), "height": raw.get("height"),
                    })
                    return {**raw, **verified_pose}
                return raw
        except Exception:
            return None
        return None

    def get_sideline_calibration(self) -> Optional[Dict[str, Any]]:
        with self._sideline_calib_lock:
            return dict(self._sideline_calibration) if self._sideline_calibration is not None else None

    def _save_sideline_calibration(self, data: Dict[str, Any], *, require_disk: bool = False) -> Dict[str, Any]:
        payload = dict(data)
        payload["updatedAt"] = round(time.time(), 3)
        with self._sideline_calib_lock:
            try:
                tmp_path = self.sideline_calib_path.with_suffix(".json.tmp")
                tmp_path.write_text(json.dumps(payload, ensure_ascii=False, indent=2), encoding="utf-8")
                os.replace(tmp_path, self.sideline_calib_path)
            except OSError:
                if require_disk:
                    raise
            self._sideline_calibration = payload
            return dict(payload)

    def _clear_sideline_calibration(self) -> None:
        with self._sideline_calib_lock:
            self._sideline_calibration = None
            self._aruco_pending = None
            try:
                if self.sideline_calib_path.is_file():
                    self.sideline_calib_path.unlink()
            except OSError:
                pass

    def _get_server_net_info(self, force_refresh: bool = False) -> Dict[str, Any]:
        now = time.monotonic()
        if force_refresh or (now - self._server_net_checked_at) >= 15.0:
            lan_ips, _ = discover_lan_interfaces()
            self._server_net_info = inspect_server_network(lan_ips)
            self._server_net_checked_at = now
        return dict(self._server_net_info)

    def server_time_ms(self, now: Optional[float] = None) -> int:
        ts = time.monotonic() if now is None else now
        return int(max(0.0, (ts - self.started_at) * 1000.0)) & 0xFFFFFFFF

    def log(self, msg: str) -> None:
        if not self.quiet:
            ts = time.strftime("%H:%M:%S")
            print(f"[{ts}] [HADO-SRV] {msg}", flush=True)

    # ---- FPV & LAN Device Helpers ----

    def _store_fpv_frame(self, cid: str, raw: bytes, source: str = "unity") -> int:
        if cid == CAST_PREVIEW_ID and source != "cast":
            return 0
        now = time.monotonic()
        with self._fpv_lock:
            slot = self._fpv_slots.get(cid)
            if slot is None or slot.retired:
                slot = FpvSlot(
                    cond=threading.Condition(),
                    frame=raw,
                    seq=1,
                    updated_at=now,
                    retired=False,
                    source=source,
                    cast_updated_at=now if source == "cast" else 0.0,
                )
                self._fpv_slots[cid] = slot
                seq = slot.seq
            else:
                with slot.cond:
                    # Do not let software Unity frames overwrite an active hardware PICOCast MR stream
                    if source == "unity" and slot.source == "cast" and (now - slot.cast_updated_at) <= 3.0:
                        return slot.seq
                    slot.frame = raw
                    slot.seq += 1
                    slot.updated_at = now
                    slot.source = source
                    if source == "cast":
                        slot.cast_updated_at = now
                    seq = slot.seq
                    slot.cond.notify_all()
            self._fpv_created_cond.notify_all()
            return seq

    @staticmethod
    def _sanitize_cast_url(raw: Any, allowed_schemes: Tuple[str, ...]) -> str:
        if not isinstance(raw, str):
            return ""
        url = raw.strip()
        if not url or len(url) > 512:
            return ""
        parsed = urllib.parse.urlparse(url)
        if parsed.scheme.lower() not in allowed_schemes or not parsed.netloc:
            return ""
        return url

    @staticmethod
    def _mtx_path_for_client(cid: str) -> str:
        norm = normalize_client_id(cid)
        return f"fpv_{norm}" if norm else ""

    def _sync_fallback_cast_worker(
        self, cid: str, now: Optional[float] = None
    ) -> bool:
        """Start or stop fallback ffmpeg MJPEG bridge strictly on-demand when MediaMTX is unavailable."""
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return False
        ts = time.monotonic() if now is None else now
        mtx = self._mediamtx
        mtx_active = bool(mtx is not None and mtx.is_running() and mtx.has_path(self._mtx_path_for_client(norm_cid)))
        demand_lvl, _ = self._get_fpv_demand(norm_cid, ts)
        want_ffmpeg = not mtx_active and demand_lvl > 0 and bool(shutil.which("ffmpeg"))

        old_worker: Optional[_PicoCastBridgeWorker] = None
        started_url = ""
        bridge_live = False
        with self._cast_lock:
            if norm_cid in self._system_casts:
                # The session owns its one open GET, including while awaiting consent.
                worker = self._cast_workers.get(norm_cid)
                return bool(worker and worker.is_live(ts))
            info = self._cast_info.get(norm_cid)
            pull_url = ""
            if info and (ts - float(info.get("updatedAt", 0.0))) <= FPV_TTL_SEC:
                # A consumer headset's HTTP-FLV endpoint is pulled by ffmpeg directly;
                # an enterprise headset's RTMP stream is normally served by MediaMTX.
                pull_url = str(info.get("streamUrl", "")) or str(info.get("rtmpUrl", ""))
            existing = self._cast_workers.get(norm_cid)
            if want_ffmpeg and pull_url:
                if existing is None or existing.stream_url != pull_url:
                    old_worker = existing
                    existing = _PicoCastBridgeWorker(self, norm_cid, pull_url)
                    self._cast_workers[norm_cid] = existing
                    started_url = pull_url
                bridge_live = existing.is_live(ts)
            elif existing is not None:
                old_worker = self._cast_workers.pop(norm_cid, None)

        if old_worker is not None:
            old_worker.stop()
        if started_url:
            self.log(f"[PICO-CAST] {norm_cid}: pulling cast stream {started_url}")
        return bridge_live

    def _register_cast_urls(
        self, cid: str, cast_url: str, rtmp_url: str, stream_url: str = ""
    ) -> Tuple[str, str, bool, bool]:
        norm_cid = normalize_client_id(cid)
        clean_cast = self._sanitize_cast_url(cast_url, ("http", "https"))
        clean_rtmp = self._sanitize_cast_url(rtmp_url, ("rtmp", "rtmps", "rtsp", "rtsps", "srt"))
        clean_stream = self._sanitize_cast_url(stream_url, ("http", "https"))
        now = time.monotonic()
        mtx_registered = False

        mtx = self._mediamtx
        mtx_path = self._mtx_path_for_client(norm_cid)
        if mtx is not None and mtx.is_running() and mtx_path:
            if clean_rtmp:
                mtx_registered = mtx.upsert_pull_path(mtx_path, clean_rtmp, on_demand=True, close_after="8s")
            else:
                mtx.remove_path(mtx_path)

        with self._cast_lock:
            self._cast_info[norm_cid] = {
                "castUrl": clean_cast,
                "rtmpUrl": clean_rtmp,
                "streamUrl": clean_stream,
                "updatedAt": now,
            }

        bridge_active = self._sync_fallback_cast_worker(norm_cid, now)
        return clean_cast, clean_rtmp, (bridge_active or mtx_registered), mtx_registered

    def _get_cast_meta(self, cid: str, now: float) -> Tuple[str, str, bool, str]:
        norm_cid = normalize_client_id(cid)
        with self._cast_lock:
            info = self._cast_info.get(norm_cid)
            if not info or (now - float(info.get("updatedAt", 0.0))) > FPV_TTL_SEC:
                return "", "", False, ""
            worker = self._cast_workers.get(norm_cid)
            bridge_active = bool(worker and worker.is_live(now))
            # A second /cast iframe would compete with the server for the same viewer.
            cast_url = "" if norm_cid in self._system_casts else str(info.get("castUrl", ""))
            rtmp_url = str(info.get("rtmpUrl", ""))
        whep_url = ""
        mtx = self._mediamtx
        if rtmp_url and mtx is not None and mtx.is_running():
            mtx_path = self._mtx_path_for_client(norm_cid)
            if mtx.has_path(mtx_path):
                whep_url = f"/api/whep/{norm_cid}"
                bridge_active = True
        return cast_url, rtmp_url, bridge_active, whep_url

    def _record_system_cast_failure(self, cid: str, reason: str) -> None:
        norm_cid = normalize_client_id(cid)
        with self._cast_lock:
            self._system_cast_failure[norm_cid] = (time.monotonic(), reason)

    def _clear_system_cast_failure(self, cid: str) -> None:
        norm_cid = normalize_client_id(cid)
        with self._cast_lock:
            self._system_cast_failure.pop(norm_cid, None)

    def _retire_cast_frame(self, cid: str) -> None:
        # Keep a newer Unity fallback, but never advertise the last cast JPEG for 60s.
        with self._fpv_lock:
            slot = self._fpv_slots.get(cid)
            if slot and slot.source == "cast":
                self._fpv_slots.pop(cid)
                with slot.cond:
                    slot.retired = True
                    slot.frame = None
                    slot.cond.notify_all()

    def _drop_system_cast(
        self, cid: str, session: "_PicoSystemCastSession", error: str = ""
    ) -> None:
        """Forget a cast session that ended on its own (consent refused or headset went away)."""
        norm_cid = normalize_client_id(cid)
        with self._cast_lock:
            if self._system_casts.get(norm_cid) is session:
                self._system_casts.pop(norm_cid, None)
                self._cast_info.pop(norm_cid, None)
                self._retire_cast_frame(norm_cid)
                if error:
                    self._system_cast_failure.setdefault(norm_cid, (time.monotonic(), error))
        self._sync_fallback_cast_worker(norm_cid)

    def start_system_cast(
        self, cid: str, host: str, port: int = PICO_SYSTEM_CAST_PORT
    ) -> Dict[str, Any]:
        """Attach to the built-in cast service of a PICO 4 consumer headset.

        Probes the headset (PICO OS 5.x serves /cast and /test.flv on port 3342),
        asks it once for casting consent, and registers the HTTP-FLV stream so the
        on-demand ffmpeg bridge can feed /api/fpv/<id>.mjpg.
        """
        norm_cid = normalize_client_id(cid)
        host = (host or "").strip()
        if not norm_cid or not CAST_HOST_RE.match(host) or host.startswith("-"):
            return {"ok": False, "error": "无效的头显地址", "status": HTTPStatus.BAD_REQUEST}
        try:
            port_num = int(port)
        except (TypeError, ValueError):
            return {"ok": False, "error": "无效的投屏端口", "status": HTTPStatus.BAD_REQUEST}
        if not 1 <= port_num <= 65535:
            return {"ok": False, "error": "无效的投屏端口", "status": HTTPStatus.BAD_REQUEST}

        if not shutil.which("ffmpeg"):
            return {"ok": False, "error": "裁判机未安装 FFmpeg", "status": HTTPStatus.SERVICE_UNAVAILABLE}
        client = _PicoSystemCastClient(host, port_num)
        device_info = client.status()
        if device_info is None:
            return {
                "ok": False,
                "error": "未发现该头显的系统投屏服务，请在头显内开启「投至浏览器」",
                "castUrl": client.cast_url,
                "status": HTTPStatus.BAD_GATEWAY,
            }

        with self._cast_start_lock:
            return self._start_probed_cast(norm_cid, client, device_info)

    def _start_probed_cast(self, norm_cid: str, client: _PicoSystemCastClient,
                           device_info: Dict[str, Any]) -> Dict[str, Any]:
        now = time.monotonic()
        with self._cast_lock:
            failure = self._system_cast_failure.get(norm_cid)
            if any(other != norm_cid and s.client.base_url == client.base_url
                   for other, s in self._system_casts.items()):
                return {"ok": False, "error": "该头显已绑定其他选手", "status": HTTPStatus.CONFLICT}
        if failure is not None and (now - failure[0]) < PICO_SYSTEM_CAST_FAIL_COOLDOWN_SEC:
            # Do not spam the headset with prompts while a recent rejection is cooling down.
            return {
                "ok": True,
                "castUrl": client.cast_url,
                "streamUrl": client.stream_url,
                "consentPending": False,
                "consentFailed": True,
                "retryAfterSec": math.ceil(PICO_SYSTEM_CAST_FAIL_COOLDOWN_SEC - (now - failure[0])),
                "consentError": failure[1],
                "castBridgeActive": False,
                "mediaMtxReady": False,
            }

        session: Optional[_PicoSystemCastSession] = None
        stale: Optional[_PicoSystemCastSession] = None
        with self._cast_lock:
            current = self._system_casts.get(norm_cid)
            if current is not None and current.alive and not current.failed and current.client.base_url == client.base_url:
                session = current
                session.touch()
            elif current is not None:
                stale = current
        if stale is not None:
            self.stop_system_cast(norm_cid)
        new = session is None
        if session is None:
            self._clear_system_cast_failure(norm_cid)
            session = _PicoSystemCastSession(self, norm_cid, client, client.open_stream())
            with self._cast_lock:
                old = self._cast_workers.pop(norm_cid, None)
                self._system_casts[norm_cid] = session
            if old:
                old.stop()

        clean_cast, _clean_rtmp, bridge_active, mtx_ready = self._register_cast_urls(
            norm_cid, client.cast_url, "", client.stream_url
        )
        if new:
            session.start()
        if session.consent_ok:
            with self._cast_lock:
                self._system_cast_failure.pop(norm_cid, None)
        return {
            "ok": True,
            "castUrl": clean_cast,
            "streamUrl": client.stream_url,
            "deviceName": str(device_info.get("device_name", ""))[:64],
            "sn": str(device_info.get("sn", ""))[:64],
            "sessionId": session.session_id,
            "consentPending": not session.consent_ok,
            "consentFailed": bool(session.error) and not session.consent_ok,
            "consentError": "" if session.consent_ok else session.error,
            "alreadyCasting": session.attached,
            "waitingForHeadset": not session.consent_ok and bool(session.error),
            "castBridgeActive": bridge_active,
            "mediaMtxReady": mtx_ready,
        }

    def system_cast_status(self, cid: str) -> Dict[str, Any]:
        """Console polls are read-only. Never initiate or extend casting from a timer."""
        cid = normalize_client_id(cid)
        with self._cast_lock:
            session = self._system_casts.get(cid)
            failure = self._system_cast_failure.get(cid)
            worker = self._cast_workers.get(cid)
            error = session.error if session else (failure[1] if failure else "")
            return {
                "ok": True,
                "sessionId": session.session_id if session else "",
                "retryAfterSec": max(0, math.ceil(
                    failure[0] + PICO_SYSTEM_CAST_FAIL_COOLDOWN_SEC - time.monotonic()
                )) if failure else 0,
                "consentPending": bool(session and not session.consent_ok and not error),
                "consentFailed": bool(error),
                "consentError": error,
                "alreadyCasting": bool(session and session.attached),
                "castBridgeActive": bool(session and worker and worker.is_live(time.monotonic())),
                "flvBytes": worker.input_bytes if session and worker else 0,
                "decodedFrames": worker.frame_count if session and worker else 0,
                "ended": session is None,
            }

    def stop_system_cast(self, cid: str) -> None:
        norm_cid = normalize_client_id(cid)
        with self._cast_lock:
            session = self._system_casts.pop(norm_cid, None)
            if session is not None:
                self._cast_info.pop(norm_cid, None)
                worker = self._cast_workers.pop(norm_cid, None)
        if session is not None:
            session.stop()
            if worker is not None:
                worker.stop()
            self._retire_cast_frame(norm_cid)

    def _prune_system_cast_sessions(self, now: float, stale_ids: List[str]) -> None:
        dead: List[_PicoSystemCastSession] = []
        with self._cast_lock:
            for cid in stale_ids:
                session = self._system_casts.get(cid)
                if session is not None and (not session.alive or session.failed):
                    dead.append(session)
                    self._system_casts.pop(cid, None)
        for session in dead:
            session.stop()


    def _get_fpv_source(self, cid: str, now: float) -> str:
        with self._fpv_lock:
            slot = self._get_fpv_slot_unlocked(cid, now)
            if slot is None:
                return ""
            with slot.cond:
                return slot.source

    def _matching_fpv_slots_unlocked(self, cid: str) -> List[FpvSlot]:
        norm_cid = normalize_client_id(cid)
        slots: List[FpvSlot] = []
        seen: Set[int] = set()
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

    def _matching_fpv_slots(self, cid: str) -> List[FpvSlot]:
        with self._fpv_lock:
            return self._matching_fpv_slots_unlocked(cid)

    def _get_fpv_slot_unlocked(self, cid: str, now: float) -> Optional[FpvSlot]:
        best_slot: Optional[FpvSlot] = None
        best_updated_at = -1.0
        for slot in self._matching_fpv_slots_unlocked(cid):
            with slot.cond:
                if (
                    not slot.retired
                    and slot.frame is not None
                    and (now - slot.updated_at) <= FPV_TTL_SEC
                    and slot.updated_at >= best_updated_at
                ):
                    best_slot = slot
                    best_updated_at = slot.updated_at
        return best_slot

    def _get_fpv_slot(self, cid: str) -> Optional[FpvSlot]:
        now = time.monotonic()
        with self._fpv_lock:
            return self._get_fpv_slot_unlocked(cid, now)

    def _get_fpv_meta(self, cid: str, now: float) -> Tuple[bool, float]:
        best_updated_at: Optional[float] = None
        with self._fpv_lock:
            slots = self._matching_fpv_slots_unlocked(cid)
            for slot in slots:
                with slot.cond:
                    if slot.retired or slot.frame is None or (now - slot.updated_at) > FPV_TTL_SEC:
                        continue
                    if best_updated_at is None or slot.updated_at > best_updated_at:
                        best_updated_at = slot.updated_at
        if best_updated_at is None:
            return False, 0.0
        updated_ms = round(max(0.0, (now - best_updated_at) * 1000.0), 1)
        return True, updated_ms

    def _get_fpv_demand(self, cid: str, now: Optional[float] = None) -> Tuple[int, int]:
        """Return (demand_level, target_fps): 0=off, 1=wall/low (5fps), 2=active watch (10fps)."""
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return 0, 0
        ts = time.monotonic() if now is None else now
        with self._fpv_demand_lock:
            mjpeg_count = self._fpv_mjpeg_viewers.get(norm_cid, 0)
            if mjpeg_count > 0:
                return 2, 10
            watch = self._fpv_watch_until.get(norm_cid)
            if watch is not None:
                exp, lvl = watch
                if ts <= exp:
                    return (2, 10) if lvl >= 2 else (1, 5)
                self._fpv_watch_until.pop(norm_cid, None)
        return 0, 0

    def _find_client_udp_addr(self, cid: str) -> Optional[Tuple[str, int]]:
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return None
        with self.lock:
            rc = self.client_room.get(norm_cid)
            if rc:
                room = self.rooms.get(rc)
                if room is not None:
                    p = room.players.get(norm_cid)
                    if p is not None and not p.is_bot and p.addr is not None:
                        return p.addr
            dev = self.devices.get(norm_cid)
            if dev is not None and dev.udp_addr is not None:
                return dev.udp_addr
        return None

    def _push_fpv_ctrl(self, cid: str, now: Optional[float] = None) -> None:
        addr = self._find_client_udp_addr(cid)
        if addr is None:
            return
        level, fps = self._get_fpv_demand(cid, now)
        self._send_udp(FPV_CTRL_STRUCT.pack(MSG_FPV_CTRL, level, fps), addr)

    def _register_fpv_watch(self, cid: str, level: int = 2, ttl_sec: float = FPV_DEMAND_TTL_SEC) -> Tuple[int, int]:
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return 0, 0
        now = time.monotonic()
        clamped_lvl = 2 if level >= 2 else (1 if level == 1 else 0)
        with self._fpv_demand_lock:
            if clamped_lvl <= 0:
                self._fpv_watch_until.pop(norm_cid, None)
            else:
                prev = self._fpv_watch_until.get(norm_cid)
                eff_lvl = max(clamped_lvl, prev[1]) if (prev is not None and now <= prev[0]) else clamped_lvl
                self._fpv_watch_until[norm_cid] = (now + max(1.0, ttl_sec), eff_lvl)
        self._push_fpv_ctrl(norm_cid, now)
        self._sync_fallback_cast_worker(norm_cid, now)
        return self._get_fpv_demand(norm_cid, now)

    def _enter_fpv_mjpeg_viewer(self, cid: str) -> None:
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return
        with self._fpv_demand_lock:
            self._fpv_mjpeg_viewers[norm_cid] = self._fpv_mjpeg_viewers.get(norm_cid, 0) + 1
        self._push_fpv_ctrl(norm_cid)
        self._sync_fallback_cast_worker(norm_cid)

    def _leave_fpv_mjpeg_viewer(self, cid: str) -> None:
        norm_cid = normalize_client_id(cid)
        if not norm_cid:
            return
        with self._fpv_demand_lock:
            cur = self._fpv_mjpeg_viewers.get(norm_cid, 0) - 1
            if cur <= 0:
                self._fpv_mjpeg_viewers.pop(norm_cid, None)
            else:
                self._fpv_mjpeg_viewers[norm_cid] = cur
        self._push_fpv_ctrl(norm_cid)
        self._sync_fallback_cast_worker(norm_cid)

    def _sync_device_room_code(self, cid: str, room_code: str) -> None:
        dev = self.devices.get(cid)
        if dev is not None:
            dev.room_code = room_code

    def _collect_expired_devices_unlocked(self, now: float) -> None:
        stale = [
            cid for cid, d in self.devices.items()
            if (now - d.last_seen) > DEVICE_TIMEOUT_SEC
        ]
        for cid in stale:
            self.devices.pop(cid, None)
        for cid, assignment in list(self.director_joins.items()):
            if cid not in self.devices or now > assignment.deadline + 30.0:
                self.director_joins.pop(cid, None)
            elif assignment.status == "pending" and now >= assignment.deadline:
                assignment.status = "failed"
                assignment.error = "设备未在时限内加入，请确认头显在线并重试"

    def prune_devices(self, now: float) -> None:
        """Prune stale devices/FPV/cast entries without EVER stopping subprocesses under self.lock."""
        with self.lock:
            self._collect_expired_devices_unlocked(now)
        with self._fpv_lock:
            expired_fpv: List[str] = []
            for fcid, slot in self._fpv_slots.items():
                with slot.cond:
                    if slot.frame is None or (now - slot.updated_at) > FPV_TTL_SEC:
                        slot.retired = True
                        slot.cond.notify_all()
                        expired_fpv.append(fcid)
            for fcid in expired_fpv:
                self._fpv_slots.pop(fcid, None)
        with self._fpv_demand_lock:
            expired_watch = [
                wcid for wcid, (exp, _lvl) in self._fpv_watch_until.items()
                if now > exp
            ]
            for wcid in expired_watch:
                self._fpv_watch_until.pop(wcid, None)
        for wcid in expired_watch:
            self._push_fpv_ctrl(wcid, now)
            self._sync_fallback_cast_worker(wcid, now)
        stopped_workers: List[_PicoCastBridgeWorker] = []
        expired_cast: List[str] = []
        with self._cast_lock:
            expired_cast = [
                ccid for ccid, info in self._cast_info.items()
                if (now - float(info.get("updatedAt", 0.0))) > FPV_TTL_SEC
            ]
            for ccid in expired_cast:
                self._cast_info.pop(ccid, None)
                w = self._cast_workers.pop(ccid, None)
                if w is not None:
                    stopped_workers.append(w)
        # Stop expired ffmpeg bridge workers & remove expired MediaMTX paths outside all locks
        for w in stopped_workers:
            w.stop()
        mtx = self._mediamtx
        if mtx is not None and expired_cast:
            for ccid in expired_cast:
                mtx.remove_path(self._mtx_path_for_client(ccid))
        if expired_cast:
            self._prune_system_cast_sessions(now, expired_cast)

    def get_devices_snapshot(self, now: float, prune: bool = True) -> List[Dict[str, Any]]:
        if prune:
            self.prune_devices(now)
        with self.lock:
            if not prune:
                self._collect_expired_devices_unlocked(now)
            ordered = sorted(
                self.devices.values(),
                key=lambda d: (0 if d.role == "player" else 1, d.client_id),
            )
            assignments = {cid: assignment.to_dict() for cid, assignment in self.director_joins.items()}
        # Enrich FPV & Cast metadata completely outside self.lock to avoid lock contention with UDP loop
        out: List[Dict[str, Any]] = []
        for d in ordered:
            has_fpv, fpv_ms = self._get_fpv_meta(d.client_id, now)
            cast_url, rtmp_url, cast_bridge, whep_url = self._get_cast_meta(d.client_id, now)
            fpv_source = self._get_fpv_source(d.client_id, now) if has_fpv else ""
            if whep_url:
                cast_mode = "webrtc"
            elif fpv_source == "cast" and has_fpv:
                cast_mode = "mjpeg"
            elif cast_url:
                cast_mode = "iframe"
            elif has_fpv:
                cast_mode = "software"
            else:
                cast_mode = ""
            out.append(
                d.to_dict(
                    now,
                    has_fpv=has_fpv,
                    fpv_updated_ms=fpv_ms,
                    cast_url=cast_url,
                    rtmp_url=rtmp_url,
                    fpv_source=fpv_source,
                    cast_bridge_active=cast_bridge,
                    whep_url=whep_url,
                    cast_mode=cast_mode,
                )
            )
            if d.client_id in assignments:
                out[-1]["directorJoin"] = assignments[d.client_id]
        return out

    def _build_spectator_state_unlocked_fpv(self, code: Optional[str], now: float) -> Optional[Dict[str, Any]]:
        """Snapshot room under self.lock, then enrich FPV metadata outside self.lock."""
        with self.lock:
            room = self.get_room(code)
            if room is None:
                return None
            snap = room.to_spectator_state(now, fpv_meta_fn=None)
        for p in snap["players"]:
            has_fpv, fpv_ms = self._get_fpv_meta(p["id"], now)
            cast_url, _rtmp_url, _cast_bridge, whep_url = self._get_cast_meta(p["id"], now)
            p["hasFpv"] = bool(has_fpv or whep_url)
            p["fpvUpdatedMs"] = fpv_ms
            p["whepUrl"] = whep_url
            p["castMode"] = "webrtc" if whep_url else ("iframe" if cast_url and not has_fpv else ("mjpeg" if has_fpv else ""))
        return snap

    def _get_shared_sse_chunk(self, code: Optional[str]) -> bytes:
        """Build & cache SSE JSON chunk once per 30Hz interval outside self.lock so N viewers don't contend."""
        cache_key = normalize_room_code(code) if (code is not None and str(code).strip()) else ""
        now = time.monotonic()
        with self._sse_cache_lock:
            cached = self._sse_cache.get(cache_key)
            if cached is not None and (now - cached[0]) < (SSE_INTERVAL_SEC * 0.85):
                return cached[1]

        devices_list = self.get_devices_snapshot(now, prune=False)
        media_status = self._get_media_status()
        server_net = self._get_server_net_info()
        snap = self._build_spectator_state_unlocked_fpv(code, now)
        if snap is None:
            payload = json.dumps(
                {
                    "error": "no_room",
                    "devices": devices_list,
                    "media": media_status,
                    "serverNet": server_net,
                },
                separators=(",", ":"),
                ensure_ascii=False,
            )
        else:
            snap["devices"] = devices_list
            snap["media"] = media_status
            snap["serverNet"] = server_net
            payload = json.dumps(snap, separators=(",", ":"), ensure_ascii=False)
        chunk = f"data: {payload}\n\n".encode("utf-8")

        with self._sse_cache_lock:
            self._sse_cache[cache_key] = (now, chunk)
            if len(self._sse_cache) > 32:
                cutoff = now - 5.0
                stale_keys = [k for k, (ts, _) in self._sse_cache.items() if ts < cutoff]
                for k in stale_keys:
                    self._sse_cache.pop(k, None)
        return chunk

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

    def _reserve_cloud_room_code(self) -> str:
        request = urllib.request.Request(
            self.room_code_url,
            data=b"",
            method="POST",
            headers={"Authorization": f"Bearer {self.room_code_token}"},
        )
        try:
            host = urllib.parse.urlsplit(self.room_code_url).hostname
            if host in ("127.0.0.1", "localhost"):
                opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))
                resp_ctx = opener.open(request, timeout=4)
            else:
                resp_ctx = urllib.request.urlopen(request, timeout=4)
            with resp_ctx as response:
                data = json.load(response)
                code = data["code"]
        except urllib.error.HTTPError as error:
            try:
                error.close()
            except Exception:
                pass
            raise RuntimeError("云端发号服务不可用") from error
        except (OSError, ValueError, KeyError, TypeError) as error:
            raise RuntimeError("云端发号服务不可用") from error
        if not isinstance(code, str) or len(code) != 4 or not code.isascii() or not code.isdigit():
            raise RuntimeError("云端发号服务返回无效房间号")
        return code

    def _generate_room_code(self) -> str:
        if self.room_code_url:
            return self._reserve_cloud_room_code()
        for _ in range(200):
            code = f"{random.randint(1000, 9999)}"
            if code not in self.rooms:
                return code
        for n in range(1000, 10000):
            code = f"{n}"
            if code not in self.rooms:
                return code
        raise RuntimeError("No available 4-digit room codes")

    def _load_court(self, room: ArenaRoom) -> None:
        if self.court_directory is None:
            return
        path = self.court_directory / f"court-{room.code}.json"
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
            anchor = data["anchor"]
            if not isinstance(anchor, str) or not re.fullmatch(r"manual:[0-9a-f]{32}", anchor):
                raise ValueError("invalid anchor")
            offsets = {}
            entries = data["offsets"]
            if not isinstance(entries, dict):
                raise ValueError("invalid offsets")
            for sample, (pose, revision, corners) in entries.items():
                if (not re.fullmatch(r"[0-9a-f]{32}", sample) or type(revision) is not int
                        or not 0 < revision <= 0xffffffff or not isinstance(pose, list) or len(pose) != 3
                        or not isinstance(corners, list) or len(corners) not in (0, 8)
                        or not all(type(v) in (float, int) and abs(v) <= limit
                                   for v, limit in zip(pose + corners, [.5, .5, 20] + [.2] * 8))):
                    raise ValueError("invalid correction")
                offsets[sample] = (tuple(pose), revision, tuple(corners))
            size = data["size"]
            if size is not None and (not isinstance(size, list) or len(size) != 2 or not
                    room.accept_court_measurement({"courtWidth": size[0], "courtLength": size[1]})):
                raise ValueError("invalid court size")
            if data.get("box") is not None and (data.get("touchCourt") is not True or size is None):
                raise ValueError("missing box geometry")
            room.box = box_profile(data["box"]) if data.get("box") is not None else None
            room.touch_court = data.get("touchCourt") is True and size is not None
            room.anchor_id = anchor
            room.sample_offsets = offsets
        except FileNotFoundError:
            pass
        except (OSError, ValueError, KeyError, TypeError) as exc:
            self.log(f"Cannot restore court {room.code}: {exc}")

    def _save_court(self, room: ArenaRoom) -> None:
        if self.court_directory is None:
            return
        path = self.court_directory / f"court-{room.code}.json"
        try:
            if not room.anchor_id.startswith("manual:"):
                path.unlink(missing_ok=True)
                return
            self.court_directory.mkdir(parents=True, exist_ok=True)
            tmp = path.with_suffix(".tmp")
            tmp.write_text(json.dumps({"anchor": room.anchor_id, "size": room.court_size,
                                       "offsets": room.sample_offsets, "touchCourt": room.touch_court, "box": room.box}), encoding="utf-8")
            os.replace(tmp, path)
        except OSError as exc:
            self.log(f"Cannot save court {room.code}: {exc}")

    def create_room(
        self,
        code: Optional[str] = None,
        rules_dict: Optional[Dict[str, Any]] = None,
        manual_court: bool = False,
    ) -> ArenaRoom:
        clean_in = normalize_room_code(code) if (code is not None and str(code).strip()) else ""
        cloud_code = ""
        if not clean_in and self.room_code_url:
            cloud_code = self._reserve_cloud_room_code()

        with self.lock:
            if clean_in:
                if clean_in in self.rooms:
                    raise ValueError(f"Room {clean_in} already exists")
                room_code = clean_in
            elif cloud_code:
                if cloud_code in self.rooms:
                    raise ValueError(f"Room {cloud_code} already exists")
                room_code = cloud_code
            else:
                room_code = self._generate_room_code()

            rules = RoomRules.from_dict(rules_dict)
            room = ArenaRoom(room_code, rules)
            if manual_court:
                room.anchor_id = f"manual:{uuid.uuid4().hex}"
                # Randomly allocated codes must never inherit an unrelated court.
                if clean_in:
                    self._load_court(room)
                self._save_court(room)
            room.push_event(f"Room {room_code} created", "info")
            self.rooms[room_code] = room
            self.log(f"Created room {room_code} (rules={rules.to_dict()})")
            return room

    def delete_room(self, code: str) -> bool:
        clean = normalize_room_code(code)
        if not clean:
            return False
        with self.lock:
            room = self.rooms.pop(clean, None)
            if room is None:
                return False
            room.anchor_id = ""
            self._save_court(room)
            for cid, p in list(room.players.items()):
                self.client_room.pop(cid, None)
                self._clear_player_addr(clean, p)
                self._sync_device_room_code(cid, "")
            self.log(f"Deleted room {clean}")
            return True

    def get_room(self, code: Optional[str] = None) -> Optional[ArenaRoom]:
        with self.lock:
            if code is not None and str(code).strip():
                clean = normalize_room_code(code)
                if not clean:
                    return None
                return self.rooms.get(clean)
            if self.rooms:
                return next(iter(self.rooms.values()))
            return None

    def build_discovery_beacon(self) -> bytes:
        with self.lock:
            csv = ";".join(r.to_beacon_csv_item() for r in self.rooms.values())
        text = f"PICO_SRV_HASH|{self.udp_port}|{self.http_port}|{csv}|{self.build_hash}"
        return text.encode("utf-8")

    # ---- UDP Send Helpers ----

    def _send_udp(self, data: bytes, addr: Tuple[str, int]) -> None:
        self._send_datagram(self._lan_header + data, addr)

    def _send_datagram(self, data: bytes, addr: Tuple[str, int]) -> None:
        sock = self._udp_sock
        if sock is None:
            return
        try:
            sock.sendto(data, addr)
        except OSError:
            pass

    def _dispatch_udp(self, packets: List[Tuple[bytes, Tuple[str, int]]]) -> None:
        if not packets:
            return
        sock = self._udp_sock
        if sock is None:
            return
        for data, addr in packets:
            try:
                sock.sendto(self._lan_header + data, addr)
            except OSError:
                pass

    def _schedule_delayed_udp(self, due_at: float, data: bytes, addr: Tuple[str, int]) -> None:
        self._delayed_sends.append((due_at, data, addr))
        if len(self._delayed_sends) > 512:
            self._delayed_sends = self._delayed_sends[-512:]

    def _collect_room_state_packets(
        self, room: ArenaRoom, extra_addr: Optional[Tuple[str, int]] = None
    ) -> List[Tuple[bytes, Tuple[str, int]]]:
        payload = bytes([MSG_ROOM_STATE]) + json.dumps(
            room.to_protocol_room_state(), separators=(",", ":"), ensure_ascii=False
        ).encode("utf-8")
        out: List[Tuple[bytes, Tuple[str, int]]] = []
        sent_addrs: set[Tuple[str, int]] = set()
        for p in room.players.values():
            if not p.is_bot and p.addr is not None:
                out.append((payload, p.addr))
                sent_addrs.add(p.addr)
        if extra_addr is not None and extra_addr not in sent_addrs:
            out.append((payload, extra_addr))
        return out

    def broadcast_room_state(self, room: ArenaRoom, extra_addr: Optional[Tuple[str, int]] = None) -> None:
        with self.lock:
            out = self._collect_room_state_packets(room, extra_addr=extra_addr)
        self._dispatch_udp(out)

    def send_room_list(self, addr: Tuple[str, int]) -> None:
        with self.lock:
            rooms_payload = [r.to_room_list_entry() for r in self.rooms.values()]
        payload = bytes([MSG_ROOM_LIST]) + json.dumps(
            {"rooms": rooms_payload}, separators=(",", ":"), ensure_ascii=False
        ).encode("utf-8")
        self._send_udp(payload, addr)

    @staticmethod
    def _build_kicked_payload(room_code: str, client_id: str, reason: str = "kicked") -> bytes:
        return bytes([MSG_KICKED]) + json.dumps(
            {"code": room_code, "id": client_id, "reason": reason},
            separators=(",", ":"),
            ensure_ascii=False,
        ).encode("utf-8")

    def send_kicked(
        self,
        room_code: str,
        client_id: str,
        addr: Tuple[str, int],
        reason: str = "kicked",
        repeat: int = 1,
    ) -> None:
        payload = self._build_kicked_payload(room_code, client_id, reason)
        for _ in range(max(1, repeat)):
            self._send_udp(payload, addr)

    def _collect_relay_to_others(
        self,
        room: ArenaRoom,
        sender_id: str,
        packet: bytes,
        min_proto: Optional[int] = None,
        max_proto: Optional[int] = None,
        outbox: Optional[List[Tuple[bytes, Tuple[str, int]]]] = None,
    ) -> List[Tuple[bytes, Tuple[str, int]]]:
        target = outbox if outbox is not None else []
        for cid, p in room.players.items():
            if cid == sender_id or p.is_bot or p.addr is None:
                continue
            if min_proto is not None and p.proto_version < min_proto:
                continue
            if max_proto is not None and p.proto_version > max_proto:
                continue
            target.append((packet, p.addr))
        return target

    def _collect_fire_relay(
        self, room: ArenaRoom, sender_id: str, base_pkt: bytes, now: float,
        outbox: List[Tuple[bytes, Tuple[str, int]]], orb: Optional[EnergyOrb] = None, client_seq: int = -1,
    ) -> None:
        timed = base_pkt + FIRE_TS_STRUCT.pack(self.server_time_ms(now))
        extended = timed + FIRE_V4_STRUCT.pack(client_seq, orb.speed, orb.radius) if orb is not None else timed
        retry_at = now + STAGGERED_RETRY_SEC
        for cid, player in room.players.items():
            if player.is_bot or player.addr is None or (cid == sender_id and (player.proto_version < PROTO_V4 or orb is None)):
                continue
            packet = extended if player.proto_version >= PROTO_V4 else timed if player.proto_version >= PROTO_V3 else base_pkt
            outbox.append((packet, player.addr))
            if player.proto_version >= PROTO_V3:
                self._schedule_delayed_udp(retry_at, packet, player.addr)

    def _collect_hit_broadcast(
        self, room: ArenaRoom, hit_pkt: bytes, now: float, outbox: List[Tuple[bytes, Tuple[str, int]]],
        detail: Optional[bytes] = None,
    ) -> None:
        retry_at = now + STAGGERED_RETRY_SEC
        for player in room.players.values():
            if player.is_bot or player.addr is None:
                continue
            packet = hit_pkt + detail if player.proto_version >= PROTO_V4 and detail is not None else hit_pkt
            if detail is not None and detail[0] == HIT_PROTECTED and player.proto_version < PROTO_V4:
                continue
            outbox.append((packet, player.addr))
            if player.proto_version >= PROTO_V3:
                self._schedule_delayed_udp(retry_at, packet, player.addr)

    def _collect_pose_batch_packets(
        self,
        room: ArenaRoom,
        now: float,
        outbox: List[Tuple[bytes, Tuple[str, int]]],
    ) -> None:
        """Pack one compact 0x04 POSE_BATCH packet per V3 client per tick (5x fewer Wi-Fi PPS)."""
        v3_recipients = [p for p in room.players.values() if not p.is_bot and p.addr is not None and p.proto_version >= PROTO_V3]
        if not v3_recipients:
            for p in room.players.values():
                p.pose_dirty = False
            return

        full_refresh = (now - room.last_batch_refresh_at) >= POSE_BATCH_REFRESH_SEC
        if full_refresh:
            room.last_batch_refresh_at = now

        packed_entries: List[Tuple[str, bytes, bytes]] = []
        for p in room.players.values():
            if not p.pose_dirty and not full_refresh:
                continue
            if not p.is_bot and p.last_pose_seq < 0 and not full_refresh:
                continue
            seq = p.bot_seq if p.is_bot else max(0, p.last_pose_seq)
            entry = POSE_ENTRY_STRUCT.pack(
                p.slot,
                encode_client_id_8(p.client_id),
                seq,
                p.head_pos[0], p.head_pos[1], p.head_pos[2],
                p.head_rot[0], p.head_rot[1], p.head_rot[2], p.head_rot[3],
                1 if p.shield_active else 0,
                p.shield_pos[0], p.shield_pos[1], p.shield_pos[2],
                p.shield_rot[0], p.shield_rot[1], p.shield_rot[2], p.shield_rot[3],
                int(clamp(p.petals, 0, 255)),
                int(p.ko),
            )
            hand = p.hand_wire[:7] + (p.hand_wire[7] if not p.shield_active and p.alive else 0,
                p.fire_pulse, p.effective_build, p.hand_wire[10])
            packed_entries.append((p.client_id, entry, HAND_STRUCT.pack(*hand)))
            p.pose_dirty = False

        if not packed_entries:
            return

        srv_ms = self.server_time_ms(now)
        for recip in v3_recipients:
            extended = recip.proto_version >= PROTO_V4
            chunks = [entry + hand if extended else entry for cid, entry, hand in packed_entries if cid != recip.client_id]
            if not chunks:
                continue
            pkt = POSE_BATCH_HEADER_STRUCT.pack(MSG_POSE_BATCH_V4 if extended else MSG_POSE_BATCH, srv_ms, len(chunks)) + b"".join(chunks)
            assert recip.addr is not None
            outbox.append((pkt, recip.addr))

    def _relay_to_others(self, room: ArenaRoom, sender_id: str, packet: bytes) -> None:
        out = self._collect_relay_to_others(room, sender_id, packet)
        self._dispatch_udp(out)

    def _broadcast_binary(self, room: ArenaRoom, packet: bytes) -> None:
        out = [
            (packet, p.addr)
            for p in room.players.values()
            if not p.is_bot and p.addr is not None
        ]
        self._dispatch_udp(out)

    @staticmethod
    def _build_room_error_payload(message: str) -> bytes:
        return bytes([MSG_ROOM_STATE]) + json.dumps(
            {"error": message}, separators=(",", ":"), ensure_ascii=False
        ).encode("utf-8")

    def _send_room_error(self, addr: Tuple[str, int], message: str) -> None:
        self._send_udp(self._build_room_error_payload(message), addr)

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
        elif msg_type == MSG_PING:
            self._handle_ping(data, addr, now)
        elif msg_type == MSG_HIT:
            # Server-authoritative combat: ignore spoofed client MSG_HIT packets.
            return
        elif msg_type in (
            MSG_JOIN_ROOM,
            MSG_LEAVE_ROOM,
            MSG_SWITCH_TEAM,
            MSG_LIST_ROOMS,
            MSG_CLIENT_ANNOUNCE,
            MSG_TRACKING,
            MSG_OVERDRIVE, MSG_CREW_CALL,
        ):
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
            elif msg_type == MSG_TRACKING:
                self._handle_tracking(body, addr, now)
            elif msg_type == MSG_CREW_CALL:
                self._handle_crew_call(body, addr, now)
            elif msg_type == MSG_OVERDRIVE:
                self._handle_overdrive(body, addr, now)

    def _handle_crew_call(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        # Fixed vocabulary, no player-provided text, coordinates or team. Ack refers
        # to an actually observed request, so two simultaneous asks cannot mean consent.
        with self.lock:
            room, p = self._resolve_sender(body.get("id"), addr)
            if (room is None or p is None or room.state != STATE_PLAYING or p.addr != addr or
                    p.is_bot or not p.alive or not p.is_online(now) or now - p.last_crew_at < 1.25):
                return
            team = p.team
            peers = [q for q in room.players.values() if q.team == team and not q.is_bot and q.addr and q.is_online(now)]
            if len(peers) < 2:
                return
            prev = room.crew_calls.get(team)
            kind = body.get("kind")
            if kind == "ask":
                if prev and prev[2] > now: return
                room.crew_seq += 1
                ref = room.crew_seq
                room.crew_calls[team] = (ref, p.client_id, now + 4.0)
            elif kind == "ack":
                if (not prev or prev[2] <= now or prev[1] == p.client_id or
                        type(body.get("ref")) is not int or body["ref"] != prev[0]): return
                ref = prev[0]
                room.crew_calls.pop(team,None)
            else: return
            p.last_crew_at = now
            room.crew_seq += 1
            payload = bytes([MSG_CREW_CALL]) + json.dumps(
                {"room":room.code,"team":team,"serial":room.crew_seq,"kind":kind,"actor":p.client_id,"reference":ref},
                separators=(",",":")).encode("utf-8")
            out = [(payload,q.addr) for q in peers]
        self._dispatch_udp(out)

    def _handle_overdrive(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        with self.lock:
            room, player = self._resolve_sender(body.get("id"), addr)
            if room is None or player is None or player.addr != addr or not room.activate_overdrive(player, now):
                return
            outbox = self._collect_room_state_packets(room)
        self._dispatch_udp(outbox)

    def _handle_ping(self, data: bytes, addr: Tuple[str, int], now: float) -> None:
        if len(data) >= PING_RTT_STRUCT.size:
            _, client_ms, seq, client_rtt_ms = PING_RTT_STRUCT.unpack_from(data, 0)
        elif len(data) >= PING_STRUCT.size:
            _, client_ms, seq = PING_STRUCT.unpack_from(data, 0)
            client_rtt_ms = 0
        else:
            return

        cid = ""
        with self.lock:
            mapped = self.addr_room.get(addr)
            if mapped:
                room = self.rooms.get(mapped[0])
                if room is not None:
                    p = room.players.get(mapped[1])
                    if p is not None and not p.is_bot:
                        cid = p.client_id
                        p.last_seen = now
                        if client_rtt_ms > 0:
                            p.rtt_ms = clamp(float(client_rtt_ms), 0.0, 5000.0)
            if not cid:
                for dev in self.devices.values():
                    if dev.udp_addr == addr:
                        cid = dev.client_id
                        break
            if cid and client_rtt_ms > 0 and cid in self.devices:
                self.devices[cid].rtt_ms = clamp(float(client_rtt_ms), 0.0, 5000.0)

        demand_lvl, target_fps = self._get_fpv_demand(cid, now) if cid else (0, 0)
        pong = PONG_STRUCT.pack(
            MSG_PONG,
            client_ms,
            seq,
            self.server_time_ms(now),
            demand_lvl,
            target_fps,
        )
        self._send_udp(pong, addr)

    def queue_director_join(self, code: str, cid: str, team: Optional[int], now: float) -> DirectorJoin:
        with self.lock:
            room = self.rooms.get(code)
            device = self.devices.get(cid)
            if room is None:
                raise LookupError("目标房间不存在")
            if device is None or now - device.last_seen > 4.0:
                raise LookupError("设备离线或尚未上报")
            if device.role != "player" or not device.director_join_token:
                raise ValueError("该设备不支持代入房，请升级选手客户端")
            if cid in self.client_room or device.room_code:
                raise ValueError("该设备已在房间内")
            if not device.director_join_ready:
                raise ValueError("设备正在使用，请先返回首页或联机大厅")
            if room.state != STATE_WAITING:
                raise ValueError("只能拉入等待开赛的房间")
            if len(room.players) >= MAX_PLAYERS_PER_ROOM:
                raise ValueError("房间已满")
            if team is not None and room.find_free_slot(team) is None:
                raise ValueError("所选队伍已满")
            previous = self.director_joins.get(cid)
            if previous and previous.status == "pending" and now < previous.deadline:
                if previous.room_ref is room and previous.team == team:
                    return previous
                raise ValueError("该设备已有入房指令等待处理")
            assignment = DirectorJoin(uuid.uuid4().hex, code, room, team, device.director_join_token, now + DIRECTOR_JOIN_TIMEOUT_SEC)
            self.director_joins[cid] = assignment
            return assignment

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
        max_shield_hp = _safe_int(body.get("maxShieldHp"), 3, 1, 99)
        anchor_located = bool(body.get("anchorLocated", False))
        fps = round(_safe_float(body.get("fps"), 0.0, 0.0, 1000.0), 1)
        rtt_ms = round(_safe_float(body.get("rttMs"), -1.0, -1.0, 5000.0), 1)
        proto_ver = _safe_int(body.get("proto"), PROTO_V2, PROTO_V2, 16)
        wifi_freq_mhz = _safe_int(body.get("wifiFreqMhz"), 0, 0, 7200)
        wifi_rssi = _safe_int(body.get("wifiRssi"), 0, -127, 0)
        wifi_link_mbps = _safe_int(body.get("wifiLinkMbps"), 0, 0, 100000)
        wifi_std = _safe_int(body.get("wifiStd"), 0, 0, 16)
        token = body.get("directorJoinToken")
        join_token = token if isinstance(token, str) and re.fullmatch(r"[0-9a-f]{32}", token) else ""
        ready = bool(join_token and role == "player" and app_state in DIRECTOR_JOIN_READY_STATES
                     and body.get("directorJoinReady") is True)
        offer = None

        with self.lock:
            prev_dev = self.devices.get(cid)
            eff_rtt = rtt_ms if rtt_ms >= 0.0 else (prev_dev.rtt_ms if prev_dev is not None else 0.0)
            active_rc = self.client_room.get(cid)
            effective_rc = room_code_in
            if active_rc:
                room = self.rooms.get(active_rc)
                if room is not None and cid in room.players:
                    p = room.players[cid]
                    if p.addr is None or p.addr[0] == addr[0]:
                        p.last_seen = now
                        if rtt_ms >= 0.0:
                            p.rtt_ms = rtt_ms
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
                udp_addr=addr,
                rtt_ms=eff_rtt,
                wifi_freq_mhz=wifi_freq_mhz,
                wifi_rssi=wifi_rssi,
                wifi_link_mbps=wifi_link_mbps,
                wifi_std=wifi_std,
                director_join_token=join_token,
                director_join_ready=ready,
            )
            assignment = self.director_joins.get(cid)
            if (assignment and assignment.status == "pending" and now < assignment.deadline
                    and join_token == assignment.device_token and ready and not effective_rc):
                offer = {
                    "id": cid, "code": assignment.room, "team": -1 if assignment.team is None else assignment.team,
                    "requestId": assignment.request_id, "token": assignment.device_token,
                }

        if offer is not None:
            self._send_udp(bytes([MSG_DIRECTOR_JOIN]) + json.dumps(offer, separators=(",", ":")).encode(), addr)
        if proto_ver >= PROTO_V3 and role != "director":
            lvl, tfps = self._get_fpv_demand(cid, now)
            self._send_udp(FPV_CTRL_STRUCT.pack(MSG_FPV_CTRL, lvl, tfps), addr)

    def _handle_join_room(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        cid = normalize_client_id(body.get("id"))
        if not cid:
            return
        key = body.get("sessionKey", "")
        if not isinstance(key, str) or not key.isascii() or len(key) > 64:
            return
        name = str(body.get("name") or f"Player-{cid[:4]}")
        device = str(body.get("device") or "PICO")
        req_code = normalize_room_code(body.get("code"))
        raw_team = body.get("team", None)
        req_team = raw_team if (not isinstance(raw_team, bool) and raw_team in (TEAM_BLUE, TEAM_RED)) else None
        proto_ver = _safe_int(body.get("proto"), PROTO_V2, PROTO_V2, 16)

        request_id = body.get("directorJoinId")
        if request_id is not None and (not isinstance(request_id, str) or not re.fullmatch(r"[0-9a-f]{32}", request_id)):
            return
        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
        with self.lock:
            assignment = self.director_joins.get(cid) if request_id is not None else None
            if request_id is not None:
                dev = self.devices.get(cid)
                if (not assignment or assignment.request_id != request_id or assignment.room != req_code
                        or assignment.team != req_team or not dev or dev.udp_addr != addr
                        or dev.director_join_token != assignment.device_token or dev.role != "player"):
                    return
                if assignment.status == "joined":
                    # The room heartbeat will deliver the admission snapshot again if it was lost.
                    return
                target = self.rooms.get(assignment.room)
                if assignment.status == "pending":
                    if now >= assignment.deadline:
                        assignment.error = "入房指令已过期"
                    elif self.client_room.get(cid) or dev.room_code or dev.app_state not in DIRECTOR_JOIN_READY_STATES:
                        assignment.error = "设备已不在可入房状态"
                    elif target is not assignment.room_ref or target.state != STATE_WAITING:
                        assignment.error = "房间已关闭或比赛已开始"
                    elif len(target.players) >= MAX_PLAYERS_PER_ROOM or (
                        req_team is not None and target.find_free_slot(req_team) is None
                    ):
                        assignment.error = "房间或所选队伍已满"
                    if assignment.error:
                        assignment.status = "failed"
                if assignment.status == "failed":
                    self._send_udp(self._build_room_error_payload(assignment.error), addr)
                    return

            room: Optional[ArenaRoom] = None
            if req_code:
                room = self.rooms.get(req_code)
                if room is None:
                    outbox.append((self._build_room_error_payload("房间不存在，请裁判先创建房间"), addr))
                    room = None
            else:
                for r in self.rooms.values():
                    if r.state == STATE_WAITING and len(r.players) < MAX_PLAYERS_PER_ROOM:
                        room = r
                        break
                if room is None:
                    outbox.append((self._build_room_error_payload("房间不存在，请裁判先创建房间"), addr))

            if room is not None:
                kicked_exp = room.kicked_until.get(cid, 0.0)
                if now < kicked_exp:
                    if not bool(body.get("manual", False)):
                        outbox.append((self._build_kicked_payload(room.code, cid, "kicked"), addr))
                        room = None
                    else:
                        room.kicked_until.pop(cid, None)
                elif kicked_exp > 0.0:
                    room.kicked_until.pop(cid, None)

            if room is not None:
                new_combat = proto_ver >= PROTO_V4
                incompatible = any(
                    p.client_id != cid and not p.is_bot and (p.proto_version >= PROTO_V4) != new_combat
                    for p in room.players.values()
                )
                if incompatible or (room.combat_v4 and not new_combat):
                    message = "该房间使用不同版本的战斗协议，请统一升级至 PicoArena v2.1"
                    if assignment is not None:
                        assignment.status, assignment.error = "failed", message
                    outbox.append((self._build_room_error_payload(message), addr))
                    room = None

            if room is not None:
                prev_code = self.client_room.get(cid)
                prev_room = self.rooms.get(prev_code) if prev_code else None
                existing_player = prev_room.players.get(cid) if prev_room is not None else None
                if existing_player is not None:
                    if existing_player.session_key or key:
                        if not hmac.compare_digest(existing_player.session_key, key):
                            return
                    elif existing_player.addr is not None and existing_player.addr[0] != addr[0]:
                        return

                mapped = self.addr_room.get(addr)
                if mapped and mapped[1] != cid:
                    return

                is_rejoin_same_room = (existing_player is not None and prev_room is room)
                if not is_rejoin_same_room:
                    if room.state != STATE_WAITING or len(room.players) >= MAX_PLAYERS_PER_ROOM:
                        outbox.append((self._build_room_error_payload("房间已满或比赛已开始"), addr))
                        room = None

            if room is not None:
                old_addr = existing_player.addr if existing_player is not None else None
                manual_reconnect = (is_rejoin_same_room and room.anchor_id.startswith("manual:")
                                    and not existing_player.is_located(room.anchor_id, now))

                # Remove from previous room only after target room is validated/available
                if prev_room is not None and prev_room is not room:
                    prev_p = prev_room.remove_player(cid)
                    self._clear_player_addr(prev_room.code, prev_p)
                    outbox.extend(self._collect_room_state_packets(prev_room))
                    self.client_room.pop(cid, None)
                    self._sync_device_room_code(cid, "")

                effective_team = req_team if room.state == STATE_WAITING else None
                player = room.add_or_update_player(cid, name, device, effective_team, None, now, is_bot=False)
                if player is None:
                    outbox.append((self._build_room_error_payload("房间已满"), addr))
                else:
                    room.clear_client_seq_history(cid)
                    if manual_reconnect or (old_addr is not None and old_addr != addr):
                        player.tracking = False
                    player.session_key = key
                    player.proto_version = proto_ver
                    player.requires_arena_alignment |= body.get("requiresArenaAlignment") is True
                    if proto_ver >= PROTO_V4 and not room.combat_v4 and room.state == STATE_WAITING:
                        room.combat_v4 = True
                        for participant in room.players.values():
                            room.configure_build(participant, reset=True)
                    player.pose_dirty = True
                    self._rebind_player_addr(room, player, addr)
                    self.client_room[cid] = room.code
                    self._sync_device_room_code(cid, room.code)
                    if assignment is not None:
                        assignment.status = "joined"
                    self.log(
                        f"JOIN room={room.code} id={cid} name={player.name} "
                        f"dev={player.device} team={player.team} slot={player.slot} proto={proto_ver} addr={addr}"
                    )
                    outbox.extend(self._collect_room_state_packets(room, extra_addr=addr))

        self._dispatch_udp(outbox)
        if proto_ver >= PROTO_V3:
            lvl, tfps = self._get_fpv_demand(cid, now)
            self._send_udp(FPV_CTRL_STRUCT.pack(MSG_FPV_CTRL, lvl, tfps), addr)

    def _resolve_tracking_sender(
        self, raw_id: Any, addr: Tuple[str, int]
    ) -> Tuple[Optional[ArenaRoom], Optional[PlayerState]]:
        cid = normalize_client_id(raw_id)
        mapped = self.addr_room.get(addr)
        if mapped and (not cid or mapped[1] == cid):
            room = self.rooms.get(mapped[0])
            if room is not None:
                player = room.players.get(mapped[1])
                if player is not None and not player.is_bot:
                    return room, player
        if cid:
            room_code = self.client_room.get(cid)
            if room_code and room_code in self.rooms:
                room = self.rooms[room_code]
                player = room.players.get(cid)
                if player is not None and not player.is_bot and player.addr == addr:
                    return room, player
        return None, None

    def _handle_tracking(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        anchor_id = normalize_anchor_id(body.get("anchorId"))
        if anchor_id is None:
            return

        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
        with self.lock:
            room, player = self._resolve_tracking_sender(body.get("id"), addr)
            if room is None or player is None:
                return
            if room.box and player.device == "PICO" and (anchor_id != room.anchor_id
                    or type(body.get("boxRev")) is not int or body["boxRev"] != room.box["rev"]):
                return
            sample = body.get("courtSampleId")
            if isinstance(sample, str) and sample in player.retired_samples:
                return  # A late UDP report cannot restore a superseded survey.
            prev_located = player.is_located(room.anchor_id, now)
            player.last_seen = now
            player.tracking = body.get("located") is True
            if player.device == "PICO":
                worn = body.get("headsetWorn")
                if type(worn) is bool:
                    player.headset_worn = worn
                elif player.tracking:
                    player.headset_worn = None
                if player.headset_worn is False:
                    player.tracking = False
            player.anchor_id = anchor_id
            previous_court = room.court_size
            restored_offset = False
            if room.anchor_id.startswith("manual:") and player.device == "PICO":
                valid_sample = isinstance(sample, str) and re.fullmatch(r"[0-9a-f]{32}", sample)
                if (player.tracking and anchor_id == room.anchor_id and valid_sample
                        and not player.calibration_revision and sample in room.sample_offsets):
                    saved = room.sample_offsets[sample]
                    player.calibration, player.calibration_revision, player.court_corner_offsets = saved
                    room.manual_offsets[player.client_id] = saved
                    player.pose_history.clear()
                    restored_offset = True
                revision = body.get("offsetRevision", 0)
                player.tracking = (player.tracking and anchor_id == room.anchor_id
                                   and type(revision) is int and revision == player.calibration_revision
                                   and (sample is None or bool(valid_sample))
                                   and room.accept_court_measurement(body, player=player))
                if anchor_id == room.anchor_id and (sample == "" or (player.tracking and valid_sample)):
                    player.court_sample_id = sample
                if player.tracking and valid_sample:
                    if player.last_valid_sample and player.last_valid_sample != sample:
                        player.retired_samples.append(player.last_valid_sample)
                    player.last_valid_sample = sample
                    if player.calibration_revision and sample not in room.sample_offsets:
                        room.sample_offsets[sample] = room.manual_offsets[player.client_id]
                        self._save_court(room)
                if previous_court != room.court_size:
                    self._save_court(room)

            published = False
            first_pico = next(
                (p for p in room.players.values() if p.device == "PICO" and not p.is_bot),
                None,
            )
            is_offline_marker = anchor_id.startswith("marker:")
            can_publish = (player is first_pico) or (is_offline_marker and player.device == "PICO" and not player.is_bot)
            if (
                room.state == STATE_WAITING
                and not room.anchor_id
                and anchor_id
                and anchor_id != LBE_ORIGIN_ANCHOR_ID
                and not anchor_id.startswith("manual:")
                and body.get("publish") is True
                and (not player.requires_arena_alignment or player.tracking)
                and can_publish
            ):
                room.anchor_id = anchor_id
                if is_offline_marker:
                    room.push_event(f"离线标定码 #{anchor_id.split(':', 1)[1]} 已绑定，等待头显扫码对齐", "info")
                else:
                    room.push_event("场地锚点已发布，等待头显定位", "info")
                published = True

            if published or restored_offset or previous_court != room.court_size or player.is_located(room.anchor_id, now) != prev_located:
                outbox.extend(self._collect_room_state_packets(room))
        self._dispatch_udp(outbox)

    def _handle_leave_room(self, body: Dict[str, Any], addr: Tuple[str, int]) -> None:
        cid = normalize_client_id(body.get("id"))
        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
        with self.lock:
            room_code = self.client_room.get(cid) if cid else None
            if not room_code and addr in self.addr_room:
                room_code, cid = self.addr_room[addr]
            if not room_code or not cid:
                return
            room = self.rooms.get(room_code)
            if room is not None:
                existing = room.players.get(cid)
                if existing is not None and existing.session_key and existing.addr is not None and existing.addr != addr:
                    return
            self.client_room.pop(cid, None)
            if self.addr_room.get(addr) == (room_code, cid):
                self.addr_room.pop(addr, None)
            self._sync_device_room_code(cid, "")
            if room is not None:
                removed = room.remove_player(cid)
                self._clear_player_addr(room_code, removed)
                self.log(f"LEAVE room={room.code} id={cid}")
                outbox.extend(self._collect_room_state_packets(room))
        self._dispatch_udp(outbox)

    def _handle_switch_team(self, body: Dict[str, Any], addr: Tuple[str, int], now: float) -> None:
        cid = normalize_client_id(body.get("id"))
        raw_team = body.get("team", None)
        target_team = raw_team if (not isinstance(raw_team, bool) and raw_team in (TEAM_BLUE, TEAM_RED)) else None
        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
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
                if p.session_key and p.addr is not None and p.addr != addr:
                    return
                if not p.session_key and p.addr is not None and p.addr[0] != addr[0]:
                    return
                p.last_seen = now
                self._rebind_player_addr(room, p, addr)
            if room.switch_team(cid, target_team):
                self.log(f"SWITCH_TEAM room={room.code} id={cid} -> team={room.players[cid].team} slot={room.players[cid].slot}")
                outbox.extend(self._collect_room_state_packets(room))
        self._dispatch_udp(outbox)

    def _resolve_sender(self, raw_id: Any, addr: Tuple[str, int]) -> Tuple[Optional[ArenaRoom], Optional[PlayerState]]:
        cid = normalize_client_id(raw_id)
        mapped = self.addr_room.get(addr)
        if mapped and (not cid or mapped[1] == cid):
            room = self.rooms.get(mapped[0])
            if room is not None:
                player = room.players.get(mapped[1])
                if player is not None and not player.is_bot:
                    return room, player
        if cid:
            room_code = self.client_room.get(cid)
            if room_code and room_code in self.rooms:
                room = self.rooms[room_code]
                player = room.players.get(cid)
                if player is not None and not player.is_bot:
                    if not player.session_key and (player.addr is None or player.addr[0] == addr[0]):
                        return room, player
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

        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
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
            if room.combat_v4:
                requested = bool(s_on)
                if player.proto_version >= PROTO_V4 and len(data) >= POSE_STRUCT.size + HAND_STRUCT.size:
                    hand = HAND_STRUCT.unpack_from(data, POSE_STRUCT.size)
                    requested = bool(hand[10] & 2)
                    player.hand_wire = hand[:7] + (hand[7] if player.alive else 0, 0, 0, hand[10] & 1)
                    if room.state in (STATE_WAITING, STATE_COUNTDOWN) and min(2, hand[9]) != player.build:
                        player.build = min(2, hand[9])
                        room.configure_build(player, reset=True)
                        outbox.extend(self._collect_room_state_packets(room))
                player.set_shield(requested, now)
                s_on = int(player.shield_active)
            else:
                player.shield_active = bool(s_on)
            player.shield_pos = spos
            player.shield_rot = srot
            player.pose_dirty = True
            player.record_pose_history(now)

            # V3 clients receive 60Hz batched 0x04 POSE_BATCH snapshots in _sim_and_broadcast_loop;
            # legacy V2 clients still receive immediate individual 0x01 POSE packets (sent outside lock).
            has_legacy_peers = any(
                cid != player.client_id and not p.is_bot and p.addr is not None and p.proto_version < PROTO_V3
                for cid, p in room.players.items()
            )
            if has_legacy_peers:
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
                self._collect_relay_to_others(room, player.client_id, relay_pkt, max_proto=PROTO_V2, outbox=outbox)

        self._dispatch_udp(outbox)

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

        outbox: List[Tuple[bytes, Tuple[str, int]]] = []
        with self.lock:
            room, player = self._resolve_sender(raw_id, addr)
            if room is None or player is None:
                return
            player.last_seen = now
            self._rebind_player_addr(room, player, addr)
            if not room.mark_fire_seen(player.client_id, seq):
                return
            denied = room.state == STATE_PAUSED or not player.alive
            if room.touch_court:
                denied |= (room.state != STATE_PLAYING or not player.is_located(room.anchor_id, now)
                           or not room.court_contains(player.head_pos))
            if room.combat_v4:
                denied |= (room.state != STATE_PLAYING or not player.can_fire(now, bool(charged))
                           or not room.court_contains(player.head_pos))
            if denied:
                if player.proto_version >= PROTO_V4:
                    outbox.append((FIRE_REJECT_STRUCT.pack(MSG_FIRE_REJECT, seq), addr))
            else:
                origin = sanitize_vec3((ox, oy, oz), tuple(player.head_pos))
                direction = sanitize_vec3((dx, dy, dz), (0.0, 0.0, 1.0 if player.team == TEAM_BLUE else -1.0))
                lag_comp = clamp(player.rtt_ms * 0.0005, 0.0, LAG_COMP_MAX_SEC) if player.rtt_ms > 0.0 else 0.0
                player.last_fire_at = now
                player.fire_pulse = (player.fire_pulse + 1) & 255
                player.pose_dirty = True
                orb = room.spawn_orb(player, origin, direction, bool(charged), player.team, lag_comp_sec=lag_comp)
                self._broadcast_orb(room, player, orb, now, outbox, seq)

        self._dispatch_udp(outbox)

    def _broadcast_orb(
        self, room: ArenaRoom, player: PlayerState, orb: EnergyOrb, now: float,
        outbox: List[Tuple[bytes, Tuple[str, int]]], client_seq: int = -1,
    ) -> None:
        packet = FIRE_STRUCT.pack(MSG_FIRE, player.slot, encode_client_id_8(player.client_id),
                                 orb.orb_id, *orb.pos, *orb.direction, int(orb.charged), player.team)
        self._collect_fire_relay(room, player.client_id, packet, now, outbox, orb, client_seq)

    # ---- Simulation & Background Loops ----

    def _tick_room(
        self,
        room: ArenaRoom,
        dt: float,
        now: float,
        outbox: Optional[List[Tuple[bytes, Tuple[str, int]]]] = None,
    ) -> None:
        direct_dispatch = outbox is None
        buf: List[Tuple[bytes, Tuple[str, int]]] = [] if direct_dispatch else outbox
        state_changed = False

        # 1. Timeout disconnected real players (skip while PAUSED so headsets can recover; 45s in SUMMARY)
        if room.state != STATE_PAUSED:
            timeout_sec = SUMMARY_PLAYER_TIMEOUT_SEC if room.state == STATE_SUMMARY else PLAYER_TIMEOUT_SEC
            expired_ids = [
                cid for cid, p in room.players.items()
                if not p.is_bot and now - p.last_seen > (
                    CALIBRATED_LOBBY_TIMEOUT_SEC if room.state == STATE_WAITING and p.court_sample_id
                    else timeout_sec
                )
            ]
            for cid in expired_ids:
                removed = room.remove_player(cid)
                self.client_room.pop(cid, None)
                self._clear_player_addr(room.code, removed)
                self._sync_device_room_code(cid, "")
                self.log(f"TIMEOUT room={room.code} id={cid}")
                state_changed = True

        # 1b. Auto-pause & resume when PICO headsets lose connection or shared-anchor tracking
        if room.state in (STATE_COUNTDOWN, STATE_PLAYING) and room.has_pico_players() and not room.ready_to_play(now):
            room.paused_from = room.state
            room.paused_at = now
            room.state = STATE_PAUSED
            room.orbs.clear()
            room.push_event("有设备断线或未定位，比赛已暂停", "match")
            buf.extend(self._collect_room_state_packets(room))
            if direct_dispatch:
                self._dispatch_udp(buf)
            return

        if room.state == STATE_PAUSED:
            if room.has_pico_players() and not room.ready_to_play(now):
                return
            paused_for = max(0.0, now - room.paused_at)
            for p in room.players.values():
                if not p.alive and p.respawn_at > 0.0:
                    p.respawn_at += paused_for
                if p.invuln_until > room.paused_at:
                    p.invuln_until += paused_for
                if p.shield_broken_until > room.paused_at:
                    p.shield_broken_until += paused_for
                if p.damage_protected_until > room.paused_at:
                    p.damage_protected_until += paused_for
                if p.overload_until > room.paused_at:
                    p.overload_until += paused_for
                if p.overdrive_until > room.paused_at:
                    p.overdrive_until += paused_for
                p.last_strike = None
                p.pose_history.clear()
                if p.hit_flash_until > room.paused_at:
                    p.hit_flash_until += paused_for
            room.state = room.paused_from
            room.paused_at = 0.0
            room.push_event("设备已恢复，继续比赛", "match")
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
                if room.overtime and p.alive:
                    p.gain_energy(OVERTIME_ENERGY_PER_SEC * dt)
                if room.combat_v4 and p.alive and p.shield_hp == 0 and now >= p.shield_broken_until:
                    p.shield_hp = p.max_shield_hp
                    p.shield_revision += 1
                    p.shield_broken_until = 0.0
                    p.pose_dirty = True
                    state_changed = True
                if not p.alive and now >= p.respawn_at:
                    p.alive = True
                    p.petals = room.max_petals
                    p.invuln_until = now + SPAWN_INVULN_SEC
                    if room.combat_v4:
                        room.configure_build(p, reset=True)
                    room.push_event(f"{p.name} respawned", "info")
                    state_changed = True
            if room.time_left <= 0.0:
                if room.combat_v4 and room.rules.overtime_enabled and not room.overtime and room.blue_score == room.red_score:
                    room.begin_overtime()
                else:
                    room.finish_match()
                state_changed = True

        # 3. Advance demo bots (smooth movement, head aim quaternion, shields, firing)
        self._tick_demo_bots(room, dt, now, buf)

        # 4. Advance flying energy orbs + lag-compensated authoritative hit detection
        hit_changed = self._tick_orbs(room, dt, now, buf)
        if hit_changed:
            state_changed = True

        # 5. Flush batched V3 pose snapshot (1 compact UDP packet per V3 player per 60Hz tick)
        self._collect_pose_batch_packets(room, now, buf)

        # 6. Advance impact shockwave visual effects
        if room.impacts:
            alive_impacts: List[ImpactEffect] = []
            for eff in room.impacts:
                eff.age += dt
                if eff.age < eff.ttl:
                    alive_impacts.append(eff)
            room.impacts = alive_impacts

        if state_changed:
            buf.extend(self._collect_room_state_packets(room))
        if direct_dispatch:
            self._dispatch_udp(buf)

    def _tick_demo_bots(
        self,
        room: ArenaRoom,
        dt: float,
        now: float,
        outbox: Optional[List[Tuple[bytes, Tuple[str, int]]]] = None,
    ) -> None:
        bots = [p for p in room.players.values() if p.is_bot]
        if not bots:
            return

        direct_dispatch = outbox is None
        buf: List[Tuple[bytes, Tuple[str, int]]] = [] if direct_dispatch else outbox
        has_real_clients = any((not p.is_bot and p.addr is not None) for p in room.players.values())
        has_legacy_clients = any(
            (not p.is_bot and p.addr is not None and p.proto_version < PROTO_V3)
            for p in room.players.values()
        )

        activated = False
        poses = {player.client_id: tuple(player.head_pos) for player in room.players.values()}
        for bot in bots:
            t = now + bot.bot_phase
            active_play = room.state == STATE_PLAYING and bot.alive
            self._move_bot(room, bot, poses, t, dt, active_play)
            enemies = [p for p in room.players.values() if p.team != bot.team and p.alive]
            target = min(enemies, key=lambda p: math.hypot(p.head_pos[0] - bot.head_pos[0], p.head_pos[2] - bot.head_pos[2])
                         + .34 * (p.petals > 1), default=None)
            if target:
                aim = [target.head_pos[0] + math.sin(t * 2.1) * .14,
                       max(.55, target.head_pos[1] - .36) + math.cos(t * 1.7) * .08, target.head_pos[2]]
            else:
                aim = [bot.head_pos[0], 1.24, 3.2 if bot.team == TEAM_BLUE else -.6]
            bot.head_rot = quat_from_look_dir(*(a - b for a, b in zip(aim, bot.head_pos)))

            self._defend_bot(room, bot, now, active_play)
            if bot.shield_active:
                forward = quat_rotate_vec(bot.head_rot, (0.0, 0.0, 1.0))
                point = bot.combat_pose(now).chest
                bot.shield_pos = [point[0] + forward[0] * .61, point[1] + .03, point[2] + forward[2] * .61]
            if active_play and room.activate_overdrive(bot, now):
                activated = True
            self._aim_and_fire_bot(room, bot, target, aim, now, dt, active_play, has_real_clients, buf)
            bot.record_pose_history(now)

            # Stream bot POSE to real UDP clients (V3 clients receive via batched 0x04 POSE_BATCH!)
            if has_real_clients:
                pseq = bot.bot_seq
                bot.bot_seq += 1
                bot.pose_dirty = True
                if has_legacy_clients:
                    ppkt = POSE_STRUCT.pack(
                        MSG_POSE,
                        bot.slot,
                        encode_client_id_8(bot.client_id),
                        pseq,
                        bot.head_pos[0], bot.head_pos[1], bot.head_pos[2],
                        bot.head_rot[0], bot.head_rot[1], bot.head_rot[2], bot.head_rot[3],
                        1 if bot.shield_active else 0,
                        bot.shield_pos[0], bot.shield_pos[1], bot.shield_pos[2],
                        bot.shield_rot[0], bot.shield_rot[1], bot.shield_rot[2], bot.shield_rot[3],
                        int(clamp(bot.petals, 0, 255)),
                        int(bot.ko),
                    )
                    self._collect_relay_to_others(room, bot.client_id, ppkt, max_proto=PROTO_V2, outbox=buf)

        if activated:
            buf.extend(self._collect_room_state_packets(room))
        if direct_dispatch:
            self._dispatch_udp(buf)

    @staticmethod
    def _move_bot(room: ArenaRoom, bot: PlayerState, poses: Dict[str, Tuple[float, ...]],
                  t: float, dt: float, active: bool) -> None:
        if room.state not in (STATE_WAITING, STATE_COUNTDOWN, STATE_PLAYING) or not bot.alive:
            return
        x = bot.bot_home_x + math.sin(t * 1.15) * (1.05 if active else .22)
        z = bot.bot_home_z + math.cos(t * .85) * (.52 if active else .12)
        old_x, _, old_z = poses[bot.client_id]
        for teammate in room.players.values():
            if teammate is bot or teammate.team != bot.team or not teammate.alive:
                continue
            tx, _, tz = poses[teammate.client_id]
            dx, dz = old_x - tx, old_z - tz
            distance = math.hypot(dx, dz)
            if (active and not teammate.is_bot and 0 < distance < 2.4 and math.sin(t * .43) > .72):
                # Periodically hold a near shoulder lane for the headset proximity check.
                x, z = tx + dx / distance * .78, tz + dz / distance * .78
            spacing = 1.03 if teammate.is_bot else .71
            dx, dz = x - tx, z - tz
            distance = math.hypot(dx, dz)
            if distance < spacing:
                if distance < 1e-5:
                    dx, dz, distance = (1.0 if bot.slot > teammate.slot else -1.0), 0.0, 1.0
                x, z = tx + dx / distance * spacing, tz + dz / distance * spacing
        lo, hi = (-1.36, 1.15) if bot.team == TEAM_BLUE else (1.95, 4.46)
        half_width = 2.55
        if room.court_size:
            half_width = room.court_size[0] / 2 - .25
            half_length = room.court_size[1] / 2
            lo, hi = ((COURT_MID_Z - half_length + .25, COURT_MID_Z - .25)
                      if bot.team == TEAM_BLUE else (COURT_MID_Z + .25, COURT_MID_Z + half_length - .25))
        x, z = clamp(x, -half_width, half_width), clamp(z, lo, hi)
        blend = 1.0 - math.exp(-3.5 * dt)
        crouch = .22 * max(0.0, math.sin(t * 1.9 + .7)) if active else 0.0
        bot.head_pos = [clamp(old_x + (x - old_x) * blend, -half_width, half_width), 1.62 - crouch + math.sin(t * 2.6) * .03,
                        clamp(old_z + (z - old_z) * blend, lo, hi)]

    def _defend_bot(self, room: ArenaRoom, bot: PlayerState, now: float, active: bool) -> None:
        if not active or now >= bot.bot_shield_until:
            bot.set_shield(False, now)
        if not active or now < bot.bot_shield_cd_until or bot.shield_active or bot.shield_hp <= 0:
            return
        point = bot.combat_pose(now).chest
        nearest = .40
        threat = None
        for orb in room.orbs:
            if orb.team == bot.team:
                continue
            hit = self._sphere_hit(orb.pos, orb.direction, point, CHEST_RADIUS_M + orb.radius + .15,
                                   min(nearest, max(0.0, orb.ttl - orb.age)) * orb.speed)
            if hit is not None and hit / orb.speed < nearest:
                nearest, threat = hit / orb.speed, orb
        if threat is None or bot.bot_threat_id == threat.orb_id:
            return
        bot.bot_threat_id = threat.orb_id
        if random.random() >= .76:
            return
        bot.set_shield(True, now)
        bot.bot_shield_until = now + random.uniform(.43, .98)
        bot.bot_shield_cd_until = now + random.uniform(1.07, 1.90)
        bot.shield_rot = quat_from_look_dir(*(-value for value in threat.direction))

    def _aim_and_fire_bot(self, room: ArenaRoom, bot: PlayerState, target: Optional[PlayerState], aim: List[float],
                          now: float, dt: float, active: bool, relay: bool,
                          outbox: List[Tuple[bytes, Tuple[str, int]]]) -> None:
        ready = active and target is not None and now >= bot.bot_next_fire
        charged = bot.bot_heavy_next
        if ready and not bot.shield_active:
            bot.bot_charge += dt * (1.5 if now < bot.overdrive_until else 1.0)
        forward = quat_rotate_vec(bot.head_rot, (0.0, 0.0, 1.0))
        right = quat_rotate_vec(bot.head_rot, (1.0, 0.0, 0.0))
        lift = clamp(bot.bot_charge / .58, 0.0, 1.0)
        hand = [h + f * (.26 + .19 * lift) + r * .24 for h, f, r in zip(bot.head_pos, forward, right)]
        hand[1] = bot.head_pos[1] - .48 + .19 * lift
        direction = [a - b for a, b in zip(aim, hand)]
        rotation = quat_from_look_dir(*direction)
        bot.hand_wire = (*[round(value * 100) for value in hand], *[round(q * 32767) for q in rotation],
                         round(255 * clamp(bot.bot_charge, 0.0, 1.0)), 0, 0, int(bot.alive))
        if not ready or bot.bot_charge < (.58 if charged else (.0 if bot.shield_active else .11)):
            return
        if room.combat_v4 and not bot.can_fire(now, charged):
            return
        direction = [value + random.uniform(-.12, .12) for value in direction]
        orb = room.spawn_orb(bot, hand, direction, charged, bot.team, from_bot=True)
        bot.last_fire_at = now
        bot.bot_charge = 0.0
        bot.bot_heavy_next = not charged
        bot.bot_next_fire = now + random.uniform(.48, .88)
        bot.fire_pulse = (bot.fire_pulse + 1) & 255
        if relay:
            self._broadcast_orb(room, bot, orb, now, outbox)

    @staticmethod
    def _sphere_hit(
        start: List[float],
        direction: List[float],
        center: List[float],
        radius: float,
        travel: float,
    ) -> Optional[float]:
        offset = [start[i] - center[i] for i in range(3)]
        distance_sq = sum(value * value for value in offset) - radius * radius
        if distance_sq <= 0.0:
            return 0.0
        projection = sum(offset[i] * direction[i] for i in range(3))
        discriminant = projection * projection - distance_sq
        if projection >= 0.0 or discriminant < 0.0:
            return None
        entry = -projection - math.sqrt(discriminant)
        return entry if entry <= travel else None

    @staticmethod
    def _shield_hit(
        start: List[float],
        direction: List[float],
        center: List[float],
        rotation: List[float],
        travel: float,
    ) -> Optional[float]:
        normal = quat_rotate_vec(rotation, (0.0, 0.0, 1.0))
        approach = sum(direction[i] * normal[i] for i in range(3))
        if abs(approach) < 0.0001:
            return None
        offset = [start[i] - center[i] for i in range(3)]
        distance = -sum(offset[i] * normal[i] for i in range(3)) / approach
        if not 0.0 <= distance <= travel:
            return None
        radius_sq = sum((offset[i] + direction[i] * distance) ** 2 for i in range(3))
        return distance if radius_sq <= SHIELD_BLOCK_RADIUS_M ** 2 else None

    def _tick_orbs(
        self,
        room: ArenaRoom,
        dt: float,
        now: float,
        outbox: Optional[List[Tuple[bytes, Tuple[str, int]]]] = None,
    ) -> bool:
        if not room.orbs:
            return False
        direct_dispatch = outbox is None
        buf: List[Tuple[bytes, Tuple[str, int]]] = [] if direct_dispatch else outbox
        state_changed = False
        remaining: List[EnergyOrb] = []
        reflected: List[Tuple[PlayerState, List[float], List[float]]] = []
        check_combat = room.state == STATE_PLAYING

        half_width = room.court_size[0] / 2 if room.court_size else 4.6
        min_z = COURT_MID_Z - room.court_size[1] / 2 if room.court_size else COURT_WALL_MIN_Z
        max_z = COURT_MID_Z + room.court_size[1] / 2 if room.court_size else COURT_WALL_MAX_Z
        for orb in room.orbs:
            start = orb.pos
            travel = min(dt, max(0.0, orb.ttl - orb.age)) * orb.speed
            orb.age += dt
            if room.combat_v4:
                # Clip the swept segment before contacts beyond the court are considered.
                for point, direction, lo, hi in zip(start, orb.direction, (-half_width, .05, min_z), (half_width, COURT_WALL_MAX_Y, max_z)):
                    if not lo <= point <= hi:
                        travel = -1.0
                        break
                    if direction != 0.0:
                        travel = min(travel, ((hi if direction > 0.0 else lo) - point) / direction)
                if travel <= 0.0:
                    continue
            closest = travel
            victim: Optional[PlayerState] = None
            blocked = False
            shield_age = math.inf

            if check_combat:
                for target in room.players.values():
                    if target.team == orb.team or not target.alive:
                        continue
                    rewind = min(LAG_COMP_MAX_SEC, orb.lag_comp_sec + target.rtt_ms * 0.0005)
                    sample_time = now - rewind
                    pose = target.sample_pose_at(sample_time, now) if rewind > .001 else target.combat_pose(now)
                    if pose.shield_active and (not room.combat_v4 or target.shield_hp > 0):
                        hit = self._shield_hit(start, orb.direction, pose.shield_pos, pose.shield_rot, closest)
                        if hit is not None and (victim is None or hit < closest):
                            closest, victim, blocked = hit, target, True
                            shield_age = (now if pose.time == now else sample_time) - pose.shield_raised_at
                    for center, radius in ((pose.chest, CHEST_RADIUS_M), (pose.head, HEAD_RADIUS_M)):
                        hit = self._sphere_hit(start, orb.direction, center, radius + orb.radius, closest)
                        if hit is not None and (victim is None or hit < closest):
                            closest, victim, blocked = hit, target, False

            orb.pos = [start[i] + orb.direction[i] * closest for i in range(3)]
            if victim is not None:
                attacker = room.players.get(orb.owner_id)
                damage = 0
                kind = HIT_BLOCK
                if blocked:
                    if room.combat_v4:
                        if 0.0 <= shield_age <= PARRY_WINDOW_SEC:
                            kind = HIT_PARRY
                            victim.parries += 1
                            victim.gain_energy(30)
                            room.tactical("parry", victim, attacker, orb.pos, now)
                            direction = [-value for value in orb.direction]
                            reflected.append((victim, [p + d * .012 for p, d in zip(orb.pos, direction)], direction))
                        else:
                            bonus = room.crossfire(attacker, victim, orb.direction, orb.pos, now)
                            victim.gain_energy(12)
                            if attacker is not None:
                                attacker.hits += 1
                                attacker.gain_energy(18)
                            victim.shield_hp = max(0, victim.shield_hp - (2 if orb.charged else 1) - bonus)
                            victim.shield_revision += 1
                            if victim.shield_hp == 0:
                                kind = HIT_SHATTER
                                victim.shield_active = False
                                victim.shield_broken_until = now + SHIELD_RECHARGE_SEC
                                victim.overload_until = now + SHIELD_OVERLOAD_SEC
                                victim.pose_history.clear()
                                victim.pose_dirty = True
                                if attacker is not None:
                                    attacker.breaks += 1
                                    room.tactical("shieldBreak", attacker, victim, orb.pos, now)
                        self._guardian_save(room, orb, victim, now)
                        state_changed = True
                    name = {HIT_BLOCK: "shield", HIT_PARRY: "parry", HIT_SHATTER: "shieldBreak"}[kind]
                    room.add_impact(orb.pos, name, victim.team, ttl=.65 if kind == HIT_SHATTER else .4,
                                    incoming=(tuple(orb.direction),) if kind == HIT_PARRY else ())
                elif now >= max(victim.invuln_until, victim.damage_protected_until):
                    bonus = room.crossfire(attacker, victim, orb.direction, orb.pos, now) if room.combat_v4 else 0
                    damage = orb.damage + bonus
                    room.apply_authoritative_hit(attacker, victim, damage, now, orb.pos)
                    if room.decisive_ko:
                        orb.trail.append(list(orb.pos))
                        room.decisive_orb = orb.to_dict()
                    kind = HIT_BODY
                    state_changed = True
                elif room.combat_v4:
                    kind = HIT_PROTECTED
                else:
                    continue
                packet = HIT_STRUCT.pack(MSG_HIT, orb.owner_slot, encode_client_id_8(victim.client_id), orb.orb_id, damage)
                detail = HIT_V4_STRUCT.pack(kind, victim.shield_hp, victim.shield_revision, *orb.pos) if room.combat_v4 else None
                self._collect_hit_broadcast(room, packet, now, buf, detail)
                if room.state != STATE_PLAYING:
                    remaining.clear()
                    break
                continue

            x, y, z = orb.pos
            if (
                orb.age < orb.ttl
                and abs(x) <= half_width
                and 0.05 <= y <= COURT_WALL_MAX_Y
                and min_z <= z <= max_z
            ):
                orb.trail.append(list(orb.pos))
                remaining.append(orb)

        room.orbs = remaining
        if room.state == STATE_PLAYING:
            for player, origin, direction in reflected:
                orb = room.spawn_orb(player, origin, direction, True, player.team)
                self._broadcast_orb(room, player, orb, now, buf)
        if direct_dispatch:
            self._dispatch_udp(buf)
        return state_changed

    def _guardian_save(self, room: ArenaRoom, orb: EnergyOrb, blocker: PlayerState, now: float) -> None:
        start = [p + d * .012 for p, d in zip(orb.pos, orb.direction)]
        saved = None
        nearest = GUARDIAN_RANGE - .012
        for teammate in room.players.values():
            if teammate is blocker or teammate.team != blocker.team or not teammate.alive:
                continue
            if teammate.petals != 1 and now >= teammate.overload_until:
                continue
            rewind = min(LAG_COMP_MAX_SEC, orb.lag_comp_sec + teammate.rtt_ms * .0005)
            pose = teammate.sample_pose_at(now - rewind, now) if rewind > .001 else teammate.combat_pose(now)
            for center, radius in ((pose.chest, CHEST_RADIUS_M), (pose.head, HEAD_RADIUS_M)):
                if sum((x - p) * d for x, p, d in zip(center, start, orb.direction)) <= 0:
                    continue
                hit = self._sphere_hit(start, orb.direction, center, radius + orb.radius, nearest)
                if hit is not None and hit < nearest:
                    saved, nearest = teammate, hit
        if saved is not None:
            blocker.saves += 1
            blocker.gain_energy(25)
            room.tactical("guardian", blocker, saved, orb.pos, now)

    def _send_discovery_beacon(self) -> None:
        beacon = self.build_discovery_beacon()
        for baddr in self.broadcast_addrs:
            target = (baddr, self.discovery_port)
            if os.name == "nt" and self.host == "0.0.0.0" and baddr == "255.255.255.255":
                # A wildcard socket can broadcast on the default adapter and miss the Wi-Fi.
                for ip in self.lan_ips:
                    try:
                        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sender:
                            sender.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
                            sender.bind((ip, 0))
                            sender.sendto(beacon, target)
                    except OSError:
                        continue
            self._send_datagram(beacon, target)

    def _udp_recv_loop(self) -> None:
        sock = self._udp_sock
        assert sock is not None
        header = self._lan_header
        while not self._stop_event.is_set():
            try:
                data, addr = sock.recvfrom(4096 + len(header))
            except socket.timeout:
                continue
            except OSError:
                if self._stop_event.is_set():
                    break
                continue
            try:
                if data.startswith(header):
                    self.handle_udp_packet(data[len(header):], addr)
            except Exception as exc:
                self.log(f"UDP packet error from {addr}: {exc}")

    def _sim_and_broadcast_loop(self) -> None:
        """Fixed-deadline 60Hz combat + V3 pose batch loop; zero UDP I/O or pruning under self.lock."""
        tick_dt = 1.0 / TICK_RATE_HZ
        last_tick = time.monotonic()
        next_tick = last_tick + tick_dt
        last_heartbeat = last_tick

        while not self._stop_event.is_set():
            now = time.monotonic()
            dt = clamp(now - last_tick, 0.001, 0.05)
            last_tick = now

            outbox: List[Tuple[bytes, Tuple[str, int]]] = []
            with self.lock:
                for room in list(self.rooms.values()):
                    if room.mobile_frame and now - room.mobile_frame[0] >= 2:
                        room.mobile_frame = None
                    self._tick_room(room, dt, now, outbox)

                if now - last_heartbeat >= HEARTBEAT_INTERVAL_SEC:
                    last_heartbeat = now
                    for room in list(self.rooms.values()):
                        outbox.extend(self._collect_room_state_packets(room))

                if self._delayed_sends:
                    pending: List[Tuple[float, bytes, Tuple[str, int]]] = []
                    for due_at, pkt, dst in self._delayed_sends:
                        if now >= due_at:
                            outbox.append((pkt, dst))
                        else:
                            pending.append((due_at, pkt, dst))
                    self._delayed_sends = pending

            # Dispatch all UDP packets strictly outside self.lock
            self._dispatch_udp(outbox)

            now_after = time.monotonic()
            if next_tick < now_after - tick_dt * 2.0:
                next_tick = now_after + tick_dt
            else:
                next_tick += tick_dt
            sleep_for = next_tick - now_after
            if sleep_for > 0.0005:
                self._stop_event.wait(sleep_for)

    def _beacon_and_prune_loop(self) -> None:
        """Separate 1Hz maintenance thread for LAN discovery beacons and non-blocking pruning."""
        last_beacon = time.monotonic() - BEACON_INTERVAL_SEC  # Broadcast immediately on startup
        last_prune = time.monotonic()
        while not self._stop_event.is_set():
            now = time.monotonic()
            if now - last_beacon >= BEACON_INTERVAL_SEC:
                last_beacon = now
                self._send_discovery_beacon()
            if now - last_prune >= PRUNE_INTERVAL_SEC:
                last_prune = now
                self.prune_devices(now)
            self._stop_event.wait(0.25)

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
            disable_nagle_algorithm = True

            def log_message(self, format: str, *args: Any) -> None:
                return  # Keep console clean (avoid 30fps poll/SSE spam)

            def _is_local_console(self) -> bool:
                host = self.headers.get("Host", "").lower()
                origin = self.headers.get("Origin", "")
                return (
                    self.client_address[0] in {"127.0.0.1", "::1"}
                    and bool(re.fullmatch(r"(?:localhost|127[.]0[.]0[.]1|\[::1\])(?::\d+)?", host))
                    and (not origin or origin in {f"http://{host}", f"https://{host}"})
                )

            def _send_cors(self) -> None:
                self.send_header("Access-Control-Allow-Origin", "*")
                self.send_header("Access-Control-Allow-Methods", "GET, POST, PATCH, DELETE, OPTIONS")
                self.send_header("Access-Control-Allow-Headers", "Content-Type, If-None-Match, If-Match")
                self.send_header("Access-Control-Expose-Headers", "ETag, Location")

            def _read_raw_body(self, max_bytes: int = MAX_SDP_BYTES) -> bytes:
                has_te, tokens, te_desc = self._parse_transfer_encoding()
                if has_te:
                    if tokens == ["chunked"]:
                        return self._read_chunked_with_timeout(max_bytes)
                    raise _HttpBodyError(
                        HTTPStatus.NOT_IMPLEMENTED,
                        f"Unsupported Transfer-Encoding: {te_desc}",
                        close_conn=True,
                    )
                cl_values = self.headers.get_all("Content-Length") or []
                if len(cl_values) > 1:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Multiple Content-Length headers", close_conn=True)
                raw_len = cl_values[0] if cl_values else None
                if raw_len is None or not str(raw_len).strip():
                    return b""
                try:
                    length = int(str(raw_len).strip())
                except ValueError as exc:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid Content-Length", close_conn=True) from exc
                if length < 0:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid Content-Length", close_conn=True)
                if length == 0:
                    return b""
                if length > max_bytes:
                    raise _HttpBodyError(HTTPStatus.REQUEST_ENTITY_TOO_LARGE, "Request Entity Too Large", close_conn=True)
                return self._read_fixed_body(length, "Incomplete request body")

            def _send_whep_proxy_response(
                self,
                status: int,
                headers: Dict[str, str],
                body: bytes,
                mtx_path: str = "",
            ) -> None:
                self.send_response(status)
                self._send_cors()
                ctype = headers.get("content-type", "application/sdp" if body else "text/plain")
                self.send_header("Content-Type", ctype)
                self.send_header("Cache-Control", "no-store")
                etag = headers.get("etag")
                if etag:
                    self.send_header("ETag", etag)
                loc = headers.get("location")
                if loc and mtx_path:
                    # Rewrite MediaMTX /<path>/whep/<session> -> /api/whep-session/<path>/<session>
                    loc_parts = [p for p in urllib.parse.urlparse(loc).path.strip("/").split("/") if p]
                    if len(loc_parts) >= 3 and loc_parts[-2] == "whep" and MEDIAMTX_SESSION_RE.match(loc_parts[-1]):
                        self.send_header("Location", f"/api/whep-session/{mtx_path}/{loc_parts[-1]}")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                if body:
                    self.wfile.write(body)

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

            def _read_chunked_body(self, max_bytes: int = 65536) -> bytes:
                chunks: List[bytes] = []
                total = 0
                while True:
                    line = self.rfile.readline(4096)
                    if not line:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked body", close_conn=True)
                    if not line.endswith(b"\n"):
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Chunk header too long", close_conn=True)
                    size_str = line.split(b";", 1)[0].strip()
                    if not size_str:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid chunk size", close_conn=True)
                    try:
                        chunk_size = int(size_str, 16)
                    except ValueError as exc:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Invalid chunk size", close_conn=True) from exc
                    if chunk_size < 0:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Negative chunk size", close_conn=True)
                    if chunk_size == 0:
                        max_trailer_lines = 64
                        max_trailer_bytes = 16384
                        trailer_lines = 0
                        trailer_bytes = 0
                        while True:
                            trailer = self.rfile.readline(4096)
                            if not trailer:
                                raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked trailer", close_conn=True)
                            if not trailer.endswith(b"\n"):
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "Chunked trailer line too long",
                                    close_conn=True,
                                )
                            trailer_lines += 1
                            trailer_bytes += len(trailer)
                            if trailer_lines > max_trailer_lines or trailer_bytes > max_trailer_bytes:
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "Chunked trailer too large",
                                    close_conn=True,
                                )
                            if trailer in (b"\r\n", b"\n"):
                                break
                        break
                    total += chunk_size
                    if total > max_bytes:
                        raise _HttpBodyError(
                            HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                            "Request Entity Too Large",
                            close_conn=True,
                        )
                    data = self.rfile.read(chunk_size)
                    if len(data) != chunk_size:
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Incomplete chunked data", close_conn=True)
                    chunks.append(data)
                    crlf = self.rfile.read(2)
                    if crlf != b"\r\n":
                        raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Malformed chunk terminator", close_conn=True)
                return b"".join(chunks)

            def _parse_transfer_encoding(self) -> Tuple[bool, List[str], str]:
                values = self.headers.get_all("Transfer-Encoding") or []
                if not values:
                    return False, [], ""
                tokens: List[str] = []
                for val in values:
                    for part in str(val).split(","):
                        tok = part.strip().lower()
                        if tok:
                            tokens.append(tok)
                return True, tokens, ", ".join(str(v).strip() for v in values)

            def _read_chunked_with_timeout(self, max_bytes: int) -> bytes:
                prev_timeout = self.connection.gettimeout()
                try:
                    self.connection.settimeout(HTTP_BODY_TIMEOUT_SEC)
                    return self._read_chunked_body(max_bytes)
                except (TimeoutError, socket.timeout) as exc:
                    raise _HttpBodyError(HTTPStatus.REQUEST_TIMEOUT, "Request body timeout", close_conn=True) from exc
                finally:
                    try:
                        self.connection.settimeout(prev_timeout)
                    except OSError:
                        pass

            def _read_fixed_body(self, length: int, incomplete_msg: str) -> bytes:
                prev_timeout = self.connection.gettimeout()
                try:
                    self.connection.settimeout(HTTP_BODY_TIMEOUT_SEC)
                    raw = self.rfile.read(length)
                except (TimeoutError, socket.timeout) as exc:
                    raise _HttpBodyError(HTTPStatus.REQUEST_TIMEOUT, "Request body timeout", close_conn=True) from exc
                finally:
                    try:
                        self.connection.settimeout(prev_timeout)
                    except OSError:
                        pass
                if len(raw) != length:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, incomplete_msg, close_conn=True)
                return raw

            def _read_json_body(self, max_bytes: int = 65536) -> Dict[str, Any]:
                has_te, tokens, te_desc = self._parse_transfer_encoding()
                if has_te:
                    if tokens == ["chunked"]:
                        raw = self._read_chunked_with_timeout(max_bytes)
                        if not raw:
                            return {}
                        parsed = json.loads(raw.decode("utf-8"))
                        if not isinstance(parsed, dict):
                            raise ValueError("JSON body must be an object")
                        return parsed
                    raise _HttpBodyError(
                        HTTPStatus.NOT_IMPLEMENTED,
                        f"Unsupported Transfer-Encoding: {te_desc}",
                        close_conn=True,
                    )

                cl_values = self.headers.get_all("Content-Length") or []
                if len(cl_values) > 1:
                    raise _HttpBodyError(HTTPStatus.BAD_REQUEST, "Multiple Content-Length headers", close_conn=True)
                raw_len = cl_values[0] if cl_values else None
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
                if length > max_bytes:
                    raise _HttpBodyError(
                        HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                        "Request Entity Too Large",
                        close_conn=True,
                    )
                raw = self._read_fixed_body(length, "Incomplete JSON body")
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

                if path in ("/mobile", "/court-print","/box-print"):
                    name = {"/mobile":"mobile.html","/court-print":"court-print.html","/box-print":"box-print.html"}[path]
                    raw = (server_ref.dashboard_path.parent / name).read_bytes()
                    self.send_response(200)
                    self.send_header("Content-Type", "text/html; charset=utf-8")
                    self.send_header("Content-Length", str(len(raw)))
                    self.end_headers()
                    self.wfile.write(raw)
                    return
                if path == "/api/mobile.jpg":
                    code = query.get("code", [""])[0]
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
                        frame = room.mobile_frame if room and room.touch_court else None
                    if not self._is_local_console() or not frame or time.monotonic()-frame[0] >= 2:
                        self._send_json({"error":"等待本机移动机位"}, 404)
                        return
                    self.send_response(200)
                    self.send_header("Cache-Control", "no-store")
                    self.send_header("Content-Type", "image/jpeg")
                    self.send_header("Content-Length", str(len(frame[1])))
                    self.end_headers()
                    self.wfile.write(frame[1])
                    return

                if path in ("/cast-preview", "/api/cast-preview", "/api/cast-preview.mjpg"):
                    if not self._is_local_console() or self.headers.get("Sec-Fetch-Site") == "cross-site":
                        self._send_json({"error": "预览仅供本机使用"}, HTTPStatus.FORBIDDEN)
                        return
                    if path == "/api/cast-preview":
                        self._send_json(server_ref.system_cast_status(CAST_PREVIEW_ID))
                        return
                    if path == "/api/cast-preview.mjpg":
                        self._handle_fpv_mjpeg(CAST_PREVIEW_ID)
                        return

                if path in ("/", "/index.html", "/dashboard.html", "/scan-map", "/scan-demo", "/cast-preview"):
                    page = server_ref.dashboard_path
                    if path == "/cast-preview":
                        page = page.with_name("cast_preview.html")
                    if path == "/scan-map":
                        page = page.with_name("scan_map.html")
                    if path == "/scan-demo":
                        if not self._is_local_console():
                            self._send_json({"error": "实扫演示仅供本机打开。"}, HTTPStatus.FORBIDDEN)
                            return
                        page = server_ref.scan_demo_path
                    try:
                        html = page.read_bytes()
                    except OSError:
                        self._send_json({"error": f"{page.name} not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    if path == "/cast-preview":
                        self.send_header("X-Frame-Options", "DENY")
                    elif path != "/scan-demo":
                        self._send_cors()
                    self.send_header("Content-Type", "text/html; charset=utf-8")
                    self.send_header("Cache-Control", "no-cache")
                    self.send_header("Content-Length", str(len(html)))
                    self.end_headers()
                    self.wfile.write(html)
                    return

                if path in ("/marker-print", "/marker_board.html"):
                    try:
                        html = server_ref.marker_board_path.read_bytes()
                    except OSError:
                        self._send_json({"error": "marker_board.html not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", "text/html; charset=utf-8")
                    self.send_header("Cache-Control", "no-cache")
                    self.send_header("Content-Length", str(len(html)))
                    self.end_headers()
                    self.wfile.write(html)
                    return

                if path == "/yolo_seg_camera.js":
                    try:
                        js_bytes = server_ref.yolo_script_path.read_bytes()
                    except OSError:
                        self._send_json({"error": "yolo_seg_camera.js not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", "application/javascript; charset=utf-8")
                    self.send_header("Cache-Control", "no-cache")
                    self.send_header("Content-Length", str(len(js_bytes)))
                    self.end_headers()
                    self.wfile.write(js_bytes)
                    return

                if len(parts) == 3 and parts[:2] == ["vendor", "yolo"]:
                    fname = parts[2]
                    mime = YOLO_VENDOR_MIME.get(fname)
                    if not mime:
                        self._send_json({"error": "Unknown vendor asset"}, HTTPStatus.NOT_FOUND)
                        return
                    asset_path = server_ref.yolo_vendor_dir / fname
                    try:
                        blob = asset_path.read_bytes()
                    except OSError:
                        self._send_json({"error": f"Vendor asset missing: {fname}"}, HTTPStatus.NOT_FOUND)
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", mime)
                    self.send_header("Cache-Control", "public, max-age=86400")
                    self.send_header("Content-Length", str(len(blob)))
                    self.end_headers()
                    self.wfile.write(blob)
                    return

                if path == "/api/sideline/calibration":
                    self._send_json({
                        "ok": True,
                        "calibration": server_ref.get_sideline_calibration(),
                    })
                    return

                if len(parts) == 5 and parts[:2] == ["api", "rooms"] and parts[3:] == ["sideline-scan", "map"]:
                    self._send_json(server_ref.sideline_scan_map_snapshot(parts[2]))
                    return

                if len(parts) == 5 and parts[:2] == ["api", "rooms"] and parts[3:] == ["sideline-scan", "status"]:
                    self._send_json(server_ref.sideline_scan_progress(parts[2]))
                    return

                if path == "/api/info":
                    self._send_json({
                        "version": "V2",
                        "proto": PROTO_V3,
                        "buildHash": server_ref.build_hash,
                        "tickRate": TICK_RATE_HZ,
                        "cloudRoomCodes": bool(server_ref.room_code_url),
                        "directorJoinEnabled": self._is_local_console(),
                        "scanDemoReady": self._is_local_console() and server_ref.scan_demo_path.is_file(),
                        "udpPort": server_ref.udp_port,
                        "httpPort": server_ref.http_port,
                        "discoveryPort": server_ref.discovery_port,
                        "lanIps": server_ref.lan_ips,
                        "serverNet": server_ref._get_server_net_info(force_refresh=True),
                        "media": server_ref._get_media_status(),
                        "yolo": server_ref._get_yolo_status(),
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
                    snap = server_ref._build_spectator_state_unlocked_fpv(code, now)
                    if snap is None:
                        self._send_json({"error": "Room not found", "rooms": []}, HTTPStatus.NOT_FOUND)
                        return
                    self._send_json(snap)
                    return

                if path == "/api/stream":
                    code = (query.get("code") or [None])[0]
                    self._handle_sse_stream(code)
                    return

                if len(parts) == 4 and parts[:2] == ["api", "fpv"] and parts[3] == "systemcast":
                    cid = urllib.parse.unquote(parts[2])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    self._send_json(server_ref.system_cast_status(cid))
                    return

                # GET /api/fpv/<client_id>.jpg (supports ETag/If-None-Match 304 + wakes on-demand FPV)
                if len(parts) == 3 and parts[:2] == ["api", "fpv"] and parts[2].endswith(".jpg"):
                    cid = urllib.parse.unquote(parts[2][:-4])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    watch_lvl = 1 if (query.get("wall") or [None])[0] == "1" else 2
                    server_ref._register_fpv_watch(cid, level=watch_lvl)
                    now = time.monotonic()
                    slot = server_ref._get_fpv_slot(cid)
                    frame: Optional[bytes] = None
                    frame_seq = 0
                    if slot is not None:
                        with slot.cond:
                            if slot.frame is not None and (now - slot.updated_at) <= FPV_TTL_SEC:
                                frame = slot.frame
                                frame_seq = slot.seq
                    if frame is None:
                        self._send_json({"error": "No FPV frame"}, HTTPStatus.NOT_FOUND)
                        return
                    etag = f'"{frame_seq}"'
                    inm = (self.headers.get("If-None-Match") or "").strip()
                    if inm and inm == etag:
                        self.send_response(HTTPStatus.NOT_MODIFIED)
                        self._send_cors()
                        self.send_header("ETag", etag)
                        self.send_header("Cache-Control", "no-cache")
                        self.send_header("Content-Length", "0")
                        self.end_headers()
                        return
                    self.send_response(HTTPStatus.OK)
                    self._send_cors()
                    self.send_header("Content-Type", "image/jpeg")
                    self.send_header("ETag", etag)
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
                if cid == CAST_PREVIEW_ID:
                    self.send_header("Cross-Origin-Resource-Policy", "same-origin")
                else:
                    self._send_cors()
                self.send_header("Content-Type", "multipart/x-mixed-replace; boundary=frame")
                self.send_header("Cache-Control", "no-store, no-cache")
                self.send_header("Connection", "close")
                self.send_header("X-Accel-Buffering", "no")
                self.end_headers()

                server_ref._enter_fpv_mjpeg_viewer(cid)
                last_seq = -1
                active_slot: Optional[FpvSlot] = None
                try:
                    while not server_ref._stop_event.is_set():
                        if cid == CAST_PREVIEW_ID and server_ref.system_cast_status(cid)["ended"]:
                            return
                        with server_ref._fpv_lock:
                            slot = server_ref._get_fpv_slot_unlocked(cid, time.monotonic())
                            if slot is None:
                                active_slot = None
                                last_seq = -1
                                server_ref._fpv_created_cond.wait(timeout=0.5)
                                continue
                        if slot is not active_slot:
                            active_slot = slot
                            last_seq = -1
                        frame: Optional[bytes] = None
                        cur_seq = last_seq
                        with slot.cond:
                            slot.cond.wait_for(
                                lambda: (
                                    slot.frame is not None
                                    and slot.seq != last_seq
                                    and (time.monotonic() - slot.updated_at) <= FPV_TTL_SEC
                                )
                                or slot.retired
                                or server_ref._stop_event.is_set(),
                                timeout=2.0,
                            )
                            if server_ref._stop_event.is_set():
                                break
                            if slot.retired:
                                continue
                            now = time.monotonic()
                            if slot.frame is not None and slot.seq != last_seq and (now - slot.updated_at) <= FPV_TTL_SEC:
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
                finally:
                    server_ref._leave_fpv_mjpeg_viewer(cid)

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
                    next_push = time.monotonic()
                    while not server_ref._stop_event.is_set():
                        chunk = server_ref._get_shared_sse_chunk(code)
                        self.wfile.write(chunk)
                        self.wfile.flush()
                        next_push += SSE_INTERVAL_SEC
                        now = time.monotonic()
                        if next_push < now - SSE_INTERVAL_SEC:
                            next_push = now + SSE_INTERVAL_SEC
                        wait_for = next_push - now
                        if wait_for > 0.001 and server_ref._stop_event.wait(wait_for):
                            break
                except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError, OSError):
                    return

            def do_POST(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                query = urllib.parse.parse_qs(parsed.query)
                parts = [p for p in parsed.path.strip("/").split("/") if p]

                if parsed.path == "/api/mobile":
                    code = query.get("code", [""])[0]
                    pin = self.headers.get("X-Camera-Pin", "")
                    with server_ref.lock:
                        room = server_ref.rooms.get(code)
                        allowed = (room and room.touch_court and room.camera_pin and
                                   room.camera_pin == pin and room.anchor_id == self.headers.get("X-Court"))
                        stale = allowed and room.box and str(room.box["rev"]) != self.headers.get("X-Layout")
                    try:
                        if not allowed:
                            raise _HttpBodyError(403, "请重新配对", close_conn=True)
                        if stale:
                            raise _HttpBodyError(409, "布局已更新，丢弃旧画面", close_conn=True)
                        lengths = self.headers.get_all("Content-Length") or []
                        if (self.headers.get("Transfer-Encoding") or len(lengths)!=1 or not re.fullmatch(r"[0-9]{1,6}", lengths[0])
                                or not 4 <= int(lengths[0]) <= 800000 or self.headers.get("Content-Type") != "image/jpeg"):
                            raise _HttpBodyError(400, "无效画面长度或类型", close_conn=True)
                        raw = self._read_fixed_body(int(lengths[0]), "Incomplete camera frame")
                    except _HttpBodyError as exc:
                        self.close_connection = True
                        self._send_json({"error":exc.message}, exc.status)
                        return
                    if not raw.startswith(b"\xff\xd8\xff") or not raw.endswith(b"\xff\xd9"):
                        self._send_json({"error":"JPEG required"},400)
                        return
                    with server_ref.lock:
                        accepted = (server_ref.rooms.get(code) is room and pin == room.camera_pin and room.touch_court
                                    and (not room.box or str(room.box["rev"]) == self.headers.get("X-Layout")))
                        if accepted:
                            room.mobile_frame = (time.monotonic(), raw)
                    self._send_json({"ok":accepted},200 if accepted else 409)
                    return

                # POST /api/whep/<stream_id> (Same-origin WebRTC WHEP proxy to embedded MediaMTX)
                if len(parts) == 3 and parts[:2] == ["api", "whep"]:
                    stream_id = urllib.parse.unquote(parts[2]).strip()
                    mtx = server_ref._mediamtx
                    if mtx is None or not mtx.is_running():
                        self._send_json({"error": "MediaMTX WebRTC router is not running"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    if stream_id == "sideline":
                        mtx_path = "sideline"
                    else:
                        if not FPV_CLIENT_ID_RE.match(stream_id):
                            self._send_json({"error": "Invalid stream_id"}, HTTPStatus.BAD_REQUEST)
                            return
                        mtx_path = server_ref._mtx_path_for_client(stream_id)
                        watch_lvl = 1 if (query.get("wall") or [None])[0] == "1" else 2
                        server_ref._register_fpv_watch(stream_id, level=watch_lvl, ttl_sec=15.0)
                    try:
                        sdp_body = self._read_raw_body(MAX_SDP_BYTES)
                    except _HttpBodyError as exc:
                        if exc.close_conn:
                            self.close_connection = True
                        self._send_json({"error": exc.message}, exc.status)
                        return
                    ctype = self.headers.get("Content-Type") or "application/sdp"
                    status, resp_hdrs, resp_body = mtx.proxy_whep(
                        "POST", f"/{mtx_path}/whep", body=sdp_body, content_type=ctype
                    )
                    self._send_whep_proxy_response(status, resp_hdrs, resp_body, mtx_path=mtx_path)
                    return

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
                    try:
                        has_te, tokens, te_desc = self._parse_transfer_encoding()
                        if has_te:
                            if tokens != ["chunked"]:
                                raise _HttpBodyError(
                                    HTTPStatus.NOT_IMPLEMENTED,
                                    f"Unsupported Transfer-Encoding: {te_desc}",
                                    close_conn=True,
                                )
                            raw = self._read_chunked_with_timeout(MAX_FPV_BYTES)
                        else:
                            cl_values = self.headers.get_all("Content-Length") or []
                            if len(cl_values) > 1:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Multiple Content-Length headers",
                                    close_conn=True,
                                )
                            raw_len = cl_values[0] if cl_values else None
                            try:
                                if raw_len is None or not str(raw_len).strip():
                                    raise ValueError("Missing Content-Length")
                                length = int(str(raw_len).strip())
                            except ValueError as exc:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Missing or invalid Content-Length",
                                    close_conn=True,
                                ) from exc
                            if length <= 0:
                                raise _HttpBodyError(
                                    HTTPStatus.BAD_REQUEST,
                                    "Missing or invalid Content-Length",
                                    close_conn=True,
                                )
                            if length > MAX_FPV_BYTES:
                                raise _HttpBodyError(
                                    HTTPStatus.REQUEST_ENTITY_TOO_LARGE,
                                    "FPV frame exceeds 256KB limit",
                                    close_conn=True,
                                )
                            raw = self._read_fixed_body(length, "Incomplete FPV payload")
                    except _HttpBodyError as exc:
                        if exc.close_conn:
                            self.close_connection = True
                        self._send_json({"error": exc.message}, exc.status)
                        return
                    if len(raw) < 4:
                        self._send_json({"error": "Incomplete FPV payload"}, HTTPStatus.BAD_REQUEST)
                        return
                    if raw[:2] != b"\xff\xd8":
                        self._send_json({"error": "Invalid JPEG data (missing SOI marker)"}, HTTPStatus.BAD_REQUEST)
                        return
                    seq = server_ref._store_fpv_frame(cid, raw)
                    self._send_json({"ok": True, "id": cid, "seq": seq, "bytes": len(raw)})
                    return

                is_room_scan = len(parts) == 5 and parts[:2] == ["api", "rooms"] and parts[3] == "sideline-scan"
                is_aruco = parts == ["api", "sideline", "aruco"]
                max_json_bytes = 1600000 if is_aruco else (
                    524288 if is_room_scan or parts == ["api", "sideline", "calibrate"] else 65536
                )
                try:
                    body = self._read_json_body(max_bytes=max_json_bytes)
                except _HttpBodyError as exc:
                    if exc.close_conn:
                        self.close_connection = True
                    self._send_json({"error": exc.message}, exc.status)
                    return
                except (ValueError, UnicodeDecodeError):
                    self._send_json({"error": "Invalid JSON body"}, HTTPStatus.BAD_REQUEST)
                    return

                if parsed.path == "/api/cast-preview":
                    if not self._is_local_console():
                        self._send_json({"error": "预览仅供本机使用"}, HTTPStatus.FORBIDDEN)
                        return
                    try:
                        ip = ipaddress.IPv4Address(str(body.get("ip", "")))
                        if not any(ip in ipaddress.ip_network(net) for net in
                                   ("10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16")):
                            raise ValueError
                    except ValueError:
                        self._send_json({"error": "请输入头显的局域网 IPv4 地址"}, HTTPStatus.BAD_REQUEST)
                        return
                    result = server_ref.start_system_cast(CAST_PREVIEW_ID, str(ip))
                    status = int(result.pop("status", HTTPStatus.OK))
                    self._send_json(result, status)
                    return

                if is_aruco:
                    if sideline_aruco is None:
                        self._send_json({"error": "当前部署缺少 ArUco 标定模块。"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    code = body.get("roomCode")
                    room = server_ref.get_room(code) if isinstance(code, str) and code.strip() else None
                    anchor_id = room.anchor_id if room else ""
                    marker = MARKER_ANCHOR_RE.fullmatch(anchor_id or "")
                    if not marker or anchor_id != body.get("anchorId"):
                        self._send_json({"error": "当前房间的 ArUco 原点已更改或尚未设置。"}, HTTPStatus.BAD_REQUEST)
                        return
                    try:
                        camera_key = str(body.get("cameraKey") or "")[:240]
                        identity = (code, anchor_id, camera_key)
                        generation = uuid.uuid4().hex
                        with server_ref._sideline_calib_lock:
                            server_ref._aruco_pending = (generation, None)
                        profile = load_field_profile(server_ref.aruco_profiles_path, *identity)
                        result = sideline_aruco.calibrate(
                            int(marker[1]), body.get("dictionary"), body.get("sizeMm"),
                            body.get("horizontalFov"), body.get("frames"), profile=profile)
                        if result["deployable"]:
                            with server_ref._sideline_calib_lock:
                                if server_ref._aruco_pending == (generation, None):
                                    server_ref._aruco_pending = (generation, (time.monotonic()+120, identity, result))
                                    result = {**result, "fieldDraft": generation}
                    except room_scan.ScanError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.BAD_REQUEST)
                    else:
                        self._send_json(result)
                    return

                if is_room_scan:
                    if room_scan is None:
                        self._send_json({"error": "当前部署缺少扫场标定模块。"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    if parts[4] == "align-marked" and not self._is_local_console():
                        self._send_json({"error": "请在本机导播台标定。"}, HTTPStatus.FORBIDDEN)
                        return
                    try:
                        result = server_ref.handle_sideline_scan(parts[2], parts[4], body, self.client_address[0])
                    except room_scan.ScanError as exc:
                        self._send_json({"ok": False, "error": str(exc)}, HTTPStatus.BAD_REQUEST)
                    else:
                        self._send_json(result)
                    return

                # POST /api/fpv-watch (Explicit on-demand FPV viewer registration from Web Console / DirectorMonitor)
                if parts == ["api", "fpv-watch"]:
                    raw_ids = body.get("ids")
                    level = _safe_int(body.get("level"), 2, 0, 2)
                    clear_others = bool(body.get("exclusive", False))
                    ids_clean: List[str] = []
                    if isinstance(raw_ids, list):
                        for item in raw_ids[:12]:
                            if isinstance(item, str) and FPV_CLIENT_ID_RE.match(item.strip()):
                                ids_clean.append(normalize_client_id(item.strip()))
                    now = time.monotonic()
                    if clear_others:
                        keep = set(ids_clean)
                        dropped: List[str] = []
                        with server_ref._fpv_demand_lock:
                            for existing_cid in list(server_ref._fpv_watch_until.keys()):
                                if existing_cid not in keep:
                                    server_ref._fpv_watch_until.pop(existing_cid, None)
                                    dropped.append(existing_cid)
                        for dcid in dropped:
                            server_ref._push_fpv_ctrl(dcid, now)
                            server_ref._sync_fallback_cast_worker(dcid, now)
                    active_map: Dict[str, int] = {}
                    for cid in ids_clean:
                        eff_lvl, _ = server_ref._register_fpv_watch(cid, level=level)
                        active_map[cid] = eff_lvl
                    self._send_json({"ok": True, "watching": active_map})
                    return

                # POST /api/sideline/source (Bind/clear external RTSP/RTMP/SRT sideline camera in MediaMTX)
                if parts == ["api", "sideline", "source"]:
                    mtx = server_ref._mediamtx
                    if mtx is None or not mtx.is_running():
                        self._send_json({"error": "MediaMTX WebRTC router is not running"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    raw_url = str(body.get("url") or "").strip()
                    if not raw_url:
                        mtx.remove_path("sideline")
                        self._send_json({"ok": True, "url": "", "whepUrl": ""})
                        return
                    clean_url = server_ref._sanitize_cast_url(raw_url, ("rtsp", "rtsps", "rtmp", "rtmps", "srt"))
                    if not clean_url:
                        self._send_json({"error": "Unsupported URL scheme (use rtsp://, rtmp://, or srt://)"}, HTTPStatus.BAD_REQUEST)
                        return
                    ok = mtx.upsert_pull_path("sideline", clean_url, on_demand=True, close_after="10s")
                    if not ok:
                        self._send_json({"error": "Failed to register sideline path in MediaMTX"}, HTTPStatus.BAD_GATEWAY)
                        return
                    self._send_json({"ok": True, "url": clean_url, "whepUrl": "/api/whep/sideline"})
                    return

                # POST /api/sideline/calibrate (Markerless YOLO-Seg 6DoF + FOV + delay solver)
                if parts == ["api", "sideline", "calibrate"]:
                    if _camera_calibrator is None:
                        self._send_json({"error": "camera_calibrator module unavailable"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    pose_track = body.get("poseTrack")
                    observations = body.get("observations")
                    if not isinstance(pose_track, list) or not isinstance(observations, list):
                        self._send_json({"error": "poseTrack and observations arrays are required"}, HTTPStatus.BAD_REQUEST)
                        return
                    width = _safe_int(body.get("width"), 1280, 64, 4096)
                    height = _safe_int(body.get("height"), 720, 64, 4096)
                    min_delay = _safe_int(body.get("minDelayMs"), 0, -100, 400)
                    max_delay = _safe_int(body.get("maxDelayMs"), 420, 0, 600)
                    result = _camera_calibrator.solve_markerless_camera_calibration(
                        pose_track=pose_track[:3000],
                        observations=observations[:600],
                        width=width,
                        height=height,
                        min_delay_ms=min_delay,
                        max_delay_ms=max_delay,
                        verify_scan=body.get("verifyScan") is True,
                    )
                    if result.get("ok") and body.get("save", True):
                        result["cameraKey"] = str(body.get("cameraKey") or "")[:240]
                        result["roomCode"] = str(body.get("roomCode") or "")[:32]
                        result["anchorId"] = str(body.get("anchorId") or "")[:80]
                        result["playerId"] = str(body.get("playerId") or "")[:40]
                        result = server_ref._save_sideline_calibration(result)
                    self._send_json(result)
                    return

                # POST /api/sideline/calibration (Save/sync or clear active sideline calibration)
                if parts == ["api", "sideline", "calibration"]:
                    if body.get("clear"):
                        server_ref._clear_sideline_calibration()
                        self._send_json({"ok": True, "calibration": None})
                        return
                    if body.get("method") == "8-point-shared-height":
                        if eight_point_camera is None:
                            self._send_json({"error": "八点标定模块暂不可用。"}, HTTPStatus.SERVICE_UNAVAILABLE)
                            return
                        code = body.get("roomCode")
                        camera_key = body.get("cameraKey")
                        anchor_id = body.get("anchorId", "")
                        room = server_ref.get_room(code) if isinstance(code, str) and code.strip() else None
                        if (room is None or not isinstance(camera_key, str) or not camera_key.strip()
                                or len(camera_key) > 240 or not isinstance(anchor_id, str)
                                or anchor_id != (room.anchor_id or "")):
                            self._send_json({"error": "房间、空间原点或机位已改变，请重新开始八点标定。"}, HTTPStatus.BAD_REQUEST)
                            return
                        try:
                            result = eight_point_camera.solve_eight_point(body)
                        except ValueError as err:
                            payload = {"error": str(err)}
                            detail = getattr(err, "detail", None)
                            if detail:
                                payload["detail"] = detail
                            self._send_json(payload, HTTPStatus.BAD_REQUEST)
                            return
                        result.update(cameraKey=camera_key, roomCode=str(code)[:32], anchorId=anchor_id,
                                      delayMs=_safe_int(body.get("delayMs"), 0, 0, 500))
                        if body.get("preview") is True:
                            self._send_json({"ok": True, "calibration": result})
                            return
                        try:
                            saved = server_ref._save_sideline_calibration(result, require_disk=True)
                        except OSError:
                            self._send_json({"error": "八点标定无法写入磁盘；已保留上一份标定。"}, HTTPStatus.INTERNAL_SERVER_ERROR)
                            return
                        self._send_json({"ok": True, "calibration": saved})
                        return
                    if body.get("method") == "aruco-origin":
                        code = body.get("roomCode")
                        room = server_ref.get_room(code) if isinstance(code, str) and code.strip() else None
                        anchor_id = room.anchor_id if room else ""
                        if not MARKER_ANCHOR_RE.fullmatch(anchor_id or "") or anchor_id != body.get("anchorId"):
                            self._send_json({"error": "房间的 ArUco 原点已更改，请重新采集。"}, HTTPStatus.BAD_REQUEST)
                            return
                        identity = (code, anchor_id, str(body.get("cameraKey") or "")[:240])
                        with server_ref._sideline_calib_lock:
                            pending = server_ref._aruco_pending
                            valid = (pending and pending[1] and pending[0] == body.get("fieldDraft")
                                     and time.monotonic() <= pending[1][0] and pending[1][1] == identity)
                            if valid:
                                server_ref._aruco_pending = None
                                body = {**pending[1][2], "roomCode": code, "anchorId": anchor_id,
                                        "cameraKey": identity[2], "delayMs": body.get("delayMs",0)}
                        if not valid:
                            self._send_json({"error":"未取得本机位的独立验证，或预览已过期。"}, HTTPStatus.BAD_REQUEST)
                            return
                    width = _safe_int(body.get("width"), 1280, 64, 4096)
                    height = _safe_int(body.get("height"), 720, 64, 4096)
                    aspect = float(width) / max(1.0, float(height))
                    matrix = body.get("matrix")
                    unity = body.get("unity")

                    valid_matrix = (
                        isinstance(matrix, list)
                        and len(matrix) == 3
                        and all(
                            isinstance(r, list) and len(r) == 4 and all(isinstance(v, (int, float)) and math.isfinite(float(v)) for v in r)
                            for r in matrix
                        )
                    )
                    valid_unity = (
                        isinstance(unity, dict)
                        and all(
                            k in unity and isinstance(unity[k], (int, float)) and math.isfinite(float(unity[k]))
                            for k in ("posX", "posY", "posZ", "pitch", "yaw", "roll", "fov")
                        )
                    )
                    if not valid_matrix and not valid_unity:
                        self._send_json({"error": "Valid matrix (3x4) or unity (6DoF+fov) required"}, HTTPStatus.BAD_REQUEST)
                        return

                    if valid_matrix and not valid_unity and _camera_calibrator is not None:
                        decomp = _camera_calibrator.decompose_dashboard_matrix(
                            [[float(v) for v in row] for row in matrix], aspect
                        )
                        if decomp is not None:
                            pos, pitch, yaw, roll, fov = decomp
                            unity = {
                                "posX": round(pos[0], 4),
                                "posY": round(pos[1], 4),
                                "posZ": round(pos[2], 4),
                                "pitch": round(pitch, 2),
                                "yaw": round(yaw, 2),
                                "roll": round(roll, 2),
                                "fov": round(fov, 2),
                            }
                            valid_unity = True

                    if valid_unity and not valid_matrix and _camera_calibrator is not None:
                        mat_built = _camera_calibrator.build_dashboard_matrix(
                            (float(unity["posX"]), float(unity["posY"]), float(unity["posZ"])),
                            float(unity["pitch"]),
                            float(unity["yaw"]),
                            float(unity["roll"]),
                            float(unity["fov"]),
                            aspect,
                        )
                        matrix = [[round(v, 6) for v in row] for row in mat_built]
                        valid_matrix = True

                    if not valid_matrix:
                        self._send_json({"error": "Unable to build 3x4 projection matrix"}, HTTPStatus.BAD_REQUEST)
                        return

                    saved_payload = {
                        "ok": True,
                        "method": str(body.get("method") or "manual")[:48],
                        "width": width,
                        "height": height,
                        "matrix": [[float(v) for v in row] for row in matrix],
                        "unity": unity if valid_unity else None,
                        "delayMs": _safe_int(body.get("delayMs"), 0, 0, 500),
                        "rms": float(body.get("rms", body.get("rmsPx", 0.0)) or 0.0),
                        "rmsPx": float(body.get("rmsPx", body.get("rms", 0.0)) or 0.0),
                        "quality": str(body.get("quality") or "GOOD")[:24],
                        "cameraKey": str(body.get("cameraKey") or "")[:240],
                        "roomCode": str(body.get("roomCode") or "")[:32],
                        "anchorId": str(body.get("anchorId") or "")[:80],
                    }
                    if isinstance(body.get("floorXZ"), list) and len(body["floorXZ"]) == 4:
                        payload_floor = body["floorXZ"]
                        if all(isinstance(point, list) and len(point) == 2 and
                               all(isinstance(value, (int, float)) and math.isfinite(float(value))
                                   for value in point) for point in payload_floor):
                            saved_payload["floorXZ"] = [[float(point[0]), float(point[1])] for point in payload_floor]
                    if saved_payload["method"] == "aruco-origin":
                        saved_payload["verification"] = body["verification"]
                        saved_payload["deployable"] = True
                    saved = server_ref._save_sideline_calibration(saved_payload)
                    self._send_json({"ok": True, "calibration": saved})
                    return

                # POST /api/fpv/<client_id>/cast (JSON cast URL registration from PICO Enterprise PICOCast)
                if len(parts) == 4 and parts[:2] == ["api", "fpv"] and parts[3] == "cast":
                    cid = urllib.parse.unquote(parts[2])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    cast_url, rtmp_url, bridge_active, mtx_ready = server_ref._register_cast_urls(
                        cid,
                        body.get("castUrl", ""),
                        body.get("rtmpUrl", ""),
                        body.get("streamUrl", ""),
                    )
                    norm_cid = normalize_client_id(cid)
                    self._send_json(
                        {
                            "ok": True,
                            "id": cid,
                            "castUrl": cast_url,
                            "rtmpUrl": rtmp_url,
                            "castBridgeActive": bridge_active,
                            "mediaMtxReady": mtx_ready,
                            "whepUrl": f"/api/whep/{norm_cid}" if mtx_ready else "",
                        }
                    )
                    return

                # POST /api/fpv/<client_id>/systemcast
                # Attach to a PICO 4 consumer headset's built-in cast service (port 3342).
                if len(parts) == 4 and parts[:2] == ["api", "fpv"] and parts[3] == "systemcast":
                    cid = urllib.parse.unquote(parts[2])
                    if not FPV_CLIENT_ID_RE.match(cid):
                        self._send_json({"error": "Invalid client_id"}, HTTPStatus.BAD_REQUEST)
                        return
                    result = server_ref.start_system_cast(
                        cid,
                        str(body.get("ip", "")),
                        body.get("port", PICO_SYSTEM_CAST_PORT),
                    )
                    status = int(result.pop("status", HTTPStatus.OK))
                    self._send_json(result, status)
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
                    if req_code and server_ref.room_code_url:
                        self._send_json({"error": "云端发号已开启，请把房间号留空"}, HTTPStatus.BAD_REQUEST)
                        return
                    rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                    try:
                        room = server_ref.create_room(code=req_code, rules_dict=rules_in,
                                                      manual_court=body.get("calibration") == "fourCorners")
                    except ValueError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.CONFLICT)
                        return
                    except RuntimeError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    now = time.monotonic()
                    with server_ref.lock:
                        for _ in range(demo_count):
                            if room.spawn_demo_bot(now) is None:
                                break
                        snap = room.to_spectator_state(now, fpv_meta_fn=None)
                    for p in snap["players"]:
                        has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], now)
                        p["hasFpv"] = bool(has_fpv)
                        p["fpvUpdatedMs"] = fpv_ms
                    self._send_json(snap, HTTPStatus.CREATED)
                    return

                # POST /api/rooms/<code>/director-join
                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "director-join":
                    if not self._is_local_console():
                        self._send_json({"error": "代入房仅能从服务器本机导播台操作"}, HTTPStatus.FORBIDDEN)
                        return
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    cid = normalize_client_id(body.get("id"))
                    team = body.get("team")
                    if not code or not cid or (team is not None and (type(team) is not int or team not in (TEAM_BLUE, TEAM_RED))):
                        self._send_json({"error": "房间、设备或队伍参数无效"}, HTTPStatus.BAD_REQUEST)
                        return
                    try:
                        assignment = server_ref.queue_director_join(code, cid, team, time.monotonic())
                    except LookupError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.NOT_FOUND)
                        return
                    except ValueError as exc:
                        self._send_json({"error": str(exc)}, HTTPStatus.CONFLICT)
                        return
                    self._send_json(assignment.to_dict(), HTTPStatus.ACCEPTED)
                    return

                # POST /api/rooms/<code>/<action>
                if len(parts) == 4 and parts[0] == "api" and parts[1] == "rooms":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    action = parts[3]
                    now = time.monotonic()
                    outbox: List[Tuple[bytes, Tuple[str, int]]] = []
                    snap: Optional[Dict[str, Any]] = None
                    err_resp: Optional[Tuple[Dict[str, Any], HTTPStatus]] = None
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            err_resp = ({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        elif (action == "start" and room.anchor_id.startswith("manual:")
                              and room.state not in (STATE_WAITING, STATE_SUMMARY)):
                            err_resp = ({"error": "比赛正在进行，请先结束或重置比赛"}, HTTPStatus.CONFLICT)
                        elif action == "start":
                            if "countdown" in body and body["countdown"] is not None:
                                cd_raw = body["countdown"]
                                if isinstance(cd_raw, bool):
                                    err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                else:
                                    try:
                                        cd_val = float(cd_raw)
                                    except (TypeError, ValueError, OverflowError):
                                        err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                        cd_val = 0.0
                                    if err_resp is None and (not math.isfinite(cd_val) or cd_val < 0.0):
                                        err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    elif err_resp is None:
                                        cd_val = clamp(cd_val, 0.0, 60.0)
                            else:
                                cd_val = DEFAULT_COUNTDOWN_SEC
                            if err_resp is None and (room.has_pico_players() or room.anchor_id.startswith("manual:")) and not room.ready_to_play(now):
                                err_resp = (
                                    {"error": "当前头显实测尺寸不一致，请核对四角地贴"
                                              if room.live_court_conflict(now)
                                              else "场地或头显尚未就绪，请查看候场列表中的头显状态"
                                              if room.anchor_id.startswith("manual:")
                                              else "有头显尚未完成同场定位，请让每台头显扫描同一张场地标定纸"
                                              if not room.anchor_id or room.anchor_id.startswith("marker:")
                                              else "有头显尚未完成同场锚点定位，请等待定位后再开赛"},
                                    HTTPStatus.CONFLICT,
                                )
                            if err_resp is None:
                                room.start_match(countdown=cd_val)
                                outbox.extend(server_ref._collect_room_state_packets(room))
                                snap = room.to_spectator_state(now, fpv_meta_fn=None)
                        elif action == "box-layout":
                            pin = self.headers.get("X-Camera-Pin", "")
                            if not room.box or not room.camera_pin or pin != room.camera_pin:
                                err_resp = ({"error":"请重新配对手机"}, HTTPStatus.FORBIDDEN)
                            elif room.state != STATE_WAITING:
                                err_resp = ({"error":"比赛已锁定，回候场后可调整"},HTTPStatus.CONFLICT)
                            elif (room.anchor_id != body.get("anchorId") or type(body.get("rev")) is not int
                                  or body["rev"] != room.box["rev"]):
                                err_resp = ({"error":"场地版本变化，请同步后再调"},HTTPStatus.CONFLICT)
                            elif any(type(body.get(k)) not in (int,float) or not lo<=body[k]<=hi
                                     for k,lo,hi in (("width",2,20),("length",3,20),("x",-10,10),("z",-10,10))):
                                err_resp = ({"error":"宽长或中心位置超出范围"},HTTPStatus.BAD_REQUEST)
                            else:
                                w,l,x,z = [round(body[k],3) for k in ("width","length","x","z")]
                                if (w,l,x,z) != (*room.court_size,room.box["x"],room.box["z"]):
                                    room.court_size = (w,l)
                                    room.box.update(x=x,z=z,rev=room.box["rev"]+1)
                                    room.mobile_frame = None
                                    room.manual_confirmations.clear()
                                    for player in room.players.values():
                                        player.pose_history.clear()
                                        if player.is_bot:
                                            player.head_pos,player.head_rot=default_spawn_pose(player.team,player.slot,room.court_size)
                                            player.bot_home_x,player.bot_home_z=player.head_pos[0],player.head_pos[2]
                                        elif player.device=="PICO":
                                            player.tracking=False
                                    server_ref._save_court(room)
                                    outbox.extend(server_ref._collect_room_state_packets(room))
                                snap = room.to_spectator_state(now)
                        elif action == "camera-pin":
                            if not self._is_local_console() or not room.touch_court or room.anchor_id != body.get("expectedAnchorId"):
                                err_resp = ({"error":"请在本机启用盒子标定或双用途地贴"}, 403)
                            else:
                                room.camera_pin = "" if body.get("stop") else str(10000000+secrets.randbelow(90000000))
                                room.mobile_frame = None
                                snap = {"pin":room.camera_pin, "lanIps":server_ref.lan_ips, "port":server_ref.http_port}
                        elif action == "reset":
                            room.reset_match()
                            outbox.extend(server_ref._collect_room_state_packets(room))
                            snap = room.to_spectator_state(now, fpv_meta_fn=None)
                        elif action == "rules":
                            rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                            new_rules = RoomRules.from_dict(rules_in, base=room.rules)
                            room.apply_rules(new_rules)
                            outbox.extend(server_ref._collect_room_state_packets(room))
                            snap = room.to_spectator_state(now, fpv_meta_fn=None)
                        elif action in ("offset", "confirm-alignment"):
                            player = room.players.get(normalize_client_id(body.get("id")))
                            axis, step, corner = body.get("axis"), body.get("step"), body.get("corner")
                            manual = room.anchor_id.startswith("manual:")
                            editing_corner = "corner" in body
                            linear_step = .01 if manual else .05
                            yaw_step = .5 if manual else 2.0
                            axes = {"x": (0, linear_step, .5), "z": (1, linear_step, .5), "yaw": (2, yaw_step, 20.0)}
                            if not self._is_local_console():
                                err_resp = ({"error": "仅本机导播可调整设备校准"}, HTTPStatus.FORBIDDEN)
                            elif player is None or player.is_bot or player.device != "PICO":
                                err_resp = ({"error": "设备不在房间"}, HTTPStatus.NOT_FOUND)
                            elif room.anchor_id == LBE_ORIGIN_ANCHOR_ID:
                                err_resp = ({"error": "大空间直连使用 PICO 系统原点，请在头显中核对场馆地图"}, HTTPStatus.CONFLICT)
                            elif (manual or editing_corner or action == "confirm-alignment") and (not manual or room.state != STATE_WAITING
                                  or body.get("expectedAnchorId") != room.anchor_id):
                                err_resp = ({"error": "请在当前场地的候场阶段微调"}, HTTPStatus.CONFLICT)
                            elif action == "confirm-alignment":
                                revision = body.get("expectedOffsetRevision")
                                sample = body.get("expectedSampleId")
                                if (not player.is_located(room.anchor_id, now) or not player.court_sample_id
                                        or sample != player.court_sample_id or type(revision) is not int
                                        or revision != player.calibration_revision):
                                    err_resp = ({"error": "头显标定已变更或仍在定位，请核对四角后重试"}, HTTPStatus.CONFLICT)
                                else:
                                    room.manual_confirmations[player.client_id] = (revision, sample)
                                    snap = room.to_spectator_state(now, fpv_meta_fn=None)
                            elif not isinstance(axis, str) or axis not in (*axes, "reset") or (
                                    axis != "reset" and (type(step) is not int or step not in (-1, 1))):
                                err_resp = ({"error": "无效微调步进"}, HTTPStatus.BAD_REQUEST)
                            elif editing_corner and (type(corner) is not int or not 0 <= corner < 4 or axis == "yaw"):
                                err_resp = ({"error": "请选择有效角点和 X/Z 方向"}, HTTPStatus.BAD_REQUEST)
                            else:
                                values = list(player.calibration)
                                corners = list(player.court_corner_offsets or (0.0,) * 8)
                                if editing_corner:
                                    i = 2 * corner
                                    if axis == "reset":
                                        corners[i:i+2] = [0.0, 0.0]
                                    else:
                                        i += int(axis == "z")
                                        corners[i] = round(clamp(corners[i] + step * .01, -.20, .20), 2)
                                elif axis == "reset":
                                    values = [0.0, 0.0, 0.0]
                                else:
                                    i, size, limit = axes[axis]
                                    values[i] = round(clamp(values[i] + step * size, -limit, limit), 2)

                                adjustment = tuple(values)
                                corner_offsets = tuple(corners) if any(corners) else ()
                                if (adjustment, corner_offsets) != (player.calibration, player.court_corner_offsets):
                                    player.calibration = adjustment
                                    player.court_corner_offsets = corner_offsets
                                    player.calibration_revision += 1
                                    player.pose_history.clear()
                                    if manual:
                                        player.tracking = False
                                        room.manual_offsets[player.client_id] = (
                                            adjustment, player.calibration_revision, corner_offsets)
                                        if player.court_sample_id:
                                            room.sample_offsets[player.court_sample_id] = room.manual_offsets[player.client_id]
                                            server_ref._save_court(room)
                                    outbox.extend(server_ref._collect_room_state_packets(room))
                                snap = room.to_spectator_state(now, fpv_meta_fn=None)
                        elif action == "anchor":
                            if room.state != STATE_WAITING:
                                err_resp = ({"error": "仅可在等待开赛阶段修改场地锚点/标定码"}, HTTPStatus.CONFLICT)
                            elif "expectedAnchorId" in body and body["expectedAnchorId"] != room.anchor_id:
                                err_resp = ({"error": "校准状态已变化，请核对当前房间后重试"}, HTTPStatus.CONFLICT)
                            else:
                                raw_anchor: Any = body.get("anchorId")
                                box_mode = body.get("mode") == "box"
                                profile = None
                                if box_mode:
                                    try:
                                        profile = box_profile(body.get("box"))
                                        profile.update(rev=1, x=0, z=0)
                                    except ValueError as exc:
                                        err_resp = ({"error": str(exc)}, HTTPStatus.BAD_REQUEST)
                                touch = box_mode or body.get("mode") == "touchCourt"
                                if touch:
                                    w, h = body.get("width"), body.get("length")
                                    if (not self._is_local_console() or body.get("expectedAnchorId") != room.anchor_id
                                            or type(w) not in (int, float) or type(h) not in (int, float)
                                            or not 2 <= w <= 20 or not 3 <= h <= 20):
                                        err_resp = ({"error": "请在本机导播台填写实测宽 2–20 米、长 3–20 米"}, HTTPStatus.BAD_REQUEST)
                                    else:
                                        raw_anchor = f"manual:{uuid.uuid4().hex}"
                                elif body.get("mode") == "restartManual":
                                    if not room.anchor_id.startswith("manual:") or body.get("expectedAnchorId") != room.anchor_id:
                                        err_resp = ({"error": "校准状态已变化，请核对当前房间后重试"}, HTTPStatus.CONFLICT)
                                    else:
                                        raw_anchor = f"manual:{uuid.uuid4().hex}"
                                elif raw_anchor is None and body.get("mode") == "manual":
                                    raw_anchor = room.anchor_id if room.anchor_id.startswith("manual:") else f"manual:{uuid.uuid4().hex}"
                                if raw_anchor is None and str(body.get("mode") or "").strip().lower() in ("lbe", "lbe:origin"):
                                    raw_anchor = LBE_ORIGIN_ANCHOR_ID
                                if raw_anchor is None and "markerId" in body and body["markerId"] is not None:
                                    mid = body["markerId"]
                                    if isinstance(mid, bool) or not isinstance(mid, int) or mid < 0 or mid > 9999:
                                        err_resp = ({"error": "Invalid markerId (expected integer 0..9999)"}, HTTPStatus.BAD_REQUEST)
                                    else:
                                        raw_anchor = f"marker:{mid}"
                                if err_resp is None:
                                    norm_anchor = normalize_anchor_id(raw_anchor)
                                    if norm_anchor is None:
                                        err_resp = ({"error": "Invalid anchorId (expected 'lbe:origin', 'marker:<id>', UUID, or empty)"}, HTTPStatus.BAD_REQUEST)
                                    elif norm_anchor == room.anchor_id and norm_anchor.startswith("manual:"):
                                        snap = room.to_spectator_state(now, fpv_meta_fn=None)
                                    else:
                                        if room.anchor_id != norm_anchor:
                                            room.box = profile
                                            room.touch_court = touch
                                            room.court_size = (round(w,3), round(h,3)) if touch else None
                                            room.camera_pin = ""
                                            room.mobile_frame = None
                                            room.court_source = ""
                                            room.manual_offsets.clear()
                                            room.sample_offsets.clear()
                                            room.manual_confirmations.clear()
                                            manual_changed = (room.anchor_id.startswith("manual:")
                                                              or norm_anchor.startswith("manual:"))
                                            for participant in room.players.values():
                                                participant.tracking = False
                                                participant.pose_history.clear()
                                                if manual_changed:
                                                    participant.calibration = (0.0, 0.0, 0.0)
                                                    participant.calibration_revision = 0
                                                    participant.court_corner_offsets = ()
                                                    participant.court_sample_id = ""
                                                    participant.measured_court = None
                                                    participant.last_valid_sample = ""
                                                    participant.retired_samples.clear()
                                        room.anchor_id = norm_anchor
                                        server_ref._save_court(room)
                                        if box_mode:
                                            room.push_event("盒子标定 · 按头显提示确认地面，再放稳双手柄", "info")
                                        elif touch:
                                            room.push_event("双用途地贴启用 · 右手柄触碰 A、B，C 点复核，手机扫黑白码", "info")
                                        elif norm_anchor == LBE_ORIGIN_ANCHOR_ID:
                                            room.push_event("裁判启用企业版大空间直连 (lbe:origin) · 跳过长按 A 与扫码", "info")
                                        elif norm_anchor.startswith("manual:"):
                                            room.push_event("裁判启用手柄场地校准 · 请依次确认蓝左、蓝右、红右、红左四角", "info")
                                        elif norm_anchor.startswith("marker:"):
                                            room.push_event(f"裁判设定离线标定码 #{norm_anchor.split(':', 1)[1]}（免外网）", "info")
                                        elif norm_anchor:
                                            room.push_event("裁判设定共享场地锚点", "info")
                                        else:
                                            room.push_event("已清除房间锚点绑定", "info")
                                        outbox.extend(server_ref._collect_room_state_packets(room))
                                        snap = room.to_spectator_state(now, fpv_meta_fn=None)
                        elif action == "bots":
                            command, team = body.get("action"), body.get("team")
                            if not self._is_local_console():
                                err_resp = ({"error": "仅本机导播可调整 AI 补位"}, HTTPStatus.FORBIDDEN)
                            elif room.state != STATE_WAITING:
                                err_resp = ({"error": "仅候场阶段可调整 AI 补位"}, HTTPStatus.CONFLICT)
                            elif command not in ("fill", "clear", "add", "remove") or (
                                    command in ("add", "remove") and (type(team) is not int or team not in (0, 1))):
                                err_resp = ({"error": "AI 补位参数无效"}, HTTPStatus.BAD_REQUEST)
                            else:
                                added, removed = 0, 0
                                if command in ("fill", "add"):
                                    slots = MAX_PLAYERS_PER_ROOM if command == "fill" else 1
                                    lane = team if command == "add" else None
                                    while added < slots and room.spawn_demo_bot(now, lane) is not None:
                                        added += 1
                                    if added:
                                        room.bot_training = True
                                else:
                                    removed = room.clear_demo_bots(team, count=1) if command == "remove" else room.clear_demo_bots()
                                outbox.extend(server_ref._collect_room_state_packets(room))
                                snap = room.to_spectator_state(now, fpv_meta_fn=None)
                                snap.update(spawned=added, removed=removed)
                        elif action == "demo":
                            if "fill" in body and body["fill"] is not None:
                                fill_raw = body["fill"]
                                if not isinstance(fill_raw, bool):
                                    err_resp = ({"error": "Invalid fill flag"}, HTTPStatus.BAD_REQUEST)
                                    fill = False
                                else:
                                    fill = fill_raw
                            else:
                                fill = False

                            count = 1
                            if err_resp is None:
                                if fill:
                                    count = MAX_PLAYERS_PER_ROOM
                                else:
                                    raw_count = body.get("count", 1)
                                    if isinstance(raw_count, bool) or not isinstance(raw_count, int) or raw_count <= 0:
                                        err_resp = ({"error": "Invalid count"}, HTTPStatus.BAD_REQUEST)
                                    else:
                                        count = int(clamp(raw_count, 1, MAX_PLAYERS_PER_ROOM))

                            req_team = body.get("team", None)
                            if err_resp is None and not fill and req_team is not None:
                                if isinstance(req_team, bool) or req_team not in (TEAM_BLUE, TEAM_RED):
                                    err_resp = ({"error": "Invalid team"}, HTTPStatus.BAD_REQUEST)

                            auto_start = False
                            if err_resp is None and "autoStart" in body and body["autoStart"] is not None:
                                auto_start_raw = body["autoStart"]
                                if not isinstance(auto_start_raw, bool):
                                    err_resp = ({"error": "Invalid autoStart"}, HTTPStatus.BAD_REQUEST)
                                else:
                                    auto_start = auto_start_raw

                            cd_val = 2.0
                            if err_resp is None and "countdown" in body and body["countdown"] is not None:
                                cd_raw = body["countdown"]
                                if isinstance(cd_raw, bool):
                                    err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                else:
                                    try:
                                        cd_val = float(cd_raw)
                                    except (TypeError, ValueError, OverflowError):
                                        err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                        cd_val = 0.0
                                    if err_resp is None and (not math.isfinite(cd_val) or cd_val < 0.0):
                                        err_resp = ({"error": "Invalid countdown"}, HTTPStatus.BAD_REQUEST)
                                    elif err_resp is None:
                                        cd_val = clamp(cd_val, 0.0, 60.0)

                            if err_resp is None:
                                spawned = 0
                                for _ in range(count):
                                    bot = room.spawn_demo_bot(now, team=req_team if not fill else None)
                                    if bot is None:
                                        break
                                    spawned += 1
                                if auto_start and room.state in (STATE_WAITING, STATE_SUMMARY) and room.ready_to_play(now):
                                    room.start_match(countdown=cd_val)
                                outbox.extend(server_ref._collect_room_state_packets(room))
                                snap = room.to_spectator_state(now, fpv_meta_fn=None)
                                snap["spawned"] = spawned

                    if err_resp is not None:
                        self._send_json(err_resp[0], err_resp[1])
                        return
                    if snap is not None:
                        server_ref._dispatch_udp(outbox)
                        for p in snap.get("players", []):
                            has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], now)
                            p["hasFpv"] = bool(has_fpv)
                            p["fpvUpdatedMs"] = fpv_ms
                        self._send_json(snap)
                        return

                # POST /api/rooms/<code>/players/<pid>/switch
                if len(parts) == 6 and parts[:2] == ["api", "rooms"] and parts[3] == "players" and parts[5] == "switch":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    pid = urllib.parse.unquote(parts[4])
                    target_team = body.get("team", None)
                    if target_team is not None and (isinstance(target_team, bool) or target_team not in (TEAM_BLUE, TEAM_RED)):
                        self._send_json({"error": "Invalid team"}, HTTPStatus.BAD_REQUEST)
                        return
                    now = time.monotonic()
                    outbox = []
                    snap = None
                    err_resp = None
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            err_resp = ({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        elif not room.switch_team(pid, target_team):
                            err_resp = ({"error": "Cannot switch team (player missing or target team full)"}, HTTPStatus.CONFLICT)
                        else:
                            outbox.extend(server_ref._collect_room_state_packets(room))
                            snap = room.to_spectator_state(now, fpv_meta_fn=None)
                    if err_resp is not None:
                        self._send_json(err_resp[0], err_resp[1])
                        return
                    assert snap is not None
                    server_ref._dispatch_udp(outbox)
                    for p in snap["players"]:
                        has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], now)
                        p["hasFpv"] = bool(has_fpv)
                        p["fpvUpdatedMs"] = fpv_ms
                    self._send_json(snap)
                    return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

            def do_PATCH(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                parts = [p for p in parsed.path.strip("/").split("/") if p]

                # PATCH /api/whep-session/<mtx_path>/<session_id> (WebRTC trickle ICE proxy)
                if len(parts) == 4 and parts[:2] == ["api", "whep-session"]:
                    mtx_path = urllib.parse.unquote(parts[2])
                    session_id = urllib.parse.unquote(parts[3])
                    mtx = server_ref._mediamtx
                    if mtx is None or not mtx.is_running():
                        self._send_json({"error": "MediaMTX WebRTC router is not running"}, HTTPStatus.SERVICE_UNAVAILABLE)
                        return
                    if not MEDIAMTX_PATH_RE.match(mtx_path) or not MEDIAMTX_SESSION_RE.match(session_id):
                        self._send_json({"error": "Invalid WHEP session path"}, HTTPStatus.BAD_REQUEST)
                        return
                    try:
                        frag = self._read_raw_body(MAX_SDP_BYTES)
                    except _HttpBodyError as exc:
                        if exc.close_conn:
                            self.close_connection = True
                        self._send_json({"error": exc.message}, exc.status)
                        return
                    ctype = self.headers.get("Content-Type") or "application/trickle-ice-sdpfrag"
                    if_match = self.headers.get("If-Match") or ""
                    status, resp_hdrs, resp_body = mtx.proxy_whep(
                        "PATCH", f"/{mtx_path}/whep/{session_id}", body=frag, content_type=ctype, if_match=if_match
                    )
                    self._send_whep_proxy_response(status, resp_hdrs, resp_body, mtx_path=mtx_path)
                    return

                max_json_bytes = 524288 if parts == ["api", "sideline", "calibrate"] else 65536
                try:
                    body = self._read_json_body(max_bytes=max_json_bytes)
                except _HttpBodyError as exc:
                    if exc.close_conn:
                        self.close_connection = True
                    self._send_json({"error": exc.message}, exc.status)
                    return
                except (ValueError, UnicodeDecodeError):
                    self._send_json({"error": "Invalid JSON body"}, HTTPStatus.BAD_REQUEST)
                    return

                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "rules":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    now = time.monotonic()
                    outbox: List[Tuple[bytes, Tuple[str, int]]] = []
                    snap: Optional[Dict[str, Any]] = None
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is not None:
                            rules_in = body.get("rules") if isinstance(body.get("rules"), dict) else body
                            new_rules = RoomRules.from_dict(rules_in, base=room.rules)
                            room.apply_rules(new_rules)
                            outbox.extend(server_ref._collect_room_state_packets(room))
                            snap = room.to_spectator_state(now, fpv_meta_fn=None)
                    if snap is None:
                        self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        return
                    server_ref._dispatch_udp(outbox)
                    for p in snap["players"]:
                        has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], now)
                        p["hasFpv"] = bool(has_fpv)
                        p["fpvUpdatedMs"] = fpv_ms
                    self._send_json(snap)
                    return

                self._send_json({"error": "Not found"}, HTTPStatus.NOT_FOUND)

            def do_DELETE(self) -> None:
                parsed = urllib.parse.urlparse(self.path)
                parts = [p for p in parsed.path.strip("/").split("/") if p]

                if parsed.path == "/api/cast-preview":
                    if not self._is_local_console():
                        self._send_json({"error": "预览仅供本机使用"}, HTTPStatus.FORBIDDEN)
                        return
                    with server_ref._cast_start_lock:
                        server_ref.stop_system_cast(CAST_PREVIEW_ID)
                    self._send_json({"ok": True})
                    return

                if len(parts) == 4 and parts[:2] == ["api", "fpv"] and parts[3] == "systemcast":
                    cid = urllib.parse.unquote(parts[2])
                    origin, host = self.headers.get("Origin"), self.headers.get("Host")
                    if origin and origin not in {f"http://{host}", f"https://{host}"}:
                        self._send_json({"error": "请从当前导播台断开投屏"}, HTTPStatus.FORBIDDEN)
                        return
                    if not FPV_CLIENT_ID_RE.fullmatch(cid):
                        self._send_json({"error": "无效的设备编号"}, HTTPStatus.BAD_REQUEST)
                        return
                    # A delayed click from a different tab must never stop a replacement session.
                    with server_ref._cast_start_lock:
                        current = server_ref.system_cast_status(cid)["sessionId"]
                        mismatch = current and self.headers.get("If-Match") != f'"{current}"'
                        if current and not mismatch:
                            server_ref.stop_system_cast(cid)
                    if mismatch:
                        self._send_json({"error": "投屏连接已更新，请重新确认"}, HTTPStatus.PRECONDITION_FAILED)
                    else:
                        self._send_json({"ok": True})
                    return

                # DELETE /api/whep-session/<mtx_path>/<session_id> (WebRTC session teardown)
                if len(parts) == 4 and parts[:2] == ["api", "whep-session"]:
                    mtx_path = urllib.parse.unquote(parts[2])
                    session_id = urllib.parse.unquote(parts[3])
                    mtx = server_ref._mediamtx
                    if mtx is None or not mtx.is_running():
                        self._send_json({"ok": True}, HTTPStatus.OK)
                        return
                    if not MEDIAMTX_PATH_RE.match(mtx_path) or not MEDIAMTX_SESSION_RE.match(session_id):
                        self._send_json({"error": "Invalid WHEP session path"}, HTTPStatus.BAD_REQUEST)
                        return
                    status, resp_hdrs, resp_body = mtx.proxy_whep(
                        "DELETE", f"/{mtx_path}/whep/{session_id}"
                    )
                    self._send_whep_proxy_response(status, resp_hdrs, resp_body, mtx_path=mtx_path)
                    return

                # DELETE /api/rooms/<code>
                if len(parts) == 3 and parts[:2] == ["api", "rooms"]:
                    raw_code = urllib.parse.unquote(parts[2])
                    clean_code = normalize_room_code(raw_code)
                    if not server_ref.delete_room(raw_code):
                        self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        return
                    self._send_json({"deleted": clean_code})
                    return

                # DELETE /api/rooms/<code>/demo
                if len(parts) == 4 and parts[:2] == ["api", "rooms"] and parts[3] == "demo":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    now = time.monotonic()
                    outbox: List[Tuple[bytes, Tuple[str, int]]] = []
                    snap: Optional[Dict[str, Any]] = None
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is not None:
                            removed = room.clear_demo_bots()
                            outbox.extend(server_ref._collect_room_state_packets(room))
                            snap = room.to_spectator_state(now, fpv_meta_fn=None)
                            snap["removed"] = removed
                    if snap is None:
                        self._send_json({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        return
                    server_ref._dispatch_udp(outbox)
                    for p in snap["players"]:
                        has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], now)
                        p["hasFpv"] = bool(has_fpv)
                        p["fpvUpdatedMs"] = fpv_ms
                    self._send_json(snap)
                    return

                # DELETE /api/rooms/<code>/players/<pid>
                if len(parts) == 5 and parts[:2] == ["api", "rooms"] and parts[3] == "players":
                    code = normalize_room_code(urllib.parse.unquote(parts[2]))
                    pid = urllib.parse.unquote(parts[4])
                    outbox = []
                    snap = None
                    err_resp = None
                    kick_now = time.monotonic()
                    with server_ref.lock:
                        room = server_ref.rooms.get(code) if code else None
                        if room is None:
                            err_resp = ({"error": "Room not found"}, HTTPStatus.NOT_FOUND)
                        else:
                            removed = room.remove_player(pid)
                            if removed is None:
                                err_resp = ({"error": "Player not found"}, HTTPStatus.NOT_FOUND)
                            else:
                                room.kicked_until[removed.client_id] = kick_now + KICK_COOLDOWN_SEC
                                if not removed.is_bot and removed.addr is not None:
                                    kicked_pkt = server_ref._build_kicked_payload(room.code, removed.client_id, "kicked")
                                    for _ in range(3):
                                        outbox.append((kicked_pkt, removed.addr))
                                server_ref.client_room.pop(removed.client_id, None)
                                server_ref._clear_player_addr(room.code, removed)
                                server_ref._sync_device_room_code(removed.client_id, "")
                                outbox.extend(
                                    server_ref._collect_room_state_packets(
                                        room, extra_addr=None if removed.is_bot else removed.addr
                                    )
                                )
                                snap = room.to_spectator_state(kick_now, fpv_meta_fn=None)
                    if err_resp is not None:
                        self._send_json(err_resp[0], err_resp[1])
                        return
                    assert snap is not None
                    server_ref._dispatch_udp(outbox)
                    for p in snap["players"]:
                        has_fpv, fpv_ms = server_ref._get_fpv_meta(p["id"], kick_now)
                        p["hasFpv"] = bool(has_fpv)
                        p["fpvUpdatedMs"] = fpv_ms
                    self._send_json(snap)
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
        for opt in (socket.SO_RCVBUF, socket.SO_SNDBUF):
            for buf_sz in (UDP_SOCKET_BUF_BYTES, 262144):
                try:
                    udp_sock.setsockopt(socket.SOL_SOCKET, opt, buf_sz)
                    break
                except OSError:
                    continue
        try:
            udp_sock.setsockopt(socket.IPPROTO_IP, socket.IP_TOS, UDP_DSCP_EF_TOS)
        except OSError:
            pass
        if os.name == "nt":
            try:
                # Disable WSAECONNRESET (10054) on ICMP Port Unreachable
                udp_sock.ioctl(0x9800000C, False)
            except (AttributeError, OSError, ValueError):
                pass
            try:
                import ctypes
                ctypes.windll.winmm.timeBeginPeriod(1)
                self._win_timer_active = True
            except Exception:
                self._win_timer_active = False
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
        t_beacon = threading.Thread(target=self._beacon_and_prune_loop, name="hado-beacon-prune", daemon=True)
        t_http = threading.Thread(target=httpd.serve_forever, kwargs={"poll_interval": 0.2}, name="hado-http", daemon=True)
        self._threads = [t_udp, t_sim, t_beacon, t_http]
        for t in self._threads:
            t.start()

        if self.enable_mediamtx:
            ephemeral = self.mediamtx_ephemeral_ports
            mtx = _MediaMtxManager(
                log_fn=self.log,
                lan_ips=self.lan_ips,
                binary_path=self.mediamtx_bin,
                api_port=0 if ephemeral else DEFAULT_MEDIAMTX_API_PORT,
                webrtc_port=0 if ephemeral else DEFAULT_MEDIAMTX_WEBRTC_PORT,
                webrtc_udp_port=0 if ephemeral else DEFAULT_MEDIAMTX_WEBRTC_UDP_PORT,
                rtmp_port=0 if ephemeral else DEFAULT_MEDIAMTX_RTMP_PORT,
                rtsp_port=0 if ephemeral else DEFAULT_MEDIAMTX_RTSP_PORT,
                srt_port=0 if ephemeral else DEFAULT_MEDIAMTX_SRT_PORT,
                allow_port_fallback=True,
            )
            if mtx.start():
                self._mediamtx = mtx
                self.log(
                    f"  MediaMTX    : {mtx.version} READY (WebRTC WHEP :{mtx.webrtc_port} / UDP :{mtx.webrtc_udp_port} / RTMP :{mtx.rtmp_port} / RTSP :{mtx.rtsp_port} / SRT :{mtx.srt_port})"
                )

        ips_str = ", ".join(self.lan_ips) if self.lan_ips else "127.0.0.1"
        net_info = self._get_server_net_info(force_refresh=True)
        self.log(f"HADO MR Arena V2/V3 Low-Latency Server READY! ({int(TICK_RATE_HZ)}Hz tick)")
        self.log(f"  Web Console : http://localhost:{self.http_port}  (LAN: http://{ips_str.split(',')[0].strip()}:{self.http_port})")
        self.log(f"  UDP Game    : {self.host}:{self.udp_port} (SO_RCVBUF/SNDBUF tuned + DSCP EF)")
        self.log(f"  LAN Beacon  : UDP broadcast :{self.discovery_port} (1 Hz)")
        self.log(f"  Build Hash  : {self.build_hash}")
        if net_info.get("warning"):
            self.log(f"  [NET WARN]  : {net_info['warning']}")

    def stop(self) -> None:
        self._stop_event.set()
        if self._mediamtx is not None:
            try:
                self._mediamtx.stop()
            except Exception:
                pass
            self._mediamtx = None
        if self._win_timer_active:
            self._win_timer_active = False
            try:
                import ctypes
                ctypes.windll.winmm.timeEndPeriod(1)
            except Exception:
                pass
        with self._cast_lock:
            cast_workers = list(self._cast_workers.values())
            self._cast_workers.clear()
            cast_sessions = list(self._system_casts.values())
            self._system_casts.clear()
        for w in cast_workers:
            w.stop()
        for session in cast_sessions:
            session.stop()
        with self._fpv_lock:
            self._fpv_created_cond.notify_all()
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
    parser.add_argument("--default-room", default="4829", help="Initial four-corner room code (empty to skip)")
    parser.add_argument("--no-default-room", action="store_true", help="Do not create a default room on startup")
    parser.add_argument("--no-port-fallback", action="store_true", help="Fail instead of falling back to another port when UDP/HTTP port is busy")
    parser.add_argument("--no-mediamtx", action="store_true", help="Disable embedded MediaMTX zero-transcoding WebRTC router")
    parser.add_argument("--mediamtx-bin", default="", help="Explicit path to mediamtx binary")
    parser.add_argument("--build-hash-file", type=Path, help="Version stamp from the matching Unity client build for a server-only deployment")
    parser.add_argument("--quiet", action="store_true", help="Suppress stdout server logs")
    args = parser.parse_args(argv)

    default_room = None if (args.no_default_room or not args.default_room) else args.default_room
    try:
        server = ArenaServer(
            host=args.host,
            http_port=args.http_port,
            udp_port=args.udp_port,
            discovery_port=args.discovery_port,
            default_room=None,
            quiet=args.quiet,
            allow_port_fallback=not args.no_port_fallback,
            enable_mediamtx=not args.no_mediamtx,
            mediamtx_bin=args.mediamtx_bin or None,
            build_hash_file=args.build_hash_file,
            court_directory=Path(__file__).resolve().parent / "courts",
        )
        if default_room:
            server.create_room(code=default_room, manual_court=True)
    except (OSError, ValueError) as exc:
        parser.error(str(exc))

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
