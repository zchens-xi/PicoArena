using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaProbe
    {
        private readonly Vector3[] savedManualPoints = new Vector3[4];

#if UNITY_ANDROID && !UNITY_EDITOR
        private GameObject surveyRoot, surveyFloor, surveyCursor;
        private readonly MeshRenderer[] surveyPins = new MeshRenderer[4];
        private LineRenderer surveyEdge, surveyRay;
        private Material bluePin, redPin, activePin, gridMaterial;
        private Vector3 floorPreviewCenter, dragStartHand, dragStartPoint, dragCandidate;
        private int dragCorner = -1;
        private bool gripWasHeld = true;
        private ArenaSpace.DragAxis dragAxis;

        private Vector3 DisplaySurveyPoint(Vector3 point)
        {
            if (!SharedAnchorLocated) return point;
            return arenaRoot.position + arenaRoot.rotation *
                (Quaternion.Inverse(savedManualPose.rotation) * (point - savedManualPose.position));
        }

        private void EnsureSurveyVisuals()
        {
            if (surveyRoot) return;
            surveyRoot = new GameObject("Four point survey");
            bluePin = CreateGlowMaterial(new Color(.1f, .8f, 1f, .94f));
            redPin = CreateGlowMaterial(new Color(1f, .22f, .13f, .94f));
            activePin = CreateGlowMaterial(new Color(1f, .82f, .1f, .98f));
            gridMaterial = new Material(Resources.Load<Shader>("CourtSurveyGrid"));
            ownedMaterials.Add(gridMaterial);
            surveyFloor = SurveyShape("Measured ground", PrimitiveType.Quad, gridMaterial, Vector3.one * 24f);
            surveyFloor.transform.rotation = Quaternion.Euler(90, 0, 0);
            surveyCursor = SurveyShape("Survey hit", PrimitiveType.Sphere, activePin, Vector3.one * .07f);
            Mesh ring = BuildRingMesh(.045f, .075f, 40);
            for (int i = 0; i < 4; i++)
                surveyPins[i] = CreateMeshPart(surveyRoot.transform, ManualCornerNames[i], ring,
                    i < 2 ? bluePin : redPin, Vector3.zero);
            surveyEdge = SurveyLine("Measured sides", bluePin, .015f);
            surveyRay = SurveyLine("Controller ray", activePin, .006f);
        }

        private GameObject SurveyShape(string label, PrimitiveType shape, Material material, Vector3 scale)
        {
            GameObject obj = GameObject.CreatePrimitive(shape);
            obj.name = label;
            obj.transform.SetParent(surveyRoot.transform, false);
            obj.transform.localScale = scale;
            Collider collider = obj.GetComponent<Collider>();
            collider.enabled = false;
            Destroy(collider);
            obj.GetComponent<Renderer>().sharedMaterial = material;
            return obj;
        }

        private LineRenderer SurveyLine(string label, Material material, float width)
        {
            var obj = new GameObject(label);
            obj.transform.SetParent(surveyRoot.transform, false);
            var line = obj.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.widthMultiplier = width;
            line.useWorldSpace = true;
            return line;
        }

        private bool UpdateManualInteraction(Vector3 hand, Ray ray, bool grip)
        {
            EnsureSurveyVisuals();
            surveyRoot.SetActive(true);
            int hover = -1;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < manualCornerCount; i++)
            {
                Vector3 v = DisplaySurveyPoint(manualCorners[i]) - ray.origin;
                float distance = Vector3.Dot(v, ray.direction);
                if (distance <= 0f || distance > 12f) continue;
                float miss = (v - ray.direction * distance).magnitude;
                if (miss <= Mathf.Clamp(distance * .028f, .08f, .20f) && distance < closest)
                {
                    closest = distance;
                    hover = i;
                }
            }
            bool wasDragging = dragCorner >= 0;
            if (grip && !gripWasHeld && hover >= 0)
            {
                dragCorner = hover;
                dragStartPoint = DisplaySurveyPoint(manualCorners[hover]);
                dragStartHand = hand;
                dragCandidate = dragStartPoint;
                dragAxis = ArenaSpace.DragAxis.Undecided;
                SharedAnchorStatus = "轻推手柄选择方向：沿地面平移，或上下调整高度";
            }
            gripWasHeld = grip;
            if (dragCorner >= 0)
            {
                Vector3 delta = hand - dragStartHand;
                dragAxis = ArenaSpace.ResolveCornerDrag(delta, dragAxis);
                if (dragAxis != ArenaSpace.DragAxis.Undecided)
                {
                    bool height = dragAxis == ArenaSpace.DragAxis.Height;
                    dragCandidate = dragStartPoint + (height ? Vector3.up * delta.y : Vector3.ProjectOnPlane(delta, Vector3.up));
                    if (grip) SharedAnchorStatus = height ? "高度已锁定 · 上下移动，松握键保存" : "地面平移已锁定 · 松握键保存";
                }
                if (!grip)
                {
                    if (dragAxis != ArenaSpace.DragAxis.Undecided) CommitManualDrag();
                    else SharedAnchorStatus = SharedAnchorLocated ? "四角已定位 · 右手握键拖角" : $"下一角：{ManualCornerNames[manualCornerCount]}";
                    dragCorner = -1;
                }
            }
            float floorY = manualFloorHeight ?? (hand.y - ControllerRestHeight);
            Vector3 center = manualFloorHeight.HasValue ? floorPreviewCenter : hand;
            surveyFloor.transform.position = new Vector3(center.x, floorY - .004f, center.z);
            surveyFloor.SetActive(!SharedAnchorLocated);
            int count = manualCornerCount;
            var plane = new Plane(Vector3.up, Vector3.up * floorY);
            bool aim = plane.Raycast(ray, out float hit) && hit <= 12 && ray.direction.y < -.1f;
            bool preview = manualFloorHeight.HasValue && !SharedAnchorLocated && aim && dragCorner < 0;
            surveyCursor.SetActive(preview);
            if (preview) surveyCursor.transform.position = ray.GetPoint(hit);
            surveyRay.enabled = aim || hover >= 0 || dragCorner >= 0;
            if (surveyRay.enabled)
            {
                surveyRay.positionCount = 2;
                surveyRay.SetPosition(0, hand);
                surveyRay.SetPosition(1, dragCorner >= 0 ? dragCandidate : hover >= 0 ? DisplaySurveyPoint(manualCorners[hover]) : ray.GetPoint(hit));
            }
            surveyEdge.positionCount = count + (preview ? 1 : 0);
            surveyEdge.loop = count == 4;
            for (int i = 0; i < 4; i++)
            {
                surveyPins[i].gameObject.SetActive(i < count);
                if (i >= count) continue;
                Vector3 p = i == dragCorner ? dragCandidate : DisplaySurveyPoint(manualCorners[i]);
                surveyPins[i].transform.position = p + Vector3.up * .004f;
                surveyPins[i].sharedMaterial = (i == dragCorner || i == hover) ? activePin : i < 2 ? bluePin : redPin;
                surveyEdge.SetPosition(i, p);
            }
            if (preview) surveyEdge.SetPosition(count, ray.GetPoint(hit));
            return wasDragging || grip;
        }

        private void CommitManualDrag()
        {
            Vector3 before = manualCorners[dragCorner];
            Vector3 delta = dragCandidate - dragStartPoint;
            if (SharedAnchorLocated)
                delta = savedManualPose.rotation * (Quaternion.Inverse(arenaRoot.rotation) * delta);
            manualCorners[dragCorner] += delta;
            if (!SharedAnchorLocated)
            {
                SharedAnchorStatus = $"角点已调整 · 下一角：{ManualCornerNames[manualCornerCount]}";
                return;
            }
            if (ArenaSpace.TryFitCourt(manualCorners, out var fitted, out Vector2 size) &&
                Mathf.Abs(size.x - savedManualSize.x) <= ArenaSpace.CourtSizeTolerance &&
                Mathf.Abs(size.y - savedManualSize.y) <= ArenaSpace.CourtSizeTolerance)
            {
                SaveManualCourt(fitted, savedManualSize);
                NotifyDomainAligned();
            }
            else
            {
                manualCorners[dragCorner] = before;
                SharedAnchorStatus = "已撤回：四角偏离有效矩形，请小幅调整或按 A 重测";
            }
        }

        private void PauseManualInteraction()
        {
            if (surveyRoot) surveyRoot.SetActive(false);
            dragCorner = -1;
            gripWasHeld = true;
            manualButtonHeld = true;
            manualButtonPressedAt = null;
        }

        private void DisposeManualVisuals()
        {
            if (surveyRoot) Destroy(surveyRoot);
            surveyRoot = null;
        }
#endif
    }
}
