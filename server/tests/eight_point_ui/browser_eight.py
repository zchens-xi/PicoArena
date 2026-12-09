"""Run the real dashboard in headless Chrome with a synthetic camera. No live camera, LAN or existing service."""
from pathlib import Path
from tempfile import TemporaryDirectory
import argparse,math,sys,json,os
import numpy as np
from playwright.sync_api import sync_playwright
from scene_fixture import make_frame,pts,project,W,H,FLOOR,POS,ANGLES,HFOV,HEIGHT
def check(ok,label,**facts):
 print(json.dumps({'check':label,'passed':bool(ok),**facts},ensure_ascii=False),flush=True);assert ok,label
def main():
 ap=argparse.ArgumentParser();ap.add_argument('--server',type=Path,required=True);ap.add_argument('--out',type=Path,required=True);args=ap.parse_args()
 args.out.mkdir(parents=True,exist_ok=True);src=args.server.resolve();sys.path.insert(0,str(src))
 from arena_server import ArenaServer
 from test_server import get_free_udp_port
 with TemporaryDirectory(prefix='eight_browser_') as tmp:
  work=Path(tmp);vid=make_frame(work)
  srv=ArenaServer(host='127.0.0.1',http_port=0,udp_port=0,discovery_port=get_free_udp_port(),default_room='4829',quiet=True,enable_mediamtx=False)
  srv.sideline_calib_path=work/'sideline_calibration.json';srv.broadcast_addrs=['127.0.0.1'];srv.start()
  try:
   with sync_playwright() as pw:
    browser=pw.chromium.launch(executable_path=os.environ.get('CHROME','/usr/bin/google-chrome'),headless=True,args=['--use-fake-device-for-media-stream','--use-fake-ui-for-media-stream','--use-file-for-fake-video-capture='+str(vid),'--autoplay-policy=no-user-gesture-required','--disable-background-networking','--no-proxy-server'])
    c=browser.new_context(viewport={'width':1400,'height':1080},permissions=['camera'],locale='zh-CN')
    # Observe visible canvas labels only; no reads or writes to app state.
    c.add_init_script("""window.painted={};window.worldPainted={}; const native=CanvasRenderingContext2D.prototype.fillText;
    CanvasRenderingContext2D.prototype.fillText=function(s,x,y,...a){
      if(this.canvas.id==="sidelineEightWorldMap" && this.fillStyle.toLowerCase()==='#39f5d3' && /^[1-4]$/.test(s)){
        window.worldPainted[s]=[x/this.canvas.width,y/this.canvas.height];
      }
      if(this.canvas.id==="sidelineSetupCanvas" && ['#39f5d3','#ffdb83','#ae9665'].includes(this.fillStyle.toLowerCase()) && /^[1-4]↑?$/.test(s)){
        const p=new DOMPoint(x,y).matrixTransform(this.getTransform());
        window.painted[s]=[p.x/this.canvas.width,p.y/this.canvas.height];
      } return native.call(this,s,x,y,...a);
    };""")
    page=c.new_page();errors=[];page.on('pageerror',lambda e:errors.append(str(e)));p=page.locator
    def open_cam():
     page.goto(f'http://127.0.0.1:{srv.http_port}/',wait_until='domcontentloaded')
     p('#btnModeSideline').click();p('#configureSideline').click();p('#sidelineStart').click()
     page.wait_for_function("document.getElementById('sidelineCalibrate').disabled===false")
    open_cam()
    video=p('#sidelineVideo').evaluate('e=>[e.videoWidth,e.videoHeight]')
    check(video==[W,H],'synthetic-video-through-real-getUserMedia',size=video)
    check(not p('#sidelineArucoSolve').is_visible() and p('#sidelineCalibrate').is_visible(),'default-eight-not-aruco')
    p('#sidelineCalibrate').click();p('#sidelineEightFov').fill(str(HFOV));p('#sidelineEightFov').press('Tab')
    cn=p('#sidelineSetupCanvas')
    cn.scroll_into_view_if_needed()
    def handles():
     page.evaluate('()=>new Promise(res=>requestAnimationFrame(()=>requestAnimationFrame(res)))')
     return page.evaluate('window.painted')
    def coords(uv):
     box=cn.bounding_box();ratio=min(box['width']/W,box['height']/H);width=W*ratio;height=H*ratio
     return box['x']+(box['width']-width)/2+uv[0]*width,box['y']+(box['height']-height)/2+uv[1]*height
    def drag(i,uv):
     cn.scroll_into_view_if_needed();q=handles();assert i in q,(i,q)
     page.mouse.move(*coords(q[i]));page.mouse.down();page.mouse.move(*coords(uv),steps=3);page.mouse.up()
     return handles()
    p('#sidelineEightWorld summary').click()
    mp=p('#sidelineEightWorldMap');mp.scroll_into_view_if_needed()
    page.wait_for_function("Object.hasOwn(window.worldPainted,'4')")
    loc=page.evaluate("window.worldPainted['2']");bb=mp.bounding_box()
    pos=(bb["x"]+loc[0]*bb["width"],bb["y"]+loc[1]*bb["height"])
    def metric():
     return [[float(p('#sidelineEightWorld'+axis+str(i)).input_value()) for axis in ('X','Z')] for i in range(1,5)]
    before=metric();page.mouse.move(*pos);page.mouse.down();page.mouse.move(pos[0]+10,pos[1]-7,steps=3);page.mouse.up()
    after=metric();check(all(before[j]==after[j] for j in (0,2,3)) and after[1][0]>before[1][0] and after[1][1]>before[1][1],'top-down-floor-drag-moves-only-selected-world-XZ')
    p('#sidelineEightFov').fill('68');p('#sidelineEightFov').press('Tab');check(after==metric(),'irregular-floor-persists-across-lens-edit')
    p('#sidelineEightWorldRect').click();check(metric()==[list(x) for x in FLOOR],'restore-rectangular-world-reference')
    p('#sidelineEightFov').fill(str(HFOV));p('#sidelineEightFov').press('Tab')
    if p('#sidelineEightWorld').evaluate('e=>e.open'):p('#sidelineEightWorld summary').click()
    cn.scroll_into_view_if_needed()
    old=handles();check(all(str(i) in old for i in range(1,5)),'four-draggable-floor-handles')
    for i,uv in enumerate(pts(0),1):
     s=drag(str(i),uv)
     check(all(np.max(np.abs(np.array(s[str(j)])-old[str(j)]))<0.0001 for j in range(1,5) if j!=i)
           and np.max(np.abs(np.array(s[str(i)])-uv))<.004,'one-bottom-moves-only',index=i)
     old=s
    page.wait_for_function("Object.hasOwn(window.painted,'4↑')");q=handles()
    p('#sidelineEightMeasured').check()
    cn.scroll_into_view_if_needed();handles();cn.screenshot(path=str(args.out/'height-150.png'))
    q=drag('1↑',project(FLOOR[0][0],1.75,FLOOR[0][1]))
    cn.screenshot(path=str(args.out/'height-175.png'));height=float(p('#sidelineEightHeight').input_value());deltas=[np.linalg.norm(np.array(q[str(j)+'↑'])-old[str(j)+'↑']) for j in range(1,5)]
    check(abs(height-1.75)<.035 and min(deltas)>.012 and not p('#sidelineEightMeasured').is_checked(),'one-upper-drag-changes-only-shared-height',height=height,each_moved=[round(x,4) for x in deltas])
    for j,(x,z) in enumerate(FLOOR,1):
     check(np.max(np.abs(np.array(q[str(j)+'↑'])-project(x,height,z)))<.008 and np.max(np.abs(np.array(q[str(j)])-old[str(j)]))<.0001,'upper-appears-on-original-world-vertical',index=j)
    p('#sidelineEightHeight').fill(str(HEIGHT));p('#sidelineEightHeight').press('Tab');p('#sidelineEightMeasured').check()
    cn.scroll_into_view_if_needed();handles();p('#sidelineDialog').screenshot(path=str(args.out/'eight-point-setup.png'),mask=[p('#sidelineDevice')],mask_color='#252c35')
    p('#sidelineEightMeasure').click();cn.scroll_into_view_if_needed()
    raw=pts(HEIGHT)
    check(p('#sidelineEightSave').is_disabled(),'zero-actual-upper-checks-cannot-save')
    for uv in raw[:3]:page.mouse.click(*coords(uv))
    check(p('#sidelineEightSave').is_disabled(),'three-actual-upper-checks-cannot-save')
    bad=[raw[3][0]+.14,raw[3][1]-.065];page.mouse.click(*coords(bad))
    with page.expect_response(lambda r:r.url.endswith('/api/sideline/calibration') and r.request.method=='POST') as rec:p('#sidelineEightSave').click()
    check(rec.value.status==400 and not srv.sideline_calib_path.exists() and srv.get_sideline_calibration() is None,'bad-fourth-observation-rejected-without-overwrite',status=rec.value.status)
    p('#sidelineEightUndo').click();cn.scroll_into_view_if_needed();page.mouse.click(*coords(raw[3]));handles();cn.screenshot(path=str(args.out/'upper-observations.png'))
    with page.expect_response(lambda r:r.url.endswith('/api/sideline/calibration') and r.request.method=='POST') as rec:p('#sidelineEightSave').click()
    r=rec.value;check(r.status==200,'save-through-user-entry',status=r.status,response=r.json().get('error'))
    cal=r.json()['calibration'];pose=cal['unity'];p0=np.array([pose[k] for k in ('posX','posY','posZ')]);e=np.array([pose[k] for k in ('pitch','yaw','roll')]);
    loc=float(np.linalg.norm(p0-POS));ang=float(np.max(np.abs(e-ANGLES)))
    # Withheld points are not part of eight observations, so this independently tests a 3D overlay.
    held=[(-1,.3,.8),(0,1.1,1.2),(1.4,.8,2.8),(.2,1.95,.4)];M=np.array(cal['matrix']);ext=[]
    for x,y,z in held:
     xyz=M@np.array([x/3,(y-.75)/3,(z-1.25)/3,1]);uv=xyz[:2]/xyz[2]+.5;ext.append(float(np.linalg.norm((uv-project(x,y,z))*[W,H])))
    check(loc<.06 and ang<.65 and max(ext)<4 and cal['rmsPx']<4,'known-camera-pose-and-withheld-3D-overlay',position_error_cm=round(100*loc,4),worst_euler_error_deg=round(ang,4),rms_px=round(cal['rmsPx'],4),holdout_max_px=round(max(ext),4))
    (work/'dashboard.html').symlink_to(src/'dashboard.html')
    fresh=ArenaServer(host='127.0.0.1',http_port=0,udp_port=0,discovery_port=get_free_udp_port(),default_room='4829',quiet=True,enable_mediamtx=False,dashboard_path=work/'dashboard.html')
    check(fresh.get_sideline_calibration()['matrix']==cal['matrix'],'new-server-instance-reloads-physical-pose-from-disk')
    before=cal['updatedAt'];page.evaluate('localStorage.clear()');open_cam()
    page.wait_for_function("document.getElementById('sidelineLive').disabled===false")
    check(srv.get_sideline_calibration()['updatedAt']==before,'page-reload-uses-saved-server-pose-without-new-write')
    check(not errors,'no-uncaught-browser-errors',errors=errors)
    browser.close()
  finally:srv.stop()
if __name__=='__main__':main()
