using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    internal enum ArenaMode
    {
        TargetDrill,
        PveCampaign,
        LanDuel
    }

    internal enum FlowState
    {
        Title,
        ModeSelect,
        PracticeSetup,
        OnlineRoomBrowse,
        OnlineRoomWait,
        Countdown,
        Playing,
        Summary,
        DirectorMonitor
    }

    public sealed partial class ArenaPractice
    {
        private const float CountdownDuration = 3.0f;

        private readonly List<SpatialButton> spatialButtons = new List<SpatialButton>();
        private readonly List<SpatialButton> dynamicRoomButtons = new List<SpatialButton>();
        private readonly List<SpatialButton> summaryButtons = new List<SpatialButton>();
        private readonly List<SpatialButton> practiceSetupButtons = new List<SpatialButton>();
        private SpatialButton hoveredButton;
        private Vector3 hoveredHitLocal;
        internal FlowState flowState = FlowState.Title;
        internal ArenaMode selectedMode = ArenaMode.PveCampaign;

        private Transform titleRoot;
        private Transform modeSelectRoot;
        private Transform practiceSetupRoot;
        private TextMesh practiceGuideLabel;
        private TextMesh practiceNoticeLabel;
        private TextMesh practiceHpLabel;
        private TextMesh practiceDiffLabel;
        private TextMesh practiceDistLabel;
        private SpatialButton practiceEasyBtn;
        private SpatialButton practiceNormalBtn;
        private SpatialButton practiceHardBtn;
        private SpatialButton practiceDistBtn;

        private Transform roomBrowseRoot;
        private Transform roomCardsRoot;
        private TextMesh roomBrowseStatus;
        private TextMesh roomKeypadDisplay;
        private string keypadCode = "";

        private Transform directorPanelRoot;
        private TextMesh directorConnectionLabel;
        private TextMesh directorMatchLabel;
        private SpatialButton directorWebButton;
        private readonly SpatialButton[] directorRoomButtons = new SpatialButton[4];
        private readonly string[] directorRoomCodes = new string[4];
        private float nextDirectorPanelRefreshAt;

        private Transform roomWaitRoot;
        private TextMesh roomWaitHeader;
        private TextMesh roomWaitRules;
        private TextMesh roomWaitBlueRoster;
        private TextMesh roomWaitRedRoster;
        private Transform roomAnchorButton;
        private GameObject alignmentTarget;

        private Transform summaryRoot;
        private Transform summaryButtonsRoot;
        private TextMesh summaryTitle;
        private TextMesh summaryGrade;
        private TextMesh summaryBody;
        private TextMesh summaryOnlineNote;
        private TextMesh countdownText;
        private float countdownRemaining;
        private int lastCountdownInt;

        // Match stats
        private int maxChain;
        private int parryCount;
        private int ultUsedCount;
        private int timesDamaged;
        private bool matchWon;
        private bool matchDraw;
        private string matchReason = "";

        private float CurrentRoundLimit => selectedMode == ArenaMode.LanDuel ? (onlineOvertime ? 20f : onlineDuration)
            : selectedMode == ArenaMode.PveCampaign ? 90f : RoundDuration;

        private bool IsShootableMenuState =>
            flowState == FlowState.Title ||
            flowState == FlowState.ModeSelect ||
            flowState == FlowState.OnlineRoomBrowse ||
            flowState == FlowState.OnlineRoomWait ||
            (!isDesktop && flowState == FlowState.DirectorMonitor) ||
            flowState == FlowState.Summary;

        private bool IsMenuHoverState => IsShootableMenuState || flowState == FlowState.PracticeSetup;

        private void HideAllMenuRoots()
        {
            ClearMenuHover();
            if (titleRoot) titleRoot.gameObject.SetActive(false);
            if (modeSelectRoot) modeSelectRoot.gameObject.SetActive(false);
            if (practiceSetupRoot) practiceSetupRoot.gameObject.SetActive(false);
            if (roomBrowseRoot) roomBrowseRoot.gameObject.SetActive(false);
            if (roomWaitRoot) roomWaitRoot.gameObject.SetActive(false);
            if (alignmentTarget) alignmentTarget.SetActive(false);
            if (directorPanelRoot) directorPanelRoot.gameObject.SetActive(false);
            if (summaryRoot) summaryRoot.gameObject.SetActive(false);
            if (crewReceipt) crewReceipt.gameObject.SetActive(false);
            if (crewLive) crewLive.gameObject.SetActive(false);
            if (countdownText) countdownText.gameObject.SetActive(false);
        }

        private void RepositionActiveMenuForPlayer()
        {
            switch (flowState)
            {
                case FlowState.Title:
                    if (titleRoot && titleRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(titleRoot);
                    break;
                case FlowState.ModeSelect:
                    if (modeSelectRoot && modeSelectRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(modeSelectRoot);
                    break;
                case FlowState.PracticeSetup:
                    if (practiceSetupRoot && practiceSetupRoot.gameObject.activeSelf)
                        PositionPracticeSetupPanel();
                    break;
                case FlowState.OnlineRoomBrowse:
                    if (roomBrowseRoot && roomBrowseRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(roomBrowseRoot);
                    break;
                case FlowState.OnlineRoomWait:
                    if (roomWaitRoot && roomWaitRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(roomWaitRoot);
                    break;
                case FlowState.DirectorMonitor:
                    if (directorPanelRoot && directorPanelRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(directorPanelRoot);
                    break;
                case FlowState.Countdown:
                    if (countdownText && countdownText.gameObject.activeSelf)
                        PositionCountdownInFrontOfPlayer();
                    break;
                case FlowState.Summary:
                    if (summaryRoot && summaryRoot.gameObject.activeSelf)
                        PositionMenuInFrontOfPlayer(summaryRoot);
                    break;
            }
        }

        private void PositionMenuInFrontOfPlayer(Transform menuRoot, float distance = 1.95f)
        {
            if (!menuRoot)
                return;
            bool frontMenu = menuRoot == titleRoot || menuRoot == modeSelectRoot;
            if (isDesktop)
            {
                menuRoot.localPosition = Vector3.zero;
                if (frontMenu)
                {
                    // Frame the 3.4 m board inside the game window even on a narrow display.
                    float halfFov = Mathf.Tan(view.fieldOfView * Mathf.Deg2Rad * .5f);
                    float depth = Mathf.Max(1.18f, 1.94f / view.aspect) / halfFov;
                    var cameraLocal = stage.Root.InverseTransformPoint(view.transform.position);
                    menuRoot.localPosition = new Vector3(0, cameraLocal.y - 1.60f + depth * view.transform.forward.y,
                        cameraLocal.z + depth - 2.40f);
                }
                menuRoot.localRotation = Quaternion.identity;
                return;
            }
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            Vector3 fwdLocal = stage.Root.InverseTransformDirection(view.transform.forward);
            Vector3 flatFwd = new Vector3(fwdLocal.x, 0f, fwdLocal.z);
            if (flatFwd.sqrMagnitude < 0.0001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            menuRoot.localRotation = ArenaSpace.SafeLookRotation(flatFwd, Vector3.up);
            float heightOffset = frontMenu ? playerLocal.y - 1.60f : 0f;
            menuRoot.localPosition = new Vector3(playerLocal.x, heightOffset, playerLocal.z) + flatFwd * (distance - 2.45f);
        }

        private void PositionPracticeSetupPanel()
        {
            if (!practiceSetupRoot)
                return;
            if (isDesktop)
            {
                practiceSetupRoot.localPosition = new Vector3(1.26f, 0f, 1.95f);
                practiceSetupRoot.localRotation = Quaternion.Euler(0f, 22f, 0f);
                return;
            }
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            Vector3 fwdLocal = stage.Root.InverseTransformDirection(view.transform.forward);
            Vector3 flatFwd = new Vector3(fwdLocal.x, 0f, fwdLocal.z);
            if (flatFwd.sqrMagnitude < 0.0001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            // Place the control guide & AI config panel cleanly on the RIGHT side
            // so the center floor remains unobstructed for aiming & placing dummies!
            Vector3 rightDir = ArenaSpace.PracticeSidebarDirection(flatFwd);
            practiceSetupRoot.localPosition = new Vector3(playerLocal.x, 0f, playerLocal.z) + rightDir * 2.15f;
            practiceSetupRoot.localRotation = ArenaSpace.SafeLookRotation(rightDir, Vector3.up);
        }

        private void PositionCountdownInFrontOfPlayer()
        {
            if (!countdownText)
                return;
            if (isDesktop && selectedMode != ArenaMode.LanDuel)
            {
                countdownText.transform.localPosition = new Vector3(0f, 1.65f, 2.2f);
                countdownText.transform.localRotation = Quaternion.identity;
                return;
            }
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            Vector3 fwdLocal = stage.Root.InverseTransformDirection(view.transform.forward);
            Vector3 flatFwd = new Vector3(fwdLocal.x, 0f, fwdLocal.z);
            if (flatFwd.sqrMagnitude < 0.0001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            countdownText.transform.localPosition = new Vector3(playerLocal.x, Mathf.Max(1.35f, playerLocal.y), playerLocal.z) + flatFwd * 2.25f;
            countdownText.transform.localRotation = ArenaSpace.SafeLookRotation(flatFwd, Vector3.up);
        }

        private void ClearMenuHover()
        {
            hoveredButton = null;
        }

        private void UpdateMenuHover(Ray worldRay)
        {
            if (!IsMenuHoverState)
            {
                hoveredButton = null;
                return;
            }

            Ray localRay = ArenaSpace.ToArenaRay(stage.Root.worldToLocalMatrix, worldRay);
            float nearest = 12f;
            float bestCenterDistSq = float.MaxValue;
            SpatialButton best = null;

            FindNearestButton(spatialButtons, localRay, ref nearest, ref bestCenterDistSq, ref best);
            FindNearestButton(dynamicRoomButtons, localRay, ref nearest, ref bestCenterDistSq, ref best);
            FindNearestButton(summaryButtons, localRay, ref nearest, ref bestCenterDistSq, ref best);
            FindNearestButton(practiceSetupButtons, localRay, ref nearest, ref bestCenterDistSq, ref best);

            if (best != hoveredButton)
            {
                hoveredButton = best;
                if (best != null)
                    SendHaptic(XRNode.RightHand, 0.22f, 0.03f);
            }
            if (hoveredButton != null)
                hoveredHitLocal = localRay.GetPoint(nearest);
        }

        private void FindNearestButton(List<SpatialButton> list, Ray localRay, ref float nearest, ref float bestCenterDistSq, ref SpatialButton best)
        {
            for (int i = 0; i < list.Count; i++)
            {
                SpatialButton btn = list[i];
                if (!btn.Body || !btn.Body.gameObject.activeInHierarchy)
                    continue;
                var halfExtents = btn.HalfExtents;
                if (ArenaSpace.IntersectLocalBox(localRay, stage.Root, btn.Body, halfExtents, nearest, out float d))
                {
                    Vector3 hitWorld = stage.Root.TransformPoint(localRay.GetPoint(d));
                    float centerDistSq = (hitWorld - btn.Body.position).sqrMagnitude;
                    if (IsBetterButtonHit(d, centerDistSq, nearest, bestCenterDistSq, best))
                    {
                        nearest = d;
                        bestCenterDistSq = centerDistSq;
                        best = btn;
                    }
                }
            }
        }

        private bool TriggerHoveredMenuButton()
        {
            if (hoveredButton == null || !hoveredButton.Body || !hoveredButton.Body.gameObject.activeInHierarchy)
                return false;
            SpatialButton btn = hoveredButton;
            hoveredButton = null;
            ActivateButton(btn, hoveredHitLocal);
            return true;
        }

        private void ActivateButton(SpatialButton btn, Vector3 point)
        {
            ShowImpact(point, btn.Tint, 1.3f);
            audioFx?.PlayHit(3);
            SendHaptic(XRNode.RightHand, 0.55f, 0.08f);
            btn.Body.localScale = Vector3.one * 0.96f;
            btn.OnHit();
        }

        private void ResetDesktopFpsPose()
        {
            fpsPos = new Vector3(0f, 0f, -1.05f);
            fpsVelY = 0f;
            fpsEyeHeight = FpsStandHeight;
            fpsYaw = 0f;
            fpsPitch = 4.2f;
        }

        private void ResetDesktopCameraToMenu()
        {
            desktopLanMode = false;
            if (isDesktop)
            {
                LockFpsCursor(false);
                if (!isCapturing)
                    view.transform.SetPositionAndRotation(new Vector3(0f, 1.85f, -1.05f), Quaternion.Euler(4.2f, 0f, 0f));
            }
        }

        private void EnterTitle()
        {
            flowState = FlowState.Title;
            selectedMode = ArenaMode.PveCampaign;
            ClearEffects();
            ClearPveOpponents();
            LeaveOnlineRoomOnly();
            pveMode = false;
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();

            BuildTitleMenu();
            PositionMenuInFrontOfPlayer(titleRoot);
            titleRoot.gameObject.SetActive(true);
        }

        private void EnterLobby() => EnterModeSelect();

        private void EnterModeSelect()
        {
            flowState = FlowState.ModeSelect;
            selectedMode = ArenaMode.PveCampaign;
            ClearEffects();
            ClearPveOpponents();
            LeaveOnlineRoomOnly();
            pveMode = false;
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();

            BuildModeSelectMenu();
            PositionMenuInFrontOfPlayer(modeSelectRoot);
            modeSelectRoot.gameObject.SetActive(true);
        }

        private void EnterDirectorMonitor()
        {
            if (isCapturing)
                return;
            LeaveOnlineRoomOnly();
            pveMode = false;
            desktopLanMode = false;
            flowState = FlowState.DirectorMonitor;
            ClearEffects();
            ClearPveOpponents();
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();

            EnsureOnlineSync();
            EnsureDirectorMonitor();
            string host = lanSync.HasServer ? lanSync.ServerIp : isDesktop ? "127.0.0.1" : "";
            string roomCode = !string.IsNullOrEmpty(cliMonitorRoomCode) ? cliMonitorRoomCode : directorMonitor.CurrentRoomCode;
            directorMonitor.EnterMonitor(host, lanSync.ServerHttpPort, roomCode, isDesktop);

            if (!isDesktop)
            {
                BuildDirectorPanel();
                PositionMenuInFrontOfPlayer(directorPanelRoot);
                directorPanelRoot.gameObject.SetActive(true);
                nextDirectorPanelRefreshAt = 0f;
                RefreshDirectorPanel();
            }
        }

        private void EnterPracticePlacement()
        {
            selectedMode = ArenaMode.PveCampaign;
            flowState = FlowState.PracticeSetup;
            pveMode = true;
            // Debounce all buttons + enforce entry grace period so pressing X or transitioning NEVER starts combat!
            practicePlaceHeld = true;
            practiceClearHeld = true;
            practiceStartHeld = true;
            triggerHeld = true;
            practiceSetupEnteredAt = Time.unscaledTime;

            ClearEffects();
            LeaveOnlineRoomOnly();
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();
            if (isDesktop && !isCapturing)
                ResetDesktopFpsPose();

            if (!isDesktop)
            {
                probe.InitializePracticeTrackingOrigin();
                probe.SetPassthrough(true);
                view.backgroundColor = Color.clear;
            }

            BuildPracticeSetupPanel();
            PositionPracticeSetupPanel();
            practiceSetupRoot.gameObject.SetActive(true);
            BeginPracticePlacement();
        }

        private void EnterParryLesson()
        {
            EnterPracticePlacement();
            Vector3 head = stage.Root.InverseTransformPoint(view.transform.position);
            Vector3 forward = Vector3.ProjectOnPlane(stage.Root.InverseTransformDirection(view.transform.forward), Vector3.up);
            if (forward.sqrMagnitude < .001f) forward = Vector3.forward;
            SpawnPracticeDummy(new Vector3(head.x, 0f, head.z) + forward.normalized * 3.5f, head);
            RequestStartPracticeCombat();
            parryLesson = ParryLesson.Block;
        }

        private void BeginPracticeCombat()
        {
            selectedMode = ArenaMode.PveCampaign;
            pveMode = true;
            HideAllMenuRoots();
            ClearEffects();

            if (isDesktop && !isCapturing)
                LockFpsCursor(true);

            ResetMatchCounters(4, CurrentMaxShield);
            flowState = FlowState.Countdown;
            countdownRemaining = CountdownDuration;
            lastCountdownInt = 4;
            EnsureCountdownText();
            PositionCountdownInFrontOfPlayer();
            countdownText.gameObject.SetActive(true);
        }

        private void EnterOnlineRoomBrowse() => EnterOnlineRoomBrowse(false);

        private void EnterOnlineRoomBrowse(bool preserveRoomError)
        {
            if (directorMonitor && directorMonitor.IsActive)
                directorMonitor.ExitMonitor();
            selectedMode = ArenaMode.LanDuel;
            flowState = FlowState.OnlineRoomBrowse;
            pveMode = false;
            ClearEffects();
            ClearPveOpponents();
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();

            EnsureOnlineSync();
            if (lanSync.InRoom)
                lanSync.LeaveRoom();
            if (!preserveRoomError)
                lanSync.ClearRoomError();
            if (!isDesktop && probe)
                probe.ClearRoomAnchor();
            keypadCode = "";

            BuildOnlineRoomBrowseMenu();
            PositionMenuInFrontOfPlayer(roomBrowseRoot);
            roomBrowseRoot.gameObject.SetActive(true);
            RefreshOnlineRoomBrowseUI();
            lanSync.RequestRoomList();
            if (!preserveRoomError || string.IsNullOrEmpty(lanSync.RoomError))
                ShowCallout("请选择左侧房间或输入 4 位房间号加入", PracticeStage.Cyan, 3.0f);
        }

        private void EnterOnlineRoomWait()
        {
            selectedMode = ArenaMode.LanDuel;
            flowState = FlowState.OnlineRoomWait;
            pveMode = false;
            ClearEffects();
            ClearPveOpponents();
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);
            ResetDesktopCameraToMenu();

            BuildOnlineRoomWaitMenu();
            PositionMenuInFrontOfPlayer(roomWaitRoot);
            roomWaitRoot.gameObject.SetActive(true);
            RefreshOnlineRoomWaitUI();
            ShowCallout("等待 PC 云控台点击开始比赛...", PracticeStage.Gold, 3.0f);
        }

        private void LeaveOnlineRoomToBrowse()
        {
            if (lanSync != null && lanSync.InRoom)
                lanSync.LeaveRoom();
            ClearRemoteAvatars();
            EnterOnlineRoomBrowse();
        }

        private void BeginOnlineMatchCountdown(float serverCountdown)
        {
            selectedMode = ArenaMode.LanDuel;
            pveMode = false;
            HideAllMenuRoots();
            ClearEffects();
            ClearPveOpponents();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);

            ResetMatchCounters(onlineMaxPetals, EffectiveMaxShield);
            if (isDesktop)
            {
                desktopLanMode = true;
                PositionDesktopForOnlineTeam();
                LockFpsCursor(true);
            }
            else
            {
                probe.SetPassthrough(true);
                view.backgroundColor = Color.clear;
            }

            flowState = FlowState.Countdown;
            countdownRemaining = serverCountdown > 0.1f ? serverCountdown : CountdownDuration;
            lastCountdownInt = 99;
            EnsureCountdownText();
            PositionCountdownInFrontOfPlayer();
            countdownText.gameObject.SetActive(true);
            audioFx?.PlayDomainExpand();
        }

        private void BeginOnlineMatchPlaying()
        {
            selectedMode = ArenaMode.LanDuel;
            pveMode = false;
            HideAllMenuRoots();
            if (flowState != FlowState.Countdown)
            {
                ClearEffects();
                ClearPveOpponents();
                ResetMatchCounters(onlineMaxPetals, EffectiveMaxShield);
            }
            if (isDesktop && !desktopLanMode)
            {
                desktopLanMode = true;
                PositionDesktopForOnlineTeam();
                LockFpsCursor(true);
            }

            flowState = FlowState.Playing;
            started = true;
            audioFx?.PlayCountdown(true);
            SendHaptic(XRNode.LeftHand, 0.7f, 0.12f);
            SendHaptic(XRNode.RightHand, 0.7f, 0.12f);
            ShowCallout($"3v3 对战开始 · 先达 {onlineWinKo} 击倒获胜！", PracticeStage.Gold, 2.0f);
        }

        private void StartMatch(ArenaMode mode, string explicitPeerIp = null)
        {
            if (directorMonitor && directorMonitor.IsActive)
                directorMonitor.ExitMonitor();
            if (mode == ArenaMode.PveCampaign)
            {
                EnterPracticePlacement();
                return;
            }
            if (mode == ArenaMode.LanDuel)
            {
                if (!string.IsNullOrEmpty(explicitPeerIp))
                    EnsureOnlineSync(explicitPeerIp);
                EnterOnlineRoomBrowse();
                return;
            }

            selectedMode = ArenaMode.TargetDrill;
            pveMode = false;
            HideAllMenuRoots();
            ClearEffects();
            ClearPveOpponents();
            if (!isDesktop)
                probe.InitializePracticeTrackingOrigin();
            if (isDesktop && !isCapturing)
            {
                ResetDesktopFpsPose();
                LockFpsCursor(true);
            }
            ResetMatchCounters(4, CurrentMaxShield);
            foreach (PracticeTarget t in stage.Targets)
                t.Reset();

            flowState = FlowState.Countdown;
            countdownRemaining = CountdownDuration;
            lastCountdownInt = 4;
            EnsureCountdownText();
            PositionCountdownInFrontOfPlayer();
            countdownText.gameObject.SetActive(true);
        }

        private void ResetMatchCounters(int startPetals, int startShield)
        {
            shots = 0;
            hits = 0;
            score = 0;
            chain = 0;
            maxChain = 0;
            parryCount = 0;
            ultUsedCount = 0;
            timesDamaged = 0;
            lastTeamSave = null;
            pveKoCount = 0;
            spawnCounter = 0;
            roundTime = 0f;
            ultMeter = 0f;
            overclockUntil = float.NegativeInfinity;
            localPetals = startPetals;
            wasLocalAlive = true;
            spawnInvulnUntil = float.NegativeInfinity;
            shieldHp = startShield;
            shieldBrokenAt = float.NegativeInfinity;
            nextEnemyAttackAt = stageTime + 3.0f;
            nextPowerUpAt = stageTime + 9.0f;
            started = false;
            matchWon = matchDraw = false;
            matchReason = "";
        }

        private void UpdateFlow(float deltaTime)
        {
            if (IsMenuHoverState)
            {
                AnimateSpatialButtons();
                return;
            }

            if (flowState == FlowState.Countdown)
            {
                countdownRemaining -= deltaTime;
                int sec = Mathf.CeilToInt(countdownRemaining);
                if (sec != lastCountdownInt && sec > 0)
                {
                    lastCountdownInt = sec;
                    countdownText.text = $"{sec}";
                    countdownText.color = sec == 1 ? PracticeStage.Gold : PracticeStage.Cyan;
                    audioFx?.PlayCountdown(false);
                    SendHaptic(XRNode.LeftHand, 0.35f, 0.06f);
                    SendHaptic(XRNode.RightHand, 0.35f, 0.06f);
                }

                float frac = Mathf.Max(0f, countdownRemaining - Mathf.Floor(countdownRemaining));
                countdownText.transform.localScale = Vector3.one * (0.85f + frac * 0.45f);

                // For offline modes, locally transition to Playing at 0; Online waits for server PLAYING
                if (countdownRemaining <= 0f && selectedMode != ArenaMode.LanDuel)
                {
                    countdownText.gameObject.SetActive(false);
                    flowState = FlowState.Playing;
                    started = true;
                    audioFx?.PlayCountdown(true);
                    SendHaptic(XRNode.LeftHand, 0.7f, 0.12f);
                    SendHaptic(XRNode.RightHand, 0.7f, 0.12f);
                    if (parryLesson != ParryLesson.Off)
                        ShowCallout(LessonHint, PracticeStage.ShieldBlue, 2.5f);
                    else if (selectedMode == ArenaMode.PveCampaign)
                        ShowCallout($"训练开始 · 共 {PlacedDummyCount} 名假人（{PracticeDifficultyName}）！", PracticeStage.Gold, 2.0f);
                    else
                        ShowCallout("标靶训练 · 开始！", PracticeStage.Cyan, 1.4f);
                }
                return;
            }

            // FlowState.Playing -> check offline match end conditions (Online is server-authoritative)
            if (selectedMode == ArenaMode.TargetDrill && roundTime >= CurrentRoundLimit)
            {
                EnterSummary(score >= 1500, "时间到");
            }
            else if (selectedMode == ArenaMode.PveCampaign && roundTime >= CurrentRoundLimit)
            {
                EnterSummary(false, "训练时间结束");
            }
        }

        private void EnterSummary(bool won, string reason, bool draw = false)
        {
            if (flowState == FlowState.Summary)
                return;
            flowState = FlowState.Summary;
            matchWon = won;
            matchDraw = draw;
            matchReason = reason;
            ClearEffects();
            ClearPveOpponents();
            HideAllMenuRoots();
            foreach (PracticeTarget t in stage.Targets)
                t.Body.gameObject.SetActive(false);

            desktopLanMode = false;
            if (isDesktop)
            {
                LockFpsCursor(false);
                if (!isCapturing)
                    ResetDesktopCameraToMenu();
            }

            if (draw) audioFx?.PlayDraw();
            else if (won) audioFx?.PlayVictory();
            else audioFx?.PlayDefeat();
            SendHaptic(XRNode.LeftHand, 0.7f, 0.16f);
            SendHaptic(XRNode.RightHand, 0.7f, 0.16f);

            if (selectedMode == ArenaMode.LanDuel && lanSync?.CurrentRoom != null) { ShowCrewReceipt(); return; }
            BuildSummaryPanel();
            RebuildSummaryButtons();
            PositionMenuInFrontOfPlayer(summaryRoot);
            summaryRoot.gameObject.SetActive(true);
            UpdateSummaryText();
        }

        private void UpdateSummaryText()
        {
            float acc = shots > 0 ? (hits * 100f / shots) : 0f;
            string grade = (matchWon && score >= 3200) ? "S"
                : (matchWon && score >= 1800) ? "A"
                : score >= 1000 ? "B" : "C";
            Color gradeColor = grade == "S" ? PracticeStage.Gold
                : grade == "A" ? PracticeStage.Cyan
                : grade == "B" ? PracticeStage.Amber : PracticeStage.Crimson;

            summaryTitle.text = matchDraw ? $"平局 · DRAW\n{matchReason}" : matchWon ? $"胜利 · {matchReason}" : $"对局结束 · {matchReason}";
            summaryTitle.color = matchDraw || matchWon ? PracticeStage.Titanium : PracticeStage.Crimson;
            if (AuthoritativeCombat && ShowOnlineSummaryStats())
                return;
            summaryGrade.text = $"综合评级  {grade}";
            summaryGrade.color = gradeColor;
            summaryBody.text =
                $"总积分：{score} 分    ·    击倒：{pveKoCount}\n" +
                $"命中率：{acc:0}% ({hits}/{shots})    ·    最高连击：×{maxChain}\n" +
                $"完美弹反：{parryCount}    ·    大招次数：{ultUsedCount}    ·    流派：{BuildDisplayName}";
        }

        private bool TryHitSpatialButton(Ray ray, float travel, float radius)
        {
            if (!IsShootableMenuState)
                return false;

            float nearest = travel;
            float bestCenterDistSq = float.MaxValue;
            SpatialButton best = null;
            FindHitButtonInList(spatialButtons, ray, radius, ref nearest, ref bestCenterDistSq, ref best);
            FindHitButtonInList(dynamicRoomButtons, ray, radius, ref nearest, ref bestCenterDistSq, ref best);
            FindHitButtonInList(summaryButtons, ray, radius, ref nearest, ref bestCenterDistSq, ref best);
            if (best == null)
                return false;

            ActivateButton(best, ray.GetPoint(nearest));
            return true;
        }

        private void FindHitButtonInList(List<SpatialButton> buttons, Ray ray, float radius, ref float nearest, ref float bestCenterDistSq, ref SpatialButton best)
        {
            float pad = Mathf.Min(radius, 0.01f);
            for (int i = 0; i < buttons.Count; i++)
            {
                SpatialButton btn = buttons[i];
                if (!btn.Body || !btn.Body.gameObject.activeInHierarchy)
                    continue;
                var halfExtents = btn.HalfExtents + Vector3.one * pad;
                if (ArenaSpace.IntersectLocalBox(ray, stage.Root, btn.Body, halfExtents, nearest, out float d))
                {
                    Vector3 hitWorld = stage.Root.TransformPoint(ray.GetPoint(d));
                    float centerDistSq = (hitWorld - btn.Body.position).sqrMagnitude;
                    if (IsBetterButtonHit(d, centerDistSq, nearest, bestCenterDistSq, best))
                    {
                        nearest = d;
                        bestCenterDistSq = centerDistSq;
                        best = btn;
                    }
                }
            }
        }

        internal static bool IsBetterButtonHit(float d, float centerDistSq, float nearest, float bestCenterDistSq, SpatialButton best)
        {
            if (best == null)
                return true;
            if (Mathf.Abs(d - nearest) < 0.005f)
                return centerDistSq < bestCenterDistSq;
            return d < nearest;
        }

        private void BuildTitleMenu()
        {
            if (titleRoot)
                return;
            titleRoot = new GameObject("HADO Title").transform;
            titleRoot.SetParent(stage.Root, false);

            var board = Sheet(titleRoot, "Title console");
            board.Panel(-.02f, 1.92f, 2.57f, 3.12f, 1.13f, .14f, N2, Grey);
            board.Panel(0, .76f, 2.49f, isDesktop ? .92f : 1.66f, .17f, .035f, Night, N2);
            Seal(board);
            BuildOrbitalDisplay(titleRoot, new Vector3(.88f, 1.93f, 2.26f), .45f, true);
            PhaseType(titleRoot, "PicoArena", -1.36f, 1.99f, 2.50f, .43f, Chalk, true);
            PhaseType(titleRoot, "混合现实竞技场", -1.34f, 1.66f, 2.50f, .15f, Wave, true);
            spatialButtons.Add(CreateLaneButton(titleRoot, "开始游戏", new Vector3(0, 1.10f, 2.32f),
                1.74f, .38f, .23f, Wave, BDeep, EnterModeSelect));
            PhaseType(titleRoot, isDesktop ? "鼠标左键确认" : "瞄准按钮 · 扣动右手扳机",
                0, .76f, 2.42f, .115f, Grey);
        }

        private void BuildOrbitalDisplay(Transform parent, Vector3 center, float radius, bool crossed)
        {
            var metal = Sheet(parent, "Orbital display");
            metal.Orbit(center, Quaternion.Euler(18f, -30f, 12f), radius, radius * .057f, Chalk);
            if (crossed)
                metal.Orbit(center, Quaternion.Euler(58f, 18f, -30f), radius * .91f, radius * .047f, Ember);
            metal.Crystal(center, radius, Wave);
            Seal(metal);
        }

        private readonly SpatialButton[] buildButtons = new SpatialButton[3];

        private TextMesh buildRate, buildSpeed, buildDamage, buildShield;

        private void RefreshBuildButtons()
        {
            for (int i = 0; i < buildButtons.Length; i++)
                if (buildButtons[i] != null)
                {
                    buildButtons[i].Selected = i == (int)currentBuild;
                    buildButtons[i].Label.color = buildButtons[i].Selected ? Lime : Chalk;
                }

            if (!buildRate) return;
            buildRate.text = $"{1f / BaseShotInterval((int)currentBuild):0.0} 发/秒";
            buildSpeed.text = $"{BaseShotSpeed((int)currentBuild):0.#} 米/秒";
            buildDamage.text = $"{CurrentHitDamage(false)} / {CurrentHitDamage(true)}";
            buildShield.text = $"{CurrentMaxShield} 格";
        }

        private void BuildModeSelectMenu()
        {
            if (modeSelectRoot)
                return;
            modeSelectRoot = new GameObject("HADO Mode Select").transform;
            modeSelectRoot.SetParent(stage.Root, false);

            var board = Sheet(modeSelectRoot, "Mode console");
            board.Panel(0, 2.48f, 2.62f, 3.10f, .36f, .09f, Night, Grey);
            board.Panel(0, 1.02f, 2.63f, 3.12f, 1.20f, .08f, Night, N2);
            Seal(board);
            PhaseType(modeSelectRoot, "选择游戏模式", -1.44f, 2.48f, 2.57f, .215f, Chalk, true);
            BuildModeCard(-.79f, false, EnterPracticePlacement);
            BuildModeCard(.79f, true, EnterOnlineRoomBrowse);

            PhaseType(modeSelectRoot, "选择流派", -1.48f, 1.51f, 2.47f, .14f, Grey, true);
            buildButtons[0] = MenuLane("疾风 · 连射", -1.04f, 1.27f, .96f, .25f, Wave, () => CycleHadoBuild(0));
            buildButtons[1] = MenuLane("泰坦 · 重炮", 0, 1.27f, .96f, .25f, Lime, () => CycleHadoBuild(1));
            buildButtons[2] = MenuLane("铁壁 · 强盾", 1.04f, 1.27f, .96f, .25f, Violet, () => CycleHadoBuild(2));
            buildRate = BuildStat("普攻射速", -1.13f);
            buildSpeed = BuildStat("弹速", -.40f);
            buildDamage = BuildStat("伤害 · 普攻/蓄力", .41f);
            buildShield = BuildStat("护盾", 1.16f);
            RefreshBuildButtons();
            MenuLane("第一次弹反", -.79f, .54f, 1.46f, .255f, Grey, EnterParryLesson);
            MenuLane("导播监控台", .79f, .54f, 1.46f, .255f, Grey, EnterDirectorMonitor);
        }

        private TextMesh BuildStat(string label, float x)
        {
            PhaseType(modeSelectRoot, label, x, .99f, 2.46f, .092f, Grey);
            return PhaseType(modeSelectRoot, "", x, .81f, 2.46f, .145f, Chalk);
        }

        private SpatialButton MenuLane(string title, float x, float y, float width, float height, Color32 accent, Action click)
        {
            var button = CreateLaneButton(modeSelectRoot, title, new Vector3(x, y, 2.42f),
                width, height, height * .68f, accent, N2, click);
            spatialButtons.Add(button);
            return button;
        }

        private void BuildModeCard(float x, bool match, Action click)
        {
            var accent = match ? Ember : Wave;
            var card = CreateLaneButton(modeSelectRoot, match ? "联机对战" : "单人训练",
                new Vector3(x, 1.99f, 2.42f), 1.52f, .65f, .22f, accent, match ? RDeep : BDeep, click);
            spatialButtons.Add(card);
            card.Label.transform.localPosition = new Vector3(-.15f, .075f, -.045f);
            card.Label.anchor = TextAnchor.MiddleLeft;
            card.Label.alignment = TextAlignment.Left;
            PhaseType(card.Body, match ? "3v3 · 加入房间" : "自由布阵", -.15f, -.13f, -.045f, .125f, accent, true);
            card.Body.localRotation = Quaternion.Euler(0f, x < 0f ? -7f : 7f, 0f);
            var emblem = new Vector3(-.44f, .015f, -.115f);
            if (match)
            {
                var rings = Sheet(card.Body, "Opposing teams");
                rings.Orbit(emblem + Vector3.left * .072f, Quaternion.Euler(15, -35, 0), .135f, .017f, Wave);
                rings.Orbit(emblem + Vector3.right * .072f, Quaternion.Euler(-15, 35, 0), .135f, .017f, Ember);
                Seal(rings);
            }
            else
                BuildOrbitalDisplay(card.Body, emblem, .155f, false);
        }

        private string PracticePlaceKey => isDesktop ? "X" : "左手 X";
        private string PracticeClearKey => isDesktop ? "C" : "左手 Y";
        private string PracticeStartKey => isDesktop ? "B" : "右手 B";
        private string PracticeAimHint => isDesktop ? "鼠标瞄准地面" : "右手向下瞄准地面";

        private void BuildPracticeSetupPanel()
        {
            if (practiceSetupRoot)
                return;
            practiceSetupRoot = new GameObject("HADO Practice Setup Side Panel").transform;
            practiceSetupRoot.SetParent(stage.Root, false);

            stage.TacticalPanel(practiceSetupRoot, new Vector3(0f, 1.38f, 0.08f), new Vector3(1.94f, 2.46f, 0.05f), stage.VrAccent);

            CreateWorldLabel(practiceSetupRoot, "单人训练 · 操控与配置", new Vector3(0f, 2.46f, 0.02f), 0.135f, PracticeStage.Cyan);

            practiceGuideLabel = CreateWorldLabel(practiceSetupRoot, "", new Vector3(0f, 2.08f, 0.02f), 0.078f, Color.white);
            practiceNoticeLabel = CreateWorldLabel(practiceSetupRoot, $"{PracticeAimHint} · 按{PracticePlaceKey}放置", new Vector3(0f, 1.72f, 0.02f), 0.080f, PracticeStage.Amber);

            // AI HP Configuration row
            practiceHpLabel = CreateWorldLabel(practiceSetupRoot, "AI 假人血量：4 格", new Vector3(0f, 1.48f, 0.02f), 0.098f, PracticeStage.Gold);
            practiceSetupButtons.Add(CreateSpatialButton(practiceSetupRoot, "血量 -", new Vector3(-0.38f, 1.28f, 0f), 0.145f,
                PracticeStage.Crimson, () => AdjustPracticeDummyHp(-1)));
            practiceSetupButtons.Add(CreateSpatialButton(practiceSetupRoot, "血量 +", new Vector3(0.38f, 1.28f, 0f), 0.145f,
                PracticeStage.Cyan, () => AdjustPracticeDummyHp(1)));

            // AI Difficulty Configuration row
            practiceDiffLabel = CreateWorldLabel(practiceSetupRoot, "AI 难度：普通", new Vector3(0f, 1.07f, 0.02f), 0.088f, PracticeStage.Amber);
            practiceEasyBtn = CreateSpatialButton(practiceSetupRoot, "简单", new Vector3(-0.48f, 0.88f, 0f), 0.14f,
                PracticeStage.Cyan, () => SetPracticeDifficulty(PracticeDifficulty.Easy));
            practiceNormalBtn = CreateSpatialButton(practiceSetupRoot, "普通", new Vector3(0f, 0.88f, 0f), 0.14f,
                PracticeStage.Gold, () => SetPracticeDifficulty(PracticeDifficulty.Normal));
            practiceHardBtn = CreateSpatialButton(practiceSetupRoot, "困难", new Vector3(0.48f, 0.88f, 0f), 0.14f,
                PracticeStage.Crimson, () => SetPracticeDifficulty(PracticeDifficulty.Hard));
            practiceSetupButtons.Add(practiceEasyBtn);
            practiceSetupButtons.Add(practiceNormalBtn);
            practiceSetupButtons.Add(practiceHardBtn);

            // Extra Placement Distance row (0 / 2 / 4 / 6 m)
            practiceDistLabel = CreateWorldLabel(practiceSetupRoot, "摆位加距：+0 米（0/2/4/6米）", new Vector3(-0.24f, 0.62f, 0.02f), 0.082f, PracticeStage.Cyan);
            practiceDistBtn = CreateSpatialButton(practiceSetupRoot, "摆位加距\n+0 米", new Vector3(0.50f, 0.62f, 0f), 0.145f,
                PracticeStage.Cyan, CyclePracticeExtraDistance);
            practiceSetupButtons.Add(practiceDistBtn);

            // Bottom Action Row
            practiceSetupButtons.Add(CreateSpatialButton(practiceSetupRoot, $"清空假人\n({PracticeClearKey})", new Vector3(-0.58f, 0.34f, 0f), 0.145f,
                PracticeStage.Amber, ClearPlacedPracticeDummies));
            practiceSetupButtons.Add(CreateSpatialButton(practiceSetupRoot, $"开始训练\n({PracticeStartKey})", new Vector3(0f, 0.34f, 0f), 0.175f,
                PracticeStage.Gold, RequestStartPracticeCombat));
            practiceSetupButtons.Add(CreateSpatialButton(practiceSetupRoot, "返回菜单", new Vector3(0.58f, 0.34f, 0f), 0.145f,
                PracticeStage.Cyan, EnterModeSelect));

            RefreshPracticeSetupPanel();
        }

        private void RefreshPracticeSetupPanel()
        {
            if (!practiceSetupRoot)
                return;

            if (practiceGuideLabel)
            {
                practiceGuideLabel.text =
                    (isDesktop ? "【键鼠操作】\n" : "【手柄操作】\n") +
                    $"{PracticePlaceKey}：瞄准地面放置假人（已放 {PlacedDummyCount}/{MaxPracticeDummies}）\n" +
                    $"{PracticeClearKey}：清空全部已放置假人\n" +
                    $"{PracticeStartKey}：开始倒计时训练\n" +
                    (isDesktop ? "左键点选 · 按住右键转动视角" : "左手扳机：能量护盾 · 右手扳机：点选按钮/射击");
            }

            if (practiceHpLabel)
                practiceHpLabel.text = $"AI 假人血量：{practiceDummyHp} 格（1~8格）";

            if (practiceDiffLabel)
                practiceDiffLabel.text = $"AI 难度：{PracticeDifficultyName}（{PracticeDifficultyDesc}）";

            if (practiceDistLabel)
                practiceDistLabel.text = $"摆位加距：+{practiceExtraDistance} 米（0/2/4/6米）";
            if (practiceDistBtn != null && practiceDistBtn.Label)
                practiceDistBtn.Label.text = $"摆位加距\n+{practiceExtraDistance} 米";

            UpdateDifficultyButtonLabel(practiceEasyBtn, PracticeDifficulty.Easy, "简单");
            UpdateDifficultyButtonLabel(practiceNormalBtn, PracticeDifficulty.Normal, "普通");
            UpdateDifficultyButtonLabel(practiceHardBtn, PracticeDifficulty.Hard, "困难");
        }

        private void UpdateDifficultyButtonLabel(SpatialButton btn, PracticeDifficulty diff, string title)
        {
            if (btn == null || !btn.Label)
                return;
            bool selected = practiceDifficulty == diff;
            btn.Selected = selected;
            btn.Label.text = selected ? $"★ {title}" : title;
            btn.Label.color = selected ? Lime : Chalk;
        }

        private void BuildDirectorPanel()
        {
            if (directorPanelRoot)
                return;
            directorPanelRoot = new GameObject("PICO Director Monitor").transform;
            directorPanelRoot.SetParent(stage.Root, false);

            CreateWorldLabel(directorPanelRoot, "导播监控台", new Vector3(0f, 2.28f, 2.48f), 0.20f, PracticeStage.Cyan);
            directorConnectionLabel = CreateWorldLabel(directorPanelRoot, "", new Vector3(0f, 2.02f, 2.48f), 0.095f, PracticeStage.Amber);
            directorMatchLabel = CreateWorldLabel(directorPanelRoot, "", new Vector3(0f, 1.79f, 2.48f), 0.11f, Color.white);

            for (int i = 0; i < directorRoomButtons.Length; i++)
            {
                int index = i;
                float x = i % 2 == 0 ? -0.49f : 0.49f;
                float y = i < 2 ? 1.50f : 1.20f;
                SpatialButton button = CreateSpatialButton(directorPanelRoot, "监看房间", new Vector3(x, y, 2.45f), 0.31f,
                    PracticeStage.Cyan, () =>
                    {
                        if (directorMonitor.HasRecentRoomList)
                            directorMonitor.SelectRoom(directorRoomCodes[index]);
                    });
                directorRoomButtons[i] = button;
                spatialButtons.Add(button);
            }

            directorWebButton = CreateSpatialButton(directorPanelRoot, "打开网页导播台", new Vector3(-0.49f, 0.87f, 2.45f), 0.35f,
                PracticeStage.Cyan, directorMonitor.OpenWebDashboard);
            spatialButtons.Add(directorWebButton);
            AddSpatialButton(directorPanelRoot, "返回菜单", new Vector3(0.49f, 0.87f, 2.45f), 0.35f,
                PracticeStage.Amber, EnterModeSelect);
        }

        private void RefreshDirectorPanel()
        {
            if (Time.unscaledTime < nextDirectorPanelRefreshAt)
                return;
            nextDirectorPanelRefreshAt = Time.unscaledTime + 0.25f;

            string address = directorMonitor.ServerAddress;
            bool connected = directorMonitor.HasRecentRoomList;
            directorConnectionLabel.text = connected ? $"服务器 {address}  ·  {directorMonitor.Rooms.Count} 个房间"
                : !string.IsNullOrEmpty(lanSync?.VersionNotice) ? lanSync.VersionNotice
                : string.IsNullOrEmpty(address) ? "正在搜索局域网服务器…" : $"正在连接 {address}…";
            directorConnectionLabel.color = connected ? PracticeStage.Cyan : PracticeStage.Amber;
            directorWebButton.Body.gameObject.SetActive(!string.IsNullOrEmpty(address));

            SpectatorStateDto snapshot = directorMonitor.Snapshot;
            if (!connected)
                directorMatchLabel.text = "连接后可选择房间";
            else if (directorMonitor.Rooms.Count == 0)
                directorMatchLabel.text = "暂无房间 · 可在网页导播台建房";
            else if (snapshot == null || !string.IsNullOrEmpty(snapshot.error))
                directorMatchLabel.text = $"正在读取房间 #{directorMonitor.CurrentRoomCode}…";
            else
                directorMatchLabel.text = $"房间 #{snapshot.code}  ·  蓝 {snapshot.blueScore} : {snapshot.redScore} 红  ·  {Mathf.CeilToInt(snapshot.timeLeft)} 秒";

            for (int i = 0; i < directorRoomButtons.Length; i++)
            {
                SpatialButton button = directorRoomButtons[i];
                MonitorRoomEntryDto room = connected && i < directorMonitor.Rooms.Count ? directorMonitor.Rooms[i] : null;
                directorRoomCodes[i] = room?.code;
                button.Body.gameObject.SetActive(room != null);
                if (room != null)
                {
                    bool selected = room.code == directorMonitor.CurrentRoomCode;
                    button.Label.text = $"{(selected ? "★ " : "")}#{room.code}  {room.count}/{room.max}";
                    button.Label.color = selected ? Lime : Chalk;
                }
            }
        }

        private void BuildOnlineRoomBrowseMenu()
        {
            if (roomBrowseRoot)
                return;
            roomBrowseRoot = new GameObject("HADO Room Browse").transform;
            roomBrowseRoot.SetParent(stage.Root, false);

            stage.TacticalPanel(roomBrowseRoot, new Vector3(0f, 2.33f, 2.67f), new Vector3(2.96f, 0.57f, 0.047f), stage.VrAccent);
            CreateWorldLabel(roomBrowseRoot, "联机 3v3 房间大厅", new Vector3(0f, 2.48f, 2.60f), 0.20f, PracticeStage.Cyan);
            roomBrowseStatus = CreateWorldLabel(roomBrowseRoot, "正在搜索局域网云控服务器...", new Vector3(0f, 2.22f, 2.60f), 0.098f, PracticeStage.Amber);

            roomCardsRoot = new GameObject("Room Cards").transform;
            roomCardsRoot.SetParent(roomBrowseRoot, false);

            // Right-side 0-9 Shootable Keypad for manual 4-digit Room Code entry
            CreateWorldLabel(roomBrowseRoot, "输入 4 位房间号", new Vector3(1.18f, 1.98f, 2.45f), 0.10f, PracticeStage.Gold);
            roomKeypadDisplay = CreateWorldLabel(roomBrowseRoot, "房间号：____", new Vector3(1.18f, 1.76f, 2.45f), 0.13f, PracticeStage.Cyan);

            string[] digits = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "清空", "0", "加入" };
            for (int i = 0; i < digits.Length; i++)
            {
                int col = i % 3;
                int row = i / 3;
                float x = 0.80f + col * 0.39f;
                float y = 1.54f - row * 0.25f;
                string key = digits[i];
                Color tint = key == "加入" ? PracticeStage.Gold : (key == "清空" ? PracticeStage.Crimson : PracticeStage.Cyan);
                AddSpatialButton(roomBrowseRoot, key, new Vector3(x, y, 2.42f), 0.125f, tint, () => OnKeypadShoot(key));
            }

            AddSpatialButton(roomBrowseRoot, "刷新列表", new Vector3(-1.35f, 0.62f, 2.42f), 0.20f, PracticeStage.Cyan,
                () => { lanSync?.ClearRoomError(); lanSync?.RequestRoomList(); RefreshOnlineRoomBrowseUI(); });
            AddSpatialButton(roomBrowseRoot, "返回", new Vector3(-0.62f, 0.62f, 2.42f), 0.20f, PracticeStage.Amber,
                EnterModeSelect);
        }

        private void OnKeypadShoot(string key)
        {
            if (key == "清空")
            {
                keypadCode = "";
                lanSync?.ClearRoomError();
                RefreshOnlineRoomBrowseUI();
            }
            else if (key == "加入")
            {
                if (keypadCode.Length == 4 && lanSync != null)
                {
                    lanSync.ClearRoomError();
                    lanSync.JoinRoom(keypadCode);
                    RefreshOnlineRoomBrowseUI();
                    ShowCallout($"正在加入房间 #{keypadCode}...", PracticeStage.Gold, 2.0f);
                }
                else
                {
                    ShowCallout("请先输入 4 位房间号", PracticeStage.Crimson, 1.2f);
                }
            }
            else if (keypadCode.Length < 4)
            {
                keypadCode += key;
            }
            UpdateKeypadLabel();
        }

        private void UpdateKeypadLabel()
        {
            if (!roomKeypadDisplay)
                return;
            string padded = keypadCode.PadRight(4, '_');
            roomKeypadDisplay.text = $"房间号：{padded}";
            roomKeypadDisplay.color = keypadCode.Length == 4 ? PracticeStage.Gold : PracticeStage.Cyan;
        }

        private void RefreshOnlineRoomBrowseUI()
        {
            if (!roomBrowseRoot)
                return;

            if (roomBrowseStatus)
            {
                if (!string.IsNullOrEmpty(lanSync?.VersionNotice))
                {
                    roomBrowseStatus.text = lanSync.VersionNotice;
                    roomBrowseStatus.color = PracticeStage.Amber;
                }
                else if (lanSync != null && !string.IsNullOrEmpty(lanSync.RoomError))
                {
                    roomBrowseStatus.text = $"加入失败：{lanSync.RoomError}";
                    roomBrowseStatus.color = PracticeStage.Crimson;
                }
                else
                {
                    roomBrowseStatus.text = lanSync != null && lanSync.HasServer
                        ? $"云控服务器在线 ({lanSync.RemoteLabel}) · 共 {lanSync.DiscoveredRooms.Count} 个房间"
                        : "正在搜索局域网云控服务器 (:47911)...";
                    roomBrowseStatus.color = lanSync != null && lanSync.HasServer ? PracticeStage.Cyan : PracticeStage.Amber;
                }
            }
            UpdateKeypadLabel();

            // Rebuild dynamic room cards on left side
            for (int i = 0; i < dynamicRoomButtons.Count; i++)
                if (dynamicRoomButtons[i].Body) Destroy(dynamicRoomButtons[i].Body.gameObject);
            dynamicRoomButtons.Clear();

            if (!string.IsNullOrEmpty(lanSync?.VersionNotice))
                return;
            if (lanSync == null || lanSync.DiscoveredRooms.Count == 0)
            {
                AddDynamicRoomButton(roomCardsRoot, "暂无开放房间\n请在PC云控台创建", new Vector3(-0.98f, 1.50f, 2.45f), 0.36f,
                    PracticeStage.Amber, () => lanSync?.RequestRoomList());
                return;
            }

            int shown = Mathf.Min(4, lanSync.DiscoveredRooms.Count);
            for (int i = 0; i < shown; i++)
            {
                RoomSummaryDto r = lanSync.DiscoveredRooms[i];
                string code = r.code;
                float y = 2.04f - i * 0.34f;
                string stateCn = r.state == "WAITING" ? "等待中"
                    : r.state == "PLAYING" ? "对战中"
                    : r.state == "PAUSED" ? "已暂停"
                    : r.state == "COUNTDOWN" ? "倒计时" : "已结束";
                string label = $"房间 #{r.code}  ·  {r.count}/{r.max}人\n血量{r.maxPetals} · {r.duration}秒 · {stateCn}";
                Color tint = r.state == "WAITING" ? PracticeStage.Cyan : PracticeStage.Gold;
                AddDynamicRoomButton(roomCardsRoot, label, new Vector3(-0.98f, y, 2.45f), 0.20f, tint,
                    () =>
                    {
                        lanSync.ClearRoomError();
                        lanSync.JoinRoom(code);
                        ShowCallout($"正在加入房间 #{code}...", PracticeStage.Gold, 2.0f);
                    });
            }
        }

        private void BuildOnlineRoomWaitMenu()
        {
            if (roomWaitRoot)
                return;
            roomWaitRoot = new GameObject("HADO Room Wait").transform;
            roomWaitRoot.SetParent(stage.Root, false);
            if (!isDesktop)
            {
                alignmentTarget = stage.CreateCrystalVisual(stage.Root, new Vector3(0f, 1.15f, 1.1f),
                    Vector3.one * 0.14f, stage.ShieldEdge);
                CreateWorldLabel(alignmentTarget.transform, "对齐校准靶", Vector3.up * 2.2f, 0.28f, PracticeStage.Cyan);
                alignmentTarget.SetActive(false);
            }

            BuildCrewBoard(roomWaitRoot);

            if (!isDesktop)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                AddSpatialButton(roomWaitRoot, "扫场 / 结束扫场", new Vector3(-1.05f, 0.34f, 2.42f), 0.24f,
                    PracticeStage.Cyan, ToggleSidelineRoomScan);
#endif
                SpatialButton anchorBtn = CreateSpatialButton(roomWaitRoot, "重扫离线标定码", new Vector3(0f, 0.34f, 2.42f), 0.24f,
                    PracticeStage.Cyan, () =>
                    {
                        string curAnchor = lanSync?.CurrentRoom?.anchorId ?? "";
                        int targetId = ArenaMarkerAligner.TryParseMarkerAnchorId(curAnchor, out int parsed) ? parsed : -1;
                        probe.RescanOfflineMarker(targetId);
                        ShowCallout(
                            targetId >= 0
                                ? $"请看向实体标定码 #{targetId} 完成离线对齐..."
                                : "请看向地面/墙面 ArUco 标定码完成离线对齐...",
                            PracticeStage.Cyan, 2.8f);
                        RefreshOnlineRoomWaitUI();
                    });
                spatialButtons.Add(anchorBtn);
                roomAnchorButton = anchorBtn.Body;
            }
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void ToggleSidelineRoomScan()
        {
            RoomStateDto room = lanSync?.CurrentRoom;
            if (room == null || room.state != "WAITING" || !view || !view.transform.parent ||
                !isReady || string.IsNullOrEmpty(lanSync.ServerIp))
            {
                ShowCallout("请完成场地定位并留在联机等待室。", PracticeStage.Gold, 3f);
                return;
            }

            ArenaRoomScan scan = GetComponent<ArenaRoomScan>();
            if (!scan) scan = gameObject.AddComponent<ArenaRoomScan>();
            string roomCode = room.code;
            string anchor = room.anchorId;
            string url = $"http://{lanSync.ServerIp}:{lanSync.ServerHttpPort}/api/rooms/{roomCode}/sideline-scan";
            scan.Toggle(url, lanSync.LocalId, view.transform, stage.Root,
                () => flowState == FlowState.OnlineRoomWait && lanSync?.CurrentRoom?.code == roomCode &&
                      lanSync.CurrentRoom.anchorId == anchor && lanSync.CurrentRoom.state == "WAITING",
                message => ShowCallout(message, PracticeStage.Cyan, 4f));
        }
#endif

        private void RefreshOnlineRoomWaitUI()
        {
            if (!roomWaitRoot || lanSync == null || lanSync.CurrentRoom == null)
                return;
            RoomStateDto r = lanSync.CurrentRoom;
            RoomRulesDto rules = r.rules ?? new RoomRulesDto();

            bool hasRoomAnchor = !string.IsNullOrEmpty(r.anchorId);
            bool isManual = ArenaProbe.IsManualAnchor(r.anchorId);
            bool isMarkerAnchor = ArenaMarkerAligner.TryParseMarkerAnchorId(r.anchorId, out int roomMarkerId);
            bool isLbeOrigin = ArenaMarkerAligner.IsLbeOriginAnchorId(r.anchorId)
                || (!isDesktop && probe.IsLbeOriginMode);

            if (alignmentTarget)
            {
                bool showAlign = !isDesktop && !isManual && flowState == FlowState.OnlineRoomWait && probe.SharedAnchorLocated;
                if (alignmentTarget.activeSelf != showAlign)
                    alignmentTarget.SetActive(showAlign);
            }
            if (roomAnchorButton)
            {
                bool showAnchorBtn = !isDesktop && !isLbeOrigin && !isManual;
                if (roomAnchorButton.gameObject.activeSelf != showAnchorBtn)
                    roomAnchorButton.gameObject.SetActive(showAnchorBtn);
            }
            string anchorStatus;
            Color rulesColor = PracticeStage.Amber;
            if (!string.IsNullOrEmpty(lanSync.RoomError))
            {
                anchorStatus = $"提示：{lanSync.RoomError}";
                rulesColor = PracticeStage.Crimson;
            }
            else if (isLbeOrigin)
            {
                bool lbeReady = !isDesktop && probe.IsLbeOriginMode && probe.SharedAnchorLocated;
                anchorStatus = isDesktop
                    ? "大空间直连 · 等待头显加载同一份场馆地图"
                    : lbeReady
                        ? "大空间直连 · 已锁定系统原点 (0,0,0) · 等待开赛"
                        : "大空间直连 · 请在 PICO 系统中启用同一份场馆地图";
                rulesColor = lbeReady ? PracticeStage.Cyan : PracticeStage.Gold;
            }
            else if (isDesktop)
            {
                anchorStatus = isMarkerAnchor
                    ? $"离线标定码 #{roomMarkerId}：已设定（免外网）· 等待 PC 云控台点击开始比赛..."
                    : (hasRoomAnchor
                        ? "共享场地锚点：已发布 · 等待 PC 云控台点击开始比赛..."
                        : "离线标定码：待头显扫码或裁判指定 · 等待 PC 云控台点击开始比赛...");
            }
            else if (isManual)
            {
                Vector2 measured = probe.MeasuredCourtSize;
                RoomPlayerDto self = System.Array.Find(r.players ?? System.Array.Empty<RoomPlayerDto>(), p => p != null && p.id == lanSync.LocalId);
                bool mismatch = probe.SharedAnchorLocated && r.courtWidth > 0f &&
                    (Mathf.Abs(measured.x - r.courtWidth) > ArenaSpace.CourtSizeTolerance
                    || Mathf.Abs(measured.y - r.courtLength) > ArenaSpace.CourtSizeTolerance);
                anchorStatus = mismatch ? "四角尺寸与房间不符 · 短按右手 A 重新测量同一组角标"
                    : self != null && self.located && probe.SharedAnchorLocated
                        ? $"四点定位完成 · {r.courtWidth:F2} × {r.courtLength:F2} 米 · 等待开赛"
                        : probe.SharedAnchorStatus;
                rulesColor = self != null && self.located && !mismatch ? PracticeStage.Cyan : PracticeStage.Gold;
            }
            else if (probe.SharedAnchorLocated)
            {
                int lockedId = probe.LockedMarkerId;
                anchorStatus = lockedId >= 0
                    ? $"离线标定码 #{lockedId}：已精准对齐（免外网）· 请核对地面校准靶 · 等待开赛..."
                    : "共享场地锚点：已同步定位 · 等待 PC 云控台点击开始比赛...";
                rulesColor = PracticeStage.Cyan;
            }
            else if (!string.IsNullOrEmpty(probe.SharedAnchorStatus))
            {
                anchorStatus = $"同场校准：{probe.SharedAnchorStatus}";
                rulesColor = PracticeStage.Gold;
            }
            else if (isMarkerAnchor)
            {
                anchorStatus = $"离线标定码 #{roomMarkerId}：请低头看向场地实体标定码（免外网/免AppID）";
                rulesColor = PracticeStage.Gold;
            }
            else if (hasRoomAnchor)
            {
                anchorStatus = "共享场地锚点：已发布 · 正在同步定位...";
            }
            else
            {
                anchorStatus = "离线同场校准：请直接看向地面 ArUco 标定码（免外网），扫一眼即自动对齐";
                rulesColor = PracticeStage.Gold;
            }

            RefreshCrewBoard(r, anchorStatus);
        }

        private void BuildSummaryPanel()
        {
            if (summaryRoot)
                return;
            summaryRoot = new GameObject("HADO Summary").transform;
            summaryRoot.SetParent(stage.Root, false);

            stage.TacticalPanel(summaryRoot, new Vector3(0f, 1.72f, 2.65f), new Vector3(3.2f, 1.28f, 0.06f), stage.VrAccent);
            summaryTitle = CreateWorldLabel(summaryRoot, "胜利", new Vector3(0f, 2.15f, 2.58f), 0.19f, PracticeStage.Gold);
            summaryGrade = CreateWorldLabel(summaryRoot, "综合评级 S", new Vector3(0f, 1.82f, 2.58f), 0.20f, PracticeStage.Cyan);
            summaryBody = CreateWorldLabel(summaryRoot, "", new Vector3(0f, 1.42f, 2.58f), 0.10f, Color.white);
            summaryOnlineNote = CreateWorldLabel(summaryRoot, "", new Vector3(0f, 1.15f, 2.58f), 0.095f, PracticeStage.Amber);

            summaryButtonsRoot = new GameObject("Summary Buttons").transform;
            summaryButtonsRoot.SetParent(summaryRoot, false);
        }

        private void RebuildSummaryButtons()
        {
            for (int i = 0; i < summaryButtons.Count; i++)
                if (summaryButtons[i].Body) Destroy(summaryButtons[i].Body.gameObject);
            summaryButtons.Clear();

            if (!summaryButtonsRoot)
                return;

            if (summaryOnlineNote)
                summaryOnlineNote.text = selectedMode == ArenaMode.LanDuel ? "等待 PC 云控台重置房间" : "";

            if (selectedMode == ArenaMode.PveCampaign)
            {
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "原位再战", new Vector3(-1.05f, 0.86f, 2.40f), 0.32f,
                    PracticeStage.Cyan, () =>
                    {
                        if (HasSavedPracticeDummies) RetrySavedPracticeDummies();
                        else EnterPracticePlacement();
                    }));
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "重新布阵", new Vector3(0f, 0.86f, 2.40f), 0.32f,
                    PracticeStage.Gold, EnterPracticePlacement));
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "返回主菜单", new Vector3(1.05f, 0.86f, 2.40f), 0.32f,
                    PracticeStage.Amber, EnterModeSelect));
            }
            else if (selectedMode == ArenaMode.LanDuel)
            {
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "退出房间", new Vector3(-0.78f, 0.86f, 2.40f), 0.36f,
                    PracticeStage.Crimson, LeaveOnlineRoomToBrowse));
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "返回主菜单", new Vector3(0.78f, 0.86f, 2.40f), 0.36f,
                    PracticeStage.Amber, EnterModeSelect));
            }
            else
            {
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "再来一局", new Vector3(-0.78f, 0.86f, 2.40f), 0.36f,
                    PracticeStage.Cyan, () => StartMatch(selectedMode)));
                summaryButtons.Add(CreateSpatialButton(summaryButtonsRoot, "返回主菜单", new Vector3(0.78f, 0.86f, 2.40f), 0.36f,
                    PracticeStage.Amber, EnterModeSelect));
            }
        }

        private void EnsureCountdownText()
        {
            if (countdownText)
                return;
            countdownText = CreateWorldLabel(stage.Root, "3", new Vector3(0f, 1.65f, 2.2f), 0.45f, PracticeStage.Gold);
        }

        private SpatialButton AddSpatialButton(Transform parent, string text, Vector3 pos, float radius, Color tint, Action onHit)
        {
            var button = CreateSpatialButton(parent, text, pos, radius, tint, onHit);
            spatialButtons.Add(button);
            return button;
        }

        private void AddDynamicRoomButton(Transform parent, string text, Vector3 pos, float radius, Color tint, Action onHit)
        {
            dynamicRoomButtons.Add(CreateSpatialButton(parent, text, pos, radius, tint, onHit));
        }

        private SpatialButton CreateSpatialButton(Transform parent, string text, Vector3 pos, float radius, Color tint, Action onHit)
        {
            Color32 accent = tint == PracticeStage.Crimson ? Ember
                : tint == PracticeStage.Gold ? Lime : tint == PracticeStage.Amber ? Grey : Wave;
            Color32 fill = accent.Equals(Ember) ? RDeep : accent.Equals(Grey) ? Night : BDeep;
            float width = parent == roomCardsRoot ? 1.42f : radius * 2.15f;
            if (parent == practiceSetupRoot)
                return CreateLaneButton(parent, text, pos, Mathf.Min(.53f, radius * 3.25f),
                    radius * 1.22f, radius * .77f, accent, fill, onHit);
            return CreateLaneButton(parent, text, pos, width, radius * 1.08f, radius * .50f, accent, fill, onHit);
        }

        private void AnimateSpatialButtons()
        {
            float blend = Mathf.Clamp01(Time.unscaledDeltaTime * 16f);
            AnimateButtonList(spatialButtons, blend);
            AnimateButtonList(dynamicRoomButtons, blend);
            AnimateButtonList(summaryButtons, blend);
            AnimateButtonList(practiceSetupButtons, blend);
        }

        private void AnimateButtonList(List<SpatialButton> buttons, float blend)
        {
            foreach (SpatialButton button in buttons)
            {
                if (!button.Body || !button.Body.gameObject.activeInHierarchy)
                    continue;
                bool focused = button == hoveredButton;
                if (button.Focus.activeSelf != (focused || button.Selected))
                    button.Focus.SetActive(focused || button.Selected);
                button.FitLabel();
                Vector3 lifted = button.RestPosition + Vector3.back * (focused ? .052f : button.Selected ? .022f : 0f);
                button.Body.localPosition = Vector3.Lerp(button.Body.localPosition, lifted, blend);
                var target = Vector3.one * (focused ? 1.018f : 1f);
                button.Body.localScale = Vector3.Lerp(button.Body.localScale, target, blend);
            }
        }

        private static TextMesh CreateWorldLabel(Transform parent, string text, Vector3 pos, float size, Color color)
        {
            var go = new GameObject($"Lbl_{text}", typeof(TextMesh));
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var tm = go.GetComponent<TextMesh>();
            PracticeStage.ApplyUiFont(tm);
            tm.text = text;
            tm.color = color;
            tm.fontStyle = FontStyle.Bold;
            tm.fontSize = 84;
            tm.characterSize = size * 0.08f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            return tm;
        }

        internal sealed class SpatialButton
        {
            internal readonly Transform Body;
            internal readonly Vector3 RestPosition;
            internal readonly Vector3 HalfExtents;
            internal readonly GameObject Focus;
            internal bool Selected;
            private readonly Renderer textRenderer;
            private string fittedText;
            internal readonly Color Tint;
            internal readonly TextMesh Label;
            internal readonly Action OnHit;

            internal SpatialButton(Transform body, Vector2 size, Color tint, TextMesh label, Action onHit, GameObject focus)
            {
                Body = body;
                RestPosition = body ? body.localPosition : Vector3.zero;
                HalfExtents = new Vector3(size.x * .5f, size.y * .5f, .08f);
                Focus = focus;
                textRenderer = label ? label.GetComponent<Renderer>() : null;
                Tint = tint;
                Label = label;
                OnHit = onHit;
            }

            internal void FitLabel()
            {
                if (fittedText == Label.text) return;
                fittedText = Label.text;
                var size = textRenderer.localBounds.size;
                float scale = Mathf.Min(1f, HalfExtents.x * 1.70f / Mathf.Max(.001f, size.x));
                scale = Mathf.Min(scale, HalfExtents.y * 1.66f / Mathf.Max(.001f, size.y));
                Label.transform.localScale = Vector3.one * scale;
            }
        }
    }
}
