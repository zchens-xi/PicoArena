using System;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.XR;
using Pose = UnityEngine.Pose;

namespace PicoArena
{
    [Serializable, Preserve]
    internal sealed class BoxLayout
    {
        public int rev;
        public float x, z, gripHeight;
        public bool measureFloor;
    }

    // The tracked pose origin is inside the controller. Estimate a fixed point
    // touching the actual floor, independently of the height of the packaging.
    internal sealed class BoxFloor
    {
        readonly Pose[] samples = new Pose[4];
        static readonly string[] directions={"竖直","向左倾","向右倾","向前倾"};
        internal int Count { get; private set; }
        internal float Height { get; private set; }
        internal bool Ready => Count==4;
        internal string Hint => Ready ? "地面已测 · 双柄入槽，按住中指握键" :
            $"右柄同一点抵地 · {directions[Count]} · A 记录 {Count+1}/4，B 撤回";
        internal void Reset(){ Count=0;Height=0; }
        internal void Undo(){ Count=Mathf.Max(0,Count-1); Height=0; }
        internal bool Record(Pose pose)
        {
            if(Ready)return false;
            samples[Count++]=pose;
            if(!Ready)return true;
            if(!TouchGeometry.Pivot(samples,out _,out Vector3 pivot) || !(Mathf.Abs(pivot.y)<10))
            { Reset();return false; }
            Height=pivot.y;
            return true;
        }
    }

    internal sealed class BoxCapture
    {
        int count;
        float since, last;
        Vector3 a,b;
        internal void Reset() => count=0;

        internal bool Sample(Vector3 l,Vector3 r,float now,float floor,out Pose frame,out string message)
        {
            frame=default;
            Vector3 edge=Vector3.ProjectOnPlane(r-l,Vector3.up);
            if (!(edge.magnitude >= .06f && edge.magnitude <= .55f && Mathf.Abs(r.y-l.y)<.075f &&
                  Mathf.Abs(floor)<10 && l.sqrMagnitude<1600 && r.sqrMagnitude<1600))
            {
                Reset(); message="请确认两手柄都在槽内，左右等高"; return false;
            }
            if(count==0 || now-last>.12f || now<last || Vector3.Distance(l,a)>.007f ||
               Vector3.Distance(r,b)>.007f || Vector3.Angle(edge,Vector3.ProjectOnPlane(b-a,Vector3.up))>1.2f)
            {
                since=now; count=0; a=l; b=r;
            }
            last=now;
            ++count; a+=(l-a)/count; b+=(r-b)/count;
            message=$"双柄保持不动 · {Mathf.Clamp((int)((now-since)*125),0,100)}%";
            if(count<15 || now-since<.8f)return false;
            var origin=(a+b)*.5f;
            origin.y=floor;
            var forward=Vector3.Cross(b-a,Vector3.up);
            frame=new Pose(origin,Quaternion.LookRotation(forward,Vector3.up));
            return true;
        }

        internal static Pose Court(Pose origin,BoxLayout layout) =>
            new Pose(origin.position + origin.rotation * new Vector3(layout.x,0,layout.z-ArenaSpace.CourtMidline),origin.rotation);
    }

    public sealed partial class ArenaProbe
    {
        private readonly BoxCapture capture = new BoxCapture();
        private readonly BoxFloor boxFloor = new BoxFloor();
        private bool floorButtonHeld=true;
        private string FloorOrBoxHint => box?.measureFloor==true ? boxFloor.Hint : BoxHint;
        private Pose boxOrigin;
        private string boxAnchor;
        private BoxLayout box;
        private float unlockStart=-1;
        private bool releaseFirst;
        internal int BoxRevision => box?.rev ?? 0;
        private const string BoxHint="左柄左槽、右柄右槽 · 按住任一中指握键 0.8 秒";
        internal void SyncBox(BoxLayout layout)
        {
            if(layout != null && layout.rev <= 0) layout = null;
            bool unchanged = layout != null && box?.rev == layout.rev && IsManualRoomAlignment && boxAnchor==currentRoomAnchor && HasSessionCourt && MeasuredCourtSize==TouchSize;
            bool updated = box?.rev != layout?.rev;
            box=layout;
            if(unchanged)return;
            if(layout==null || !IsManualRoomAlignment)return;
            if(boxAnchor==currentRoomAnchor && HasSessionCourt)
                ApplyBox(false);
            else if(updated || string.IsNullOrEmpty(SharedAnchorStatus)) SharedAnchorStatus=FloorOrBoxHint;
        }

        internal void LockBoxOrigin(Pose result)
        {
            if(box==null || !TouchMode || SharedAnchorLocated) return;
            boxOrigin=result;
            boxAnchor=currentRoomAnchor;
            ApplyBox(true);
            ResetBoxGesture();
        }

        private void ApplyBox(bool first)
        {
            var court=BoxCapture.Court(boxOrigin,box);
            ArenaSpace.FillCourtCorners(court,TouchSize,manualCorners);
            if(first)
            {
                SaveManualCourt(court,TouchSize);
                NotifyDomainAligned();
            }
            else
            {
                savedManualPose=court;
                savedManualSize=TouchSize;
                Array.Copy(manualCorners,savedManualPoints,4);
                RestoreManualCourt();
            }
            SharedAnchorStatus=$"盒基准锁定 · 场地 {TouchSize.x:F2} × {TouchSize.y:F2} 米 · 长按 B 重标";
        }

        private void ResetBoxGesture()
        {
            capture.Reset(); unlockStart=-1; releaseFirst=true;
            floorButtonHeld=true;
#if UNITY_ANDROID && !UNITY_EDITOR
            steadySince=-1;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void PollBox(Transform space,Vector3 right,Quaternion rotation,bool rightGrip,bool undo,bool undoPressed,bool primary)
        {
            if(surveyRoot)surveyRoot.SetActive(false);
            if(!RecoveringTouch && ManualCourtEditAllowed?.Invoke()!=true)return;
            if(SharedAnchorLocated)
            {
                if(!undo){unlockStart=-1;return;}
                if(unlockStart<0)unlockStart=Time.unscaledTime;
                if(Time.unscaledTime-unlockStart<1.2f)return;
                BeginManualSurvey();boxAnchor=null;ResetBoxGesture();SharedAnchorStatus=FloorOrBoxHint;
                return;
            }
            if(box.measureFloor)
            {
                bool record = primary && !floorButtonHeld;
                floorButtonHeld=primary;
                if(undoPressed)
                {
                    boxFloor.Undo(); ResetBoxGesture();SharedAnchorStatus=boxFloor.Hint;return;
                }
                if(!boxFloor.Ready)
                {
                    var hand=new Pose(right,rotation);
                    if(steadySince<0 || Vector3.Distance(right,steadyStart.position)>.009f ||
                       Quaternion.Angle(rotation,steadyStart.rotation)>3f)
                    {
                        steadySince=Time.unscaledTime;steadyStart=hand;
                    }
                    if(!record)return;
                    if(Time.unscaledTime-steadySince<.18f)
                    { SharedAnchorStatus="放稳再按 A · "+boxFloor.Hint;return; }
                    SharedAnchorStatus=boxFloor.Record(hand)?boxFloor.Hint:"接触点滑动或角度不足 · 重新记录地面";
                    ResetBoxGesture();return;
                }
            }
            InputDevice left=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            if(!left.TryGetFeatureValue(CommonUsages.isTracked,out bool tracked)||!tracked||
               !left.TryGetFeatureValue(CommonUsages.devicePosition,out var leftLocal))
            {
                ResetBoxGesture();SharedAnchorStatus="请让头显看清两只手柄的定位环";return;
            }
            bool grip=rightGrip || (left.TryGetFeatureValue(CommonUsages.gripButton,out bool pressed)&&pressed);
            if(!grip || releaseFirst)
            {
                capture.Reset();releaseFirst=grip;
                SharedAnchorStatus=grip?"先松开握键再按住":FloorOrBoxHint;return;
            }
            Vector3 l=space.TransformPoint(leftLocal);
            float y=(l.y+right.y)*.5f-box.gripHeight;
            if(box.measureFloor)
            {
                y=boxFloor.Height;
                float above=(l.y+right.y)*.5f-y;
                if(!(above>.01f && above<2.5f))
                {capture.Reset();SharedAnchorStatus="双柄高度异常 · B 撤回地面样本";return;}
            }
            else if(box.gripHeight<=0)
            {
                bool floor=false;
                foreach(var sub in manualInputs)
                    if(sub.running && (sub.GetTrackingOriginMode() & TrackingOriginModeFlags.Floor)!=0)floor=true;
                if(!floor){SharedAnchorStatus="未获取系统地面 · 请在导播台填写双柄中心高度";capture.Reset();return;}
                y=space.position.y;
            }
            if(!capture.Sample(l,right,Time.unscaledTime,y,out var result,out var hint))
            {
                SharedAnchorStatus=hint;return;
            }
            LockBoxOrigin(result);
        }
#endif
    }
}
