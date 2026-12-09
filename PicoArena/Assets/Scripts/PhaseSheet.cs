using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    // All graphic layers have an explicit spatial depth; many vector shapes share one
    // vertex-colour draw per layer. No downloaded logos, textures, fonts or recordings.
    internal sealed class PhaseSheet : MonoBehaviour
    {
        private readonly List<Vector3> vertices = new List<Vector3>();
        private readonly List<int> indices = new List<int>();
        private readonly List<Color32> ink = new List<Color32>();
        private Mesh owned;
        internal void Poly(float z, Color32 a, Color32 b, params Vector2[] q)
        {
            int start=vertices.Count;
            for(int i=0;i<q.Length;i++){
                vertices.Add(new Vector3(q[i].x,q[i].y,z));
                ink.Add(i==0||i==q.Length-1?a:b);
            }
            for(int i=1;i+1<q.Length;i++){indices.Add(start);indices.Add(start+i+1);indices.Add(start+i);}
        }
        private static Vector2 V(float x,float y)=>new Vector2(x,y);
        internal void Strip(float x,float y,float w,float h,float shear,float z, Color32 l,Color32 r)
            => Poly(z,l,r,V(x-w/2-shear/2,y-h/2),V(x+w/2-shear/2,y-h/2),V(x+w/2+shear/2,y+h/2),V(x-w/2+shear/2,y+h/2));
        internal void Line(float x0,float y0,float x1,float y1,float width,float z,Color32 l,Color32 r)
        {
            var p=V(x0,y0);var q=V(x1,y1);var d=(q-p).normalized;var n=new Vector2(-d.y,d.x)*width*.5f;
            Poly(z,l,r,p-n,q-n,q+n,p+n);
        }
        internal void Crest(int team,float x,float y,float size,float z,Color32 inkA,Color32 inkB)
        {
            Vector2 At(float a,float b)=>V(x+a*size,y+b*size);
            if(team==0){
                // Vector: two asynchronous wing vanes. Open triangle reads even in silhouette.
                Poly(z,inkA,inkB,At(-.60f,.35f),At(.43f,.35f),At(.02f,-.04f),At(-.26f,-.04f));
                Poly(z,inkA,inkB,At(-.13f,-.12f),At(.68f,.52f),At(.27f,-.12f),At(-.10f,-.50f));
            }else{
                // Rift: offset opposing arcs and a split core; unrelated to either game's IP.
                for(int j=0;j<2;j++)for(int i=0;i<8;i++){
                    float a=(14+i*18+180*j)*Mathf.Deg2Rad,b=a+18*Mathf.Deg2Rad;
                    Poly(z,inkA,inkB,At(.48f*Mathf.Cos(a),.48f*Mathf.Sin(a)),At(.48f*Mathf.Cos(b),.48f*Mathf.Sin(b)),
                        At(.29f*Mathf.Cos(b),.29f*Mathf.Sin(b)),At(.29f*Mathf.Cos(a),.29f*Mathf.Sin(a)));
                }
                Poly(z,inkA,inkB,At(-.14f,-.34f),At(-.045f,.065f),At(.16f,.34f),At(.06f,-.042f));
            }
        }
        internal void Seal(Material mat)
        {
            owned=new Mesh {name="PHASEBREAK vector layer"};owned.SetVertices(vertices);owned.SetColors(ink);owned.SetTriangles(indices,0);owned.RecalculateBounds();
            gameObject.AddComponent<MeshFilter>().sharedMesh=owned;
            var r=gameObject.AddComponent<MeshRenderer>();r.sharedMaterial=mat;r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;r.receiveShadows=false;
        }
        private void OnDestroy(){if(owned)Destroy(owned);}
    }
}
