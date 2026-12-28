package org.picoarena.camera;
import java.awt.*;
import java.awt.image.*;
import java.util.*;
public class MeasureCheck {
    public static void main(String[] args){
        for(int k:new int[]{-1,1})for(float[] s:new float[][]{{.214f,.397f,.1445f},{.199f,.368f,.128f},{.235f,.412f,.139f}}){
            Measure m=new Measure();int w=640,h=480;
            float a=s[0]*.5f,b=s[1]*.5f,H=s[2],f=545f;
            for(int i=0;i<24;i++){
                float x=k*(.23f+i*.012f),y=.57f,z=.5f-.005f*i;
                float[] dir=PlainCheck.unit(-x,H*.5f-y,-z),side=PlainCheck.cross(dir,new float[]{0,1,0}),down=PlainCheck.cross(dir,side);
                float[][] axes={side,down,dir};
                BufferedImage image=new BufferedImage(w,h,BufferedImage.TYPE_BYTE_GRAY);
                Graphics2D g=image.createGraphics();g.setColor(Color.WHITE);
                for(int[] face:new int[][]{{0,1,5,4},{4,5,7,6},{0,2,6,4},{1,3,7,5}}){
                    Polygon poly=new Polygon();
                    for(int j:face){
                        float[] p={(j%2==0?-a:a)-x,(j>=4?H:0)-y,(j%4>=2?-b:b)-z};
                        poly.addPoint(Math.round(w/2+f*PlainCheck.dot(p,side)/PlainCheck.dot(p,dir)),
                            Math.round(h/2+f*PlainCheck.dot(p,down)/PlainCheck.dot(p,dir)));
                    }
                    g.fillPolygon(poly);
                }
                g.dispose();
                byte[] lum=((DataBufferByte)image.getRaster().getDataBuffer()).getData();
                Measure.View v=m.find(lum,w,h,new float[]{x,y,z},axes,f,f,w/2,h/2);
                m.add(v,1000+i*100,H);
            }
            System.out.println(Arrays.toString(s)+" => "+Arrays.toString(m.result)+" n="+m.accepted);
            if(m.result==null)throw new AssertionError();
            for(int i=0;i<3;i++)if(Math.abs(m.result[i]-s[i])>.013)throw new AssertionError();
        }
    }
}
