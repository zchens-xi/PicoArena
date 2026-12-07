using UnityEngine;

namespace PicoArena
{
    internal static class ArenaSpace
    {
        internal const float CourtMidline = 1.55f;
        internal const float SafetyHalfWidth = 2.9f;
        internal const float SafetyNearZ = -1.6f;
        internal const float SafetyFarZ = 4.7f;

        internal static Pose ApplyLocalAdjustment(Pose anchor, Vector3 translation, float yaw) =>
            new Pose(anchor.position + anchor.rotation * translation, anchor.rotation * Quaternion.Euler(0f, yaw, 0f));

        internal static bool InOnlineOrbBounds(Vector3 point) =>
            Mathf.Abs(point.x) <= 4.6f && point.y >= 0.05f && point.y <= 4.2f && point.z >= -3.6f && point.z <= 5.8f;

        internal static Quaternion HorizontalViewRotation(Quaternion rotation, Quaternion fallback)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude >= .0001f ? Quaternion.LookRotation(forward, Vector3.up) : fallback;
        }

        internal static bool InOpposingHalf(float z, bool red) => red ? z < CourtMidline : z > CourtMidline;

        internal static void NearestSafetyEdge(Vector3 head, out Vector3 edge, out Vector3 along, out float distance)
        {
            head.y = 0f;
            const float w = SafetyHalfWidth, cut = 0.22f;
            float near = SafetyNearZ, far = SafetyFarZ;
            Vector3 bestPoint = Vector3.zero, bestAlong = Vector3.right;
            float bestDistanceSq = float.PositiveInfinity;
            void Consider(float ax, float az, float bx, float bz)
            {
                Vector3 a = new Vector3(ax, 0f, az), segment = new Vector3(bx - ax, 0f, bz - az);
                Vector3 point = a + segment * Mathf.Clamp01(Vector3.Dot(head - a, segment) / segment.sqrMagnitude);
                float sq = (point - head).sqrMagnitude;
                if (sq >= bestDistanceSq)
                    return;
                bestDistanceSq = sq;
                bestPoint = point;
                bestAlong = segment.normalized;
            }
            Consider(-w + cut, near, w - cut, near);
            Consider(w - cut, near, w, near + cut);
            Consider(w, near + cut, w, far - cut);
            Consider(w, far - cut, w - cut, far);
            Consider(w - cut, far, -w + cut, far);
            Consider(-w + cut, far, -w, far - cut);
            Consider(-w, far - cut, -w, near + cut);
            Consider(-w, near + cut, -w + cut, near);
            Consider(-w, CourtMidline, w, CourtMidline);
            edge = bestPoint;
            along = bestAlong;
            distance = Mathf.Sqrt(bestDistanceSq);
        }

        internal static Ray ToArenaRay(Matrix4x4 worldToArena, Ray worldRay) =>
            new Ray(worldToArena.MultiplyPoint3x4(worldRay.origin),
                worldToArena.MultiplyVector(worldRay.direction).normalized);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool IsFinite(Vector3 value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

        internal static Vector3 PracticeSidebarDirection(Vector3 heading)
        {
            const float angle = 25f * Mathf.Deg2Rad;
            float cos = Mathf.Cos(angle);
            float sin = Mathf.Sin(angle);
            Vector3 safeHeading = (!IsFinite(heading) || heading.sqrMagnitude < 1e-8f || !IsFinite(heading.sqrMagnitude))
                ? Vector3.forward
                : heading;
            Vector3 rotated = safeHeading * cos + Vector3.Cross(Vector3.up, safeHeading) * sin;
            if (!IsFinite(rotated) || rotated.sqrMagnitude < 1e-8f)
                return Vector3.forward * cos + Vector3.Cross(Vector3.up, Vector3.forward) * sin;
            return rotated;
        }

        internal static bool ProjectPracticeFloor(Ray floorRay, Vector3 player, float extraDistance, out Vector3 point)
        {
            point = default;
            if (!IsFinite(floorRay.origin) || !IsFinite(floorRay.direction)
                || !IsFinite(player) || !IsFinite(extraDistance))
            {
                return false;
            }
            if (floorRay.origin.y <= 0f || floorRay.direction.y >= -0.0001f)
                return false;

            float hitDist = -floorRay.origin.y / floorRay.direction.y;
            if (!IsFinite(hitDist) || hitDist < 0f)
                return false;

            Vector3 projected = floorRay.GetPoint(hitDist);
            projected.y = 0f;
            if (!IsFinite(projected))
                return false;

            player.y = 0f;
            Vector3 direction = projected - player;
            float dirSqr = direction.sqrMagnitude;
            if (extraDistance > 0f && dirSqr > 0.0001f && IsFinite(dirSqr))
                projected += direction.normalized * extraDistance;

            if (!IsFinite(projected))
                return false;

            point = projected;
            return true;
        }

        internal static bool IntersectShield(Ray ray, Vector3 center, Vector3 normal, float limit, out float distance)
        {
            const float blockRadius = HadoMeshFactory.ShieldFaceRadius;
            distance = 0f;
            if (limit < 0f || !IsFinite(limit)
                || !IsFinite(ray.origin) || !IsFinite(ray.direction)
                || !IsFinite(center) || !IsFinite(normal))
            {
                return false;
            }

            float approach = Vector3.Dot(ray.direction, normal);
            if (!IsFinite(approach) || Mathf.Abs(approach) < 0.0001f)
                return false;

            float hitDistance = Vector3.Dot(center - ray.origin, normal) / approach;
            if (!IsFinite(hitDistance) || hitDistance < 0f || hitDistance > limit)
                return false;

            Vector3 hitPoint = ray.GetPoint(hitDistance);
            if (!IsFinite(hitPoint))
                return false;

            float offsetSqr = (hitPoint - center).sqrMagnitude;
            if (!IsFinite(offsetSqr) || offsetSqr > blockRadius * blockRadius)
                return false;

            distance = hitDistance;
            return true;
        }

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
