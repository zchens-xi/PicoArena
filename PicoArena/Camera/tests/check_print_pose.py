"""Synthetic tilted cameras observing the printed PDF. Coordinates in metres."""
import math, os
from pathlib import Path
import cv2 as cv
import numpy as np
det=cv.aruco.ArucoDetector(cv.aruco.getPredefinedDictionary(cv.aruco.DICT_4X4_50))
corners=np.array([[-.08,.08,0],[.08,.08,0],[.08,-.08,0],[-.08,-.08,0]],float)
K=np.array([[840.,0,640],[0,840.,360],[0,0,1.]])
errors=[]
for i in range(1,5):
    sheet=cv.imread(str(Path(os.environ['LOG'])/f'sheet-{i}.png'),0)
    for tilt in (10,25,45):
        for dist in (.65,1.1,1.45):
            r=np.array([math.pi-math.radians(tilt),0,0],float)
            t=np.array([.025,-.016,dist])
            px=cv.projectPoints(corners,r,t,K,None)[0].reshape(4,2)
            M=cv.getPerspectiveTransform(np.float32([[125,195],[925,195],[925,995],[125,995]]),np.float32(px))
            im=cv.warpPerspective(sheet,M,(1280,720),borderValue=144)
            found,ids,_=det.detectMarkers(im)
            assert ids is not None and ids.flatten().tolist()==[i]
            pts=found[0].reshape(4,2)
            cv.cornerSubPix(im,pts,(5,5),(-1,-1),(cv.TERM_CRITERIA_COUNT|cv.TERM_CRITERIA_EPS,30,.01))
            ok,rv,tv=cv.solvePnP(corners,pts,K,None,flags=cv.SOLVEPNP_IPPE_SQUARE)
            assert ok and cv.Rodrigues(rv)[0][:,2]@cv.Rodrigues(r)[0][:,2]>.9
            errors.append(np.linalg.norm(tv.ravel()-t))
print('Synthetic tilted PDF poses',len(errors),'max center error (mm)',round(max(errors)*1000,2))
assert max(errors)<.04
