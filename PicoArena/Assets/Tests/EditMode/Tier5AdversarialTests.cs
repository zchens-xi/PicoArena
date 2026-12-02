using System;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class Tier5AdversarialTests
    {
        [Test]
        public void HoldDeployTracker_PreservesIsRecalibratingWhileAnchorRequestIsInFlight()
        {
            var tracker = new HoldDeployTracker();
            HoldDeployAction action0 = tracker.Advance(
                buttonHeld: true,
                anchored: true,
                combatActive: false,
                requestInFlight: false,
                deltaTime: 1.25f);

            Assert.AreEqual(HoldDeployAction.TriggerRecalibrate, action0);
            Assert.IsTrue(tracker.IsRecalibrating);

            // Next frame: button still held while anchor request is now in flight -> WaitingRelease must NOT wipe
            // IsRecalibrating if anchorGuideLabel relies on it while anchorRequested is true.
            HoldDeployAction action1 = tracker.Advance(
                buttonHeld: true,
                anchored: true,
                combatActive: false,
                requestInFlight: true,
                deltaTime: 0.016f);

            Assert.AreEqual(HoldDeployAction.None, action1);
            Assert.IsTrue(tracker.IsRecalibrating,
                "IsRecalibrating must remain true while waiting for recalibration anchor request to finish");

            // Button released while request still in flight -> IsRecalibrating remains true until request completes
            HoldDeployAction action2 = tracker.Advance(
                buttonHeld: false,
                anchored: true,
                combatActive: false,
                requestInFlight: true,
                deltaTime: 0.016f);

            Assert.AreEqual(HoldDeployAction.None, action2);
            Assert.IsFalse(tracker.WaitingRelease);
            Assert.IsTrue(tracker.IsRecalibrating,
                "IsRecalibrating must remain true until anchor request completes");

            // Request finished and button released -> IsRecalibrating clears cleanly
            HoldDeployAction action3 = tracker.Advance(
                buttonHeld: false,
                anchored: true,
                combatActive: false,
                requestInFlight: false,
                deltaTime: 0.016f);

            Assert.AreEqual(HoldDeployAction.None, action3);
            Assert.IsFalse(tracker.IsRecalibrating);
        }

        [Test]
        public void ArenaSpace_Intersect_RejectsNegativeRadiusAndSanitizesNaN()
        {
            var ray = new Ray(Vector3.zero, Vector3.forward);
            bool negHit = ArenaSpace.Intersect(ray, new Vector3(0f, 0f, 5f), -1.0f, 100f, out float negDist);
            Assert.IsFalse(negHit, "Negative radius must not alias to positive abs(radius) sphere");
            Assert.AreEqual(0f, negDist);

            var nanRay = new Ray(new Vector3(float.NaN, 0f, 0f), Vector3.forward);
            bool nanHit = ArenaSpace.Intersect(nanRay, Vector3.zero, 1.0f, 10f, out float nanDist);
            Assert.IsFalse(nanHit);
            Assert.IsFalse(float.IsNaN(nanDist), "Intersect must reset distance to finite 0f on NaN inputs");
        }

        [Test]
        public void ArenaSpace_ProjectFloorPose_SanitizesNaNHeadInputs()
        {
            ArenaSpace.ProjectFloorPose(
                new Vector3(float.NaN, 1.6f, float.PositiveInfinity),
                new Vector3(float.NaN, 0f, 1f),
                2.0f,
                out Vector3 floorPos,
                out Quaternion floorRot);

            Assert.IsFalse(float.IsNaN(floorPos.x) || float.IsInfinity(floorPos.x));
            Assert.IsFalse(float.IsNaN(floorPos.z) || float.IsInfinity(floorPos.z));
            Assert.IsFalse(float.IsNaN(floorRot.x) || float.IsNaN(floorRot.w));
        }

        [Test]
        public void ArenaLanSync_EncodeAndDecodeFixedId_HandleNullAndNulPadding()
        {
            var buf = new byte[16];
            Assert.DoesNotThrow(() => ArenaLanSync.EncodeFixedId(null, buf, 0));
            string emptyDecoded = ArenaLanSync.DecodeFixedId(buf, 0);
            Assert.AreEqual(string.Empty, emptyDecoded);

            byte[] nulPadded = { (byte)'a', (byte)'b', (byte)'c', 0, (byte)'d', 0, 0, 0 };
            string decoded = ArenaLanSync.DecodeFixedId(nulPadded, 0);
            Assert.IsFalse(decoded.Contains("\0"), "DecodeFixedId must strip NUL padding bytes");
            Assert.AreEqual("abc", decoded);
        }
    }
}
