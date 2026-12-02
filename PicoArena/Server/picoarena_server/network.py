"""LAN interface discovery and broadcast address enumeration (stdlib only)."""

from __future__ import annotations

import socket
import struct
from typing import List, Tuple

try:
    import fcntl
except ImportError:  # pragma: no cover - non-POSIX fallback
    fcntl = None  # type: ignore[assignment]


def discover_lan_interfaces() -> Tuple[List[str], List[str]]:
    """Return (lan_ips, broadcast_addrs) using Linux stdlib sockets/ioctl with safe fallbacks."""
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

    # Linux ioctl interface enumeration for broadcast addresses
    if fcntl is not None and hasattr(socket, "if_nameindex"):
        SIOCGIFADDR = 0x8915
        SIOCGIFBRDADDR = 0x8919
        try:
            sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            try:
                for _, ifname in socket.if_nameindex():
                    if ifname == "lo":
                        continue
                    ifreq = struct.pack("256s", ifname[:15].encode("utf-8"))
                    try:
                        addr_res = fcntl.ioctl(sock.fileno(), SIOCGIFADDR, ifreq)
                        ip = socket.inet_ntoa(addr_res[20:24])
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
