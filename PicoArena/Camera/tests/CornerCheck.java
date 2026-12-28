package org.picoarena.camera;
public class CornerCheck {
    public static void main(String[] args){
        int cases=0;
        for(int k:new int[]{-1,1})for(float y:new float[]{.46f,.65f,.79f})for(float height:new float[]{.12f,.145f}){
            float x=k*.31f,z=.61f;
            float[] dir=PlainCheck.unit(-x,height-y,-z),right=PlainCheck.cross(dir,new float[]{0,1,0}),down=PlainCheck.cross(dir,right);
            float[][] axes={right,down,dir};
            float u=.108f*k,v=.197f;
            CornerMeasure c=new CornerMeasure(axes,544,544,320,240,y-height);
            for(float[] p:new float[][]{{u-x,height-y,v-z},{-u-x,height-y,v-z},{u-x,height-y,-v-z},{u-x,-y,v-z}}){
                float d=PlainCheck.dot(dir,p);
                c.add(320+544*PlainCheck.dot(right,p)/d,240+544*PlainCheck.dot(down,p)/d);
            }
            if(c.count!=4||Math.abs(c.size[0]-.216)>.0001||Math.abs(c.size[1]-.394)>.0001||Math.abs(c.size[2]-height)>.0001)throw new AssertionError(c.error);
            c.undo();c.add(c.uv[0],c.uv[1]);if(c.count!=3||c.size!=null)throw new AssertionError();
            cases++;
        }
        System.out.println("Manual measurements passed: "+cases);
    }
}
