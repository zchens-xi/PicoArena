#!/usr/bin/env python3
"""Run a loopback V4 match against a separate arena_server.py process using six UDP peers."""
import json
import math
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
from urllib.request import Request, urlopen

SERVER = Path(__file__).resolve().parent
sys.path.insert(0, str(SERVER))
import arena_server as wire

HOST = "127.0.0.1"
ROOM = "4829"
LAN_HEADER = wire.packet_header(wire.load_build_hash())
IDENTITY = (0, 0, 0, 1)
RED_FORWARD = (0, 1, 0, 0)


def port(kind):
    with socket.socket(socket.AF_INET, kind) as sock:
        sock.bind((HOST, 0))
        return sock.getsockname()[1]


class Peer:
    def __init__(self, udp, name, team, device, protocol=4):
        self.addr = (HOST, udp)
        self.name, self.team = name, team
        self.build, self.charge, self.shield = 0, 0, False
        self.head = (-.85, 1.60, .05) if team == 0 else (0, 1.60, 3.0)
        self.head_rotation = IDENTITY if team == 0 else RED_FORWARD
        self.hand = None
        self.shield_pos = (0, 1.24, 2.30)
        self.pose_seq = self.fire_seq = 0
        self.inbox = []
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.sock.bind((HOST, 0))
        self.sock.setblocking(False)
        payload = {"id": name, "name": name, "team": team, "code": ROOM, "device": device, "proto": protocol}
        self.send(bytes([wire.MSG_JOIN_ROOM]) + json.dumps(payload).encode())

    def send(self, packet):
        self.sock.sendto(LAN_HEADER + packet, self.addr)

    def tracking(self, anchor, located=True):
        payload = {"id": self.name, "anchorId": anchor, "located": located, "publish": False}
        self.send(bytes([wire.MSG_TRACKING]) + json.dumps(payload).encode())

    def pose(self):
        self.pose_seq += 1
        base = wire.POSE_STRUCT.pack(wire.MSG_POSE, self.team * 3, self.name.encode(), self.pose_seq,
            *self.head, *self.head_rotation, int(self.shield), *self.shield_pos, *self.head_rotation, 255, 99)
        flags = 1 | (2 if self.shield else 0)
        hand_rotation = tuple(round(q * 32767) for q in self.head_rotation)
        forward = 1 if self.team == 0 else -1
        hand = self.hand or tuple(round(100 * value) for value in
            (self.head[0] + .29 * forward, self.head[1] - .34, self.head[2] + .38 * forward))
        self.send(base + wire.HAND_STRUCT.pack(*hand, *hand_rotation, self.charge, 0, self.build, flags))

    def fire(self, charged=False, x=0, *, origin=None, direction=None):
        self.fire_seq += 1
        z, dz = (.30, 1) if self.team == 0 else (2.65, -1)
        self.send(wire.FIRE_STRUCT.pack(wire.MSG_FIRE, self.team * 3, self.name.encode(), self.fire_seq,
            *(origin or (x, 1.24, z)), *(direction or (0, 0, dz)), int(charged), self.team))
        return self.fire_seq

    def receive(self):
        while True:
            try:
                packet, _ = self.sock.recvfrom(65536)
                if packet.startswith(LAN_HEADER):
                    self.inbox.append(packet[len(LAN_HEADER):])
            except BlockingIOError:
                break
        del self.inbox[:-1024]

    def take(self, predicate):
        self.receive()
        for i, packet in enumerate(self.inbox):
            if predicate(packet):
                return self.inbox.pop(i)
        return None


class Match:
    def __init__(self, http, peers):
        self.url = f"http://{HOST}:{http}"
        self.peers = peers
        self.last_pose = 0.0

    def request(self, route, data=None):
        req = Request(self.url + route, data=None if data is None else json.dumps(data).encode(),
                      headers={"Content-Type": "application/json"})
        with urlopen(req, timeout=1.0) as response:
            return json.load(response)

    def action(self, name, **data):
        return self.request(f"/api/rooms/{ROOM}/{name}", data)

    def state(self):
        return self.request(f"/api/state?code={ROOM}")

    def pump(self):
        if time.monotonic() - self.last_pose >= .035:
            self.last_pose = time.monotonic()
            for peer in self.peers:
                peer.pose()
                peer.receive()

    def wait(self, fn, description, timeout=2.8):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            self.pump()
            result = fn()
            if result:
                return result
            time.sleep(.010)
        raise AssertionError(f"Timed out: {description}")

    def delay(self, seconds):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            self.pump()
            time.sleep(.010)

    def player(self, peer):
        return next(p for p in self.state()["players"] if p["id"] == peer.name)

    def shot(self, peer, charged=False, x=0, **ray):
        seq = peer.fire(charged, x, **ray)
        def ack(packet):
            return (len(packet) == 56 and packet[0] == wire.MSG_FIRE
                    and packet[2:10] == peer.name.encode()
                    and wire.FIRE_V4_STRUCT.unpack_from(packet, 44)[0] == seq)
        packet = self.wait(lambda: peer.take(ack), "authoritative shot confirmation")
        _, speed, radius = wire.FIRE_V4_STRUCT.unpack_from(packet, 44)
        return wire.FIRE_STRUCT.unpack_from(packet)[3], speed, radius

    def hit(self, orb, peer, kind, hp=None):
        def matches(packet):
            return (len(packet) == 36 and packet[0] == wire.MSG_HIT
                    and wire.HIT_STRUCT.unpack_from(packet)[3] == orb)
        packet = self.wait(lambda: peer.take(matches), f"contact for orb {orb}")
        event, remaining, _, *_ = wire.HIT_V4_STRUCT.unpack_from(packet, wire.HIT_STRUCT.size)
        assert event == kind, (event, kind)
        if hp is not None:
            assert remaining == hp, (remaining, hp)
        return wire.HIT_STRUCT.unpack_from(packet)[-1]

    def rejection(self, peer, charged=False):
        seq = peer.fire(charged)
        self.wait(lambda: peer.take(lambda p: len(p) == 5 and wire.FIRE_REJECT_STRUCT.unpack(p) ==
                  (wire.MSG_FIRE_REJECT, seq)), "server firing gate")


def play(http, udp):
    blue = Peer(udp, "v21blue1", 0, "PC")
    red = Peer(udp, "v21red01", 1, "PICO")
    match = Match(http, [blue, red])
    try:
        match.wait(lambda: len(match.state()["players"]) == 2, "two V4 clients join")
        legacy = Peer(udp, "legacy01", 0, "PC", protocol=3)
        try:
            match.wait(lambda: legacy.take(lambda packet: packet[0] == wire.MSG_ROOM_STATE
                       and bool(json.loads(packet[1:]).get("error"))), "legacy peer rejected by a V4 room")
        finally:
            legacy.sock.close()
        for team in (0, 1):
            for lane, x in enumerate((-2.06, 2.06), 1):
                peer = Peer(udp, f"pass{team:02}{lane:02}", team, "PC")
                peer.head = (x, 1.64, -.38 if team == 0 else 3.38)
                match.peers.append(peer)
        match.wait(lambda: len(match.state()["players"]) == 6, "full 3v3 roster")
        match.action("rules", shieldHp=1, maxPetals=2, duration=30, winKo=3)
        blue.build, red.build = 1, 2
        blue.charge = 192
        match.wait(lambda: match.player(red)["maxShieldHp"] == 3 and match.player(blue)["build"] == 1, "Aegis and Titan profiles")
        def hand(packet):
            if len(packet) < 99 or packet[0] != wire.MSG_POSE_BATCH_V4:
                return False
            for offset in range(6, len(packet), wire.POSE_ENTRY_STRUCT.size + wire.HAND_STRUCT.size):
                if packet[offset + 1:offset + 9] == blue.name.encode():
                    return wire.HAND_STRUCT.unpack_from(packet, offset + wire.POSE_ENTRY_STRUCT.size)[7] == 192
            return False
        match.wait(lambda: red.take(hand), "quantized remote hand charge")
        red.tracking(match.state()["anchorId"])
        match.wait(lambda: match.state()["canStart"], "headset confirmed both floor points")
        match.action("start", countdown=0)
        match.wait(lambda: match.state()["state"] == "PLAYING", "match start")

        red.shield = True
        match.wait(lambda: match.player(red)["shieldActive"], "fresh shield raise")
        orb, speed, radius = match.shot(blue)
        assert math.isclose(speed, 15.5) and math.isclose(radius, .098, abs_tol=1e-6)
        assert match.hit(orb, blue, wire.HIT_PARRY, 3) == 0
        assert match.hit(orb, red, wire.HIT_PARRY, 3) == 0
        match.wait(lambda: red.take(lambda p: len(p) == 56 and p[0] == wire.MSG_FIRE and
                   p[2:10] == red.name.encode() and wire.FIRE_V4_STRUCT.unpack_from(p, 44)[0] == -1), "reflected dart to defender")
        match.rejection(red, charged=True)
        match.shot(red, x=.75)
        match.rejection(red)
        match.delay(.41)
        orb, _, _ = match.shot(blue)
        match.hit(orb, blue, wire.HIT_BLOCK, 2)
        orb, speed, radius = match.shot(blue, charged=True)
        assert math.isclose(speed, 15.5 * .88, abs_tol=1e-5) and math.isclose(radius, .195, abs_tol=1e-6)
        match.hit(orb, red, wire.HIT_SHATTER, 0)
        broken = match.player(red)
        assert not broken["shieldActive"] and 3.6 <= broken["shieldRechargeIn"] <= 4.0
        match.wait(lambda: match.player(red)["shieldHp"] == 3, "4 second shield recharge", 4.5)
        match.wait(lambda: match.player(red)["shieldActive"], "held shield resumes without fresh up-edge")
        orb, _, _ = match.shot(blue)
        match.hit(orb, blue, wire.HIT_BLOCK, 2)
        red.shield = False
        match.wait(lambda: not match.player(red)["shieldActive"], "lowered shield")
        red.head = (0, 1.6, 1.40)
        match.wait(lambda: match.player(red)["headPos"][2] < 1.55, "opposing-half pose")
        match.rejection(red)
        red.head = (0, 1.6, 3.0)
        match.wait(lambda: match.player(red)["headPos"][2] >= 3.0, "back within own half")

        for ko in range(1, 4):
            orb, _, _ = match.shot(blue, charged=True)
            assert match.hit(orb, blue, wire.HIT_BODY) == 3
            match.wait(lambda: match.state()["blueScore"] == ko and match.player(red)["petals"] == 0, f"life-wing depletion and KO {ko}")
            if ko < 3:
                match.wait(lambda: match.player(red)["alive"], "respawn", 2.8)
                orb, _, _ = match.shot(blue, charged=True)
                match.hit(orb, blue, wire.HIT_PROTECTED)
                match.wait(lambda: match.player(red)["invulnIn"] == 0, "spawn protection expires", 2.0)
        assert match.state()["state"] == "SUMMARY" and match.state()["winner"] == 0
        print("PASS: full 3v3 round, shield costs 1/2, parry, reflection, shatter, recharge, hand and KO winner", flush=True)

        match.action("reset")
        match.action("rules", standardMode=True, shieldHp=3, maxPetals=4, overtimeEnabled=False)
        match.action("start", countdown=0)
        match.wait(lambda: match.player(blue)["build"] == 3 and match.player(red)["maxShieldHp"] == 3, "standard override")
        tap_time = time.monotonic()
        orb, speed, radius = match.shot(blue)
        assert math.isclose(speed, 19.5) and math.isclose(radius, .058, abs_tol=1e-6)
        assert match.hit(orb, blue, wire.HIT_BODY) == 1
        match.delay(max(0, tap_time + .245 - time.monotonic()))
        orb, _, _ = match.shot(blue)
        match.hit(orb, blue, wire.HIT_PROTECTED)
        assert match.player(red)["petals"] == 3
        match.wait(lambda: match.state()["state"] == "SUMMARY", "complete 30 second draw", 34)
        state = match.state()
        assert (state["winner"], state["blueScore"], state["redScore"]) == (-1, 0, 0), state
        print("PASS: standard profile, hit protection, natural 0–0 draw", flush=True)
    finally:
        for peer in match.peers:
            peer.sock.close()


def main(scenario=play):
    http, udp, discovery = port(socket.SOCK_STREAM), port(socket.SOCK_DGRAM), port(socket.SOCK_DGRAM)
    while discovery == udp:
        discovery = port(socket.SOCK_DGRAM)
    # Use a private working directory and stop only the process this scenario started.
    with tempfile.TemporaryDirectory(prefix="pico-v21-") as folder, open(Path(folder) / "server.log", "w+") as log:
        cmd = [sys.executable, str(SERVER / "arena_server.py"), "--host", HOST,
               "--http-port", str(http), "--udp-port", str(udp), "--discovery-port", str(discovery),
               "--no-mediamtx", "--no-port-fallback"]
        proc = subprocess.Popen(cmd, cwd=folder, stdout=log, stderr=subprocess.STDOUT,
                                env={**os.environ, "PYTHONDONTWRITEBYTECODE": "1"})
        try:
            wait = Match(http, ())
            def ready():
                try:
                    return wait.state()
                except OSError:
                    if proc.poll() is not None:
                        raise RuntimeError(f"Server exited {proc.returncode}")
                    return None
            wait.wait(ready, "server ready", 5)
            scenario(http, udp)
        except Exception:
            log.flush()
            log.seek(0)
            print(log.read()[-8000:], file=sys.stderr)
            raise
        finally:
            proc.terminate()
            try:
                proc.wait(timeout=4)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()


if __name__ == "__main__":
    main()
