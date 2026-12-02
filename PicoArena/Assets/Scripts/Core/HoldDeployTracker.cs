using UnityEngine;

namespace PicoArena
{
    internal enum HoldDeployAction
    {
        None,
        TriggerInitial,
        TriggerRecalibrate,
        Canceled
    }

    /// <summary>
    /// Pure state machine for Hold-A MR domain deployment (0.8s initial, 1.2s recalibrate).
    /// Extracted from ArenaProbe so hold timing rules remain completely decoupled from PICO SDK.
    /// </summary>
    internal sealed class HoldDeployTracker
    {
        internal const float InitialHoldSeconds = 0.8f;
        internal const float RecalibrateHoldSeconds = 1.2f;
        internal const float DecayRatePerSecond = 2.6f;

        internal float ChargeProgress { get; private set; }
        internal bool IsCharging { get; private set; }
        internal bool IsRecalibrating { get; private set; }
        internal bool WaitingRelease { get; private set; }

        internal void Reset()
        {
            ChargeProgress = 0f;
            IsCharging = false;
            IsRecalibrating = false;
            WaitingRelease = false;
        }

        internal HoldDeployAction Advance(bool buttonHeld, bool anchored, bool combatActive, bool requestInFlight, float deltaTime)
        {
            float dt = Mathf.Max(0f, deltaTime);

            if (WaitingRelease)
            {
                if (!buttonHeld)
                    WaitingRelease = false;
                IsCharging = false;
                IsRecalibrating = false;
                ChargeProgress = 0f;
                return HoldDeployAction.None;
            }

            if (requestInFlight || (anchored && combatActive))
            {
                bool wasCharging = IsCharging;
                IsCharging = false;
                IsRecalibrating = false;
                if (ChargeProgress > 0f)
                    ChargeProgress = Mathf.Max(0f, ChargeProgress - DecayRatePerSecond * dt);
                return wasCharging ? HoldDeployAction.Canceled : HoldDeployAction.None;
            }

            if (buttonHeld)
            {
                IsCharging = true;
                IsRecalibrating = anchored;
                float requiredSeconds = anchored ? RecalibrateHoldSeconds : InitialHoldSeconds;
                ChargeProgress = Mathf.Clamp01(ChargeProgress + dt / requiredSeconds);
                if (ChargeProgress >= 1f)
                {
                    WaitingRelease = true;
                    IsCharging = false;
                    ChargeProgress = 0f;
                    return anchored ? HoldDeployAction.TriggerRecalibrate : HoldDeployAction.TriggerInitial;
                }
                return HoldDeployAction.None;
            }

            bool canceled = IsCharging;
            IsCharging = false;
            if (ChargeProgress > 0f)
            {
                ChargeProgress = Mathf.Max(0f, ChargeProgress - DecayRatePerSecond * dt);
                if (ChargeProgress <= 0f)
                    IsRecalibrating = false;
            }
            else
            {
                IsRecalibrating = false;
            }
            return canceled ? HoldDeployAction.Canceled : HoldDeployAction.None;
        }
    }
}
