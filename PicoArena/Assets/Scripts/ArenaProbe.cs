using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.XR;
#if UNITY_ANDROID && !UNITY_EDITOR
using Unity.XR.PICO.TOBSupport;
#endif

namespace PicoArena
{
    internal enum HoldDeployAction
    {
        None,
        TriggerInitial,
        TriggerRecalibrate,
        Canceled
    }

    internal sealed class HoldDeployTracker
    {
        internal const float InitialHoldSeconds = 0.8f;
        internal const float RecalibrateHoldSeconds = 1.2f;
        internal const float DecayRatePerSecond = 2.6f;

        internal float ChargeProgress { get; private set; }
        internal bool IsCharging { get; private set; }
        internal bool IsRecalibrating { get; private set; }
        internal bool WaitingRelease { get; private set; }

        internal void Reset()
        {
            ChargeProgress = 0f;
            IsCharging = false;
            IsRecalibrating = false;
            WaitingRelease = false;
        }

        internal HoldDeployAction Advance(bool buttonHeld, bool anchored, bool combatActive, bool requestInFlight, float deltaTime)
        {
            float dt = Mathf.Max(0f, deltaTime);

            if (WaitingRelease)
            {
                if (!buttonHeld)
                    WaitingRelease = false;
                IsCharging = false;
                if (!requestInFlight && !WaitingRelease)
                    IsRecalibrating = false;
                ChargeProgress = 0f;
                return HoldDeployAction.None;
            }

            if (requestInFlight || (anchored && combatActive))
            {
                bool wasCharging = IsCharging;
                IsCharging = false;
                if (!requestInFlight)
                    IsRecalibrating = false;
                if (ChargeProgress > 0f)
                    ChargeProgress = Mathf.Max(0f, ChargeProgress - DecayRatePerSecond * dt);
                return wasCharging ? HoldDeployAction.Canceled : HoldDeployAction.None;
            }

            if (buttonHeld)
            {
                IsCharging = true;
                IsRecalibrating = anchored;
                float requiredSeconds = anchored ? RecalibrateHoldSeconds : InitialHoldSeconds;
                ChargeProgress = Mathf.Clamp01(ChargeProgress + dt / requiredSeconds);
                if (ChargeProgress >= 1f)
                {
                    WaitingRelease = true;
                    IsCharging = false;
                    ChargeProgress = 0f;
                    return anchored ? HoldDeployAction.TriggerRecalibrate : HoldDeployAction.TriggerInitial;
                }
                return HoldDeployAction.None;
            }

            bool canceled = IsCharging;
            IsCharging = false;
            if (ChargeProgress > 0f)
            {
                ChargeProgress = Mathf.Max(0f, ChargeProgress - DecayRatePerSecond * dt);
                if (ChargeProgress <= 0f)
                    IsRecalibrating = false;
            }
            else
            {
                IsRecalibrating = false;
            }
            return canceled ? HoldDeployAction.Canceled : HoldDeployAction.None;
        }
    }

    [DefaultExecutionOrder(-50)]
    public sealed partial class ArenaProbe : MonoBehaviour
    {
        private const float PreviewDistance = 2.2f;
        private const float AlignDuration = 0.40f;
        private const float DeployVfxDuration = 2.15f;
        private const int RingSegments = 64;

        [SerializeField] private Transform arenaRoot;
        [SerializeField] private MeshRenderer marker;

        public event Action<float> OnHoldChargeProgress;
        public event Action<Vector3> OnDomainDeployed;
        public event Action OnDomainAligned;
        public event Action OnHoldCanceled;

        internal Func<bool> CombatActiveProvider { get; set; }
        internal bool IsCombatActive => CombatActiveProvider != null && CombatActiveProvider();
        internal Transform ArenaRoot => arenaRoot;
        internal bool AnchorLocated { get; private set; }
        internal bool PracticeTrackingLocated { get; private set; }
        internal bool IsManualRoomAlignment => IsManualAnchor(currentRoomAnchor);
        private readonly Vector3[] manualCorners = new Vector3[4];
        private static readonly string[] ManualCornerNames = { "蓝左", "蓝右", "红右", "红左" };
        private const string ManualFloorPrompt = "先把右手柄轻放在真实地面上，短按右手 A 记录地面高度";
        private const float ControllerRestHeight = 0.04f;
        private float? manualFloorHeight;
        private int manualCornerCount;
        private bool manualAwaitingConfirmation;
        // Only valid while the current tracking origin is continuous.
        private string savedManualAnchor;
        private UnityEngine.Pose savedManualPose;
        private Vector2 savedManualSize;
        private string savedManualSampleId = "";
        internal string ManualCourtSampleId => MeasuredCourtSize.x > 0f ? savedManualSampleId : "";
        private float[] manualCornerOffsets;
        internal Vector2 MeasuredCourtSize { get; private set; }
        internal Vector2 ExpectedManualCourtSize { get; set; }
        private bool manualButtonHeld = true;
        private bool manualUndoHeld;
        private double? manualButtonPressedAt;

        internal static bool IsManualAnchor(string anchorId) =>
            anchorId != null && anchorId.StartsWith("manual:", System.StringComparison.Ordinal);
        internal System.Func<bool> PracticeTrackingAllowed { private get; set; }
        internal System.Func<bool> ManualDeploymentAllowed { private get; set; }
        // Drag/re-measure of an already placed four-corner court is also allowed while
        // waiting in a room, without enabling the legacy hold-A deployment flow there.
        internal System.Func<bool> ManualCourtEditAllowed { private get; set; }
        internal bool SharedAnchorLocated { get; private set; }
        internal bool RoomAlignmentSettled => SharedAnchorLocated && (!markerFilter.IsLocked || !isAligning);
        internal string PublishedAnchorId { get; private set; } = "";
        internal string SharedAnchorStatus { get; private set; } = "";
        internal bool SharingAnchor { get; private set; }
        internal bool IsOfflineMarkerMode => offlineMarkerMode;
        internal bool IsLbeOriginMode => lbeOriginMode;
        internal bool MarkerAligned => markerFilter.IsLocked;
        internal int TargetMarkerId => markerFilter.TargetMarkerId;
        internal int LockedMarkerId => markerFilter.LockedMarkerId;
        internal float MarkerScanProgress => markerFilter.Progress;

        private readonly HoldDeployTracker holdTracker = new HoldDeployTracker();
        private readonly MarkerLockFilter markerFilter = new MarkerLockFilter();
        private bool isAligning;
        private bool offlineMarkerMode;
        private bool lbeOriginMode;
        private bool lbeEnabled;
        private string currentRoomAnchor = "";
        internal bool IsLbeOriginRequested => ArenaMarkerAligner.IsLbeOriginAnchorId(currentRoomAnchor);
        private bool passthroughDesired = true;
        internal bool PassthroughRequested => passthroughDesired;
        internal bool PassthroughActive { get; private set; }
        private UnityEngine.Pose trackedArenaPose = new UnityEngine.Pose(Vector3.zero, Quaternion.identity);
        private Vector3 directorTranslation;
        private float directorYaw;
        private bool hasTrackedPose;

        internal void SetDirectorAdjustment(float x, float z, float yaw)
        {
            var translation = new Vector3(x, 0f, z);
            if (translation == directorTranslation && Mathf.Approximately(directorYaw, yaw))
                return;
            directorTranslation = translation;
            directorYaw = yaw;
            if (hasTrackedPose)
                SetTrackedArenaPose(trackedArenaPose.position, trackedArenaPose.rotation);
        }

        private void SetTrackedArenaPose(Vector3 position, Quaternion rotation)
        {
            trackedArenaPose = new UnityEngine.Pose(position, rotation);
            hasTrackedPose = true;
            UnityEngine.Pose adjusted = lbeOriginMode
                ? trackedArenaPose
                : ArenaSpace.ApplyLocalAdjustment(trackedArenaPose, directorTranslation, directorYaw);
            arenaRoot.SetPositionAndRotation(adjusted.position, adjusted.rotation);
        }

        private void ResetManualCapture()
        {
            manualCornerCount = 0;
            manualAwaitingConfirmation = false;
            manualFloorHeight = null;
            manualButtonHeld = true;
            manualUndoHeld = false;
            manualButtonPressedAt = null;
            MeasuredCourtSize = Vector2.zero;
        }

        internal void InvalidateManualTrackingOrigin()
        {
            savedManualAnchor = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            ResetManualRuntime();
#endif
            if (!IsManualRoomAlignment)
                return;
            ResetManualCapture();
            SharedAnchorLocated = false;
            hasTrackedPose = false;
            SharedAnchorStatus = ManualFloorPrompt;
        }

        private void RestoreManualCourt()
        {
            UnityEngine.Pose pose = ArenaSpace.ApplyCourtCornerOffsets(savedManualPose, savedManualSize, manualCornerOffsets);
            SetTrackedArenaPose(pose.position, pose.rotation);
            MeasuredCourtSize = savedManualSize;
            manualCornerCount = 4;
            manualAwaitingConfirmation = false;
            manualFloorHeight = savedManualPose.position.y;
            System.Array.Copy(savedManualPoints, manualCorners, 4);
            SharedAnchorLocated = true;
            SharedAnchorStatus = $"四角已采集 · {savedManualSize.x:F2} × {savedManualSize.y:F2} 米 · 右手握键拖角，短按 A 重测";
        }

        internal void SetManualCourtOffsets(float[] offsets)
        {
            if (System.Collections.StructuralComparisons.StructuralEqualityComparer.Equals(manualCornerOffsets, offsets))
                return;
            manualCornerOffsets = offsets;
            if (SharedAnchorLocated && savedManualAnchor == currentRoomAnchor)
                RestoreManualCourt();
        }

        internal void SaveManualCourt(UnityEngine.Pose court, Vector2 size)
        {
            savedManualAnchor = currentRoomAnchor;
            savedManualPose = court;
            System.Array.Copy(manualCorners, savedManualPoints, 4);
            savedManualSize = size;
            savedManualSampleId = Guid.NewGuid().ToString("N");
            RestoreManualCourt();
#if UNITY_ANDROID && !UNITY_EDITOR
            StoreSurvey();
#endif
        }

        internal void SetRoomAnchor(string anchorId)
        {
            bool wasManual = IsManualRoomAlignment;
            string previousAnchor = currentRoomAnchor;
            bool wasLbeRequested = IsLbeOriginRequested;
            bool wasMarkerRequested = ArenaMarkerAligner.TryParseMarkerAnchorId(currentRoomAnchor, out _);
            currentRoomAnchor = anchorId ?? "";
            if ((wasManual || IsManualRoomAlignment) && previousAnchor != currentRoomAnchor)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                ResetManualRuntime();
                // A room disconnect may span a tracking reset without a Unity pause event.
                savedManualAnchor = null;
#endif
                ResetManualCapture();
                manualCornerOffsets = null;
                SharedAnchorLocated = false;
                AnchorLocated = false;
                PublishedAnchorId = "";
                SharedAnchorStatus = "";
                markerFilter.ResetLock();
                offlineMarkerMode = false;
                isAligning = false;
                holdTracker.Reset();
#if UNITY_ANDROID && !UNITY_EDITOR
                CancelCloudSharedRequests();
                CancelAnchorPublication();
                roomAnchorId = Guid.Empty;
#endif
            }
            if (IsManualRoomAlignment)
            {
                if (lbeOriginMode)
                    ClearLbeAlignment();
                if (previousAnchor != currentRoomAnchor)
                {
                    if (savedManualAnchor == currentRoomAnchor)
                        RestoreManualCourt();
                    else
                        savedManualAnchor = null;
                }
                if (string.IsNullOrEmpty(SharedAnchorStatus))
                    SharedAnchorStatus = ManualFloorPrompt;
                return;
            }

            if (IsLbeOriginRequested)
            {
                if (lbeEnabled)
                    EnableLbeOriginMode();
                else if (!wasLbeRequested || lbeOriginMode)
                {
                    ClearLbeAlignment();
                    offlineMarkerMode = false;
                    markerFilter.ResetLock();
                    holdTracker.Reset();
#if UNITY_ANDROID && !UNITY_EDITOR
                    CancelCloudSharedRequests();
                    CancelAnchorPublication();
                    roomAnchorId = Guid.Empty;
                    isAligning = false;
                    if (chargeIndicatorRoot)
                        chargeIndicatorRoot.gameObject.SetActive(false);
#endif
                    SharedAnchorStatus = "等待大空间定位 · 请在 PICO 系统中启用同一份场馆地图";
                }
                return;
            }

            if (lbeOriginMode || wasLbeRequested)
                ClearLbeAlignment();
            if (wasMarkerRequested && string.IsNullOrEmpty(currentRoomAnchor))
            {
                markerFilter.ResetLock();
                AnchorLocated = false;
                isAligning = false;
#if UNITY_ANDROID && !UNITY_EDITOR
                while (pendingMarkerSamples.TryDequeue(out _)) { }
#endif
            }
            if (ArenaMarkerAligner.TryParseMarkerAnchorId(anchorId, out int targetMarkerId))
            {
                offlineMarkerMode = true;
                markerFilter.SetTargetMarkerId(targetMarkerId);
#if UNITY_ANDROID && !UNITY_EDITOR
                CancelCloudSharedRequests();
                roomAnchorId = Guid.Empty;
                EnsureMarkerCallbackRegistered();
                if (markerFilter.IsLocked && markerFilter.LockedMarkerId == targetMarkerId)
                {
                    SharedAnchorLocated = true;
                    AnchorLocated = true;
                    PublishedAnchorId = ArenaMarkerAligner.FormatMarkerAnchorId(targetMarkerId);
                    SharedAnchorStatus = $"离线标定码 #{targetMarkerId} 已精准对齐";
                    if (arenaRoot)
                        SetTrackedArenaPose(markerFilter.LockedPosition, markerFilter.LockedRotation);
                }
                else
                {
                    SharedAnchorLocated = false;
                    SharedAnchorStatus = $"请看向实体标定码 #{targetMarkerId}（免外网）";
                }
#else
                SharedAnchorStatus = $"离线标定码 #{targetMarkerId}";
#endif
                return;
            }

            offlineMarkerMode = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            Guid.TryParse(anchorId, out Guid wanted);
            if (wanted == Guid.Empty)
            {
                // Empty room anchor: stay ready for instant offline marker scan of any printed ID
                markerFilter.SetTargetMarkerId(-1);
                CancelCloudSharedRequests();
                roomAnchorId = Guid.Empty;
                if (markerFilter.IsLocked)
                {
                    SharedAnchorLocated = true;
                    AnchorLocated = true;
                    PublishedAnchorId = ArenaMarkerAligner.FormatMarkerAnchorId(markerFilter.LockedMarkerId);
                    SharedAnchorStatus = $"离线标定码 #{markerFilter.LockedMarkerId} 已精准对齐";
                }
                else
                {
                    SharedAnchorLocated = false;
                    PublishedAnchorId = "";
                }
                return;
            }

            if (wanted == roomAnchorId)
                return;
            CancelCloudSharedRequests();
            roomAnchorId = wanted;
            SharedAnchorLocated = false;
            nextSharedAttempt = 0f;
            if (wanted.ToString() == PublishedAnchorId)
                sharedHandle = anchorHandle;
#endif
        }

        internal void ClearRoomAnchor()
        {
            SetDirectorAdjustment(0f, 0f, 0f);
            if (markerFilter.IsLocked || offlineMarkerMode)
            {
                markerFilter.ResetLock();
                AnchorLocated = false;
                isAligning = false;
            }
            offlineMarkerMode = false;
            markerFilter.SetTargetMarkerId(-1);
            SetRoomAnchor("");
#if UNITY_ANDROID && !UNITY_EDITOR
            CancelAnchorPublication();
#endif
            if (!lbeOriginMode && !markerFilter.IsLocked)
            {
                PublishedAnchorId = "";
                SharedAnchorStatus = "";
            }
        }

        internal void ApplyEnterpriseLargeSpaceStatus(bool enabled)
        {
            lbeEnabled = enabled;
            if (lbeOriginMode || IsLbeOriginRequested)
                SetRoomAnchor(currentRoomAnchor);
        }

        private void ClearLbeAlignment()
        {
            lbeOriginMode = false;
            AnchorLocated = false;
            SharedAnchorLocated = false;
            PublishedAnchorId = "";
            SharedAnchorStatus = "";
        }

        private void EnableLbeOriginMode()
        {
            if (lbeOriginMode)
                return;
            lbeOriginMode = true;
            offlineMarkerMode = false;
            markerFilter.ResetLock();
            markerFilter.SetTargetMarkerId(-1);
            holdTracker.Reset();
#if UNITY_ANDROID && !UNITY_EDITOR
            isAligning = false;
            if (chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf)
                chargeIndicatorRoot.gameObject.SetActive(false);
            CancelCloudSharedRequests();
            CancelAnchorPublication();
            roomAnchorId = Guid.Empty;
            while (pendingMarkerSamples.TryDequeue(out _)) { }
#endif
            AnchorLocated = true;
            SharedAnchorLocated = true;
            PublishedAnchorId = ArenaMarkerAligner.LbeOriginAnchorId;
            SharedAnchorStatus = "企业版大空间直连 · 系统原点 (0,0,0) 已锁定（免码/跳过长按A）";
            if (arenaRoot)
                SetTrackedArenaPose(Vector3.zero, Quaternion.identity);
#if UNITY_ANDROID && !UNITY_EDITOR
            PlayDomainDeployVfx();
#endif
            NotifyDomainDeployed(Vector3.zero);
            NotifyDomainAligned();
            Debug.Log("[PicoArena][LBE] Engaged the referee-selected Enterprise LBE origin.");
        }

        internal void RescanOfflineMarker(int preferredMarkerId = -1)
        {
            if (lbeOriginMode || IsLbeOriginRequested)
                return;
            markerFilter.ResetLock();
            if (preferredMarkerId >= 0)
            {
                offlineMarkerMode = true;
                markerFilter.SetTargetMarkerId(preferredMarkerId);
            }
            else
            {
                markerFilter.SetTargetMarkerId(-1);
            }
            SharedAnchorLocated = false;
            if (ArenaMarkerAligner.TryParseMarkerAnchorId(PublishedAnchorId, out _))
                PublishedAnchorId = "";
            SharedAnchorStatus = preferredMarkerId >= 0
                ? $"请看向实体标定码 #{preferredMarkerId}（免外网）"
                : "请看向地面/墙面实体标定码（免外网）";
#if UNITY_ANDROID && !UNITY_EDITOR
            EnsureMarkerCallbackRegistered();
#endif
        }

        internal void PublishOfflineMarkerMode(int markerId = ArenaMarkerAligner.DefaultMarkerId)
        {
            int targetId = Mathf.Clamp(markerId, ArenaMarkerAligner.MinMarkerId, ArenaMarkerAligner.MaxMarkerId);
            offlineMarkerMode = true;
            markerFilter.SetTargetMarkerId(targetId);
            if (markerFilter.IsLocked && markerFilter.LockedMarkerId == targetId)
            {
                PublishedAnchorId = ArenaMarkerAligner.FormatMarkerAnchorId(targetId);
                SharedAnchorLocated = true;
                AnchorLocated = true;
                SharedAnchorStatus = $"离线标定码 #{targetId} 已精准对齐";
                return;
            }
            SharedAnchorLocated = false;
            SharedAnchorStatus = $"请看向实体标定码 #{targetId}（免外网）";
#if UNITY_ANDROID && !UNITY_EDITOR
            CancelCloudSharedRequests();
            roomAnchorId = Guid.Empty;
            EnsureMarkerCallbackRegistered();
#endif
        }

        internal void PublishRoomAnchor()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (lbeOriginMode || IsLbeOriginRequested)
                return;
            if (markerFilter.IsLocked)
            {
                PublishedAnchorId = ArenaMarkerAligner.FormatMarkerAnchorId(markerFilter.LockedMarkerId);
                SharedAnchorLocated = true;
                SharedAnchorStatus = $"离线标定码 #{markerFilter.LockedMarkerId} 已精准对齐";
                return;
            }
            if (!SharingAnchor && roomAnchorId == Guid.Empty && lifetime != null && !lifetime.IsCancellationRequested)
            {
                publishRequest?.Cancel();
                publishRequest = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                PublishAnchorAsync(publishRequest);
            }
#endif
        }

        internal void EnsureLocalAnchor()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (lbeOriginMode || IsLbeOriginRequested)
                return;
            if (anchorHandle == 0 && !anchorRequested && lifetime != null && !lifetime.IsCancellationRequested)
            {
                ComputeForwardFloorPose(out Vector3 lockPos, out Quaternion lockRot);
                RequestAnchor(lockPos, lockRot, isRecalibrate: false);
            }
#endif
        }

        internal void HideMarker()
        {
            if (marker)
                marker.enabled = false;
        }

        internal void InitializePracticeTrackingOrigin()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            ComputeForwardFloorPose(out Vector3 position, out Quaternion rotation);
            LockPracticeTrackingOrigin(position, rotation, playFeedback: false);
#endif
        }

        internal void SetPassthrough(bool enabled)
        {
            passthroughDesired = enabled;
            if (!enabled) PassthroughActive = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            ApplyPassthrough();
#endif
        }

        internal void NotifyHoldProgress(float progress) => OnHoldChargeProgress?.Invoke(progress);
        internal void NotifyDomainDeployed(Vector3 anchorPos) => OnDomainDeployed?.Invoke(anchorPos);
        internal void NotifyDomainAligned() => OnDomainAligned?.Invoke();
        internal void NotifyHoldCanceled() => OnHoldCanceled?.Invoke();

#if UNITY_ANDROID && !UNITY_EDITOR
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly Color CyanColor = PracticeStage.WithAlpha(PracticeStage.Cyan, 1f);
        private static readonly Color GoldColor = PracticeStage.Titanium;
        private static readonly Color SoftBlueColor = PracticeStage.Cyan;

        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly List<Material> ownedMaterials = new List<Material>();
        private MaterialPropertyBlock sharedProps;
        private MaterialPropertyBlock markerBlock;

        private CancellationTokenSource lifetime;
        private Camera mainCam;
        private ulong anchorHandle;
        private ulong sharedHandle;
        private Guid roomAnchorId;
        private CancellationTokenSource sharedRequest;
        private CancellationTokenSource publishRequest;
        private float nextSharedAttempt;
        private bool anchorRequested;
        private float reapplyPassthroughAt = -1f;
        private float lastReportedProgress = -1f;
        private string permissionErrorText;

        // Smooth alignment after recalibration
        private float alignElapsed;
        private Vector3 alignStartPos;
        private Quaternion alignStartRot;

        // Ground charge indicator UI
        private Transform chargeIndicatorRoot;
        private MeshRenderer trackRingRenderer;
        private MeshRenderer progressArcRenderer;
        private Mesh progressArcMesh;
        private Vector3[] progressVertices;
        private Vector3[] progressNormals;
        private int[] progressTriangles;
        private Transform centerDotTransform;
        private MeshRenderer centerDotRenderer;
        private TextMesh anchorGuideLabel;

        // HADO Domain Deployment VFX
        private Transform deployVfxRoot;
        private Transform pillarTransform;
        private MeshRenderer pillarRenderer;
        private Transform scanRingPrimary;
        private MeshRenderer scanRingPrimaryRenderer;
        private Transform scanRingSecondary;
        private MeshRenderer scanRingSecondaryRenderer;
        private Transform[] cornerBrackets;
        private MeshRenderer[] cornerRenderers;
        private Vector3[] cornerTargetOffsets;
        private Transform[] perimeterStrips;
        private MeshRenderer[] perimeterRenderers;
        private Vector3[] perimeterTargetPos;
        private Vector3[] perimeterTargetScale;
        private bool deployVfxPlaying;
        private float deployVfxElapsed;

        private struct MarkerSample
        {
            internal int Id;
            internal Vector3 Pos;
            internal Quaternion Rot;
        }

        private readonly ConcurrentQueue<MarkerSample> pendingMarkerSamples = new ConcurrentQueue<MarkerSample>();
        private bool enterpriseMarkerAcquired;
        private TaskCompletionSource<bool> lbeStatusRequest;
        private bool lbeStatusRead;
        private bool markerCallbackRegistered;
        private float nextMarkerRegisterAttempt;

        private void CancelCloudSharedRequests()
        {
            if (sharedRequest != null)
            {
                sharedRequest.Cancel();
                sharedRequest = null;
            }
            if (sharedHandle != 0 && sharedHandle != anchorHandle)
                PXR_MixedReality.DestroyAnchor(sharedHandle);
            sharedHandle = 0;
        }

        private void CancelAnchorPublication()
        {
            publishRequest?.Cancel();
            publishRequest = null;
            SharingAnchor = false;
        }

        private readonly List<XRInputSubsystem> manualInputs = new List<XRInputSubsystem>();

        private void OnEnable()
        {
            using (var build = new AndroidJavaClass("android.os.Build"))
                PXR_Plugin.System.ProductName = CourtRecovery.AnchorProduct(
                    build.GetStatic<string>("MODEL"), PXR_Plugin.System.ProductName);
            lifetime = new CancellationTokenSource();
            PXR_Manager.VstDisplayStatusChanged += ReportPassthrough;
            PXR_Plugin.System.RecenterSuccess += InvalidateManualTrackingOrigin;
            PXR_Plugin.System.UserPresenceChangedAction += ManualPresenceChanged;
            SubsystemManager.GetSubsystems(manualInputs);
            foreach (var input in manualInputs) input.trackingOriginUpdated += ManualOriginChanged;
            AcquireEnterpriseMarkerService();
        }

        private void AcquireEnterpriseMarkerService()
        {
            if (enterpriseMarkerAcquired)
                return;
            enterpriseMarkerAcquired = true;
            PicoEnterpriseBridge.Acquire(null);
        }

        private void ProbeEnterpriseLargeSpaceStatus()
        {
            if (!PicoEnterpriseBridge.IsBound || lbeStatusRequest != null)
                return;
            var request = new TaskCompletionSource<bool>();
            lbeStatusRequest = request;
            try
            {
                PXR_Enterprise.GetSwitchLargeSpaceStatus(status =>
                {
                    string s = (status ?? "").Trim();
                    request.TrySetResult(s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase));
                });
            }
            catch (Exception ex)
            {
                request.TrySetResult(false);
                Debug.LogWarning($"[PicoArena][LBE] GetSwitchLargeSpaceStatus skipped: {ex.Message}");
            }
        }

        private void EnsureMarkerCallbackRegistered()
        {
            if (markerCallbackRegistered || !PicoEnterpriseBridge.IsBound)
                return;
            if (Time.unscaledTime < nextMarkerRegisterAttempt)
                return;
            nextMarkerRegisterAttempt = Time.unscaledTime + 2.0f;
            try
            {
                try
                {
                    PXR_Enterprise.SwitchSystemFunction(
                        SystemFunctionSwitchEnum.SFS_TRACKING_ENABLE_DYNAMIC_MARKER, SwitchEnum.S_ON);
                }
                catch (Exception swEx)
                {
                    Debug.LogWarning($"[PicoArena][Marker] SFS_TRACKING_ENABLE_DYNAMIC_MARKER skipped: {swEx.Message}");
                }

                int ret = PXR_Enterprise.SetMarkerInfoCallback(
                    TrackingOriginModeFlags.Floor, 0f, OnEnterpriseMarkersReceived);
                if (ret == 0)
                {
                    markerCallbackRegistered = true;
                    Debug.Log("[PicoArena][Marker] Registered PICO Enterprise offline ArUco marker callback (Floor mode).");
                }
                else
                {
                    Debug.LogWarning($"[PicoArena][Marker] SetMarkerInfoCallback returned {ret}; will retry.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Marker] SetMarkerInfoCallback exception: {ex.Message}");
            }
        }

        private void OnEnterpriseMarkersReceived(List<MarkerInfo> markers)
        {
            if (IsManualRoomAlignment || lbeOriginMode || IsLbeOriginRequested || markers == null || markers.Count == 0)
                return;
            for (int i = 0; i < markers.Count; i++)
            {
                MarkerInfo m = markers[i];
                if (m == null || m.validFlag != 1)
                    continue;
                pendingMarkerSamples.Enqueue(new MarkerSample
                {
                    Id = m.iMarkerId,
                    Pos = new Vector3((float)m.posX, (float)m.posY, (float)m.posZ),
                    Rot = new Quaternion((float)m.rotationX, (float)m.rotationY, (float)m.rotationZ, (float)m.rotationW)
                });
            }
        }

        private void DrainOfflineMarkerSamples()
        {
            if (!markerCallbackRegistered && PicoEnterpriseBridge.IsBound)
                EnsureMarkerCallbackRegistered();

            bool allowScan = !IsCombatActive && !markerFilter.IsLocked && roomAnchorId == Guid.Empty;
            float now = Time.unscaledTime;
            while (pendingMarkerSamples.TryDequeue(out MarkerSample sample))
            {
                if (!allowScan)
                    continue;
                if (!markerFilter.FeedSample(sample.Id, sample.Pos, sample.Rot, now, out bool justLocked))
                    continue;

                if (justLocked)
                {
                    string markerAnchor = ArenaMarkerAligner.FormatMarkerAnchorId(markerFilter.LockedMarkerId);
                    PublishedAnchorId = markerAnchor;
                    SharedAnchorLocated = true;
                    AnchorLocated = true;
                    SharedAnchorStatus = $"离线标定码 #{markerFilter.LockedMarkerId} 已精准对齐（{(markerFilter.LockedIsFloor ? "地面" : "墙面")}）";
                    if (arenaRoot)
                    {
                        alignStartPos = trackedArenaPose.position;
                        alignStartRot = trackedArenaPose.rotation;
                        alignElapsed = 0f;
                        isAligning = true;
                    }
                    PlayDomainDeployVfx();
                    NotifyDomainDeployed(markerFilter.LockedPosition);
                    Debug.Log($"[PicoArena][Marker] Locked offline marker #{markerFilter.LockedMarkerId} pos={markerFilter.LockedPosition} yaw={markerFilter.LockedRotation.eulerAngles.y:0.1} floor={markerFilter.LockedIsFloor}");
                    allowScan = false;
                }
                else
                {
                    int pct = Mathf.Clamp(Mathf.RoundToInt(markerFilter.Progress * 100f), 1, 99);
                    SharedAnchorStatus = $"正在识别离线标定码 #{markerFilter.ActiveCandidateId}（{pct}%）· 请保持稳定";
                }
            }
        }

        private void Start()
        {
            sharedProps ??= new MaterialPropertyBlock();
            mainCam = GetComponentInChildren<Camera>(true);
            ApplyPassthrough();
            reapplyPassthroughAt = Time.unscaledTime + 0.25f;
            EnsureChargeIndicator();
            EnsureDeployVfx();
            UpdateIdlePreviewPose();
            HideMarker();
        }

        private void OnApplicationPause(bool paused)
        {
            manualPaused = paused;
            InvalidateManualTrackingOrigin();
            if (paused) return;
            manualRemoved = false;
            ApplyPassthrough();
            reapplyPassthroughAt = Time.unscaledTime + 0.25f;
        }

        private void OnApplicationFocus(bool focused)
        {
            InvalidateManualTrackingOrigin();
            if (!focused) return;
            manualRemoved = false;
            if (lbeStatusRead)
            {
                lbeStatusRequest = null;
                lbeStatusRead = false;
            }
            ApplyPassthrough();
            reapplyPassthroughAt = Time.unscaledTime + 0.25f;
        }

        private void ApplyPassthrough()
        {
            PXR_Manager.EnableVideoSeeThrough = passthroughDesired;
            PXR_Plugin.Boundary.UPxr_SetSeeThroughBackground(passthroughDesired);
            if (mainCam)
            {
                mainCam.clearFlags = CameraClearFlags.SolidColor;
                mainCam.backgroundColor = Color.clear;
            }
        }

        private void Update()
        {
            if (reapplyPassthroughAt >= 0f && Time.unscaledTime >= reapplyPassthroughAt)
            {
                reapplyPassthroughAt = -1f;
                ApplyPassthrough();
            }

            ProbeEnterpriseLargeSpaceStatus();
            if (!lbeStatusRead && lbeStatusRequest != null && lbeStatusRequest.Task.IsCompleted)
            {
                lbeStatusRead = true;
                ApplyEnterpriseLargeSpaceStatus(lbeStatusRequest.Task.Result);
            }

            if (IsManualRoomAlignment)
            {
                if (chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf)
                    chargeIndicatorRoot.gameObject.SetActive(false);
                PollManualRoomAlignment();
                UpdateDomainDeployVfx(Time.unscaledDeltaTime);
                return;
            }

            // Enterprise LBE shared-map direct origin mode (zero marker, zero Hold-A, zero cloud)
            if (lbeOriginMode || IsLbeOriginRequested)
            {
                if (lbeOriginMode && arenaRoot)
                    SetTrackedArenaPose(Vector3.zero, Quaternion.identity);
                UpdateDomainDeployVfx(Time.unscaledDeltaTime);
                return;
            }

            DrainOfflineMarkerSamples();

            // Offline Enterprise ArUco marker co-location (zero cloud / zero App ID)
            if (offlineMarkerMode || (roomAnchorId == Guid.Empty && markerFilter.IsLocked))
            {
                holdTracker.Reset();
                if (chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf)
                    chargeIndicatorRoot.gameObject.SetActive(false);

                if (markerFilter.IsLocked)
                {
                    SharedAnchorLocated = true;
                    AnchorLocated = true;
                    if (arenaRoot)
                    {
                        if (isAligning)
                        {
                            alignElapsed += Time.unscaledDeltaTime;
                            float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(alignElapsed / AlignDuration));
                            SetTrackedArenaPose(
                                Vector3.Lerp(alignStartPos, markerFilter.LockedPosition, t),
                                Quaternion.Slerp(alignStartRot, markerFilter.LockedRotation, t));
                            if (alignElapsed >= AlignDuration)
                            {
                                SetTrackedArenaPose(markerFilter.LockedPosition, markerFilter.LockedRotation);
                                isAligning = false;
                                NotifyDomainAligned();
                            }
                        }
                        else
                        {
                            SetTrackedArenaPose(markerFilter.LockedPosition, markerFilter.LockedRotation);
                        }
                    }
                }
                else
                {
                    SharedAnchorLocated = false;
                }

                UpdateDomainDeployVfx(Time.unscaledDeltaTime);
                return;
            }

            if (roomAnchorId != Guid.Empty)
            {
                AnchorLocated = false;
                isAligning = false;
                holdTracker.Reset();
                if (chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf)
                    chargeIndicatorRoot.gameObject.SetActive(false);

                if (sharedHandle != 0)
                {
                    SharedAnchorLocated = PXR_MixedReality.LocateAnchor(
                        sharedHandle, out Vector3 position, out Quaternion rotation) == PxrResult.SUCCESS;
                    if (SharedAnchorLocated && arenaRoot)
                        SetTrackedArenaPose(position, rotation);
                }
                else
                {
                    SharedAnchorLocated = false;
                    if (sharedRequest == null && Time.unscaledTime >= nextSharedAttempt)
                        RequestSharedAnchor();
                }

                UpdateDomainDeployVfx(Time.unscaledDeltaTime);
                return;
            }

            SharedAnchorLocated = false;
            if (anchorHandle != 0)
            {
                AnchorLocated = PXR_MixedReality.LocateAnchor(
                    anchorHandle, out Vector3 position, out Quaternion rotation) == PxrResult.SUCCESS;
                if (AnchorLocated && arenaRoot)
                {
                    if (isAligning)
                    {
                        alignElapsed += Time.unscaledDeltaTime;
                        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(alignElapsed / AlignDuration));
                        SetTrackedArenaPose(
                            Vector3.Lerp(alignStartPos, position, t),
                            Quaternion.Slerp(alignStartRot, rotation, t));
                        if (alignElapsed >= AlignDuration)
                        {
                            SetTrackedArenaPose(position, rotation);
                            isAligning = false;
                            NotifyDomainAligned();
                        }
                    }
                    else
                    {
                        SetTrackedArenaPose(position, rotation);
                    }
                }
            }
            else
            {
                AnchorLocated = false;
                if (!anchorRequested && !PracticeTrackingLocated)
                    UpdateIdlePreviewPose();
            }

            if (ManualDeploymentAllowed?.Invoke() != true)
            {
                holdTracker.Reset();
                if (chargeIndicatorRoot && chargeIndicatorRoot.gameObject.activeSelf)
                    chargeIndicatorRoot.gameObject.SetActive(false);
                UpdateDomainDeployVfx(Time.unscaledDeltaTime);
                return;
            }

            InputDevice controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            bool pressed = controller.isValid && controller.TryGetFeatureValue(CommonUsages.primaryButton, out bool p) && p;
            if (pressed)
                permissionErrorText = null;

            bool anchored = AnchorLocated || PracticeTrackingLocated;
            HoldDeployAction action = holdTracker.Advance(
                pressed, anchored, IsCombatActive, anchorRequested, Time.unscaledDeltaTime);

            float progress = holdTracker.ChargeProgress;
            if (holdTracker.IsCharging || Mathf.Abs(progress - lastReportedProgress) > 0.001f)
            {
                lastReportedProgress = progress;
                NotifyHoldProgress(progress);
            }

            if (action == HoldDeployAction.Canceled)
            {
                NotifyHoldCanceled();
            }
            else if (action == HoldDeployAction.TriggerInitial || action == HoldDeployAction.TriggerRecalibrate)
            {
                ComputeForwardFloorPose(out Vector3 lockPos, out Quaternion lockRot);
                RequestAnchor(lockPos, lockRot, action == HoldDeployAction.TriggerRecalibrate);
            }

            UpdateChargeIndicator(progress, holdTracker.IsCharging, holdTracker.IsRecalibrating);
            UpdateDomainDeployVfx(Time.unscaledDeltaTime);
        }

        private void ComputeForwardFloorPose(out Vector3 floorPos, out Quaternion floorRot)
        {
            if (mainCam)
            {
                ArenaSpace.ProjectFloorPose(mainCam.transform.position, mainCam.transform.forward,
                    PreviewDistance, out floorPos, out floorRot);
                return;
            }
            if (arenaRoot)
            {
                floorPos = new Vector3(arenaRoot.position.x, 0f, arenaRoot.position.z);
                floorRot = Quaternion.Euler(0f, arenaRoot.rotation.eulerAngles.y, 0f);
                return;
            }
            floorPos = new Vector3(0f, 0f, PreviewDistance);
            floorRot = Quaternion.identity;
        }

        private void PollManualRoomAlignment()
        {
            UpdateManualStorage();
            InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!manualTracking || IsCombatActive || (SharedAnchorLocated && ManualCourtEditAllowed?.Invoke() != true) ||
                !Application.isFocused || !mainCam || !mainCam.transform.parent ||
                !right.TryGetFeatureValue(CommonUsages.primaryButton, out bool pressed) ||
                !right.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || !tracked ||
                !right.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 position) ||
                !right.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion rotation))
            {
                PauseManualInteraction();
                return;
            }
            Transform space = mainCam.transform.parent;
            Vector3 controllerPosition = space.TransformPoint(position);
            var ray = new Ray(controllerPosition, space.TransformDirection(rotation * Vector3.forward));
            bool grip = right.TryGetFeatureValue(CommonUsages.gripButton, out bool held) && held;
            bool undoPressed = right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool undoHeld) &&
                undoHeld && !manualUndoHeld;
            manualUndoHeld = undoHeld;
            if (UpdateManualInteraction(controllerPosition, ray, grip))
            {
                manualButtonHeld = pressed;
                manualButtonPressedAt = null;
                return;
            }
            if (undoPressed)
            {
                TryUndoManualCorner();
                manualButtonPressedAt = null;
                return;
            }

            double now = Time.unscaledTimeAsDouble;
            if (pressed && !manualButtonHeld)
                manualButtonPressedAt = now;
            manualButtonHeld = pressed;

            if (!manualButtonPressedAt.HasValue)
                return;
            bool longPress = now - manualButtonPressedAt.Value >= HoldDeployTracker.InitialHoldSeconds;
            if (pressed && !longPress)
                return;
            manualButtonPressedAt = null;

            if (longPress)
                return;

            if (SharedAnchorLocated)
            {
                BeginManualSurvey();
                SharedAnchorStatus = ManualFloorPrompt;
                return;
            }

            if (!manualFloorHeight.HasValue)
            {
                // A deliberate first sample takes priority over an outstanding relocalization.
                BeginManualSurvey();
                manualFloorHeight = controllerPosition.y - ControllerRestHeight;
                floorPreviewCenter = controllerPosition;
                SharedAnchorStatus = "地面高度已记录 · 站在蓝方朝向红方，指向蓝左角（1/3），短按右手 A";
                Debug.Log($"[PicoArena] Manual floor height recorded: {manualFloorHeight.Value:F3} m.");
                return;
            }

            if (manualAwaitingConfirmation)
            {
                ConfirmManualCourt();
                return;
            }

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
                return;
            }
        }

        private bool TryUndoManualCorner()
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

        private bool HasExpectedManualCourtSize =>
            ExpectedManualCourtSize.x >= 2f && ExpectedManualCourtSize.x <= 20f &&
            ExpectedManualCourtSize.y >= 3f && ExpectedManualCourtSize.y <= 20f;

        private Vector2 MeasureManualRectangle()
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

        private void ConfirmManualCourt()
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

        private void UpdateIdlePreviewPose()
        {
            if (!arenaRoot || !mainCam)
                return;
            ComputeForwardFloorPose(out Vector3 floorSpot, out Quaternion floorRot);
            SetTrackedArenaPose(floorSpot, floorRot);
        }

        private void RequestSharedAnchor()
        {
            if (lifetime == null || lifetime.IsCancellationRequested)
                return;
            Guid targetAnchorId = roomAnchorId;
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            sharedRequest = request;
            PXR_PermissionRequest.RequestUserPermissionMR(
                _ => FinishSharedRequest(request, "请在系统设置中授予空间数据权限"),
                _ => DownloadAnchorAsync(targetAnchorId, request),
                _ => FinishSharedRequest(request, "请在系统设置中授予空间数据权限"));
        }

        private void FinishSharedRequest(CancellationTokenSource request, string status)
        {
            if (sharedRequest == request)
            {
                sharedRequest = null;
                nextSharedAttempt = Time.unscaledTime + 4f;
                SharedAnchorStatus = status;
            }
            request.Dispose();
        }

        private async void DownloadAnchorAsync(Guid anchorId, CancellationTokenSource request)
        {
            string status = "正在下载场地锚点";
            if (sharedRequest == request)
                SharedAnchorStatus = status;
            try
            {
                CancellationToken token = request.Token;
                token.ThrowIfCancellationRequested();
                if (!await StartAnchorProvider(token))
                {
                    status = "空间服务未就绪，稍后重试";
                    return;
                }

                PxrResult downloaded = await PXR_MixedReality.DownloadSharedSpatialAnchorAsync(anchorId, token);
                if (downloaded != PxrResult.SUCCESS)
                {
                    status = "下载失败，请检查头显网络，稍后重试";
                    Debug.LogWarning($"[PicoArena] Download shared anchor: {downloaded}");
                    return;
                }

                var query = await PXR_MixedReality.QuerySpatialAnchorAsync(new[] { anchorId }, token);
                if (query.result != PxrResult.SUCCESS || query.anchorHandleList == null || query.anchorHandleList.Count == 0)
                {
                    status = "未找到下载的场地锚点，稍后重试";
                    return;
                }

                bool assigned = false;
                for (int i = 0; i < query.anchorHandleList.Count; i++)
                {
                    ulong handle = query.anchorHandleList[i];
                    if (i == 0 && !token.IsCancellationRequested && sharedRequest == request && roomAnchorId == anchorId && this && isActiveAndEnabled)
                    {
                        sharedHandle = handle;
                        assigned = true;
                    }
                    else if (handle != anchorHandle)
                    {
                        PXR_MixedReality.DestroyAnchor(handle);
                    }
                }
                status = assigned ? "请看向场地以完成定位" : "";
            }
            catch (OperationCanceledException)
            {
                status = "";
            }
            catch (Exception error)
            {
                status = "共享锚点服务暂不可用，稍后重试";
                Debug.LogException(error, this);
            }
            finally
            {
                FinishSharedRequest(request, status);
            }
        }

        private async void PublishAnchorAsync(CancellationTokenSource request)
        {
            CancellationToken token = request.Token;
            SharingAnchor = true;
            SharedAnchorStatus = "正在建立并上传场地锚点";
            try
            {
                EnsureLocalAnchor();
                float expires = Time.realtimeSinceStartup + 20f;
                while (!AnchorLocated && Time.realtimeSinceStartup < expires)
                    await System.Threading.Tasks.Task.Delay(150, token);

                if (!AnchorLocated || anchorHandle == 0)
                {
                    SharedAnchorStatus = "场地定位失败，请检查权限后重试";
                    return;
                }

                var share = await PXR_MixedReality.UploadSpatialAnchorAsync(anchorHandle, token);
                token.ThrowIfCancellationRequested();
                if (roomAnchorId != Guid.Empty)
                    return;
                if (share.result == PxrResult.SUCCESS && share.uuid != Guid.Empty)
                {
                    PublishedAnchorId = share.uuid.ToString();
                    SharedAnchorStatus = "场地锚点已上传";
                }
                else
                {
                    SharedAnchorStatus = "上传失败，请检查头显网络后重试";
                    Debug.LogWarning($"[PicoArena] Upload shared anchor: {share.result}");
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                SharedAnchorStatus = "上传失败，请稍后重试";
                Debug.LogException(error, this);
            }
            finally
            {
                if (publishRequest == request)
                {
                    publishRequest = null;
                    SharingAnchor = false;
                }
                request.Dispose();
            }
        }

        private static async System.Threading.Tasks.Task<bool> StartAnchorProvider(CancellationToken token)
        {
            var provider = PxrSenseDataProviderType.SpatialAnchor;
            if (PXR_MixedReality.GetSenseDataProviderState(provider, out var state) == PxrResult.SUCCESS
                && state == PxrSenseDataProviderState.Running)
                return true;
            return await PXR_MixedReality.StartSenseDataProvider(provider, token) == PxrResult.SUCCESS;
        }

        private void RequestAnchor(Vector3 targetPos, Quaternion targetRot, bool isRecalibrate)
        {
            if (lifetime == null || lifetime.IsCancellationRequested)
                return;
            using var androidBuild = new AndroidJavaClass("android.os.Build");
            if (PracticeTrackingAllowed?.Invoke() == true && androidBuild.GetStatic<string>("MODEL") == "A8110")
            {
                LockPracticeTrackingOrigin(targetPos, targetRot);
                return;
            }

            anchorRequested = true;
            permissionErrorText = null;
            if (anchorGuideLabel)
                anchorGuideLabel.text = isRecalibrate ? "正在更新对战领域空间锚点..." : "正在锁定空间锚点...";

            CancellationToken cancellation = lifetime.Token;
            PXR_PermissionRequest.RequestUserPermissionMR(
                _ => ReportSpatialPermissionDenied(cancellation, targetPos, targetRot),
                _ =>
                {
                    if (!cancellation.IsCancellationRequested && this && isActiveAndEnabled &&
                        !IsManualRoomAlignment && !lbeOriginMode && !IsLbeOriginRequested)
                    {
                        Debug.Log("[PicoArena] Spatial data permission granted.");
                        CreateAnchor(cancellation, targetPos, targetRot, isRecalibrate);
                    }
                },
                _ => ReportSpatialPermissionDenied(cancellation, targetPos, targetRot));
        }

        private void LockPracticeTrackingOrigin(Vector3 position, Quaternion rotation, bool playFeedback = true)
        {
            anchorRequested = false;
            isAligning = false;
            if (anchorHandle != 0)
            {
                PXR_MixedReality.DestroyAnchor(anchorHandle);
                anchorHandle = 0;
            }
            AnchorLocated = false;
            PracticeTrackingLocated = true;
            SetTrackedArenaPose(position, rotation);
            permissionErrorText = null;
            HideMarker();
            if (playFeedback)
            {
                PlayDomainDeployVfx();
                NotifyDomainDeployed(position);
                NotifyDomainAligned();
            }
            Debug.Log("[PicoArena] Local practice tracking origin locked.");
        }

        private void ReportSpatialPermissionDenied(CancellationToken cancellation, Vector3 position, Quaternion rotation)
        {
            if (cancellation.IsCancellationRequested || !this || !isActiveAndEnabled || !anchorRequested)
                return;
            if (PracticeTrackingAllowed?.Invoke() == true && !lbeOriginMode && !IsLbeOriginRequested)
            {
                LockPracticeTrackingOrigin(position, rotation);
                return;
            }
            anchorRequested = false;
            permissionErrorText = "未获取空间定位权限\n请在 PICO 设置中开启权限后长按右手 A 键重试";
            Debug.LogWarning("[PicoArena] Spatial data permission unavailable. Check the app's permissions in PICO Settings.");
        }

        private async void CreateAnchor(CancellationToken cancellation, Vector3 lockPos, Quaternion lockRot, bool isRecalibrate)
        {
            try
            {
                var provider = PxrSenseDataProviderType.SpatialAnchor;
                if (PXR_MixedReality.GetSenseDataProviderState(provider, out var state) != PxrResult.SUCCESS
                    || state != PxrSenseDataProviderState.Running)
                {
                    PxrResult started = await PXR_MixedReality.StartSenseDataProvider(provider, cancellation);
                    if (cancellation.IsCancellationRequested || !this || !isActiveAndEnabled)
                        return;
                    if (started != PxrResult.SUCCESS)
                    {
                        Debug.LogWarning($"[PicoArena] Could not start the spatial anchor service: {started}");
                        permissionErrorText = "空间锚点服务启动失败\n请长按右手 A 键重试";
                        return;
                    }
                }

                cancellation.ThrowIfCancellationRequested();
                lockPos.y = 0f;
                lockRot = Quaternion.Euler(0f, lockRot.eulerAngles.y, 0f);

                var anchor = await PXR_MixedReality.CreateSpatialAnchorAsync(lockPos, lockRot, cancellation);
                if (cancellation.IsCancellationRequested || !this || !isActiveAndEnabled ||
                    IsManualRoomAlignment || lbeOriginMode || IsLbeOriginRequested)
                {
                    if (anchor.result == PxrResult.SUCCESS && anchor.anchorHandle != 0)
                        PXR_MixedReality.DestroyAnchor(anchor.anchorHandle);
                    return;
                }

                if (anchor.result != PxrResult.SUCCESS)
                {
                    Debug.LogWarning($"[PicoArena] Could not create the spatial anchor: {anchor.result}");
                    permissionErrorText = "空间锚点创建失败\n请长按右手 A 键重试";
                    return;
                }

                ulong oldHandle = anchorHandle;
                anchorHandle = anchor.anchorHandle;
                if (oldHandle != 0)
                    PXR_MixedReality.DestroyAnchor(oldHandle);

                bool deferredAlignment = false;
                AnchorLocated = true;
                if (arenaRoot)
                {
                    if (isRecalibrate && oldHandle != 0)
                    {
                        alignStartPos = trackedArenaPose.position;
                        alignStartRot = trackedArenaPose.rotation;
                        alignElapsed = 0f;
                        isAligning = true;
                        deferredAlignment = true;
                    }
                    else
                    {
                        isAligning = false;
                        SetTrackedArenaPose(lockPos, lockRot);
                    }
                }

                if (marker)
                {
                    markerBlock ??= new MaterialPropertyBlock();
                    markerBlock.SetColor(ColorId, PracticeStage.Cyan);
                    marker.SetPropertyBlock(markerBlock);
                }
                HideMarker();
                permissionErrorText = null;
                PlayDomainDeployVfx();
                NotifyDomainDeployed(lockPos);
                if (!deferredAlignment)
                    NotifyDomainAligned();

                Vector3 headPos = mainCam ? mainCam.transform.position : Vector3.zero;
                Debug.Log($"[PicoArena] 空间锚点已{(isRecalibrate ? "重新校准" : "锁定")}: uuid={anchor.uuid}, anchorPos={lockPos}, headPos={headPos}");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
            }
            finally
            {
                anchorRequested = false;
            }
        }

        private Material CreateGlowMaterial(Color baseColor, float fresnelBoost = 0.8f)
        {
            Shader glow = Shader.Find("PicoArena/Practice Glow");
            if (!glow)
                glow = Shader.Find("Sprites/Default");
            var mat = new Material(glow);
            if (mat.HasProperty(ColorId))
                mat.SetColor(ColorId, baseColor);
            if (mat.HasProperty("_FresnelBoost"))
                mat.SetFloat("_FresnelBoost", fresnelBoost);
            if (mat.HasProperty("_FresnelPower"))
                mat.SetFloat("_FresnelPower", 1.8f);
            ownedMaterials.Add(mat);
            return mat;
        }

        private Mesh BuildRingMesh(float innerRadius, float outerRadius, int segments)
        {
            var mesh = new Mesh { name = "ArenaProbe_Ring" };
            int vCount = (segments + 1) * 2;
            var verts = new Vector3[vCount];
            var norms = new Vector3[vCount];
            var tris = new int[segments * 6];
            for (int i = 0; i <= segments; i++)
            {
                float a = (i / (float)segments) * Mathf.PI * 2f;
                float s = Mathf.Sin(a);
                float c = Mathf.Cos(a);
                verts[i * 2] = new Vector3(s * innerRadius, 0f, c * innerRadius);
                verts[i * 2 + 1] = new Vector3(s * outerRadius, 0f, c * outerRadius);
                norms[i * 2] = Vector3.up;
                norms[i * 2 + 1] = Vector3.up;
                if (i < segments)
                {
                    int b = i * 2;
                    int ti = i * 6;
                    tris[ti] = b;
                    tris[ti + 1] = b + 1;
                    tris[ti + 2] = b + 2;
                    tris[ti + 3] = b + 1;
                    tris[ti + 4] = b + 3;
                    tris[ti + 5] = b + 2;
                }
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            ownedMeshes.Add(mesh);
            return mesh;
        }

        private Mesh BuildCylinderMesh(float radius, float height, int segments)
        {
            var mesh = new Mesh { name = "ArenaProbe_Pillar" };
            int vCount = (segments + 1) * 2;
            var verts = new Vector3[vCount];
            var norms = new Vector3[vCount];
            var tris = new int[segments * 6];
            for (int i = 0; i <= segments; i++)
            {
                float a = (i / (float)segments) * Mathf.PI * 2f;
                float s = Mathf.Sin(a);
                float c = Mathf.Cos(a);
                var n = new Vector3(s, 0f, c);
                verts[i * 2] = n * radius;
                verts[i * 2 + 1] = n * radius + Vector3.up * height;
                norms[i * 2] = n;
                norms[i * 2 + 1] = n;
                if (i < segments)
                {
                    int b = i * 2;
                    int ti = i * 6;
                    tris[ti] = b;
                    tris[ti + 1] = b + 2;
                    tris[ti + 2] = b + 1;
                    tris[ti + 3] = b + 2;
                    tris[ti + 4] = b + 3;
                    tris[ti + 5] = b + 1;
                }
            }
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            ownedMeshes.Add(mesh);
            return mesh;
        }

        private Mesh BuildQuadMesh()
        {
            var mesh = new Mesh { name = "ArenaProbe_QuadXZ" };
            mesh.vertices = new[]
            {
                new Vector3(-0.5f, 0f, -0.5f),
                new Vector3(0.5f, 0f, -0.5f),
                new Vector3(0.5f, 0f, 0.5f),
                new Vector3(-0.5f, 0f, 0.5f)
            };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            ownedMeshes.Add(mesh);
            return mesh;
        }

        private Mesh BuildCornerBracketMesh(float armLength, float armWidth)
        {
            var mesh = new Mesh { name = "ArenaProbe_CornerL" };
            mesh.vertices = new[]
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(armLength, 0f, 0f),
                new Vector3(armLength, 0f, armWidth),
                new Vector3(armWidth, 0f, armWidth),
                new Vector3(armWidth, 0f, armLength),
                new Vector3(0f, 0f, armLength)
            };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.triangles = new[]
            {
                0, 2, 1,
                0, 3, 2,
                0, 5, 3,
                3, 5, 4
            };
            mesh.RecalculateBounds();
            ownedMeshes.Add(mesh);
            return mesh;
        }

        private MeshRenderer CreateMeshPart(Transform parent, string partName, Mesh mesh, Material mat, Vector3 localPos)
        {
            var go = new GameObject(partName, typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return mr;
        }

        private void EnsureChargeIndicator()
        {
            if (chargeIndicatorRoot)
                return;

            var rootGo = new GameObject("HADO Deploy Charge Indicator");
            chargeIndicatorRoot = rootGo.transform;

            Material ringMat = CreateGlowMaterial(PracticeStage.WithAlpha(PracticeStage.Cyan, 0.45f), 0.35f);
            trackRingRenderer = CreateMeshPart(
                chargeIndicatorRoot, "TrackRing", BuildRingMesh(0.48f, 0.54f, RingSegments), ringMat, new Vector3(0f, 0.014f, 0f));

            progressArcMesh = new Mesh { name = "ArenaProbe_ProgressArc" };
            progressArcMesh.MarkDynamic();
            int vCount = (RingSegments + 1) * 2;
            progressVertices = new Vector3[vCount];
            progressNormals = new Vector3[vCount];
            progressTriangles = new int[RingSegments * 6];
            for (int i = 0; i < vCount; i++)
                progressNormals[i] = Vector3.up;
            for (int i = 0; i < RingSegments; i++)
            {
                int b = i * 2;
                int ti = i * 6;
                progressTriangles[ti] = b;
                progressTriangles[ti + 1] = b + 1;
                progressTriangles[ti + 2] = b + 2;
                progressTriangles[ti + 3] = b + 1;
                progressTriangles[ti + 4] = b + 3;
                progressTriangles[ti + 5] = b + 2;
            }
            ownedMeshes.Add(progressArcMesh);

            progressArcRenderer = CreateMeshPart(
                chargeIndicatorRoot, "ProgressArc", progressArcMesh, ringMat, new Vector3(0f, 0.017f, 0f));
            UpdateProgressArcMesh(0f);

            centerDotRenderer = CreateMeshPart(
                chargeIndicatorRoot, "CenterDot", BuildRingMesh(0.01f, 0.14f, 24), ringMat, new Vector3(0f, 0.015f, 0f));
            centerDotTransform = centerDotRenderer.transform;

            var labelGo = new GameObject("Anchor Guide Label", typeof(TextMesh));
            labelGo.transform.SetParent(chargeIndicatorRoot, false);
            labelGo.transform.localPosition = new Vector3(0f, 1.35f, 0f);
            anchorGuideLabel = labelGo.GetComponent<TextMesh>();
            PracticeStage.ApplyUiFont(anchorGuideLabel);
            anchorGuideLabel.fontSize = 54;
            anchorGuideLabel.characterSize = 0.014f;
            anchorGuideLabel.anchor = TextAnchor.MiddleCenter;
            anchorGuideLabel.alignment = TextAlignment.Center;
            anchorGuideLabel.color = PracticeStage.Cyan;
        }

        private void UpdateProgressArcMesh(float progress)
        {
            if (!progressArcMesh)
                return;
            float clamped = Mathf.Clamp01(progress);
            const float innerR = 0.44f;
            const float outerR = 0.58f;
            float maxAngle = clamped * Mathf.PI * 2f;

            for (int i = 0; i <= RingSegments; i++)
            {
                float a = (i / (float)RingSegments) * maxAngle;
                float s = Mathf.Sin(a);
                float c = Mathf.Cos(a);
                progressVertices[i * 2] = new Vector3(s * innerR, 0f, c * innerR);
                progressVertices[i * 2 + 1] = new Vector3(s * outerR, 0f, c * outerR);
            }
            progressArcMesh.vertices = progressVertices;
            progressArcMesh.normals = progressNormals;
            progressArcMesh.triangles = progressTriangles;
            progressArcMesh.RecalculateBounds();
        }

        private void UpdateChargeIndicator(float progress, bool isCharging, bool isRecalibrating)
        {
            if (!chargeIndicatorRoot)
                return;

            bool show = (!AnchorLocated && !PracticeTrackingLocated) || anchorRequested || isCharging || progress > 0.001f;
            if (chargeIndicatorRoot.gameObject.activeSelf != show)
                chargeIndicatorRoot.gameObject.SetActive(show);
            if (!show)
                return;

            sharedProps ??= new MaterialPropertyBlock();
            ComputeForwardFloorPose(out Vector3 floorPos, out Quaternion floorRot);
            chargeIndicatorRoot.SetPositionAndRotation(floorPos, floorRot);

            float pulse = 0.85f + 0.15f * Mathf.Sin(Time.unscaledTime * 4.5f);
            if (trackRingRenderer)
            {
                Color trackCol = CyanColor;
                trackCol.a = (isCharging ? 0.34f : 0.22f) * pulse;
                sharedProps.SetColor(ColorId, trackCol);
                trackRingRenderer.SetPropertyBlock(sharedProps);
            }

            if (progressArcRenderer)
            {
                bool showArc = progress > 0.005f;
                if (progressArcRenderer.enabled != showArc)
                    progressArcRenderer.enabled = showArc;
                if (showArc)
                {
                    UpdateProgressArcMesh(progress);
                    Color arcCol = Color.Lerp(CyanColor, GoldColor, progress);
                    arcCol.a = Mathf.Lerp(0.70f, 0.98f, progress);
                    sharedProps.SetColor(ColorId, arcCol);
                    progressArcRenderer.SetPropertyBlock(sharedProps);
                }
            }

            if (centerDotTransform && centerDotRenderer)
            {
                float dotScale = isCharging ? Mathf.Lerp(0.45f, 1.35f, progress) : 0.45f * pulse;
                centerDotTransform.localScale = Vector3.one * dotScale;
                Color dotCol = isCharging ? Color.Lerp(CyanColor, GoldColor, progress) : CyanColor;
                dotCol.a = isCharging ? Mathf.Lerp(0.45f, 0.95f, progress) : 0.35f;
                sharedProps.SetColor(ColorId, dotCol);
                centerDotRenderer.SetPropertyBlock(sharedProps);
            }

            if (anchorGuideLabel)
            {
                if (mainCam)
                {
                    anchorGuideLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                        anchorGuideLabel.transform.position - mainCam.transform.position,
                        Vector3.up,
                        anchorGuideLabel.transform.rotation);
                }

                int pct = Mathf.RoundToInt(progress * 100f);
                if (!string.IsNullOrEmpty(permissionErrorText))
                {
                    anchorGuideLabel.text = permissionErrorText;
                    anchorGuideLabel.color = PracticeStage.Crimson;
                }
                else if (anchorRequested)
                {
                    anchorGuideLabel.text = isRecalibrating ? "正在更新对战领域空间锚点..." : "正在锁定空间锚点...";
                    anchorGuideLabel.color = PracticeStage.Gold;
                }
                else if (isCharging)
                {
                    anchorGuideLabel.text = isRecalibrating
                        ? $"正在重新校准领域基准... {pct}%\n松开取消 · 保持完成部署"
                        : $"正在蓄力展开对战领域... {pct}%\n请保持按住右手 A 键";
                    anchorGuideLabel.color = Color.Lerp(PracticeStage.Cyan, PracticeStage.Gold, progress);
                }
                else
                {
                    anchorGuideLabel.text = "HADO MR 空间锚点校准\n请面向空旷地面\n长按右手 A 键 0.8 秒展开对战领域";
                    anchorGuideLabel.color = PracticeStage.Cyan;
                }
            }
        }

        private void EnsureDeployVfx()
        {
            if (deployVfxRoot || !arenaRoot)
                return;

            var rootGo = new GameObject("HADO Domain Deploy VFX");
            deployVfxRoot = rootGo.transform;
            deployVfxRoot.SetParent(arenaRoot, false);
            deployVfxRoot.localPosition = Vector3.zero;
            deployVfxRoot.localRotation = Quaternion.identity;

            Material vfxMat = CreateGlowMaterial(PracticeStage.WithAlpha(PracticeStage.Cyan, 0.7f), 1.1f);
            Mesh ringMesh = BuildRingMesh(0.84f, 1.00f, 64);
            Mesh quadMesh = BuildQuadMesh();
            Mesh cornerMesh = BuildCornerBracketMesh(0.75f, 0.055f);

            pillarRenderer = CreateMeshPart(
                deployVfxRoot, "Energy Pillar Shockwave", BuildCylinderMesh(1f, 1f, 32), vfxMat, Vector3.zero);
            pillarTransform = pillarRenderer.transform;

            scanRingPrimaryRenderer = CreateMeshPart(
                deployVfxRoot, "Ground Scan Ring 1", ringMesh, vfxMat, new Vector3(0f, 0.018f, 0f));
            scanRingPrimary = scanRingPrimaryRenderer.transform;

            scanRingSecondaryRenderer = CreateMeshPart(
                deployVfxRoot, "Ground Scan Ring 2", ringMesh, vfxMat, new Vector3(0f, 0.020f, 0f));
            scanRingSecondary = scanRingSecondaryRenderer.transform;

            // Four tactical L-corners covering X in [-2.9, 2.9], Z in [-1.6, 4.7]
            cornerBrackets = new Transform[4];
            cornerRenderers = new MeshRenderer[4];
            cornerTargetOffsets = new[]
            {
                new Vector3(-2.9f, 0.012f, -1.6f),
                new Vector3(2.9f, 0.012f, -1.6f),
                new Vector3(-2.9f, 0.012f, 4.7f),
                new Vector3(2.9f, 0.012f, 4.7f)
            };
            float[] cornerYaw = { 0f, 270f, 90f, 180f };
            for (int i = 0; i < 4; i++)
            {
                cornerRenderers[i] = CreateMeshPart(
                    deployVfxRoot, $"Corner Bracket {i + 1}", cornerMesh, vfxMat, new Vector3(0f, 0.012f, 0f));
                cornerBrackets[i] = cornerRenderers[i].transform;
                cornerBrackets[i].localRotation = Quaternion.Euler(0f, cornerYaw[i], 0f);
            }

            // Perimeter boundary lines + mid-court line (z = 1.55)
            perimeterStrips = new Transform[5];
            perimeterRenderers = new MeshRenderer[5];
            perimeterTargetPos = new[]
            {
                new Vector3(0f, 0.011f, -1.6f),
                new Vector3(0f, 0.011f, 4.7f),
                new Vector3(-2.9f, 0.011f, 1.55f),
                new Vector3(2.9f, 0.011f, 1.55f),
                new Vector3(0f, 0.013f, 1.55f)
            };
            perimeterTargetScale = new[]
            {
                new Vector3(5.8f, 1f, 0.045f),
                new Vector3(5.8f, 1f, 0.045f),
                new Vector3(0.045f, 1f, 6.3f),
                new Vector3(0.045f, 1f, 6.3f),
                new Vector3(5.8f, 1f, 0.055f)
            };
            for (int i = 0; i < 5; i++)
            {
                perimeterRenderers[i] = CreateMeshPart(
                    deployVfxRoot, $"Perimeter Line {i + 1}", quadMesh, vfxMat, new Vector3(0f, 0.011f, 0f));
                perimeterStrips[i] = perimeterRenderers[i].transform;
            }

            deployVfxRoot.gameObject.SetActive(false);
        }

        private void PlayDomainDeployVfx()
        {
            EnsureDeployVfx();
            if (!deployVfxRoot)
                return;
            deployVfxElapsed = 0f;
            deployVfxPlaying = true;
            deployVfxRoot.gameObject.SetActive(true);
            UpdateDomainDeployVfx(0f);
        }

        private void UpdateDomainDeployVfx(float deltaTime)
        {
            if (!deployVfxPlaying || !deployVfxRoot)
                return;

            deployVfxElapsed += deltaTime;
            float t = deployVfxElapsed;
            if (t >= DeployVfxDuration)
            {
                deployVfxPlaying = false;
                deployVfxRoot.gameObject.SetActive(false);
                return;
            }

            sharedProps ??= new MaterialPropertyBlock();

            // 1. Center energy pillar shockwave (0.0s .. 0.78s)
            if (pillarTransform && pillarRenderer)
            {
                float p = Mathf.Clamp01(t / 0.78f);
                bool active = p < 1f;
                if (pillarRenderer.enabled != active)
                    pillarRenderer.enabled = active;
                if (active)
                {
                    float ease = 1f - (1f - p) * (1f - p);
                    float radius = Mathf.Lerp(0.36f, 0.07f, ease);
                    float height = Mathf.Lerp(0.15f, 4.3f, ease);
                    pillarTransform.localScale = new Vector3(radius, height, radius);
                    Color col = Color.Lerp(GoldColor, CyanColor, ease);
                    col.a = (1f - p) * 0.78f;
                    sharedProps.SetColor(ColorId, col);
                    pillarRenderer.SetPropertyBlock(sharedProps);
                }
            }

            // 2. Dual expanding holographic ground scan rings
            UpdateScanRing(scanRingPrimary, scanRingPrimaryRenderer, t, 0.0f, 1.08f, GoldColor);
            UpdateScanRing(scanRingSecondary, scanRingSecondaryRenderer, t, 0.16f, 1.15f, CyanColor);

            // 3. Tactical corner L-markers blooming outward from center (0.18s .. 0.92s, hold, fade by 2.15s)
            float cornerBloom = Mathf.Clamp01((t - 0.18f) / 0.74f);
            float cornerEase = 1f - (1f - cornerBloom) * (1f - cornerBloom);
            float cornerFade = t > 1.55f ? Mathf.Clamp01(1f - (t - 1.55f) / 0.60f) : 1f;
            bool showCorners = t >= 0.18f && cornerFade > 0.01f;
            for (int i = 0; i < cornerBrackets.Length; i++)
            {
                if (!cornerBrackets[i] || !cornerRenderers[i])
                    continue;
                if (cornerRenderers[i].enabled != showCorners)
                    cornerRenderers[i].enabled = showCorners;
                if (!showCorners)
                    continue;
                cornerBrackets[i].localPosition = Vector3.Lerp(new Vector3(0f, 0.012f, 0f), cornerTargetOffsets[i], cornerEase);
                cornerBrackets[i].localScale = Vector3.one * Mathf.Lerp(0.25f, 1f, cornerEase);
                Color col = Color.Lerp(GoldColor, CyanColor, cornerEase);
                col.a = Mathf.Lerp(0.10f, 0.62f, cornerEase) * cornerFade;
                sharedProps.SetColor(ColorId, col);
                cornerRenderers[i].SetPropertyBlock(sharedProps);
            }

            // 4. Soft perimeter boundary lines & mid-court line blooming outward from center (0.28s .. 1.05s)
            float lineBloom = Mathf.Clamp01((t - 0.28f) / 0.77f);
            float lineEase = 1f - (1f - lineBloom) * (1f - lineBloom);
            float lineFade = t > 1.50f ? Mathf.Clamp01(1f - (t - 1.50f) / 0.65f) : 1f;
            bool showLines = t >= 0.28f && lineFade > 0.01f;
            for (int i = 0; i < perimeterStrips.Length; i++)
            {
                if (!perimeterStrips[i] || !perimeterRenderers[i])
                    continue;
                if (perimeterRenderers[i].enabled != showLines)
                    perimeterRenderers[i].enabled = showLines;
                if (!showLines)
                    continue;
                perimeterStrips[i].localPosition = Vector3.Lerp(new Vector3(0f, 0.011f, 1.55f), perimeterTargetPos[i], lineEase);
                perimeterStrips[i].localScale = Vector3.Lerp(new Vector3(0.1f, 1f, 0.04f), perimeterTargetScale[i], lineEase);
                Color col = i == 4 ? GoldColor : SoftBlueColor;
                col.a = Mathf.Lerp(0.08f, i == 4 ? 0.42f : 0.30f, lineEase) * lineFade;
                sharedProps.SetColor(ColorId, col);
                perimeterRenderers[i].SetPropertyBlock(sharedProps);
            }
        }

        private void UpdateScanRing(Transform ringTf, MeshRenderer ringRenderer, float elapsed, float delay, float duration, Color baseColor)
        {
            if (!ringTf || !ringRenderer)
                return;
            float localT = elapsed - delay;
            bool active = localT >= 0f && localT < duration;
            if (ringRenderer.enabled != active)
                ringRenderer.enabled = active;
            if (!active)
                return;
            sharedProps ??= new MaterialPropertyBlock();
            float p = Mathf.Clamp01(localT / duration);
            float ease = 1f - (1f - p) * (1f - p);
            float radius = Mathf.Lerp(0.22f, 5.2f, ease);
            ringTf.localScale = new Vector3(radius, 1f, radius);
            Color col = baseColor;
            col.a = (1f - p) * 0.72f;
            sharedProps.SetColor(ColorId, col);
            ringRenderer.SetPropertyBlock(sharedProps);
        }

        private void ReportPassthrough(PxrVstStatus status)
        {
            PassthroughActive = passthroughDesired && status == PxrVstStatus.Enabled;
            Debug.Log($"[PicoArena] Passthrough: {status}");
        }

        private void OnDisable()
        {
            DisposeManualVisuals();
            PXR_Manager.VstDisplayStatusChanged -= ReportPassthrough;
            PXR_Plugin.System.RecenterSuccess -= InvalidateManualTrackingOrigin;
            PXR_Plugin.System.UserPresenceChangedAction -= ManualPresenceChanged;
            foreach (var input in manualInputs) input.trackingOriginUpdated -= ManualOriginChanged;
            manualInputs.Clear();
            PassthroughActive = false;
            if (enterpriseMarkerAcquired)
            {
                enterpriseMarkerAcquired = false;
                markerCallbackRegistered = false;
                PicoEnterpriseBridge.Release(null);
            }
            lbeStatusRequest = null;
            lbeStatusRead = false;
            lbeEnabled = false;
            while (pendingMarkerSamples.TryDequeue(out _)) { }
            AnchorLocated = false;
            PracticeTrackingLocated = false;
            isAligning = false;
            anchorRequested = false;
            deployVfxPlaying = false;
            holdTracker.Reset();
            SetRoomAnchor("");
            if (sharedRequest != null)
            {
                sharedRequest.Cancel();
                sharedRequest = null;
            }
            if (publishRequest != null)
            {
                publishRequest.Cancel();
                publishRequest = null;
            }
            SharedAnchorLocated = false;
            SharingAnchor = false;
            PublishedAnchorId = "";
            SharedAnchorStatus = "";
            if (lifetime != null)
            {
                lifetime.Cancel();
                lifetime.Dispose();
                lifetime = null;
            }
            if (anchorHandle != 0)
            {
                PXR_MixedReality.DestroyAnchor(anchorHandle);
                anchorHandle = 0;
            }
        }

        private void OnDestroy()
        {
            if (chargeIndicatorRoot)
                Destroy(chargeIndicatorRoot.gameObject);
            if (deployVfxRoot)
                Destroy(deployVfxRoot.gameObject);
            for (int i = 0; i < ownedMeshes.Count; i++)
                if (ownedMeshes[i]) Destroy(ownedMeshes[i]);
            for (int i = 0; i < ownedMaterials.Count; i++)
                if (ownedMaterials[i]) Destroy(ownedMaterials[i]);
            ownedMeshes.Clear();
            ownedMaterials.Clear();
        }
#endif
    }
}
