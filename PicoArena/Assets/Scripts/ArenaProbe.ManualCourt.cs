using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaProbe
    {
        private readonly Vector3[] savedManualPoints = new Vector3[4];

#if UNITY_ANDROID && !UNITY_EDITOR
        private GameObject surveyRoot, surveyFloor, surveyCursor;
        private readonly MeshRenderer[] surveyPins = new MeshRenderer[4];
        private LineRenderer surveyEdge, surveyRay, surveyGuide;
        private MeshRenderer surveyGuidePin;
        private Material bluePin, redPin, activePin, gridMaterial;
        private Vector3 floorPreviewCenter, dragStartHand, dragCandidate;
        private readonly Vector3[] dragStartCorners = new Vector3[4];
        private readonly Vector3[] dragPreviewCorners = new Vector3[4];
        private readonly Vector3[] dragRawCorners = new Vector3[4];
        private readonly Vector3[] surveyPinsPositions = new Vector3[4];
        private int dragCorner = -1;
        private bool dragPreviewValid;
        private ArenaSpace.DragAxis dragAxis;

        private Vector3 DisplaySurveyPoint(Vector3 point)
        {
            if (!SharedAnchorLocated) return point;
            return arenaRoot.position + arenaRoot.rotation *
                (Quaternion.Inverse(savedManualPose.rotation) * (point - savedManualPose.position));
        }

        private Vector3 ManualSurveyPoint(Vector3 point)
        {
            if (!SharedAnchorLocated) return point;
            return savedManualPose.position + savedManualPose.rotation *
                (Quaternion.Inverse(arenaRoot.rotation) * (point - arenaRoot.position));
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
            surveyGuidePin = CreateMeshPart(surveyRoot.transform, "Guide corner", ring, activePin, Vector3.zero);
            surveyEdge = SurveyLine("Measured sides", bluePin, .015f);
            surveyRay = SurveyLine("Controller ray", activePin, .006f);
            surveyGuide = SurveyLine("Guide sides", activePin, .012f);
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
            int count = manualCornerCount;
            int hover = -1;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                Vector3 v = DisplaySurveyPoint(manualCorners[i]) - ray.origin;
                float distance = Vector3.Dot(v, ray.direction);
                if (distance <= 0f || distance > 12f) continue;
                float miss = (v - ray.direction * distance).magnitude;
                if (miss <= Mathf.Clamp(distance * .04f, .10f, .28f) && distance < closest)
                {
                    closest = distance;
                    hover = i;
                }
            }
            bool wasDragging = dragCorner >= 0;
            if (dragCorner < 0 && grip && hover >= 0)
            {
                dragCorner = hover;
                dragStartHand = hand;
                dragAxis = ArenaSpace.DragAxis.Undecided;
                dragPreviewValid = false;
                for (int i = 0; i < 4; i++)
                    dragStartCorners[i] = DisplaySurveyPoint(manualCorners[i]);
                dragCandidate = dragStartCorners[hover];
                SharedAnchorStatus = count == 4 && manualAwaitingConfirmation
                    ? "轻推手柄：沿地面调整矩形，或上下调整高度"
                    : count == 4
                        ? "轻推手柄：沿地面调整位置，或上下调整高度"
                        : "轻推手柄选择方向：沿地面平移，或上下调整高度";
            }

            if (dragCorner >= 0)
            {
                Vector3 delta = hand - dragStartHand;
                dragAxis = ArenaSpace.ResolveCornerDrag(delta, dragAxis);
                if (dragAxis != ArenaSpace.DragAxis.Undecided)
                {
                    if (dragAxis == ArenaSpace.DragAxis.Height)
                    {
                        dragCandidate = dragStartCorners[dragCorner] + Vector3.up * delta.y;
                        if (count == 4)
                        {
                            for (int i = 0; i < 4; i++)
                                dragPreviewCorners[i] = dragStartCorners[i] + Vector3.up * delta.y;
                            dragPreviewValid = true;
                            if (grip) SharedAnchorStatus = "高度已锁定 · 整块场地上下移动，松握键保存";
                        }
                        else if (grip) SharedAnchorStatus = "高度已锁定 · 上下移动，松握键保存";
                    }
                    else
                    {
                        dragCandidate = dragStartCorners[dragCorner] + Vector3.ProjectOnPlane(delta, Vector3.up);
                        if (count == 2 && dragCorner < 2 && HasExpectedManualCourtSize)
                        {
                            int other = dragCorner == 0 ? 1 : 0;
                            Vector3 anchor = dragStartCorners[other];
                            Vector3 side = Vector3.ProjectOnPlane(dragCandidate - anchor, Vector3.up);
                            if (side.sqrMagnitude > .0001f)
                            {
                                dragCandidate = anchor + side.normalized * ExpectedManualCourtSize.x;
                                dragCandidate.y = anchor.y;
                            }
                        }
                        if (count == 4)
                        {
                            for (int i = 0; i < 4; i++)
                                dragRawCorners[i] = dragStartCorners[i];
                            dragRawCorners[dragCorner] = dragCandidate;
                            if (ArenaSpace.TryFitCourtGeometry(dragRawCorners, out Pose dragPose, out Vector2 dragSize))
                            {
                                Vector2 targetSize = manualAwaitingConfirmation
                                    ? (HasExpectedManualCourtSize ? ExpectedManualCourtSize : dragSize)
                                    : (HasExpectedManualCourtSize ? ExpectedManualCourtSize : savedManualSize);
                                ArenaSpace.FillCourtCorners(dragPose, targetSize, dragPreviewCorners);
                                dragPreviewValid = true;
                                if (grip) SharedAnchorStatus = manualAwaitingConfirmation
                                    ? "拖动中 · 松握键后按 A 确认"
                                    : "拖动中 · 松握键保存";
                            }
                        }
                        else if (grip) SharedAnchorStatus = "地面平移已锁定 · 松握键保存";
                    }
                }
            }

            for (int i = 0; i < count; i++)
                surveyPinsPositions[i] = DisplaySurveyPoint(manualCorners[i]);
            if (dragCorner >= 0)
            {
                if (count == 4 && dragPreviewValid)
                {
                    for (int i = 0; i < 4; i++)
                        surveyPinsPositions[i] = dragPreviewCorners[i];
                }
                else
                {
                    surveyPinsPositions[dragCorner] = dragCandidate;
                }
            }

            float floorY = manualFloorHeight ?? (hand.y - ControllerRestHeight);
            Vector3 center = manualFloorHeight.HasValue ? floorPreviewCenter : hand;
            surveyFloor.transform.position = new Vector3(center.x, floorY - .004f, center.z);
            surveyFloor.SetActive(!SharedAnchorLocated);
            var plane = new Plane(Vector3.up, Vector3.up * floorY);
            bool aim = plane.Raycast(ray, out float hit) && hit <= 12 && ray.direction.y < -.1f;
            bool preview = manualFloorHeight.HasValue && !SharedAnchorLocated && aim && dragCorner < 0 && count < 3;
            Vector3 aimPoint = aim ? ray.GetPoint(hit) : default;

            bool hasGuide = false, hasGuideTarget = false, guideSnapped = false;
            float guideLateral = 0f, guideAlong = 0f;
            Vector3 guideEnd = default, guideTarget = default, snappedGuide = default;
            if (count == 2 && !SharedAnchorLocated && manualFloorHeight.HasValue)
            {
                Vector3 guideAim = aim ? aimPoint : surveyPinsPositions[1];
                hasGuide = ArenaSpace.TryGuideRedRight(surveyPinsPositions[0], surveyPinsPositions[1],
                    guideAim, ExpectedManualCourtSize.y, manualFloorHeight.Value,
                    out guideEnd, out guideTarget, out hasGuideTarget, out guideSnapped,
                    out guideLateral, out guideAlong, out snappedGuide);
                if (preview && hasGuide && guideSnapped)
                    aimPoint = snappedGuide;
            }

            surveyCursor.SetActive(preview);
            if (preview) surveyCursor.transform.position = aimPoint;
            surveyRay.enabled = aim || hover >= 0 || dragCorner >= 0;
            if (surveyRay.enabled)
            {
                surveyRay.positionCount = 2;
                surveyRay.SetPosition(0, hand);
                Vector3 rayEnd;
                if (dragCorner >= 0)
                    rayEnd = count == 4 && dragPreviewValid ? dragPreviewCorners[dragCorner] : dragCandidate;
                else if (hover >= 0)
                    rayEnd = surveyPinsPositions[hover];
                else
                    rayEnd = aimPoint;
                surveyRay.SetPosition(1, rayEnd);
            }

            surveyEdge.positionCount = count + (preview ? 1 : 0);
            surveyEdge.loop = count == 4;
            for (int i = 0; i < 4; i++)
            {
                bool showPin = i < count;
                surveyPins[i].gameObject.SetActive(showPin);
                if (!showPin) continue;
                Vector3 p = surveyPinsPositions[i];
                surveyPins[i].transform.position = p + Vector3.up * .004f;
                surveyPins[i].sharedMaterial = (i == dragCorner || i == hover) ? activePin : i < 2 ? bluePin : redPin;
                surveyEdge.SetPosition(i, p);
            }
            if (preview) surveyEdge.SetPosition(count, aimPoint);

            surveyGuide.enabled = false;
            surveyGuide.loop = false;
            surveyGuidePin.gameObject.SetActive(false);
            if (hasGuide)
            {
                surveyGuide.enabled = true;
                surveyGuide.positionCount = 2;
                surveyGuide.SetPosition(0, surveyPinsPositions[1]);
                surveyGuide.SetPosition(1, guideEnd);
                if (hasGuideTarget)
                {
                    surveyGuidePin.gameObject.SetActive(true);
                    surveyGuidePin.transform.position = guideTarget + Vector3.up * .004f;
                }
            }
            else if (dragCorner >= 0 && count == 4 && dragPreviewValid)
            {
                surveyGuide.enabled = true;
                surveyGuide.loop = true;
                surveyGuide.positionCount = 4;
                for (int i = 0; i < 4; i++)
                    surveyGuide.SetPosition(i, dragStartCorners[i]);
            }

            if (preview && count == 2)
            {
                float width = new Vector2(surveyPinsPositions[1].x - surveyPinsPositions[0].x,
                    surveyPinsPositions[1].z - surveyPinsPositions[0].z).magnitude;
                if (!hasGuide)
                    SharedAnchorStatus = "蓝边方向异常 · 按 B 撤回蓝右后重测";
                else if (guideSnapped)
                    SharedAnchorStatus = hasGuideTarget
                        ? $"已吸附到红右目标点 · 预计 {width:F2} × {ExpectedManualCourtSize.y:F2} 米 · 短按右手 A 确定，B 撤回蓝右"
                        : $"已吸附到直角引导线 · 红方长度 {guideAlong:F2} 米 · 短按右手 A 确定，B 撤回蓝右";
                else if (hasGuideTarget)
                    SharedAnchorStatus = "把射线移到黄色红右目标点附近，靠近自动吸附，短按右手 A，B 撤回蓝右";
                else if (guideAlong < 3f)
                    SharedAnchorStatus = "红方长度不足 3 米 · 请沿黄色引导线继续向红方移动，B 撤回蓝右";
                else if (guideAlong > 20f)
                    SharedAnchorStatus = "红方长度超过 20 米 · 请朝红方近处重新指向，B 撤回蓝右";
                else if (Mathf.Abs(guideLateral) > ArenaSpace.CornerSnapDistance)
                    SharedAnchorStatus = "把射线靠近黄色直角引导线，靠近自动吸附，短按右手 A，B 撤回蓝右";
                else
                    SharedAnchorStatus = "把射线移到黄色直角引导线上，短按右手 A，B 撤回蓝右";
            }

            if (dragCorner >= 0 && !grip)
            {
                if (dragAxis != ArenaSpace.DragAxis.Undecided)
                {
                    CommitManualDrag(count);
                }
                else if (count == 4)
                {
                    Vector2 size = MeasureManualRectangle();
                    SharedAnchorStatus = manualAwaitingConfirmation
                        ? $"已自动补全红左角 · {size.x:F2} × {size.y:F2} 米 · A 确认，B 撤回红右，握键拖动可微调"
                        : "四角已定位 · 右手握键拖角，短按 A 重测";
                }
                else
                {
                    SharedAnchorStatus = $"指向{ManualCornerNames[Mathf.Min(count, 2)]}角（{Mathf.Min(count + 1, 3)}/3），短按右手 A";
                }
                dragCorner = -1;
                dragPreviewValid = false;
            }
            return wasDragging || grip;
        }

        private void CommitManualDrag(int count)
        {
            if (count == 4)
            {
                if (!dragPreviewValid)
                {
                    SharedAnchorStatus = "拖动未生效 · 请握住角点后小幅移动再松开";
                    return;
                }
                for (int i = 0; i < 4; i++)
                    manualCorners[i] = ManualSurveyPoint(dragPreviewCorners[i]);
                if (manualAwaitingConfirmation)
                {
                    if (HasExpectedManualCourtSize &&
                        ArenaSpace.TryFitCourtGeometry(manualCorners, out var previewPose, out _))
                        ArenaSpace.FillCourtCorners(previewPose, ExpectedManualCourtSize, manualCorners);
                    manualFloorHeight = manualCorners[0].y;
                    Vector2 previewSize = MeasureManualRectangle();
                    SharedAnchorStatus = $"已调整矩形 · {previewSize.x:F2} × {previewSize.y:F2} 米 · A 确认，B 撤回红右，握键继续拖动";
                    return;
                }
                if (ArenaSpace.TryFitCourtGeometry(manualCorners, out var fitted, out _))
                {
                    Vector2 targetSize = HasExpectedManualCourtSize ? ExpectedManualCourtSize : savedManualSize;
                    ArenaSpace.FillCourtCorners(fitted, targetSize, manualCorners);
                    manualFloorHeight = manualCorners[0].y;
                    SaveManualCourt(fitted, targetSize);
                    NotifyDomainAligned();
                }
                else
                {
                    SharedAnchorStatus = "角点位置异常 · 请继续小幅拖动调整";
                }
                return;
            }

            manualCorners[dragCorner] = ManualSurveyPoint(dragCandidate);
            SharedAnchorStatus = $"角点已调整 · 下一角：{ManualCornerNames[manualCornerCount]}";
        }

        private void PauseManualInteraction()
        {
            if (surveyRoot) surveyRoot.SetActive(false);
            dragCorner = -1;
            dragPreviewValid = false;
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
