using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ArenaProbe))]
    public sealed partial class ArenaPractice : MonoBehaviour
    {
        private const float RoundDuration = 45f;
        private const float OverdriveStart = 30f;
        private const float ShotRadius = 0.058f;
        private const float ChargedRadius = 0.135f;
        private const float ChargeMinTime = 0.45f;
        private const float ChargeMaxTime = 1.0f;
        private const float ShotLifetime = 0.92f;
        private const float OnlineShotLifetime = 2.6f;
        private const float ChargedSpeedMultiplier = 0.88f;
        private const float ShieldedShotMultiplier = 1.8f;
        private const float ChainWindow = 1.8f;
        private const float TrackingSettleTime = 0.25f;
        private const float EnemySpeed = 4.2f;
        private const float EnemyOrbRadius = 0.14f;
        private const float EnemyTelegraphTime = 0.65f;
        private const int MaxShieldHp = 3;
        private const float ShieldRechargeTime = 4.0f;

        [SerializeField] private Camera view;
        [SerializeField] private Shader practiceSurface;
        [SerializeField] private Shader practiceGlow;
        [SerializeField] private Mesh cube;
        [SerializeField] private Mesh sphere;
        [SerializeField] private Mesh cylinder;

        private readonly List<Pulse> pulses = new List<Pulse>();
        private readonly List<EnemyShot> enemyShots = new List<EnemyShot>();
        private readonly List<Impact> impacts = new List<Impact>();
        private ArenaProbe probe;
        private PracticeStage stage;
        private ArenaAudio audioFx;
        private PicoAndroidWifiLock wifiLock;
        private GameObject shieldVisual;
        private bool isDesktop;
        private bool isReady;
        private bool triggerHeld;
        private bool resetHeld;
        private bool practicePlaceHeld;
        private bool practiceStartHeld;
        private bool practiceClearHeld;
        private float practiceSetupEnteredAt = float.NegativeInfinity;
        private int effectsClearGeneration;
        private float exitHoldElapsed;
        private float spawnInvulnUntil = float.NegativeInfinity;
        private bool wasLocalAlive = true;
        private bool started;
        private bool systemPaused;
        private bool hasLocatedArena;
        private float trackingReadySince = -1f;
        private TextMesh recoveryMessage;
        private float roundTime;
        private float stageTime;
        private float lastShot;
        private float lastHit;
        private float lastDamaged = float.NegativeInfinity;
        private float chargeElapsed;
        private bool charging;
        private bool shieldActive;
        private int shieldHp = MaxShieldHp;
        private float shieldBrokenAt = float.NegativeInfinity;
        private float nextEnemyAttackAt = 3.0f;
        private PracticeTarget telegraphTarget;
        private float telegraphEndAt;
        private int shots;
        private int hits;
        private int score;
        private int chain;
        internal int spawnCounter;
        private Vector3 lastImpact;
        private string lastPopupText = "+100";
        private Color lastPopupColor = PracticeStage.Amber;
        private Vector3 desktopAim;
        private string desktopCalloutText;
        private Color desktopCalloutColor;
        private float desktopCalloutTimer;
        private bool Finished => flowState == FlowState.Summary;
        private bool IsOnlineDead => selectedMode == ArenaMode.LanDuel && flowState == FlowState.Playing && localPetals <= 0;
        private bool IsLanActive => selectedMode == ArenaMode.LanDuel || desktopLanMode || (lanSync != null && lanSync.IsConnected);
        private bool IsOverdrive => !AuthoritativeCombat && flowState == FlowState.Playing && started && roundTime >= CurrentRoundLimit - 15f;
        internal int EffectiveMaxShield => (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom && onlineShieldHp > 0)
            ? (AuthoritativeCombat ? onlineEffectiveShieldHp : onlineShieldHp)
            : CurrentMaxShield;
        private int Score => score;
        private int Seconds => Mathf.CeilToInt(Mathf.Max(0f, CurrentRoundLimit - roundTime));
        private int ActiveChain => stageTime - lastHit <= ChainWindow ? chain : 0;
        private float HitFeedback => Mathf.Clamp01(1f - (stageTime - lastHit) / 0.48f);
        private float DamageFeedback => Mathf.Clamp01(1f - (stageTime - lastDamaged) / 0.45f);
        private float ChargeRatio => charging ? Mathf.Clamp01(chargeElapsed / ChargeMaxTime) : 0f;

        private void Start()
        {
#if UNITY_STANDALONE_WIN
            if (ArenaLinkVerification.TryRun())
                return;
#endif
            probe = GetComponent<ArenaProbe>();
            if (!view || !practiceSurface || !practiceGlow || !probe.ArenaRoot || !cube || !sphere || !cylinder)
            {
                Debug.LogError("[PicoArena] Target practice scene references are incomplete.", this);
                enabled = false;
                return;
            }
            probe.CombatActiveProvider = () => flowState == FlowState.Countdown || flowState == FlowState.Playing;
            probe.PracticeTrackingAllowed = () => selectedMode != ArenaMode.LanDuel;
            probe.ManualDeploymentAllowed = () => AllowsLegacyHoldDeploy(flowState, selectedMode);
            probe.ManualCourtEditAllowed = () => AllowsManualCourtEdit(flowState);
            probe.OnDomainAligned += HandleDomainAligned;

            isDesktop = Application.isEditor || Application.platform != RuntimePlatform.Android;
#if UNITY_ANDROID && !UNITY_EDITOR
            Unity.XR.PXR.PXR_Plugin.System.UserPresenceChangedAction += OnHeadsetPresenceChanged;
#endif
            stage = new PracticeStage(probe.ArenaRoot, practiceSurface, practiceGlow, cube, sphere, cylinder, isDesktop);
            audioFx = new ArenaAudio(view.transform);
            shieldVisual = stage.CreateShieldVisual(stage.Root, local: true);
            LoadPracticePreferences();

            if (isDesktop)
            {
                Application.runInBackground = true;
                Application.targetFrameRate = 60;
                QualitySettings.antiAliasing = 4;
                view.transform.SetPositionAndRotation(new Vector3(0f, 1.85f, -1.05f), Quaternion.Euler(4.2f, 0f, 0f));
                view.backgroundColor = PracticeStage.Obsidian;
                probe.HideMarker();
                desktopAim = new Vector3(Screen.width * 0.5f, Screen.height * 0.5f);
                BeginPreviewCapture();
            }
            stage.SetActive(isDesktop);
            ResetRound();
            if (!isCapturing)
            {
                EnterTitle();
            }
            else
            {
                selectedMode = ArenaMode.TargetDrill;
                pveMode = false;
                flowState = FlowState.Playing;
            }
            wifiLock = new PicoAndroidWifiLock();
            PicoKeepAwake.Enable();
            InitLanIfRequested();
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!isCapturing && HasCommandLineFlag("-pico-selftest"))
            {
                if (HasCommandLineFlag("-pico-selftest-online"))
                    StartCoroutine(RunPicoOnlineSelfTest());
                else
                    StartCoroutine(RunPicoSelfTest());
            }
#endif
        }

        private void Update()
        {
            PicoKeepAwake.Tick();
            if (stage == null)
                return;

            if (selfTestActive)
                ApplySelfTestPose();

            stage.SetPracticeLaunchPadsVisible(selectedMode == ArenaMode.TargetDrill);
            bool ready = isDesktop || UpdateTrackingReadiness();
            if (ready != isReady)
            {
                isReady = ready;
                stage.SetActive(ready);
                if (ready)
                {
                    readyAtTime = Time.unscaledTime;
                    if (!isDesktop && !isCapturing)
                        RepositionActiveMenuForPlayer();
                }
                if (!ready)
                    ClearEffects();
                if (!isDesktop)
                {
                    Debug.Log(ready
                        ? $"[PicoArena] MR practice {(hasLocatedArena ? "resumed" : "ready")}. Score {Score}, time {Seconds}s."
                        : $"[PicoArena] MR practice paused: tracking unavailable. Score {Score}, time {Seconds}s.");
                    hasLocatedArena |= ready;
                }
            }
            if (!ready)
            {
                UpdateTeammateSafety();
                triggerHeld = true;
                resetHeld = true;
                charging = false;
                if (shieldVisual) shieldVisual.SetActive(false);
                DrainLanInbound(Time.deltaTime, pumpOnly: true);
                FlushLanOutbound(allowPose: false);
                return;
            }

            if (flowState == FlowState.DirectorMonitor)
            {
                ShowRecoveryMessage(false);
                stageTime += Time.deltaTime;
                DrainLanInbound(Time.deltaTime, pumpOnly: true);
                FlushLanOutbound(allowPose: false);
                if (!isDesktop)
                {
                    RefreshDirectorPanel();
                    AnimateSpatialButtons();
                    RepositionActiveMenuForPlayer();
                    ReadControllerInput();
                }
                return;
            }

            // Phase 1: Drain incoming UDP snapshots/events FIRST so state, remote avatars, and orbs are up-to-date
            DrainLanInbound(Time.deltaTime, pumpOnly: false);

            bool paused = MatchPaused;
            TickCrew(paused);
            ShowRecoveryMessage(paused,
                lanSync != null && lanSync.HasRoomTraffic
                    ? "比赛已暂停\n等待所有设备就绪"
                    : "连接已中断\n正在重新连接");
            if (paused)
            {
                UpdateMrCourtSafety();
                UpdateTeammateSafety();
                triggerHeld = true;
                resetHeld = true;
                charging = false;
                chargeElapsed = 0f;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                if (isDesktop)
                {
                    if (!Application.isFocused)
                        ReleaseDesktopInputState();
                    else if (Input.GetKeyDown(KeyCode.M))
                    {
                        LeaveOnlineRoomToBrowse();
                        ShowRecoveryMessage(false);
                        return;
                    }
                    else if (Input.GetKeyDown(KeyCode.Escape))
                        LockFpsCursor(false);
                }
                FlushLanOutbound(allowPose: true);
                stage.UpdateHudPose(view.transform);
                stage.SetScore(Score, Seconds, ActiveChain, HitFeedback, shieldHp, IsOverdrive, stageTime, BuildHudExtraLine(), detectShieldBreak: !AuthoritativeCombat, lessonHud: parryLesson != ParryLesson.Off);
                return;
            }

            bool wasOverdrive = IsOverdrive;
            if (flowState == FlowState.Playing && started && parryLesson == ParryLesson.Off)
                roundTime = Mathf.Min(CurrentRoundLimit, roundTime + Time.deltaTime);
            stageTime += Time.deltaTime;
            if (desktopCalloutTimer > 0f)
                desktopCalloutTimer = Mathf.Max(0f, desktopCalloutTimer - Time.deltaTime);

            UpdateFlow(Time.deltaTime);
            UpdateMrCourtSafety();
            UpdateTeammateSafety();

            if (!wasOverdrive && IsOverdrive)
            {
                audioFx.PlayBonus();
                ShowCallout("双倍积分时间 ×2！", PracticeStage.Gold, 1.8f);
            }

            if (flowState == FlowState.Playing && !AuthoritativeCombat && shieldHp <= 0 && stageTime - shieldBrokenAt >= ShieldRechargeTime)
            {
                shieldHp = EffectiveMaxShield;
                ShowCallout("能量护盾已充能完毕", PracticeStage.ShieldBlue, 1.0f);
            }

            // Phase 2: Read local desktop/XR controller input BEFORE advancing combat & sending outbound pose
            // (eliminates the previous 1-frame 11-17ms delay on shield raise, movement, and aim!)
            if (isDesktop)
            {
                if (!isCapturing)
                {
                    if (!Application.isFocused)
                    {
                        ReleaseDesktopInputState();
                    }
                    else
                    {
                        PollDesktopJuiceInputs();
                        if (desktopLanMode)
                        {
                            UpdateDesktopFpsController(Time.deltaTime);
                            if (charging && (!fpsMouseLocked || !Input.GetMouseButton(0)))
                            {
                                charging = false;
                                chargeElapsed = 0f;
                            }
                        }
                        else
                        {
                            ReadDesktopInput();
                        }
                    }
                }
            }
            else if (!selfTestSuppressLiveInput)
                ReadControllerInput();

            bool dynamicGame = !isCapturing;
            if (flowState == FlowState.Playing)
            {
                if (selectedMode == ArenaMode.PveCampaign)
                {
                    UpdatePracticeCombat(Time.deltaTime);
                }
                else if (selectedMode == ArenaMode.TargetDrill && string.IsNullOrEmpty(gridCaption))
                {
                    foreach (PracticeTarget target in stage.Targets)
                        target.Advance(stageTime, dynamicGame && started, IsOverdrive);
                    if (dynamicGame && started)
                        AdvanceEnemyAttacks();
                }
            }

            // Phase 3: Advance projectiles/VFX with fresh local input and freshly received remote avatars
            AdvancePulses(Time.deltaTime);
            AdvanceEnemyShots(Time.deltaTime);
            AdvanceImpacts(Time.deltaTime);
            UpdatePowerUp(Time.deltaTime);
            AdvancePopups3D(Time.deltaTime);

            // Phase 4: Flush outbound POSE, PING, staggered FIRE retries, TRACKING, and on-demand FPV
            FlushLanOutbound(allowPose: true);

            // Keep every interactive VR panel (menus, room board, calibration instructions)
            // framed in front of the viewer even after an anchor or manual court locks the arena.
            if (!isDesktop && !isCapturing)
                RepositionActiveMenuForPlayer();

            stage.UpdateHudPose(view.transform, DamageFeedback);
            stage.SetScore(Score, Seconds, ActiveChain, HitFeedback, shieldHp, IsOverdrive, stageTime, BuildHudExtraLine(), detectShieldBreak: !AuthoritativeCombat, lessonHud: parryLesson != ParryLesson.Off);
        }

        private void HandleDomainAligned()
        {
            if (!isDesktop && !isCapturing && isReady)
                RepositionActiveMenuForPlayer();
        }

        private void ShowCallout(string message, Color color, float duration = 1.25f)
        {
            stage?.ShowCallout(message, color, stageTime, duration);
            if (isDesktop && !isCapturing)
            {
                desktopCalloutText = message;
                desktopCalloutColor = color;
                desktopCalloutTimer = duration;
            }
        }

        private void ReleaseDesktopInputState()
        {
            if (fpsMouseLocked)
                LockFpsCursor(false);
            else
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            charging = false;
            chargeElapsed = 0f;
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
        }

        private void StepDesktopFpsMovement(float deltaTime, bool allowFreeLook, float clampX, float clampMinZ, float clampMaxZ)
        {
            if (allowFreeLook)
            {
                fpsYaw += Input.GetAxis("Mouse X") * 2.4f;
                fpsPitch = Mathf.Clamp(fpsPitch - Input.GetAxis("Mouse Y") * 2.2f, -55f, 55f);
            }

            bool crouching = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            float targetEye = crouching ? FpsCrouchHeight : FpsStandHeight;
            fpsEyeHeight = Mathf.Lerp(fpsEyeHeight, targetEye, 1f - Mathf.Exp(-14f * deltaTime));

            Vector3 fwd = Quaternion.Euler(0f, fpsYaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, fpsYaw, 0f) * Vector3.right;
            float moveX = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            float moveZ = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            Vector3 move = fwd * moveZ + right * moveX;
            if (move.sqrMagnitude > 1f)
                move.Normalize();
            float speed = crouching ? FpsCrouchSpeed : FpsMoveSpeed;
            fpsPos += move * (speed * deltaTime);

            if (fpsPos.y <= 0.001f && Input.GetKeyDown(KeyCode.Space))
                fpsVelY = FpsJumpSpeed;
            fpsVelY += FpsGravity * deltaTime;
            fpsPos.y += fpsVelY * deltaTime;
            if (fpsPos.y < 0f)
            {
                fpsPos.y = 0f;
                fpsVelY = 0f;
            }

            fpsPos.x = Mathf.Clamp(fpsPos.x, -clampX, clampX);
            fpsPos.z = Mathf.Clamp(fpsPos.z, clampMinZ, clampMaxZ);

            Vector3 localHead = fpsPos + Vector3.up * fpsEyeHeight;
            view.transform.position = stage.Root.TransformPoint(localHead);
            view.transform.rotation = stage.Root.rotation * Quaternion.Euler(fpsPitch, fpsYaw, 0f);
        }

        private bool IsTrackingReady()
        {
            if (selfTestForceReady)
                return true;
            InputDevice headset = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            bool focused = !systemPaused && Application.isFocused;
            if (!focused || !IsTracked(headset) || ReadHeadsetWorn(headset) == false)
                return false;

            // Menus follow the viewer and can open before the arena has a shared origin.
            if (flowState == FlowState.Title || flowState == FlowState.ModeSelect
                || flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait
                || flowState == FlowState.DirectorMonitor)
                return true;

            bool hasRoomAnchor = selectedMode == ArenaMode.LanDuel
                && lanSync != null
                && lanSync.CurrentRoom != null
                && !string.IsNullOrEmpty(lanSync.CurrentRoom.anchorId);

            if (hasRoomAnchor)
            {
                if (flowState == FlowState.Countdown || flowState == FlowState.Playing)
                    return probe.SharedAnchorLocated;
                return true;
            }

            return probe.AnchorLocated || (selectedMode != ArenaMode.LanDuel && probe.PracticeTrackingLocated);
        }

        private bool UpdateTrackingReadiness()
        {
            if (IsTrackingReady())
            {
                if (trackingReadySince < 0f)
                    trackingReadySince = Time.unscaledTime;
            }
            else
            {
                trackingReadySince = -1f;
            }

            // The normal post-wake settling interval is not an anchor search.
            if (trackingReadySince >= 0f)
            {
                ShowRecoveryMessage(false);
                return Time.unscaledTime - trackingReadySince >= TrackingSettleTime;
            }
            var headset = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!hasLocatedArena || systemPaused || !Application.isFocused || !IsTracked(headset)
                || ReadHeadsetWorn(headset) == false || probe.HasSessionCourt)
            {
                ShowRecoveryMessage(false);
                return false;
            }
            string roomAnchorStr = (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.CurrentRoom != null)
                ? (lanSync.CurrentRoom.anchorId ?? "")
                : "";
            bool hasRoomAnchor = !string.IsNullOrEmpty(roomAnchorStr);
            bool isMarkerAnchor = ArenaMarkerAligner.TryParseMarkerAnchorId(roomAnchorStr, out int markerId);
            bool isLbeOrigin = ArenaMarkerAligner.IsLbeOriginAnchorId(roomAnchorStr) || probe.IsLbeOriginMode;
            string message = selectedMode == ArenaMode.LanDuel && lanSync?.JoiningRoom == true && !hasRoomAnchor
                ? "正在重新连接房间"
                : isLbeOrigin
                ? "正在恢复大空间定位\n请确认 PICO 已启用同一份场馆地图"
                : ArenaProbe.IsManualAnchor(roomAnchorStr) ? probe.SharedAnchorStatus
                : isMarkerAnchor
                ? $"请看向场地离线标定码 #{markerId}\n完成同场对齐"
                : (hasRoomAnchor
                    ? "正在恢复共享空间锚点\n请面向游戏区域"
                    : "正在重新定位空间锚点\n请面向游戏区域");
            ShowRecoveryMessage(true, message);
            return false;
        }

        private void ShowRecoveryMessage(bool show, string message = null)
        {
            if (show && !recoveryMessage)
            {
                recoveryMessage = new GameObject("Tracking status", typeof(TextMesh)).GetComponent<TextMesh>();
                recoveryMessage.transform.SetParent(view.transform, false);
                recoveryMessage.transform.localPosition = new Vector3(0f, -0.22f, 1.25f);
                PracticeStage.ApplyUiFont(recoveryMessage);
                recoveryMessage.text = "正在重新定位空间锚点\n请面向游戏区域";
                recoveryMessage.fontSize = 52;
                recoveryMessage.characterSize = 0.012f;
                recoveryMessage.anchor = TextAnchor.MiddleCenter;
                recoveryMessage.alignment = TextAlignment.Center;
                recoveryMessage.color = PracticeStage.Cyan;
            }
            if (show && !string.IsNullOrEmpty(message) && recoveryMessage)
                recoveryMessage.text = message;
            if (recoveryMessage && recoveryMessage.gameObject.activeSelf != show)
                recoveryMessage.gameObject.SetActive(show);
        }

        private void ReadDesktopInput()
        {
            if (isCapturing || !Application.isFocused)
                return;

            if (Input.GetKeyDown(KeyCode.R) && flowState == FlowState.Playing && selectedMode != ArenaMode.LanDuel)
                ResetRound();
            if (Input.GetKeyDown(KeyCode.L) && (flowState == FlowState.Title || flowState == FlowState.ModeSelect))
            {
                EnterParryLesson();
                return;
            }
            if (Input.GetKeyDown(KeyCode.P) && flowState != FlowState.PracticeSetup)
            {
                EnterPracticePlacement();
                return;
            }
            if (Input.GetKeyDown(KeyCode.M))
            {
                ToggleDesktopLanMode();
                return;
            }
            if (Input.GetKeyDown(KeyCode.V) && flowState != FlowState.Playing && flowState != FlowState.Countdown)
            {
                EnterDirectorMonitor();
                return;
            }

            if (flowState == FlowState.PracticeSetup)
            {
                if (fpsMouseLocked)
                    LockFpsCursor(false);
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    EnterModeSelect();
                    return;
                }

                StepDesktopFpsMovement(Time.deltaTime, Input.GetMouseButton(1), 3.2f, -3.0f, 5.2f);
                PositionPracticeSetupPanel();
                desktopAim = Input.mousePosition;
                bool setupAiming = view.pixelRect.Contains(desktopAim);
                Cursor.visible = !setupAiming;

                charging = false;
                chargeElapsed = 0f;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

                Ray aimRay = view.ScreenPointToRay(desktopAim);
                if (setupAiming)
                    UpdateMenuHover(aimRay);
                else
                    ClearMenuHover();

                bool clicked = setupAiming && Input.GetMouseButtonDown(0);
                if (clicked && TriggerHoveredMenuButton())
                    return;

                if (Input.GetKeyDown(KeyCode.Minus) || Input.GetKeyDown(KeyCode.LeftBracket))
                    AdjustPracticeDummyHp(-1);
                if (Input.GetKeyDown(KeyCode.Equals) || Input.GetKeyDown(KeyCode.RightBracket))
                    AdjustPracticeDummyHp(1);
                if (Input.GetKeyDown(KeyCode.F1))
                    SetPracticeDifficulty(PracticeDifficulty.Easy);
                if (Input.GetKeyDown(KeyCode.F2))
                    SetPracticeDifficulty(PracticeDifficulty.Normal);
                if (Input.GetKeyDown(KeyCode.F3))
                    SetPracticeDifficulty(PracticeDifficulty.Hard);
                if (Input.GetKeyDown(KeyCode.G))
                    CyclePracticeExtraDistance();

                bool canStart = Time.unscaledTime - practiceSetupEnteredAt >= 0.45f;
                UpdatePracticePlacement(Time.deltaTime, aimRay,
                    setupAiming && (clicked || Input.GetKeyDown(KeyCode.X)),
                    canStart && Input.GetKeyDown(KeyCode.B), Input.GetKeyDown(KeyCode.C));
                return;
            }

            if (flowState == FlowState.Countdown || flowState == FlowState.Playing)
            {
                ClearMenuHover();
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    if (fpsMouseLocked)
                        ReleaseDesktopInputState();
                    else
                        EnterModeSelect();
                    return;
                }
                else if (!fpsMouseLocked && Input.GetMouseButtonDown(0) && view.pixelRect.Contains(Input.mousePosition))
                {
                    LockFpsCursor(true);
                    return;
                }

                StepDesktopFpsMovement(Time.deltaTime, fpsMouseLocked, 3.2f, -3.0f, 5.2f);
                desktopAim = fpsMouseLocked
                    ? new Vector3(Screen.width * 0.5f, Screen.height * 0.5f, 0f)
                    : Input.mousePosition;
                if (!fpsMouseLocked)
                    Cursor.visible = true;

                ReadShieldRequest(flowState == FlowState.Playing && Input.GetMouseButton(1));
                UpdateShieldPose(shieldRequested && shieldHp > 0,
                    view.transform.position + view.transform.forward * 0.85f, view.transform.rotation);

                if (flowState == FlowState.Playing && fpsMouseLocked)
                {
                    if (Input.GetMouseButtonDown(0))
                    {
                        charging = true;
                        chargeElapsed = 0f;
                    }
                    else if (Input.GetMouseButton(0) && charging)
                    {
                        if (!shieldActive) chargeElapsed += Time.deltaTime * OnlineChargeMultiplier;
                    }
                    else if (Input.GetMouseButtonUp(0) && charging)
                    {
                        bool charged = !shieldActive && chargeElapsed >= ChargeMinTime;
                        charging = false;
                        chargeElapsed = 0f;
                        Fire(new Ray(view.transform.position + view.transform.right * 0.14f - view.transform.up * 0.08f, view.transform.forward), charged);
                    }
                }
                else if (charging && (!fpsMouseLocked || flowState != FlowState.Playing || !Input.GetMouseButton(0)))
                {
                    charging = false;
                    chargeElapsed = 0f;
                }


                return;
            }

            if (fpsMouseLocked)
                LockFpsCursor(false);

            desktopAim = Input.mousePosition;
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (flowState == FlowState.OnlineRoomWait || (flowState == FlowState.Summary && selectedMode == ArenaMode.LanDuel))
                    LeaveOnlineRoomToBrowse();
                else if (flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.Summary)
                    EnterModeSelect();
                else if (flowState == FlowState.ModeSelect)
                    EnterTitle();
                return;
            }
            if (flowState == FlowState.OnlineRoomBrowse)
                ReadRoomKeyboard();
            bool aiming = view.pixelRect.Contains(desktopAim);
            Cursor.visible = !aiming;

            if (IsShootableMenuState && aiming)
                UpdateMenuHover(view.ScreenPointToRay(desktopAim));
            else
                ClearMenuHover();

            // Don't turn a missed digit or a click in the margins into a delayed
            // projectile that could activate a different room after a refresh.
            if (flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait)
            {
                charging = false;
                chargeElapsed = 0f;
                if (aiming && Input.GetMouseButtonDown(0))
                    TriggerHoveredMenuButton();
                return;
            }

            // Left mouse: tap = shoot / instant click hovered UI panel
            if (aiming && IsShootableMenuState)
            {
                if (Input.GetMouseButtonDown(0))
                {
                    charging = true;
                    chargeElapsed = 0f;
                }
                else if (Input.GetMouseButton(0) && charging)
                {
                    if (!shieldActive) chargeElapsed += Time.deltaTime * OnlineChargeMultiplier;
                }
                else if (Input.GetMouseButtonUp(0) && charging)
                {
                    charging = false;
                    chargeElapsed = 0f;
                    if (!TriggerHoveredMenuButton())
                        Fire(view.ScreenPointToRay(desktopAim), false);
                }
            }
            else if (charging && !Input.GetMouseButton(0))
            {
                charging = false;
                chargeElapsed = 0f;
            }
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
        }

        private void ReadControllerInput()
        {
            InputDevice right = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            InputDevice left = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            Transform trackingSpace = view.transform.parent;

            // Left hand: Energy Shield (trigger or grip)
            Vector3 leftPos = Vector3.zero;
            Quaternion leftRot = Quaternion.identity;
            bool leftTracked = IsTracked(left)
                && left.TryGetFeatureValue(CommonUsages.devicePosition, out leftPos)
                && left.TryGetFeatureValue(CommonUsages.deviceRotation, out leftRot);
            bool leftPress = leftTracked && (
                (left.TryGetFeatureValue(CommonUsages.triggerButton, out bool lt) && lt) ||
                (left.TryGetFeatureValue(CommonUsages.gripButton, out bool lg) && lg));
            Vector3 leftWorldPos = leftTracked ? trackingSpace.TransformPoint(leftPos) : Vector3.zero;
            Quaternion leftWorldRot = leftTracked ? trackingSpace.rotation * leftRot : Quaternion.identity;
            ReadShieldRequest(leftPress && flowState == FlowState.Playing);
            if (leftTracked)
                UpdateShieldPose(shieldRequested && shieldHp > 0, leftWorldPos, leftWorldRot, keepTrackedPose: true);
            else
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

            // Right hand: Shoot / Charge / Setup / Reset
            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            bool rightTracked = IsTracked(right)
                && right.TryGetFeatureValue(CommonUsages.devicePosition, out position)
                && right.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation);
            Vector3 worldOrigin = rightTracked ? trackingSpace.TransformPoint(position) : view.transform.position;
            Vector3 worldDir = rightTracked ? trackingSpace.TransformDirection(rotation * Vector3.forward) : view.transform.forward;
            rightHandTracked = rightTracked;
            rightHandWorldPosition = worldOrigin;
            rightHandWorldRotation = rightTracked ? trackingSpace.rotation * rotation : view.transform.rotation;

            if (flowState == FlowState.DirectorMonitor)
            {
                if (rightTracked)
                    UpdateMenuHover(new Ray(worldOrigin, worldDir));
                else
                    ClearMenuHover();
                UpdateAimBeam(rightTracked, worldOrigin, worldDir);

                bool confirm = rightTracked && right.TryGetFeatureValue(CommonUsages.triggerButton, out bool directorTrigger) && directorTrigger;
                bool back = rightTracked && right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool directorBack) && directorBack;
                bool confirmDown = confirm && !triggerHeld;
                bool backDown = back && !resetHeld;
                triggerHeld = !rightTracked || confirm;
                resetHeld = !rightTracked || back;
                if (backDown)
                    EnterModeSelect();
                else if (confirmDown)
                    TriggerHoveredMenuButton();
                return;
            }

            // Unbounded Practice free-placement mode:
            // Left X = place dummy (NEVER starts combat), Left Y = clear dummies,
            // Right B = explicit start combat (after 0.45s entry grace),
            // Right Trigger = click hovered Right-Side UI Panel button (AI HP / Difficulty / Start / Back)
            if (flowState == FlowState.PracticeSetup)
            {
                PollJuiceInputs(left, right, worldOrigin, worldDir, rightTracked, leftWorldPos, leftWorldRot, leftTracked);
                Ray aimRay = new Ray(worldOrigin, worldDir);
                if (rightTracked)
                    UpdateMenuHover(aimRay);
                else
                    ClearMenuHover();

                bool trig = rightTracked && right.TryGetFeatureValue(CommonUsages.triggerButton, out bool rt) && rt;
                bool trigDown = trig && !triggerHeld;
                triggerHeld = trig;

                if (trigDown && TriggerHoveredMenuButton())
                    return;

                bool leftX = left.isValid && left.TryGetFeatureValue(CommonUsages.primaryButton, out bool lx) && lx;
                bool leftY = left.isValid && left.TryGetFeatureValue(CommonUsages.secondaryButton, out bool ly) && ly;
                bool rightB = right.isValid && right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool rb) && rb;

                bool graceElapsed = Time.unscaledTime - practiceSetupEnteredAt >= 0.45f;
                bool placeDown = leftX && !practicePlaceHeld;
                bool clearDown = leftY && !practiceClearHeld;
                bool startDown = graceElapsed && rightB && !practiceStartHeld;

                practicePlaceHeld = leftX;
                practiceClearHeld = leftY;
                practiceStartHeld = rightB;

                if (placeDown || clearDown || startDown)
                    Debug.Log($"[PicoArena] PracticeSetup 按键: leftX={placeDown}, leftY={clearDown}, rightB={startDown}, placed={PlacedDummyCount}");

                if (startDown)
                {
                    resetHeld = true;
                    exitHoldElapsed = 0f;
                }
                charging = false;
                chargeElapsed = 0f;
                UpdatePracticePlacement(Time.deltaTime, aimRay, placeDown, startDown, clearDown);
                return;
            }
            practicePlaceHeld = false;
            practiceClearHeld = false;
            practiceStartHeld = false;

            if (!rightTracked)
            {
                PollJuiceInputs(left, right, Vector3.zero, Vector3.forward, false, leftWorldPos, leftWorldRot, leftTracked);
                ClearMenuHover();
                triggerHeld = true;
                resetHeld = true;
                exitHoldElapsed = 0f;
                charging = false;
                return;
            }

            if (right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool reset))
            {
                if (flowState == FlowState.Summary)
                {
                    if (reset && !resetHeld)
                        EnterModeSelect();
                    exitHoldElapsed = 0f;
                }
                else if (flowState == FlowState.Playing && selectedMode != ArenaMode.LanDuel)
                {
                    if (reset && !resetHeld)
                    {
                        exitHoldElapsed += Time.deltaTime;
                        if (exitHoldElapsed >= 0.65f)
                        {
                            exitHoldElapsed = 0f;
                            resetHeld = true;
                            EnterModeSelect();
                            return;
                        }
                        if (exitHoldElapsed > 0.12f)
                            ShowCallout("长按右手 B 键退出对局...", PracticeStage.Amber, 0.25f);
                    }
                    else if (!reset)
                    {
                        exitHoldElapsed = 0f;
                        resetHeld = false;
                    }
                }
                else
                {
                    exitHoldElapsed = 0f;
                    resetHeld = reset;
                }
                if (flowState == FlowState.Summary)
                    resetHeld = reset;
            }
            else
            {
                exitHoldElapsed = 0f;
            }

            PollJuiceInputs(left, right, worldOrigin, worldDir, true, leftWorldPos, leftWorldRot, leftTracked);

            if (IsShootableMenuState)
                UpdateMenuHover(new Ray(worldOrigin, worldDir));
            else
                ClearMenuHover();

            bool pressed = right.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger) && trigger;

            if (pressed && !triggerHeld && (flowState == FlowState.Playing || IsShootableMenuState))
            {
                charging = true;
                chargeElapsed = 0f;
            }
            else if (pressed && charging && flowState == FlowState.Playing)
            {
                if (!shieldActive) chargeElapsed += Time.deltaTime * OnlineChargeMultiplier;
                if (chargeElapsed >= ChargeMinTime)
                    SendHaptic(XRNode.RightHand, 0.18f + ChargeRatio * 0.25f, 0.04f);
            }
            else if (!pressed && triggerHeld && charging)
            {
                bool charged = flowState == FlowState.Playing && !shieldActive && chargeElapsed >= ChargeMinTime;
                charging = false;
                chargeElapsed = 0f;
                if (IsShootableMenuState && TriggerHoveredMenuButton())
                {
                    // Instant click handled
                }
                else
                {
                    Vector3 muzzle = flowState == FlowState.Playing
                        ? worldOrigin + rightHandWorldRotation * PracticeStage.EmitterCoreOffset(0f)
                        : worldOrigin;
                    Fire(new Ray(muzzle, worldDir), charged);
                }
            }
            triggerHeld = pressed;
        }

        private void ReadShieldRequest(bool requested)
        {
            // A shield that recovers under a held button may block, but only a new press can parry.
            if (requested && !shieldRequested)
                shieldRaisedAt = shieldHp > 0 && !IsOnlineDead ? stageTime : float.NegativeInfinity;
            shieldRequested = requested;
        }

        private void UpdateShieldPose(bool active, Vector3 worldPos, Quaternion worldRot, bool keepTrackedPose = false)
        {
            if (IsOnlineDead)
                active = false;
            shieldActive = active;
            if (!shieldVisual)
                return;
            if (shieldVisual.activeSelf != active)
                shieldVisual.SetActive(active);
            if (active || keepTrackedPose)
                shieldVisual.transform.SetPositionAndRotation(worldPos, worldRot);
            if (active)
            {
                if (shieldVisual.TryGetComponent(out HadoShieldFx shieldFx))
                    shieldFx.Red = LocalPrismRed;
                stage.UpdateShieldColor(shieldVisual, shieldHp, EffectiveMaxShield, stageTime);
            }
        }

        private void PlayLocalBlock(Vector3 contactWorld)
        {
            audioFx?.PlayShieldBlock(contactWorld);
            SendHaptic(XRNode.LeftHand, 0.50f, 0.045f);
        }

        private void PlayLocalBodyHit()
        {
            lastDamaged = stageTime;
            audioFx?.PlayDamaged();
            SendHaptic(XRNode.LeftHand, 0.85f, 0.22f);
            SendHaptic(XRNode.RightHand, 0.85f, 0.22f);
        }

        private static bool IsTracked(InputDevice device) =>
            device.isValid && device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;

        private static void SendHaptic(XRNode node, float amplitude, float duration)
        {
            InputDevice device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid && device.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0, amplitude, duration);
        }

        private void Fire(Ray worldRay, bool charged = false, bool countershot = false)
        {
            if (parryLesson != ParryLesson.Off && flowState == FlowState.Playing && !countershot) return;
            if (shieldActive && !countershot)
                charged = false;
            float interval = CurrentShotInterval * (shieldActive ? ShieldedShotMultiplier : 1f);
            if (!isReady || MatchPaused || flowState == FlowState.Countdown || IsOnlineDead ||
                (flowState == FlowState.Playing && safetyFireLocked) || (!charged && stageTime - lastShot < interval))
                return;

            if (flowState == FlowState.Playing)
            {
                started = true;
                shots++;
            }
            lastShot = stageTime;
            Ray ray = ArenaSpace.ToArenaRay(stage.Root.worldToLocalMatrix, worldRay);
            float radius = CurrentShotRadius(charged);
            if (AuthoritativeCombat && flowState == FlowState.Playing)
            {
                FirePredictedOnline(ray, charged, radius);
                audioFx?.PlayShot(charged);
                SendHaptic(XRNode.RightHand, charged ? 0.85f : 0.35f, charged ? 0.14f : 0.05f);
                return;
            }
            GameObject ball = stage.CreatePlayerOrb(ray.origin, ray.direction, radius * 2f, charged, LocalPrismRed);
            float lifetime = ShotLifetime;
            if (pveMode && pveOpponents.Count > 0)
            {
                float speed = charged ? CurrentShotSpeed * ChargedSpeedMultiplier : CurrentShotSpeed;
                for (int i = 0; i < pveOpponents.Count; i++)
                {
                    if (pveOpponents[i].Body)
                    {
                        float dist = Vector3.Distance(ray.origin, pveOpponents[i].Body.localPosition);
                        lifetime = Mathf.Max(lifetime, (dist + 3f) / Mathf.Max(1f, speed));
                    }
                }
            }
            pulses.Add(new Pulse(ball.transform, ray.direction, charged, radius, lifetime));
            if (lanSync != null && lanSync.InRoom && flowState == FlowState.Playing)
                lanSync.SendFire(ray.origin, ray.direction, charged);

            if (countershot)
                return;
            audioFx?.PlayShot(charged);
            SendHaptic(XRNode.RightHand, charged ? 0.85f : 0.35f, charged ? 0.14f : 0.05f);
        }

        private void AdvanceEnemyAttacks()
        {
            if (telegraphTarget != null)
            {
                if (!telegraphTarget.IsVisible)
                {
                    telegraphTarget.SetWarning(false);
                    telegraphTarget = null;
                    nextEnemyAttackAt = stageTime + (IsOverdrive ? 1.5f : 2.5f);
                    return;
                }
                if (stageTime >= telegraphEndAt)
                {
                    SpawnEnemyOrb(telegraphTarget.Body.localPosition);
                    telegraphTarget.SetWarning(false);
                    telegraphTarget = null;
                    nextEnemyAttackAt = stageTime + (IsOverdrive ? 1.85f : 3.2f);
                }
                return;
            }

            if (stageTime < nextEnemyAttackAt)
                return;

            PracticeTarget candidate = null;
            int seen = 0;
            foreach (PracticeTarget target in stage.Targets)
            {
                if (!target.IsVisible)
                    continue;
                seen++;
                if (Random.Range(0, seen) == 0)
                    candidate = target;
            }
            if (candidate != null)
            {
                telegraphTarget = candidate;
                telegraphTarget.SetWarning(true);
                telegraphEndAt = stageTime + EnemyTelegraphTime;
                audioFx?.PlayEnemyFire();
            }
        }

        private void SpawnEnemyOrb(Vector3 localOrigin)
        {
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position - Vector3.up * 0.08f);
            Vector3 dir = (playerLocal - localOrigin).normalized;
            GameObject orb = stage.CreateIncomingOrb(localOrigin, dir, EnemyOrbRadius * 2f, false);
            enemyShots.Add(new EnemyShot(orb.transform, dir));
        }

        private void AdvancePulses(float deltaTime)
        {
            int clearGen = effectsClearGeneration;
            for (int index = pulses.Count - 1; index >= 0; index--)
            {
                if (clearGen != effectsClearGeneration || index >= pulses.Count)
                    break;

                Pulse pulse = pulses[index];
                if (!pulse.Body)
                {
                    pulses.RemoveAt(index);
                    continue;
                }
                float step = Mathf.Min(deltaTime, pulse.Lifetime - pulse.Age);
                float speed = (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom)
                    ? Mathf.Clamp(onlineOrbSpeed, 8f, 24f) * (pulse.Charged ? 1.15f : 0.75f)
                    : (pulse.Charged ? CurrentShotSpeed * ChargedSpeedMultiplier : CurrentShotSpeed);
                float travel = speed * step;
                Vector3 from = pulse.Body.localPosition;
                var ray = new Ray(from, pulse.Direction);

                // Check 3D Spatial Menu buttons in Lobby / Summary (Shoot-to-Select!)
                if (TryHitSpatialButton(ray, travel, pulse.Radius))
                {
                    if (clearGen != effectsClearGeneration || index >= pulses.Count)
                        break;
                    if (pulse.Body)
                        Destroy(pulse.Body.gameObject);
                    pulses.RemoveAt(index);
                    continue;
                }

                // Check mid-court Power-Up crystal
                if (TryHitPowerUp(ray, travel, pulse.Radius, out float puDist))
                {
                    if (clearGen != effectsClearGeneration || index >= pulses.Count)
                        break;
                    if (!pulse.Charged)
                    {
                        if (pulse.Body)
                            Destroy(pulse.Body.gameObject);
                        pulses.RemoveAt(index);
                        continue;
                    }
                }

                // Check intercepting enemy red orbs in mid-air (offline modes only; online PvP is server-authoritative)
                bool intercepted = false;
                float interceptDist = travel;
                if (selectedMode != ArenaMode.LanDuel)
                {
                    for (int e = enemyShots.Count - 1; e >= 0; e--)
                    {
                        EnemyShot es = enemyShots[e];
                        if (!es.Body || es.IsFriendly)
                            continue;
                        if (ArenaSpace.Intersect(ray, es.Body.localPosition, EnemyOrbRadius + pulse.Radius + 0.08f, travel, out float d))
                        {
                            Vector3 pt = ray.GetPoint(d);
                            Destroy(es.Body.gameObject);
                            enemyShots.RemoveAt(e);
                            AwardBonus(125, "空中拦截 +125", PracticeStage.Cyan, pt);
                            ShowImpact(pt, PracticeStage.Cyan, 1.3f);
                            audioFx?.PlayHit(ActiveChain + 2);
                            SendHaptic(XRNode.RightHand, 0.6f, 0.08f);
                            intercepted = true;
                            interceptDist = d;
                            break;
                        }
                    }
                }

                PracticeTarget hit = null;
                float nearest = intercepted && !pulse.Charged ? interceptDist : travel;
                bool hitRemote = false;
                bool hitDrone = false;
                if (!intercepted || pulse.Charged)
                {
                    hitRemote = TryHitRemotePlayer(ray, travel, pulse, out float remoteDist);
                    if (clearGen != effectsClearGeneration || index >= pulses.Count)
                        break;

                    if (hitRemote)
                    {
                        nearest = remoteDist;
                    }
                    else
                    {
                        hitDrone = TryHitPveDrone(ray, travel, pulse, out float droneDist);
                        if (clearGen != effectsClearGeneration || index >= pulses.Count)
                            break;
                        if (hitDrone)
                            nearest = droneDist;
                        else
                        {
                            foreach (PracticeTarget target in stage.Targets)
                            {
                                if (target.IsVisible && !pulse.HasHit(target) && ArenaSpace.Intersect(ray, target.Body.localPosition,
                                        target.Radius + pulse.Radius, nearest, out float distance))
                                {
                                    nearest = distance;
                                    hit = target;
                                }
                            }

                            if (hit != null)
                            {
                                pulse.MarkHit(hit);
                                Vector3 impactPos = ray.GetPoint(nearest);
                                RegisterTargetHit(hit, impactPos, pulse.Charged);
                                if (clearGen != effectsClearGeneration || index >= pulses.Count)
                                    break;
                            }
                        }
                    }
                }

                pulse.Age += step;
                if (pulse.Body)
                    pulse.Body.localPosition = from + pulse.Direction * nearest;
                bool done = pulse.Age >= pulse.Lifetime || (!pulse.Charged && (hit != null || hitDrone || hitRemote || intercepted));
                if (done)
                {
                    if (pulse.Body)
                        Destroy(pulse.Body.gameObject);
                    if (index < pulses.Count)
                        pulses.RemoveAt(index);
                }
            }
        }

        private void RegisterTargetHit(PracticeTarget hit, Vector3 impactPos, bool charged)
        {
            TargetKind kind = hit.Kind;
            TargetKind nextKind = PickNextKind();
            hit.Hit(stageTime, nextKind);
            hits++;
            chain = ActiveChain + 1;
            if (chain > maxChain) maxChain = chain;
            lastHit = stageTime;
            lastImpact = impactPos;

            int mult = IsOverdrive ? 2 : 1;
            int basePts = kind == TargetKind.Gold ? 300 : (charged ? 200 : 100);
            int gained = basePts * mult;
            score += gained;

            Color fxColor = kind == TargetKind.Gold ? PracticeStage.Gold
                : kind == TargetKind.Blast ? PracticeStage.Crimson
                : PracticeStage.Amber;
            lastPopupText = $"+{gained}";
            lastPopupColor = fxColor;
            AddUlt(charged ? 18f : 12f);
            SpawnPopup3D($"+{gained}", fxColor, impactPos);
            ShowImpact(impactPos, fxColor, charged || kind != TargetKind.Standard ? 1.55f : 1f);

            if (kind == TargetKind.Gold)
            {
                shieldHp = EffectiveMaxShield;
                audioFx?.PlayBonus();
                ShowCallout($"金色目标 +{gained} · 护盾已回满！", PracticeStage.Gold);
                SendHaptic(XRNode.RightHand, 0.75f, 0.12f);
            }
            else if (kind == TargetKind.Blast)
            {
                audioFx?.PlayBlast();
                ShowCallout("连锁爆破！", PracticeStage.Crimson);
                SendHaptic(XRNode.RightHand, 0.9f, 0.15f);
                TriggerChainBlast(impactPos);
            }
            else
            {
                audioFx?.PlayHit(chain);
                SendHaptic(XRNode.RightHand, charged ? 0.65f : 0.4f, 0.07f);
            }

            if (!isDesktop)
                Debug.Log($"[PicoArena] Target hit ({kind}). Score {Score}, hits {hits}, shots {shots}.");
        }

        private void TriggerChainBlast(Vector3 center)
        {
            const float blastRadius = 2.25f;
            foreach (PracticeTarget other in stage.Targets)
            {
                if (other.IsVisible && Vector3.Distance(other.Body.localPosition, center) <= blastRadius)
                {
                    Vector3 pos = other.Body.localPosition;
                    other.Hit(stageTime, TargetKind.Standard);
                    hits++;
                    chain = ActiveChain + 1;
                    score += IsOverdrive ? 200 : 100;
                    ShowImpact(pos, PracticeStage.Crimson, 1.3f);
                }
            }
            for (int e = enemyShots.Count - 1; e >= 0; e--)
            {
                EnemyShot es = enemyShots[e];
                if (!es.Body || es.IsFriendly)
                    continue;
                if (Vector3.Distance(es.Body.localPosition, center) <= blastRadius)
                {
                    ShowImpact(es.Body.localPosition, PracticeStage.Cyan, 1.2f);
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(e);
                }
            }
        }

        internal TargetKind PickNextKind()
        {
            if (isCapturing)
                return TargetKind.Standard;
            spawnCounter++;
            if (spawnCounter % 7 == 0)
                return TargetKind.Gold;
            if (spawnCounter % 4 == 0)
                return TargetKind.Blast;
            return TargetKind.Standard;
        }

        // Same inclusive shield-up window as PARRY_WINDOW_SEC on the authoritative LAN server.
        internal static bool IsTimedParry(float shieldAge) => shieldAge >= 0f && shieldAge <= 0.38f;

        // Multiplayer rooms calibrate with the four-corner survey (short press A). The old
        // hold-A local-anchor prompt must stay out of every online flow state.
        internal static bool AllowsLegacyHoldDeploy(FlowState state, ArenaMode mode) =>
            mode != ArenaMode.LanDuel && state == FlowState.PracticeSetup;

        internal static bool AllowsManualCourtEdit(FlowState state) =>
            state == FlowState.PracticeSetup || state == FlowState.OnlineRoomWait;

        private void AdvanceEnemyShots(float deltaTime)
        {
            int clearGen = effectsClearGeneration;
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            bool canBlock = shieldActive && shieldHp > 0 && shieldVisual;
            Vector3 shieldLocal = canBlock ? shieldVisual.transform.localPosition : Vector3.zero;
            Vector3 shieldNormal = canBlock ? shieldVisual.transform.localRotation * Vector3.forward : Vector3.forward;

            for (int index = enemyShots.Count - 1; index >= 0; index--)
            {
                if (clearGen != effectsClearGeneration || index >= enemyShots.Count)
                    break;

                EnemyShot es = enemyShots[index];
                if (!es.Body)
                {
                    enemyShots.RemoveAt(index);
                    continue;
                }
                Vector3 prevPos = es.Body.localPosition;
                float stepTime = AuthoritativeCombat ? Mathf.Min(deltaTime, Mathf.Max(0f, es.Lifetime - es.Age)) : deltaTime;
                es.Age += stepTime;
                es.Body.localPosition += es.Direction * (es.Speed * stepTime);
                Vector3 pos = es.Body.localPosition;
                float stepDist = Vector3.Distance(prevPos, pos);
                Ray stepRay = stepDist > 1e-5f ? new Ray(prevPos, (pos - prevPos) / stepDist) : new Ray(pos, es.Direction);

                // In LanDuel, server _tick_orbs is authoritative for PvP hits & shield blocks (resolved via MSG_HIT)
                if (es.IsFriendly || selectedMode == ArenaMode.LanDuel)
                {
                    if (es.Age >= es.Lifetime || (AuthoritativeCombat && !ArenaSpace.InOnlineOrbBounds(pos, OnlineCourtSize)))
                    {
                        Destroy(es.Body.gameObject);
                        enemyShots.RemoveAt(index);
                    }
                    continue;
                }

                // Compute symmetric dual-sphere torso + head hitbox with swept check
                Vector3 chestCenter = new Vector3(playerLocal.x, Mathf.Max(0.55f, playerLocal.y - 0.36f), playerLocal.z);
                float distToHead = Vector3.Distance(pos, playerLocal);
                float distToChest = Vector3.Distance(pos, chestCenter);
                float headDist = stepDist;
                float chestDist = stepDist;
                bool hitHeadSwept = stepDist > 0.001f && ArenaSpace.Intersect(stepRay, playerLocal, 0.32f, stepDist, out headDist);
                bool hitChestSwept = stepDist > 0.001f && ArenaSpace.Intersect(stepRay, chestCenter, 0.48f, stepDist, out chestDist);
                bool hitBody = distToHead <= 0.32f || distToChest <= 0.48f || hitHeadSwept || hitChestSwept;
                float bodyLimit = stepDist;
                if (hitHeadSwept) bodyLimit = Mathf.Min(bodyLimit, headDist);
                if (hitChestSwept) bodyLimit = Mathf.Min(bodyLimit, chestDist);

                // 1) Shield block / Perfect Parry Reflect check via ArenaSpace.IntersectShield
                if (canBlock && shieldActive && ArenaSpace.IntersectShield(stepRay, shieldLocal, shieldNormal,
                        hitBody ? bodyLimit : stepDist, out float shieldDist))
                {
                    Vector3 blockPos = stepRay.GetPoint(shieldDist);
                    bool parry = IsTimedParry(stageTime - shieldRaisedAt);
                    Vector3 contactWorld = stage.Root.TransformPoint(blockPos);
                    stage.MarkShieldContact(shieldVisual, contactWorld, stageTime, parry);
                    bool lessonComplete = parryLesson != ParryLesson.Off && parry;
                    if (parryLesson != ParryLesson.Off && !lessonComplete)
                    {
                        if (parryLesson == ParryLesson.Block) Debug.Log("[PicoArena] Parry lesson: block complete");
                        parryLesson = ParryLesson.Reflect;
                        PlayLocalBlock(contactWorld);
                        ShowCallout(LessonHint, PracticeStage.ShieldBlue, 2.2f);
                        Destroy(es.Body.gameObject);
                        enemyShots.RemoveAt(index);
                        continue;
                    }
                    if (lessonComplete)
                    {
                        parryLesson = ParryLesson.Off;
                        Debug.Log("[PicoArena] Parry lesson: timed reflection complete");
                    }
                    if (parry)
                    {
                        parryCount++;
                        // Reflect the enemy orb right back as a charged counter-shot!
                        Vector3 reflectWorldD = stage.Root.TransformDirection((-es.Direction).normalized);
                        Fire(new Ray(contactWorld, reflectWorldD), true, countershot: true);
                        AddUlt(25f);
                        AwardBonus(200, lessonComplete ? "弹反成功 · 进入自由训练" : "完美弹反 +200", PracticeStage.Burst, blockPos);
                        audioFx?.PlayPerfectParry(contactWorld);
                        SendHaptic(XRNode.LeftHand, 0.85f, 0.14f);
                    }
                    else
                    {
                        shieldHp = Mathf.Max(0, shieldHp - 1);
                        if (shieldHp <= 0)
                        {
                            shieldBrokenAt = stageTime;
                            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                            ShowImpact(blockPos, PracticeStage.ShieldBlue, 1.35f);
                            audioFx?.PlayShieldBreak();
                            ShowCallout("护盾破碎！充能中...", PracticeStage.Burst);
                            SendHaptic(XRNode.LeftHand, 0.9f, 0.18f);
                        }
                        else
                        {
                            PlayLocalBlock(contactWorld);
                            AddUlt(15f);
                            AwardBonus(75, "格挡 +75", PracticeStage.ShieldBlue, blockPos);
                        }
                    }
                    if (clearGen != effectsClearGeneration || index >= enemyShots.Count)
                        break;
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                    continue;
                }

                // 2) Player body hit check (offline TargetDrill & PvE Practice)
                if (parryLesson != ParryLesson.Off && (hitBody || es.Age >= es.Lifetime))
                {
                    if (hitBody) PlayLocalBodyHit();
                    ShowCallout(LessonHint, PracticeStage.ShieldBlue, 1.6f);
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                    continue;
                }
                if (hitBody)
                {
                    chain = 0;
                    timesDamaged++;
                    score = Mathf.Max(0, score - 50);
                    PlayLocalBodyHit();
                    if (selectedMode == ArenaMode.PveCampaign && localPetals > 0)
                    {
                        localPetals--;
                        if (localPetals <= 0)
                        {
                            EnterSummary(false, "磁浮护翼全部碎裂");
                            break;
                        }
                    }
                    ShowCallout("身体中弹 · -50 分", PracticeStage.Crimson, 1.0f);
                    if (clearGen != effectsClearGeneration || index >= enemyShots.Count)
                        break;
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                    continue;
                }

                // 3) Close dodge bonus once the orb passes behind player
                if (parryLesson == ParryLesson.Off && !es.PassedPlayer && Vector3.Dot(pos - playerLocal, es.Direction) > 0.35f)
                {
                    es.PassedPlayer = true;
                    if (distToHead < 1.35f)
                    {
                        audioFx?.PlayDodge();
                        AwardBonus(50, "极限闪避 +50", PracticeStage.Cyan, pos);
                    }
                }

                if (es.Age >= es.Lifetime)
                {
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                }
            }
        }

        private void AwardBonus(int pts, string label, Color color, Vector3 pos)
        {
            int gained = IsOverdrive ? pts * 2 : pts;
            score += gained;
            lastHit = stageTime;
            lastImpact = pos;
            lastPopupText = label;
            lastPopupColor = color;
            ShowCallout(label, color, 1.0f);
        }

        private void ShowImpact(Vector3 origin, Color color, float scale = 1f, bool enemyAccent = false)
        {
            const int count = 14;
            var group = new GameObject("Hit feedback").transform;
            group.SetParent(stage.Root, false);
            group.localPosition = origin;
            group.rotation = ArenaSpace.SafeLookRotation(view.transform.position - group.position, Vector3.up, group.rotation);
            MeshRenderer ring = stage.HitRing(group, enemyAccent);
            MeshRenderer flash = stage.Shape(group, PrimitiveType.Sphere, Vector3.zero,
                Vector3.one * (0.42f * scale), stage.SoftFlash).GetComponent<MeshRenderer>();
            flash.name = "Impact Core Flash";

            var sparks = new Transform[count];
            var dirs = new Vector3[count];
            var speeds = new float[count];
            for (int part = 0; part < count; part++)
            {
                float yaw = part * (360f / count) + (part % 3) * 7f;
                float zSpread = ((part % 5) - 2) * 0.24f;
                Vector3 dir = new Vector3(Mathf.Cos(yaw * Mathf.Deg2Rad), Mathf.Sin(yaw * Mathf.Deg2Rad), zSpread).normalized;
                var spark = stage.Shape(group, PrimitiveType.Cube, Vector3.zero,
                    new Vector3(0.11f, 0.026f, 0.026f) * scale, stage.Spark).transform;
                spark.localRotation = Quaternion.FromToRotation(Vector3.right, dir);
                sparks[part] = spark;
                dirs[part] = dir;
                speeds[part] = 0.56f + (part % 4) * 0.16f;
            }
            var impact = new Impact(group, ring, flash, sparks, dirs, speeds, color, scale);
            impact.Apply();
            impacts.Add(impact);
        }

        private void AdvanceImpacts(float deltaTime)
        {
            for (int index = impacts.Count - 1; index >= 0; index--)
            {
                Impact impact = impacts[index];
                impact.Age += deltaTime;
                if (impact.Age >= Impact.Duration)
                {
                    Destroy(impact.Body.gameObject);
                    impacts.RemoveAt(index);
                }
                else
                    impact.Apply();
            }
        }

        private void ResetRound()
        {
            shots = 0;
            hits = 0;
            score = 0;
            chain = 0;
            spawnCounter = 0;
            roundTime = 0;
            stageTime = 0;
            lastShot = float.NegativeInfinity;
            lastHit = float.NegativeInfinity;
            lastDamaged = float.NegativeInfinity;
            charging = false;
            chargeElapsed = 0f;
            desktopCalloutTimer = 0f;
            shieldHp = CurrentMaxShield;
            shieldBrokenAt = float.NegativeInfinity;
            nextEnemyAttackAt = 3.0f;
            telegraphTarget = null;
            started = false;
            ClearEffects();
            ClearPveOpponents();
            if (pveMode && !domainTransitioning)
            {
                EnterPracticePlacement();
            }
            else if (!pveMode)
            {
                foreach (PracticeTarget target in stage.Targets)
                    target.Reset();
            }
            stage.SetScore(Score, Seconds, ActiveChain, HitFeedback, shieldHp, false, stageTime);
        }

        private void ClearEffects()
        {
            effectsClearGeneration++;
            resolvedOnlineOrbIds.Clear();
            resolvedOnlineOrbOrder.Clear();
            foreach (Pulse pulse in pulses)
                if (pulse.Body) Destroy(pulse.Body.gameObject);
            foreach (EnemyShot es in enemyShots)
                if (es.Body) Destroy(es.Body.gameObject);
            foreach (Impact impact in impacts)
                if (impact.Body) Destroy(impact.Body.gameObject);
            pulses.Clear();
            enemyShots.Clear();
            impacts.Clear();
            if (telegraphTarget != null)
            {
                telegraphTarget.SetWarning(false);
                telegraphTarget = null;
            }
            charging = false;
            chargeElapsed = 0f;
            ReadShieldRequest(false);
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
            ClearJuiceEffects();
        }

        private void OnApplicationFocus(bool focused)
        {
            // PICO may briefly revoke input focus on removal while the game
            // is still foreground. Only a real pause releases the power policy.
            if (focused)
            {
                if (!isDesktop)
                    ResumeLanTracking();
                return;
            }
            if (isDesktop)
                ReleaseDesktopInputState();
            else
                PauseForSystem();
        }

        private void OnApplicationPause(bool paused)
        {
            systemPaused = paused;
            PicoKeepAwake.SetPaused(paused);
            if (paused && !isDesktop)
                PauseForSystem();
            wifiLock?.SetPaused(paused);
            if (!paused)
                ResumeLanTracking();
        }

        private void ResumeLanTracking()
        {
            picoHeadsetWorn = null;
            lanSync?.NotifyApplicationResumed();
        }

        private void OnApplicationQuit()
        {
            PicoKeepAwake.Disable();
            StopLanSync();
        }

        private void PauseForSystem()
        {
            ReportRoomTracking(Time.unscaledTime, forceUnavailable: true);
            trackingReadySince = -1f;
            triggerHeld = true;
            resetHeld = true;
            charging = false;
            ShowRecoveryMessage(false);
            if (!isReady || stage == null)
                return;
            isReady = false;
            stage.SetActive(false);
            ClearEffects();
            Debug.Log($"[PicoArena] MR practice paused: system interrupted. Score {Score}, time {Seconds}s.");
        }

        private void OnDestroy()
        {
            PicoKeepAwake.Disable();
#if UNITY_ANDROID && !UNITY_EDITOR
            Unity.XR.PXR.PXR_Plugin.System.UserPresenceChangedAction -= OnHeadsetPresenceChanged;
#endif
            if (probe)
                probe.OnDomainAligned -= HandleDomainAligned;
            if (isDesktop)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            StopLanSync();
            wifiLock?.Dispose();
            wifiLock = null;
            ClearPveOpponents();
            audioFx?.Dispose();
            DisposeCrew();
            stage?.Dispose();
        }

        private sealed class Pulse
        {
            internal readonly Transform Body;
            internal readonly Vector3 Direction;
            internal readonly bool Charged;
            internal readonly float Radius;
            internal readonly float Lifetime;
            internal float Age;
            private readonly HashSet<object> hitTargets = new HashSet<object>();

            internal Pulse(Transform body, Vector3 direction, bool charged, float radius, float lifetime = ShotLifetime)
            {
                Body = body;
                Direction = direction;
                Charged = charged;
                Radius = radius;
                Lifetime = lifetime;
            }

            internal bool HasHit(object target) => hitTargets.Contains(target);
            internal void MarkHit(object target) => hitTargets.Add(target);
        }

        private sealed class EnemyShot
        {
            internal readonly Transform Body;
            internal readonly Vector3 Direction;
            internal float Speed;
            internal readonly int AttackerSlot;
            internal readonly int Damage;
            internal readonly bool IsFriendly;
            internal int OrbId;
            internal int ClientSequence = -1;
            internal readonly float Lifetime;
            internal float Age;
            internal bool PassedPlayer;

            internal EnemyShot(Transform body, Vector3 direction, float speed = EnemySpeed,
                int attackerSlot = 255, int damage = 1, bool isFriendly = false, int orbId = 0, float lifetime = 3.2f,
                float initialAge = 0f)
            {
                Body = body;
                Direction = direction;
                Speed = speed;
                AttackerSlot = attackerSlot;
                Damage = damage;
                IsFriendly = isFriendly;
                OrbId = orbId;
                Lifetime = lifetime;
                Age = initialAge;
            }
        }

        private sealed class Impact
        {
            internal const float Duration = 0.46f;
            private static readonly int ColorId = Shader.PropertyToID("_Color");
            internal readonly Transform Body;
            private readonly MeshRenderer ring;
            private readonly MeshRenderer flash;
            private readonly Transform[] sparks;
            private readonly Vector3[] dirs;
            private readonly float[] speeds;
            private readonly Color tint;
            private readonly float scale;
            private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
            internal float Age;

            internal Impact(Transform body, MeshRenderer ring, MeshRenderer flash, Transform[] sparks,
                Vector3[] dirs, float[] speeds, Color tint, float scale)
            {
                Body = body;
                this.ring = ring;
                this.flash = flash;
                this.sparks = sparks;
                this.dirs = dirs;
                this.speeds = speeds;
                this.tint = tint;
                this.scale = scale;
            }

            internal void Apply()
            {
                float progress = Mathf.Clamp01(Age / Duration);
                float expansion = 1f - (1f - progress) * (1f - progress);
                float easeOutCubic = 1f - Mathf.Pow(1f - progress, 3f);

                if (ring)
                {
                    ring.transform.localScale = Vector3.one * Mathf.Lerp(0.14f, 0.82f, easeOutCubic) * scale;
                    var ringCol = tint;
                    ringCol.a = (1f - progress) * 0.90f;
                    properties.SetColor(ColorId, ringCol);
                    ring.SetPropertyBlock(properties);
                }

                if (flash)
                {
                    float flashP = Mathf.Clamp01(progress * 2.6f);
                    float flashFade = (1f - flashP) * (1f - flashP);
                    flash.transform.localScale = Vector3.one * Mathf.Lerp(0.32f, 1.05f, flashP) * scale;
                    Color fCol = Color.Lerp(tint, Color.white, 0.55f);
                    fCol.a = flashFade * 0.92f;
                    properties.SetColor(ColorId, fCol);
                    flash.SetPropertyBlock(properties);
                }

                for (int i = 0; i < sparks.Length; i++)
                {
                    Transform spark = sparks[i];
                    if (!spark)
                        continue;
                    Vector3 pos = dirs[i] * ((0.10f + easeOutCubic * speeds[i]) * scale);
                    pos.y -= progress * progress * 0.22f * scale;
                    spark.localPosition = pos;
                    float len = Mathf.Lerp(0.16f, 0.025f, progress) * scale;
                    float thick = Mathf.Lerp(0.030f, 0.008f, expansion) * scale;
                    spark.localScale = new Vector3(len, thick, thick);
                }
            }
        }
    }
}
