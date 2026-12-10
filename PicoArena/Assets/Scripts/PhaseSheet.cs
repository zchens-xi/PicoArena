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
        private void Facet(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Color32 color)
        {
            int start = vertices.Count;
            vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
            for (int i = 0; i < 4; i++) ink.Add(color);
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
        }

        // A chamfered solid, with front bevel, side walls and a closed back.
        internal void Panel(float x, float y, float z, float width, float height, float depth,
            Color32 face, Color32 trim)
        {
            float w = width * .5f, h = height * .5f;
            float corner = Mathf.Min(h * .42f, .085f);
            float bevel = Mathf.Min(h * .12f, .020f);
            Vector2[] rim = { V(-w + corner, -h), V(w - corner, -h), V(w, -h + corner),
                V(w, h - corner), V(w - corner, h), V(-w + corner, h), V(-w, h - corner), V(-w, -h + corner) };
            Vector3 At(Vector2 v, float inset, float dz) =>
                new Vector3(x + v.x * (1f - inset / w), y + v.y * (1f - inset / h), z + dz);
            Vector2[] front = new Vector2[rim.Length];
            Vector2[] back = new Vector2[rim.Length];
            for (int i = 0; i < rim.Length; i++)
            {
                Vector2 a = rim[i], b = rim[(i + 1) % rim.Length];
                Vector2 edge = (b - a).normalized;
                float light = Mathf.Clamp01(.48f - .38f * edge.x - .23f * edge.y);
                Color32 lip = Color32.Lerp(face, trim, .18f + light * .62f);
                Facet(At(a, bevel, 0), At(b, bevel, 0), At(b, 0, bevel), At(a, 0, bevel), lip);
                Facet(At(a, 0, bevel), At(b, 0, bevel), At(b, 0, depth), At(a, 0, depth),
                    Color32.Lerp(new Color32(12, 19, 29, 255), lip, .16f + .34f * light));
                front[i] = At(a, bevel, 0);
                back[i] = At(a, 0, depth);
            }
            Poly(z, Color32.Lerp(face, trim, .08f), face, front);
            Poly(z + depth, face, face, back);
        }

        internal void Crystal(Vector3 center, float radius, Color32 tint)
        {
            const int faces = 6;
            Quaternion tilt = Quaternion.Euler(10f, 17f, -18f);
            Vector3 Point(float x, float y, float z) => center + tilt * new Vector3(x, y, z) * radius;
            Vector3 top = Point(0, .74f, 0), bottom = Point(0, -.72f, 0);
            for (int i = 0; i < faces; i++)
            {
                float a = i * 2f * Mathf.PI / faces, b = (i + 1) * 2f * Mathf.PI / faces;
                Vector3 pa = Point(.33f * Mathf.Cos(a), -.05f, .33f * Mathf.Sin(a));
                Vector3 pb = Point(.33f * Mathf.Cos(b), -.05f, .33f * Mathf.Sin(b));
                Triangle(pa, pb, top);
                Triangle(pb, pa, bottom);
            }
            void Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (Vector3.Dot(normal, a - center) < 0f) normal = -normal;
                float light = Mathf.Clamp01(Vector3.Dot(normal, new Vector3(-.55f, .58f, -.60f)));
                Color32 color = Color32.Lerp(new Color32(13, 70, 108, 255), tint, light);
                if (light > .76f) color = Color32.Lerp(color, Color.white, (light - .76f) * 2f);
                int start = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
                ink.Add(color); ink.Add(color); ink.Add(color);
                indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            }
        }

        internal void Orbit(Vector3 center, Quaternion tilt, float radius, float thickness, Color32 metal)
        {
            const int segments = 40, sides = 6;
            Vector3 Point(int i, int j)
            {
                float angle = i * (2f * Mathf.PI / segments);
                float cross = j * (2f * Mathf.PI / sides);
                float r = radius + thickness * Mathf.Cos(cross);
                return center + tilt * new Vector3(r * Mathf.Cos(angle), r * Mathf.Sin(angle), thickness * Mathf.Sin(cross));
            }
            Vector3 light = new Vector3(-.4f, .75f, -.65f).normalized;
            for (int i = 0; i < segments; i++)
                for (int j = 0; j < sides; j++)
                {
                    Vector3 a = Point(i, j), b = Point(i + 1, j), c = Point(i + 1, j + 1);
                    float shade = Mathf.Clamp01(Vector3.Dot(Vector3.Cross(b - a, c - a).normalized, light));
                    Facet(a, b, c, Point(i, j + 1), Color32.Lerp(
                        Color32.Lerp(new Color32(12, 20, 28, 255), metal, .36f), metal, shade));
                }
        }

        internal void Line(float x0,float y0,float x1,float y1,float width,float z,Color32 l,Color32 r)
        {
            var p=V(x0,y0);var q=V(x1,y1);var d=(q-p).normalized;var n=new Vector2(-d.y,d.x)*width*.5f;
            Poly(z,l,r,p-n,q-n,q+n,p+n);
        }
        internal void Crest(int team,float x,float y,float size,float z,Color32 inkA,Color32 inkB)
        {
            int firstVertex = vertices.Count;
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

            // Shade the entire crest in one coordinate system. Vertices on adjoining
            // arc segments must carry the same colour or each seam reads as a highlight.
            for (int i = firstVertex; i < vertices.Count; i++)
            {
                Vector3 point = vertices[i];
                float ramp = .5f + ((point.x - x) - .35f * (point.y - y)) / (1.25f * size);
                ink[i] = Color32.Lerp(inkA, inkB, ramp);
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
