package org.picoarena.camera;
public class CourtCheck {
    public static void main(String[] args) {
        int cases=0;
        for(int deg=0;deg<360;deg+=5) for(int mask=1;mask<16;mask++){
            Court c=new Court(3.099f,3.294f,1.55f);
            double t=Math.toRadians(deg);
            float x=(float)Math.cos(t),z=(float)Math.sin(t);
            for(int i=0;i<4;i++){
                if((mask&(1<<i))==0)continue;
                float right=(i==1||i==2?1:-1)*3.099f/2;
                float front=(i<2?-1:1)*3.294f/2+.12f;
                c.measured[i]=new float[]{2+right*x+front*z,.05f,1+right*z-front*x};
                c.times[i]=1000;
            }
            float[] f=c.fit(2000);
            if(Integer.bitCount(mask)<2){if(f!=null)throw new AssertionError();continue;}
            if(f==null || Court.distance(c.world(f,0,0,1.55f),new float[]{2,.05f,1})>.00001f ||
                Court.distance(c.world(f,0,0,2.55f),new float[]{2+z,.05f,1-x})>.00001f)
                throw new AssertionError("mirrored court or wrong offset");
            if(c.fit(32001)!=null)throw new AssertionError("stale samples");
            cases++;
        }
        Court c=new Court(3,5,1.55f);
        c.measured[0]=new float[]{0,0,0};c.measured[1]=new float[]{3.3f,0,0};
        if(c.fit(10)!=null)throw new AssertionError("wrong width");
        System.out.println("Passed "+cases+" aligned configurations, singles, stale points and width conflict");
    }
}
