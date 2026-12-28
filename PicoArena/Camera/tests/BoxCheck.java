package org.picoarena.camera;
public final class BoxCheck {
    static void check(boolean b){if(!b)throw new AssertionError();}
    public static void main(String[] args){
        int tested=0;
        for(int degrees=0;degrees<360;degrees+=5)for(boolean top:new boolean[]{false,true}){
            double yaw=Math.toRadians(degrees);
            float x=(float)Math.cos(yaw),z=(float)Math.sin(yaw);
            float[] right={x,0,z},front={z,0,-x},up={0,1,0},back={-z,0,x};
            float[] center={1+.025f*x-.125f*z,.23f,2+.025f*z+.125f*x};
            BoxFix fix=new BoxFix();
            float[] basis=null;
            for(int i=0;i<8;i++){
                basis=fix.add(center,right,top?front:up,top?up:back,top,.23f,.025f,-.125f,1000+150*i);
                if(i<7)check(basis==null);
            }
            check(basis!=null);
            Court court=new Court(3,4,1.55f);
            check(Court.distance(court.world(basis,0,0,1.55f),new float[]{1,0,2})<.0001f);
            court.layout(4,6,.2f,-.6f);
            float[] wanted={1+2.2f*x+2.4f*z,0,2+2.2f*z-2.4f*x};
            check(Court.distance(court.world(basis,2,0,4.55f),wanted)<.0001f);
            court.layout(4,6,0,0);
            check(Court.distance(court.world(basis,0,0,1.55f),new float[]{1,0,2})<.0001f);
            check(fix.add(center,right,top?front:up,top?up:back,!top,.23f,0,0,2300)==null);
            check(fix.progress()==0);
            for(int i=0;i<12;i++){
                center[0]+=.04;
                check(fix.add(center,right,up,back,false,.23f,0,0,3000+150*i)==null);
            }
            tested++;
        }
        System.out.println("PASS "+tested+" top/back alignments, offsets, resizes, wrong orientation and motion");
    }
}
