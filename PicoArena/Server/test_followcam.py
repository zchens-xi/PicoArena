import http.client
import json
import time
import unittest
from unittest.mock import patch

import followcam as app


class RehearsalTest(unittest.TestCase):
    def setUp(self):
        self.trial = app.Rehearsal()
        self.addCleanup(self.trial.stop)
        self.trial.start()
        self.port = self.trial.port
        self.room = self.trial.server.get_room(app.ROOM)

    def frame(self, rev="1"):
        client = http.client.HTTPConnection("127.0.0.1", self.port, timeout=3)
        try:
            client.request("POST", "/api/mobile?code="+app.ROOM, b"\xff\xd8\xffmock\xff\xd9",
                           {"Content-Type":"image/jpeg","X-Court":self.trial.anchor,
                            "X-Layout":rev, "X-Camera-Pin":self.trial.pin})
            response = client.getresponse()
            response.read()
            return response.status
        finally:
            client.close()

    def test_wait_live_play_end_restart_lost(self):
        s = app.api(self.port)
        self.assertEqual(s["state"],"WAITING")
        self.assertTrue(all(p["isBot"] and p["located"] for p in s["players"]))
        self.assertEqual({p["team"] for p in s["players"]},{0,1})
        self.assertIsNone(self.trial.server.court_directory)
        self.assertEqual([s["box"][k] for k in ("width","depth","height")],[.21,.4,.14])
        self.assertEqual(self.frame("2"),409)
        self.trial.tick()
        self.assertEqual(self.trial.rounds,0)
        self.assertEqual(self.frame(),200)
        self.trial.tick()
        self.assertEqual(self.room.state,"COUNTDOWN")
        deadline=time.monotonic()+6
        while time.monotonic()<deadline:
            self.assertEqual(self.frame(),200)
            self.trial.tick()
            state=app.api(self.port)
            if state["orbs"]:
                break
            time.sleep(.08)
        self.assertTrue(state["orbs"])
        self.assertEqual(state["state"],"PLAYING")
        with self.trial.server.lock:
            self.room.finish_match()
        self.trial.tick()
        self.assertEqual(self.trial.rounds,1)
        self.trial.finished-=5
        self.trial.tick()
        self.assertEqual(self.trial.rounds,2)
        with self.trial.server.lock:
            self.room.mobile_frame=None
        self.trial.tick()
        self.assertEqual(self.room.state,"WAITING")

    def test_never_autostart_human(self):
        with self.trial.server.lock:
            self.room.add_or_update_player("player","player","PC",0,None,time.monotonic())
        self.assertEqual(self.frame(),200)
        self.trial.tick()
        self.assertEqual(self.room.state,"WAITING")

    def test_sse_and_camera_room(self):
        conn=http.client.HTTPConnection("127.0.0.1",self.port,timeout=3)
        conn.request("GET","/api/stream?code="+app.ROOM)
        with conn.getresponse() as r:
            line=r.readline()
        conn.close()
        self.assertTrue(line.startswith(b"data:"))
        s=json.loads(line[5:])
        self.assertTrue(s["touchCourt"])
        self.assertEqual(s["anchorId"],self.trial.anchor)
        self.assertNotIn("pin",s)
        self.assertEqual(s["box"]["face"],"plain")

    @patch.object(app,"adb",return_value="A device usb:1 model:PGT_AN10\nB device usb:2 model:A8110\nC unauthorized usb:3 model:PGT_AN10\nD device usb:4 model:other")
    def test_device_filter(self, _adb):
        self.assertEqual(app.devices(),{"A":"phone","B":"pico"})
