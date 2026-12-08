"""Verification for a surveyed, rectified single-origin camera. No calibration fitting here."""
import json
import math
from pathlib import Path

from room_scan import ScanError

def load_field_profile(path, room, anchor, camera):
    if not camera or not Path(path).is_file():
        return None
    try:
        data = json.loads(Path(path).read_text(encoding="utf-8"))
        if data["version"] != 1 or not isinstance(data["profiles"], list):
            raise ValueError()
        matches = [p for p in data["profiles"] if (p["roomCode"],p["anchorId"],p["cameraKey"]) == (room,anchor,camera)]
        if len(matches) > 1:
            raise ValueError()
        return matches[0] if matches else None
    except (OSError, ValueError, KeyError, TypeError) as exc:
        raise ScanError("机位档案无效；请核对档案和相机输出模式。") from exc

def settings(p, origin, dictionary):
    try:
        if not isinstance(p,dict) or p.get("cameraModel") != "rectified-centered-pinhole" or dictionary != p["dictionary"]: raise ValueError()
        if not all(isinstance(p[k],str) and p[k].strip() for k in ("cameraSource","sizeSource","surveySource","profileId")): raise ValueError()
        w,h=p["width"],p["height"]
        if not all(type(v) is int and 64<=v<=4096 for v in (w,h)): raise ValueError()
        if "intrinsics" in p:
            fx,fy,cx,cy=map(float,p["intrinsics"])
            if not all(map(math.isfinite,(fx,fy,cx,cy))) or fx<=0 or abs(fx-fy)>1e-6 or abs(cx-w/2)>1e-6 or abs(cy-h/2)>1e-6: raise ValueError()
            fov=math.degrees(2*math.atan(w/(2*fx)))
        else: fov=float(p["horizontalFov"])
        size=float(p["sizeMm"])
        if not 20<=fov<=130 or not 50<=size<=2000: raise ValueError()
        markers=p["checkMarkers"];ids=set()
        if not isinstance(markers,list) or not 2<=len(markers)<=49: raise ValueError()
        for m in markers:
            i=m["id"];xyz=m["centerWorldM"]
            if type(i) is not int or not 0<=i<50 or i==origin or i in ids:raise ValueError()
            if not isinstance(xyz,list) or len(xyz)!=3 or not all(type(n) in (int,float) and math.isfinite(n) for n in xyz):raise ValueError()
            ids.add(i)
        return size,fov
    except (TypeError,KeyError,ValueError,OverflowError) as exc:
        raise ScanError("缺少可追溯参数、实测码宽或独立场地测点；不支持未校正、偏心或非方像素镜头档案。") from exc

def check_field(result, profile, observations, np):
    def reject(reason):
        return {"version":1,"status":"unverified","reason":reason}
    if profile is None:return reject("仅原点码自检；缺少本机位的测量档案和独立场地码。")
    w,h=result["width"],result["height"]
    if (w,h)!=(profile["width"],profile["height"]):return reject("画幅与机位档案不符。")
    M=np.asarray(result["matrix"])
    verified=[]
    for m in profile["checkMarkers"]:
        per_frame=[]
        idx=m["id"];world=np.array(m["centerWorldM"])
        for corners,ids in observations:
            ix=np.flatnonzero(ids.ravel()==idx) if ids is not None else []
            if len(ix)!=1:break
            pts=corners[ix[0]].reshape(4,2)
            if np.min(np.linalg.norm(pts-np.roll(pts,1,axis=0),axis=1))<24:break
            hom=np.column_stack((pts,np.ones(4)));q=np.cross(np.cross(hom[0],hom[2]),np.cross(hom[1],hom[3]))
            if abs(q[2])<1e-9:break
            per_frame.append(q[:2]/q[2])
        if len(per_frame)!=len(observations):continue
        depths=M@np.r_[(world-[0,.75,1.25])/3.,1.]
        if depths[2]<=0:return reject("独立场地码深度无效。")
        predicted=(depths[:2]/depths[2]+.5)*[w,h]
        errors=np.linalg.norm(np.array(per_frame)-predicted,axis=1)
        if not np.isfinite(errors).all():return reject("独立场地码误差无效。")
        verified.append((idx,world,np.mean(per_frame,axis=0),float(errors.max())))
    limit=6*h/1080
    if not any(a[1][1]<=.08 and b[1][1]>=.30 and b[1][1]-a[1][1]>=.25
               and np.linalg.norm((a[1]-b[1])[[0,2]])>=.35
               and np.linalg.norm(a[2]-b[2])>=w*.05 for a in verified for b in verified):
        return reject("需看清相互分开的地面码与离地码；原点码不能作为独立验收。")
    worst=max(a[3] for a in verified)
    detail={"version":1,"profileId":profile["profileId"],"anchorIds":[a[0] for a in verified],"maxPx":round(worst,3),"limitPx":round(limit,3)}
    if worst>limit:return {**detail,"status":"unverified","reason":"独立场地码偏差超过容差。"}
    return {**detail,"status":"verified","reason":"独立地面与离地码三帧复核通过。"}
