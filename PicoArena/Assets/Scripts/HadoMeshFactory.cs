using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    internal static class HadoMeshFactory
    {
        private struct LoftRing
        {
            internal float Y;
            internal float ScaleX;
            internal float ScaleZ;
            internal float OffsetZ;
        }

        internal static Mesh CreateChamferedChestMesh()
        {
            // Unit-normalized [-0.5..0.5] sculpted sci-fi chest cuirass
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 0.72f, ScaleZ = 0.70f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.22f, ScaleX = 0.86f, ScaleZ = 0.88f, OffsetZ = 0.03f },
                new LoftRing { Y =  0.14f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.06f },
                new LoftRing { Y =  0.38f, ScaleX = 0.96f, ScaleZ = 0.90f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.50f, ScaleX = 0.76f, ScaleZ = 0.74f, OffsetZ = -0.01f }
            };
            return BuildOctagonLoft("HADO Chest Cuirass", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateReactorCoreMesh()
        {
            // Faceted octagonal double-beveled reactor gem, unit diameter ~1.0
            var verts = new List<Vector3>(160);
            var uvs = new List<Vector2>(160);
            var tris = new List<int>(240);

            const int sides = 8;
            Vector3 frontCenter = new Vector3(0f, 0f, 0.50f);
            Vector3 backCenter = new Vector3(0f, 0f, -0.50f);
            var frontRing = new Vector3[sides];
            var midRing = new Vector3[sides];
            var backRing = new Vector3[sides];

            for (int i = 0; i < sides; i++)
            {
                float a = (i + 0.5f) * (Mathf.PI * 2f / sides);
                float c = Mathf.Cos(a);
                float s = Mathf.Sin(a);
                frontRing[i] = new Vector3(c * 0.34f, s * 0.34f, 0.34f);
                midRing[i] = new Vector3(c * 0.50f, s * 0.50f, 0f);
                backRing[i] = new Vector3(c * 0.34f, s * 0.34f, -0.34f);
            }

            for (int i = 0; i < sides; i++)
            {
                int n = (i + 1) % sides;
                AddFacetTri(verts, uvs, tris, frontCenter, frontRing[i], frontRing[n]);
                AddFacetQuad(verts, uvs, tris, frontRing[n], frontRing[i], midRing[i], midRing[n]);
                AddFacetQuad(verts, uvs, tris, midRing[n], midRing[i], backRing[i], backRing[n]);
                AddFacetTri(verts, uvs, tris, backCenter, backRing[n], backRing[i]);
            }

            return FinalizeFacetedMesh("HADO Reactor Core", verts, uvs, tris);
        }

        internal static Mesh CreateHelmetMesh()
        {
            // Swept angular sci-fi helmet [-0.5..0.5]
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 0.68f, ScaleZ = 0.72f, OffsetZ = 0.04f },
                new LoftRing { Y = -0.22f, ScaleX = 0.88f, ScaleZ = 0.92f, OffsetZ = 0.05f },
                new LoftRing { Y =  0.08f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.34f, ScaleX = 0.90f, ScaleZ = 0.96f, OffsetZ = -0.04f },
                new LoftRing { Y =  0.50f, ScaleX = 0.62f, ScaleZ = 0.80f, OffsetZ = -0.08f }
            };
            return BuildOctagonLoft("HADO Cyber Helmet", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateVisorMesh()
        {
            // Wrap-around V-shaped cyber visor [-0.5..0.5]
            var verts = new List<Vector3>(120);
            var uvs = new List<Vector2>(120);
            var tris = new List<int>(180);

            Vector3[] front =
            {
                new Vector3(-0.50f,  0.35f, -0.35f),
                new Vector3(-0.26f,  0.22f,  0.24f),
                new Vector3( 0.00f,  0.08f,  0.50f),
                new Vector3( 0.26f,  0.22f,  0.24f),
                new Vector3( 0.50f,  0.35f, -0.35f)
            };
            Vector3[] bottom =
            {
                new Vector3(-0.48f, -0.15f, -0.35f),
                new Vector3(-0.24f, -0.32f,  0.22f),
                new Vector3( 0.00f, -0.50f,  0.46f),
                new Vector3( 0.24f, -0.32f,  0.22f),
                new Vector3( 0.48f, -0.15f, -0.35f)
            };
            Vector3[] backTop =
            {
                new Vector3(-0.42f,  0.35f, -0.48f),
                new Vector3(-0.20f,  0.22f,  0.06f),
                new Vector3( 0.00f,  0.08f,  0.30f),
                new Vector3( 0.20f,  0.22f,  0.06f),
                new Vector3( 0.42f,  0.35f, -0.48f)
            };
            Vector3[] backBot =
            {
                new Vector3(-0.40f, -0.15f, -0.48f),
                new Vector3(-0.18f, -0.32f,  0.04f),
                new Vector3( 0.00f, -0.50f,  0.26f),
                new Vector3( 0.18f, -0.32f,  0.04f),
                new Vector3( 0.40f, -0.15f, -0.48f)
            };

            for (int i = 0; i < 4; i++)
            {
                AddFacetQuad(verts, uvs, tris, front[i], bottom[i], bottom[i + 1], front[i + 1]);
                AddFacetQuad(verts, uvs, tris, backTop[i], front[i], front[i + 1], backTop[i + 1]);
                AddFacetQuad(verts, uvs, tris, bottom[i], backBot[i], backBot[i + 1], bottom[i + 1]);
                AddFacetQuad(verts, uvs, tris, backTop[i], backTop[i + 1], backBot[i + 1], backBot[i]);
            }
            AddFacetQuad(verts, uvs, tris, backTop[0], backBot[0], bottom[0], front[0]);
            AddFacetQuad(verts, uvs, tris, front[4], bottom[4], backBot[4], backTop[4]);

            return FinalizeFacetedMesh("HADO Cyber Visor", verts, uvs, tris);
        }

        internal static Mesh CreateDorsalCrestMesh()
        {
            // Swept blade fin [-0.5..0.5]
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.00f },
                new LoftRing { Y =  0.05f, ScaleX = 0.72f, ScaleZ = 0.90f, OffsetZ = -0.06f },
                new LoftRing { Y =  0.50f, ScaleX = 0.34f, ScaleZ = 0.68f, OffsetZ = -0.16f }
            };
            return BuildOctagonLoft("HADO Helmet Crest", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreatePauldronMesh()
        {
            // Layered angular shoulder pauldron [-0.5..0.5]
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 0.98f, ScaleZ = 0.96f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.05f, ScaleX = 1.04f, ScaleZ = 1.00f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.30f, ScaleX = 0.88f, ScaleZ = 0.86f, OffsetZ = 0.00f },
                new LoftRing { Y =  0.50f, ScaleX = 0.58f, ScaleZ = 0.64f, OffsetZ = -0.02f }
            };
            return BuildOctagonLoft("HADO Pauldron", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateBracerMesh()
        {
            // Tapered octagonal forearm bracer matching Unity Cylinder convention: y in [-1..1], radius 0.5
            var rings = new[]
            {
                new LoftRing { Y = -1.00f, ScaleX = 0.96f, ScaleZ = 0.96f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.35f, ScaleX = 1.04f, ScaleZ = 1.08f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.45f, ScaleX = 0.90f, ScaleZ = 0.94f, OffsetZ = 0.01f },
                new LoftRing { Y =  1.00f, ScaleX = 0.74f, ScaleZ = 0.78f, OffsetZ = 0.00f }
            };
            return BuildOctagonLoft("HADO Forearm Bracer", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateLimbSegmentMesh()
        {
            // Tapered octagonal armor segment matching Unity Cylinder convention: y in [-1..1], radius 0.5
            var rings = new[]
            {
                new LoftRing { Y = -1.00f, ScaleX = 0.78f, ScaleZ = 0.80f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.25f, ScaleX = 0.92f, ScaleZ = 0.98f, OffsetZ = 0.03f },
                new LoftRing { Y =  0.35f, ScaleX = 1.02f, ScaleZ = 1.06f, OffsetZ = 0.04f },
                new LoftRing { Y =  1.00f, ScaleX = 0.90f, ScaleZ = 0.92f, OffsetZ = 0.00f }
            };
            return BuildOctagonLoft("HADO Limb Armor", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateArmoredBootMesh()
        {
            // Sleek beveled cyber sabaton boot [-0.5..0.5], flat sole at y = -0.5, tapered toe at +Z
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.10f, ScaleX = 0.94f, ScaleZ = 0.96f, OffsetZ = 0.01f },
                new LoftRing { Y =  0.24f, ScaleX = 0.78f, ScaleZ = 0.76f, OffsetZ = -0.06f },
                new LoftRing { Y =  0.50f, ScaleX = 0.64f, ScaleZ = 0.56f, OffsetZ = -0.12f }
            };
            return BuildOctagonLoft("HADO Armored Boot", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreatePelvisArmorMesh()
        {
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 0.74f, ScaleZ = 0.76f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.00f, ScaleX = 1.00f, ScaleZ = 0.98f, OffsetZ = 0.02f },
                new LoftRing { Y =  0.50f, ScaleX = 0.92f, ScaleZ = 0.90f, OffsetZ = 0.00f }
            };
            return BuildOctagonLoft("HADO Pelvis Armor", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateBackpackMesh()
        {
            var rings = new[]
            {
                new LoftRing { Y = -0.50f, ScaleX = 0.84f, ScaleZ = 0.82f, OffsetZ = 0.04f },
                new LoftRing { Y =  0.08f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.00f },
                new LoftRing { Y =  0.50f, ScaleX = 0.78f, ScaleZ = 0.72f, OffsetZ = -0.05f }
            };
            return BuildOctagonLoft("HADO Thruster Pack", rings, 0.50f, 0.50f, true);
        }

        internal static Mesh CreateHadoPetalMesh()
        {
            // Sculpted lotus-blade 3D petal [-0.5..0.5], flared mid-wing and sharp tip at +Y
            var verts = new List<Vector3>(72);
            var uvs = new List<Vector2>(72);
            var tris = new List<int>(96);

            Vector3 tip = new Vector3(0f, 0.52f, 0f);
            Vector3 rootPt = new Vector3(0f, -0.50f, 0f);
            Vector3 midFront = new Vector3(0f, 0.08f, 0.45f);
            Vector3 midBack = new Vector3(0f, 0.08f, -0.45f);
            Vector3 wingL = new Vector3(-0.48f, -0.02f, 0.08f);
            Vector3 wingR = new Vector3(0.48f, -0.02f, 0.08f);
            Vector3 shoulderL = new Vector3(-0.34f, 0.24f, 0.04f);
            Vector3 shoulderR = new Vector3(0.34f, 0.24f, 0.04f);

            // Front face facets (clockwise from +Z for Unity Cull Back)
            AddFacetTri(verts, uvs, tris, tip, midFront, shoulderR);
            AddFacetTri(verts, uvs, tris, tip, shoulderL, midFront);
            AddFacetTri(verts, uvs, tris, midFront, wingR, shoulderR);
            AddFacetTri(verts, uvs, tris, midFront, shoulderL, wingL);
            AddFacetTri(verts, uvs, tris, midFront, rootPt, wingR);
            AddFacetTri(verts, uvs, tris, midFront, wingL, rootPt);

            // Back face facets (clockwise from -Z for Unity Cull Back)
            AddFacetTri(verts, uvs, tris, tip, shoulderR, midBack);
            AddFacetTri(verts, uvs, tris, tip, midBack, shoulderL);
            AddFacetTri(verts, uvs, tris, midBack, shoulderR, wingR);
            AddFacetTri(verts, uvs, tris, midBack, wingL, shoulderL);
            AddFacetTri(verts, uvs, tris, midBack, wingR, rootPt);
            AddFacetTri(verts, uvs, tris, midBack, rootPt, wingL);

            return FinalizeFacetedMesh("HADO Lotus Petal", verts, uvs, tris);
        }

        internal static Mesh CreateTargetDroneMesh()
        {
            // Faceted octagonal armored drone hull matching Unity Cylinder convention: y in [-1..1], radius 0.5
            var rings = new[]
            {
                new LoftRing { Y = -1.00f, ScaleX = 0.82f, ScaleZ = 0.82f, OffsetZ = 0.00f },
                new LoftRing { Y = -0.55f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.00f },
                new LoftRing { Y =  0.55f, ScaleX = 1.00f, ScaleZ = 1.00f, OffsetZ = 0.00f },
                new LoftRing { Y =  1.00f, ScaleX = 0.82f, ScaleZ = 0.82f, OffsetZ = 0.00f }
            };
            return BuildOctagonLoft("HADO Target Drone", rings, 0.50f, 0.50f, true);
        }

        // Arena-local silhouette shared with the Web spectator. Keep ShieldFaceRadius for collision.
        internal static readonly Vector2[] PrismShieldOutline =
        {
            new Vector2(-0.48f, 0.12f), new Vector2(-0.38f, 0.36f),
            new Vector2(0.38f, 0.36f), new Vector2(0.48f, 0.12f),
            new Vector2(0.29f, -0.30f), new Vector2(0.075f, -0.49f),
            new Vector2(-0.075f, -0.49f), new Vector2(-0.29f, -0.30f)
        };

        internal static Mesh CreatePrismShield(bool rim, bool flat = false)
        {
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            Vector3 Point(Vector2 point, float scale)
            {
                point *= scale;
                return new Vector3(point.x, point.y, flat ? 0f : 0.075f * (1f - point.sqrMagnitude / (0.54f * 0.54f)));
            }
            for (int i = 0; i < PrismShieldOutline.Length; i++)
            {
                Vector2 a = PrismShieldOutline[i];
                Vector2 b = PrismShieldOutline[(i + 1) % PrismShieldOutline.Length];
                int start = vertices.Count;
                vertices.Add(Point(a, 1f));
                vertices.Add(Point(b, 1f));
                vertices.Add(Point(b, rim ? 0.945f : 0.46f));
                vertices.Add(Point(a, rim ? 0.945f : 0.46f));
                triangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
                if (rim)
                    triangles.AddRange(new[] { start, start + 2, start + 1, start, start + 3, start + 2 });
                if (!rim)
                {
                    vertices.Add(Point(Vector2.zero, 0f));
                    triangles.AddRange(new[] { start + 3, start + 2, start + 4 });
                }
            }
            foreach (Vector3 v in vertices)
                uv.Add(new Vector2(v.x + 0.5f, v.y + 0.5f));
            var mesh = new Mesh { name = rim ? "Prism shield rim" : "Prism shield face" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        internal static Mesh CreatePrismFin()
        {
            // Sweep the trailing edge 22° and raise a separate ridge on both sides.
            var outline = new[]
            {
                new Vector2(-0.5f, -0.18f), new Vector2(-0.28f, 0.14f),
                new Vector2(0.50f, 0.46f), new Vector2(0.30f, 0.12f),
                new Vector2(-0.12f, -0.32f)
            };
            return CreateFacetedPrism("Floating fin", outline, 0.27f);
        }

        internal static Mesh CreatePrismCore() => CreateFacetedPrism("Prism dart core",
            new[] { new Vector2(0f, 0.98f), new Vector2(0.31f, 0.25f), new Vector2(0.34f, -0.21f),
                new Vector2(0f, -0.65f), new Vector2(-0.34f, -0.21f), new Vector2(-0.31f, 0.25f) }, 0.32f);

        private static Mesh CreateFacetedPrism(string name, Vector2[] outline, float ridge)
        {
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            for (int side = -1; side <= 1; side += 2)
            {
                for (int i = 0; i < outline.Length; i++)
                {
                    Vector2 a = outline[i];
                    Vector2 b = outline[(i + 1) % outline.Length];
                    var start = new Vector3(a.x, a.y, 0f);
                    var end = new Vector3(b.x, b.y, 0f);
                    AddFacetTri(vertices, uv, triangles, side > 0 ? end : start, side > 0 ? start : end,
                        new Vector3(0f, 0.10f, side * ridge));
                }
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        internal static Mesh CreatePrismGlint()
        {
            var vertices = new[] { new Vector3(-0.5f, -0.5f), new Vector3(0.5f, -0.5f),
                new Vector3(0.5f, 0.5f), new Vector3(-0.5f, 0.5f) };
            var mesh = new Mesh
            {
                name = "Prism glint plane", vertices = vertices,
                uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            mesh.RecalculateNormals();
            return mesh;
        }

        internal static Mesh CreatePrismContactOutline()
        {
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            Vector3[] arm = { new Vector3(0f, .29f), new Vector3(-.085f, .56f),
                Vector3.up, new Vector3(.085f, .56f) };
            for (int side = 0; side < 4; side++)
            {
                Quaternion rotation = Quaternion.Euler(0f, 0f, side * 90f);
                for (int i = 0; i < arm.Length; i++)
                {
                    Vector3 a = rotation * arm[i], b = rotation * arm[(i + 1) % arm.Length];
                    Vector3 edge = Vector3.Cross(Vector3.forward, b - a).normalized * .011f;
                    AddFacetQuad(vertices, uv, triangles, a - edge, b - edge, b + edge, a + edge);
                }
            }
            return FinalizeFacetedMesh("Hollow prism contact", vertices, uv, triangles);
        }

        internal static Mesh CreatePrismPanel(float aspect = 1f)
        {
            // Flat double-sided chamfered extrusion. The long cuts meet the edge at 18°.
            float slope = aspect * Mathf.Tan(18f * Mathf.Deg2Rad);
            float cut = Mathf.Min(0.18f, 0.26f / slope);
            float rise = cut * slope;
            var outline = new[]
            {
                new Vector2(-0.5f, -0.5f + rise), new Vector2(-0.5f + cut, -0.5f),
                new Vector2(0.5f, -0.5f), new Vector2(0.5f, 0.5f - rise),
                new Vector2(0.5f - cut, 0.5f), new Vector2(-0.5f, 0.5f)
            };
            var vertices = new List<Vector3>();
            var uv = new List<Vector2>();
            var triangles = new List<int>();
            for (int i = 0; i < outline.Length; i++)
            {
                Vector2 a = outline[i], b = outline[(i + 1) % outline.Length];
                Vector3 frontA = new Vector3(a.x, a.y, -0.5f), frontB = new Vector3(b.x, b.y, -0.5f);
                Vector3 backA = new Vector3(a.x, a.y, 0.5f), backB = new Vector3(b.x, b.y, 0.5f);
                AddFacetTri(vertices, uv, triangles, frontB, frontA, Vector3.back * 0.5f);
                AddFacetTri(vertices, uv, triangles, backA, backB, Vector3.forward * 0.5f);
                AddFacetQuad(vertices, uv, triangles, frontA, frontB, backB, backA);
            }
            var mesh = new Mesh { name = "18 degree tactical panel" };
            mesh.SetVertices(vertices);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            return mesh;
        }

        internal const float ShieldFaceRadius = 0.54f;

        internal static Mesh CreateCurvedHexDomeShieldMesh()
        {
            // High-resolution spherical-cap dome bowing outward along +Z (facing incoming orbs)
            const float radius = ShieldFaceRadius;
            const float domeDepth = 0.135f;
            const int radialRings = 10;
            const int angularSegments = 36;

            var verts = new List<Vector3>(1 + radialRings * angularSegments);
            var normals = new List<Vector3>(1 + radialRings * angularSegments);
            var uvs = new List<Vector2>(1 + radialRings * angularSegments);
            var tris = new List<int>(radialRings * angularSegments * 6);

            verts.Add(new Vector3(0f, 0f, domeDepth));
            normals.Add(Vector3.forward);
            uvs.Add(new Vector2(0.5f, 0.5f));

            for (int r = 1; r <= radialRings; r++)
            {
                float rn = (float)r / radialRings;
                float rad = radius * rn;
                float z = domeDepth * (1f - rn * rn);
                for (int s = 0; s < angularSegments; s++)
                {
                    float angle = Mathf.PI * 2f * s / angularSegments;
                    float x = Mathf.Cos(angle) * rad;
                    float y = Mathf.Sin(angle) * rad;
                    verts.Add(new Vector3(x, y, z));
                    normals.Add(new Vector3(x * 0.85f, y * 0.85f, 0.55f).normalized);
                    uvs.Add(new Vector2(x / (radius * 2f) + 0.5f, y / (radius * 2f) + 0.5f));
                }
            }

            for (int s = 0; s < angularSegments; s++)
            {
                int cur = 1 + s;
                int next = 1 + ((s + 1) % angularSegments);
                tris.Add(0);
                tris.Add(cur);
                tris.Add(next);
            }

            for (int r = 1; r < radialRings; r++)
            {
                int row0 = 1 + (r - 1) * angularSegments;
                int row1 = 1 + r * angularSegments;
                for (int s = 0; s < angularSegments; s++)
                {
                    int n = (s + 1) % angularSegments;
                    int a = row0 + s;
                    int b = row0 + n;
                    int c = row1 + n;
                    int d = row1 + s;
                    tris.Add(a);
                    tris.Add(d);
                    tris.Add(c);
                    tris.Add(a);
                    tris.Add(c);
                    tris.Add(b);
                }
            }

            var mesh = new Mesh { name = "HADO Curved Hex Dome" };
            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static Mesh CreateCurvedHexDomeFrameMesh()
        {
            // Sleek, uncluttered perimeter hex emitter bezel + 6 precision emitter nodes
            // (keeps center crystal-clear so the holographic HadoHexShield shader shines cleanly)
            const int sides = 6;
            const float radius = ShieldFaceRadius;
            const float domeDepth = 0.135f;

            var verts = new List<Vector3>(192);
            var uvs = new List<Vector2>(192);
            var tris = new List<int>(288);

            Vector3 DomePoint(Vector2 xy, float zBias = 0.004f)
            {
                float rn = Mathf.Clamp01(xy.magnitude / radius);
                float z = domeDepth * (1f - rn * rn) + zBias;
                return new Vector3(xy.x, xy.y, z);
            }

            void AddCurvedQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float zBias = 0.004f)
            {
                AddFacetQuad(verts, uvs, tris,
                    DomePoint(a, zBias), DomePoint(b, zBias), DomePoint(c, zBias), DomePoint(d, zBias));
            }

            void AddCurvedHexLoop(float outerR, float innerR, float zBias)
            {
                for (int i = 0; i < sides; i++)
                {
                    float a0 = Mathf.PI * 2f * i / sides + Mathf.PI / 6f;
                    float a1 = Mathf.PI * 2f * ((i + 1) % sides) / sides + Mathf.PI / 6f;
                    Vector2 d0 = new Vector2(Mathf.Cos(a0), Mathf.Sin(a0));
                    Vector2 d1 = new Vector2(Mathf.Cos(a1), Mathf.Sin(a1));
                    AddCurvedQuad(d0 * outerR, d1 * outerR, d1 * innerR, d0 * innerR, zBias);
                }
            }

            // Razor-crisp outer hex emitter rim + delicate inner accent contour
            AddCurvedHexLoop(0.556f, 0.528f, 0.006f);
            AddCurvedHexLoop(0.502f, 0.491f, 0.005f);

            // 6 sleek corner projector brackets around perimeter
            for (int i = 0; i < sides; i++)
            {
                float a = Mathf.PI * 2f * i / sides + Mathf.PI / 6f;
                Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                Vector2 nodePerp = new Vector2(-dir.y, dir.x) * 0.024f;
                AddCurvedQuad(dir * 0.486f - nodePerp, dir * 0.580f - nodePerp, dir * 0.580f + nodePerp, dir * 0.486f + nodePerp, 0.010f);
            }

            return FinalizeFacetedMesh("HADO Curved Hex Frame", verts, uvs, tris);
        }

        internal static Mesh CreateEnergyRingMesh()
        {
            // High-resolution slim holographic gyro energy ring with 4 accelerator nodes
            const int segments = 48;
            var verts = new List<Vector3>(segments * 8);
            var uvs = new List<Vector2>(segments * 8);
            var tris = new List<int>(segments * 12);

            for (int i = 0; i < segments; i++)
            {
                float t0 = (float)i / segments;
                float t1 = (float)(i + 1) / segments;
                float a0 = Mathf.PI * 2f * t0;
                float a1 = Mathf.PI * 2f * t1;

                bool node0 = (i % 12) < 2;
                bool node1 = ((i + 1) % 12) < 2;
                float rIn0 = node0 ? 0.87f : 0.91f;
                float rOut0 = node0 ? 1.04f : 0.985f;
                float rIn1 = node1 ? 0.87f : 0.91f;
                float rOut1 = node1 ? 1.04f : 0.985f;

                Vector3 d0 = new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f);
                Vector3 d1 = new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f);

                AddFacetQuad(verts, uvs, tris, d0 * rOut0, d1 * rOut1, d1 * rIn1 + Vector3.forward * 0.022f, d0 * rIn0 + Vector3.forward * 0.022f);
                AddFacetQuad(verts, uvs, tris, d0 * rIn0 - Vector3.forward * 0.022f, d1 * rIn1 - Vector3.forward * 0.022f, d1 * rOut1, d0 * rOut0);
            }

            return FinalizeFacetedMesh("HADO Energy Ring", verts, uvs, tris);
        }

        internal static Mesh CreateTaperedOrbWakeMesh()
        {
            // 4-vaned helical tapered plasma comet wake extending from z = 0 back to z = -3.4
            // uv.x = 1 at orb head (z=0), uv.x = 0 at tail tip (z=-3.4)
            const int slices = 16;
            const int vanes = 4;
            const float length = 3.4f;

            var verts = new List<Vector3>(vanes * (slices + 1) * 2);
            var uvs = new List<Vector2>(vanes * (slices + 1) * 2);
            var tris = new List<int>(vanes * slices * 6);

            for (int v = 0; v < vanes; v++)
            {
                float baseAngle = v * (Mathf.PI * 2f / vanes);
                int startIdx = verts.Count;
                for (int s = 0; s <= slices; s++)
                {
                    float u = 1f - (float)s / slices; // 1 at head -> 0 at tip
                    float z = -(1f - u) * length;
                    float width = Mathf.Lerp(0.015f, 0.36f, Mathf.Pow(u, 1.55f));
                    float twist = baseAngle + (1f - u) * 2.35f;
                    Vector3 radial = new Vector3(Mathf.Cos(twist), Mathf.Sin(twist), 0f);
                    verts.Add(radial * (width * 0.10f) + Vector3.forward * z);
                    verts.Add(radial * width + Vector3.forward * z);
                    uvs.Add(new Vector2(u, 0.5f));
                    uvs.Add(new Vector2(u, 1.0f));
                }
                for (int s = 0; s < slices; s++)
                {
                    int i0 = startIdx + s * 2;
                    int i1 = i0 + 1;
                    int i2 = i0 + 2;
                    int i3 = i0 + 3;
                    tris.Add(i0);
                    tris.Add(i2);
                    tris.Add(i3);
                    tris.Add(i0);
                    tris.Add(i3);
                    tris.Add(i1);
                }
            }

            var mesh = new Mesh { name = "HADO Tapered Orb Wake" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static Mesh CreateSparkBoltMesh()
        {
            // Jagged 4-segment lightning bolt extending from x=0 to x=1.2 along +X
            Vector3[] pts =
            {
                new Vector3(0.00f,  0.00f,  0.00f),
                new Vector3(0.32f,  0.18f,  0.06f),
                new Vector3(0.62f, -0.16f, -0.05f),
                new Vector3(0.92f,  0.12f,  0.04f),
                new Vector3(1.25f,  0.00f,  0.00f)
            };

            var verts = new List<Vector3>(32);
            var uvs = new List<Vector2>(32);
            var tris = new List<int>(48);

            for (int i = 0; i < pts.Length - 1; i++)
            {
                float w0 = Mathf.Lerp(0.14f, 0.04f, i / 4f);
                float w1 = Mathf.Lerp(0.14f, 0.04f, (i + 1) / 4f);
                Vector3 a = pts[i];
                Vector3 b = pts[i + 1];
                AddFacetQuad(verts, uvs, tris,
                    a + Vector3.up * w0, b + Vector3.up * w1, b - Vector3.up * w1, a - Vector3.up * w0);
                AddFacetQuad(verts, uvs, tris,
                    a - Vector3.up * w0, b - Vector3.up * w1, b + Vector3.up * w1, a + Vector3.up * w0);
                AddFacetQuad(verts, uvs, tris,
                    a + Vector3.forward * w0, b + Vector3.forward * w1, b - Vector3.forward * w1, a - Vector3.forward * w0);
                AddFacetQuad(verts, uvs, tris,
                    a - Vector3.forward * w0, b - Vector3.forward * w1, b + Vector3.forward * w1, a + Vector3.forward * w0);
            }

            return FinalizeFacetedMesh("HADO Spark Bolt", verts, uvs, tris);
        }

        internal static Mesh CreateElectricArcRingMesh()
        {
            // Razor-crisp 32-segment electric plasma arc ring around radius ~0.94..1.08
            const int segments = 32;
            var verts = new List<Vector3>(segments * 4);
            var uvs = new List<Vector2>(segments * 4);
            var tris = new List<int>(segments * 6);

            for (int i = 0; i < segments; i++)
            {
                float a0 = Mathf.PI * 2f * i / segments;
                float a1 = Mathf.PI * 2f * (i + 1) / segments;
                float jag0 = ((i * 7) % 3 == 0) ? 1.07f : ((i % 2 == 0) ? 0.94f : 1.00f);
                float jag1 = (((i + 1) * 7) % 3 == 0) ? 1.07f : (((i + 1) % 2 == 0) ? 0.94f : 1.00f);

                Vector3 d0 = new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f);
                Vector3 d1 = new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f);
                AddFacetQuad(verts, uvs, tris,
                    d0 * (jag0 + 0.022f), d1 * (jag1 + 0.022f), d1 * (jag1 - 0.022f), d0 * (jag0 - 0.022f));
            }

            return FinalizeFacetedMesh("HADO Electric Arc Ring", verts, uvs, tris);
        }

        internal static Mesh CreateChamferedPanelMesh()
        {
            // Chamfered octagonal UI backdrop [-0.5..0.5] with clean planar UVs [0..1]
            const float c = 0.075f;
            Vector2[] poly =
            {
                new Vector2(-0.50f + c,  0.50f),
                new Vector2( 0.50f - c,  0.50f),
                new Vector2( 0.50f,      0.50f - c),
                new Vector2( 0.50f,     -0.50f + c),
                new Vector2( 0.50f - c, -0.50f),
                new Vector2(-0.50f + c, -0.50f),
                new Vector2(-0.50f,     -0.50f + c),
                new Vector2(-0.50f,      0.50f - c)
            };

            var verts = new List<Vector3>(160);
            var uvs = new List<Vector2>(160);
            var tris = new List<int>(240);

            Vector3 fCenter = new Vector3(0f, 0f, -0.50f);
            Vector3 bCenter = new Vector3(0f, 0f, 0.50f);

            for (int i = 0; i < poly.Length; i++)
            {
                Vector2 p0 = poly[i];
                Vector2 p1 = poly[(i + 1) % poly.Length];

                Vector3 f0 = new Vector3(p0.x, p0.y, -0.50f);
                Vector3 f1 = new Vector3(p1.x, p1.y, -0.50f);
                Vector3 b0 = new Vector3(p0.x, p0.y, 0.50f);
                Vector3 b1 = new Vector3(p1.x, p1.y, 0.50f);

                // Front (-Z)
                AddPlanarTri(verts, uvs, tris, fCenter, f0, f1);
                // Back (+Z)
                AddPlanarTri(verts, uvs, tris, bCenter, b1, b0);
                // Side bevel edge
                AddFacetQuad(verts, uvs, tris, f1, f0, b0, b1);
            }

            return FinalizeFacetedMesh("HADO Chamfered Panel", verts, uvs, tris);
        }

        internal static Mesh CreateCornerBracketsMesh()
        {
            // 4 glowing L-brackets framing [-0.51..0.51] at z = -0.54 (in front of unit panel)
            var verts = new List<Vector3>(96);
            var uvs = new List<Vector2>(96);
            var tris = new List<int>(144);

            const float z = -0.54f;
            const float outer = 0.515f;
            const float arm = 0.16f;
            const float thick = 0.032f;

            for (int sx = -1; sx <= 1; sx += 2)
            {
                for (int sy = -1; sy <= 1; sy += 2)
                {
                    float x0 = sx * outer;
                    float x1 = sx * (outer - arm);
                    float xi = sx * (outer - thick);
                    float y0 = sy * outer;
                    float y1 = sy * (outer - arm);
                    float yi = sy * (outer - thick);

                    // Horizontal arm
                    AddOrderedQuad(verts, uvs, tris, sx * sy > 0,
                        new Vector3(x0, y0, z), new Vector3(x1, y0, z), new Vector3(x1, yi, z), new Vector3(x0, yi, z));
                    // Vertical arm
                    AddOrderedQuad(verts, uvs, tris, sx * sy > 0,
                        new Vector3(x0, yi, z), new Vector3(xi, yi, z), new Vector3(xi, y1, z), new Vector3(x0, y1, z));
                }
            }

            return FinalizeFacetedMesh("HADO Corner Brackets", verts, uvs, tris);
        }

        internal static Mesh CreateChevronMesh()
        {
            // Sleek tactical floor chevron pointing toward +Z [-0.5..0.5]
            var verts = new List<Vector3>(36);
            var uvs = new List<Vector2>(36);
            var tris = new List<int>(54);

            Vector3 tipF = new Vector3(0f, 0.5f, 0.50f);
            Vector3 tipB = new Vector3(0f, 0.5f, 0.10f);
            Vector3 leftF = new Vector3(-0.50f, 0.5f, -0.10f);
            Vector3 leftB = new Vector3(-0.50f, 0.5f, -0.50f);
            Vector3 rightF = new Vector3(0.50f, 0.5f, -0.10f);
            Vector3 rightB = new Vector3(0.50f, 0.5f, -0.50f);

            AddFacetQuad(verts, uvs, tris, leftF, tipF, tipB, leftB);
            AddFacetQuad(verts, uvs, tris, tipF, rightF, rightB, tipB);

            return FinalizeFacetedMesh("HADO Tactical Chevron", verts, uvs, tris);
        }

        private static Mesh BuildOctagonLoft(string name, LoftRing[] rings, float baseRadiusX, float baseRadiusZ, bool capEnds)
        {
            const int sides = 8;
            var verts = new List<Vector3>(rings.Length * sides * 6);
            var uvs = new List<Vector2>(rings.Length * sides * 6);
            var tris = new List<int>(rings.Length * sides * 9);

            Vector3[,] grid = new Vector3[rings.Length, sides];
            for (int r = 0; r < rings.Length; r++)
            {
                LoftRing ring = rings[r];
                for (int s = 0; s < sides; s++)
                {
                    float a = (s + 0.5f) * (Mathf.PI * 2f / sides);
                    // Normalize octagonal radius so flat faces align to [-0.5..0.5]
                    float invCos = 1.0823922f;
                    float x = Mathf.Cos(a) * baseRadiusX * invCos * ring.ScaleX;
                    float z = Mathf.Sin(a) * baseRadiusZ * invCos * ring.ScaleZ + ring.OffsetZ;
                    grid[r, s] = new Vector3(x, ring.Y, z);
                }
            }

            for (int r = 0; r < rings.Length - 1; r++)
            {
                for (int s = 0; s < sides; s++)
                {
                    int n = (s + 1) % sides;
                    // Winding for outward normals around Y
                    AddFacetQuad(verts, uvs, tris, grid[r + 1, s], grid[r + 1, n], grid[r, n], grid[r, s]);
                }
            }

            if (capEnds)
            {
                LoftRing bot = rings[0];
                LoftRing top = rings[rings.Length - 1];
                Vector3 botCenter = new Vector3(0f, bot.Y, bot.OffsetZ);
                Vector3 topCenter = new Vector3(0f, top.Y, top.OffsetZ);
                for (int s = 0; s < sides; s++)
                {
                    int n = (s + 1) % sides;
                    AddFacetTri(verts, uvs, tris, topCenter, grid[rings.Length - 1, n], grid[rings.Length - 1, s]);
                    AddFacetTri(verts, uvs, tris, botCenter, grid[0, s], grid[0, n]);
                }
            }

            return FinalizeFacetedMesh(name, verts, uvs, tris);
        }

        private static void AddOrderedQuad(List<Vector3> verts, List<Vector2> uvs, List<int> tris, bool reverse,
            Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            if (reverse)
                AddFacetQuad(verts, uvs, tris, a, d, c, b);
            else
                AddFacetQuad(verts, uvs, tris, a, b, c, d);
        }

        private static void AddFacetQuad(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
            Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            int start = verts.Count;
            verts.Add(a);
            verts.Add(b);
            verts.Add(c);
            verts.Add(d);
            uvs.Add(new Vector2(0f, 1f));
            uvs.Add(new Vector2(1f, 1f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(0f, 0f));
            tris.Add(start);
            tris.Add(start + 1);
            tris.Add(start + 2);
            tris.Add(start);
            tris.Add(start + 2);
            tris.Add(start + 3);
        }

        private static void AddFacetTri(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
            Vector3 a, Vector3 b, Vector3 c)
        {
            int start = verts.Count;
            verts.Add(a);
            verts.Add(b);
            verts.Add(c);
            uvs.Add(new Vector2(0.5f, 1f));
            uvs.Add(new Vector2(1f, 0f));
            uvs.Add(new Vector2(0f, 0f));
            tris.Add(start);
            tris.Add(start + 1);
            tris.Add(start + 2);
        }

        private static void AddPlanarTri(List<Vector3> verts, List<Vector2> uvs, List<int> tris,
            Vector3 a, Vector3 b, Vector3 c)
        {
            int start = verts.Count;
            verts.Add(a);
            verts.Add(b);
            verts.Add(c);
            uvs.Add(new Vector2(a.x + 0.5f, a.y + 0.5f));
            uvs.Add(new Vector2(b.x + 0.5f, b.y + 0.5f));
            uvs.Add(new Vector2(c.x + 0.5f, c.y + 0.5f));
            tris.Add(start);
            tris.Add(start + 1);
            tris.Add(start + 2);
        }

        private static Mesh FinalizeFacetedMesh(string name, List<Vector3> verts, List<Vector2> uvs, List<int> tris)
        {
            var mesh = new Mesh { name = name };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
