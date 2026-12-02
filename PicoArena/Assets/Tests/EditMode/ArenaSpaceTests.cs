using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaSpaceTests
    {
        [Test]
        public void Intersect_HitsSphereInFrontWithinLimit()
        {
            var ray = new Ray(new Vector3(0f, 1.5f, 0f), Vector3.forward);
            bool hit = ArenaSpace.Intersect(ray, new Vector3(0f, 1.5f, 4f), 0.5f, 10f, out float distance);
            Assert.IsTrue(hit);
            Assert.That(distance, Is.EqualTo(3.5f).Within(1e-4f));
        }

        [Test]
        public void Intersect_ReturnsZeroDistanceWhenRayOriginInsideSphere()
        {
            var ray = new Ray(new Vector3(0.1f, 1.5f, 0.1f), Vector3.forward);
            bool hit = ArenaSpace.Intersect(ray, new Vector3(0f, 1.5f, 0f), 0.5f, 10f, out float distance);
            Assert.IsTrue(hit);
            Assert.That(distance, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void Intersect_MissesBehindOriginAndBeyondLimitAndTangentMiss()
        {
            // Sphere behind origin
            var behindRay = new Ray(new Vector3(0f, 1.5f, 2f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.Intersect(behindRay, new Vector3(0f, 1.5f, 0f), 0.5f, 10f, out _));

            // Beyond limit
            var farRay = new Ray(Vector3.zero, Vector3.forward);
            Assert.IsFalse(ArenaSpace.Intersect(farRay, new Vector3(0f, 0f, 8f), 0.5f, 5f, out _));

            // Lateral miss (discriminant < 0)
            var missRay = new Ray(new Vector3(0f, 1.5f, 0f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.Intersect(missRay, new Vector3(2f, 1.5f, 4f), 0.5f, 10f, out _));

            // Exact tangent hit (discriminant == 0)
            var tangentRay = new Ray(new Vector3(0.5f, 0f, 0f), Vector3.forward);
            Assert.IsTrue(ArenaSpace.Intersect(tangentRay, new Vector3(0f, 0f, 3f), 0.5f, 10f, out float td));
            Assert.That(td, Is.EqualTo(3f).Within(1e-4f));
        }

        [Test]
        public void ToArenaRay_TransformsOriginAndNormalizesDirection()
        {
            var arenaPos = new Vector3(1f, 0.5f, -2f);
            var arenaRot = Quaternion.Euler(0f, 90f, 0f);
            Matrix4x4 arenaToWorld = Matrix4x4.TRS(arenaPos, arenaRot, Vector3.one);
            Matrix4x4 worldToArena = arenaToWorld.inverse;

            var worldRay = new Ray(arenaPos + Vector3.right * 2f, new Vector3(3f, 0f, 0f));
            Ray arenaRay = ArenaSpace.ToArenaRay(worldToArena, worldRay);

            Assert.That(arenaRay.direction.magnitude, Is.EqualTo(1f).Within(1e-5f));
            // In Unity's left-handed Y-up coordinates, +90 deg Y maps arena(+Z) -> world(+X),
            // so world(+X) maps back to arena(+Z).
            Assert.That(Vector3.Distance(arenaRay.origin, new Vector3(0f, 0f, 2f)), Is.LessThan(1e-4f));
            Assert.That(Vector3.Distance(arenaRay.direction, Vector3.forward), Is.LessThan(1e-4f));
        }

        [Test]
        public void IntersectLocalBox_HandlesRotatedChildAndGuardsNulls()
        {
            var rootGo = new GameObject("ArenaRoot");
            var boxGo = new GameObject("Box");
            try
            {
                rootGo.transform.position = new Vector3(1f, 0f, 1f);
                boxGo.transform.SetParent(rootGo.transform, false);
                boxGo.transform.localPosition = new Vector3(0f, 1.2f, 3.0f);
                boxGo.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);

                Assert.IsFalse(ArenaSpace.IntersectLocalBox(new Ray(Vector3.zero, Vector3.forward), null, boxGo.transform, Vector3.one * 0.5f, 10f, out _));
                Assert.IsFalse(ArenaSpace.IntersectLocalBox(new Ray(Vector3.zero, Vector3.forward), rootGo.transform, null, Vector3.one * 0.5f, 10f, out _));

                var hitRay = new Ray(new Vector3(0f, 1.2f, 0f), Vector3.forward);
                bool hit = ArenaSpace.IntersectLocalBox(hitRay, rootGo.transform, boxGo.transform, new Vector3(0.4f, 0.4f, 0.4f), 10f, out float d);
                Assert.IsTrue(hit);
                Assert.That(d, Is.GreaterThan(2.2f).And.LessThan(2.9f));

                Assert.IsFalse(ArenaSpace.IntersectLocalBox(hitRay, rootGo.transform, boxGo.transform, new Vector3(0.4f, 0.4f, 0.4f), 1.0f, out _));

                var missRay = new Ray(new Vector3(3f, 1.2f, 0f), Vector3.forward);
                Assert.IsFalse(ArenaSpace.IntersectLocalBox(missRay, rootGo.transform, boxGo.transform, new Vector3(0.4f, 0.4f, 0.4f), 10f, out _));
            }
            finally
            {
                Object.DestroyImmediate(rootGo);
            }
        }

        [Test]
        public void SafeLookRotation_HandlesZeroInfinityCollinearAndFallback()
        {
            Quaternion fallback = Quaternion.Euler(0f, 35f, 0f);

            Quaternion zeroRes = ArenaSpace.SafeLookRotation(Vector3.zero, Vector3.up, fallback);
            Assert.That(Quaternion.Angle(zeroRes, fallback), Is.LessThan(1e-4f));

            Quaternion infRes = ArenaSpace.SafeLookRotation(new Vector3(float.PositiveInfinity, 0f, 1f), Vector3.up, fallback);
            Assert.That(Quaternion.Angle(infRes, fallback), Is.LessThan(1e-4f));

            Quaternion nanRes = ArenaSpace.SafeLookRotation(new Vector3(float.NaN, 0f, 1f), Vector3.up, fallback);
            Assert.That(Quaternion.Angle(nanRes, fallback), Is.LessThan(1e-4f));

            // Collinear forward == Vector3.up should still produce a valid unit quaternion
            Quaternion upRes = ArenaSpace.SafeLookRotation(Vector3.up, Vector3.up);
            Assert.That(Mathf.Abs(Quaternion.Dot(upRes, upRes) - 1f), Is.LessThan(1e-4f));
            Assert.IsFalse(float.IsNaN(upRes.x) || float.IsNaN(upRes.y) || float.IsNaN(upRes.z) || float.IsNaN(upRes.w));
        }

        [Test]
        public void ProjectFloorPose_ProjectsToZeroYAndHandlesVerticalForward()
        {
            ArenaSpace.ProjectFloorPose(new Vector3(1.5f, 1.7f, -0.5f), new Vector3(0f, -0.3f, 1f).normalized, 2.2f,
                out Vector3 pos, out Quaternion rot);

            Assert.That(pos.y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(pos.x, Is.EqualTo(1.5f).Within(1e-4f));
            Assert.That(pos.z, Is.EqualTo(1.7f).Within(1e-4f));
            Assert.That(Vector3.Distance(rot * Vector3.forward, Vector3.forward), Is.LessThan(1e-4f));

            // Straight-down gaze falls back to Vector3.forward horizontally
            ArenaSpace.ProjectFloorPose(new Vector3(0f, 1.6f, 0f), Vector3.down, 2.0f,
                out Vector3 downPos, out Quaternion downRot);
            Assert.That(downPos.y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(downPos.z, Is.EqualTo(2.0f).Within(1e-4f));
            Assert.That(Vector3.Distance(downRot * Vector3.forward, Vector3.forward), Is.LessThan(1e-4f));
        }
    }
}
