"""Run on loopback with a disposable room. No physical camera or game client needed."""
from playwright.sync_api import sync_playwright
from pathlib import Path
import cv2, os, numpy as np, json, subprocess, tempfile, time
from test_server import TestArenaServerV2
out=Path(os.environ['OUT']);log=Path(os.environ['LOG'])
fx=TestArenaServerV2("test_wire_struct_exact_offsets")
fx.setUp()
try:
    with sync_playwright() as p:
        browser=p.chromium.launch(executable_path='/usr/bin/google-chrome',args=['--no-sandbox','--enable-unsafe-swiftshader'])
        page=browser.new_page(viewport=dict(width=1440,height=900))
        page.set_default_timeout(5500)
        errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        base='http://127.0.0.1:'+str(fx.http_port)
        page.goto(base+'/court-print')
        pdf=out/'Court-ABCD-A4.pdf'
        page.pdf(path=str(pdf),prefer_css_page_size=True,print_background=True)
        subprocess.run(['pdftoppm','-scale-to','1485','-png',str(pdf),str(log/'sheet')],check=True)
        d=cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50))
        for i in range(1,5):
            im=cv2.imread(str(log/f'sheet-{i}.png'),0)
            pts,ids,_=d.detectMarkers(im)
            print('Print',i,ids,pts[0][0],flush=True)
            assert ids.flatten().tolist()==[i]
            x,y=pts[0][0].mean(0)
            assert abs(x-525)<4 and abs(y-595)<4 and abs(np.linalg.norm(pts[0][0][1]-pts[0][0][0])-800)<5
            assert im[1192:1199,522:529].min()<40
        page.goto(base)
        page.on('dialog',lambda dialog:dialog.accept())
        try:
            page.click('#tab-devices')
            page.locator('details:has(#touchW) > summary').click()
            page.fill('#touchW' ,'3.099');page.fill('#touchL','3.294');page.click('#touchSet')
            page.wait_for_function('document.querySelector("#cameraPair").disabled===false')
            page.click('#cameraPair')
            page.wait_for_function('document.querySelector("#cameraInfo").textContent.includes("配对码 ")')
            page.locator('#calibrationCard').screenshot(path=str(log/'panel.png'))
            import re
            pin=re.findall(r'配对码 (\d+)',page.inner_text('#cameraInfo'))[0]
            room=fx.server.get_room('4829')
            assert room.touch_court and room.court_size==(3.099,3.294)
            im=cv2.imread(str(log/'sheet-1.png'))
            jpg=cv2.imencode('.jpg',im)[1].tobytes()
            st,_,_=fx.http_req_raw('POST','/api/mobile?code=4829',jpg,{'X-Camera-Pin':pin,'X-Court':room.anchor_id,'Content-Type':'image/jpeg'})
            assert st==200
            page.click("#btnModeMobile")
            page.click("#takeShot")
            page.wait_for_function('document.getElementById("programLabel").textContent==="手机跟拍"')
            page.wait_for_function("""()=>{let c=document.querySelector("#btnModeMobile canvas");return c.getContext("2d").getImageData(90,5,1,1).data[0]>210}""",timeout=2200)
            view=browser.new_page()
            view.goto(base+page.locator('#cameraView').get_attribute('href'))
            # Refresh the simulated live frame after Chrome creates the independent window.
            st,_,_=fx.http_req_raw('POST','/api/mobile?code=4829',jpg,{'X-Camera-Pin':pin,'X-Court':room.anchor_id,'Content-Type':'image/jpeg'})
            assert st==200
            view.wait_for_selector('img:visible',timeout=2500)
            page.click('#cameraStop')
            view.wait_for_selector('img',state='hidden',timeout=4500)
            assert not room.camera_pin
            assert not errors,errors
            print('Viewer and revoke OK')
        finally:
            print('errors',errors)
            page.screenshot(path=str(log/'dashboard.png'))
            browser.close()
finally:fx.tearDown()
