using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private const float BoundaryWarningDistance = 0.65f;
        private const float ReturnToCourtDelay = 0.22f;
        private bool safetyFireLocked;
        private float safetyLockUntil;
        private float nextBoundaryAudioAt;

        private void UpdateMrCourtSafety()
        {
            bool active = !isDesktop && (flowState == FlowState.Countdown || flowState == FlowState.Playing);
            if (!active)
            {
                safetyFireLocked = false;
                safetyLockUntil = 0f;
                stage.SetCourtSafety(false, default, default, 0f, false, view.transform);
                return;
            }

            Vector3 head = stage.Root.InverseTransformPoint(view.transform.position);
            bool online = selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom;
            bool crossed = online && ArenaSpace.InOpposingHalf(head.z, LocalPrismRed);
            if (crossed)
                safetyLockUntil = stageTime + ReturnToCourtDelay;
            safetyFireLocked = online && stageTime < safetyLockUntil;

            ArenaSpace.NearestSafetyEdge(head, out Vector3 edge, out Vector3 along, out float distance);
            float intensity = Mathf.SmoothStep(0f, 1f, 1f - Mathf.Clamp01(distance / BoundaryWarningDistance));
            if (intensity > 0f && stageTime >= nextBoundaryAudioAt)
            {
                nextBoundaryAudioAt = stageTime + Mathf.Lerp(1.25f, 0.64f, intensity);
                audioFx?.PlayBoundaryPulse(stage.Root.TransformPoint(edge));
            }
            stage.SetCourtSafety(true, edge, along, intensity, safetyFireLocked, view.transform);
        }
    }
}
