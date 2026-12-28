package org.picoarena.camera;
public class TrackCheck {
    static float[] step(BoxTrack t,int i,float cam,float drift){
        return t.observe(new float[]{1+drift,0,2},new float[]{1,0,0},new float[]{cam,.6f,1},.03f,.08f,1000+130L*i);
    }
    public static void main(String[] args){
        BoxTrack t=new BoxTrack();
        for(int i=0;i<19;i++)if(step(t,i,.01f,0)!=null)throw new AssertionError("one view");
        if(step(t,19,.062f,0)!=null)throw new AssertionError("one outlier");
        float[] pos=step(t,20,.063f,0);
        if(pos==null||Court.distance(pos,new float[]{.97f,0,2.08f})>.0001)throw new AssertionError("offset");
        if(step(t,21,.07f,.1f)!=null||t.count()!=1)throw new AssertionError("box moved");
        if(step(t,28,.14f,.1f)!=null||t.count()!=1)throw new AssertionError("gap");
        t.reset();
        for(int i=0;i<7;i++)if(step(t,i,.01f*i,0)!=null)throw new AssertionError("too soon");
        if(step(t,7,.07f,0)==null)throw new AssertionError("missing lock");
        System.out.println("PASS automatic world lock, translation, offset, dropout, disagreement");
    }
}
