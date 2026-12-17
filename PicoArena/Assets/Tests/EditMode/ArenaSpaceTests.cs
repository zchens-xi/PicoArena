using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaSpaceTests
    {
        [Test]
        public void GripDragIgnoresJitterAndLocksOneAxisUntilRelease()
        {
            var free = ArenaSpace.DragAxis.Undecided;
            Assert.AreEqual(free, ArenaSpace.ResolveCornerDrag(new Vector3(.01f, .01f, 0), free));
            Assert.AreEqual(free, ArenaSpace.ResolveCornerDrag(new Vector3(.04f, .04f, 0), free));
            var floor = ArenaSpace.ResolveCornerDrag(new Vector3(.05f, .01f, -.02f), free);
            var height = ArenaSpace.ResolveCornerDrag(new Vector3(.01f, -.05f, .01f), free);
            Assert.AreEqual(ArenaSpace.DragAxis.Floor, floor);
            Assert.AreEqual(ArenaSpace.DragAxis.Height, height);
            Assert.AreEqual(floor, ArenaSpace.ResolveCornerDrag(Vector3.up, floor));
            Assert.AreEqual(height, ArenaSpace.ResolveCornerDrag(Vector3.right, height));
        }

        [Test]
        public void FourCornersFitMeasuredCourtWithBlueToRedHeading()
        {
            Vector3 center = new Vector3(2f, -0.82f, 3f);
            Quaternion rotation = Quaternion.Euler(0f, 37f, 0f);
            var corners = new[]
            {
                center + rotation * new Vector3(-2f, 0f, -3f),
                center + rotation * new Vector3(2f, 0f, -3f),
                center + rotation * new Vector3(2f, 0f, 3f),
                center + rotation * new Vector3(-2f, 0f, 3f)
            };
            Assert.IsTrue(ArenaSpace.TryFitCourt(corners, out Pose pose, out Vector2 size));
            Assert.That(size.x, Is.EqualTo(4f).Within(0.001f));
            Assert.That(size.y, Is.EqualTo(6f).Within(0.001f));
            Assert.That(Quaternion.Angle(pose.rotation, rotation), Is.LessThan(0.05f));
            Assert.That(pose.position.y, Is.EqualTo(center.y).Within(0.001f));
            Assert.That(Vector3.Distance(pose.position + pose.rotation * Vector3.forward * ArenaSpace.CourtMidline, center),
                Is.LessThan(0.001f));
            var filled = new Vector3[4];
            ArenaSpace.FillCourtCorners(pose, size, filled);
            for (int i = 0; i < 4; i++)
                Assert.That(Vector3.Distance(filled[i], corners[i]), Is.LessThan(0.001f));
            Assert.IsFalse(ArenaSpace.OutsideCourt(new Vector3(1.95f, 0f, ArenaSpace.CourtMidline), size));
            Assert.IsTrue(ArenaSpace.OutsideCourt(new Vector3(2.05f, 0f, ArenaSpace.CourtMidline), size));
            (corners[2], corners[3]) = (corners[3], corners[2]);
            Assert.IsFalse(ArenaSpace.TryFitCourt(corners, out _, out _));
        }

        [Test]
        public void CornerCompletionDerivesTheRedLeftCorner()
        {
            var corners = new[]
            {
                new Vector3(-2f, 1.2f, -3f),
                new Vector3(2f, 1.2f, -3f),
                new Vector3(2f, 1.2f, 3f),
                Vector3.zero
            };
            Assert.IsTrue(ArenaSpace.TryCompleteCorner(corners, 3, 3, out Vector3 redLeft));
            Assert.That(Vector3.Distance(redLeft, new Vector3(-2f, 1.2f, 3f)), Is.LessThan(0.0001f));
            corners[3] = redLeft;
            Assert.IsTrue(ArenaSpace.TryCompleteCorner(corners, 4, 2, out Vector3 redRight));
            Assert.That(Vector3.Distance(redRight, corners[2]), Is.LessThan(0.0001f));
        }

        [Test]
        public void RedRightGuideSnapsToPerpendicularLine()
        {
            Vector3 blueLeft = new Vector3(0f, 1.2f, 0f);
            Vector3 blueRight = new Vector3(4f, 1.2f, 0f);
            Assert.IsTrue(ArenaSpace.TryGuideRedRight(blueLeft, blueRight,
                new Vector3(4.3f, 1.2f, 6f), 0f, 1.2f,
                out _, out _, out bool hasTarget, out bool snapped,
                out float lateral, out float along, out Vector3 snappedPoint));
            Assert.IsFalse(hasTarget);
            Assert.IsTrue(snapped);
            Assert.That(lateral, Is.EqualTo(.3f).Within(.001f));
            Assert.That(along, Is.EqualTo(6f).Within(.001f));
            Assert.That(Vector3.Distance(snappedPoint, new Vector3(4f, 1.2f, 6f)), Is.LessThan(.0001f));

            Assert.IsTrue(ArenaSpace.TryGuideRedRight(blueLeft, blueRight,
                new Vector3(4f, 1.2f, 6f), 0f, 1.2f,
                out _, out _, out _, out bool behindSnapped, out _, out float behindAlong, out _));
            Assert.That(behindAlong, Is.EqualTo(6f).Within(.001f));
            Assert.IsTrue(behindSnapped);
            Assert.IsTrue(ArenaSpace.TryGuideRedRight(new Vector3(0f, 1.2f, 6f), new Vector3(4f, 1.2f, 6f),
                new Vector3(4f, 1.2f, 0f), 0f, 1.2f,
                out _, out _, out _, out _, out _, out float reverseAlong, out _));
            Assert.That(reverseAlong, Is.EqualTo(-6f).Within(.001f));
            Assert.IsTrue(ArenaSpace.TryGuideRedRight(blueLeft, blueRight,
                new Vector3(5f, 1.2f, 6f), 0f, 1.2f,
                out _, out _, out _, out bool farSnapped, out _, out _, out _));
            Assert.IsFalse(farSnapped);
        }

        [Test]
        public void KnownRoomLengthShowsAndSnapsTheExactRedRightTarget()
        {
            Vector3 blueLeft = new Vector3(0f, 1.2f, 0f);
            Vector3 blueRight = new Vector3(4f, 1.2f, 0f);
            Vector3 target = new Vector3(4f, 1.2f, 6f);
            Assert.IsTrue(ArenaSpace.TryGuideRedRight(blueLeft, blueRight,
                target + new Vector3(.25f, 0f, -.15f), 6f, 1.2f,
                out Vector3 guideEnd, out Vector3 guideTarget, out bool hasTarget, out bool snapped,
                out _, out _, out Vector3 snappedPoint));
            Assert.IsTrue(hasTarget);
            Assert.IsTrue(snapped);
            Assert.That(Vector3.Distance(guideEnd, target), Is.LessThan(.0001f));
            Assert.That(Vector3.Distance(guideTarget, target), Is.LessThan(.0001f));
            Assert.That(Vector3.Distance(snappedPoint, target), Is.LessThan(.0001f));

            Assert.IsTrue(ArenaSpace.TryGuideRedRight(blueLeft, blueRight,
                target + new Vector3(1f, 0f, 0f), 6f, 1.2f,
                out _, out _, out bool stillHasTarget, out bool farSnapped,
                out _, out _, out _));
            Assert.IsTrue(stillHasTarget);
            Assert.IsFalse(farSnapped);
        }

        [Test]
        public void CalibrationGeometryToleratesSkewThatStrictFitRejects()
        {
            var corners = new[]
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(4f, 0f, 0f),
                new Vector3(5.5f, 0f, 6f),
                new Vector3(0f, 0f, 6f)
            };
            Assert.IsFalse(ArenaSpace.TryFitCourt(corners, out _, out _));
            Assert.IsTrue(ArenaSpace.TryFitCourtGeometry(corners, out _, out Vector2 size));
            Assert.That(size.x, Is.GreaterThan(2f));
            Assert.That(size.y, Is.GreaterThan(3f));
        }

        [Test]
        public void CourtCornerOffsetsFitRigidPoseInCourtAxes()
        {
            var origin = new Pose(new Vector3(2f, -.5f, 3f), Quaternion.Euler(0f, 37f, 0f));
            var size = new Vector2(4f, 6f);
            var offsets = new[] { .04f, -.08f, .04f, -.08f, .04f, -.08f, .04f, -.08f };
            Pose translated = ArenaSpace.ApplyCourtCornerOffsets(origin, size, offsets);
            Assert.That(Vector3.Distance(translated.position,
                origin.position + origin.rotation * new Vector3(.04f, 0f, -.08f)), Is.LessThan(.0001f));
            Assert.That(Quaternion.Angle(translated.rotation, origin.rotation), Is.LessThan(.05f));

            Pose adjusted = ArenaSpace.ApplyCourtCornerOffsets(origin, size, new[] { 0f, 0f, 0f, 0f, .12f, 0f, 0f, 0f });
            Vector3 midline = Vector3.forward * ArenaSpace.CourtMidline;
            Vector3 center = adjusted.position + adjusted.rotation * midline;
            Assert.That(Vector3.Distance(center, origin.position + origin.rotation * (midline + Vector3.right * .03f)),
                Is.LessThan(.0001f));
            Assert.That((Quaternion.Inverse(origin.rotation) * adjusted.rotation * Vector3.forward).x, Is.GreaterThan(0f));
            Assert.That(adjusted.position.y, Is.EqualTo(origin.position.y));
        }

        [Test]
        public void HeadsetRestoresManualCourtAfterRoomDisconnectUntilRevisionChanges()
        {
            var root = new GameObject("Four-point test");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                var serialized = new SerializedObject(probe);
                serialized.FindProperty("arenaRoot").objectReferenceValue = root.transform;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                const string anchor = "manual:0f524426393843659ec7fb775ced7661";
                var pose = new Pose(new Vector3(2f, -.5f, 3f), Quaternion.Euler(0f, 37f, 0f));
                var size = new Vector2(4f, 6f);

                probe.SetRoomAnchor(anchor);
                probe.SaveManualCourt(pose, size);
                string sampleId = probe.ManualCourtSampleId;
                Assert.That(sampleId.Length, Is.EqualTo(32));
                probe.ClearRoomAnchor();
                Assert.IsFalse(probe.RoomAlignmentSettled);
                Assert.IsEmpty(probe.ManualCourtSampleId);
                root.transform.position = Vector3.zero;

                probe.SetRoomAnchor(anchor);
                Assert.IsTrue(probe.RoomAlignmentSettled);
                Assert.That(probe.MeasuredCourtSize, Is.EqualTo(size));
                Assert.That(root.transform.position, Is.EqualTo(pose.position));
                Assert.That(probe.ManualCourtSampleId, Is.EqualTo(sampleId));

                probe.SaveManualCourt(pose, size);
                Assert.That(probe.ManualCourtSampleId, Is.Not.EqualTo(sampleId));
                probe.SetRoomAnchor("manual:fd9609c02ddb465981dfea05ac38749d");
                Assert.IsFalse(probe.RoomAlignmentSettled);
                Assert.That(probe.MeasuredCourtSize, Is.EqualTo(Vector2.zero));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void HorizontalViewRotation_KeepsTheReportedOpposingHeadYaw()
        {
            Quaternion red = Quaternion.Euler(37f, 180f, 7f);
            Vector3 forward = ArenaSpace.HorizontalViewRotation(red, Quaternion.identity) * Vector3.forward;
            Assert.That(Vector3.Dot(forward, Vector3.back), Is.GreaterThan(.999f));

            var fallback = Quaternion.Euler(0f, 96f, 0f);
            Quaternion vertical = ArenaSpace.HorizontalViewRotation(Quaternion.Euler(90f, 0f, 0f), fallback);
            Assert.That(Quaternion.Angle(vertical, fallback), Is.LessThan(.05f));
        }

        [Test]
        public void ContactOutline_HasAnOpenCenterAndStaysInsideTheVisualCap()
        {
            Mesh outline = HadoMeshFactory.CreatePrismContactOutline();
            try
            {
                Assert.That(outline.triangles.Length, Is.EqualTo(96));
                Assert.That(PrismContactMark.Duration, Is.LessThanOrEqualTo(.28f));
                foreach (Vector3 point in outline.vertices)
                    Assert.That(point.magnitude * PrismContactMark.MaxRadius, Is.InRange(.10f, .45f));
            }
            finally
            {
                Object.DestroyImmediate(outline);
            }
        }

        [Test]
        public void ApplyLocalAdjustment_ComposesInAnchorAxesAndResetsExactly()
        {
            var anchor = new Pose(new Vector3(5f, 1f, 3f), Quaternion.Euler(0f, 90f, 0f));
            var adjusted = ArenaSpace.ApplyLocalAdjustment(anchor, new Vector3(.05f, 0f, -.05f), 2f);
            Assert.That(Vector3.Distance(new Vector3(4.95f, 1f, 2.95f), adjusted.position), Is.LessThan(.0001f));
            Assert.That(Quaternion.Angle(Quaternion.Euler(0f, 92f, 0f), adjusted.rotation), Is.LessThan(.05f));
            var reset = ArenaSpace.ApplyLocalAdjustment(anchor, Vector3.zero, 0f);
            Assert.That(reset.position, Is.EqualTo(anchor.position));
            Assert.That(Quaternion.Angle(reset.rotation, anchor.rotation), Is.LessThan(.05f));
        }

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

        [Test]
        public void PracticeSidebarDirection_RotatesHeading25DegAndFallsBackOnInvalidInputs()
        {
            float rad = 25f * Mathf.Deg2Rad;
            Vector3 expectedForward = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));

            Vector3 dirFwd = ArenaSpace.PracticeSidebarDirection(Vector3.forward);
            Assert.That(Vector3.Distance(dirFwd, expectedForward), Is.LessThan(1e-4f));

            Vector3 expectedRight = new Vector3(Mathf.Cos(rad), 0f, -Mathf.Sin(rad));
            Vector3 dirRight = ArenaSpace.PracticeSidebarDirection(Vector3.right);
            Assert.That(Vector3.Distance(dirRight, expectedRight), Is.LessThan(1e-4f));

            // Zero, NaN, and Infinity inputs fall back safely to Vector3.forward rotated 25 deg
            Vector3 dirZero = ArenaSpace.PracticeSidebarDirection(Vector3.zero);
            Assert.That(Vector3.Distance(dirZero, expectedForward), Is.LessThan(1e-4f));

            Vector3 dirNaN = ArenaSpace.PracticeSidebarDirection(new Vector3(float.NaN, 0f, 1f));
            Assert.That(Vector3.Distance(dirNaN, expectedForward), Is.LessThan(1e-4f));

            Vector3 dirInf = ArenaSpace.PracticeSidebarDirection(new Vector3(0f, 0f, float.PositiveInfinity));
            Assert.That(Vector3.Distance(dirInf, expectedForward), Is.LessThan(1e-4f));
        }

        [Test]
        public void ProjectPracticeFloor_ProjectsDownwardRayAppliesExtraDistanceAndRejectsInvalidRays()
        {
            var player = new Vector3(0f, 1.6f, 0f);
            var downRay = new Ray(new Vector3(0f, 1.5f, 0f), new Vector3(0f, -1f, 1f));

            Assert.IsTrue(ArenaSpace.ProjectPracticeFloor(downRay, player, 0f, out Vector3 baseSpot));
            Assert.That(baseSpot.y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(baseSpot.x, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(baseSpot.z, Is.EqualTo(1.5f).Within(1e-4f));

            Assert.IsTrue(ArenaSpace.ProjectPracticeFloor(downRay, player, 2f, out Vector3 extendedSpot));
            Assert.That(extendedSpot.y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(extendedSpot.z, Is.EqualTo(3.5f).Within(1e-4f));

            // Upward ray and horizontal ray must fail cleanly
            var upRay = new Ray(new Vector3(0f, 1.5f, 0f), new Vector3(0f, 0.5f, 1f));
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(upRay, player, 2f, out Vector3 upSpot));
            Assert.AreEqual(Vector3.zero, upSpot);

            var horizRay = new Ray(new Vector3(0f, 1.5f, 0f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(horizRay, player, 0f, out _));

            // Origin at or below floor must fail
            var floorRay = new Ray(new Vector3(0f, 0f, 0f), Vector3.down);
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(floorRay, player, 0f, out _));

            // NaN / Infinity inputs must fail with finite default point
            var nanRay = new Ray(new Vector3(float.NaN, 1.5f, 0f), new Vector3(0f, -1f, 1f));
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(nanRay, player, 0f, out Vector3 nanSpot));
            Assert.IsFalse(float.IsNaN(nanSpot.x) || float.IsNaN(nanSpot.y) || float.IsNaN(nanSpot.z));

            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(downRay, new Vector3(float.NaN, 0f, 0f), 2f, out _));
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(downRay, player, float.NaN, out _));
            Assert.IsFalse(ArenaSpace.ProjectPracticeFloor(downRay, player, float.PositiveInfinity, out _));
        }

        [Test]
        public void IntersectShield_ChecksCenterEdgeParallelBehindLimitAndNaN()
        {
            var center = new Vector3(0f, 1.3f, 2.5f);
            Vector3 normal = Vector3.back;

            // Center hit
            var centerRay = new Ray(new Vector3(0f, 1.3f, 0f), Vector3.forward);
            Assert.IsTrue(ArenaSpace.IntersectShield(centerRay, center, normal, 5f, out float centerDist));
            Assert.That(centerDist, Is.EqualTo(2.5f).Within(1e-4f));

            // Match the visible shield face at 0.54 m.
            var innerEdgeRay = new Ray(new Vector3(0.53f, 1.3f, 0f), Vector3.forward);
            Assert.IsTrue(ArenaSpace.IntersectShield(innerEdgeRay, center, normal, 5f, out float edgeDist));
            Assert.That(edgeDist, Is.EqualTo(2.5f).Within(1e-4f));

            var outerMissRay = new Ray(new Vector3(0.55f, 1.3f, 0f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.IntersectShield(outerMissRay, center, normal, 5f, out float missDist));
            Assert.AreEqual(0f, missDist);

            // Parallel ray
            var parallelRay = new Ray(new Vector3(0f, 1.3f, 2.5f), Vector3.right);
            Assert.IsFalse(ArenaSpace.IntersectShield(parallelRay, center, normal, 5f, out _));

            // Shield behind ray origin
            var behindRay = new Ray(new Vector3(0f, 1.3f, 4.0f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.IntersectShield(behindRay, center, normal, 5f, out _));

            // Beyond limit and negative limit
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, center, normal, 2.0f, out _));
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, center, normal, -1.0f, out _));

            // NaN / Infinity inputs
            var nanOriginRay = new Ray(new Vector3(float.NaN, 1.3f, 0f), Vector3.forward);
            Assert.IsFalse(ArenaSpace.IntersectShield(nanOriginRay, center, normal, 5f, out float nanDist));
            Assert.AreEqual(0f, nanDist);
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, new Vector3(0f, float.NaN, 2.5f), normal, 5f, out _));
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, center, new Vector3(0f, 0f, float.NaN), 5f, out _));
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, center, normal, float.NaN, out _));
            Assert.IsFalse(ArenaSpace.IntersectShield(centerRay, center, normal, float.PositiveInfinity, out _));
        }
        [Test]
        public void SafetyUsesGroundProjectionAndRespectsTheCalibratedMidline()
        {
            ArenaSpace.NearestSafetyEdge(new Vector3(0f, 1.75f, 1.35f), out Vector3 edge, out Vector3 along, out float distance);
            Assert.AreEqual(Vector3.right, along);
            Assert.AreEqual(0f, edge.y);
            Assert.AreEqual(ArenaSpace.CourtMidline, edge.z);
            Assert.That(distance, Is.EqualTo(0.2f).Within(0.0001f));
            Assert.IsFalse(ArenaSpace.InOpposingHalf(1.55f, false));
            Assert.IsTrue(ArenaSpace.InOpposingHalf(1.56f, false));
            Assert.IsTrue(ArenaSpace.InOpposingHalf(1.54f, true));
            Assert.IsTrue(ArenaSpace.InOnlineOrbBounds(new Vector3(4.6f, 0.05f, 5.8f)));
            Assert.IsFalse(ArenaSpace.InOnlineOrbBounds(new Vector3(4.6f, 0.05f, 5.81f)));
        }

        [Test]
        public void MenuLocalPosePlacesBoardAtRequestedDistanceAndFollowsFlatViewYaw()
        {
            Vector3 arenaPos = new Vector3(2f, 0f, 3f);
            Quaternion arenaRot = Quaternion.Euler(0f, 40f, 0f);
            Vector3 viewPos = new Vector3(1f, 1.7f, 1f);
            Quaternion viewRot = Quaternion.Euler(12f, 100f, 0f);
            Vector3 playerLocal = Quaternion.Inverse(arenaRot) * (viewPos - arenaPos);
            Vector3 forwardLocal = Quaternion.Inverse(arenaRot) * (viewRot * Vector3.forward);

            ArenaSpace.ComputeMenuLocalPose(playerLocal, forwardLocal, 1.95f, false,
                out Vector3 localPos, out Quaternion localRot);
            Vector3 boardWorld = arenaPos + arenaRot * (localPos + localRot * new Vector3(0f, 0f, ArenaSpace.MenuBoardDepth));
            Vector3 flatView = Vector3.ProjectOnPlane(viewRot * Vector3.forward, Vector3.up).normalized;
            Vector3 flatToBoard = Vector3.ProjectOnPlane(boardWorld - viewPos, Vector3.up);
            Assert.That(Vector3.Dot(flatToBoard.normalized, flatView), Is.GreaterThan(0.9999f));
            Assert.That(flatToBoard.magnitude, Is.EqualTo(1.95f).Within(1e-3f));
            Assert.That(Quaternion.Angle(arenaRot * localRot, Quaternion.LookRotation(flatView, Vector3.up)),
                Is.LessThan(0.05f));
        }

        [Test]
        public void MenuLocalPoseEyeHeightModeMovesWithViewerButFloorModeDoesNot()
        {
            Vector3 forward = new Vector3(0f, 0f, 1f);
            ArenaSpace.ComputeMenuLocalPose(new Vector3(1f, 1.7f, 2f), forward, 1.95f, false,
                out Vector3 floorPos, out _);
            ArenaSpace.ComputeMenuLocalPose(new Vector3(1f, 1.7f, 2f), forward, 1.95f, true,
                out Vector3 eyePos, out _);
            Assert.That(floorPos.y, Is.EqualTo(0f).Within(1e-5f));
            Assert.That(eyePos.y, Is.EqualTo(0.1f).Within(1e-5f));

            // Degenerate vertical view direction must still produce a stable forward-facing pose.
            ArenaSpace.ComputeMenuLocalPose(Vector3.zero, Vector3.up, 1.95f, false,
                out Vector3 fallbackPos, out Quaternion fallbackRot);
            Assert.That(fallbackRot, Is.EqualTo(Quaternion.identity));
            Assert.That(fallbackPos.z, Is.EqualTo(1.95f - ArenaSpace.MenuBoardDepth).Within(1e-4f));
        }

        [Test]
        public void ManualCourtSurvey_PlacesSnapsUndoesAndConfirmsExpectedSize()
        {
            var root = new GameObject("Manual survey state test");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                var serialized = new SerializedObject(probe);
                serialized.FindProperty("arenaRoot").objectReferenceValue = root.transform;
                serialized.ApplyModifiedPropertiesWithoutUndo();

                probe.ResetManualSurveyStateForTests();
                probe.ExpectedManualCourtSize = new Vector2(4f, 6f);
                probe.SetManualFloorHeightForTests(0f);

                probe.PlaceManualCorner(MakeRay(new Vector3(0f, 1.2f, 0f), new Vector3(-2f, 0f, 0f)));
                Assert.AreEqual(1, probe.ManualCornerCount);
                probe.PlaceManualCorner(MakeRay(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 0f)));
                Assert.AreEqual(2, probe.ManualCornerCount);
                probe.PlaceManualCorner(MakeRay(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f)));
                Assert.AreEqual(4, probe.ManualCornerCount);
                Assert.IsTrue(probe.ManualAwaitingConfirmation);
                Vector2 measuredBeforeConfirm = probe.MeasureManualRectangle();
                Assert.That(measuredBeforeConfirm.x, Is.EqualTo(4f).Within(1e-3f));
                Assert.That(measuredBeforeConfirm.y, Is.EqualTo(6f).Within(1e-3f));

                Assert.IsTrue(probe.TryUndoManualCorner());
                Assert.AreEqual(2, probe.ManualCornerCount);
                Assert.IsFalse(probe.ManualAwaitingConfirmation);
                Assert.That(probe.SharedAnchorStatus, Does.Contain("已撤回红右角"));

                probe.PlaceManualCorner(MakeRay(new Vector3(0f, 1.2f, 0f), new Vector3(2f, 0f, 6f)));
                Assert.IsTrue(probe.ManualAwaitingConfirmation);
                probe.ConfirmManualCourt();
                Assert.IsTrue(probe.SharedAnchorLocated);
                Assert.IsFalse(probe.ManualAwaitingConfirmation);
                Assert.That(probe.MeasuredCourtSize.x, Is.EqualTo(4f).Within(1e-3f));
                Assert.That(probe.MeasuredCourtSize.y, Is.EqualTo(6f).Within(1e-3f));

                Assert.IsFalse(probe.TryUndoManualCorner());
                Assert.That(probe.SharedAnchorStatus, Does.Contain("场地已保存"));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static Ray MakeRay(Vector3 origin, Vector3 target) =>
            new Ray(origin, (target - origin).normalized);
    }
}
