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

        internal enum DragAxis { Undecided, Floor, Height }

        internal static DragAxis ResolveCornerDrag(Vector3 delta, DragAxis locked)
        {
            if (locked != DragAxis.Undecided) return locked;
            float horizontal = new Vector2(delta.x, delta.z).magnitude;
            float vertical = Mathf.Abs(delta.y);
            if (Mathf.Max(horizontal, vertical) < .025f) return DragAxis.Undecided;
            if (horizontal > vertical * 1.25f) return DragAxis.Floor;
            if (vertical > horizontal * 1.25f) return DragAxis.Height;
            return DragAxis.Undecided;
        }

        internal const float CourtSizeTolerance = 0.30f;
        internal const float CornerSnapDistance = 0.50f;

        internal static bool TryFitCourt(Vector3[] corners, out Pose pose, out Vector2 size)
        {
            return TryFitCourt(corners, out pose, out size, out float maxError) &&
                maxError <= CourtSizeTolerance;
        }

        internal static bool TryFitCourtGeometry(Vector3[] corners, out Pose pose, out Vector2 size)
        {
            return TryFitCourt(corners, out pose, out size, out _);
        }

        internal static bool TryFitCourt(Vector3[] corners, out Pose pose, out Vector2 size, out float maxError)
        {
            pose = default;
            size = default;
            maxError = float.PositiveInfinity;
            if (corners == null || corners.Length != 4)
                return false;

            Vector3 blue = (corners[0] + corners[1]) * 0.5f;
            Vector3 red = (corners[2] + corners[3]) * 0.5f;
            Vector3 forward = Vector3.ProjectOnPlane(red - blue, Vector3.up);
            float length = forward.magnitude;
            if (!IsFinite(length) || length < 3f || length > 20f)
                return false;

            Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
            Vector3 right = rotation * Vector3.right;
            float width = Vector3.Dot((corners[1] - corners[0] + corners[2] - corners[3]) * 0.5f, right);
            if (!IsFinite(width) || width < 2f || width > 20f)
                return false;

            Vector3 center = (blue + red) * 0.5f;
            maxError = 0f;
            for (int i = 0; i < corners.Length; i++)
            {
                float x = (i == 1 || i == 2 ? 1f : -1f) * width * 0.5f;
                float z = (i >= 2 ? 1f : -1f) * length * 0.5f;
                Vector3 error = corners[i] - (center + rotation * new Vector3(x, 0f, z));
                if (!IsFinite(error))
                    return false;
                maxError = Mathf.Max(maxError, error.magnitude);
            }

            size = new Vector2(width, length);
            pose = new Pose(center - rotation * (Vector3.forward * CourtMidline), rotation);
            return true;
        }

        // Complete the next corner of an ordered rectangle (blue-left, blue-right,
        // red-right, red-left) from the corners already placed.
        internal static bool TryCompleteCorner(Vector3[] corners, int count, int cornerIndex, out Vector3 target)
        {
            target = default;
            if (corners == null || count < 3 || count > 4 || cornerIndex < 0 || cornerIndex >= 4)
                return false;
            if (count == 3 && cornerIndex != 3)
                return false;
            int previous = (cornerIndex + 3) % 4;
            int next = (cornerIndex + 1) % 4;
            int opposite = (cornerIndex + 2) % 4;
            target = corners[previous] + corners[next] - corners[opposite];
            return IsFinite(target);
        }

        internal static bool TryCourtAxes(Vector3 blueLeft, Vector3 blueRight,
            out Vector3 right, out Vector3 forward)
        {
            right = default;
            forward = default;
            Vector3 side = Vector3.ProjectOnPlane(blueRight - blueLeft, Vector3.up);
            float width = side.magnitude;
            if (!IsFinite(width) || width < 2f || width > 20f)
                return false;
            right = side / width;
            forward = Vector3.Cross(right, Vector3.up);
            if (!IsFinite(forward) || forward.sqrMagnitude < .0001f)
                return false;
            forward.Normalize();
            return true;
        }

        // The red-right corner is constrained to the line perpendicular to the blue side.
        // When the room already has a known length, the target vertex itself is shown.
        internal static bool TryGuideRedRight(Vector3 blueLeft, Vector3 blueRight,
            Vector3 aim, float expectedLength, float floorY,
            out Vector3 guideEnd, out Vector3 target, out bool hasTarget,
            out bool snapped, out float lateral, out float along, out Vector3 snappedPoint)
        {
            guideEnd = default;
            target = default;
            hasTarget = false;
            snapped = false;
            lateral = 0f;
            along = 0f;
            snappedPoint = default;
            if (!TryCourtAxes(blueLeft, blueRight, out Vector3 right, out Vector3 forward))
                return false;
            Vector3 basePoint = new Vector3(blueRight.x, floorY, blueRight.z);
            Vector3 aimPoint = new Vector3(aim.x, floorY, aim.z);
            Vector3 delta = aimPoint - basePoint;
            lateral = Vector3.Dot(delta, right);
            along = Vector3.Dot(delta, forward);
            snappedPoint = aimPoint;
            hasTarget = expectedLength >= 3f && expectedLength <= 20f;
            if (hasTarget)
            {
                target = basePoint + forward * expectedLength;
                guideEnd = target;
                if ((aimPoint - target).sqrMagnitude <= CornerSnapDistance * CornerSnapDistance)
                {
                    snapped = true;
                    snappedPoint = target;
                }
                return true;
            }
            guideEnd = basePoint + forward * 12f;
            if (Mathf.Abs(lateral) <= CornerSnapDistance && along >= 3f && along <= 20f)
            {
                snapped = true;
                snappedPoint = basePoint + forward * along;
            }
            return true;
        }

        internal static void FillCourtCorners(Pose pose, Vector2 size, Vector3[] corners)
        {
            if (corners == null || corners.Length < 4)
                return;
            Vector3 center = pose.position + pose.rotation * (Vector3.forward * CourtMidline);
            for (int i = 0; i < 4; i++)
            {
                float x = (i == 1 || i == 2 ? .5f : -.5f) * size.x;
                float z = (i >= 2 ? .5f : -.5f) * size.y;
                corners[i] = center + pose.rotation * new Vector3(x, 0f, z);
            }
        }

        // Fit one rigid pose to the four nudged corners of the measured rectangle.
        internal static Pose ApplyCourtCornerOffsets(Pose original, Vector2 size, float[] offsets)
        {
            if (offsets == null || offsets.Length != 8)
                return original;

            Vector3 centerOffset = Vector3.zero;
            float cosine = 0f, sine = 0f;
            for (int i = 0; i < 4; i++)
            {
                float x = (i == 1 || i == 2 ? .5f : -.5f) * size.x;
                float z = (i >= 2 ? .5f : -.5f) * size.y;
                float dx = offsets[2 * i], dz = offsets[2 * i + 1];
                centerOffset += new Vector3(dx, 0f, dz) * .25f;
                cosine += x * (x + dx) + z * (z + dz);
                sine += z * dx - x * dz;
            }

            Quaternion rotation = original.rotation * Quaternion.Euler(0f, Mathf.Atan2(sine, cosine) * Mathf.Rad2Deg, 0f);
            Vector3 midline = Vector3.forward * CourtMidline;
            Vector3 center = original.position + original.rotation * (midline + centerOffset);
            return new Pose(center - rotation * midline, rotation);
        }

        internal static bool InOnlineOrbBounds(Vector3 point, Vector2 size = default) =>
            point.y >= 0.05f && point.y <= 4.2f && (size.x > 0f
                ? Mathf.Abs(point.x) <= size.x * 0.5f && Mathf.Abs(point.z - CourtMidline) <= size.y * 0.5f
                : Mathf.Abs(point.x) <= 4.6f && point.z >= -3.6f && point.z <= 5.8f);

        internal static bool OutsideCourt(Vector3 point, Vector2 size) =>
            size.x > 0f && (Mathf.Abs(point.x) > size.x * 0.5f || Mathf.Abs(point.z - CourtMidline) > size.y * 0.5f);

        internal static Quaternion HorizontalViewRotation(Quaternion rotation, Quaternion fallback)
        {
            Vector3 forward = rotation * Vector3.forward;
            forward.y = 0f;
            return forward.sqrMagnitude >= .0001f ? Quaternion.LookRotation(forward, Vector3.up) : fallback;
        }

        internal static bool InOpposingHalf(float z, bool red) => red ? z < CourtMidline : z > CourtMidline;

        internal static void NearestSafetyEdge(Vector3 head, out Vector3 edge, out Vector3 along, out float distance, Vector2 size = default)
        {
            head.y = 0f;
            float w = size.x > 0f ? size.x * 0.5f : SafetyHalfWidth;
            float near = size.y > 0f ? CourtMidline - size.y * 0.5f : SafetyNearZ;
            float far = size.y > 0f ? CourtMidline + size.y * 0.5f : SafetyFarZ;
            float cut = size.x > 0f ? 0f : 0.22f;
            Vector3 bestPoint = Vector3.zero, bestAlong = Vector3.right;
            float bestDistanceSq = float.PositiveInfinity;
            void Consider(float ax, float az, float bx, float bz)
            {
                Vector3 a = new Vector3(ax, 0f, az), segment = new Vector3(bx - ax, 0f, bz - az);
                if (segment.sqrMagnitude < 0.0001f) return;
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

        internal const float MenuBoardDepth = 2.45f;
        internal const float MenuEyeHeight = 1.60f;

        // Shared by VR menu positioning and EditMode tests. The menu root is placed so its
        // content (authored around local z = MenuBoardDepth) ends up at the requested
        // distance in front of the viewer, with yaw following the flat view direction.
        internal static void ComputeMenuLocalPose(Vector3 playerLocal, Vector3 forwardLocal,
            float distance, bool eyeHeightRelative, out Vector3 localPosition, out Quaternion localRotation)
        {
            float fx = IsFinite(forwardLocal.x) ? forwardLocal.x : 0f;
            float fz = IsFinite(forwardLocal.z) ? forwardLocal.z : 0f;
            Vector3 flatFwd = new Vector3(fx, 0f, fz);
            if (flatFwd.sqrMagnitude < 0.0001f || !IsFinite(flatFwd.sqrMagnitude))
                flatFwd = Vector3.forward;
            else
                flatFwd.Normalize();

            localRotation = SafeLookRotation(flatFwd, Vector3.up);
            float heightOffset = eyeHeightRelative ? playerLocal.y - MenuEyeHeight : 0f;
            localPosition = new Vector3(playerLocal.x, heightOffset, playerLocal.z)
                + flatFwd * (distance - MenuBoardDepth);
        }
    }
}
