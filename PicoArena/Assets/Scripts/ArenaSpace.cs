using UnityEngine;

namespace PicoArena
{
    internal static class ArenaSpace
    {
        internal static Ray ToArenaRay(Matrix4x4 worldToArena, Ray worldRay) =>
            new Ray(worldToArena.MultiplyPoint3x4(worldRay.origin),
                worldToArena.MultiplyVector(worldRay.direction).normalized);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool IsFinite(Vector3 value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

        internal static bool Intersect(Ray ray, Vector3 center, float radius, float limit, out float distance)
        {
            distance = 0f;
            if (radius < 0f || limit < 0f
                || !IsFinite(radius) || !IsFinite(limit)
                || !IsFinite(ray.origin) || !IsFinite(ray.direction) || !IsFinite(center))
            {
                return false;
            }

            Vector3 offset = ray.origin - center;
            float outside = offset.sqrMagnitude - radius * radius;
            float along = Vector3.Dot(offset, ray.direction);
            float discriminant = along * along - outside;
            if (!IsFinite(outside) || !IsFinite(along) || !IsFinite(discriminant))
                return false;
            if (outside <= 0f)
                return true;
            if (along >= 0f || discriminant < 0f)
                return false;
            distance = -along - Mathf.Sqrt(discriminant);
            if (!IsFinite(distance))
            {
                distance = 0f;
                return false;
            }
            return distance <= limit;
        }

        internal static bool IntersectLocalBox(Ray arenaRay, Transform arenaRoot, Transform boxTransform,
            Vector3 halfExtents, float limit, out float distance)
        {
            distance = 0f;
            if (!arenaRoot || !boxTransform)
                return false;

            Vector3 worldOrigin = arenaRoot.TransformPoint(arenaRay.origin);
            Vector3 worldDir = arenaRoot.TransformDirection(arenaRay.direction);
            Vector3 localOrigin = boxTransform.InverseTransformPoint(worldOrigin);
            Vector3 localDir = boxTransform.InverseTransformDirection(worldDir);
            if (localDir.sqrMagnitude < 1e-8f)
                return false;

            var localRay = new Ray(localOrigin, localDir);
            var bounds = new Bounds(Vector3.zero, halfExtents * 2f);
            if (!bounds.IntersectRay(localRay, out float localDist))
                return false;

            Vector3 hitWorld = boxTransform.TransformPoint(localRay.GetPoint(localDist));
            Vector3 hitArena = arenaRoot.InverseTransformPoint(hitWorld);
            distance = Mathf.Max(0f, Vector3.Dot(hitArena - arenaRay.origin, arenaRay.direction));
            return distance <= limit;
        }

        internal static Quaternion SafeLookRotation(Vector3 forward, Vector3 upwards) =>
            SafeLookRotation(forward, upwards, Quaternion.identity);

        internal static Quaternion SafeLookRotation(Vector3 forward, Vector3 upwards, Quaternion fallback)
        {
            float fSqr = forward.sqrMagnitude;
            if (!(fSqr >= 1e-6f) || float.IsInfinity(fSqr))
                return fallback;

            Vector3 fwd = forward.normalized;
            float uSqr = upwards.sqrMagnitude;
            Vector3 up = (uSqr >= 1e-6f && !float.IsInfinity(uSqr)) ? upwards.normalized : Vector3.up;
            if (Mathf.Abs(Vector3.Dot(fwd, up)) > 0.9995f)
                up = Mathf.Abs(fwd.y) < 0.9f ? Vector3.up : Vector3.forward;

            return Quaternion.LookRotation(fwd, up);
        }

        internal static void ProjectFloorPose(Vector3 headPosition, Vector3 headForward, float distance,
            out Vector3 floorPosition, out Quaternion floorRotation)
        {
            float hx = IsFinite(headPosition.x) ? headPosition.x : 0f;
            float hz = IsFinite(headPosition.z) ? headPosition.z : 0f;
            float fx = IsFinite(headForward.x) ? headForward.x : 0f;
            float fz = IsFinite(headForward.z) ? headForward.z : 0f;
            float dist = IsFinite(distance) ? distance : 0f;

            Vector3 fwd = new Vector3(fx, 0f, fz);
            if (fwd.sqrMagnitude < 1e-4f || !IsFinite(fwd.sqrMagnitude))
                fwd = Vector3.forward;
            else
                fwd.Normalize();

            floorPosition = new Vector3(hx, 0f, hz) + fwd * dist;
            if (!IsFinite(floorPosition))
                floorPosition = Vector3.zero;
            floorRotation = SafeLookRotation(fwd, Vector3.up);
        }
    }
}
