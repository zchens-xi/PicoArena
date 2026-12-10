using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests
{
    public sealed class ArenaMarkerAlignerTests
    {
        [TestCase("lbe:origin", true)]
        [TestCase(" LBE:ORIGIN ", true)]
        [TestCase("lbe", false)]
        [TestCase("marker:0", false)]
        [TestCase(null, false)]
        public void RecognizesOnlyTheLbeOriginAnchor(string anchorId, bool expected)
        {
            Assert.AreEqual(expected, ArenaMarkerAligner.IsLbeOriginAnchorId(anchorId));
        }

        [Test]
        public void LbeRequiresDeviceStatusAndDeploysOnceAcrossRoomUpdates()
        {
            var root = new GameObject("LBE test probe");
            try
            {
                var probe = root.AddComponent<ArenaProbe>();
                int deployments = 0;
                probe.OnDomainDeployed += position =>
                {
                    Assert.AreEqual(Vector3.zero, position);
                    deployments++;
                };
                probe.SetRoomAnchor("lbe:origin");
                probe.ApplyEnterpriseLargeSpaceStatus(false);
                Assert.IsFalse(probe.SharedAnchorLocated);
                Assert.AreEqual(0, deployments);

                probe.ApplyEnterpriseLargeSpaceStatus(true);
                probe.SetRoomAnchor("LBE:ORIGIN");
                Assert.AreEqual(1, deployments);
                probe.ClearRoomAnchor();
                probe.SetRoomAnchor("");
                Assert.IsFalse(probe.IsLbeOriginMode);
                Assert.IsFalse(probe.SharedAnchorLocated);
                Assert.IsEmpty(probe.PublishedAnchorId);
                probe.SetRoomAnchor("lbe:origin");
                probe.ApplyEnterpriseLargeSpaceStatus(true);
                Assert.IsTrue(probe.SharedAnchorLocated);
                Assert.AreEqual("lbe:origin", probe.PublishedAnchorId);
                Assert.AreEqual(2, deployments);

                probe.ApplyEnterpriseLargeSpaceStatus(false);
                Assert.IsFalse(probe.AnchorLocated);
                Assert.IsFalse(probe.SharedAnchorLocated);
                Assert.IsEmpty(probe.PublishedAnchorId);
                probe.SetRoomAnchor("marker:0");
                probe.ApplyEnterpriseLargeSpaceStatus(true);
                Assert.IsFalse(probe.IsLbeOriginMode);
                Assert.AreEqual(2, deployments);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void FormatAndParseMarkerAnchorId_ValidatesBoundsAndRejectsInvalid()
        {
            Assert.AreEqual("marker:0", ArenaMarkerAligner.FormatMarkerAnchorId(0));
            Assert.AreEqual("marker:42", ArenaMarkerAligner.FormatMarkerAnchorId(42));

            Assert.IsTrue(ArenaMarkerAligner.TryParseMarkerAnchorId("marker:0", out int id0));
            Assert.AreEqual(0, id0);
            Assert.IsTrue(ArenaMarkerAligner.TryParseMarkerAnchorId("MARKER:128", out int id128));
            Assert.AreEqual(128, id128);

            Assert.IsFalse(ArenaMarkerAligner.TryParseMarkerAnchorId("", out _));
            Assert.IsFalse(ArenaMarkerAligner.TryParseMarkerAnchorId("marker:-1", out _));
            Assert.IsFalse(ArenaMarkerAligner.TryParseMarkerAnchorId("marker:abc", out _));
            Assert.IsFalse(ArenaMarkerAligner.TryParseMarkerAnchorId("11111111-2222-3333-4444-555555555555", out _));
        }

        [Test]
        public void ComputeArenaPoseFromMarker_FloorMarkerPreservesHeightAndLevelsPitchRoll()
        {
            // Flat floor marker rotated 90 deg around X so localZ points down/up and localY points along +Z,
            // plus intentional +4 deg tilt noise around X and Z to verify strict horizontal leveling.
            Quaternion floorBase = Quaternion.Euler(90f, 35f, 0f);
            Quaternion noisyRot = floorBase * Quaternion.Euler(4f, 0f, -3.5f);
            Vector3 markerPos = new Vector3(1.25f, 0.03f, -0.8f);

            bool ok = ArenaMarkerAligner.ComputeArenaPoseFromMarker(
                markerPos, noisyRot, out Vector3 arenaPos, out Quaternion arenaRot, out bool isFloor);

            Assert.IsTrue(ok);
            Assert.IsTrue(isFloor);
            Assert.AreEqual(markerPos.x, arenaPos.x, 1e-4f);
            Assert.AreEqual(markerPos.y, arenaPos.y, 1e-4f);
            Assert.AreEqual(markerPos.z, arenaPos.z, 1e-4f);
            // Strictly level (up vector == Vector3.up)
            Vector3 up = arenaRot * Vector3.up;
            Assert.AreEqual(0f, up.x, 1e-4f);
            Assert.AreEqual(1f, up.y, 1e-4f);
            Assert.AreEqual(0f, up.z, 1e-4f);
        }

        [Test]
        public void ComputeArenaPoseFromMarker_WallMarkerDropsToFloorYZeroAndLevelsYaw()
        {
            Quaternion wallRot = Quaternion.Euler(5f, 120f, -4f);
            Vector3 markerPos = new Vector3(-2.0f, 1.45f, 3.2f);

            bool ok = ArenaMarkerAligner.ComputeArenaPoseFromMarker(
                markerPos, wallRot, out Vector3 arenaPos, out Quaternion arenaRot, out bool isFloor);

            Assert.IsTrue(ok);
            Assert.IsFalse(isFloor);
            Assert.AreEqual(-2.0f, arenaPos.x, 1e-4f);
            Assert.AreEqual(0f, arenaPos.y, 1e-4f);
            Assert.AreEqual(3.2f, arenaPos.z, 1e-4f);
            Assert.AreEqual(0f, Mathf.Abs(Mathf.DeltaAngle(120f, arenaRot.eulerAngles.y)), 1.5f);
        }

        [Test]
        public void MarkerLockFilter_AveragesAcrossYawWraparoundRejectsOutliersAndFreezesAfterLock()
        {
            var filter = new MarkerLockFilter();
            filter.SetTargetMarkerId(0);

            // Wrong marker ID must be ignored
            Assert.IsFalse(filter.FeedSample(2, Vector3.zero, Quaternion.Euler(90f, 0f, 0f), 1.0f, out bool lockedWrong));
            Assert.IsFalse(lockedWrong);

            // Feed samples oscillating across 359 deg / 1 deg wraparound -> circular mean must be ~0 deg, NOT 180 deg!
            float[] yaws = { 359f, 1f, 358.5f, 1.5f, 359.5f, 0.5f };
            float t = 2.0f;
            for (int i = 0; i < yaws.Length; i++)
            {
                Vector3 pos = new Vector3(0.5f + (i % 2 == 0 ? 0.005f : -0.005f), 0.02f, 1.0f);
                Quaternion rot = Quaternion.Euler(0f, yaws[i], 0f);
                Assert.IsTrue(filter.FeedSample(0, pos, rot, t, out bool justLocked));
                if (i < yaws.Length - 1)
                    Assert.IsFalse(justLocked);
                else
                    Assert.IsTrue(justLocked);
                t += 0.08f;
            }

            Assert.IsTrue(filter.IsLocked);
            Assert.AreEqual(0, filter.LockedMarkerId);
            Assert.AreEqual(0.5f, filter.LockedPosition.x, 0.01f);
            Assert.Less(Mathf.Abs(Mathf.DeltaAngle(0f, filter.LockedRotation.eulerAngles.y)), 1.0f);

            // Once locked, further noisy marker frames must be ignored (freeze pose during gameplay)
            Vector3 lockedPosBefore = filter.LockedPosition;
            Assert.IsFalse(filter.FeedSample(0, new Vector3(9f, 0f, 9f), Quaternion.Euler(0f, 90f, 0f), t + 0.1f, out _));
            Assert.AreEqual(lockedPosBefore, filter.LockedPosition);

            // ResetLock unlocks cleanly
            filter.ResetLock();
            Assert.IsFalse(filter.IsLocked);
            Assert.AreEqual(-1, filter.LockedMarkerId);
        }
    }
}
