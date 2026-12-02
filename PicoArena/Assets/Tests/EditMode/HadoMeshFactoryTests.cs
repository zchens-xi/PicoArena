using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PicoArena.Tests.EditMode
{
    public sealed class HadoMeshFactoryTests
    {
        private readonly List<Mesh> createdMeshes = new List<Mesh>();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < createdMeshes.Count; i++)
            {
                if (createdMeshes[i])
                    Object.DestroyImmediate(createdMeshes[i]);
            }
            createdMeshes.Clear();
        }

        private Mesh Track(Mesh mesh)
        {
            if (mesh)
                createdMeshes.Add(mesh);
            return mesh;
        }

        [TestCase("CreateChamferedChestMesh")]
        [TestCase("CreateReactorCoreMesh")]
        [TestCase("CreateHelmetMesh")]
        [TestCase("CreateVisorMesh")]
        [TestCase("CreateDorsalCrestMesh")]
        [TestCase("CreatePauldronMesh")]
        [TestCase("CreateBracerMesh")]
        [TestCase("CreateLimbSegmentMesh")]
        [TestCase("CreateArmoredBootMesh")]
        [TestCase("CreatePelvisArmorMesh")]
        [TestCase("CreateBackpackMesh")]
        [TestCase("CreateHadoPetalMesh")]
        [TestCase("CreateTargetDroneMesh")]
        [TestCase("CreateCurvedHexDomeShieldMesh")]
        [TestCase("CreateCurvedHexDomeFrameMesh")]
        [TestCase("CreateEnergyRingMesh")]
        [TestCase("CreateTaperedOrbWakeMesh")]
        [TestCase("CreateSparkBoltMesh")]
        [TestCase("CreateElectricArcRingMesh")]
        [TestCase("CreateChamferedPanelMesh")]
        [TestCase("CreateCornerBracketsMesh")]
        [TestCase("CreateChevronMesh")]
        public void All22MeshBuilders_ProduceValidNonDegenerateGeometry(string methodName)
        {
            MethodInfo mi = typeof(HadoMeshFactory).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            Assert.IsNotNull(mi, $"Missing HadoMeshFactory.{methodName}");

            var mesh = Track(mi.Invoke(null, null) as Mesh);
            Assert.IsNotNull(mesh, $"{methodName} returned null");
            Assert.Greater(mesh.vertexCount, 0, $"{methodName} has 0 vertices");

            int[] tris = mesh.triangles;
            Assert.IsNotNull(tris);
            Assert.Greater(tris.Length, 0, $"{methodName} has 0 triangles");
            Assert.AreEqual(0, tris.Length % 3, $"{methodName} triangle index count must be divisible by 3");

            for (int i = 0; i < tris.Length; i++)
            {
                Assert.GreaterOrEqual(tris[i], 0, $"{methodName} negative index at {i}");
                Assert.Less(tris[i], mesh.vertexCount, $"{methodName} out-of-range index at {i}");
            }

            Vector3[] normals = mesh.normals;
            Assert.AreEqual(mesh.vertexCount, normals.Length, $"{methodName} normals mismatch");

            Vector2[] uvs = mesh.uv;
            Assert.AreEqual(mesh.vertexCount, uvs.Length, $"{methodName} UVs mismatch");

            Vector3 size = mesh.bounds.size;
            Assert.IsFalse(float.IsNaN(size.x) || float.IsNaN(size.y) || float.IsNaN(size.z), $"{methodName} NaN bounds");
            Assert.Greater(size.sqrMagnitude, 1e-6f, $"{methodName} degenerate zero bounds");
        }

        [Test]
        public void CurvedHexDomeShield_BowsOutwardAlongPositiveZ()
        {
            Mesh dome = Track(HadoMeshFactory.CreateCurvedHexDomeShieldMesh());
            Vector3[] verts = dome.vertices;
            float maxZ = float.NegativeInfinity;
            float minZ = float.PositiveInfinity;
            for (int i = 0; i < verts.Length; i++)
            {
                if (verts[i].z > maxZ) maxZ = verts[i].z;
                if (verts[i].z < minZ) minZ = verts[i].z;
            }
            Assert.That(maxZ, Is.EqualTo(0.135f).Within(1e-4f));
            Assert.That(minZ, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void TaperedOrbWake_SpansNegativeZToZeroWithFullUvs()
        {
            Mesh wake = Track(HadoMeshFactory.CreateTaperedOrbWakeMesh());
            Vector3[] verts = wake.vertices;
            Vector2[] uvs = wake.uv;

            float minZ = float.PositiveInfinity;
            float maxZ = float.NegativeInfinity;
            float minU = float.PositiveInfinity;
            float maxU = float.NegativeInfinity;
            for (int i = 0; i < verts.Length; i++)
            {
                minZ = Mathf.Min(minZ, verts[i].z);
                maxZ = Mathf.Max(maxZ, verts[i].z);
                minU = Mathf.Min(minU, uvs[i].x);
                maxU = Mathf.Max(maxU, uvs[i].x);
            }
            Assert.That(minZ, Is.EqualTo(-3.4f).Within(1e-4f));
            Assert.That(maxZ, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(minU, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(maxU, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void ChamferedChestMesh_FitsExpectedNormalizedBounds()
        {
            Mesh chest = Track(HadoMeshFactory.CreateChamferedChestMesh());
            Assert.That(chest.bounds.min.y, Is.EqualTo(-0.5f).Within(1e-3f));
            Assert.That(chest.bounds.max.y, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(chest.bounds.size.x, Is.GreaterThan(0.5f).And.LessThanOrEqualTo(1.2f));
        }
    }
}
