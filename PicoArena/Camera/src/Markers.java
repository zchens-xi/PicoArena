package org.picoarena.camera;

import com.google.ar.core.Pose;
import com.google.ar.core.Anchor;
import com.google.ar.core.Session;
import com.google.ar.core.TrackingState;
import java.util.ArrayList;
import org.opencv.core.*;
import org.opencv.calib3d.Calib3d;
import org.opencv.objdetect.*;

final class Markers {
    private final ArucoDetector detector;
    private final Mat ids=new Mat(), k=Mat.eye(3,3,CvType.CV_64F), rot=new Mat(), trans=new Mat(), axes=new Mat();
    private final MatOfDouble distortion=new MatOfDouble();
    private final MatOfPoint2f projected=new MatOfPoint2f();
    private final MatOfPoint3f square=new MatOfPoint3f(new Point3(-.08,.08,0),new Point3(.08,.08,0),
        new Point3(.08,-.08,0),new Point3(-.08,-.08,0));
    private final float[][] previous=new float[4][];
    private final int[] samples=new int[4];
    private final long[] seen=new long[4];
    private Anchor anchor;
    private Pose lockedAt;
    private float[] basis;
    private long lastFix;
    private boolean conflict;
    final Court court;
    final org.json.JSONObject box;
    private final BoxFix fix=new BoxFix();
    private final PlainBox plain;
    private static final String GUIDE="从蓝方短边斜拍 · 对准盒盖，露出两个侧面";
    private final BoxTrack track=new BoxTrack();
    private float[] outline;
    private int scans,hits;
    private String lastPath="search";
    private double lastError;
    private long lastFound;
    private String observation="";
    private final android.graphics.Paint guidePaint=new android.graphics.Paint(1);
    boolean scanning(){return plain!=null && anchor==null;}
    String diagnostic(){
        return "mode="+lastPath+" scans="+scans+" fits="+hits+" stable="+track.count()+
            " travelCm="+track.cm()+" edges="+(plain==null?0:plain.evidence)+
            " errorPx="+Math.round(lastError*100)/100.0+" anchor="+(anchor==null?"none":anchor.getTrackingState())+observation;
    }
    void interrupted(){
        if(scanning()){track.reset();outline=null;basis=null;}
    }
    void drawGuide(android.graphics.Bitmap frame){
        if(!scanning())return;
        android.graphics.Canvas c=new android.graphics.Canvas(frame);
        float x=frame.getWidth()*.5f,y=frame.getHeight()*.5f;
        guidePaint.setColor(lastPath.equals("search")?0xffffbd55:0xff50ffbd);
        guidePaint.setStrokeWidth(Math.max(2,x*.005f));
        c.drawLine(x-10,y,x+10,y,guidePaint);c.drawLine(x,y-10,x,y+10,guidePaint);
        if(outline!=null)c.drawLines(outline,guidePaint);
        float length=x*.78f,top=y*.33f;
        guidePaint.setColor(0x99071323);
        c.drawRoundRect(x-length/2,top,x+length/2,top+7,4,4,guidePaint);
        guidePaint.setColor(0xff50ffbd);
        c.drawRoundRect(x-length/2,top,x-length/2+length*Math.min(8,track.count())/8,top+7,4,4,guidePaint);
    }
    private void detectPlain(Session session,byte[] lum,int w,int h,Pose camera,float fx,float fy,float cx,float cy,long now){
        float[][] frame={camera.getXAxis(),camera.rotateVector(new float[]{0,-1,0}),camera.rotateVector(new float[]{0,0,-1})};
        PlainBox.Fit fit=plain.find(lum,w,h,frame,fx,fy,cx,cy);
        scans++;
        if(fit==null){
            basis=null;lastPath="search";outline=PlainBox.lines(plain.preview);
            if(now-lastFound>500)track.reset();
            if(plain.preview!=null)hint="已找到部分边线 · 拍全盒底和两侧";
            else hint=(scans/24%2==0?GUIDE:"稍向左或右移动，确保整个盒子都在画面内")+"  "+new String[]{"·","··","···"}[scans%3];
            return;
        }
        hits++;lastFound=now;lastPath=plain.method;lastError=fit.rms;
        float[] p=fit.base;
        outline=PlainBox.lines(plain.project(p,frame,fx,fy,cx,cy));
        float[] base={camera.tx()+p[0],camera.ty()+p[1],camera.tz()+p[2]};
        observation=String.format(java.util.Locale.ROOT," fx=%.1f fy=%.1f cx=%.1f cy=%.1f base=%.4f,%.4f,%.4f yaw=%.2f",
            fx,fy,cx,cy,base[0],base[1],base[2],Math.toDegrees(Math.atan2(p[4],p[3])));
        basis=track.observe(base,new float[]{p[3],0,p[4]},camera.getTranslation(),
            (float)box.optDouble("right"),(float)box.optDouble("forward"),now);
        if(basis==null){
            hint="已找到白盒 · "+(track.cm()<4?"缓慢横移手机约 5 厘米":"保持盒子在框内")+"  "+Math.min(track.count(),8)+"/8";
            return;
        }
        lockedAt=Pose.makeTranslation(basis[0],basis[1],basis[2]);
        try {
            anchor=session.createAnchor(lockedAt);
            hint="已锁定 · 检查蓝红方向后移走盒子，再点「开始转播」";
        }catch(com.google.ar.core.exceptions.NotTrackingException e){
            interrupted();hint="追踪恢复后将自动重试";
        }
    }
    String hint="近距离依次扫两张地贴，箭头朝红方";
    Markers(Court court,org.json.JSONObject profile){
        box=profile;
        plain=box!=null && box.optString("face").equals("plain")
                ?new PlainBox(box.optDouble("width"),box.optDouble("depth"),box.optDouble("height")):null;
        if(plain!=null)hint=GUIDE;
        else if(box!=null){
            square.fromArray(new Point3(-.04,.04,0),new Point3(.04,.04,0),new Point3(.04,-.04,0),new Point3(-.04,-.04,0));
            hint="请扫盒子 17 号码 · 保持相机稳定";
        }
        this.court=court;
        DetectorParameters params=new DetectorParameters();
        params.set_cornerRefinementMethod(Objdetect.CORNER_REFINE_SUBPIX);
        detector=new ArucoDetector(Objdetect.getPredefinedDictionary(Objdetect.DICT_4X4_50),params);
    }
    void close(){
        if(anchor!=null)anchor.detach();
        for(Mat m:new Mat[]{ids,k,rot,trans,axes,distortion,projected,square})m.release();
        detector.clear();
    }
    boolean hasAnchor(){return anchor!=null;}
    boolean aligned(){return !conflict&&anchor!=null&&anchor.getTrackingState()==TrackingState.TRACKING;}
    Pose correction(){return anchor.getPose().compose(lockedAt.inverse());}
    float[] point(float x,float y,float z){return court.world(basis,x,y,z);}
    void detect(Session session,Mat gray,byte[] lum,Pose camera,float fx,float fy,float cx,float cy,long now){
        if(box!=null && anchor!=null)return;
        if(plain!=null){
            detectPlain(session,lum,gray.cols(),gray.rows(),camera,fx,fy,cx,cy,now);
            return;
        }
        k.put(0,0,fx,0,cx,0,fy,cy,0,0,1);
        ArrayList<Mat> corners=new ArrayList<>();
        boolean changed=false;
        try{
            detector.detectMarkers(gray,corners,ids);
            for(int row=0;row<ids.rows();row++){
                int i=(int)ids.get(row,0)[0]-1;
                if(box!=null ? i!=16 : i<0||i>=4)continue;
                Mat pts=corners.get(row).reshape(2,4);
                MatOfPoint2f image=new MatOfPoint2f(pts);
                try{
                    Point[] pp=image.toArray();
                    double min=Double.MAX_VALUE;
                    for(int j=0;j<4;j++){
                        Point a=pp[j], b=pp[(j+1)%4];
                        min=Math.min(min,Math.hypot(a.x-b.x,a.y-b.y));
                    }
                    if(min<35)continue;
                    if(!Calib3d.solvePnP(square,image,k,distortion,rot,trans,false,Calib3d.SOLVEPNP_IPPE_SQUARE))continue;
                    Calib3d.projectPoints(square,rot,trans,k,distortion,projected);
                    Point[] reproj=projected.toArray();
                    double worst=0;
                    for(int j=0;j<4;j++)worst=Math.max(worst,Math.hypot(pp[j].x-reproj[j].x,pp[j].y-reproj[j].y));
                    if(!(worst<2.0))continue;
                    Calib3d.Rodrigues(rot,axes);
                    double[] r=new double[9],t=new double[3];
                    axes.get(0,0,r); trans.get(0,0,t);
                    float[] normal=camera.rotateVector(new float[]{(float)r[2],(float)-r[5],(float)-r[8]});
                    if(!(t[2]>.15 && t[2]<3.5))continue;
                    float[] pos=camera.transformPoint(new float[]{(float)t[0],(float)-t[1],(float)-t[2]});
                    if(box!=null){
                        if(min<48||t[2]>1.4){hint="请靠近，拍全黑框与白边";continue;}
                        float[] right=camera.rotateVector(new float[]{(float)r[0],(float)-r[3],(float)-r[6]});
                        float[] up=camera.rotateVector(new float[]{(float)r[1],(float)-r[4],(float)-r[7]});
                        basis=fix.add(pos,right,up,normal,box.optString("face").equals("top"),
                            (float)box.optDouble("height"),(float)box.optDouble("right"),(float)box.optDouble("forward"),now);
                        hint=fix.progress()==0?"请核对竖贴或平贴及箭头方向":"盒子 17 · 采样 "+fix.progress()+"/8";
                        if(basis!=null){
                            lockedAt=Pose.makeTranslation(basis[0],basis[1],basis[2]);
                            anchor=session.createAnchor(lockedAt);
                            hint="盒基准已锁定 · 复核边线后移走盒子";
                            return;
                        }
                        continue;
                    }
                    if(normal[1]<=.9)continue;
                    if(previous[i]==null||now-seen[i]>750||Court.distance(pos,previous[i])>.035f){
                        previous[i]=pos; samples[i]=1;
                    }else{
                        samples[i]=Math.min(5,samples[i]+1);
                        for(int j=0;j<3;j++)previous[i][j]+=(pos[j]-previous[i][j])/samples[i];
                    }
                    seen[i]=now;
                    if(samples[i]>=3){
                        court.measured[i]=previous[i].clone();court.times[i]=now;changed=true;
                    }
                }finally{image.release();pts.release();}
            }
        }finally{for(Mat m:corners)m.release();}
        if(!changed||conflict)return;
        float[] estimate=court.fit(now);
        String labels="";
        for(int j=0;j<4;j++)if(court.measured[j]!=null)labels+=(char)('A'+j);
        if(estimate==null){
            if(anchor!=null && court.count<2){hint="保持追踪 · 扫另一角可更新定位";return;}
            conflict=anchor!=null;
            hint=labels+(court.count<2?" 已记录 · 30 秒内扫另一角":" 几何不符 · 核对尺寸并重扫");
            return;
        }
        if(anchor!=null){
            if(!aligned()){hint="锚点丢失 · 请重扫";return;}
            if(now-lastFix<1800)return;
            Pose adjust=correction();
            float[] current=adjust.transformPoint(new float[]{basis[0],basis[1],basis[2]});
            float[] right=adjust.rotateVector(new float[]{basis[3],0,basis[4]});
            if(Court.distance(current,estimate)>.12 || right[0]*estimate[3]+right[2]*estimate[4]<.9986){
                conflict=true;hint="新旧定位冲突 · 请核对后重扫";return;
            }
            if(Court.distance(current,estimate)<.015 && right[0]*estimate[3]+right[2]*estimate[4]>.99998)return;
            anchor.detach();
        }
        basis=estimate;
        lockedAt=Pose.makeTranslation(basis[0],basis[1],basis[2]);
        anchor=session.createAnchor(lockedAt);
        lastFix=now;
        hint=labels+" 地贴锁定 · 拟合残差 "+Math.round(court.residual*1000)+" mm";
    }
}
