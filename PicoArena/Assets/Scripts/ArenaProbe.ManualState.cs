using UnityEngine;

namespace PicoArena
{
    public sealed partial class ArenaProbe
    {
        private string NextCornerPrompt =>
            $"指向{ManualCornerNames[manualCornerCount]}角（{manualCornerCount + 1}/4），短按 A 记录，B 撤回";

        internal void RecordManualFloor(float height)
        {
            manualFloorHeight = height;
            manualDraftAnchor = currentRoomAnchor;
            RefreshDraftPrompt();
        }

        private void RefreshDraftPrompt()
        {
            SharedAnchorStatus = manualAwaitingConfirmation ? SurveySummary()
                : manualCornerCount == 0 ? "地面高度已记录 · 站在蓝方朝向红方，指向蓝左角（1/4），A 记录，B 重测地面"
                : $"已保留 {manualCornerCount} 个角 · {NextCornerPrompt}";
        }

        internal void PlaceManualCorner(Ray ray)
        {
            if (!manualFloorHeight.HasValue || manualCornerCount >= 4 || SharedAnchorLocated)
                return;

            var floor = new Plane(Vector3.up, Vector3.up * manualFloorHeight.Value);
            if (ray.direction.y >= -.1f || !floor.Raycast(ray, out float distance) || distance > 12f)
            {
                SharedAnchorStatus = "请向下" + NextCornerPrompt;
                return;
            }

            // Every press records the actual floor hit. The room dimensions are only
            // a reference for multiplayer validation, never a constraint on the ray.
            Vector3 hit = ray.GetPoint(distance);
            hit.y = manualFloorHeight.Value;
            if (manualCornerCount == 1)
            {
                float width = Vector3.Distance(hit, manualCorners[0]);
                if (width < 2f || width > 20f)
                {
                    SharedAnchorStatus = "蓝左到蓝右的距离需在 2~20 米，请重新指向蓝右角";
                    return;
                }
            }
            for (int i = 0; i < manualCornerCount; i++)
            {
                if ((hit - manualCorners[i]).sqrMagnitude < .01f)
                {
                    SharedAnchorStatus = $"与{ManualCornerNames[i]}角重合 · {NextCornerPrompt}";
                    return;
                }
            }

            manualCorners[manualCornerCount++] = hit;
            manualAwaitingConfirmation = manualCornerCount == 4;
            Debug.Log($"[PicoArena] Manual survey {manualCornerCount}/4, waitingForConfirmation={manualAwaitingConfirmation}.");
            SharedAnchorStatus = manualAwaitingConfirmation ? SurveySummary() : NextCornerPrompt;
            if (manualCornerCount == 2)
                SharedAnchorStatus = $"蓝边 {Vector3.Distance(manualCorners[0], hit):F2} 米 · " + NextCornerPrompt;
            if (manualCornerCount == 3)
                SharedAnchorStatus = $"右边 {Vector3.Distance(manualCorners[1], hit):F2} 米 · " + NextCornerPrompt;
        }

        private string SurveySummary()
        {
            if (!ArenaSpace.TryFitCourt(manualCorners, out _, out var size, out float error))
                return "请核对四角顺序、宽 2–20 米、长 3–20 米 · 握键调整或 B 撤回";
            string action = error > ArenaSpace.CourtSizeTolerance
                ? "偏差过大，握键调整或 B 撤回"
                : "A 确认，B 撤回红左，握键调角";
            return $"实测 {size.x:F2} × {size.y:F2} 米 · 最大偏差 {error * 100:F0} 厘米 · {action}";
        }

        internal bool TryUndoManualCorner()
        {
            if (SharedAnchorLocated)
            {
                SharedAnchorStatus = "场地已保存 · 短按右手 A 重新测量";
                return false;
            }
            if (manualCornerCount == 0)
            {
                bool hadFloor = manualFloorHeight.HasValue;
                ResetManualCapture();
                SharedAnchorStatus = ManualFloorPrompt;
                return hadFloor;
            }
            manualAwaitingConfirmation = false;
            manualCornerCount--;
            SharedAnchorStatus = $"已撤回{ManualCornerNames[manualCornerCount]}角 · {NextCornerPrompt}";
            return true;
        }

        internal Vector2 MeasureManualRectangle() =>
            manualCornerCount == 4 && ArenaSpace.TryFitCourt(manualCorners, out _, out var size, out _)
                ? size : Vector2.zero;

        internal void ConfirmManualCourt()
        {
            if (!manualAwaitingConfirmation || manualCornerCount != 4) return;
            if (!ArenaSpace.TryFitCourt(manualCorners, out var court, out Vector2 size))
            {
                SharedAnchorStatus = SurveySummary();
                Debug.LogWarning("[PicoArena] Manual survey still awaiting correction: " + SharedAnchorStatus);
                return;
            }
            SaveManualCourt(court, size);
            NotifyDomainAligned();
            Debug.Log($"[PicoArena] Four-corner court aligned: {size.x:F2} x {size.y:F2} m.");
        }

        internal void ResetManualSurveyStateForTests() => ResetManualCapture();
        internal int ManualCornerCount => manualCornerCount;
        internal bool ManualAwaitingConfirmation => manualAwaitingConfirmation;
        internal Vector3 ManualCornerAt(int index) => manualCorners[index];
    }
}
