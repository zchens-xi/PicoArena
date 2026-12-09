using System;
using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    // Flat-shaded hand-authored sweeps. All panels, trim and signal cells are a
    // single skinned submesh with vertex colours; no textures, downloaded model
    // or real equipment. All dimensions are in the existing dummy's local metres.
    internal sealed class RiftRunnerGeometry
    {
        static readonly Color32 Shell=new Color32(219,231,234,255), Snow=new Color32(244,247,233,255),
            Bone=new Color32(161,186,199,255), Recess=new Color32(22,29,49,255), Steel=new Color32(55,72,94,255),
            Coral=new Color32(255,88,75,255), Wine=new Color32(126,38,71,255), Pink=new Color32(245,58,118,255),
            Light=new Color32(187,248,237,255),Void=new Color32(12,18,30,255);
        readonly List<Vector3> v=new List<Vector3>(),norm=new List<Vector3>();
        readonly List<Vector2> uv=new List<Vector2>();
        readonly List<Color32> cols=new List<Color32>();readonly List<int> idx=new List<int>();
        readonly List<BoneWeight> weight=new List<BoneWeight>();
        int bone;float emit,step; Vector3 travel; readonly List<Vector3> deltas=new List<Vector3>();
        static Vector3 P(float x,float y,float z)=>new Vector3(x,y,z);
        static Vector2 Q(float x,float y)=>new Vector2(x,y);
        public void Attach(int b){bone=b;Tone(0);}
        void Tone(float value,float order=0){emit=value;step=order;}
        void Face(Color32 c,params Vector3[] p){
            int n=v.Count;var normal=Vector3.Cross(p[1]-p[0],p[2]-p[0]).normalized;
            foreach(var t in p){v.Add(t);deltas.Add(travel);cols.Add(c);uv.Add(Q(emit,step));norm.Add(normal);weight.Add(new BoneWeight{boneIndex0=bone,weight0=1});}
            for(int k=1;k+1<p.Length;k++){idx.Add(n);idx.Add(n+k);idx.Add(n+k+1);}
        }
        // Positive Z is the player-facing edge. Clockwise cut patterns are supported too.
        void Plate(Vector3 c,float w,float h,float depth,Color32 front,Color32 bevel,Color32 wall,params Vector2[] profile){
            var p=new Vector3[profile.Length];var q=new Vector3[p.Length];var back=new Vector3[p.Length];
            for(int k=0;k<p.Length;k++){
                var z=profile[k]; p[k]=c+P(z.x*w*.88f,z.y*h*.88f,depth*.5f);
                q[k]=c+P(z.x*w,z.y*h,depth*.22f);back[k]=c+P(z.x*w*.91f,z.y*h*.91f,-depth*.5f);
            }
            Face(front,p);
            var rear=(Vector3[])back.Clone();Array.Reverse(rear);Face(wall,rear);
            for(int k=0;k<p.Length;k++){int j=(k+1)%p.Length;
                Face(k%3==0?front:bevel,p[k],q[k],q[j],p[j]);
                Face(k%2==0?wall:bevel,q[k],back[k],back[j],q[j]);
            }
        }
        static readonly Vector2[] Kite={new Vector2(-.85f,.72f),new Vector2(-1,.05f),new Vector2(-.49f,-.62f),new Vector2(.03f,-1),new Vector2(.77f,-.41f),new Vector2(1,.31f),new Vector2(.66f,.89f)};
        static readonly Vector2[] Pulse={new Vector2(-1,.36f),new Vector2(-.72f,-.46f),new Vector2(.69f,-.42f),new Vector2(1,.38f),new Vector2(.35f,.62f),new Vector2(-.41f,.65f)};
        static readonly Vector2[] Crest={new Vector2(-1,.75f),new Vector2(-.66f,-.55f),new Vector2(.03f,-1),new Vector2(.80f,-.19f),new Vector2(1,.71f),new Vector2(.31f,.44f),new Vector2(-.30f,.49f)};
        static readonly Vector2[] Chisel={new Vector2(-1,.54f),new Vector2(-.52f,-1),new Vector2(.44f,-.58f),new Vector2(1,.82f),new Vector2(.11f,.82f)};
        void Sweep(Vector3 a,Vector3 b,float rx,float rz,Color32 primary,Color32 secondary,Color32 edge){
            var axis=(b-a).normalized;var x=Vector3.Cross(axis,Vector3.forward).normalized;if(x.sqrMagnitude<.6f)x=Vector3.right;
            var z=Vector3.Cross(x,axis).normalized;if(Vector3.Dot(z,Vector3.forward)<0)z=-z;
            float[] ts={0,.19f,.68f,1f},size={.59f,1f,.92f,.53f};var r=new Vector3[4,8];
            for(int j=0;j<4;j++)for(int i=0;i<8;i++){float u=(i+.5f)*Mathf.PI*.25f;
                r[j,i]=Vector3.Lerp(a,b,ts[j])+size[j]*(x*(Mathf.Cos(u)*rx)+z*(Mathf.Sin(u)*rz));}
            for(int j=0;j<3;j++)for(int i=0;i<8;i++){int n=(i+1)%8;
                var c=j==0?edge:(i==0||i==1?primary:i==2||i==7?secondary:edge);
                Face(c,r[j,i],r[j,n],r[j+1,n],r[j+1,i]);}
            for(int j=0;j<2;j++){int row=j==0?0:3;var cap=new Vector3[8];for(int i=0;i<8;i++)cap[i]=r[row,j==0?7-i:i];Face(edge,cap);}
        }
        void Arc(Vector3 center,float radius,float inner,float d,float start,float end,int steps,Color32 ca,Color32 cb,bool marked){
            for(int k=0;k<steps;k++){float a=Mathf.Lerp(start,end,(float)k/steps)*Mathf.Deg2Rad,b=Mathf.Lerp(start,end,(float)(k+1)/steps)*Mathf.Deg2Rad;
                Vector3 At(float f,float r,float z)=>center+P(Mathf.Cos(f)*r,Mathf.Sin(f)*r,z);
                Vector3 p=At(a,radius,d),q=At(b,radius,d),u=At(b,inner,d),t=At(a,inner,d);
                Tone(marked?1:0,(float)k/steps);Face(k%4==0?cb:ca,p,q,u,t);Tone(0);
                Face(cb,p,At(a,radius,-d),At(b,radius,-d),q);Face(Recess,t,u,At(b,inner,-d),At(a,inner,-d));
                Face(Steel,At(a,radius,-d),At(a,inner,-d),At(b,inner,-d),At(b,radius,-d));
                if(k==0)Face(cb,t,At(a,inner,-d),At(a,radius,-d),p);
                if(k+1==steps)Face(cb,q,At(b,radius,-d),At(b,inner,-d),u);
            }
        }
        public void Head(int joint){
            Attach(joint);
            // A broken high-density ceramic halo floats around a narrow, faceless sport mask.
            var c=P(0,1.485f,.015f);
            Arc(c,.273f,.227f,.037f,28,154,8,Coral,Pink,true);
            Arc(c,.273f,.227f,.037f,183,300,7,Shell,Bone,false);
            Arc(c,.271f,.228f,.037f,318,349,2,Coral,Wine,true);
            Plate(P(0,1.472f,.046f),.161f,.170f,.205f,Steel,Recess,Void,Kite);
            Plate(P(.002f,1.506f,.159f),.155f,.057f,.039f,Void,Steel,Recess,Pulse);
            Tone(1);Plate(P(-.030f,1.514f,.189f),.103f,.010f,.008f,Light,Light,Steel,Pulse);Tone(0);
            Plate(P(.064f,1.416f,.160f),.040f,.069f,.047f,Shell,Bone,Steel,Chisel);
            // Helmet visor is a sculpted brow and cheek, not painted eyes.
            Plate(P(-.047f,1.550f,.105f),.110f,.039f,.092f,Recess,Steel,Void,Chisel);
            Plate(P(-.081f,1.452f,.158f),.036f,.065f,.028f,Bone,Steel,Recess,Chisel);
            Arc(P(0,1.485f,.034f),.215f,.209f,.009f,35,128,6,Bone,Steel,false);
            for(int k=0;k<3;k++){
                float a=(47+k*38)*Mathf.Deg2Rad; var n=P(Mathf.Cos(a),Mathf.Sin(a),0);
                // Three signal shutters rise apart on a real geometric blend shape.
                travel=n*.080f+Vector3.forward*.014f;Tone(1,k*.35f);
                Plate(c+n*.248f+P(0,0,-.016f),.023f,.043f,.038f,Coral,Wine,Steel,Chisel);
                travel=Vector3.zero;Tone(0);
            }
        }
        public void Torso(int joint){
            Attach(joint);
            Plate(P(0,1.057f,0),.225f,.227f,.265f,Steel,Recess,Void,Kite);
            Plate(P(0,1.192f,.021f),.241f,.125f,.268f,Shell,Bone,Recess,Crest);
            Plate(P(-.124f,1.107f,.158f),.103f,.112f,.073f,Snow,Bone,Recess,Chisel);
            Plate(P(.140f,1.086f,.141f),.077f,.119f,.068f,Coral,Wine,Steel,Kite);
            Arc(P(-.005f,1.110f,.187f),.073f,.054f,.012f,10,141,6,Coral,Wine,true);
            Arc(P(-.005f,1.110f,.187f),.073f,.054f,.012f,183,326,6,Pink,Wine,true);
            Tone(1);Plate(P(-.005f,1.107f,.197f),.032f,.040f,.02f,Light,Steel,Recess,Chisel);Tone(0);
            Sweep(P(0,1.15f,-.01f),P(0,1.38f,-.005f),.077f,.070f,Steel,Recess,Void);
            // Chest iris with a dark well: the charge is contained within the ceramic chest.
            Plate(P(-.003f,1.106f,.180f),.065f,.065f,.024f,Void,Steel,Void,Kite);
            for(int k=0;k<3;k++){
                float a=(31+k*120)*Mathf.Deg2Rad;var n=P(Mathf.Cos(a),Mathf.Sin(a),0);
                travel=n*.038f+Vector3.forward*.016f;Tone(1,k*.30f);
                Plate(P(-.004f,1.106f,.203f)+n*.039f,.020f,.029f,.014f,Coral,Light,Steel,Chisel);
                travel=Vector3.zero;Tone(0);
            }
            // Laminated diagonal race stripe and lumbar cage.
            for(int k=0;k<3;k++)Plate(P(-.142f+k*.023f,1.148f+k*.011f,.198f),.008f,.026f,.011f,Steel,Bone,Recess,Chisel);
            Plate(P(0,.993f,.129f),.072f,.032f,.032f,Steel,Bone,Recess,Pulse);
            // The waist is dark elastic ribbing, not another red plate.
            Sweep(P(0,.72f,.00f),P(0,.976f,0),.118f,.119f,Recess,Steel,Void);
            for(int i=0;i<3;i++)Plate(P(0,.791f+i*.052f,.093f),.105f,.025f,.060f,Steel,Bone,Recess,Pulse);
        }
        public void Hip(int joint){Attach(joint);Plate(P(0,.704f,-.008f),.171f,.115f,.210f,Steel,Bone,Recess,Crest);
            Plate(P(0,.717f,.104f),.104f,.045f,.060f,Shell,Bone,Steel,Pulse);}
        public void Arm(int sign,int shoulder,int upper,int lower,Vector3 arm,Vector3 elbow,Vector3 hand){
            Attach(shoulder);float x=sign*.266f;
            // One oversized fin forms the asymmetrical sporting silhouette.
            Plate(P(x,1.177f,0),sign<0?.174f:.122f,sign<0?.126f:.093f,.209f,sign<0?Coral:Shell,sign<0?Wine:Bone,Steel,Chisel);
            Tone(1);Plate(P(x,1.20f,.107f),.078f,.016f,.012f,sign<0?Pink:Light,Bone,Recess,Pulse);Tone(0);
            Plate(P(x+sign*.047f,1.157f,-.002f),sign<0?.132f:.102f,.088f,.210f,Steel,Recess,Void,Kite);
            for(int k=0;k<2;k++)Plate(P(x+sign*(.040f+k*.022f),1.184f+k*.005f,.108f),.007f,.023f,.010f,Shell,Bone,Steel,Chisel);
            Attach(upper);var a=P(sign*.277f,1.105f,.005f);var b=Vector3.Lerp(a,elbow,.94f);
            Sweep(a,b,.071f,.086f,Steel,Bone,Recess);
            var upperMid=Vector3.Lerp(a,b,.41f)+P(0,0,.065f);
            Plate(upperMid,.055f,.102f,.052f,sign<0?Steel:Bone,sign<0?Recess:Steel,Void,Chisel);
            Attach(lower);var wrist=Vector3.Lerp(elbow,hand,.78f);Sweep(elbow,hand,.059f,.060f,Recess,Steel,Void);
            Plate(elbow+P(0,0,.028f),.070f,.064f,.094f,Steel,Bone,Recess,Kite);
            var br=Vector3.Lerp(elbow,hand,.30f);Sweep(br,wrist,.092f,.102f,sign<0?Shell:Coral,sign<0?Bone:Wine,Steel);
            Plate(wrist+P(0,.025f,.043f),.060f,.090f,.071f,Shell,Bone,Recess,Chisel);
            var palm=Vector3.Lerp(elbow,hand,.94f);Plate(palm,.065f,.075f,.100f,Recess,Steel,Void,Kite);
            Plate(palm+P(0,.012f,.048f),.051f,.037f,.022f,Steel,Bone,Void,Pulse);
            for(int k=0;k<3;k++)Plate(palm+P(-.027f+k*.024f,-.036f,.041f),.010f,.023f,.029f,Bone,Steel,Recess,Chisel);
        }
        public void Leg(int sign,int upper,int lower,int foot,Vector3 knee,Vector3 ankle){
            Attach(upper);var hip=P(sign*.121f,.70f,-.012f);
            Sweep(hip,knee,.090f,.104f,Shell,Bone,Steel);
            Attach(lower);Sweep(knee,ankle+P(0,.012f,0),.072f,.088f,Steel,Recess,Void);
            Plate(knee+P(0,.011f,.076f),.077f,.083f,.100f,Coral,Wine,Recess,Kite);
            var shin=Vector3.Lerp(knee,ankle,.55f)+P(0,0,.048f);
            Plate(shin,.063f,.124f,.080f,Shell,Bone,Steel,Chisel);
            Attach(foot);var shoe=P(ankle.x,.068f,ankle.z+.066f);
            Sweep(shoe+P(0,.028f,-.11f),shoe+P(0,-.013f,.103f),.082f,.060f,Shell,Bone,Recess);
            Plate(shoe+P(0,-.025f,.077f),.072f,.023f,.11f,Coral,Wine,Recess,Pulse);
        }
        public Mesh Finish(Matrix4x4[] binds){
            var m=new Mesh{name="ARC-03 / Rift Runner / single ceramic skin"};m.SetVertices(v);m.SetNormals(norm);m.SetColors(cols);m.SetUVs(0,uv);
            m.SetTriangles(idx,0);m.boneWeights=weight.ToArray();m.bindposes=binds;m.AddBlendShapeFrame("Signal shutters / open",100f,deltas.ToArray(),null,null);m.RecalculateBounds();return m;}
    }
}
