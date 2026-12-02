using UnityEngine;

namespace PicoArena
{
    internal static class ArenaSpace
    {
        internal static Ray ToArenaRay(Matrix4x4 worldToArena, Ray worldRay) =>
            new Ray(worldToArena.MultiplyPoint3x4(worldRay.origin),
                worldToArena.MultiplyVector(worldRay.direction).normalized);

        internal static bool Intersect(Ray ray, Vector3 center, float radius, float limit, out float distance)
        {
            Vector3 offset = ray.origin - center;
            float outside = offset.sqrMagnitude - radius * radius;
            float along = Vector3.Dot(offset, ray.direction);
            float discriminant = along * along - outside;
            distance = 0f;
            if (outside <= 0f)
                return true;
            if (along >= 0f || discriminant < 0f)
                return false;
            distance = -along - Mathf.Sqrt(discriminant);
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
            Vector3 fwd = new Vector3(headForward.x, 0f, headForward.z);
            if (fwd.sqrMagnitude < 1e-4f)
                fwd = Vector3.forward;
            else
                fwd.Normalize();

            floorPosition = new Vector3(headPosition.x, 0f, headPosition.z) + fwd * distance;
            floorRotation = SafeLookRotation(fwd, Vector3.up);
        }
    }
}
