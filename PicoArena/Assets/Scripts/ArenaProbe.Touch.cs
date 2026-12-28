using UnityEngine;

namespace PicoArena
{
    // Fit p_i + R_i * tip = pivot. Subtract sample 0 to remove the unknown pivot.
    internal static class TouchGeometry
    {
        internal static bool Pivot(Pose[] samples, out Vector3 tip, out Vector3 origin)
        {
            tip = origin = default;
            if (samples == null || samples.Length != 4) return false;
            Vector3 a = default, b = default, c = default, rhs = default;
            Pose first = samples[0];
            for (int i = 1; i < 4; i++)
            {
                Pose p = samples[i];
                Vector3 d = first.position - p.position;
                Vector3 x = p.right - first.right, y = p.up - first.up, z = p.forward - first.forward;
                Vector3 Project(Vector3 v) => new Vector3(Vector3.Dot(v,x),Vector3.Dot(v,y),Vector3.Dot(v,z));
                a += Project(x); b += Project(y); c += Project(z); rhs += Project(d);
            }
            float det = Vector3.Dot(a, Vector3.Cross(b,c));
            if (!(det > .015f)) return false;
            tip = new Vector3(Vector3.Dot(rhs,Vector3.Cross(b,c)), Vector3.Dot(rhs,Vector3.Cross(c,a)),
                              Vector3.Dot(rhs,Vector3.Cross(a,b))) / det;
            if (!(tip.magnitude < .32f)) return false;
            foreach (Pose p in samples) origin += (p.position + p.rotation * tip) * .25f;
            foreach (Pose p in samples)
                if (!(Vector3.Distance(origin,p.position + p.rotation * tip) <= .012f)) return false;
            return true;
        }

        internal static bool Fit(Vector3 a, Vector3 b, Vector3 check, Vector2 size, out Pose pose, out float error)
        {
            pose = default;
            error = float.PositiveInfinity;
            if (!(size.x >= 2 && size.y >= 3 && size.x <= 20 && size.y <= 20)) return false;
            Vector3 edge = Vector3.ProjectOnPlane(b-a, Vector3.up);
            if (!(Mathf.Abs(edge.magnitude-size.x) <= .05f && Mathf.Abs(a.y-b.y) <= .03f)) return false;
            Vector3 forward = Vector3.Cross(edge.normalized,Vector3.up);
            var rotation = Quaternion.LookRotation(forward,Vector3.up);
            Vector3 middle = (a+b)*.5f;
            error = Vector3.Distance(check,middle + rotation * new Vector3(size.x*.5f,0,size.y));
            if (!(error <= .05f)) return false;
            pose = new Pose(middle + forward * (size.y*.5f - ArenaSpace.CourtMidline),rotation);
            return true;
        }
    }

    public sealed partial class ArenaProbe
    {
        internal Vector2 TouchSize;
        internal bool TouchRecoveryAllowed;
        private bool RecoveringTouch => TouchMode && TouchRecoveryAllowed && !SharedAnchorLocated;
        private bool TouchMode => IsManualRoomAlignment && TouchSize.x > 0;
        private readonly Pose[] pivotSamples = new Pose[4];
        private int touchStep;
        private Vector3 tip, touchA, touchB;
        private Pose touchPose;
        private float touchError;
        private string TouchHint => box!=null ? FloorOrBoxHint : touchStep < 4 ?
            "A 蓝左 · 同一硬点抵十字 · " + new[]{"保持直立","向左倾约 40°","向右倾约 40°","向前倾约 40°"}[touchStep] +
            $" · A 记录 {touchStep+1}/4，B 撤回" :
            touchStep == 4 ? "用同一接触点抵 B 蓝右十字 · A 记录，B 撤回" :
            touchStep == 5 ? "用同一接触点抵 C 红右十字 · A 复核，B 撤回" :
            $"C 偏差 {touchError*100:F1} cm · A 确认，B 撤回";

#if UNITY_ANDROID && !UNITY_EDITOR
        private Pose steadyStart;
        private float steadySince = -1;
        private void PollTouch(Pose hand, bool down, bool undo)
        {
            if (surveyRoot) surveyRoot.SetActive(false);
            if (!RecoveringTouch && ManualCourtEditAllowed?.Invoke() != true) return;
            bool tap = down && !manualButtonHeld;
            manualButtonHeld = down;
            if (SharedAnchorLocated)
            {
                SharedAnchorStatus = "地贴已对齐 · 核对 D 红左和边线，A 重测";
                if (!tap) return;
                BeginManualSurvey();
                manualDraftAnchor = currentRoomAnchor;
                SharedAnchorStatus = TouchHint;
                return;
            }
            if (steadySince < 0 || Vector3.Distance(steadyStart.position,hand.position) > .009f ||
                Quaternion.Angle(steadyStart.rotation,hand.rotation) > 3)
            {
                steadyStart = hand;
                steadySince = Time.unscaledTime;
            }
            if (undo)
            {
                touchStep = Mathf.Max(0,touchStep-1);
                SharedAnchorStatus = TouchHint;
                return;
            }
            if (!tap) return;
            if (touchStep < 6 && Time.unscaledTime-steadySince < .18f)
            {
                SharedAnchorStatus = "请放稳后再按 A · " + TouchHint;
                return;
            }
            if (touchStep == 0) manualDraftAnchor = currentRoomAnchor;
            if (touchStep < 4)
            {
                pivotSamples[touchStep] = hand;
                if (touchStep == 3 && !TouchGeometry.Pivot(pivotSamples,out tip,out touchA))
                {
                    touchStep = 0;
                    SharedAnchorStatus = "接触点滑动或角度不足 · " + TouchHint;
                    return;
                }
            }
            else if (touchStep == 4)
            {
                touchB = hand.position + hand.rotation*tip;
                if (Mathf.Abs(Vector3.Distance(touchA,touchB)-TouchSize.x) > .05f || Mathf.Abs(touchA.y-touchB.y) > .03f)
                {
                    SharedAnchorStatus = "蓝边宽度或高度不符 · " + TouchHint;
                    return;
                }
            }
            else if (touchStep == 5)
            {
                if (!TouchGeometry.Fit(touchA,touchB,hand.position+hand.rotation*tip,TouchSize,out touchPose,out touchError))
                {
                    SharedAnchorStatus = "复核超出 5 cm · 重新测 C，或 B 撤回";
                    return;
                }
            }
            else
            {
                ArenaSpace.FillCourtCorners(touchPose,TouchSize,manualCorners);
                SaveManualCourt(touchPose,TouchSize);
                NotifyDomainAligned();
                return;
            }
            touchStep++;
            steadySince = -1;
            SharedAnchorStatus = TouchHint;
        }
#endif
    }
}
