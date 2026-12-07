#!/usr/bin/env python3
"""Run one native simulated PICO with five tick-driven AI through a shared-anchor match."""
import json
from urllib.error import HTTPError

from test_lan_v21 import Match, Peer, main, wire


def play(http, udp):
    pico = Peer(udp, "pico2221", 0, "PICO")
    pico.head = (0, 1.60, -.60)
    match = Match(http, [pico])

    def tracking(located, publish=False):
        pico.send(bytes([wire.MSG_TRACKING]) + json.dumps({
            "id": pico.name, "anchorId": "marker:222", "located": located, "publish": publish,
        }).encode())

    def rejected_start():
        try:
            match.action("start", countdown=0)
        except HTTPError as exc:
            with exc:
                assert exc.code == 409, exc.code
            return
        raise AssertionError("Unlocated PICO was allowed to start")

    try:
        match.wait(lambda: len(match.state()["players"]) == 1, "simulate real PICO joining alone")
        match.action("rules", duration=30, maxPetals=2, winKo=3)
        filled = match.action("bots", action="fill")
        bots = [p for p in filled["players"] if p["isBot"]]
        assert filled["spawned"] == 5 and len(bots) == 5 and all(p["located"] for p in bots)
        assert [p["team"] for p in filled["players"]].count(0) == 3
        assert [p["team"] for p in filled["players"]].count(1) == 3
        rejected_start()
        tracking(False, publish=True)
        match.wait(lambda: match.state()["anchorId"] == "marker:222", "offline anchor published")
        rejected_start()
        tracking(True)
        match.wait(lambda: match.state()["canStart"], "only real PICO needs localization")
        match.action("start", countdown=0)

        shots = set()
        seen_ids = set()
        charge_seen = False
        initial = {p["id"]: p["headPos"] for p in bots}
        moved = False
        def sample():
            nonlocal charge_seen, moved
            snap = match.state()
            assert snap["state"] != "PAUSED", snap
            for p in snap["players"]:
                if not p["isBot"]:
                    continue
                assert p["located"] and abs(p["headPos"][0]) <= 2.56
                x, _, z = p["headPos"]
                assert (-1.36 <= z <= 1.15 if p["team"] == 0 else 1.95 <= z <= 4.46), p
                charge_seen |= p["rightHandTracked"] and p["chargeRatio"] >= 110
                moved |= abs(x - initial[p["id"]][0]) > .15
            pico.receive()
            for packet in pico.inbox:
                if packet[0] == wire.MSG_FIRE and len(packet) >= wire.FIRE_STRUCT.size:
                    rec = wire.FIRE_STRUCT.unpack_from(packet)
                    if rec[2].startswith(b"bot"):
                        seen_ids.add(rec[2])
                        shots.add(bool(rec[-2]))
            return snap if snap["state"] == "SUMMARY" else None

        final = match.wait(sample, "one PICO and five AI finish the full match", 53)
        assert len(seen_ids) >= 3 and charge_seen and shots == {False, True} and moved
        assert final["blueScore"] + final["redScore"] >= 1 and final["mvpId"]
        assert any(p["isBot"] and p["hits"] > 0 and p["ko"] > 0 for p in final["players"])
        print("PASS: shared marker, five AI, both teams, tracked charge, normal/heavy FIRE, K.O. and MVP", flush=True)
    finally:
        pico.sock.close()


if __name__ == "__main__":
    main(play)
