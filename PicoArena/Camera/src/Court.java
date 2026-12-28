package org.picoarena.camera;

// Horizontal mapping from arena (right, up, red) to ARCore (right, up, back).
// A-D are the printed crosses. All four black squares are 120 mm toward red.
final class Court {
    float width,length,offsetX,offsetZ;
    final float mid;
    final float[] ox=new float[4],oz=new float[4];
    final float[][] measured=new float[4][];
    final long[] times=new long[4];
    int count;
    float residual;
    Court(float w,float l,float m){
        mid=m;layout(w,l,0,0);
    }
    void layout(float w,float l,float x,float z){
        width=w;length=l;offsetX=x;offsetZ=z;
        for(int i=0;i<4;i++){
            ox[i]=(i==1||i==2?.5f:-.5f)*w;
            oz[i]=(i>=2?.5f:-.5f)*l+.12f;
        }
    }
    // Fit a rigid frame, forbid scale changes and mirrored label orders.
    float[] fit(long now){
        float x=0,y=0,z=0,u=0,v=0,a=0,b=0;
        count=0;
        for(int i=0;i<4;i++){
            if(now-times[i]>30000)measured[i]=null;
            float[] p=measured[i];if(p==null)continue;
            x+=p[0];y+=p[1];z+=p[2];u+=ox[i];v+=oz[i];count++;
        }
        if(count<2)return null;
        x/=count;y/=count;z/=count;u/=count;v/=count;
        for(int i=0;i<4;i++){
            float[] p=measured[i];if(p==null)continue;
            a+=(p[0]-x)*(ox[i]-u)-(p[2]-z)*(oz[i]-v);
            b+=(p[2]-z)*(ox[i]-u)+(p[0]-x)*(oz[i]-v);
        }
        float n=(float)Math.hypot(a,b); if(!(n>.5f))return null;
        a/=n;b/=n;
        float[] basis={x-a*u-b*v,y,z-b*u+a*v,a,b};
        residual=0;
        for(int i=0;i<4;i++)if(measured[i]!=null){
            float[] pred=world(basis,ox[i],0,oz[i]+mid);
            residual=Math.max(residual,distance(pred,measured[i]));
        }
        return residual<=.045f?basis:null;
    }
    float[] world(float[] f,float x,float y,float z){
        x+=offsetX;z+=offsetZ;
        return new float[]{f[0]+x*f[3]+(z-mid)*f[4],f[1]+y,f[2]+x*f[4]-(z-mid)*f[3]};
    }
    static float distance(float[] a,float[] b){
        return (float)Math.hypot(Math.hypot(a[0]-b[0],a[1]-b[1]),a[2]-b[2]);
    }
}
