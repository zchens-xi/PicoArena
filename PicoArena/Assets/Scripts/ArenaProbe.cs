using System;
using System.Collections.Generic;
using System.Threading;
using Unity.XR.PXR;
using UnityEngine;
using UnityEngine.XR;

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
    public sealed class ArenaProbe : MonoBehaviour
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

        private readonly HoldDeployTracker holdTracker = new HoldDeployTracker();
        private bool passthroughDesired = true;

        internal void HideMarker()
        {
            if (marker)
                marker.enabled = false;
        }

        internal void SetPassthrough(bool enabled)
        {
            passthroughDesired = enabled;
#if UNITY_ANDROID && !UNITY_EDITOR
            ApplyPassthroughAndBoundary();
#endif
        }

        internal void NotifyHoldProgress(float progress) => OnHoldChargeProgress?.Invoke(progress);
        internal void NotifyDomainDeployed(Vector3 anchorPos) => OnDomainDeployed?.Invoke(anchorPos);
        internal void NotifyDomainAligned() => OnDomainAligned?.Invoke();
        internal void NotifyHoldCanceled() => OnHoldCanceled?.Invoke();

#if UNITY_ANDROID && !UNITY_EDITOR
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly Color CyanColor = new Color(0.24f, 0.96f, 0.90f, 1f);
        private static readonly Color GoldColor = new Color(1.00f, 0.85f, 0.34f, 1f);
        private static readonly Color SoftBlueColor = new Color(0.32f, 0.82f, 1.00f, 1f);

        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly List<Material> ownedMaterials = new List<Material>();
        private MaterialPropertyBlock sharedProps;
        private MaterialPropertyBlock markerBlock;

        private CancellationTokenSource lifetime;
        private Camera mainCam;
        private ulong anchorHandle;
        private bool anchorRequested;
        private float reapplyBoundaryAt = -1f;
        private float lastReportedProgress = -1f;
        private string permissionErrorText;

        // Smooth alignment after recalibration
        private bool isAligning;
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

        private void OnEnable()
        {
            lifetime = new CancellationTokenSource();
            PXR_Manager.VstDisplayStatusChanged += ReportPassthrough;
        }

        private void Start()
        {
            sharedProps ??= new MaterialPropertyBlock();
            mainCam = GetComponentInChildren<Camera>(true);
            ApplyPassthroughAndBoundary();
            reapplyBoundaryAt = Time.unscaledTime + 0.25f;
            EnsureChargeIndicator();
            EnsureDeployVfx();
            UpdateIdlePreviewPose();
            Debug.Log("[PicoArena] 请面向空旷地面，长按右手 A 键 0.8 秒展开 HADO 对战领域。");
        }

        private void OnApplicationPause(bool paused)
        {
            if (!paused)
            {
                ApplyPassthroughAndBoundary();
                reapplyBoundaryAt = Time.unscaledTime + 0.25f;
            }
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused)
            {
                ApplyPassthroughAndBoundary();
                reapplyBoundaryAt = Time.unscaledTime + 0.25f;
            }
        }

        private void ApplyPassthroughAndBoundary()
        {
            PXR_Manager.EnableVideoSeeThrough = passthroughDesired;
            PXR_Plugin.Boundary.UPxr_SetSeeThroughBackground(passthroughDesired);
            if (passthroughDesired)
            {
                PXR_Boundary.SetVisible(false);
                PXR_Boundary.SetGuardianSystemDisable(true);
            }
            if (mainCam)
            {
                mainCam.clearFlags = CameraClearFlags.SolidColor;
                mainCam.backgroundColor = Color.clear;
            }
        }

        private void Update()
        {
            if (reapplyBoundaryAt >= 0f && Time.unscaledTime >= reapplyBoundaryAt)
            {
                reapplyBoundaryAt = -1f;
                ApplyPassthroughAndBoundary();
            }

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
                        arenaRoot.SetPositionAndRotation(
                            Vector3.Lerp(alignStartPos, position, t),
                            Quaternion.Slerp(alignStartRot, rotation, t));
                        if (alignElapsed >= AlignDuration)
                        {
                            arenaRoot.SetPositionAndRotation(position, rotation);
                            isAligning = false;
                            NotifyDomainAligned();
                        }
                    }
                    else
                    {
                        arenaRoot.SetPositionAndRotation(position, rotation);
                    }
                }
            }
            else
            {
                AnchorLocated = false;
                if (!anchorRequested)
                    UpdateIdlePreviewPose();
            }

            InputDevice controller = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            bool pressed = controller.isValid && controller.TryGetFeatureValue(CommonUsages.primaryButton, out bool p) && p;
            if (pressed)
                permissionErrorText = null;

            bool anchored = anchorHandle != 0 && AnchorLocated;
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

        private void UpdateIdlePreviewPose()
        {
            if (!arenaRoot || !mainCam)
                return;
            ComputeForwardFloorPose(out Vector3 floorSpot, out Quaternion floorRot);
            arenaRoot.SetPositionAndRotation(floorSpot, floorRot);
        }

        private void RequestAnchor(Vector3 targetPos, Quaternion targetRot, bool isRecalibrate)
        {
            anchorRequested = true;
            permissionErrorText = null;
            if (anchorGuideLabel)
                anchorGuideLabel.text = isRecalibrate ? "正在更新对战领域空间锚点..." : "正在锁定空间锚点...";

            CancellationToken cancellation = lifetime.Token;
            PXR_PermissionRequest.RequestUserPermissionMR(
                _ => ReportSpatialPermissionDenied(cancellation),
                _ =>
                {
                    if (!cancellation.IsCancellationRequested && this && isActiveAndEnabled)
                    {
                        Debug.Log("[PicoArena] Spatial data permission granted.");
                        CreateAnchor(cancellation, targetPos, targetRot, isRecalibrate);
                    }
                },
                _ => ReportSpatialPermissionDenied(cancellation));
        }

        private void ReportSpatialPermissionDenied(CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested || !this)
                return;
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
                if (cancellation.IsCancellationRequested || !this || !isActiveAndEnabled)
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
                        alignStartPos = arenaRoot.position;
                        alignStartRot = arenaRoot.rotation;
                        alignElapsed = 0f;
                        isAligning = true;
                        deferredAlignment = true;
                    }
                    else
                    {
                        isAligning = false;
                        arenaRoot.SetPositionAndRotation(lockPos, lockRot);
                    }
                }

                if (marker)
                {
                    markerBlock ??= new MaterialPropertyBlock();
                    markerBlock.SetColor(ColorId, new Color(0.2f, 0.9f, 0.46f));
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

            Material ringMat = CreateGlowMaterial(new Color(0.24f, 0.96f, 0.90f, 0.45f), 0.35f);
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

            bool show = !AnchorLocated || anchorRequested || isCharging || progress > 0.001f;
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

            Material vfxMat = CreateGlowMaterial(new Color(0.24f, 0.96f, 0.90f, 0.7f), 1.1f);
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

        private static void ReportPassthrough(PxrVstStatus status)
        {
            Debug.Log($"[PicoArena] Passthrough: {status}");
        }

        private void OnDisable()
        {
            PXR_Manager.VstDisplayStatusChanged -= ReportPassthrough;
            AnchorLocated = false;
            isAligning = false;
            anchorRequested = false;
            deployVfxPlaying = false;
            holdTracker.Reset();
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
