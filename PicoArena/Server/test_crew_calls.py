"""Team cooperation applies only to active, same-side participants. No sockets required."""
import json
import time
import unittest

import arena_server as game


class CrewCallTests(unittest.TestCase):
    def setUp(self):
        self.server = game.ArenaServer(host="127.0.0.1", http_port=0, udp_port=0,
                                      discovery_port=0, default_room=None, enable_mediamtx=False)
        self.room = game.ArenaRoom("2486")
        self.server.rooms[self.room.code] = self.room
        self.t = time.monotonic()
        self.members = {}
        for n, (cid, team) in enumerate((("nova", 0), ("flint", 0), ("ember", 1), ("sun", 1))):
            addr = ("127.0.0.1", 18000+n)
            player = self.room.add_or_update_player(cid, cid, "PC", team, addr, self.t)
            self.server.addr_room[addr] = (self.room.code, cid)
            self.server.client_room[cid] = self.room.code
            self.members[cid] = player
        self.room.start_match(countdown=0)
        self.sent = []
        self.server._dispatch_udp = self.sent.extend

    def call(self, cid, kind="ask", dt=0, ref=None, addr=None):
        self.sent.clear()
        self.server._handle_crew_call({"id":cid, "kind":kind, "ref":ref}, addr or self.members[cid].addr, self.t + dt)
        return [(json.loads(payload[1:]), dest) for payload, dest in self.sent]

    def test_two_way_team_only_explicit_reference_does_not_change_score(self):
        calls = self.call("nova")
        self.assertEqual({d for _,d in calls}, {self.members[n].addr for n in ("nova","flint")})
        ask = calls[0][0]
        self.assertEqual((ask["team"],ask["room"],ask["kind"]), (0,"2486","ask"))
        self.assertEqual(set(ask), {"room","team","serial","kind","actor","reference"})
        self.assertFalse(self.call("flint"))  # independent asks do not imply acceptance
        self.assertFalse(self.call("flint","ack",ref=ask["reference"]+1))
        self.assertFalse(self.call("ember","ack",ref=ask["reference"]))
        self.assertFalse(self.call("nova","ack",1.4,ask["reference"]))
        calls = self.call("flint","ack",ref=ask["reference"])
        self.assertEqual({d for _,d in calls},{self.members[n].addr for n in ("nova","flint")})
        self.assertEqual(calls[0][0]["actor"],"flint")
        self.assertGreater(calls[0][0]["serial"], ask["serial"])
        self.assertEqual((self.room.blue_score,self.room.red_score), (0,0))
        self.assertFalse(self.call("flint","ack",1.5,ask["reference"]))
        self.assertFalse(self.call("flint","ask",.1))  # repeat cooldown

    def test_out_of_round_and_non_participants_do_not_emit(self):
        self.room.state = game.STATE_WAITING
        self.assertFalse(self.call("nova"))
        self.room.state = game.STATE_PLAYING
        self.members["nova"].alive = False
        self.assertFalse(self.call("nova"))
        self.members["nova"].alive = True
        self.assertFalse(self.call("nova",addr=("127.0.0.1",19000)))
        self.members["flint"].last_seen = self.t - 45
        self.assertFalse(self.call("nova"))
        self.members["flint"].is_bot = True
        self.assertFalse(self.call("nova"))

    def test_expired_request_and_match_reset(self):
        first = self.call("nova")[0][0]
        for p in self.members.values(): p.last_seen = self.t + 4.2
        self.assertFalse(self.call("flint","ack",4.2,first["reference"]))
        second = self.call("nova","ask",4.2)[0][0]
        self.assertGreater(second["reference"],first["reference"])
        self.room.reset_match()
        self.assertFalse(self.room.crew_calls)
        self.room.start_match(countdown=0)
        self.assertFalse(self.call("flint","ack",ref=second["reference"]))

    def test_independent_simultaneous_team_requests(self):
        blue = self.call("nova")[0][0]
        red = self.call("ember")
        self.assertEqual({d for _,d in red}, {self.members[n].addr for n in ("ember","sun")})
        self.assertNotEqual(blue["reference"], red[0][0]["reference"])
        self.assertFalse(self.call("flint","ack",ref=red[0][0]["reference"]))
