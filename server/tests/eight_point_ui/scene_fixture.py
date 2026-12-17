"""Synthetic fixed pinhole camera, metres, +Y up and +Z forward. No hardware access."""
import math
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont
import cv2

W,H=1280,720
POS=(1.0,2.4,-6.5)
ANGLES=(12.,-6.,2.)
HFOV,HEIGHT=67.,1.5
# Must match the dashboard's room court layout: width 4 m, length 5.5 m, centred on z=1.55.
FLOOR=[(-2,-1.2),(2,-1.2),(2,4.3),(-2,4.3)]
def project(x,y,z):
    p,a,r=np.radians(ANGLES); cp,sp=np.cos(p),np.sin(p); ca,sa=np.cos(a),np.sin(a); cr,sr=np.cos(r),np.sin(r)
    # Construct Earth→camera axes explicitly; no dashboard/solver functions involved.
    yaw=np.array([[ca,0,sa],[0,1,0],[-sa,0,ca]])
    pitch=np.array([[1,0,0],[0,cp,-sp],[0,sp,cp]])
    roll=np.array([[cr,-sr,0],[sr,cr,0],[0,0,1]])
    u,v,d=(yaw@pitch@roll).T@(np.array([x,y,z])-POS)
    f=.5/math.tan(math.radians(HFOV)*.5)
    return [float(.5+f*u/d),float(.5-f*(W/H)*v/d)]
def pts(y):return [project(x,y,z) for x,z in FLOOR]
def make_frame(path):
    im=Image.new('RGB',(W,H),'#24303a'); d=ImageDraw.Draw(im)
    def ij(x,y,z):
        u,v=project(x,y,z);return (round(u*W),round(v*H))
    def ln(a,b,color,width):d.line((*a,*b),fill=color,width=width)
    # Back wall, pitched court floor, one-metre grid and artificial survey rods.
    d.polygon([ij(-18,0,-2),ij(18,0,-2),ij(18,0,12),ij(-18,0,12)],fill='#4a575d')
    for z in range(-3,13):ln(ij(-10,0,z),ij(10,0,z),'#5d6d73',1)
    for x in range(-10,11):ln(ij(x,0,-3),ij(x,0,12),'#5d6d73',1)
    for i,(x,z) in enumerate(FLOOR):
        a=ij(x,0,z);b=ij(x,HEIGHT,z)
        ln(a,ij(FLOOR[(i+1)%4][0],0,FLOOR[(i+1)%4][1]),'#d5dcce',4)
        ln(a,b,'#192b35',9);ln(a,b,'#c5cdce',4)
        for (cx,cy),color in [(a,'#ffb752'),(b,'#fff9e8')]:
            d.ellipse((cx-9,cy-9,cx+9,cy+9),fill='#19232a',outline=color,width=3)
            ln((cx-6,cy),(cx+6,cy),color,2);ln((cx,cy-6),(cx,cy+6),color,2)
        d.text((b[0]+13,b[1]-17),'ABCD'[i],fill='#ffffff',font=ImageFont.load_default(size=21))
    d.rounded_rectangle((20,18,280,53),radius=6,fill='#23323a');d.text((32,25),'SYNTHETIC COURT  /  PINHOLE',font=ImageFont.load_default(size=15),fill='white')
    out=Path(path);im.save(out/'scene.png')
    raw=cv2.cvtColor(np.array(im),cv2.COLOR_RGB2YUV_I420).tobytes()
    with (out/'scene.y4m').open('wb') as f:
        f.write(f'YUV4MPEG2 W{W} H{H} F10:1 Ip A1:1 C420jpeg\n'.encode())
        for _ in range(2):f.write(b'FRAME\n'+raw)
    return out/'scene.y4m'
