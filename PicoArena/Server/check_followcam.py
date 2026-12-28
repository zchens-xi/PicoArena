"""Exercise a fresh packaged rehearsal with generated frames and real Chrome."""
import os, sys, time, http.client, json
from pathlib import Path
import cv2, numpy as np
from playwright.sync_api import sync_playwright
sys.path.insert(0,str(Path(os.environ['OUT'])/'Server'))
import followcam as f
trial=f.Rehearsal()
try:
    url=trial.start()
    assert str(Path(os.environ['OUT'])/'Server')==str(f.HERE)
    with sync_playwright() as tool:
        browser=tool.chromium.launch(executable_path='/usr/bin/google-chrome',args=['--no-sandbox'])
        page=browser.new_page(viewport={'width':1050,'height':640})
        page.set_default_timeout(6500)
        errors=[]
        page.on('pageerror',lambda e:errors.append(str(e)))
        page.goto(url)
        page.wait_for_selector("main:visible")
        assert "白盒" in page.inner_text("main")
        state=f.api(trial.port)
        assert state["state"]=="WAITING" and state["canStart"]
        frame=np.zeros((360,640,3),np.uint8)
        scores=[0,0]
        for i in range(100):
            frame[:]=(24,19,8)
            cv2.putText(frame,'AI rehearsal - synthetic frame',(30,60),cv2.FONT_HERSHEY_SIMPLEX,.9,(240,232,189),2)
            cv2.circle(frame, (60+i*5,180),20,(255,208,88),-1)
            image=cv2.imencode(".jpg",frame)[1].tobytes()
            conn=http.client.HTTPConnection('127.0.0.1',trial.port,timeout=3)
            conn.request('POST','/api/mobile?code='+f.ROOM,image,{'X-Camera-Pin':trial.pin,'X-Court':trial.anchor,'X-Layout':'1','Content-Type':'image/jpeg'})
            response=conn.getresponse()
            assert response.status==200 and json.loads(response.read())['ok']
            conn.close()
            trial.tick()
            s=f.api(trial.port)
            scores[0]+=int(bool(s['orbs']))
            scores[1]+=int(any(p['shieldActive'] for p in s['players']))
            page.wait_for_timeout(45)
        page.wait_for_selector('img:visible')
        assert page.locator('img').evaluate('(im)=>im.naturalWidth')==640
        assert s['state']=='PLAYING' and scores[0]>0 and trial.rounds==1
        print('Packaged viewer 100 JPEGs, AI active, snapshots with orbs/shields:',scores)
        page.wait_for_selector('main:visible')
        trial.tick()
        assert f.api(trial.port)['state']=='WAITING'
        assert not errors,errors
        print('Stale stream hidden and AI stopped')
        browser.close()
finally:
    trial.stop()
