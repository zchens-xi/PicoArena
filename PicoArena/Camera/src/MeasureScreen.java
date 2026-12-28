package org.picoarena.camera;
import android.graphics.*;
import android.media.Image;
import com.google.ar.core.*;
import com.google.ar.core.exceptions.NotYetAvailableException;
import java.util.Locale;
import java.nio.ByteOrder;
final class MeasureScreen {
    Measure m=new Measure();
    volatile boolean freezeRequested;
    volatile CornerMeasure frozen;
    private Bitmap still;
    private double topY=Double.NaN,depthCm;
    private long triedAt;
    private int reads,depthHits;
    private boolean candidate;
    private float[] possible;
    private String waiting="";
    private long waitingUntil;
    String manualTitle(){
        CornerMeasure b=frozen;
        if(b.error.length()>0)return b.error+" · 可撤回";
        if(b.size!=null)return String.format(Locale.CHINA,"点选估测   宽 %.1f   深 %.1f   高 %.1f cm     · 可撤回或重测",100*b.size[0],100*b.size[1],100*b.size[2]);
        return new String[]{"1/4   点盒盖离你最近的顶角，能看到它下方的竖边","2/4   从 1 号点沿盒盖短边，点另一个顶角","3/4   从 1 号点沿盒盖长边，点另一个顶角","4/4   点 1 号角正下方，盒子和桌面或地面相接处"}[b.count];
    }
    Bitmap annotated(){
        CornerMeasure b=frozen;
        Bitmap copy=still.copy(Bitmap.Config.ARGB_8888,true);
        Canvas canvas=new Canvas(copy);float s=copy.getWidth()/800f;
        Paint mark=new Paint(Paint.ANTI_ALIAS_FLAG);
        mark.setTextAlign(Paint.Align.CENTER);mark.setTextSize(15*s);
        for(int j=0;j<b.count;j++){
            float u=b.uv[2*j],v=b.uv[2*j+1];
            int color=j==3?0xffffb736:0xff5cfff1;
            mark.setColor(color);mark.setStrokeWidth(2*s);mark.setStyle(Paint.Style.STROKE);
            if(j>0)canvas.drawLine(b.uv[0],b.uv[1],u,v,mark);
            canvas.drawCircle(u,v,5*s,mark);
            mark.setStyle(Paint.Style.FILL);mark.setColor(0xee081726);canvas.drawCircle(u,v-19*s,11*s,mark);
            mark.setColor(color);canvas.drawText(""+(j+1),u,v-14*s,mark);
        }
        info="manual taps="+b.count+" depthCm="+Math.round(depthCm)+" "+manualTitle();
        return copy;
    }
    long sampleAt,epoch;
    volatile String info="正在初始化";
    volatile boolean finished=false;
    String tip="缓慢移动手机，等待追踪";
    final Paint ink=new Paint(Paint.ANTI_ALIAS_FLAG);
    // Estimate the top surface in world coordinates close to the reticle.
    double surface(Frame frame,Pose cam,float fx,float fy,float cx,float cy,int w,int h){
        try(Image dep=frame.acquireDepthImage16Bits()){
            Image.Plane pl=dep.getPlanes()[0];
            double[] ys=new double[49];int n=0;
            java.nio.ByteBuffer buf=pl.getBuffer().order(ByteOrder.LITTLE_ENDIAN);
            for(int y=dep.getHeight()/2-3;y<=dep.getHeight()/2+3;y++)
            for(int x=dep.getWidth()/2-3;x<=dep.getWidth()/2+3;x++){
                int z=buf.getShort(y*pl.getRowStride()+x*pl.getPixelStride())&65535;
                if(z<150||z>2200)continue;
                float d=z*.001f;
                ys[n++]=cam.transformPoint(new float[]{d*((x+.5f)*w/dep.getWidth()-cx)/fx,
                        -d*((y+.5f)*h/dep.getHeight()-cy)/fy,-d})[1];
            }
            if(n<15)return Double.NaN;
            double y=Measure.median(ys,n);
            if(ys[3*n/4]-ys[n/4]>.065)return Double.NaN;
            depthHits++;
            return y;
        }catch(NotYetAvailableException|IllegalStateException e){return Double.NaN;}
    }
    String draw(Bitmap bmp,byte[] lum,Frame frame,Pose cam,float[] focal,float[] center,boolean tracking,boolean depth,long now){
        int w=bmp.getWidth(),h=bmp.getHeight();
        Canvas c=new Canvas(bmp);float scale=w/800f;
        if(epoch==0)epoch=now;
        if(!finished&&(now-sampleAt>95||freezeRequested)){
            reads++;
            topY=tracking&&depth?surface(frame,cam,focal[0],focal[1],center[0],center[1],w,h):Double.NaN;
            double drop=cam.ty()-topY;
            depthCm=drop*100;
            if(freezeRequested){
                freezeRequested=false;
                if(tracking&&drop>.11&&drop<1.8){
                    float[][] ax={cam.getXAxis(),cam.rotateVector(new float[]{0,-1,0}),cam.rotateVector(new float[]{0,0,-1})};
                    still=bmp.copy(Bitmap.Config.ARGB_8888,false);
                    frozen=new CornerMeasure(ax,focal[0],focal[1],center[0],center[1],drop);
                    info="manual taps=0 depthCm="+Math.round(depthCm);
                    return manualTitle();
                }
                waiting=tracking?"深度未稳定 · 缓慢横移并向下拍摄再定格":"等追踪恢复后再定格";
                waitingUntil=now+2200;
            }
            sampleAt=now;
            if(!tracking){
                m.last=null;m.views.clear();tip="请慢移手机，对准有纹理的地面，等待追踪";
            }else{
                float[][] axes={cam.getXAxis(),cam.rotateVector(new float[]{0,-1,0}),cam.rotateVector(new float[]{0,0,-1})};
                int before=m.outlineCount;
                Measure.View v=m.find(lum,w,h,cam.getTranslation(),axes,focal[0],focal[1],center[0],center[1]);
                double top=topY;
                candidate=m.outlineCount>before;possible=m.candidate;
                m.add(v,now,top);
                tip=v!=null ? (m.span<.18?"已找到白盒 · 保持绿框并横移约 25 厘米":"正在核对多视角尺寸 · 保持缓慢移动")
                     :candidate?"找到轮廓，形状不匹配 · 点「定格点选」":"未分离白盒 · 深色背景，或准星对准盒盖点「定格点选」";
                finished=m.result!=null;
            }
        }
        ink.setStyle(Paint.Style.STROKE);ink.setStrokeWidth(3*scale);
        ink.setColor(m.last==null?0xffffc352:0xff4afcbd);
        if(!finished){
            c.drawCircle(w*.5f,h*.5f,9*scale,ink);
            if(!candidate&&m.last==null){
                ink.setStrokeWidth(1.5f*scale);
                c.drawLine(w*.5f-16*scale,h*.5f,w*.5f+16*scale,h*.5f,ink);
                c.drawLine(w*.5f,h*.5f-16*scale,w*.5f,h*.5f+16*scale,ink);
            }
            if(m.last==null&&candidate&&possible!=null&&tracking){
                for(int j=0;j<12;j+=2)c.drawLine(possible[j],possible[j+1],possible[(j+2)%12],possible[(j+3)%12],ink);
            }
            if(m.last!=null){
                float[] q=m.last.poly;
                for(int i=0;i<12;i+=2)c.drawLine(q[i],q[i+1],q[(i+2)%12],q[(i+3)%12],ink);
            }
        }
        info=String.format(Locale.US,"tracking=%s frame=%d outline=%d samples=%d good=%d span=%.1f depth=%d depthHeight=%.2f iqr=%.2f",
            tracking,m.frames,m.outlineCount,m.views.size(),m.accepted,m.span*100,m.depthCount,m.depthHeight*100,m.spread*100);
        info+=" reads="+reads+" hits="+depthHits+" dropCm="+Math.round(depthCm);
        if(finished){
            String s=String.format(Locale.US,"宽 %.1f   深 %.1f   高 %.1f cm",100*m.result[0],100*m.result[1],100*m.result[2]);
            info+=" RESULT "+s;
            ink.setStyle(Paint.Style.FILL);ink.setColor(0xe5091827);
            c.drawRoundRect(w*.08f,h*.29f,w*.92f,h*.66f,14*scale,14*scale,ink);
            ink.setColor(0xff87f2d9);ink.setTextAlign(Paint.Align.CENTER);ink.setTextSize(27*scale);
            c.drawText(s,w*.5f,h*.46f,ink);
            ink.setColor(Color.WHITE);ink.setTextSize(16*scale);
            c.drawText("手机估测 · 换另一侧重测，可核对重复性",w*.5f,h*.56f,ink);
            return "已完成 · "+m.accepted+" 个有效视角 · 已停止取景";
        }
        String d=Double.isFinite(topY)&&depthCm>11&&depthCm<180?"已就绪":"请缓慢横移";
        return (now<waitingUntil?waiting:tip)+String.format(Locale.CHINA,"\n%s   深度 %s   有效视角 %d   横移 %.0f cm   %s",tracking?"追踪中":"定位中",d,m.views.size(),m.span*100,"· · ·".substring(0,1+2*(reads%3)));
    }
}
