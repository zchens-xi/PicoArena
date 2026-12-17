using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class HoldDeployTrackerTests
    {
        [Test]
        public void InitialHold_TriggersAt08SecondsAndLatchesWaitingRelease()
        {
            var tracker = new HoldDeployTracker();

            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: false, 0.40f));
            Assert.IsTrue(tracker.IsCharging);
            Assert.IsFalse(tracker.IsRecalibrating);
            Assert.That(tracker.ChargeProgress, Is.EqualTo(0.5f).Within(1e-4f));

            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: false, 0.39f));
            Assert.That(tracker.ChargeProgress, Is.LessThan(1f));

            Assert.AreEqual(HoldDeployAction.TriggerInitial, tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: false, 0.02f));
            Assert.IsTrue(tracker.WaitingRelease);
            Assert.IsFalse(tracker.IsCharging);
            Assert.That(tracker.ChargeProgress, Is.EqualTo(0f).Within(1e-5f));

            // Holding continuously after trigger must stay latched until button released
            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(true, anchored: true, combatActive: false, requestInFlight: false, 2.0f));
            Assert.IsTrue(tracker.WaitingRelease);

            // Release clears WaitingRelease
            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(false, anchored: true, combatActive: false, requestInFlight: false, 0.02f));
            Assert.IsFalse(tracker.WaitingRelease);
        }

        [Test]
        public void RecalibrateHold_Requires12SecondsWhenAnchored()
        {
            var tracker = new HoldDeployTracker();

            // At 0.85s (past 0.8s initial threshold) recalibration must still be charging
            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(true, anchored: true, combatActive: false, requestInFlight: false, 0.85f));
            Assert.IsTrue(tracker.IsCharging);
            Assert.IsTrue(tracker.IsRecalibrating);
            Assert.That(tracker.ChargeProgress, Is.LessThan(1f));

            Assert.AreEqual(HoldDeployAction.TriggerRecalibrate, tracker.Advance(true, anchored: true, combatActive: false, requestInFlight: false, 0.36f));
            Assert.IsTrue(tracker.WaitingRelease);
            Assert.That(tracker.ChargeProgress, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void EarlyRelease_CancelsAndDecaysProgressToZero()
        {
            var tracker = new HoldDeployTracker();

            tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: false, 0.40f);
            float midProgress = tracker.ChargeProgress;
            Assert.That(midProgress, Is.EqualTo(0.5f).Within(1e-4f));

            // First frame released returns Canceled and decays by DecayRatePerSecond * dt
            HoldDeployAction act = tracker.Advance(false, anchored: false, combatActive: false, requestInFlight: false, 0.10f);
            Assert.AreEqual(HoldDeployAction.Canceled, act);
            Assert.IsFalse(tracker.IsCharging);
            Assert.That(tracker.ChargeProgress, Is.EqualTo(midProgress - HoldDeployTracker.DecayRatePerSecond * 0.10f).Within(1e-4f));

            // Subsequent unheld frames return None until 0
            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(false, anchored: false, combatActive: false, requestInFlight: false, 0.50f));
            Assert.That(tracker.ChargeProgress, Is.EqualTo(0f).Within(1e-5f));
        }

        [Test]
        public void CombatAndInFlight_BlockAndCancelActiveCharge()
        {
            var tracker = new HoldDeployTracker();

            // Cannot start recalibrate during active combat when already anchored
            Assert.AreEqual(HoldDeployAction.None, tracker.Advance(true, anchored: true, combatActive: true, requestInFlight: false, 0.50f));
            Assert.IsFalse(tracker.IsCharging);
            Assert.That(tracker.ChargeProgress, Is.EqualTo(0f).Within(1e-5f));

            // Start charging while out of combat, then combat begins -> Canceled
            tracker.Advance(true, anchored: true, combatActive: false, requestInFlight: false, 0.60f);
            Assert.IsTrue(tracker.IsCharging);
            Assert.AreEqual(HoldDeployAction.Canceled, tracker.Advance(true, anchored: true, combatActive: true, requestInFlight: false, 0.05f));
            Assert.IsFalse(tracker.IsCharging);

            // Request in flight cancels an active initial charge
            tracker.Reset();
            tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: false, 0.40f);
            Assert.AreEqual(HoldDeployAction.Canceled, tracker.Advance(true, anchored: false, combatActive: false, requestInFlight: true, 0.05f));
            Assert.IsFalse(tracker.IsCharging);
        }

        [Test]
        public void IndicatorVisibility_RequiresAnActiveHoldNotJustAnUnanchoredRoom()
        {
            Assert.IsFalse(HoldDeployTracker.ShouldShowIndicator(false, true, false, false, 0f));
            Assert.IsFalse(HoldDeployTracker.ShouldShowIndicator(false, false, true, false, 0f));
            Assert.IsTrue(HoldDeployTracker.ShouldShowIndicator(false, false, false, false, 0f));
            Assert.IsTrue(HoldDeployTracker.ShouldShowIndicator(true, true, true, false, 0f));
            Assert.IsTrue(HoldDeployTracker.ShouldShowIndicator(false, true, true, true, 0f));
            Assert.IsTrue(HoldDeployTracker.ShouldShowIndicator(false, true, true, false, 0.01f));
        }

        [Test]
        public void LongPressBoundary_IsExactlyInitialHoldSeconds()
        {
            Assert.IsFalse(HoldDeployTracker.IsLongPress(10.0, 10.799));
            Assert.IsTrue(HoldDeployTracker.IsLongPress(10.0, 10.81));
            Assert.IsTrue(HoldDeployTracker.IsLongPress(10.0, 11.5));
        }
    }
}
