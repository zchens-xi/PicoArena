using System;
using System.Globalization;
using UnityEngine;

namespace PicoArena
{
    /// <summary>
    /// Pure-math offline ArUco marker co-location helper for PICO 4 Ultra Enterprise.
    /// Converts detected 6DoF marker poses (either flat on the arena floor or upright on a wall/stand)
    /// into a strictly level Unity arena origin and applies a multi-frame stability filter before locking.
    /// Zero cloud dependency, zero App ID requirement.
    /// </summary>
    internal static class ArenaMarkerAligner
    {
        internal const int DefaultMarkerId = 0;
        internal const int MinMarkerId = 0;
        internal const int MaxMarkerId = 9999;
        internal const int RequiredStableSamples = 6;
        internal const float MaxPositionSpreadMeters = 0.055f;
        internal const float MaxYawSpreadDegrees = 4.5f;
        internal const float SampleStaleSeconds = 2.0f;
        internal const string LbeOriginAnchorId = "lbe:origin";

        private const string Prefix = "marker:";

        internal static bool IsLbeOriginAnchorId(string anchorId)
        {
            return !string.IsNullOrWhiteSpace(anchorId)
                && string.Equals(anchorId.Trim(), LbeOriginAnchorId, StringComparison.OrdinalIgnoreCase);
        }

        internal static string FormatMarkerAnchorId(int markerId)
        {
            int clamped = Mathf.Clamp(markerId, MinMarkerId, MaxMarkerId);
            return Prefix + clamped.ToString(CultureInfo.InvariantCulture);
        }

        internal static bool TryParseMarkerAnchorId(string anchorId, out int markerId)
        {
            markerId = -1;
            if (string.IsNullOrWhiteSpace(anchorId))
                return false;
            string s = anchorId.Trim();
            if (!s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
                return false;
            string num = s.Substring(Prefix.Length);
            if (num.Length == 0 || num.Length > 4)
                return false;
            if (!int.TryParse(num, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                return false;
            if (parsed < MinMarkerId || parsed > MaxMarkerId)
                return false;
            markerId = parsed;
            return true;
        }

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        private static bool IsFinite(Vector3 v) => IsFinite(v.x) && IsFinite(v.y) && IsFinite(v.z);

        private static bool IsFinite(Quaternion q)
        {
            if (!IsFinite(q.x) || !IsFinite(q.y) || !IsFinite(q.z) || !IsFinite(q.w))
                return false;
            float sq = q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w;
            return sq >= 1e-6f && IsFinite(sq);
        }

        /// <summary>
        /// Projects a detected ArUco marker pose (already in Unity left-handed Floor tracking space,
        /// as delivered by PICO Enterprise MarkerInfoCallback) into a level horizontal arena pose.
        /// - Flat floor marker (|localZ.y| > 0.70): arena origin sits at markerPos (preserving exact
        ///   physical floor height across headsets!) and +Z follows the paper top arrow (localY).
        /// - Upright wall/stand marker (|localZ.y| <= 0.70): arena origin drops to Floor Y=0 and +Z
        ///   follows the horizontal paper normal (localZ).
        /// </summary>
        internal static bool ComputeArenaPoseFromMarker(
            Vector3 markerPos,
            Quaternion markerRot,
            out Vector3 arenaPos,
            out Quaternion arenaRot,
            out bool isFloorMarker)
        {
            arenaPos = Vector3.zero;
            arenaRot = Quaternion.identity;
            isFloorMarker = true;

            if (!IsFinite(markerPos) || !IsFinite(markerRot))
                return false;

            // Reject physically impossible poses (> 40m away from headset origin)
            if (markerPos.sqrMagnitude > 1600f)
                return false;

            Quaternion normRot = Quaternion.Normalize(markerRot);
            Vector3 localY = normRot * Vector3.up;
            Vector3 localZ = normRot * Vector3.forward;

            isFloorMarker = Mathf.Abs(localZ.y) > 0.70f;

            Vector3 flatFwd;
            if (isFloorMarker)
            {
                flatFwd = new Vector3(localY.x, 0f, localY.z);
                if (flatFwd.sqrMagnitude < 1e-4f)
                {
                    Vector3 localX = normRot * Vector3.right;
                    flatFwd = Vector3.Cross(localX, Vector3.up);
                    flatFwd.y = 0f;
                }
                arenaPos = markerPos;
            }
            else
            {
                flatFwd = new Vector3(localZ.x, 0f, localZ.z);
                if (flatFwd.sqrMagnitude < 1e-4f)
                {
                    Vector3 localX = normRot * Vector3.right;
                    flatFwd = Vector3.Cross(localX, Vector3.up);
                    flatFwd.y = 0f;
                }
                arenaPos = new Vector3(markerPos.x, 0f, markerPos.z);
            }

            if (flatFwd.sqrMagnitude < 1e-4f)
                return false;

            arenaRot = ArenaSpace.SafeLookRotation(flatFwd.normalized, Vector3.up);
            return true;
        }
    }

    /// <summary>
    /// Accumulates consecutive low-jitter marker detections and locks the averaged level arena pose.
    /// Once locked, incoming marker frames are ignored until ResetLock() is called so players never
    /// experience sudden arena jumps mid-match.
    /// </summary>
    internal sealed class MarkerLockFilter
    {
        internal int TargetMarkerId { get; private set; } = -1; // -1 = accept any valid marker ID
        internal bool IsLocked { get; private set; }
        internal int LockedMarkerId { get; private set; } = -1;
        internal Vector3 LockedPosition { get; private set; }
        internal Quaternion LockedRotation { get; private set; } = Quaternion.identity;
        internal bool LockedIsFloor { get; private set; } = true;

        internal int ActiveCandidateId { get; private set; } = -1;
        internal int SampleCount { get; private set; }
        internal float Progress => IsLocked
            ? 1f
            : Mathf.Clamp01((float)SampleCount / ArenaMarkerAligner.RequiredStableSamples);

        private Vector3 sumPos;
        private float sumSinYaw;
        private float sumCosYaw;
        private int floorVotes;
        private float lastSampleAt = float.NegativeInfinity;

        internal void SetTargetMarkerId(int markerId)
        {
            int next = markerId >= 0 ? Mathf.Clamp(markerId, ArenaMarkerAligner.MinMarkerId, ArenaMarkerAligner.MaxMarkerId) : -1;
            if (TargetMarkerId == next)
                return;
            TargetMarkerId = next;
            if (IsLocked && TargetMarkerId >= 0 && LockedMarkerId != TargetMarkerId)
                ResetLock();
            else if (!IsLocked && TargetMarkerId >= 0 && ActiveCandidateId != TargetMarkerId)
                ClearSamples();
        }

        internal void ResetLock()
        {
            IsLocked = false;
            LockedMarkerId = -1;
            LockedPosition = Vector3.zero;
            LockedRotation = Quaternion.identity;
            LockedIsFloor = true;
            ClearSamples();
        }

        private void ClearSamples()
        {
            ActiveCandidateId = -1;
            SampleCount = 0;
            sumPos = Vector3.zero;
            sumSinYaw = 0f;
            sumCosYaw = 0f;
            floorVotes = 0;
            lastSampleAt = float.NegativeInfinity;
        }

        internal bool FeedSample(int markerId, Vector3 markerPos, Quaternion markerRot, float nowSec, out bool justLocked)
        {
            justLocked = false;
            if (IsLocked)
                return false;
            if (markerId < ArenaMarkerAligner.MinMarkerId || markerId > ArenaMarkerAligner.MaxMarkerId)
                return false;
            if (TargetMarkerId >= 0 && markerId != TargetMarkerId)
                return false;
            if (!ArenaMarkerAligner.ComputeArenaPoseFromMarker(markerPos, markerRot, out Vector3 posePos, out Quaternion poseRot, out bool isFloor))
                return false;

            float yawRad = poseRot.eulerAngles.y * Mathf.Deg2Rad;
            float sinY = Mathf.Sin(yawRad);
            float cosY = Mathf.Cos(yawRad);

            bool stale = SampleCount > 0 && (nowSec - lastSampleAt) > ArenaMarkerAligner.SampleStaleSeconds;
            if (SampleCount == 0 || ActiveCandidateId != markerId || stale)
            {
                ActiveCandidateId = markerId;
                SampleCount = 1;
                sumPos = posePos;
                sumSinYaw = sinY;
                sumCosYaw = cosY;
                floorVotes = isFloor ? 1 : 0;
                lastSampleAt = nowSec;
                return true;
            }

            Vector3 meanPos = sumPos / SampleCount;
            float meanYawDeg = Mathf.Atan2(sumSinYaw, sumCosYaw) * Mathf.Rad2Deg;
            float sampleYawDeg = poseRot.eulerAngles.y;
            float posDelta = Vector3.Distance(meanPos, posePos);
            float yawDelta = Mathf.Abs(Mathf.DeltaAngle(meanYawDeg, sampleYawDeg));

            if (posDelta > ArenaMarkerAligner.MaxPositionSpreadMeters || yawDelta > ArenaMarkerAligner.MaxYawSpreadDegrees)
            {
                // Head moved rapidly or outlier frame detected -> restart clean window from latest observation
                ActiveCandidateId = markerId;
                SampleCount = 1;
                sumPos = posePos;
                sumSinYaw = sinY;
                sumCosYaw = cosY;
                floorVotes = isFloor ? 1 : 0;
                lastSampleAt = nowSec;
                return true;
            }

            SampleCount++;
            sumPos += posePos;
            sumSinYaw += sinY;
            sumCosYaw += cosY;
            if (isFloor)
                floorVotes++;
            lastSampleAt = nowSec;

            if (SampleCount >= ArenaMarkerAligner.RequiredStableSamples)
            {
                LockedPosition = sumPos / SampleCount;
                float finalYawDeg = Mathf.Atan2(sumSinYaw, sumCosYaw) * Mathf.Rad2Deg;
                LockedRotation = Quaternion.Euler(0f, finalYawDeg, 0f);
                LockedMarkerId = markerId;
                LockedIsFloor = floorVotes * 2 >= SampleCount;
                IsLocked = true;
                justLocked = true;
            }
            return true;
        }
    }
}
