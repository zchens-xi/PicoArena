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
        private const float ShotInterval = 0.25f;
        private const float ShotSpeed = 19f;
        private const float ShotRadius = 0.058f;
        private const float ChargedRadius = 0.135f;
        private const float ChargeMinTime = 0.45f;
        private const float ChargeMaxTime = 1.0f;
        private const float ShotLifetime = 0.92f;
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
        private GameObject shieldVisual;
        private GameObject chargeVisual;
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
        private bool IsOverdrive => flowState == FlowState.Playing && started && roundTime >= CurrentRoundLimit - 15f;
        internal int EffectiveMaxShield => (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom && onlineShieldHp > 0)
            ? onlineShieldHp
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
            probe.OnDomainAligned += HandleDomainAligned;

            isDesktop = Application.isEditor || Application.platform != RuntimePlatform.Android;
            stage = new PracticeStage(probe.ArenaRoot, practiceSurface, practiceGlow, cube, sphere, cylinder, isDesktop);
            audioFx = new ArenaAudio(view.transform);
            shieldVisual = stage.CreateShieldVisual(stage.Root);
            chargeVisual = stage.Shape(stage.Root, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.08f, stage.ChargedHalo);
            chargeVisual.SetActive(false);

            if (isDesktop)
            {
                Application.runInBackground = true;
                Application.targetFrameRate = 60;
                QualitySettings.antiAliasing = 4;
                view.transform.SetPositionAndRotation(new Vector3(0f, 1.85f, -1.05f), Quaternion.Euler(4.2f, 0f, 0f));
                view.backgroundColor = new Color32(9, 17, 31, 255);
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
            InitLanIfRequested();
        }

        private void Update()
        {
            if (stage == null)
                return;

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
                triggerHeld = true;
                resetHeld = true;
                charging = false;
                if (chargeVisual) chargeVisual.SetActive(false);
                if (shieldVisual) shieldVisual.SetActive(false);
                UpdateLanMultiplayer(Time.deltaTime, pumpOnly: true);
                return;
            }

            if (flowState == FlowState.DirectorMonitor)
            {
                stageTime += Time.deltaTime;
                UpdateLanMultiplayer(Time.deltaTime, pumpOnly: true);
                return;
            }

            bool wasOverdrive = IsOverdrive;
            if (flowState == FlowState.Playing && started)
                roundTime = Mathf.Min(CurrentRoundLimit, roundTime + Time.deltaTime);
            stageTime += Time.deltaTime;
            if (desktopCalloutTimer > 0f)
                desktopCalloutTimer = Mathf.Max(0f, desktopCalloutTimer - Time.deltaTime);

            UpdateFlow(Time.deltaTime);

            if (!wasOverdrive && IsOverdrive)
            {
                audioFx.PlayBonus();
                ShowCallout("双倍积分时间 ×2！", PracticeStage.Gold, 1.8f);
            }

            if (shieldHp <= 0 && stageTime - shieldBrokenAt >= ShieldRechargeTime)
            {
                shieldHp = EffectiveMaxShield;
                ShowCallout("能量护盾已充能完毕", PracticeStage.ShieldBlue, 1.0f);
            }

            bool dynamicGame = !isCapturing;
            if (flowState == FlowState.Playing)
            {
                if (selectedMode == ArenaMode.PveCampaign)
                {
                    UpdatePracticeCombat(Time.deltaTime);
                }
                else if (selectedMode == ArenaMode.TargetDrill)
                {
                    foreach (PracticeTarget target in stage.Targets)
                        target.Advance(stageTime, dynamicGame && started, IsOverdrive);
                    if (dynamicGame && started)
                        AdvanceEnemyAttacks();
                }
            }

            AdvancePulses(Time.deltaTime);
            AdvanceEnemyShots(Time.deltaTime);
            AdvanceImpacts(Time.deltaTime);
            UpdatePowerUp(Time.deltaTime);
            AdvancePopups3D(Time.deltaTime);
            UpdateLanMultiplayer(Time.deltaTime);
            stage.UpdateHudPose(view.transform);
            stage.SetScore(Score, Seconds, ActiveChain, HitFeedback, shieldHp, IsOverdrive, stageTime, BuildHudExtraLine());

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
                                if (chargeVisual) chargeVisual.SetActive(false);
                            }
                        }
                        else
                        {
                            ReadDesktopInput();
                        }
                    }
                }
            }
            else
                ReadControllerInput();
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
            if (chargeVisual) chargeVisual.SetActive(false);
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

        private bool UpdateTrackingReadiness()
        {
            bool headTracked = IsTracked(InputDevices.GetDeviceAtXRNode(XRNode.Head));
            bool focused = !systemPaused && Application.isFocused;
            if (focused && headTracked && probe.AnchorLocated)
            {
                if (trackingReadySince < 0f)
                    trackingReadySince = Time.unscaledTime;
            }
            else
            {
                trackingReadySince = -1f;
            }

            bool ready = trackingReadySince >= 0f && Time.unscaledTime - trackingReadySince >= TrackingSettleTime;
            ShowRecoveryMessage(hasLocatedArena && focused && headTracked && !ready);
            return ready;
        }

        private void ShowRecoveryMessage(bool show)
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
            if (recoveryMessage && recoveryMessage.gameObject.activeSelf != show)
                recoveryMessage.gameObject.SetActive(show);
        }

        private void ReadDesktopInput()
        {
            if (isCapturing || !Application.isFocused)
                return;

            if (Input.GetKeyDown(KeyCode.R) && flowState == FlowState.Playing && selectedMode != ArenaMode.LanDuel)
                ResetRound();
            if (Input.GetKeyDown(KeyCode.P))
                EnterPracticePlacement();
            if (Input.GetKeyDown(KeyCode.M))
                ToggleDesktopLanMode();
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
                desktopAim = Input.mousePosition;
                bool setupAiming = view.pixelRect.Contains(desktopAim);
                Cursor.visible = !setupAiming;

                charging = false;
                chargeElapsed = 0f;
                if (chargeVisual) chargeVisual.SetActive(false);
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

                Ray aimRay = view.ScreenPointToRay(desktopAim);
                if (setupAiming)
                    UpdateMenuHover(aimRay);
                else
                    ClearMenuHover();

                if (setupAiming && Input.GetMouseButtonDown(0) && TriggerHoveredMenuButton())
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

                bool canStart = Time.unscaledTime - practiceSetupEnteredAt >= 0.45f;
                UpdatePracticePlacement(Time.deltaTime, aimRay,
                    Input.GetKeyDown(KeyCode.X), canStart && Input.GetKeyDown(KeyCode.B), Input.GetKeyDown(KeyCode.C));
                return;
            }

            if (flowState == FlowState.Countdown || flowState == FlowState.Playing)
            {
                ClearMenuHover();
                if (Input.GetKeyDown(KeyCode.Escape))
                {
                    LockFpsCursor(false);
                    charging = false;
                    chargeElapsed = 0f;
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

                if (flowState == FlowState.Playing && fpsMouseLocked)
                {
                    if (Input.GetMouseButtonDown(0))
                    {
                        charging = true;
                        chargeElapsed = 0f;
                    }
                    else if (Input.GetMouseButton(0) && charging)
                    {
                        chargeElapsed += Time.deltaTime;
                    }
                    else if (Input.GetMouseButtonUp(0) && charging)
                    {
                        bool charged = chargeElapsed >= ChargeMinTime;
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
                if (chargeVisual) chargeVisual.SetActive(false);

                bool wantShield = flowState == FlowState.Playing && shieldHp > 0 && Input.GetMouseButton(1);
                UpdateShieldPose(wantShield, view.transform.position + view.transform.forward * 0.85f, view.transform.rotation);
                return;
            }

            if (fpsMouseLocked)
                LockFpsCursor(false);

            desktopAim = Input.mousePosition;
            if (Input.GetKeyDown(KeyCode.Escape) && (flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait))
            {
                EnterModeSelect();
                return;
            }
            bool aiming = view.pixelRect.Contains(desktopAim);
            Cursor.visible = !aiming || Finished;

            if (IsShootableMenuState && aiming)
                UpdateMenuHover(view.ScreenPointToRay(desktopAim));
            else
                ClearMenuHover();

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
                    chargeElapsed += Time.deltaTime;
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
            if (chargeVisual) chargeVisual.SetActive(false);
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
            if (leftPress && flowState == FlowState.Playing && shieldHp > 0)
            {
                Vector3 wPos = trackingSpace.TransformPoint(leftPos) + trackingSpace.TransformDirection(leftRot * Vector3.forward) * 0.22f;
                Quaternion wRot = trackingSpace.rotation * leftRot;
                UpdateShieldPose(true, wPos, wRot);
            }
            else
            {
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
            }

            Vector3 leftWorldPos = leftTracked ? trackingSpace.TransformPoint(leftPos) : Vector3.zero;
            Quaternion leftWorldRot = leftTracked ? trackingSpace.rotation * leftRot : Quaternion.identity;

            // Right hand: Shoot / Charge / Setup / Reset
            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            bool rightTracked = IsTracked(right)
                && right.TryGetFeatureValue(CommonUsages.devicePosition, out position)
                && right.TryGetFeatureValue(CommonUsages.deviceRotation, out rotation);
            Vector3 worldOrigin = rightTracked ? trackingSpace.TransformPoint(position) : view.transform.position;
            Vector3 worldDir = rightTracked ? trackingSpace.TransformDirection(rotation * Vector3.forward) : view.transform.forward;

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
                if (chargeVisual) chargeVisual.SetActive(false);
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
                if (chargeVisual) chargeVisual.SetActive(false);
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
                chargeElapsed += Time.deltaTime;
                if (chargeElapsed >= 0.14f && chargeVisual)
                {
                    chargeVisual.SetActive(true);
                    chargeVisual.transform.position = worldOrigin + worldDir * 0.14f;
                    float s = Mathf.Lerp(0.05f, 0.20f, ChargeRatio);
                    chargeVisual.transform.localScale = Vector3.one * s;
                    if (chargeElapsed >= ChargeMinTime)
                        SendHaptic(XRNode.RightHand, 0.18f + ChargeRatio * 0.25f, 0.04f);
                }
            }
            else if (!pressed && triggerHeld && charging)
            {
                bool charged = flowState == FlowState.Playing && chargeElapsed >= ChargeMinTime;
                charging = false;
                chargeElapsed = 0f;
                if (chargeVisual) chargeVisual.SetActive(false);
                if (IsShootableMenuState && TriggerHoveredMenuButton())
                {
                    // Instant click handled
                }
                else
                {
                    Fire(new Ray(worldOrigin, worldDir), charged);
                }
            }
            triggerHeld = pressed;
        }

        private void UpdateShieldPose(bool active, Vector3 worldPos, Quaternion worldRot)
        {
            if (IsOnlineDead)
                active = false;
            if (active && !shieldActive)
                shieldRaisedAt = stageTime;
            shieldActive = active;
            if (!shieldVisual)
                return;
            if (shieldVisual.activeSelf != active)
                shieldVisual.SetActive(active);
            if (active)
            {
                shieldVisual.transform.SetPositionAndRotation(worldPos, worldRot);
                stage.UpdateShieldColor(shieldVisual, shieldHp, EffectiveMaxShield, stageTime);
            }
        }

        private static bool IsTracked(InputDevice device) =>
            device.isValid && device.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && tracked;

        private static void SendHaptic(XRNode node, float amplitude, float duration)
        {
            InputDevice device = InputDevices.GetDeviceAtXRNode(node);
            if (device.isValid && device.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                device.SendHapticImpulse(0, amplitude, duration);
        }

        private void Fire(Ray worldRay, bool charged = false)
        {
            if (!isReady || flowState == FlowState.Countdown || IsOnlineDead || (!charged && stageTime - lastShot < CurrentShotInterval))
                return;

            if (flowState == FlowState.Playing)
            {
                started = true;
                shots++;
            }
            lastShot = stageTime;
            Ray ray = ArenaSpace.ToArenaRay(stage.Root.worldToLocalMatrix, worldRay);
            float radius = CurrentShotRadius(charged);
            GameObject ball = stage.Shape(stage.Root, PrimitiveType.Sphere, ray.origin,
                Vector3.one * radius * 2f, charged ? stage.ChargedPulse : stage.Pulse);
            stage.Shape(ball.transform, PrimitiveType.Sphere, Vector3.zero,
                Vector3.one * (charged ? 2.8f : 2.4f), charged ? stage.ChargedHalo : stage.Halo);
            stage.AttachOrbRings(ball.transform, charged);
            var tail = stage.Shape(ball.transform, PrimitiveType.Cube, Vector3.back * 1.45f,
                new Vector3(0.4f, 0.4f, charged ? 3.8f : 2.8f), charged ? stage.ChargedTrail : stage.Trail);
            tail.name = "Pulse Trail";
            ball.transform.localRotation = ArenaSpace.SafeLookRotation(ray.direction, Vector3.up);
            pulses.Add(new Pulse(ball.transform, ray.direction, charged, radius));
            if (lanSync != null && lanSync.InRoom && flowState == FlowState.Playing)
                lanSync.SendFire(ray.origin, ray.direction, charged);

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
            GameObject orb = stage.Shape(stage.Root, PrimitiveType.Sphere, localOrigin,
                Vector3.one * EnemyOrbRadius * 2f, stage.EnemyOrb);
            stage.Shape(orb.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.1f, stage.EnemyHalo);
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
                float step = Mathf.Min(deltaTime, ShotLifetime - pulse.Age);
                float speed = (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom)
                    ? Mathf.Clamp(onlineOrbSpeed, 8f, 24f) * (pulse.Charged ? 1.15f : 0.75f)
                    : (pulse.Charged ? CurrentShotSpeed * 0.88f : CurrentShotSpeed);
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

                // Check intercepting enemy red orbs in mid-air
                bool intercepted = false;
                float interceptDist = travel;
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
                bool done = pulse.Age >= ShotLifetime || (!pulse.Charged && (hit != null || hitDrone || hitRemote || intercepted));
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

        private void AdvanceEnemyShots(float deltaTime)
        {
            int clearGen = effectsClearGeneration;
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            Vector3 shieldLocal = shieldActive && shieldVisual ? shieldVisual.transform.localPosition : Vector3.zero;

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
                es.Age += deltaTime;
                es.Body.localPosition += es.Direction * (es.Speed * deltaTime);
                Vector3 pos = es.Body.localPosition;
                float stepDist = Vector3.Distance(prevPos, pos);
                Ray stepRay = stepDist > 1e-5f ? new Ray(prevPos, (pos - prevPos) / stepDist) : new Ray(pos, es.Direction);

                if (es.IsFriendly)
                {
                    if (es.Age >= 2.8f)
                    {
                        Destroy(es.Body.gameObject);
                        enemyShots.RemoveAt(index);
                    }
                    continue;
                }

                // 1) Shield block / Perfect Parry Reflect check
                if (shieldActive && shieldHp > 0 && Vector3.Distance(pos, shieldLocal) <= 0.56f)
                {
                    bool parry = currentBuild == HadoBuild.Aegis || (stageTime - shieldRaisedAt <= 0.38f);
                    if (parry)
                    {
                        parryCount++;
                        // Reflect the enemy orb right back as a charged counter-shot!
                        Vector3 reflectWorldO = stage.Root.TransformPoint(pos);
                        Vector3 reflectWorldD = stage.Root.TransformDirection((-es.Direction).normalized);
                        lastShot = float.NegativeInfinity;
                        Fire(new Ray(reflectWorldO, reflectWorldD), true);
                        AddUlt(25f);
                        AwardBonus(200, "完美弹反！", PracticeStage.Gold, pos);
                        SpawnPopup3D("弹反! +200", PracticeStage.Gold, pos);
                        audioFx?.PlayBonus();
                        SendHaptic(XRNode.LeftHand, 0.85f, 0.14f);
                        ShowImpact(pos, PracticeStage.Gold, 1.6f);
                    }
                    else
                    {
                        shieldHp--;
                        if (shieldHp <= 0)
                        {
                            shieldBrokenAt = stageTime;
                            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                            audioFx?.PlayShieldBreak();
                            ShowCallout("护盾破碎！充能中...", PracticeStage.Crimson);
                            SendHaptic(XRNode.LeftHand, 0.9f, 0.18f);
                        }
                        else
                        {
                            audioFx?.PlayShieldBlock();
                            AddUlt(15f);
                            AwardBonus(75, "格挡 +75", PracticeStage.ShieldBlue, pos);
                            SpawnPopup3D("格挡 +75", PracticeStage.ShieldBlue, pos);
                            SendHaptic(XRNode.LeftHand, 0.65f, 0.10f);
                        }
                        ShowImpact(pos, PracticeStage.ShieldBlue, 1.35f);
                    }
                    if (clearGen != effectsClearGeneration || index >= enemyShots.Count)
                        break;
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                    continue;
                }

                // 2) Player body hit check (symmetric dual-sphere torso + head hitbox with swept check)
                Vector3 chestCenter = new Vector3(playerLocal.x, Mathf.Max(0.55f, playerLocal.y - 0.36f), playerLocal.z);
                float distToHead = Vector3.Distance(pos, playerLocal);
                float distToChest = Vector3.Distance(pos, chestCenter);
                bool hitBody = distToHead <= 0.32f || distToChest <= 0.48f ||
                    (stepDist > 0.01f && (ArenaSpace.Intersect(stepRay, playerLocal, 0.32f, stepDist, out _) ||
                                          ArenaSpace.Intersect(stepRay, chestCenter, 0.48f, stepDist, out _)));
                if (hitBody)
                {
                    if (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom)
                    {
                        if (localPetals > 0 && stageTime >= spawnInvulnUntil)
                        {
                            chain = 0;
                            timesDamaged++;
                            lastDamaged = stageTime;
                            lanSync.SendHit(lanSync.LocalId, es.Damage, es.AttackerSlot);
                            audioFx?.PlayDamaged();
                            ShowCallout($"被命中！-{es.Damage} 格生命", PracticeStage.Crimson, 1.0f);
                            SendHaptic(XRNode.LeftHand, 0.85f, 0.16f);
                            SendHaptic(XRNode.RightHand, 0.85f, 0.16f);
                        }
                        Destroy(es.Body.gameObject);
                        enemyShots.RemoveAt(index);
                        continue;
                    }

                    chain = 0;
                    timesDamaged++;
                    score = Mathf.Max(0, score - 50);
                    lastDamaged = stageTime;
                    if (selectedMode == ArenaMode.PveCampaign && localPetals > 0)
                    {
                        localPetals--;
                        if (localPetals <= 0)
                        {
                            EnterSummary(false, "护甲花瓣全部碎裂");
                            break;
                        }
                    }
                    audioFx?.PlayDamaged();
                    ShowCallout("被命中！-50 分", PracticeStage.Crimson, 1.0f);
                    SendHaptic(XRNode.LeftHand, 0.85f, 0.16f);
                    SendHaptic(XRNode.RightHand, 0.85f, 0.16f);
                    if (clearGen != effectsClearGeneration || index >= enemyShots.Count)
                        break;
                    Destroy(es.Body.gameObject);
                    enemyShots.RemoveAt(index);
                    continue;
                }

                // 3) Close dodge bonus once the orb passes behind player
                if (!es.PassedPlayer && Vector3.Dot(pos - playerLocal, es.Direction) > 0.35f)
                {
                    es.PassedPlayer = true;
                    if (distToHead < 1.35f)
                    {
                        audioFx?.PlayDodge();
                        AwardBonus(50, "极限闪避 +50", PracticeStage.Cyan, pos);
                    }
                }

                if (es.Age >= 3.2f)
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

        private void ShowImpact(Vector3 origin, Color color, float scale = 1f)
        {
            const int count = 8;
            var group = new GameObject("Hit feedback").transform;
            group.SetParent(stage.Root, false);
            group.localPosition = origin;
            group.rotation = ArenaSpace.SafeLookRotation(view.transform.position - group.position, Vector3.up, group.rotation);
            MeshRenderer ring = stage.HitRing(group);
            var sparks = new Transform[count];
            for (int part = 0; part < count; part++)
            {
                var spark = stage.Shape(group, PrimitiveType.Cube, Vector3.zero,
                    new Vector3(0.10f, 0.024f, 0.024f) * scale, stage.Spark).transform;
                spark.localRotation = Quaternion.Euler(0f, 0f, part * 360f / count);
                sparks[part] = spark;
            }
            var impact = new Impact(group, ring, sparks, color, scale);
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
            lastShot = -ShotInterval;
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
            if (chargeVisual) chargeVisual.SetActive(false);
            UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
            ClearJuiceEffects();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused)
            {
                if (!isDesktop)
                    lanSync?.NotifyApplicationResumed();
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
            if (paused)
            {
                if (!isDesktop)
                    PauseForSystem();
            }
            else
            {
                lanSync?.NotifyApplicationResumed();
            }
        }

        private void OnApplicationQuit()
        {
            StopLanSync();
        }

        private void PauseForSystem()
        {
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
            if (probe)
                probe.OnDomainAligned -= HandleDomainAligned;
            if (isDesktop)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
            StopLanSync();
            ClearPveOpponents();
            audioFx?.Dispose();
            stage?.Dispose();
        }

        private sealed class Pulse
        {
            internal readonly Transform Body;
            internal readonly Vector3 Direction;
            internal readonly bool Charged;
            internal readonly float Radius;
            internal float Age;
            private readonly HashSet<object> hitTargets = new HashSet<object>();

            internal Pulse(Transform body, Vector3 direction, bool charged, float radius)
            {
                Body = body;
                Direction = direction;
                Charged = charged;
                Radius = radius;
            }

            internal bool HasHit(object target) => hitTargets.Contains(target);
            internal void MarkHit(object target) => hitTargets.Add(target);
        }

        private sealed class EnemyShot
        {
            internal readonly Transform Body;
            internal readonly Vector3 Direction;
            internal readonly float Speed;
            internal readonly int AttackerSlot;
            internal readonly int Damage;
            internal readonly bool IsFriendly;
            internal float Age;
            internal bool PassedPlayer;

            internal EnemyShot(Transform body, Vector3 direction, float speed = EnemySpeed,
                int attackerSlot = 255, int damage = 1, bool isFriendly = false)
            {
                Body = body;
                Direction = direction;
                Speed = speed;
                AttackerSlot = attackerSlot;
                Damage = damage;
                IsFriendly = isFriendly;
            }
        }

        private sealed class Impact
        {
            internal const float Duration = 0.43f;
            private static readonly int ColorId = Shader.PropertyToID("_Color");
            internal readonly Transform Body;
            private readonly MeshRenderer ring;
            private readonly Transform[] sparks;
            private readonly Color tint;
            private readonly float scale;
            private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
            internal float Age;

            internal Impact(Transform body, MeshRenderer ring, Transform[] sparks, Color tint, float scale)
            {
                Body = body;
                this.ring = ring;
                this.sparks = sparks;
                this.tint = tint;
                this.scale = scale;
            }

            internal void Apply()
            {
                float progress = Age / Duration;
                float expansion = 1f - (1f - progress) * (1f - progress);
                ring.transform.localScale = Vector3.one * Mathf.Lerp(0.13f, 0.68f, expansion) * scale;
                var color = tint;
                color.a = (1f - progress) * 0.85f;
                properties.SetColor(ColorId, color);
                ring.SetPropertyBlock(properties);
                foreach (Transform spark in sparks)
                {
                    spark.localPosition = spark.localRotation * Vector3.right * (0.13f + expansion * 0.51f) * scale;
                    spark.localScale = new Vector3(0.12f, 0.025f, 0.025f) * scale * (1f - progress);
                }
            }
        }
    }
}
