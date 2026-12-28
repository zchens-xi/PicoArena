package org.picoarena.camera;

import java.awt.*;
import java.awt.image.BufferedImage;
import java.awt.image.DataBufferByte;
import java.util.Random;
import static org.picoarena.camera.PlainCheck.*;

public class EdgeCheck {
    static int hits,edges,walls,negatives,locked;
    static BoxTrack window;
    static int frame;
    static boolean hasLock;
    static double worst,worstYaw;
    static void run(int width,int side,float y,float yaw,int background,int variant){
        int h=window==null?width*3/4:width*9/16;
        float x=side*(.335f+frame*.006f),z=window==null?.57f:.68f,f=width*.83f,H=.14f;
        float[] dir=unit(-x,H*.6f-y,-z),right=cross(dir,new float[]{0,1,0}),down=cross(dir,right);
        float[][] axes={right,down,dir};
        float roll=side*.088f;
        for(int i=0;i<3;i++){
            float u=right[i],v=down[i];
            right[i]=(float)(u*Math.cos(roll)+v*Math.sin(roll));
            down[i]=(float)(v*Math.cos(roll)-u*Math.sin(roll));
        }
        int[] X=new int[12],Y=new int[12];
        for(int i=0;i<12;i++){
            float[] p={(i%2==0?-.105f:.105f)-x,(i>=8?.018f:i>=4?H:0)-y,(i%4>=2?-.2f:.2f)-z};
            X[i]=Math.round(width*.5f+f*dot(right,p)/dot(dir,p));
            Y[i]=Math.round(h*.5f+f*dot(down,p)/dot(dir,p));
        }
        BufferedImage image=new BufferedImage(width,h,BufferedImage.TYPE_BYTE_GRAY);
        Graphics2D g=image.createGraphics();
        g.setRenderingHint(RenderingHints.KEY_ANTIALIASING,RenderingHints.VALUE_ANTIALIAS_ON);
        g.setColor(new Color(background,background,background));g.fillRect(0,0,width,h);
        g.setColor(Color.GRAY);g.drawLine(width/12,0,width/4,h);
        int a=side>0?1:0;
        if(variant==1){
            g.setColor(new Color(200,200,200));
            g.fillOval(width/4,h/2,width/2,h/4);
        }
        int tone=148;
        for(int[] face:new int[][]{{a,a+2,a+6,a+4},{0,1,5,4},{4,5,7,6}}){
            tone+=31;
            if(variant==2&&face[0]!=4)continue;
            Polygon poly=new Polygon();
            for(int i:face)poly.addPoint(X[i],Y[i]);
            g.setColor(new Color(tone,tone,tone));g.fillPolygon(poly);
        }
        if(variant==1){
            g.setColor(Color.GRAY);g.drawLine(X[8],Y[8],X[9],Y[9]);
            g.drawLine(X[8+a],Y[8+a],X[10+a],Y[10+a]);
            g.setColor(new Color(215,215,215));g.drawString("PICO",width/2-12,h/2-24);
        }
        g.dispose();
        byte[] lum=((DataBufferByte)image.getRaster().getDataBuffer()).getData();
        Random rand=new Random(42);
        for(int i=0;i<lum.length;i++)lum[i]=(byte)Math.max(0,Math.min(255,(lum[i]&255)+rand.nextInt(5)-2));
        double c=Math.cos(yaw),s=Math.sin(yaw);
        for(float[] r:axes){
            float u=r[0],v=r[2];
            r[0]=(float)(c*u-s*v);r[2]=(float)(s*u+c*v);
        }
        PlainBox box=new PlainBox(.21,.4,.14);
        PlainBox.Fit fit=box.find(lum,width,h,axes,f,f,width/2,h/2);
        String msg=width+" side="+side+" y="+y+" bg="+background+" variant="+variant+" edges="+box.evidence;
        if(variant==2){if(fit!=null)throw new AssertionError("flat "+msg);negatives++;return;}
        if(fit==null){System.out.println("miss "+msg);return;}
        float[] actual={(float)(-x*c+z*s),-y,(float)(-z*c-x*s)};
        double err=Court.distance(fit.base,actual),ang=Math.toDegrees(Math.acos(Math.min(1,fit.base[3]*c+fit.base[4]*s)));
        worst=Math.max(worst,err);worstYaw=Math.max(worstYaw,ang);
        if(err>.035||ang>2.5)throw new AssertionError(msg+" "+err+" yaw "+ang);
        if(window!=null){
            float[] camera={-actual[0],-actual[1],-actual[2]};
            float[] world={fit.base[0]+camera[0],fit.base[1]+camera[1],fit.base[2]+camera[2]};
            float[] anchor=window.observe(world,new float[]{fit.base[3],0,fit.base[4]},camera,0,0,1000+140L*frame);
            if(anchor!=null){
                if(Court.distance(anchor,new float[3])>.02)throw new AssertionError("drift");
                hasLock=true;
            }
            return;
        }
        hits++;if(box.method.equals("edges"))edges++;if(box.method.equals("wall"))walls++;
    }
    public static void main(String[] args){
        for(int width:new int[]{640,1280})for(int side:new int[]{-1,1})
        for(float y:new float[]{.44f,.62f,.78f})for(int bg:new int[]{222,253,241})
        for(int v=0;v<3;v++)run(width,side,y,1.27f,bg,v);
        System.out.println("Light floor "+hits+"/72 edge path "+edges+" wall path "+walls+" flat rejected "+negatives+"/36 max m "+worst+" deg "+worstYaw);
        if(hits!=72||edges<35||walls<8||negatives!=36)throw new AssertionError();
        for(int side:new int[]{1,-1})for(int bg:new int[]{222,241,253}){
            window=new BoxTrack();hasLock=false;
            for(frame=0;frame<16&&!hasLock;frame++)run(640,side,.56f,.92f,bg,1);
            if(hasLock)locked++;
        }
        System.out.println("16:9 translated camera sequences locked "+locked+"/6");
        if(locked!=6)throw new AssertionError("missed lock");
    }
}
