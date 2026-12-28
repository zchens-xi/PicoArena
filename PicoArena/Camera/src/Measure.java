package org.picoarena.camera;
import java.util.*;

// Independent of the retail package spec. Recover an upright rectangular solid
// up to scale from gravity and the six outline vertices. Resolve scale from
// multiple camera centres in AR metres. Compare to the depth-derived base plane.
final class Measure {
    static final class View {
        float[] poly;
        double x,z,wide,longer,high,score,fy,cx,cy,cz,depthY;
        double dx(double y){return cx+(cy-y)*x;}
        double dz(double y){return cz+(cy-y)*z;}
    }
    static double dist(double[] a,double[] b){return Math.hypot(a[0]-b[0],a[1]-b[1]);}
    static double dot(double[] a,double[] b){return a[0]*b[0]+a[1]*b[1];}
    static View shape(float[] poly,float[] pos,float[][] axes,float fx,float fy,float cx,float cy){
        double[][] pts=new double[6][2];
        for(int i=0;i<6;i++){
            double u=(poly[2*i]-cx)/fx,v=(poly[2*i+1]-cy)/fy;
            double q=-(axes[0][1]*u+axes[1][1]*v+axes[2][1]);
            if(q<.14)return null;
            for(int j=0;j<2;j++)pts[i][j]=(axes[0][2*j]*u+axes[1][2*j]*v+axes[2][2*j])/q;
        }
        View best=null;
        for(int i=0;i<6;i++){
            double[][] b={pts[i],pts[(i+1)%6],pts[(i+2)%6]};
            double[][] t={pts[(i+5)%6],pts[(i+4)%6],pts[(i+3)%6]};
            double[] far={b[0][0]+b[2][0]-b[1][0],b[0][1]+b[2][1]-b[1][1]};
            double ratio=(dot(t[0],b[0])+dot(t[1],far)+dot(t[2],b[2]))/
                        (dot(t[0],t[0])+dot(t[1],t[1])+dot(t[2],t[2]));
            if(!(ratio>.35&&ratio<.95))continue;
            double e=0;
            for(int j=0;j<3;j++){
                double[] p=j==1?far:b[j];
                e=Math.max(e,Math.hypot(p[0]-ratio*t[j][0],p[1]-ratio*t[j][1]));
            }
            double l=dist(b[0],b[1]),r=dist(b[1],b[2]);
            double angle=Math.abs(l*l+r*r-Math.pow(dist(b[0],b[2]),2))/(2*l*r);
            double w=Math.min(l,r),d=Math.max(l,r);
            if(!(angle<.14&&e/w<.12&&w/d>.34&&w/d<.84&&(1-ratio)/w>.25&&(1-ratio)/w<1.02))continue;
            double score=e/w+angle*.45;
            if(best!=null&&score>=best.score)continue;
            best=new View();best.poly=poly;best.score=score;
            best.cx=pos[0];best.cy=pos[1];best.cz=pos[2];
            best.x=(b[0][0]+b[2][0])/2;best.z=(b[0][1]+b[2][1])/2;
            best.wide=w;best.longer=d;best.high=1-ratio;
        }
        return best;
    }
    final PlainBox seg=new PlainBox(0,0,0);
    final ArrayList<View> views=new ArrayList<>();
    int frames,outlineCount,depthCount,accepted;
    double span,spread;
    double[] result;
    double depthHeight;
    View last;
    float[] candidate;
    long lastTime;
    View find(byte[] lum,int w,int h,float[] pos,float[][] axes,float fx,float fy,float cx,float cy){
        seg.init(w,h);
        int c=lum[(h/2)*w+w/2]&255;
        View best=null;frames++;
        boolean has=false;candidate=null;
        for(int cut:new int[]{c-12,c-31,c-55,c-78,c-103,c-130,95,65}){
            if(cut<38||cut>c)continue;
            float[] p=seg.silhouette(lum,w,cut);
            if(p==null)continue;
            if(!has)candidate=p;has=true;View v=shape(p,pos,axes,fx,fy,cx,cy);
            if(v!=null&&(best==null||v.score<best.score))best=v;
        }
        if(has)outlineCount++;
        last=best;return best;
    }
    static double median(double[] x,int n){Arrays.sort(x,0,n);return x[n/2];}
    static double estimateY(View a,View b){
        double u=a.x-b.x,v=a.z-b.z;
        double n=u*u+v*v;
        if(n<.016)return Double.NaN;
        return ((a.dx(0)-b.dx(0))*u+(a.dz(0)-b.dz(0))*v)/n;
    }
    void add(View v,long now,double depthTop){
        if(v==null||result!=null)return;
        if(now-lastTime>3500)views.clear();
        lastTime=now;
        v.depthY=depthTop;
        if(Double.isFinite(depthTop))depthCount++;
        if(!views.isEmpty()){
            View a=views.get(views.size()-1);
            if(Math.hypot(a.cx-v.cx,a.cz-v.cz)<.009&&Math.abs(a.cy-v.cy)<.009)return;
        }
        views.add(v);if(views.size()>80)views.remove(0);
        int n=views.size(),k=0;
        double[] candidates=new double[n*n];span=0;
        for(View a:views)for(View b:views){
            double base=Math.hypot(a.cx-b.cx,a.cz-b.cz);
            span=Math.max(span,base);
            if(base<.095)continue;
            double y=estimateY(a,b);
            if(!(a.cy-y>.19&&a.cy-y<1.8&&b.cy-y>.19&&b.cy-y<1.8))continue;
            if(Math.hypot(a.dx(y)-b.dx(y),a.dz(y)-b.dz(y))<.025)candidates[k++]=y;
        }
        if(k<16||n<9||span<.18)return;
        double y=median(candidates,k);
        double[] x=new double[n],z=new double[n];
        for(int j=0;j<n;j++){x[j]=views.get(j).dx(y);z[j]=views.get(j).dz(y);}
        double mx=median(x,n),mz=median(z,n);
        double[][] sizes=new double[3][n];double[] depths=new double[n];int m=0,nd=0;
        for(View a:views){
            if(Math.hypot(a.dx(y)-mx,a.dz(y)-mz)>.022)continue;
            double r=a.cy-y;
            sizes[0][m]=a.wide*r;sizes[1][m]=a.longer*r;sizes[2][m]=a.high*r;m++;
            if(Double.isFinite(a.depthY))depths[nd++]=a.depthY-y;
        }
        accepted=m;if(m<8||m<n*.65)return;
        double[] sz=new double[3];spread=0;
        for(int j=0;j<3;j++){
            sz[j]=median(sizes[j],m);
            spread=Math.max(spread,sizes[j][m*3/4]-sizes[j][m/4]);
        }
        if(nd>=3)depthHeight=median(depths,nd);
        if(spread>.022||!(sz[0]>.1&&sz[1]<.8&&sz[2]>.05&&sz[2]<sz[0]))return;
        if(nd>=3 && Math.abs(depthHeight-sz[2])>.085)return;
        result=sz;
    }
}
