package org.picoarena.camera;

// Coordinates in the physical camera's image, vertical axis supplied by ARCore.
// The centre depth fixes the scale. Four taps recover three perpendicular edges.
final class CornerMeasure {
    final double fx,fy,cx,cy,drop;
    final float[][] axes;
    final float[] uv=new float[8];
    int count;
    double[] size;
    String error="";
    CornerMeasure(float[][] axes,float fx,float fy,float cx,float cy,double drop){
        this.fx=fx;this.fy=fy;this.cx=cx;this.cy=cy;this.axes=axes;this.drop=drop;
    }
    double[] ray(double u,double v){
        double[] d=new double[3];
        for(int j=0;j<3;j++)d[j]=axes[2][j]+(u-cx)/fx*axes[0][j]+(v-cy)/fy*axes[1][j];
        return d;
    }
    double[] top(double u,double v){
        double[] d=ray(u,v);
        if(d[1]>-.09)return null;
        return new double[]{-drop*d[0]/d[1],-drop*d[2]/d[1]};
    }
    void undo(){
        if(count>0)count--;
        error="";size=null;
    }
    void add(float u,float v){
        if(count==4)return;
        error="";
        double[] p=top(u,v);
        if(p==null){error="该点太靠近地平线，请俯拍";return;}
        double[] a=top(uv[0],uv[1]);
        if(count==1||count==2){
            double dist=Measure.dist(a,p);
            if(!(dist>.09&&dist<.85)){error="边长异常，请点相邻顶角";return;}
            if(count==2){
                double[] b=top(uv[2],uv[3]);
                double len=Measure.dist(a,b);
                double cosine=((b[0]-a[0])*(p[0]-a[0])+(b[1]-a[1])*(p[1]-a[1]))/(len*dist);
                if(Math.abs(cosine)>.22){error="夹角不对，请沿 1 号点另一条边点选";return;}
            }
        }else if(count==3){
            double[] b=top(uv[2],uv[3]),c=top(uv[4],uv[5]);
            double len1=Measure.dist(a,b),len2=Measure.dist(a,c);
            double[] bottom=ray(u,v);
            double denom=bottom[0]*bottom[0]+bottom[2]*bottom[2];
            double k=(a[0]*bottom[0]+a[1]*bottom[2])/denom;
            double gap=Math.hypot(a[0]-bottom[0]*k,a[1]-bottom[2]*k);
            double h=-bottom[1]*k-drop;
            if(!(k>.1&&denom>.025&&gap<.025&&h>.035&&h<Math.min(len1,len2))){
                error="请点 1 号角正下方与桌面相接的底角";return;
            }
            size=new double[]{Math.min(len1,len2),Math.max(len1,len2),h};
        }
        uv[count*2]=u;uv[count*2+1]=v;count++;
    }
}
