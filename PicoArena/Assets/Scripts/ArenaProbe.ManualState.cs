using UnityEngine;

namespace PicoArena
{
    // Four-corner survey state machine. This file is intentionally outside the
    // Android-only guard so EditMode tests can cover corner placement, snapping,
    // undo and confirmation without a headset.
    public sealed partial class ArenaProbe
    {
        internal void PlaceManualCorner(Ray ray)
        {
            if (!manualFloorHeight.HasValue)
                return;

            var floor = new Plane(Vector3.up, Vector3.up * manualFloorHeight.Value);
            if (ray.direction.y >= -0.1f || !floor.Raycast(ray, out float distance) || distance > 12f)
            {
                SharedAnchorStatus = $"请向下指向{ManualCornerNames[Mathf.Min(manualCornerCount, 2)]}角（{Mathf.Min(manualCornerCount + 1, 3)}/3），再短按右手 A";
                return;
            }

            Vector3 placed = ray.GetPoint(distance);
            if (manualCornerCount == 0)
            {
                manualCorners[0] = placed;
                manualCornerCount = 1;
                SharedAnchorStatus = "指向蓝右角（2/3），短按右手 A 放置，B 撤回";
                return;
            }

            if (manualCornerCount == 1)
            {
                Vector3 blueLeft = manualCorners[0];
                Vector3 side = Vector3.ProjectOnPlane(placed - blueLeft, Vector3.up);
                float width = side.magnitude;
                if (float.IsNaN(width) || float.IsInfinity(width) || width < .25f)
                {
                    SharedAnchorStatus = "请向右指向蓝右角所在的真实地面，再短按右手 A";
                    return;
                }
                if (HasExpectedManualCourtSize)
                {
                    placed = blueLeft + side / width * ExpectedManualCourtSize.x;
                    placed.y = blueLeft.y;
                }
                else
                {
                    if (width < 2f || width > 20f)
                    {
                        SharedAnchorStatus = "蓝左到蓝右的距离需在 2~20 米，请重新指向蓝右角";
                        return;
                    }
                    placed.y = blueLeft.y;
                }
                manualCorners[1] = placed;
                manualCornerCount = 2;
                SharedAnchorStatus = HasExpectedManualCourtSize
                    ? $"蓝边已按房间宽度 {ExpectedManualCourtSize.x:F2} 米锁定 · 指向红右角（3/3），靠近黄色引导线自动吸附，B 撤回蓝右"
                    : "指向红右角（3/3）· 靠近黄色直角引导线会自动吸附，短按右手 A，B 撤回蓝右";
                return;
            }

            if (manualCornerCount == 2)
            {
                if (!ArenaSpace.TryGuideRedRight(manualCorners[0], manualCorners[1],
                        placed, ExpectedManualCourtSize.y, manualFloorHeight.Value,
                        out _, out _, out bool hasTarget, out bool snapped,
                        out float guideLateral, out float guideAlong, out Vector3 snappedPoint))
                {
                    SharedAnchorStatus = "蓝边方向异常 · 请按 A 重新测量";
                    return;
                }
                if (!snapped)
                {
                    if (hasTarget)
                        SharedAnchorStatus = "请把射线移到黄色红右目标点附近，靠近自动吸附后再按 A";
                    else if (guideAlong < 3f)
                        SharedAnchorStatus = "红方长度不足 3 米 · 请沿黄色引导线继续向红方移动";
                    else if (guideAlong > 20f)
                        SharedAnchorStatus = "红方长度超过 20 米 · 请朝红方近处重新指向";
                    else if (Mathf.Abs(guideLateral) > ArenaSpace.CornerSnapDistance)
                        SharedAnchorStatus = "请把射线靠近黄色直角引导线，靠近自动吸附后再按 A";
                    else
                        SharedAnchorStatus = "请重新指向红右角，靠近黄色引导线后再按 A";
                    return;
                }
                manualCorners[2] = snappedPoint;
                if (!ArenaSpace.TryCompleteCorner(manualCorners, 3, 3, out Vector3 redLeft))
                {
                    SharedAnchorStatus = "红右角落点异常 · 请重新指向红右角";
                    return;
                }
                manualCorners[3] = redLeft;
                manualCornerCount = 4;
                manualAwaitingConfirmation = true;
                Vector2 size = MeasureManualRectangle();
                SharedAnchorStatus = $"已自动补全红左角 · {size.x:F2} × {size.y:F2} 米 · A 确认，B 撤回红右，握键拖动可微调";
                Debug.Log($"[PicoArena] Manual three-corner survey complete: {size.x:F2} x {size.y:F2} m, awaiting confirmation.");
            }
        }

        internal bool TryUndoManualCorner()
        {
            if (SharedAnchorLocated)
            {
                SharedAnchorStatus = "场地已保存 · 短按右手 A 重新测量";
                return false;
            }
            if (manualAwaitingConfirmation)
            {
                manualAwaitingConfirmation = false;
                manualCornerCount = 2;
                SharedAnchorStatus = "已撤回红右角 · 重新指向红右角（3/3），短按 A 放置，B 撤回蓝右";
                return true;
            }
            if (manualCornerCount == 0)
            {
                SharedAnchorStatus = "还没有可撤回的角点 · 指向蓝左角（1/3），短按 A 放置";
                return false;
            }
            manualCornerCount--;
            SharedAnchorStatus = manualCornerCount == 1
                ? "已撤回蓝右角 · 重新指向蓝右角（2/3），短按 A 放置，B 撤回蓝左"
                : "已撤回蓝左角 · 重新指向蓝左角（1/3），短按 A 放置";
            return true;
        }

        internal bool HasExpectedManualCourtSize =>
            ExpectedManualCourtSize.x >= 2f && ExpectedManualCourtSize.x <= 20f &&
            ExpectedManualCourtSize.y >= 3f && ExpectedManualCourtSize.y <= 20f;

        internal Vector2 MeasureManualRectangle()
        {
            Vector3 blue = (manualCorners[0] + manualCorners[1]) * .5f;
            Vector3 red = (manualCorners[2] + manualCorners[3]) * .5f;
            Vector3 forward = Vector3.ProjectOnPlane(red - blue, Vector3.up);
            float length = forward.magnitude;
            if (length < .0001f)
                return Vector2.zero;
            forward /= length;
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float width = Mathf.Abs(Vector3.Dot((manualCorners[1] - manualCorners[0] + manualCorners[2] - manualCorners[3]) * .5f, right));
            return new Vector2(width, length);
        }

        internal void ConfirmManualCourt()
        {
            if (!ArenaSpace.TryFitCourtGeometry(manualCorners, out var court, out Vector2 size))
            {
                SharedAnchorStatus = "角点位置异常 · 请握键拖动角点调整，或按 A 重新测量";
                return;
            }
            if (HasExpectedManualCourtSize)
            {
                size = ExpectedManualCourtSize;
                ArenaSpace.FillCourtCorners(court, size, manualCorners);
            }
            manualAwaitingConfirmation = false;
            SaveManualCourt(court, size);
            NotifyDomainAligned();
            Debug.Log($"[PicoArena] Four-corner court aligned: {size.x:F2} x {size.y:F2} m.");
        }

        internal void ResetManualSurveyStateForTests() => ResetManualCapture();

        internal void SetManualFloorHeightForTests(float floorHeight)
        {
            manualFloorHeight = floorHeight;
        }

        internal int ManualCornerCount => manualCornerCount;
        internal bool ManualAwaitingConfirmation => manualAwaitingConfirmation;
        internal Vector3 ManualCornerAt(int index) => manualCorners[index];
    }
}
