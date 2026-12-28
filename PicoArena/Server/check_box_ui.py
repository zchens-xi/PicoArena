"""Check final printed fiducial and operate the box setup through the director page."""
from pathlib import Path
from playwright.sync_api import sync_playwright
import os,cv2,numpy as np,subprocess,json,re
from test_server import TestArenaServerV2
log=Path(os.environ["LOG"])
pdf=Path(os.environ["OUT"])/"Box-17-A4.pdf"
fx=TestArenaServerV2("test_wire_struct_exact_offsets")
fx.setUp()
try:
    with sync_playwright() as engine:
        browser=engine.chromium.launch(executable_path="/usr/bin/google-chrome",args=["--no-sandbox","--enable-unsafe-swiftshader"])
        page=browser.new_page(viewport=dict(width=1440,height=920))
        page.set_default_timeout(7500)
        errors=[]
        page.on("pageerror",lambda e:errors.append(str(e)))
        page.on("dialog",lambda d:d.accept())
        base="http://127.0.0.1:"+str(fx.http_port)
        page.goto(base+"/box-print")
        page.pdf(path=str(pdf),prefer_css_page_size=True,print_background=True)
        subprocess.run(["pdftoppm","-singlefile","-scale-to","1485","-png",str(pdf),str(log/"box")],check=True)
        image=cv2.imread(str(log/"box.png"),0)
        d=cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50))
        pts,ids,_=d.detectMarkers(image)
        print("ID",ids,"corners",pts,flush=True)
        assert ids.flatten().tolist()==[17]
        assert np.max(np.abs(pts[0][0]-np.float32([[325,350],[725,350],[725,750],[325,750]])))<3
        try:
            page.goto(base)
            page.click("#tab-devices")
            page.fill("#boxW","3.5")
            page.fill("#boxL","4.5")
            assert page.locator("#boxFace").input_value()=="plain"
            assert not page.locator("#boxPrint").is_visible()
            page.fill("#boxWidth","38")
            page.fill("#boxDepth","24")
            page.fill("#boxH","11")
            page.fill("#boxF","-12")
            page.click("#boxSet")
            page.wait_for_function('document.querySelector("#boxSummary").textContent.includes("v1")')
            page.click("#cameraPair")
            page.wait_for_function('document.querySelector("#cameraInfo").textContent.includes("配对码 ")')
            pin=re.search(r'配对码 (\d+)',page.inner_text('#cameraInfo'))[1]
            room=fx.server.get_room('4829')
            assert room.box["measureFloor"] and room.box["width"]==.38 and room.box["depth"]==.24
            assert room.box["forward"]==-.12 and room.box["height"]==.11
            st,_,resp=fx.http_req_raw("POST","/api/rooms/4829/box-layout",
                json.dumps(dict(anchorId=room.anchor_id,rev=1,width=3.6,length=4.3,x=.12,z=-.14)).encode(),
                {"X-Camera-Pin":pin,"Content-Type":"application/json"})
            assert st==200,resp
            page.wait_for_function('document.querySelector("#boxSummary").textContent.includes("v2")')
            assert "3.60 × 4.30" in page.inner_text("#boxSummary")
            assert "0.12" in page.inner_text("#boxSummary") and "-0.14" in page.inner_text("#boxSummary")
            assert page.inner_text("#cameraInfo").find(pin)>=0
            page.locator("#calibrationCard").screenshot(path=str(log/"panel-box.png"))
            page.click("#cameraStop")
            page.wait_for_function('document.querySelector("#cameraInfo").textContent.includes("撤销")')
            page.select_option("#boxFace","back")
            assert page.locator("#boxPrint").is_visible()
            assert not page.locator("#boxWidth").is_visible()
            print("Plain box, floor, setup, pairing, update, revocation, fallback OK",errors)
            assert not errors
        finally:
            page.screenshot(path=str(log/"dashboard-box.png"))
            browser.close()
finally:fx.tearDown()
