package org.picoarena.camera;
import java.awt.*;
import java.awt.image.DataBufferByte;
import java.awt.image.BufferedImage;
import java.util.Arrays;
public class PlainCheck {
    static float[] unit(float x,float y,float z){
        double d=Math.sqrt(x*x+y*y+z*z);return new float[]{(float)(x/d),(float)(y/d),(float)(z/d)};
    }
    static float[] cross(float[] a,float[] b){
        return unit(a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]);
    }
    static float dot(float[] a,float[] b){return a[0]*b[0]+a[1]*b[1]+a[2]*b[2];}
    static int hits; static double worst,worstYaw;
    static void run(float sx,float height,float dz,int yaw,int width,int w,int d,int h){
        float u=w*.0005f,v=d*.0005f,H=h*.001f;
        int hh=width*9/16;float f=width*.84f;
        float[] dir=unit(-sx,H*.5f-height,-dz),side=cross(dir,new float[]{0,1,0}),down=cross(dir,side);
        float[][] axes={side,down,dir};
        int[] X=new int[8],Y=new int[8];
        for(int i=0;i<8;i++){
            float[] p={(i%2==0?-u:u)-sx, (i>=4?H:0)-height, (i%4>=2?-v:v)-dz};
            X[i]=Math.round(width/2+f*dot(p,side)/dot(p,dir));
            Y[i]=Math.round(hh/2+f*dot(p,down)/dot(p,dir));
        }
        BufferedImage im=new BufferedImage(width,hh,BufferedImage.TYPE_BYTE_GRAY);
        Graphics2D g=im.createGraphics();
        g.setColor(new Color(44,44,44));g.fillRect(0,0,width,hh);
        int a=sx>0?1:0,tone=164;
        for(int[] face:new int[][]{{a,a+2,a+6,a+4},{0,1,5,4},{4,5,7,6}}){
            Polygon p=new Polygon();
            for(int i:face)p.addPoint(X[i],Y[i]);
            g.setColor(new Color(tone,tone,tone));g.fillPolygon(p);tone+=36;
        }
        g.dispose();
        byte[] lum=((DataBufferByte)im.getRaster().getDataBuffer()).getData();
        double c=Math.cos(Math.toRadians(yaw)),s=Math.sin(Math.toRadians(yaw));
        for(float[] r:axes){
            float x=r[0],z=r[2];
            r[0]=(float)(c*x-s*z);r[2]=(float)(s*x+c*z);
        }
        PlainBox fit=new PlainBox(2*u,2*v,H);
        PlainBox.Fit q=fit.find(lum,width,hh,axes,f,f,width/2,hh/2);
        if(q==null){System.out.println("missing: "+sx+" "+height+" "+dz+" "+width+" "+w);return;}
        float[] actual={(float)(-sx*c+dz*s),-height,(float)(-dz*c-sx*s)};
        double err=Court.distance(q.base,actual),ang=Math.toDegrees(Math.acos(Math.min(1,q.base[3]*c+q.base[4]*s)));
        if(err>.035||ang>2.5)throw new AssertionError(Arrays.toString(q.base)+" "+err+" "+ang);
        worst=Math.max(worst,err);worstYaw=Math.max(worstYaw,ang);hits++;
        Arrays.fill(lum,(byte)255);
        if(fit.find(lum,width,hh,axes,f,f,width/2,hh/2)!=null)throw new AssertionError();
    }
    public static void main(String[] args){
        int cases=0;
        for(int width:new int[]{640,1280})for(int side:new int[]{-1,1})for(int w:new int[]{380,320})
        for(int yaw:new int[]{0,58,175,292})for(float y:new float[]{.45f,.72f}){
            run(side*.42f,y,.66f,yaw,width,w,235,135);cases++;
        }
        System.out.println("Detected "+hits+"/"+cases+" max translation "+worst+" max yaw "+worstYaw);
        if(hits!=cases)throw new AssertionError("check silhouettes");
    }
}
