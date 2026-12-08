import argparse, base64, hashlib, json, math, sys, tempfile, unittest
from pathlib import Path
try:
    import cv2
    import numpy as np
except ImportError:
    cv2=np=None
from aruco_field import settings
from room_scan import ScanError
from sideline_aruco import calibrate

def fixture():
    w,h=1920,1080; C=np.array([-.5,1.,-2.35])
    norm=lambda x:x/np.linalg.norm(x)
    fw=norm(np.array([0,.58,.55])-C);rt=norm(np.cross([0,1,0],fw));up=np.cross(fw,rt)
    def proj(points):
        d=(np.array(points)-C)@np.stack((rt,up,fw)).T
        return (d[:,:2]/d[:,2,None])*[w/2/math.tan(math.radians(33)),-w/2/math.tan(math.radians(33))]+[w/2,h/2]
    def marker(im,i,center,edge,wall):
        s=360;m=46;d=cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50)
        tile=np.pad(cv2.aruco.generateImageMarker(d,i,s),m,constant_values=251)
        x=np.array([1,0,0])*edge/2;v=np.array([0,1,0] if wall else [0,0,1])*edge/2
        P=np.array(center)+np.array([-x+v,x+v,x-v,-x-v]);pix=proj(P)
        assert ((pix>[5,5])&(pix<[w-5,h-5])).all()
        src=np.float32([[m-.5,m-.5],[m+s-.5,m-.5],[m+s-.5,m+s-.5],[m-.5,m+s-.5]])
        T=cv2.getPerspectiveTransform(src,np.float32(2*(pix+.5)-.5))
        v=cv2.warpPerspective(tile,T,(2*w,2*h),flags=cv2.INTER_LINEAR,borderValue=178)
        mask=cv2.warpPerspective(np.full_like(tile,255),T,(2*w,2*h),flags=cv2.INTER_NEAREST,borderValue=0)>0
        im[mask]=v[mask]
    loc=[[.72,0,.4],[-.82,.78,.72]]
    im=np.full((h*2,w*2),178,np.uint8);marker(im,0,[0,0,0],.18,False);marker(im,2,loc[0],.34,False)
    def encode(im):
        v=cv2.resize(im,(w,h),interpolation=cv2.INTER_AREA);v=cv2.GaussianBlur(v,(3,3),.5)
        return [base64.b64encode(cv2.imencode('.jpg',v,[cv2.IMWRITE_JPEG_QUALITY,q])[1]).decode() for q in (84,86,88)]
    partial=encode(im);marker(im,3,loc[1],.28,True)
    profile={'cameraKey':'cam-A','roomCode':'4829','anchorId':'marker:0','profileId':'sim-r1','cameraSource':'synthetic pinhole ground truth','sizeSource':'synthetic black edge','surveySource':'independent renderer geometry','width':w,'height':h,'cameraModel':'rectified-centered-pinhole','horizontalFov':66,'sizeMm':180,'dictionary':'4x4','checkMarkers':[{'id':i,'centerWorldM':p} for i,p in zip([2,3],loc)]}
    return encode(im),partial,profile
@unittest.skipIf(cv2 is None,"OpenCV+NumPy required")
class TestGeometry(unittest.TestCase):
    @classmethod
    def setUpClass(cls):cls.frames,cls.partial,cls.p=fixture()
    def run_case(self,name,p,expected,frames=None):
        r=calibrate(0,'4x4',180,66,frames or self.frames,profile=p)
        print(name,'deployable',r['deployable'],'verification',r['verification'],'origin_rms_px',round(r['rmsPx'],3))
        self.assertEqual(expected,r['deployable']);return r
    def test_correct_and_wrong(self):
        a=self.run_case('correct',self.p,True)
        self.assertEqual(sorted(a['verification']['anchorIds']),[2,3])
        for name,changed in [('wrong-fov',{'horizontalFov':58}),('wrong-size',{'sizeMm':165})]:
            r=self.run_case(name,{**self.p,**changed},False)
            self.assertLess(r['rmsPx'],1)
            self.assertGreater(r['verification']['maxPx'],r['verification']['limitPx'])
    def test_rectified_intrinsics(self):
        f=960/math.tan(math.radians(33));p=dict(self.p);p.pop('horizontalFov')
        self.run_case('real-K-format',{**p,'intrinsics':[f,f,960,540]},True)
        with self.assertRaises(ScanError):settings({**p,'intrinsics':[f,f,923,540]},0,'4x4')
    def test_previews_and_ineligible_geometry(self):
        self.run_case('legacy-single',None,False)
        self.run_case('one-holdout-not-seen',self.p,False,self.partial)
        self.run_case('wrong-capture-mode',{**self.p,'width':1280},False)
        with self.assertRaises(ScanError): settings({**self.p,'sizeSource':''},0,'4x4')
        with self.assertRaises(ScanError): settings({**self.p,'checkMarkers':[{'id':0,'centerWorldM':[0,0,0]}]*2},0,'4x4')

@unittest.skipIf(cv2 is None,"OpenCV+NumPy required")
class TestHTTP(unittest.TestCase):
    def setUp(self):
        from test_server import TestArenaServerV2
        self.fx=TestArenaServerV2('test_wire_struct_exact_offsets');self.fx.setUp()
        self.addCleanup(self.fx.tearDown)
        self.temp=tempfile.TemporaryDirectory();self.addCleanup(self.temp.cleanup)
        self.server=self.fx.server;self.server.aruco_profiles_path=Path(self.temp.name)/'profile.json'
        self.server.sideline_calib_path=Path(self.temp.name)/'save.json';self.server.get_room('4829').anchor_id='marker:0'
    def post(self,route,body):
        st,_,b=self.fx.http_req('POST','/api/sideline/'+route,body);return st,json.loads(b)
    def test_server_verified_application(self):
        frames,partial,p=fixture();context={'roomCode':'4829','cameraKey':'cam-A','anchorId':'marker:0'}
        req={**context,'dictionary':'4x4','frames':frames,'sizeMm':180,'horizontalFov':66}
        st,r=self.post('aruco',req);self.assertEqual(st,200);self.assertFalse(r['deployable'])
        self.assertEqual(self.post('calibration',{**r,**context,'fieldDraft':'fake','deployable':True,'verification':{'status':'verified'}})[0],400)
        self.assertFalse(self.server.sideline_calib_path.exists())
        self.server.aruco_profiles_path.write_text(json.dumps({'version':1,'profiles':[p]}))
        for change in ({'sizeMm':165},{'horizontalFov':58}):
            self.server.aruco_profiles_path.write_text(json.dumps({'version':1,'profiles':[{**p,**change}]}))
            st,failed=self.post('aruco',req)
            self.assertEqual(st,200);self.assertFalse(failed['deployable'])
            self.assertEqual(self.post('calibration',{**failed,**context,'deployable':True})[0],400)
            self.assertFalse(self.server.sideline_calib_path.exists())
        self.server.aruco_profiles_path.write_text(json.dumps({'version':1,'profiles':[p]}))
        st,r=self.post('aruco',{**req,'horizontalFov':None,'sizeMm':None});self.assertEqual(st,200);self.assertTrue(r['deployable'])
        st,_=self.post('calibration',{**r,**context,'cameraKey':'wrong'});self.assertEqual(st,400)
        matrix=r['matrix'];r['matrix']=[[99.]*4]*3
        st,s=self.post('calibration',{**r,**context});self.assertEqual(st,200);self.assertEqual(s['calibration']['matrix'],matrix)
        self.assertEqual(self.post('calibration',{**r,**context})[0],400)
        self.assertTrue(self.server._load_sideline_calibration()['deployable'])
        self.server.sideline_calib_path.write_text(json.dumps({'method':'aruco-origin','matrix':matrix}))
        self.assertIsNone(self.server._load_sideline_calibration())
if __name__=='__main__':unittest.main()
