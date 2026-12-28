import unittest, tempfile, json, time
from pathlib import Path
import test_server as base
import arena_server as srv

class Mobile(unittest.TestCase):
    def setUp(self):
        self.fx=base.TestArenaServerV2("test_wire_struct_exact_offsets")
        self.fx.setUp()
        self.addCleanup(self.fx.tearDown)
        self.tmp=tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.server=self.fx.server
        self.server.court_directory=Path(self.tmp.name)
        self.room=self.server.get_room("4829")

    def send(self,action,**data):
        status,_,resp=self.fx.http_req("POST","/api/rooms/4829/"+action,dict({"expectedAnchorId":self.room.anchor_id},**data))
        return status,json.loads(resp)

    def test_fixed_and_renewed(self):
        for bad in [.2,21,True,None]:
            self.assertEqual(self.send("anchor",mode="touchCourt",width=bad,length=5)[0],400)
        old=self.room.anchor_id
        status,data=self.send("anchor",mode="touchCourt",width=3,length=5)
        self.assertEqual(status,200)
        self.assertTrue(data["touchCourt"])
        self.assertNotEqual(data["anchorId"],old)
        self.assertEqual(self.send("anchor",mode="touchCourt",width=4,length=5,expectedAnchorId=old)[0],409)
        self.assertTrue(self.room.to_protocol_room_state()["touchCourt"])
        clone=srv.ArenaRoom("4829")
        self.server._load_court(clone)
        self.assertTrue(clone.touch_court)
        self.assertEqual(clone.court_size,(3,5))
        self.assertFalse(clone.accept_court_measurement(dict(courtWidth=3.1,courtLength=5)))
        self.assertFalse(clone.ready_to_play(time.monotonic()))
        self.assertEqual(self.send("anchor",mode="restartManual")[1]["touchCourt"],False)

    def test_pair_and_stop(self):
        self.assertEqual(self.send("camera-pin")[0],403)
        self.assertEqual(self.send("anchor",mode="touchCourt",width=3,length=5)[0],200)
        status,info=self.send("camera-pin")
        self.assertEqual(status,200)
        pin=info["pin"]
        self.assertEqual(len(pin),8)
        self.assertNotIn(pin,str(self.room.to_spectator_state(time.monotonic())))
        def put(key,data=b'\xff\xd8\xffabc\xff\xd9'):
            return self.fx.http_req_raw('POST','/api/mobile?code=4829',data,{'X-Court':self.room.anchor_id,'X-Camera-Pin':key,'Content-Type':'image/jpeg'})[0]
        def get():
            return self.fx.http_req('GET','/api/mobile.jpg?code=4829')[0]
        self.assertEqual(put('bad'),403)
        self.assertEqual(put(pin,b'not an image'),400)
        self.assertEqual(put(pin),200)
        self.assertEqual(get(),200)
        self.room.mobile_frame=(time.monotonic()-3,b'x')
        self.assertEqual(get(),404)
        self.assertEqual(put(pin),200)
        self.assertEqual(self.send("camera-pin",stop=True)[0],200)
        self.assertEqual(put(pin),403)
        self.assertEqual(get(),404)
        self.assertEqual(self.fx.http_req('GET','/court-print')[0],200)
        self.assertEqual(self.fx.http_req('GET','/mobile')[0],200)

    def test_two_headsets(self):
        _,data=self.send("anchor",mode="touchCourt",width=3,length=5)
        now=time.monotonic()
        for i in (0,1):
            addr=("127.0.0.1",35500+i)
            player=self.room.add_or_update_player("test"+str(i),"PICO","PICO",i,addr,now)
            self.server.client_room[player.client_id]="4829"
            packet=dict(id=player.client_id,anchorId=data["anchorId"],located=True,courtWidth=3,courtLength=5)
            self.server._handle_tracking(packet,addr,now)
            self.assertFalse(player.tracking)
            packet["courtSampleId"]="a"*31+str(i)
            self.server._handle_tracking(packet,addr,now)
            self.assertTrue(player.tracking)
        self.assertTrue(self.room.ready_to_play(now))
        self.assertEqual(self.send("start")[0],200)
        self.assertEqual(self.send("anchor",mode="touchCourt",width=4,length=5)[0],409)

    def box_room(self):
        self.profile=dict(face="back",height=.12,right=.012,forward=-.13,gripHeight=0)
        status,snap=self.send("anchor",mode="box",box=self.profile,width=4,length=5)
        self.assertEqual(status,200)
        self.assertEqual(snap["box"],dict(self.profile,x=0,z=0,rev=1))
        self.pin=self.send("camera-pin")[1]["pin"]
        self.anchor=self.room.anchor_id

    def layout(self,key=None,**change):
        data=dict(anchorId=self.anchor,rev=1,width=4,length=5,x=.15,z=-.2)
        data.update(change)
        status,_,raw=self.fx.http_req_raw('POST','/api/rooms/4829/box-layout',json.dumps(data).encode(),
             {'Content-Type':'application/json','X-Camera-Pin':self.pin if key is None else key})
        return status,json.loads(raw)

    def test_box_rev_six_players(self):
        self.box_room()
        def report(i,rev,width=4):
            addr=("127.0.0.1",35500+i)
            packet=dict(id='box'+str(i),anchorId=self.anchor,boxRev=rev,located=True,
                        courtWidth=width,courtLength=5,courtSampleId=('%032x'%(i+1)))
            self.server._handle_tracking(packet,addr,time.monotonic())
        for i in range(6):
            cid='box'+str(i)
            self.room.add_or_update_player(cid,cid,"PICO",i%2,("127.0.0.1",35500+i),time.monotonic())
            self.server.client_room[cid]="4829"
            report(i,1)
        self.assertTrue(self.room.ready_to_play(time.monotonic()))
        state=self.layout()[1]
        self.assertFalse(state['canStart'])
        self.assertEqual(state['box']['rev'],2)
        self.assertEqual(state['anchorId'],self.anchor)
        self.assertEqual(self.room.to_protocol_room_state()['box'],state['box'])
        for i in range(5):
            report(i,2)
        report(5,1)
        self.assertEqual(self.send('start')[0],409)
        report(5,2)
        report(0,1)
        self.assertTrue(self.room.ready_to_play(time.monotonic()))
        status,state=self.layout(rev=2,width=4.2)
        self.assertEqual(status,200)
        self.assertEqual(state['box']['rev'],3)
        for i in range(6):
            report(i,3,4.2)
        self.assertTrue(self.room.ready_to_play(time.monotonic()))
        self.assertEqual(self.send('start')[0],200)
        self.assertEqual(self.layout(rev=3,width=4.5)[0],409)

    def test_box_persistence_and_limits(self):
        self.box_room()
        self.assertEqual(self.layout(key='000')[0],403)
        self.assertEqual(self.layout(rev=0)[0],409)
        self.assertEqual(self.layout(anchorId='old')[0],409)
        for change in [dict(width=1),dict(length=21),dict(x=-11),dict(z=True),dict(z=None)]:
            self.assertEqual(self.layout(**change)[0],400)
        status,state=self.layout(length=6)
        self.assertEqual(status,200)
        clone=srv.ArenaRoom("4829")
        self.server._load_court(clone)
        self.assertEqual(clone.box,state["box"])
        self.assertEqual(clone.court_size,(4,6))
        self.assertEqual(clone.camera_pin,'')
        self.assertEqual(self.layout(rev=1)[0],409)
        self.assertEqual(self.send("camera-pin",stop=True)[0],200)
        self.assertEqual(self.layout(rev=2)[0],403)
        self.assertNotIn("box",self.send("anchor",mode="restartManual")[1])

    def test_box_config_guards(self):
        for profile in [None,{},dict(face='side',height=.18),dict(face='top',height=-1)]:
            self.assertEqual(self.send("anchor",mode="box",box=profile,width=4,length=5)[0],400)
        self.assertIsNone(self.room.box)
        self.assertEqual(self.fx.http_req('GET','/box-print')[0],200)

    def test_box_frame_follows_layout(self):
        self.box_room()
        def push(version):
            return self.fx.http_req_raw('POST','/api/mobile?code=4829',b'\xff\xd8\xffbox\xff\xd9',
                {'Content-Type':'image/jpeg','X-Court':self.anchor,'X-Camera-Pin':self.pin,'X-Layout':str(version)})[0]
        self.assertEqual(push(1),200)
        self.assertIsNotNone(self.room.mobile_frame)
        self.assertEqual(self.layout()[0],200)
        self.assertIsNone(self.room.mobile_frame)
        self.assertEqual(push(1),409)
        self.assertEqual(push(2),200)
        self.assertEqual(self.send('camera-pin',stop=True)[0],200)
        self.assertEqual(push(2),403)

    def test_plain_box_dimensions_and_floor(self):
        params=dict(face="plain",width=.38,depth=.24,height=.13,forward=.035,right=0)
        for bad in [dict(depth=.38),dict(height=.26),dict(width=None),dict(width=True),dict(right=.5),dict(height=0)]:
            self.assertEqual(self.send("anchor",mode="box",box={**params,**bad},width=3,length=4)[0],400)
        status,state=self.send("anchor",mode="box",box=params,width=3,length=4)
        self.assertEqual(status,200)
        self.assertTrue(state['box']['measureFloor'])
        self.assertEqual(self.room.to_protocol_room_state()['box'],state['box'])
        clone=srv.ArenaRoom("4829")
        self.server._load_court(clone)
        self.assertEqual(clone.box,state['box'])
        self.assertEqual(clone.box['forward'],.035)
