package org.picoarena.camera;

import java.util.Arrays;

/**
 * Fit an upright cuboid viewed from the blue end. No learned features or
 * fiducials. The three visible faces have a common convex six-vertex outline.
 * The two yaw solutions separated by pi are resolved by the operator's side.
 */
final class PlainBox {
    private final double width,depth,height;
    private byte[] visited;
    private int[] queue, left,right;
    private int scale, w,h;
    private int[] gray,grad;
    float[] preview;
    int evidence;
    String method="";
    private static final int[] START={0,1,2,3,0,1,2,4,5},END={1,2,3,0,4,5,6,5,6};
    private final double[] normal=new double[30], row=new double[6];
    static final class Fit {
        final float[] base;
        final float[] hull;
        final double rms;
        Fit(float[] base,float[] hull,double e){this.base=base;this.hull=hull;rms=e;}
    }
    PlainBox(double width,double depth,double height){
        this.width=width;this.depth=depth;this.height=height;
    }

    // Threshold at several levels. Only the component under the centre reticle
    // can be selected. Reject partial objects touching a border.
    private float[] outline(byte[] lum,int stride,int threshold){
        Arrays.fill(visited,(byte)0);
        Arrays.fill(left,w);Arrays.fill(right,-1);
        int start=(h/2)*w+w/2;
        if((lum[(h/2)*scale*stride+w/2*scale]&255)<threshold)return null;
        int n=1;queue[0]=start;visited[start]=1;
        for(int j=0;j<n;j++){
            int k=queue[j],x=k%w,y=k/w;
            if(x<2||y<2||x>=w-2||y>=h-2||n>w*h*.73)return null;
            left[y]=Math.min(left[y],x);right[y]=Math.max(right[y],x);
            for(int dir=0;dir<4;dir++){
                int m=k+(dir==0?1:dir==1?-1:dir==2?w:-w);
                if(visited[m]!=0)continue;
                visited[m]=1;
                if((lum[((m/w)*stride+m%w)*scale]&255)>=threshold)queue[n++]=m;
            }
        }
        if(n<Math.max(1600,w*h*.028))return null;
        return hull(n,6);
    }
    private float[] hull(int n,int count){
        // Monotone hull over the two extreme pixels in each scanline.
        int[] points=new int[2*h+2];int size=0;
        for(int side=0;side<2;side++){
            int bottom=size;
            for(int j=0;j<h;j++){
                int y=side==0?j:h-1-j;
                if(right[y]<0)continue;
                int k=y*w+(side==0?left[y]:right[y]);
                while(size>=bottom+2&&cross(points[size-2],points[size-1],k)>=0)size--;
                points[size++]=k;
            }
        }
        while(size>count){
            int pos=0;double best=Double.MAX_VALUE;
            for(int i=0;i<size;i++){
                int a=points[(i+size-1)%size],b=points[i],c=points[(i+1)%size];
                double d=Math.abs(cross(a,b,c))/Math.max(1.,Math.hypot(a%w-c%w,a/w-c/w));
                if(d<best){best=d;pos=i;}
            }
            if(best>Math.max(3.0,Math.sqrt(n)*.027))return null;
            System.arraycopy(points,pos+1,points,pos,size-pos-1);size--;
        }
        if(size<count)return null;
        float[] polygon=new float[count*2];double area=0;
        for(int i=0;i<count;i++){
            int a=points[i],b=points[(i+1)%count];
            if(Math.hypot(a%w-b%w,a/w-b/w)<Math.max(9,Math.sqrt(n)*.075))return null;
            area+=cross(0,a,b);
            polygon[2*i]=(a%w)*scale;
            polygon[2*i+1]=(a/w)*scale;
        }
        if(Math.abs(Math.abs(area)*.5/n-1)>(count==4?.22:.095))return null;
        return polygon;
    }
    void init(int widthPx,int heightPx){
        scale=Math.max(1,(widthPx+959)/960);
        w=widthPx/scale;h=heightPx/scale;
        if(visited==null||visited.length!=w*h||left.length!=h){
            visited=new byte[w*h];queue=new int[w*h];left=new int[h];right=new int[h];
        }
    }
    float[] silhouette(byte[] pixels,int stride,int value){return outline(pixels,stride,value);}
    private int cross(int a,int b,int c){
        return (b%w-a%w)*(c/w-a/w)-(c%w-a%w)*(b/w-a/w);
    }
    // For each pixel, (right - u*forward) and (down - v*forward)
    // are perpendicular to its viewing ray. Solve translation and planar
    // rotation by linear least squares, then refit translation at unit scale.
    private boolean solve(int dimensions){
        for(int j=0;j<dimensions;j++){
            int pivot=j;
            for(int i=j+1;i<dimensions;i++)if(Math.abs(normal[i*6+j])>Math.abs(normal[pivot*6+j]))pivot=i;
            if(Math.abs(normal[6*pivot+j])<1e-8)return false;
            for(int k=j;k<6;k++){
                double t=normal[j*6+k];normal[j*6+k]=normal[pivot*6+k];normal[pivot*6+k]=t;
            }
            double d=normal[6*j+j];
            for(int k=j;k<6;k++)normal[6*j+k]/=d;
            for(int i=0;i<dimensions;i++)if(i!=j){
                double f=normal[i*6+j];
                for(int k=j;k<6;k++)normal[i*6+k]-=f*normal[j*6+k];
            }
        }
        return true;
    }
    private Fit candidate(float[] poly,int first,int order,int side,float[][] axes,
                          double fx,double fy,double cx,double cy){
        double half=width*.5*side,deep=depth*.5;
        double[] xs={-half,half,half,half,-half,-half};
        double[] zs={-deep,-deep,deep,deep,deep,-deep};
        double a=0,b=0;
        for(int dim=5;dim>=3;dim-=2){
            Arrays.fill(normal,0);
            for(int i=0;i<6;i++)for(int axis=0;axis<2;axis++){
                int p=(first+order*i+6)%6;
                double uv=(poly[2*p+axis]-(axis==0?cx:cy))/(axis==0?fx:fy);
                for(int k=0;k<3;k++)row[k]=axes[axis][k]-uv*axes[2][k];
                row[3]=row[0]*xs[i]-row[2]*zs[i];
                row[4]=row[2]*xs[i]+row[0]*zs[i];
                row[5]=-(i<3?0:height)*row[1]-(dim==3?a*row[3]+b*row[4]:0);
                for(int k=0;k<dim;k++)for(int l=0;l<6;l++)normal[k*6+l]+=row[k]*row[l];
            }
            if(!solve(dim))return null;
            if(dim==5){
                double norm=Math.hypot(normal[23],normal[29]);
                if(!(norm>.87&&norm<1.13))return null;
                a=normal[23]/norm;b=normal[29]/norm;
            }
        }
        double x=normal[5],y=normal[11],z=normal[17];
        double cameraRight=-x*a-z*b, cameraFront=-x*b+z*a;
        if(!(-y>height+.05 && -y<3 && cameraRight*side>width*.5+.015 &&
             cameraFront<-depth*.5-.03 && Math.abs(cameraRight)<-cameraFront*1.7))return null;
        double sum=0;
        for(int i=0;i<6;i++){
            double X=x+xs[i]*a+zs[i]*b,Y=y+(i<3?0:height),Z=z+xs[i]*b-zs[i]*a;
            double dist=axes[2][0]*X+axes[2][1]*Y+axes[2][2]*Z;
            if(!(dist>.1&&dist<4))return null;
            for(int k=0;k<2;k++){
                double value=(axes[k][0]*X+axes[k][1]*Y+axes[k][2]*Z)/dist;
                double diff=(k==0?cx+fx*value:cy+fy*value)-poly[2*((first+i*order+6)%6)+k];
                sum+=diff*diff;
            }
        }
        double rms=Math.sqrt(sum/6);
        return rms<=Math.max(2.75,fx*.0045)?new Fit(new float[]{(float)x,(float)y,(float)z,(float)a,(float)b},poly,rms):null;
    }
    Fit find(byte[] lum,int widthPx,int heightPx,float[][] axes,float fx,float fy,float cx,float cy){
        init(widthPx,heightPx);
        preview=null;evidence=0;method="";
        Fit best=null;
        java.util.ArrayList<Fit> fits=new java.util.ArrayList<>();
        int center=lum[(heightPx/2)*widthPx+widthPx/2]&255;
        for(int cutoff:new int[]{center-15,center-45,center-80,center-115,110,68}){
            if(cutoff<42||cutoff>center)continue;
            float[] poly=outline(lum,widthPx,cutoff);
            if(poly==null)continue;
            for(int side=-1;side<=1;side+=2)for(int start=0;start<6;start++)for(int dir=-1;dir<=1;dir+=2){
                Fit f=candidate(poly,start,dir,side,axes,fx,fy,cx,cy);
                if(f==null)continue;
                fits.add(f);
                if(best==null||f.rms<best.rms)best=f;
            }
        }
        // Reject a similar fit to a different face instead of swapping width and depth.
        for(Fit other:fits)
            if(other.rms<best.rms+.8 && best.base[3]*other.base[3]+best.base[4]*other.base[4]<.98)return null;
        if(best!=null){
            method="outline"; evidence=9;
            return best;
        }
        return edges(lum,widthPx,axes,fx,fy,cx,cy);
    }

    // Vertex order: top left-near, nearest, right-far, far (mirrored when
    // observed from the left), followed by the three visible feet.
    float[] project(float[] base,float[][] axes,float fx,float fy,float cx,float cy){
        double a=base[3],b=base[4],u=width*.5*(-base[0]*a-base[2]*b>0?1:-1),v=depth*.5;
        float[] xy=new float[14];
        for(int i=0;i<7;i++){
            int j=i%4;
            double X=(j==0||j==3)?-u:u,Z=j<2?-v:v;
            double x=base[0]+X*a+Z*b,y=base[1]+(i<4?height:0),z=base[2]+X*b-Z*a;
            double d=x*axes[2][0]+y*axes[2][1]+z*axes[2][2];
            if(d<.10)return null;
            xy[2*i]=(float)(cx+fx*(x*axes[0][0]+y*axes[0][1]+z*axes[0][2])/d);
            xy[2*i+1]=(float)(cy+fy*(x*axes[1][0]+y*axes[1][1]+z*axes[1][2])/d);
        }
        return xy;
    }
    static float[] lines(float[] xy){
        if(xy==null)return null;
        float[] v=new float[36];
        for(int i=0;i<9;i++){
            System.arraycopy(xy,2*START[i],v,4*i,2);
            System.arraycopy(xy,2*END[i],v,4*i+2,2);
        }
        return v;
    }
    // Region growing stops at local gradients of either sign. This separates a
    // light lid from both darker walls and an even brighter floor.
    private void gradients(byte[] src,int stride){
        if(gray==null||gray.length!=w*h){gray=new int[w*h];grad=new int[w*h];}
        for(int y=1;y<h-1;y++)for(int x=1;x<w-1;x++){
            int p=(y*stride+x)*scale;
            gray[y*w+x]=((src[p]&255)*4+(src[p-1]&255)+(src[p+1]&255)
                    +(src[p-stride]&255)+(src[p+stride]&255)+4)>>3;
        }
        for(int p=2*w;p<(h-2)*w;p++)
            grad[p]=Math.abs(gray[p-1]-gray[p+1])+Math.abs(gray[p-w]-gray[p+w]);
    }
    private float[] region(int seed,int threshold){
        if(visited[seed]!=0||grad[seed]>=threshold||gray[seed]<85)return null;
        Arrays.fill(left,w);Arrays.fill(right,-1);
        int n=1;queue[0]=seed;visited[seed]=1;
        boolean border=false;
        for(int j=0;j<n;j++){
            int k=queue[j],x=k%w,y=k/w;
            if(x<3||y<3||x>=w-3||y>=h-3){border=true;continue;}
            left[y]=Math.min(left[y],x);right[y]=Math.max(right[y],x);
            for(int dir=0;dir<4;dir++){
                int m=k+(dir==0?1:dir==1?-1:dir==2?w:-w);
                if(visited[m]==0 && grad[m]<threshold){
                    visited[m]=1;queue[n++]=m;
                }
            }
        }
        if(border||n<Math.max(500,w*h*.012)||n>w*h*.55)return null;
        return hull(n,4);
    }
    // Sample perpendicular contrast and refit each long edge by least squares.
    // A split corner, logo or short shadow should have little influence.
    private double[] line(float[] quad,int i){
        int j=(i+1)%4;
        double x=quad[2*i]/scale,y=quad[2*i+1]/scale;
        double dx=quad[2*j]/scale-x,dy=quad[2*j+1]/scale-y;
        double len=Math.hypot(dx,dy),nx=-dy/len,ny=dx/len;
        double sum=0,st=0,sd=0,stt=0,std=0;
        for(int k=0;k<32;k++){
            double t=.1+.8*k/31,u=x+dx*t,v=y+dy*t;
            int max=0;double shift=0;
            for(int d=-5;d<=5;d++){
                int a=(int)Math.round(u+d*nx),b=(int)Math.round(v+d*ny);
                if(a<2||b<2||a>=w-2||b>=h-2)continue;
                int g=grad[b*w+a];
                if(g>max){max=g;shift=d;}
            }
            if(max<5)continue;
            sum++;st+=t;sd+=shift;stt+=t*t;std+=t*shift;
        }
        if(sum<20)return null;
        double slope=(sum*std-st*sd)/(sum*stt-st*st),d=(sd-slope*st)/sum;
        double A=nx-slope*dx/(len*len),B=ny-slope*dy/(len*len);
        return new double[]{A,B,(A*x+B*y+d)*scale};
    }
    private float[] corners(float[] quad){
        double[][] l=new double[4][];
        for(int i=0;i<4;i++)if((l[i]=line(quad,i))==null)return null;
        float[] q=new float[8];
        for(int i=0;i<4;i++){
            double[] a=l[i],b=l[(i+3)%4];
            double det=a[0]*b[1]-a[1]*b[0];
            if(Math.abs(det)<.16)return null;
            q[i*2]=(float)((a[2]*b[1]-a[1]*b[2])/det);
            q[i*2+1]=(float)((a[0]*b[2]-a[2]*b[0])/det);
        }
        return q;
    }
    // Back-project the lid onto a horizontal plane one metre below the lens.
    // Solve the 2D similarity to the known top rectangle. The inverse scale is
    // the actual vertical drop. The blue-side convention fixes the yaw sign.
    private Fit lid(float[] q,float[][] axes,float fx,float fy,float cx,float cy){
        double[] x=new double[4],z=new double[4];
        double mx=0,mz=0;
        for(int i=0;i<4;i++){
            double u=(q[2*i]-cx)/fx,v=(q[2*i+1]-cy)/fy;
            double d=-(axes[0][1]*u+axes[1][1]*v+axes[2][1]);
            if(d<.12)return null;
            x[i]=(axes[0][0]*u+axes[1][0]*v+axes[2][0])/d;
            z[i]=(axes[0][2]*u+axes[1][2]*v+axes[2][2])/d;
            mx+=x[i]/4;mz+=z[i]/4;
        }
        Fit best=null;
        for(int start=0;start<4;start++)for(int dir=-1;dir<=1;dir+=2)for(int side=-1;side<=1;side+=2){
            double a=0,b=0;
            for(int i=0;i<4;i++){
                int j=(start+dir*i+4)%4;
                double X=(i==0||i==3?-.5:.5)*width*side,Z=(i<2?-.5:.5)*depth;
                a+=x[j]*X-z[j]*Z;b+=z[j]*X+x[j]*Z;
            }
            double norm=Math.hypot(a,b),drop=(width*width+depth*depth)/norm;
            if(!(drop>.07&&drop<2.2))continue;
            a/=norm;b/=norm;
            double right=-(mx*a+mz*b)*drop,front=(-mx*b+mz*a)*drop;
            if(right*side<width*.5+.015||front>=-depth*.5-.03||Math.abs(right)>-front*1.7)continue;
            float[] base={(float)(mx*drop),(float)(-drop-height),(float)(mz*drop),(float)a,(float)b};
            float[] xy=project(base,axes,fx,fy,cx,cy);
            if(xy==null)continue;
            double err=0;
            for(int i=0;i<4;i++){
                int j=(start+dir*i+4)%4;
                double dx=q[2*j]-xy[i*2],dy=q[2*j+1]-xy[i*2+1];
                err+=dx*dx+dy*dy;
            }
            err=Math.sqrt(err/4);
            if(err>Math.max(3.2*scale,.006*fx))continue;
            int supported=0,vertical=0,feet=0;
            for(int i=0;i<9;i++){
                if(!supported(xy,i))continue;
                supported++;if(i>=7)feet++;else if(i>=4)vertical++;
            }
            if(supported>evidence){preview=xy;evidence=supported;}
            if(vertical<2||feet<1||supported<7)continue;
            if(best==null||err<best.rms)best=new Fit(base,q,err);
        }
        return best;
    }
    private boolean supported(float[] xy,int edge){
        int i=START[edge]*2,j=END[edge]*2;
        double x=xy[i]/scale,y=xy[i+1]/scale,dx=xy[j]/scale-x,dy=xy[j+1]/scale-y;
        double len=Math.hypot(dx,dy);
        if(len<10)return false;
        int hits=0;
        for(int k=0;k<20;k++){
            double t=.08+k*.84/19;
            for(int d=-3;d<=3;d++){
                int u=(int)Math.round(x+dx*t-d*dy/len),v=(int)Math.round(y+dy*t+d*dx/len);
                if(u<2||v<2||u>=w-2||v>=h-2)continue;
                int p=v*w+u;
                if(Math.abs((gray[p+1]-gray[p-1])*dy-(gray[p+w]-gray[p-w])*dx)>5*len){
                    hits++;break;
                }
            }
        }
        return hits>=12;
    }
    // The top may disappear against a white floor. Recover a vertical face
    // from its two horizontal edges and test the other visible face as well.
    private Fit wall(float[] q,float[][] axes,float fx,float fy,float cx,float cy){
        double[] x=new double[4],z=new double[4];
        for(int i=0;i<4;i++){
            double u=(q[2*i]-cx)/fx,v=(q[2*i+1]-cy)/fy;
            double d=-(axes[0][1]*u+axes[1][1]*v+axes[2][1]);
            if(d<.12)return null;
            x[i]=(axes[0][0]*u+axes[1][0]*v+axes[2][0])/d;
            z[i]=(axes[0][2]*u+axes[1][2]*v+axes[2][2])/d;
        }
        Fit best=null;
        for(int i=0;i<4;i++){
            int j=(i+1)%4,k=(i+2)%4,l=(i+3)%4;
            // i,j at the bottom and l,k immediately above them.
            for(int face=0;face<2;face++){
                double length=face==0?width:depth;
                double lb=Math.hypot(x[j]-x[i],z[j]-z[i]),lt=Math.hypot(x[k]-x[l],z[k]-z[l]);
                double top=length/lt;
                if(!(top>.07&&top<2.2))continue;
                double u=(x[k]-x[l])/lt,v=(z[k]-z[l])/lt;
                if((u*(x[j]-x[i])+v*(z[j]-z[i]))<.985*lb)continue;
                // The lower line may be the lid seam. Use the upper edge to
                // predict the actual feet, then demand evidence at both feet.
                double bottom=top+height;
                double X=(x[k]+x[l])*top/2,Z=(z[k]+z[l])*top/2;
                double obs=length/lb;
                if(Math.abs(obs-bottom)>.09||Math.hypot(X-(x[i]+x[j])*obs/2,Z-(z[i]+z[j])*obs/2)>.045)continue;
                double sign=X*v-Z*u>0?1:-1;
                X+=sign*v*(face==0?depth:width)/2;
                Z-=sign*u*(face==0?depth:width)/2;
                double a=face==0?sign*u:-v,b=face==0?sign*v:u;
                if(X*b-Z*a<0){a=-a;b=-b;}
                double right=-X*a-Z*b,front=-X*b+Z*a;
                if(Math.abs(right)<width*.5+.015||front>=-depth*.5-.03||Math.abs(right)>-front*1.7)continue;
                float[] base={(float)X,(float)-bottom,(float)Z,(float)a,(float)b};
                float[] xy=project(base,axes,fx,fy,cx,cy);
                if(xy==null)continue;
                double err=0;
                for(int id:new int[]{k,l}){
                    int p=face;
                    double d1=Math.hypot(q[2*id]-xy[p*2],q[2*id+1]-xy[2*p+1]);
                    double d2=Math.hypot(q[2*id]-xy[p*2+2],q[2*id+1]-xy[2*p+3]);
                    err+=Math.min(d1*d1,d2*d2);
                }
                err=Math.sqrt(err/2);
                if(err>Math.max(3.2*scale,.006*fx))continue;
                int score=0;
                for(int e:new int[]{0,1,4,5,6,7,8})if(supported(xy,e))score++;
                if(score>evidence){preview=xy;evidence=score;}
                if(score==7&&(best==null||err<best.rms))best=new Fit(base,q,err);
            }
        }
        return best;
    }
    private Fit edges(byte[] lum,int stride,float[][] axes,float fx,float fy,float cx,float cy){
        gradients(lum,stride);
        for(int threshold:new int[]{10,6,18}){
            Arrays.fill(visited,(byte)0);
            for(int seed:new int[]{h/2*w+w/2,(h/2-h/10)*w+w/2,(h/2-h/5)*w+w/2,
                    (h/2+h/12)*w+w/2,(h/2+h/10)*w+w*2/5,(h/2+h/10)*w+w*3/5,
                    (h/2+h/6)*w+w/2,(h/2+h/5)*w+w*9/20,(h/2+h/5)*w+w*11/20,
                    (h/2+h/4)*w+w*9/20,(h/2+h/4)*w+w*11/20,(h/2+h/8)*w+w*7/20,(h/2+h/8)*w+w*13/20}){
                float[] raw=region(seed,threshold);
                if(raw==null)continue;
                float[] q=corners(raw);
                if(q==null)continue;
                Fit fit=lid(q,axes,fx,fy,cx,cy);
                if(fit!=null){method="edges";return fit;}
                fit=wall(q,axes,fx,fy,cx,cy);
                if(fit!=null){method="wall";return fit;}
            }
        }
        return null;
    }
}
