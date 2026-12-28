package org.picoarena.camera;

// Observations must agree in AR world space while the camera translates.
// Rotating in place does not count as an independent view.
final class BoxTrack {
    private BoxFix average=new BoxFix();
    private final float[] first=new float[3];
    private float span;
    private long last;
    private int moved;
    void reset(){average=new BoxFix();span=0;moved=0;last=0;}
    int count(){return average.progress();}
    int cm(){return Math.round(span*100);}
    float[] observe(float[] center,float[] right,float[] camera,float dx,float dz,long now){
        if((last!=0&&(now<=last||now-last>500))||count()>=120)reset();
        last=now;
        float[] up={0,1,0};
        float[] aligned=average.add(center,right,up,up,true,0,dx,dz,now);
        if(count()<=1){
            System.arraycopy(camera,0,first,0,3);
            span=0;moved=0;
        }
        double d=Math.hypot(first[0]-camera[0],first[2]-camera[2]);
        span=Math.max(span,(float)d);
        if(d>=.035)moved++;
        return moved>=2?aligned:null;
    }
}
