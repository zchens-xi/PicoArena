using System;
using UnityEngine;

namespace PicoArena
{
    // The old v1 record contains only the anchor-relative corners. Boundary data
    // is an independent backup in the tracking coordinates of the survey.
    [Serializable]
    internal sealed class ManualRecord
    {
        public string uuid, sample;
        public Vector2 size;
        public Vector3[] corners, boundary, boundaryCorners;

        internal bool HasAnchor => corners?.Length == 4 && Guid.TryParse(uuid, out var id) && id != Guid.Empty;
        internal bool HasBoundary => boundaryCorners?.Length == 4 && boundary != null && boundary.Length >= 3;
        internal bool Valid => Guid.TryParseExact(sample, "N", out var id) && id != Guid.Empty &&
            size.x >= 2 && size.x <= 20 && size.y >= 3 && size.y <= 20 && (HasAnchor || HasBoundary);

        internal bool TryProject(Pose frame, bool useBoundary, Vector3[] points, out Pose fitted)
        {
            fitted = default;
            var local = useBoundary ? boundaryCorners : corners;
            if (local?.Length != 4 || !(Mathf.Abs(Quaternion.Dot(frame.rotation, frame.rotation) - 1) < .01f))
                return false;
            for (int i = 0; i < 4; i++) points[i] = frame.position + frame.rotation * local[i];
            return ArenaSpace.TryFitCourt(points, out fitted, out Vector2 measured) &&
                Mathf.Abs(measured.x - size.x) <= ArenaSpace.CourtSizeTolerance + .001f &&
                Mathf.Abs(measured.y - size.y) <= ArenaSpace.CourtSizeTolerance + .001f;
        }
    }

    internal static class CourtRecovery
    {
        // SDK 3.4 dispatches all anchor operations by the exact Build.PRODUCT name.
        // The A8110 reports its firmware codename instead of the retail name.
        internal static string AnchorProduct(string model, string product) =>
            model == "A8110" && product == "Phoenix" ? "PICO 4" : product;

        // Match a custom perimeter, allowing a different first vertex and winding.
        // Reject ambiguous fits (e.g. a rectangle with two opposite headings).
        internal static bool TryMatchBoundary(Vector3[] before, Vector3[] after, out Pose change)
        {
            change = default;
            if (before == null || before.Length < 3 || before.Length > 512 || after?.Length != before.Length)
                return false;
            int n = before.Length;
            Vector3 a = Vector3.zero, b = Vector3.zero;
            for (int i = 0; i < n; i++) { a += before[i]; b += after[i]; }
            a /= n;
            b /= n;
            bool found = false;
            for (int start = 0; start < n; start++)
            for (int step = -1; step <= 1; step += 2)
            {
                float dot = 0, cross = 0;
                for (int i = 0; i < n; i++)
                {
                    Vector3 u = before[i] - a, v = after[(start + n + step * i) % n] - b;
                    dot += u.x * v.x + u.z * v.z;
                    cross += u.z * v.x - u.x * v.z;
                }
                if (!(dot * dot + cross * cross > n * n * .25f)) continue;
                var rotation = Quaternion.Euler(0, Mathf.Atan2(cross, dot) * Mathf.Rad2Deg, 0);
                Vector3 offset = b - rotation * a;
                bool match = true;
                for (int i = 0; i < n; i++)
                {
                    Vector3 delta = offset + rotation * before[i] - after[(start + n + step * i) % n];
                    if (!(delta.sqrMagnitude <= .03f * .03f)) { match = false; break; }
                }
                if (!match) continue;
                if (found) return false;
                change = new Pose(offset, rotation);
                found = true;
            }
            return found;
        }
    }

    internal sealed class CourtPoseStability
    {
        private Pose candidate;
        private float since;
        private int count;
        internal void Reset() => count = 0;

        internal bool Accept(Pose pose, float now)
        {
            if (count == 0 || Vector3.Distance(candidate.position, pose.position) > .025f ||
                Quaternion.Angle(candidate.rotation, pose.rotation) > .6f)
            {
                candidate = pose;
                since = now;
                count = 0;
            }
            return ++count >= 4 && now - since >= .6f;
        }
    }
}
