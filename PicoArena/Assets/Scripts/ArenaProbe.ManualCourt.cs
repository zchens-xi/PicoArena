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
        private Material bluePin, redPin, activePin, gridMaterial;
        private Vector3 floorPreviewCenter, dragStartHand, dragCandidate;
        private readonly Vector3[] dragStartCorners = new Vector3[4];
        private readonly Vector3[] dragPreviewCorners = new Vector3[4];
        private readonly Vector3[] fittedCorners = new Vector3[4];
        private readonly Vector3[] surveyPinsPositions = new Vector3[4];
        private int dragCorner = -1;
        private bool dragPreviewValid, waitForGripRelease;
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
            if (!grip) waitForGripRelease = false;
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
            if (dragCorner < 0 && grip && !waitForGripRelease && hover >= 0)
            {
                dragCorner = hover;
                dragStartHand = hand;
                dragAxis = ArenaSpace.DragAxis.Undecided;
                dragPreviewValid = false;
                for (int i = 0; i < 4; i++)
                    dragStartCorners[i] = DisplaySurveyPoint(manualCorners[i]);
                dragCandidate = dragStartCorners[hover];
                SharedAnchorStatus = "水平移动所选角点，上下移动整块场地";
            }

            for (int i = 0; i < count; i++)
                surveyPinsPositions[i] = DisplaySurveyPoint(manualCorners[i]);
            if (dragCorner >= 0)
            {
                Vector3 delta = hand - dragStartHand;
                dragAxis = ArenaSpace.ResolveCornerDrag(delta, dragAxis);
                if (dragAxis != ArenaSpace.DragAxis.Undecided)
                {
                    for (int i = 0; i < count; i++)
                    {
                        Vector3 movement = dragAxis == ArenaSpace.DragAxis.Height
                            ? Vector3.up * delta.y
                            : i == dragCorner ? Vector3.ProjectOnPlane(delta, Vector3.up) : Vector3.zero;
                        dragPreviewCorners[i] = surveyPinsPositions[i] = dragStartCorners[i] + movement;
                    }
                    dragCandidate = dragPreviewCorners[dragCorner];
                    dragPreviewValid = true;
                    if (grip)
                        SharedAnchorStatus = count == 4 && ArenaSpace.TryFitCourt(dragPreviewCorners, out _, out var size, out float error)
                            ? $"拖动中 · {size.x:F2} × {size.y:F2} 米 · 最大偏差 {error * 100:F0} 厘米"
                            : "拖动中 · 松开握键调整";
                }
            }

            float floorY = manualFloorHeight ?? (hand.y - ControllerRestHeight);
            Vector3 center = manualFloorHeight.HasValue ? floorPreviewCenter : hand;
            surveyFloor.transform.position = new Vector3(center.x, floorY - .004f, center.z);
            surveyFloor.SetActive(!SharedAnchorLocated);
            var plane = new Plane(Vector3.up, Vector3.up * floorY);
            bool aim = plane.Raycast(ray, out float hit) && hit <= 12 && ray.direction.y < -.1f;
            bool preview = manualFloorHeight.HasValue && !SharedAnchorLocated && aim && dragCorner < 0 && count < 4;
            Vector3 aimPoint = aim ? ray.GetPoint(hit) : default;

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
                else if (!preview && hover >= 0)
                    rayEnd = surveyPinsPositions[hover];
                else
                    rayEnd = aimPoint;
                surveyRay.SetPosition(1, rayEnd);
            }

            surveyEdge.positionCount = count + (preview ? 1 : 0);
            surveyEdge.loop = count == 4 || (count == 3 && preview);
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

            // Keep all four measured pins visible. Only the yellow outline is fitted.
            surveyGuide.enabled = false;
            if (count == 4 && ArenaSpace.TryFitCourtGeometry(surveyPinsPositions, out var fit, out var fittedSize))
            {
                ArenaSpace.FillCourtCorners(fit, fittedSize, fittedCorners);
                surveyGuide.enabled = true;
                surveyGuide.loop = true;
                surveyGuide.positionCount = 4;
                for (int i = 0; i < 4; i++)
                    surveyGuide.SetPosition(i, fittedCorners[i] + .008f * Vector3.up);
            }
            if (dragCorner >= 0 && !grip)
            {
                if (dragPreviewValid)
                    CommitManualDrag(count);
                else
                    SharedAnchorStatus = count < 4 ? NextCornerPrompt :
                        manualAwaitingConfirmation ? SurveySummary() : "四角已定位 · 右手握键拖角，短按 A 重测";
                dragCorner = -1;
                dragPreviewValid = false;
            }
            return wasDragging || grip;
        }

        private void CommitManualDrag(int count)
        {
            for (int i = 0; i < count; i++)
                dragPreviewCorners[i] = ManualSurveyPoint(dragPreviewCorners[i]);
            if (SharedAnchorLocated)
            {
                // Reject invalid edits before touching the last saved survey.
                if (!ArenaSpace.TryFitCourt(dragPreviewCorners, out var fitted, out var size))
                {
                    SharedAnchorStatus = "四角偏差过大或尺寸超限 · 已保留原场地，短按 A 可重测";
                    return;
                }
                dragPreviewCorners.CopyTo(manualCorners, 0);
                SaveManualCourt(fitted, size);
                NotifyDomainAligned();
                return;
            }
            System.Array.Copy(dragPreviewCorners, manualCorners, count);
            manualFloorHeight = manualCorners[0].y;
            SharedAnchorStatus = count == 4 ? SurveySummary() : NextCornerPrompt;
        }

        private void PauseManualInteraction()
        {
            ResetBoxGesture();
            steadySince = -1;
            if (surveyRoot) surveyRoot.SetActive(false);
            dragCorner = -1;
            dragPreviewValid = false;
            manualButtonHeld = manualUndoHeld = waitForGripRelease = true;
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
