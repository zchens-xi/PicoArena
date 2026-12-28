package org.picoarena.camera;
import android.graphics.*;
import android.media.Image;
import com.google.ar.core.Pose;
import org.json.*;
import java.nio.ByteOrder;

// All screen coordinates refer to the same unrotated CPU image as the intrinsics.
final class Overlay {
    final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
    final int blue=0xff43eaff,red=0xffff5469,white=0xfff5fcff;
    Canvas g;
    Pose camera;
    Markers marks;
    float fx,fy,cx,cy,scale;
    Image depth;
    float[] at(float x,float y,float z){
        float[] v=camera.transformPoint(marks.point(x,y,z));
        float d=-v[2];if(!(d>.08f))return null;
        return new float[]{cx+fx*v[0]/d,cy-fy*v[1]/d,d};
    }
    float[] at(JSONArray v,float rise)throws JSONException{
        return at((float)v.getDouble(0),(float)v.getDouble(1)+rise,(float)v.getDouble(2));
    }
    boolean behind(float[] a,float margin){
        if(depth==null||a==null)return false;
        int x=(int)(a[0]*depth.getWidth()/g.getWidth()),y=(int)(a[1]*depth.getHeight()/g.getHeight());
        if(x<0||x>=depth.getWidth()||y<0||y>=depth.getHeight())return false;
        Image.Plane plane=depth.getPlanes()[0];
        int mm=plane.getBuffer().order(ByteOrder.LITTLE_ENDIAN).getShort(y*plane.getRowStride()+x*plane.getPixelStride())&65535;
        return mm>0 && mm*.001f+margin<a[2];
    }
    void paint(int color,float stroke){
        p.setColor(color);p.setStyle(stroke==0?Paint.Style.FILL:Paint.Style.STROKE);p.setStrokeWidth(stroke*scale);
    }
    void line(float[] a,float[] b){
        if(a!=null&&b!=null)g.drawLine(a[0],a[1],b[0],b[1],p);
    }
    // Clip each line in camera space, including when standing inside the court.
    private void floorEdge(float x1,float z1,float x2,float z2){
        float[] a=camera.transformPoint(marks.point(x1,0,z1));
        float[] b=camera.transformPoint(marks.point(x2,0,z2));
        if(a[2]>-.08f&&b[2]>-.08f)return;
        if(a[2]>-.08f || b[2]>-.08f){
            float[] p1=a[2]>-.08f?a:b,p2=p1==a?b:a;
            float t=(-.08f-p1[2])/(p2[2]-p1[2]);
            p1[0]+=(p2[0]-p1[0])*t;p1[1]+=(p2[1]-p1[1])*t;p1[2]=-.08f;
        }
        g.drawLine(cx-fx*a[0]/a[2],cy+fy*a[1]/a[2],cx-fx*b[0]/b[2],cy+fy*b[1]/b[2],p);
    }
    void render(Bitmap target,Pose view,Markers m,float[] focus,float[] center,JSONObject snap,Image depth,boolean guides)throws JSONException{
        this.depth=depth;g=new Canvas(target);camera=view;marks=m;fx=focus[0];fy=focus[1];cx=center[0];cy=center[1];
        scale=g.getWidth()/960f;
        Court court=m.court;
        if(guides)for(int i=0;i<4;i++){
            int j=(i+1)%4;
            paint(i==0?blue:i==2?red:0xccffffff,3);
            floorEdge(court.ox[i],court.oz[i]-.12f+court.mid,court.ox[j],court.oz[j]-.12f+court.mid);
        }
        if(guides && m.box!=null){
            paint(0xffffd460,2);
            floorEdge(-court.width/2,court.mid,court.width/2,court.mid);
            floorEdge(0,court.mid-.16f,0,court.mid+.16f);
            float x=-court.offsetX,z=court.mid-court.offsetZ;
            paint(0xff7af7e7,3);
            floorEdge(x-.09f,z,x+.09f,z);
            floorEdge(x,z-.09f,x,z+.09f);
        }
        JSONArray players=snap.getJSONArray("players");
        for(int i=0;i<players.length();i++){
            JSONObject pl=players.getJSONObject(i);
            if(!pl.optBoolean("located")||!pl.optBoolean("online")||!pl.optBoolean("alive"))continue;
            int color=pl.optInt("team")==0?blue:red;
            if(pl.optBoolean("isBot")){
                float[] head=at(pl.getJSONArray("headPos"),0);
                float[] chest=at(pl.getJSONArray("chestPos"),0);
                if(head!=null&&chest!=null&&!behind(chest,.2f)){
                    float r=fx*.145f/head[2];
                    paint(color,0);p.setAlpha(112);
                    g.drawCircle(head[0],head[1],r,p);
                    g.drawRoundRect(chest[0]-r*1.4f,chest[1]-r,chest[0]+r*1.4f,chest[1]+2*r,r*.65f,r*.65f,p);
                    paint(white,2);g.drawLine(head[0]-.6f*r,head[1],head[0]+.6f*r,head[1],p);
                }
            }
            float[] a=at(pl.getJSONArray("headPos"),.26f);
            if(a!=null){
                int n=pl.optInt("maxPetals",4);
                float unit=10*scale;
                paint(0xcc091224,0);g.drawRoundRect(a[0]-n*unit/2-4*scale,a[1]-21*scale,a[0]+n*unit/2+4*scale,a[1]+7*scale,5*scale,5*scale,p);
                p.setTextAlign(Paint.Align.CENTER);p.setTextSize(12*scale);
                paint(white,0);g.drawText((pl.optBoolean("isBot")?"AI ":"")+(pl.optInt("team")==0?"蓝":"红")+(pl.optInt("slot")%3+1),a[0],a[1]-7*scale,p);
                for(int j=0;j<n;j++){paint(j<pl.optInt("petals")?color:0xff405069,0);g.drawCircle(a[0]+(j+.5f-n*.5f)*unit,a[1],3.5f*scale,p);}
            }
            if(pl.optBoolean("shieldActive")){
                JSONArray pos=pl.getJSONArray("shieldPos"),q=pl.getJSONArray("shieldRot");
                Pose shield=new Pose(vector(pos),new float[]{(float)q.getDouble(0),(float)q.getDouble(1),(float)q.getDouble(2),(float)q.getDouble(3)});
                float radius=(float)snap.optDouble("shieldRadius",.54);
                Path path=new Path(); boolean full=true;
                for(int j=0;j<24;j++){
                    double th=j*Math.PI/12;
                    float[] v=shield.transformPoint(new float[]{radius*(float)Math.cos(th),radius*(float)Math.sin(th),0});
                    float[] b=at(v[0],v[1],v[2]);if(b==null){full=false;break;}
                    if(j==0)path.moveTo(b[0],b[1]);else path.lineTo(b[0],b[1]);
                }
                if(full){
                    path.close();paint(color,0);p.setAlpha(52);g.drawPath(path,p);
                    paint(color,3);g.drawPath(path,p);
                    // Project a hexagonal lattice on the same plane as the authoritative shield.
                    g.save();g.clipPath(path);paint(color,1);p.setAlpha(135);
                    float tile=radius*.22f;
                    for(int u=-3;u<=3;u++)for(int v=-3;v<=3;v++){
                        float[] last=null;
                        for(int j=0;j<=6;j++){
                            double th=j*Math.PI/3;
                            float[] qv=shield.transformPoint(new float[]{tile*(1.5f*u+(float)Math.cos(th)),tile*(1.732f*(v+.5f*(u&1))+(float)Math.sin(th)),0});
                            float[] next=at(qv[0],qv[1],qv[2]);line(last,next);last=next;
                        }
                    }
                    g.restore();
                }
            }
        }
        for(String key:new String[]{"orbs","impacts"}){
            JSONArray objects=snap.getJSONArray(key);
            for(int i=0;i<objects.length();i++){
                JSONObject o=objects.getJSONObject(i);float[] a=at(o.getJSONArray("pos"),0);
                if(a==null||behind(a,.15f))continue;
                int color=o.optInt("team")==0?blue:red;
                if(key.equals("impacts")){
                    float t=Math.min(1,(float)(o.optDouble("age")/o.optDouble("ttl",.55)));
                    paint(color,4);p.setAlpha((int)(255*(1-t)));g.drawCircle(a[0],a[1],fx*(.06f+.42f*t)/a[2],p);continue;
                }
                float radius=Math.max(3*scale,fx*(float)o.optDouble("radius",.058)/a[2]);
                JSONArray trail=o.optJSONArray("trail");float[] prev=null;
                if(trail!=null)for(int j=0;j<trail.length();j++){
                    float[] v=at(trail.getJSONArray(j),0);
                    paint(color,1+6f*j/trail.length());p.setAlpha(45+175*j/trail.length());
                    if(behind(v,.15f))v=null;line(prev,v);prev=v;
                }
                paint(color,0);p.setAlpha(68);g.drawCircle(a[0],a[1],radius*1.55f,p);
                paint(color,0);g.drawCircle(a[0],a[1],radius,p);paint(white,0);g.drawCircle(a[0],a[1],radius*.55f,p);
            }
        }
        paint(0xcc091224,0);g.drawRoundRect(g.getWidth()/2f-105*scale,9*scale,g.getWidth()/2f+105*scale,41*scale,10*scale,10*scale,p);
        p.setTextAlign(Paint.Align.CENTER);p.setTextSize(17*scale);paint(white,0);
        String phase=snap.optString("state");
        if(!phase.equals("PLAYING")){
            String label=phase.equals("PAUSED")?"暂停":phase.equals("SUMMARY")?"本局结束":phase.equals("COUNTDOWN")?"倒计时 "+(int)Math.ceil(snap.optDouble("countdown")):"候场";
            paint(0xdd091224,0);g.drawRoundRect(g.getWidth()/2f-56*scale,42*scale,g.getWidth()/2f+56*scale,68*scale,7*scale,7*scale,p);
            paint(white,0);g.drawText(label,g.getWidth()*.5f,61*scale,p);
        }
        int sec=(int)Math.ceil(snap.optDouble("timeLeft"));
        g.drawText("蓝 "+snap.optInt("blueScore")+"     "+String.format(java.util.Locale.ROOT,"%02d:%02d",sec/60,sec%60)+"     "+snap.optInt("redScore")+" 红",g.getWidth()*.5f,31*scale,p);
    }
    static float[] vector(JSONArray a)throws JSONException{return new float[]{(float)a.getDouble(0),(float)a.getDouble(1),(float)a.getDouble(2)};}
}
