#!/usr/bin/env python3
"""Exercise v2.2 authority over real loopback UDP/HTTP against a separate server process."""
import json
import time

from test_lan_v21 import Match, Peer, main, wire


def play(http, udp):
    blue = Peer(udp, "blue2201", 0, "PC")
    flank = Peer(udp, "blue2202", 0, "PC")
    blue_spare = Peer(udp, "blue2203", 0, "PICO")
    red = Peer(udp, "red22001", 1, "PICO")
    protected = Peer(udp, "red22002", 1, "PICO")
    red_spare = Peer(udp, "red22003", 1, "PC")
    match = Match(http, [blue, flank, blue_spare, red, protected, red_spare])
    straight = {"origin": (0, 1.24, 1.84), "direction": (0, 0, 1)}
    diagonal = {"origin": (-.49, 1.24, 1.60), "direction": (.7, 0, 1)}

    def control(peer, msg_type):
        peer.send(bytes([msg_type]) + json.dumps({"id": peer.name}).encode())

    def start(**rules):
        match.action("reset")
        match.action("rules", duration=30, **rules)
        anchor = match.state()["anchorId"]
        for headset in (blue_spare, red, protected):
            headset.tracking(anchor)
        match.wait(lambda: match.state()["canStart"], "all headsets confirmed both floor points")
        match.action("start", countdown=0)
        match.wait(lambda: match.state()["state"] == "PLAYING", "no countdown")
        match.delay(.09)

    def packet_for(peer, key, predicate):
        def matches(packet):
            if packet[0] != wire.MSG_ROOM_STATE:
                return False
            raw = json.loads(packet[1:])
            return any(p["id"] == key.name and predicate(p) for p in raw.get("players", []))
        return peer.take(matches)

    def hit(peer, kind, hp=None, **ray):
        orb, _, _ = match.shot(peer, **ray)
        return match.hit(orb, peer, kind, hp)

    try:
        blue.head = (-.70, 1.6, 0)
        flank.head = (-1.2, 1.6, .3)
        blue_spare.head = (2.05, 1.6, .3)
        red.head = (0, 1.6, 3.0)
        protected.head = (2.1, 1.6, 3.6)
        red_spare.head = (-2.1, 1.6, 3.8)
        match.wait(lambda: len(match.state()["players"]) == 6, "3v3 ready")
        start(shieldHp=3, maxPetals=8)
        control(blue, wire.MSG_OVERDRIVE)
        match.delay(.05)
        assert match.player(blue)["overdriveIn"] == 0
        red.shield = True
        match.wait(lambda: match.player(red)["shieldActive"], "raised shield")
        match.delay(.40)
        hit(blue, wire.HIT_BLOCK, 2, **straight)
        hit(flank, wire.HIT_SHATTER, 0, **diagonal)
        assert 1.55 < match.player(red)["overloadIn"] <= 1.8
        assert match.player(red)["shieldRechargeIn"] > 3.7
        assert match.player(blue)["energy"] == 33 and match.player(flank)["energy"] == 33
        assert match.player(flank)["breaks"] == 1
        feed = match.state()["events"]
        for kind in ("crossfire", "shieldBreak"):
            event = next(e for e in feed if e["kind"] == kind)
            assert event["actorId"] == flank.name and event["team"] == 0, event
        assert match.player(red)["headRot"] == [0, 1, 0, 0]
        tap = time.monotonic()
        match.shot(red, x=1.6)
        match.delay(max(0, tap + .15 - time.monotonic()))
        match.rejection(red)
        red.shield = False
        # The preceding hit by flank sets up this body hit by the other flank.
        # A straight entry is 35 degrees from flank's previous shield hit.
        assert hit(blue, wire.HIT_BODY, **straight) == 2
        assert match.player(red)["petals"] == 6
        for _ in range(2):
            match.delay(.37)
            assert hit(blue, wire.HIT_BODY, **straight) == 1
        assert match.player(blue)["energy"] == 100
        control(blue, wire.MSG_OVERDRIVE)
        match.wait(lambda: packet_for(blue, blue, lambda p: p["energy"] == 0 and p["overdriveIn"] > 5.7),
                   "accepted overdrive via UDP")
        match.delay(.13)
        tap = time.monotonic()
        match.shot(blue, x=1.6)
        match.delay(max(0, tap + .105 - time.monotonic()))
        match.shot(blue, x=1.6)
        print("PASS: shield and body crossfire, overload cadence, energy cap and 6s Overdrive", flush=True)

        protected.head = (0, 1.6, 3.48)
        start(shieldHp=3, maxPetals=1)
        red.shield = True
        match.wait(lambda: match.player(red)["shieldActive"], "covering teammate")
        hit(blue, wire.HIT_PARRY, 3, **straight)
        match.wait(lambda: match.player(red)["saves"] == 1, "guardian confirmed")
        assert match.player(red)["energy"] == 55 and match.player(red)["parries"] == 1
        assert match.player(protected)["petals"] == 1
        feed = match.state()["events"]
        for kind in ("guardian", "parry"):
            event = next(e for e in feed if e["kind"] == kind)
            assert event["actorId"] == red.name and event["team"] == 1, event
        assert protected.name in next(e["text"] for e in feed if e["kind"] == "guardian")

        for axis, step in (("x", 1), ("z", -1), ("yaw", 1)):
            match.action("offset", id=protected.name, axis=axis, step=step)
        match.wait(lambda: packet_for(protected, protected, lambda p: p["offsetRevision"] == 3
            and p["offsetX"] == .05 and p["offsetZ"] == -.05 and p["offsetYaw"] == 2),
            "offset transmitted to specific PICO")
        assert match.player(red)["offsetRevision"] == 0
        match.action("offset", id=protected.name, axis="reset")
        match.wait(lambda: packet_for(protected, protected, lambda p: p["offsetRevision"] == 4
            and not any(p[k] for k in ("offsetX", "offsetZ", "offsetYaw"))), "offset reset transmitted")
        print("PASS: Guardian Save 30+25 energy, bounded single-device offsets and reset", flush=True)

        protected.head = (2.1, 1.6, 3.6)
        red.shield = False
        start(shieldHp=3, maxPetals=4, overtimeEnabled=True)
        # Genuine extended heartbeat packets supply 45+45ms of one-way estimates.
        for peer in (blue, red):
            peer.send(wire.PING_RTT_STRUCT.pack(wire.MSG_PING, 5, 1, 90))
            match.wait(lambda: match.player(peer)["rttMs"] == 90, "heartbeat RTT")
        match.delay(.13)
        red.head = (1.40, 1.6, 3.0)
        red.pose()
        # The position jumps aside on the server before the shot is sent from the same host.
        match.wait(lambda: match.player(red)["headPos"][0] > 1, "moved current pose")
        assert hit(blue, wire.HIT_BODY, origin=(0, 1.24, 2.68), direction=(0, 0, 1)) == 1

        red.head = (0, 1.6, 3.0)
        red.shield = True
        match.wait(lambda: match.player(red)["shieldActive"], "historical shield raised")
        match.delay(.392)
        red.shield = False
        red.pose()
        match.wait(lambda: not match.player(red)["shieldActive"], "shield lowered live")
        assert hit(blue, wire.HIT_PARRY, 3, origin=(0, 1.24, 2.28), direction=(0, 0, 1)) == 0
        print("PASS: RTT-based body rewind and historical parry up-edge", flush=True)

        overtime = match.wait(lambda: (snap if (snap := match.state())["overtime"] else None),
                              "natural 30s regulation tie enters overtime", 32)
        assert overtime["state"] == "PLAYING" and 19 < overtime["timeLeft"] <= 20
        assert overtime["maxPetals"] == 1 and all(p["petals"] == 1 for p in overtime["players"])
        before = match.player(blue)["energy"]
        match.delay(.42)
        assert match.player(blue)["energy"] > before
        hit(blue, wire.HIT_BODY, **straight)
        final = match.state()
        assert final["state"] == "SUMMARY" and final["winner"] == 0 and final["decisiveKo"]
        assert final["mvpId"] == blue.name and final["decisiveOrb"]["trail"]
        assert final["blueScore"] == 1 and final["redScore"] == 0
        event = next(e for e in final["events"] if e["kind"] == "ko")
        assert event["actorId"] == blue.name and event["team"] == 0, event
        print("PASS: Golden Point clock, one-wing cap, passive energy, decisive replay path and MVP", flush=True)
    finally:
        for peer in match.peers:
            peer.sock.close()


if __name__ == "__main__":
    main(play)
