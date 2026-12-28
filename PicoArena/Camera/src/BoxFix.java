package org.picoarena.camera;

// A single oriented 80 mm target. Freeze its world pose once acquired.
final class BoxFix {
    private int n;
    private long last;
    private final float[] mean=new float[5];
    int progress(){return n;}
    float[] add(float[] center,float[] right,float[] up,float[] normal,boolean top,
                float height,float dx,float dz,long now){
        float norm=(float)Math.hypot(right[0],right[2]);
        if(!(norm>.985f && (top?normal[1]:up[1])>.97f)) {n=0;return null;}
        float a=right[0]/norm, b=right[2]/norm;
        float[] sample={center[0]-dx*a-dz*b,center[1]-height,center[2]-dx*b+dz*a,a,b};
        if(now-last>500 || Court.distance(mean,sample)>.018f || mean[3]*a+mean[4]*b<.99978)n=0;
        last=now; n++;
        for(int i=0;i<5;i++)mean[i]+=(sample[i]-mean[i])/n;
        norm=(float)Math.hypot(mean[3],mean[4]);mean[3]/=norm;mean[4]/=norm;
        return n>=8?mean.clone():null;
    }
}
