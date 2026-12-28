using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    public sealed partial class ArenaPractice
    {
        private const float FpsMoveSpeed = 3.4f;
        private const float FpsCrouchSpeed = 1.9f;
        private const float FpsJumpSpeed = 4.6f;
        private const float FpsGravity = -13.5f;
        private const float FpsStandHeight = 1.62f;
        private const float FpsCrouchHeight = 1.02f;

        private readonly Dictionary<string, RemoteAvatarSlot> remoteAvatars = new Dictionary<string, RemoteAvatarSlot>();
        private readonly List<string> staleAvatarIds = new List<string>();
        internal ArenaLanSync lanSync;
        private ArenaFpvCapture fpvCapture;
        private ArenaDirectorMonitor directorMonitor;
        private bool desktopLanMode;
        private bool AuthoritativeCombat => selectedMode == ArenaMode.LanDuel && lanSync != null &&
            lanSync.InRoom && lanSync.CurrentRoom?.combatVersion >= ArenaLanSync.CombatProtocolVersion;
        private int onlineBuild;
        private int onlineEffectiveShieldHp = 3;
        private float onlineShieldReadyAt;
        private string onlineShieldRoom;
        private uint onlineShieldRevision;
        private bool shieldRequested;
        private bool rightHandTracked;
        private Vector3 rightHandWorldPosition;
        private Quaternion rightHandWorldRotation;
        private readonly HashSet<string> resolvedOnlineOrbIds = new HashSet<string>();
        private readonly Queue<string> resolvedOnlineOrbOrder = new Queue<string>();
        private int localPetals = 4;
        private bool LocalPrismRed => selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom && lanSync.LocalTeam == 1;
        private string lastAppliedRoomState = "";
        private float lastRoomWaitUiRefreshAt = float.NegativeInfinity;
        private string cliMonitorRoomCode;
        private string cliMonitorScreenshotPath;
        private float cliQuitAfterSec = -1f;

        private bool IsOnlineTrafficLost => selectedMode == ArenaMode.LanDuel
            && lanSync != null
            && lanSync.HasRoomOrPendingJoin
            && (flowState == FlowState.Countdown || flowState == FlowState.Playing)
            && !lanSync.HasRoomTraffic;

        private bool MatchPaused => selectedMode == ArenaMode.LanDuel
            && lanSync != null
            && (lanSync.CurrentRoom?.state == "PAUSED" || IsOnlineTrafficLost);

        // Server-synced online 3v3 rules
        private int onlineMaxPetals = 4;
        internal int onlineShieldHp = 3;
        private float onlineDuration = 80f;
        private float onlineOrbSpeed = 16f;
        private int onlineWinKo = 5;

        // Desktop FPS player state (Blue side faces +Z, Red side faces -Z)
        private Vector3 fpsPos = new Vector3(0f, 0f, 3.35f);
        private float fpsVelY;
        private float fpsEyeHeight = FpsStandHeight;
        private float fpsYaw = 180f;
        private float fpsPitch = 2f;
        private bool fpsMouseLocked;

        private void InitLanIfRequested()
        {
            if (isCapturing)
                return;

            string[] args = Environment.GetCommandLineArgs();
            string serverIp = GetCliArg(args, "-arena-server") ?? GetCliArg(args, "-lan-peer") ?? GetCliArg(args, "-server");
            string portStr = GetCliArg(args, "-server-port");
            int serverPort = int.TryParse(portStr, out int p) ? p : ArenaLanSync.ServerUdpPort;
            string httpPortStr = GetCliArg(args, "-http-port");
            int httpPort = int.TryParse(httpPortStr, out int hp) && hp > 0 ? hp : ArenaLanSync.DefaultHttpPort;
            string roomCode = GetCliArg(args, "-room");
            string playerName = GetCliArg(args, "-name");
            string teamStr = GetCliArg(args, "-team");
            int team = int.TryParse(teamStr, out int t) && (t == 0 || t == 1) ? t : -1;
            bool monitorCli = Array.IndexOf(args, "-monitor") >= 0;
            bool forceOnline = !string.IsNullOrEmpty(serverIp) || !string.IsNullOrEmpty(roomCode) || Array.IndexOf(args, "-lan-pvp") >= 0;

            EnsureFpvCapture();
            EnsureOnlineSync(serverIp, serverPort, playerName, httpPort);

            if (monitorCli)
            {
                Application.runInBackground = true;
                cliMonitorRoomCode = roomCode;
                cliMonitorScreenshotPath = GetCliArg(args, "-monitor-screenshot");
                string quitStr = GetCliArg(args, "-quit-after");
                if (float.TryParse(quitStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float qSec) && qSec > 0f)
                    cliQuitAfterSec = qSec;

                EnterDirectorMonitor();
                if (!string.IsNullOrEmpty(cliMonitorScreenshotPath) || cliQuitAfterSec > 0f)
                    StartCoroutine(CaptureMonitorAndQuitCoroutine());
                return;
            }

            if (!forceOnline)
                return;

            EnterOnlineRoomBrowse();
            if (!string.IsNullOrEmpty(roomCode))
            {
                lanSync.JoinRoom(roomCode, team);
                Debug.Log($"[PicoArena V2] CLI auto-joining room #{roomCode} on server {(string.IsNullOrEmpty(serverIp) ? "(LAN broadcast)" : serverIp)}");
            }
            string onlineCapture = GetCliArg(args, "-online-screenshot");
            if (isDesktop && !string.IsNullOrEmpty(onlineCapture))
            {
                Application.runInBackground = true;
                StartCoroutine(CaptureOnlineScreenshot(onlineCapture));
            }
        }

        private IEnumerator CaptureOnlineScreenshot(string path)
        {
            float deadline = Time.unscaledTime + 35f;
            while (Time.unscaledTime < deadline)
            {
                RoomStateDto room = lanSync?.CurrentRoom;
                if (flowState == FlowState.Playing && room?.players?.Length == 6 &&
                    Array.Exists(room.tactics ?? Array.Empty<TacticalEventDto>(), ev => ev.kind == "crossfire"))
                {
                    yield return new WaitForEndOfFrame();
                    Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                    if (shot)
                    {
                        string fullPath = Path.GetFullPath(path);
                        Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                        File.WriteAllBytes(fullPath, shot.EncodeToPNG());
                        Destroy(shot);
                        Debug.Log($"[PicoArena] Saved live 3v3 screenshot to {fullPath}");
                        Application.Quit(0);
                        yield break;
                    }
                }
                yield return null;
            }
            Debug.LogError("[PicoArena] 3v3 screenshot timed out waiting for crossfire");
            Application.Quit(1);
        }

        private IEnumerator CaptureMonitorAndQuitCoroutine()
        {
            float startAt = Time.unscaledTime;
            float quitAfter = cliQuitAfterSec > 0f ? cliQuitAfterSec : 3.2f;
            float captureAt = Mathf.Clamp(quitAfter - 0.5f, 1.5f, quitAfter);

            while (Time.unscaledTime - startAt < captureAt)
                yield return null;

            if (!string.IsNullOrEmpty(cliMonitorScreenshotPath))
            {
                yield return new WaitForEndOfFrame();
                Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
                if (shot != null)
                {
                    string fullPath = Path.GetFullPath(cliMonitorScreenshotPath);
                    string dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    File.WriteAllBytes(fullPath, shot.EncodeToPNG());
                    Destroy(shot);
                    Debug.Log($"[PicoArena] Saved monitor screenshot to {fullPath}");
                }
            }

            while (Time.unscaledTime - startAt < quitAfter)
                yield return null;

            Application.Quit(0);
        }

        private static string GetCliArg(string[] args, string flag)
        {
            int idx = Array.IndexOf(args, flag);
            return (idx >= 0 && idx + 1 < args.Length) ? args[idx + 1] : null;
        }

        private void ToggleDesktopLanMode()
        {
            if (flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait || selectedMode == ArenaMode.LanDuel)
                EnterModeSelect();
            else
                EnterOnlineRoomBrowse();
        }

        private void EnsureFpvCapture()
        {
            if (isCapturing || fpvCapture != null)
                return;
            fpvCapture = GetComponent<ArenaFpvCapture>();
            if (fpvCapture == null)
                fpvCapture = gameObject.AddComponent<ArenaFpvCapture>();
            fpvCapture.BeforeVirtualRender = SetFullFpvAvatars;
        }

        private void EnsureDirectorMonitor()
        {
            if (directorMonitor == null)
            {
                directorMonitor = GetComponent<ArenaDirectorMonitor>();
                if (directorMonitor == null)
                    directorMonitor = gameObject.AddComponent<ArenaDirectorMonitor>();
                directorMonitor.Initialize(view, stage, practiceGlow, EnterModeSelect);
            }
        }

        private void EnsureOnlineSync(string explicitServerIp = null, int explicitServerPort = ArenaLanSync.ServerUdpPort,
            string playerName = null, int explicitHttpPort = -1)
        {
            if (lanSync != null)
            {
                if (explicitHttpPort > 0)
                    lanSync.SetHttpPort(explicitHttpPort);
                if (!string.IsNullOrEmpty(explicitServerIp))
                    lanSync.SetServer(explicitServerIp, explicitServerPort, pin: true);
                return;
            }
            string device = isDesktop ? "PC" : "PICO";
            int initHttpPort = explicitHttpPort > 0 ? explicitHttpPort : ArenaLanSync.DefaultHttpPort;
            lanSync = new ArenaLanSync(device, playerName, explicitServerIp, explicitServerPort, initHttpPort);
            lastAppliedRoomState = "";
        }

        private void LeaveOnlineRoomOnly()
        {
            if (directorMonitor != null && directorMonitor.IsActive)
                directorMonitor.ExitMonitor();
            if (lanSync?.HasRoomOrPendingJoin == true)
                lanSync.LeaveRoom();
            lastAppliedRoomState = "";
            onlineShieldRoom = null;
            onlineShieldRevision = 0;
            if (!isDesktop && probe)
                probe.ClearRoomAnchor();
            ClearRemoteAvatars();
        }

        private void StopLanSync()
        {
            if (directorMonitor != null && directorMonitor.IsActive)
                directorMonitor.ExitMonitor();
            if (lanSync != null)
            {
                if (lanSync.HasRoomOrPendingJoin)
                    lanSync.LeaveRoom();
                lanSync.Dispose();
                lanSync = null;
            }
            lastAppliedRoomState = "";
            onlineShieldRoom = null;
            onlineShieldRevision = 0;
            if (!isDesktop && probe)
                probe.ClearRoomAnchor();
            ClearRemoteAvatars();
        }

        private void ClearRemoteAvatars()
        {
            foreach (KeyValuePair<string, RemoteAvatarSlot> kv in remoteAvatars)
                kv.Value.DestroyAll();
            remoteAvatars.Clear();
        }

        private void LockFpsCursor(bool locked)
        {
            fpsMouseLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        private void PositionDesktopForOnlineTeam()
        {
            fpsPos = RoomSpawnPosition(lanSync.LocalTeam, lanSync.LocalSlot);
            fpsYaw = OnlineSpawnYaw(lanSync.LocalTeam);
            fpsVelY = 0f;
            fpsEyeHeight = FpsStandHeight;
            fpsPitch = 0f;
            ApplyDesktopFpsCameraPose();
        }

        // Keep the layout in sync with default_spawn_pose in Server/arena_server.py.
        internal static Vector3 OnlineSpawnPosition(int team, int slot)
        {
            int lane = slot % 3;
            float x = lane == 0 ? 0f : (lane == 1 ? -1.45f : 1.45f);
            float depth = lane == 0 ? 2.2f : 1.8f;
            return new Vector3(x, 0f, 1.55f + (team == 1 ? depth : -depth));
        }

        internal static float OnlineSpawnYaw(int team) => team == 1 ? 180f : 0f;

        private void ApplyDesktopFpsCameraPose()
        {
            Vector3 localHead = fpsPos + Vector3.up * fpsEyeHeight;
            view.transform.SetPositionAndRotation(stage.Root.TransformPoint(localHead),
                stage.Root.rotation * Quaternion.Euler(fpsPitch, fpsYaw, 0f));
        }

        private void UpdateDesktopFpsController(float deltaTime)
        {
            if (!desktopLanMode)
                return;

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                ReleaseDesktopInputState();
                return;
            }
            if (!fpsMouseLocked && Input.GetMouseButtonDown(0) && view.pixelRect.Contains(Input.mousePosition))
            {
                // The click to regain focus must not fire an orb on release.
                LockFpsCursor(true);
                return;
            }

            if (Input.GetKeyDown(KeyCode.M))
            {
                LeaveOnlineRoomToBrowse();
                return;
            }

            // Mouse look
            if (fpsMouseLocked)
            {
                fpsYaw += Input.GetAxis("Mouse X") * 2.4f;
                fpsPitch = Mathf.Clamp(fpsPitch - Input.GetAxis("Mouse Y") * 2.2f, -55f, 55f);
            }

            // Shift crouch
            bool crouching = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            float targetEye = crouching ? FpsCrouchHeight : FpsStandHeight;
            fpsEyeHeight = Mathf.Lerp(fpsEyeHeight, targetEye, 1f - Mathf.Exp(-14f * deltaTime));

            // WASD horizontal movement relative to camera yaw
            Vector3 fwd = Quaternion.Euler(0f, fpsYaw, 0f) * Vector3.forward;
            Vector3 right = Quaternion.Euler(0f, fpsYaw, 0f) * Vector3.right;
            float moveX = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            float moveZ = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            Vector3 move = fwd * moveZ + right * moveX;
            if (move.sqrMagnitude > 1f) move.Normalize();
            float speed = crouching ? FpsCrouchSpeed : FpsMoveSpeed;
            fpsPos += move * (speed * deltaTime);

            // Space jump + gravity
            if (fpsPos.y <= 0.001f && Input.GetKeyDown(KeyCode.Space))
                fpsVelY = FpsJumpSpeed;
            fpsVelY += FpsGravity * deltaTime;
            fpsPos.y += fpsVelY * deltaTime;
            if (fpsPos.y < 0f)
            {
                fpsPos.y = 0f;
                fpsVelY = 0f;
            }

            Vector2 size = OnlineCourtSize;
            float halfWidth = size.x > 0f ? size.x * 0.5f : PracticeStage.CourtHalfWidth;
            fpsPos.x = Mathf.Clamp(fpsPos.x, -halfWidth, halfWidth);
            fpsPos.z = Mathf.Clamp(fpsPos.z,
                size.y > 0f ? ArenaSpace.CourtMidline - size.y * 0.5f : PracticeStage.CourtMinZ,
                size.y > 0f ? ArenaSpace.CourtMidline + size.y * 0.5f : PracticeStage.CourtMaxZ);

            ApplyDesktopFpsCameraPose();

            if (flowState != FlowState.Playing)
            {
                charging = false;
                chargeElapsed = 0f;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                return;
            }

            ReadShieldRequest(Input.GetMouseButton(1));
            UpdateShieldPose(shieldRequested && shieldHp > 0,
                view.transform.position + view.transform.forward * 0.85f, view.transform.rotation);

            // Left mouse tap/hold to shoot / charge
            if (fpsMouseLocked)
            {
                if (Input.GetMouseButtonDown(0))
                {
                    charging = true;
                    chargeElapsed = 0f;
                }
                else if (Input.GetMouseButton(0) && charging)
                {
                    if (!shieldActive) chargeElapsed += deltaTime * OnlineChargeMultiplier;
                }
                else if (Input.GetMouseButtonUp(0) && charging)
                {
                    bool charged = !shieldActive && chargeElapsed >= ChargeMinTime;
                    charging = false;
                    chargeElapsed = 0f;
                    Fire(new Ray(view.transform.position + view.transform.right * 0.14f - view.transform.up * 0.08f, view.transform.forward), charged);
                }
            }

        }

        private bool CanAcceptDirectorJoin => !systemPaused && lanSync != null && lanSync.CanAcceptDirectorJoin
            && (flowState == FlowState.Title || flowState == FlowState.ModeSelect || flowState == FlowState.OnlineRoomBrowse);

        private void DrainLanInbound(float deltaTime, bool pumpOnly = false)
        {
            if (lanSync == null)
                return;

            float now = Time.unscaledTime;
            lanSync.PollInbound(now);

            bool isDirector = flowState == FlowState.DirectorMonitor;
            DirectorJoinOffer offer = lanSync.ConsumeDirectorJoin();
            if (isDirector)
            {
                if (!isDesktop)
                    directorMonitor.FollowLanEndpoint(lanSync.ServerIp, lanSync.ServerHttpPort);
                return;
            }

            if (offer != null && CanAcceptDirectorJoin)
            {
                if (flowState != FlowState.OnlineRoomBrowse)
                    EnterOnlineRoomBrowse();
                lanSync.JoinRoom(offer.code, offer.team, offer.requestId);
                ShowCallout($"导播正在安排你加入房间 #{offer.code}", PracticeStage.Cyan, 2.5f);
            }

            if (lanSync.ConsumeRoomListChanged() && flowState == FlowState.OnlineRoomBrowse)
                RefreshOnlineRoomBrowseUI();

            bool stateUpdated = false;
            if (lanSync.ConsumeRoomStateChanged())
            {
                if (!string.IsNullOrEmpty(lanSync.RoomError))
                {
                    string err = lanSync.RoomError;
                    if (flowState == FlowState.OnlineRoomWait || flowState == FlowState.Countdown ||
                        flowState == FlowState.Playing || flowState == FlowState.Summary)
                        EnterOnlineRoomBrowse(preserveRoomError: true);
                    else if (flowState == FlowState.OnlineRoomBrowse)
                        RefreshOnlineRoomBrowseUI();
                    if (!isDesktop)
                        ShowCallout($"加入失败：{err}", PracticeStage.Crimson, 3.2f);
                    return;
                }
                ApplyServerRoomState();
                stateUpdated = true;
            }

            if (flowState == FlowState.OnlineRoomWait && lanSync.HasRoomOrPendingJoin &&
                (stateUpdated || now - lastRoomWaitUiRefreshAt >= 0.25f))
            {
                lastRoomWaitUiRefreshAt = now;
                RefreshOnlineRoomWaitUI();
            }

            if (pumpOnly || !lanSync.InRoom || MatchPaused)
                return;

            // Update up to 5 remote 3v3 humanoid avatars with predictive velocity interpolation
            UpdateRemoteAvatars(deltaTime);

            if (flowState != FlowState.Playing && flowState != FlowState.Summary)
                return;

            if (IsOnlineDead)
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

            while (lanSync.TryDequeueFire(out RemoteFireEvent fe))
                if (flowState == FlowState.Playing) ApplyOnlineOrb(fe);

            // Process server-authoritative PvP hit & shield-block broadcasts
            Vector3 localHead = stage.Root.InverseTransformPoint(view.transform.position);
            Quaternion localHeadRot = Quaternion.Inverse(stage.Root.rotation) * view.transform.rotation;
            while (lanSync.TryDequeueHit(out RemoteHitEvent hit))
            {
                ArenaLanSync.TryMarkSeen(resolvedOnlineOrbIds, resolvedOnlineOrbOrder, hit.SeqId.ToString());
                for (int i = enemyShots.Count - 1; i >= 0; i--)
                {
                    if (enemyShots[i].OrbId == hit.SeqId)
                        RemoveOnlineOrb(i);
                }

                if (hit.Kind == CombatHitKind.Protected)
                    continue;
                if (hit.AuthoritativeDetail && hit.Kind != CombatHitKind.Body)
                {
                    ApplyShieldEvent(hit, localHeadRot);
                    continue;
                }

                if (hit.Damage == 0)
                {
                    if (hit.VictimId == lanSync.LocalId)
                    {
                        Vector3 blockPos = shieldVisual && shieldVisual.activeSelf
                            ? shieldVisual.transform.localPosition
                            : localHead + (localHeadRot * Vector3.forward) * 0.55f;
                        Vector3 world = stage.Root.TransformPoint(blockPos);
                        stage.MarkShieldContact(shieldVisual, world, stageTime);
                        if (!shieldVisual || !shieldVisual.activeInHierarchy)
                            ShowOnlineContact(blockPos, PracticeStage.ShieldBlue, .24f);
                        PlayLocalBlock(world);
                        ShowCallout("护盾格挡！", PracticeStage.ShieldBlue, 0.9f);
                    }
                    else if (remoteAvatars.TryGetValue(hit.VictimId, out RemoteAvatarSlot blocker))
                    {
                        Vector3 blockPos = blocker.ShieldVisual && blocker.ShieldVisual.activeSelf
                            ? blocker.ShieldVisual.transform.localPosition
                            : blocker.Root.localPosition + Vector3.up * 1.15f;
                        stage.MarkShieldContact(blocker.ShieldVisual, stage.Root.TransformPoint(blockPos), stageTime);
                        ShowOnlineContact(blockPos, blocker.IsRedTeam ? PracticeStage.Crimson : PracticeStage.Cyan, .24f);
                        if (hit.AttackerSlot == lanSync.LocalSlot)
                        {
                            audioFx?.PlayShieldBlock();
                            SendHaptic(XRNode.RightHand, 0.35f, 0.06f);
                        }
                    }
                    continue;
                }

                if (hit.VictimId == lanSync.LocalId)
                {
                    chain = 0;
                    timesDamaged++;
                    PlayLocalBodyHit();
                    ShowCallout($"身体中弹 · -{hit.Damage} 格生命", PracticeStage.Crimson, 1.1f);
                }
                else if (remoteAvatars.TryGetValue(hit.VictimId, out RemoteAvatarSlot avatar))
                {
                    Vector3 hitPos = avatar.Root.localPosition + Vector3.up * 1.15f;
                    avatar.HitFlashUntil = stageTime + 0.14f;
                    bool byMe = hit.AttackerSlot == lanSync.LocalSlot;
                    ShowOnlineContact(hit.AuthoritativeDetail ? hit.Position : hitPos,
                        avatar.IsRedTeam ? PracticeStage.Crimson : PracticeStage.Cyan, .26f);
                    if (byMe)
                    {
                        hits++;
                        chain = ActiveChain + 1;
                        if (chain > maxChain) maxChain = chain;
                        lastHit = stageTime;
                        lastImpact = hitPos;
                        AddUlt(hit.Damage >= 2 ? 22f : 15f);
                        score += hit.Damage >= 2 ? 150 : 75;
                        lastPopupText = hit.Damage >= 2 ? "重击命中!" : "命中!";
                        lastPopupColor = PracticeStage.Amber;
                        SpawnPopup3D(lastPopupText, PracticeStage.Amber, hitPos);
                        audioFx?.PlayHit(chain);
                        SendHaptic(XRNode.RightHand, hit.Damage >= 2 ? 0.7f : 0.5f, 0.09f);
                    }
                }
            }
        }

        private uint onlineCourtOffsetRevision;
        private bool? picoHeadsetWorn;

        private bool? ReadHeadsetWorn(InputDevice headset)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            bool? sensorWorn = probe ? probe.HeadsetPresence : null;
            if (sensorWorn.HasValue)
                return sensorWorn;
#endif
            return picoHeadsetWorn ?? (headset.TryGetFeatureValue(CommonUsages.userPresence, out bool worn)
                ? worn : (bool?)null);
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void SyncHeadsetPresence()
        {
            bool? worn = probe ? probe.HeadsetPresence : null;
            if (worn.HasValue && picoHeadsetWorn != worn)
                OnHeadsetPresenceChanged(worn.Value);
        }

        private void OnHeadsetPresenceChanged(bool worn)
        {
            if (selfTestActive)
                return;
            picoHeadsetWorn = worn;
            ReportRoomTracking(Time.unscaledTime, forceUnavailable: !worn, headsetWorn: worn);
        }
#endif

        private void ReportRoomTracking(float now, bool forceUnavailable = false, bool? headsetWorn = null)
        {
            if (flowState == FlowState.DirectorMonitor || lanSync?.InRoom != true)
                return;

            string roomAnchor = lanSync.CurrentRoom?.anchorId ?? "";
            if (isDesktop)
            {
                lanSync.SendTracking(now, true, roomAnchor, false);
                return;
            }

            var headset = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            headsetWorn ??= ReadHeadsetWorn(headset);
            if (selfTestActive)
                headsetWorn = true;
            bool headOk = !forceUnavailable && !systemPaused && Application.isFocused
                && headsetWorn != false && IsTracked(headset);
            string publishedAnchor = probe ? (probe.PublishedAnchorId ?? "") : "";
            bool located = headOk && probe && probe.RoomAlignmentSettled;
            bool publish = located && !string.IsNullOrEmpty(publishedAnchor) && string.IsNullOrEmpty(roomAnchor);
            string sample = probe && probe.IsManualRoomAlignment ? probe.ManualCourtSampleId : null;
            lanSync.SendTracking(now, located, publish ? publishedAnchor : roomAnchor, publish,
                probe ? probe.MeasuredCourtSize : Vector2.zero, onlineCourtOffsetRevision, sample, headsetWorn,
                sample != null && probe.ExpectedManualCourtSize == probe.ReplacingCourtSize
                    ? probe.ReplacingCourtSize : Vector2.zero);
        }

        private void FlushLanOutbound(bool allowPose = true)
        {
            if (probe && !selfTestActive)
            {
                var room = lanSync?.CurrentRoom;
                bool solo = room?.state == "WAITING" && probe.IsManualRoomAlignment;
                if (solo && room.players != null)
                    foreach (var p in room.players)
                        if (p != null && !p.isBot && p.device == "PICO" && p.id != lanSync.LocalId)
                            solo = false;
                probe.ExpectedManualCourtSize = solo ? OnlineCourtSize : Vector2.zero;
            }
            if (lanSync == null)
                return;

            float now = Time.unscaledTime;
            Vector3 localHead = stage.Root.InverseTransformPoint(view.transform.position);
            Quaternion localHeadRot = Quaternion.Inverse(stage.Root.rotation) * view.transform.rotation;
            Vector3 localShieldPos = shieldVisual ? shieldVisual.transform.localPosition : Vector3.zero;
            Quaternion localShieldRot = shieldVisual ? shieldVisual.transform.localRotation : Quaternion.identity;

            bool isDirector = flowState == FlowState.DirectorMonitor;
            bool paused = MatchPaused;
            bool highRatePose = flowState == FlowState.Countdown || flowState == FlowState.Playing;
            bool sendPose = allowPose && isReady && !isDirector && lanSync.InRoom &&
                (flowState == FlowState.OnlineRoomWait || highRatePose ||
                 (flowState == FlowState.Summary && ArenaProbe.IsManualAnchor(lanSync.CurrentRoom?.anchorId)));
            if (sendPose && isDesktop && flowState == FlowState.OnlineRoomWait)
            {
                localHead = RoomSpawnPosition(lanSync.LocalTeam, lanSync.LocalSlot) + Vector3.up * FpsStandHeight;
                localHeadRot = Quaternion.Euler(0f, OnlineSpawnYaw(lanSync.LocalTeam), 0f);
            }
            lanSync.PollOutbound(now, sendPose, highRatePose, localHead, localHeadRot,
                shieldActive && !paused, localShieldPos, localShieldRot, localPetals, pveKoCount, CaptureCombatHand(paused));

            ReportRoomTracking(now);

            string appState = isDirector ? "Monitor" : flowState.ToString();
            string role = isDirector ? "director" : "player";
            string mode = isDirector ? "Director"
                : selectedMode == ArenaMode.LanDuel ? "Online"
                : selectedMode == ArenaMode.PveCampaign ? "Practice"
                : "TargetDrill";
            int maxPet = selectedMode == ArenaMode.LanDuel ? onlineMaxPetals : 4;
            int maxShd = EffectiveMaxShield;
            float fps = Time.unscaledDeltaTime > 0.0001f ? (1f / Time.unscaledDeltaTime) : 60f;
            bool hasRoomAnchor = selectedMode == ArenaMode.LanDuel && lanSync.CurrentRoom != null
                && !string.IsNullOrEmpty(lanSync.CurrentRoom.anchorId);
            bool anchorOk = isDesktop || (hasRoomAnchor ? probe.SharedAnchorLocated : probe.AnchorLocated);
            lanSync.PollAnnounce(now, appState, mode, role,
                isDirector ? 0 : localPetals, maxPet,
                isDirector ? 0 : shieldHp, maxShd,
                anchorOk, fps, CanAcceptDirectorJoin);

            if (fpvCapture != null && !selfTestActive)
            {
                bool cameraStreamReady = isDesktop ? isReady : (!systemPaused && Application.isFocused);
                // Strictly on-demand FPV: only render/encode/upload when the server reports an active viewer!
                int demandLevel = lanSync.FpvDemandLevel;
                bool fpvActive = !isCapturing && !isDirector && lanSync.HasServer && cameraStreamReady && demandLevel > 0;
                fpvCapture.Configure(view, lanSync.ServerIp, lanSync.ServerHttpPort, lanSync.LocalId,
                    fpvActive, demandLevel, lanSync.FpvTargetFps);
            }
        }

        private Vector2 OnlineCourtSize
        {
            get
            {
                RoomStateDto room = lanSync?.CurrentRoom;
                return room != null && room.courtWidth > 0f && room.courtLength > 0f
                    ? new Vector2(room.courtWidth, room.courtLength) : Vector2.zero;
            }
        }

        private Vector3 RoomSpawnPosition(int team, int slot)
        {
            Vector3 spot = OnlineSpawnPosition(team, slot);
            Vector2 size = OnlineCourtSize;
            if (size.x > 0f)
            {
                spot.x *= size.x / (ArenaSpace.SafetyHalfWidth * 2f);
                spot.z = ArenaSpace.CourtMidline + (spot.z - ArenaSpace.CourtMidline)
                    * size.y / (ArenaSpace.SafetyFarZ - ArenaSpace.SafetyNearZ);
            }
            return spot;
        }

        private void ApplyServerRoomState()
        {
            if (lanSync.ConsumeKicked(out string kickedRoom))
            {
                lastAppliedRoomState = "";
                if (!isDesktop && probe)
                    probe.ClearRoomAnchor();
                ClearRemoteAvatars();
                if (flowState == FlowState.OnlineRoomWait ||
                    flowState == FlowState.Countdown ||
                    flowState == FlowState.Playing ||
                    flowState == FlowState.Summary)
                {
                    EnterOnlineRoomBrowse();
                }
                ShowCallout($"已被导播移出房间 #{kickedRoom}", PracticeStage.Crimson, 3.0f);
                return;
            }

            RoomStateDto room = lanSync.CurrentRoom;
            if (room == null)
            {
                if (!isDesktop && probe)
                    probe.ClearRoomAnchor();
                ClearRemoteAvatars();
                onlineShieldRoom = null;
                ResetOnlineTactics();
                return;
            }

            if (!isDesktop && probe)
            {
                probe.SetRoomAnchor(room.anchorId);
                RoomPlayerDto local = System.Array.Find(room.players ?? System.Array.Empty<RoomPlayerDto>(),
                    player => player != null && player.id == lanSync.LocalId);
                onlineCourtOffsetRevision = local?.offsetRevision ?? 0;
                probe.SetDirectorAdjustment(local?.offsetX ?? 0f, local?.offsetZ ?? 0f, local?.offsetYaw ?? 0f);
                if (probe.IsManualRoomAlignment)
                    probe.SetManualCourtOffsets(local?.courtCornerOffsets);
            }
            if (onlineShieldRoom != room.code)
            {
                ResetOnlineTactics();
                onlineShieldRevision = 0;
                onlineShieldRoom = room.code;
            }

            if (room.rules != null)
            {
                onlineMaxPetals = Mathf.Clamp(room.rules.maxPetals, 1, 8);
                onlineShieldHp = Mathf.Clamp(room.rules.shieldHp, 1, 6);
                if (room.rules.standardMode)
                    onlineBuild = 3;
                onlineDuration = Mathf.Clamp(room.rules.duration, 30, 180);
                onlineOrbSpeed = Mathf.Clamp(room.rules.orbSpeed, 8f, 24f);
                onlineWinKo = Mathf.Clamp(room.rules.winKo, 3, 15);
            }

            bool newOvertime = room.overtime && !onlineOvertime;
            onlineOvertime = room.overtime;

            // Transition flow state BEFORE syncing player petals/KO so ResetMatchCounters never clobbers mid-match join values!
            bool enteredPlayingThisTick = false;
            int previousKo = pveKoCount;
            string srvState = string.IsNullOrEmpty(room.state) ? "WAITING" : room.state.ToUpperInvariant();
            if (srvState == "PAUSED")
            {
                if (lastAppliedRoomState != "PAUSED")
                {
                    ClearEffects();
                    charging = false;
                    chargeElapsed = 0f;
                    if (countdownText)
                        countdownText.gameObject.SetActive(false);
                    ShowCallout("比赛已暂停 · 等待设备恢复定位", PracticeStage.Amber, 2.5f);
                }
            }
            else if (srvState == "WAITING")
            {
                if (flowState == FlowState.OnlineRoomBrowse || (flowState != FlowState.OnlineRoomWait && lastAppliedRoomState != "WAITING"))
                    EnterOnlineRoomWait();
                else if (flowState == FlowState.OnlineRoomWait)
                    RefreshOnlineRoomWaitUI();
                shieldHp = EffectiveMaxShield;
            }
            else if (srvState == "COUNTDOWN")
            {
                if (flowState != FlowState.Countdown)
                    BeginOnlineMatchCountdown(room.countdown);
                else
                {
                    countdownRemaining = Mathf.Max(0f, room.countdown);
                    if (countdownText && !countdownText.gameObject.activeSelf)
                        countdownText.gameObject.SetActive(true);
                }
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            }
            else if (srvState == "PLAYING")
            {
                if (flowState != FlowState.Playing)
                {
                    enteredPlayingThisTick = true;
                    BeginOnlineMatchPlaying();
                }
                else if (lastAppliedRoomState == "PAUSED")
                {
                    ShowCallout("设备已恢复，比赛继续！", PracticeStage.Cyan, 1.5f);
                }
                roundTime = Mathf.Clamp(CurrentRoundLimit - room.timeLeft, 0f, CurrentRoundLimit);
                if (newOvertime)
                {
                    ClearEffects();
                    ShowCallout("GOLDEN POINT · 决胜加时", PracticeStage.Burst, 2.4f);
                    audioFx?.PlayCountdown(true);
                }
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            }
            else if (srvState == "SUMMARY")
            {
                // Only enter summary on transition so clicking Leave/Back is never bounced back by 2Hz heartbeats
                if (lastAppliedRoomState != "SUMMARY" && flowState != FlowState.Summary)
                {
                    bool won = room.winner == lanSync.LocalTeam;
                    string reason = $"蓝队 {room.blueScore} - {room.redScore} 红队";
                    EnterSummary(won, reason, draw: room.winner < 0);
                }
            }
            lastAppliedRoomState = srvState;

            // Sync authoritative local petals/KO from server roster + handle dead/respawn 1.5s invulnerability
            if (room.players != null)
            {
                for (int i = 0; i < room.players.Length; i++)
                {
                    RoomPlayerDto p = room.players[i];
                    if (p != null && p.id == lanSync.LocalId)
                    {
                        if (AuthoritativeCombat && p.maxShieldHp > 0 && p.shieldRevision >= onlineShieldRevision)
                        {
                            onlineShieldRevision = p.shieldRevision;
                            onlineBuild = Mathf.Clamp(p.build, 0, 3);
                            onlineEffectiveShieldHp = p.maxShieldHp;
                            shieldHp = p.shieldHp;
                            onlineShieldReadyAt = stageTime + p.shieldRechargeIn;
                            if (shieldHp == 0)
                                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                        }
                        if (AuthoritativeCombat)
                        {
                            ultMeter = p.energy;
                            onlineOverdriveUntil = stageTime + p.overdriveIn;
                            onlineOverloadUntil = stageTime + p.overloadIn;
                        }
                        localPetals = p.petals;
                        pveKoCount = p.ko;
                        if (flowState == FlowState.Playing)
                        {
                            if (!enteredPlayingThisTick && pveKoCount > previousKo)
                            {
                                score += 300;
                                lastPopupText = "击倒! +300";
                                lastPopupColor = PracticeStage.Burst;
                                audioFx?.PlayBlast();
                                ShowCallout("成功击倒对手！", PracticeStage.Burst, 1.4f);
                                SendHaptic(XRNode.RightHand, 0.9f, 0.16f);
                            }

                            if (enteredPlayingThisTick)
                            {
                                wasLocalAlive = p.alive && localPetals > 0;
                                if (!wasLocalAlive)
                                    UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                            }
                            else if (wasLocalAlive && localPetals <= 0)
                            {
                                wasLocalAlive = false;
                                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                                ShowCallout("已被击倒 · 复活中...", PracticeStage.Crimson, 2.0f);
                            }
                            else if (!wasLocalAlive && localPetals > 0)
                            {
                                wasLocalAlive = true;
                                spawnInvulnUntil = stageTime + 1.5f;
                                shieldHp = EffectiveMaxShield;
                                shieldBrokenAt = float.NegativeInfinity;
                                ShowCallout("复活完成！（无敌保护 1.5秒）", PracticeStage.Cyan, 1.6f);
                            }
                        }
                        break;
                    }
                }
            }
            ReceiveOnlineTactics(room);
        }

        private void UpdateRemoteAvatars(float deltaTime)
        {
            RoomStateDto room = lanSync.CurrentRoom;
            if (room == null || room.players == null)
                return;

            Vector3 localView = stage.Root.InverseTransformPoint(view.transform.position);

            // Mark which remote IDs are currently in the room
            staleAvatarIds.Clear();
            foreach (string id in remoteAvatars.Keys)
                staleAvatarIds.Add(id);

            for (int i = 0; i < room.players.Length; i++)
            {
                RoomPlayerDto p = room.players[i];
                if (p == null || string.IsNullOrEmpty(p.id) || p.id == lanSync.LocalId)
                    continue;
                staleAvatarIds.Remove(p.id);

                bool isRed = p.team == 1;
                if (!remoteAvatars.TryGetValue(p.id, out RemoteAvatarSlot avatar) || avatar.IsRedTeam != isRed || avatar.MaxPetals != onlineMaxPetals)
                {
                    if (avatar != null)
                        avatar.DestroyAll();
                    avatar = CreateRemoteAvatarSlot(p.id, p.name, isRed, onlineMaxPetals);
                    remoteAvatars[p.id] = avatar;
                }

                if (AuthoritativeCombat && p.shieldRevision >= avatar.ShieldRevision && p.maxShieldHp > 0)
                {
                    avatar.ShieldRevision = p.shieldRevision;
                    avatar.ShieldHp = p.shieldHp;
                    avatar.MaxShieldHp = p.maxShieldHp;
                }
                bool showAvatar = (flowState == FlowState.Countdown || flowState == FlowState.Playing) && p.alive && p.online && p.located;
                if (avatar.Root.gameObject.activeSelf != showAvatar)
                    avatar.Root.gameObject.SetActive(showAvatar);

                if (lanSync.RemotePoses.TryGetValue(p.id, out RemotePoseState pose) && pose.Valid)
                {
                    // Predictive velocity-assisted extrapolation (bounded to <=75ms & decayed on stale packets)
                    // paired with crisp convergence (k=32 body / k=40 shield) eliminates the old ~71ms lag!
                    double monoNow = ArenaLanSync.GetMonoSec();
                    float packetAge = Mathf.Max(0f, (float)(monoNow - pose.ArrivedMonoSec));
                    float staleDecay = packetAge <= 0.09f ? 1f : Mathf.Clamp01(1f - (packetAge - 0.09f) / 0.10f);
                    float leadSec = Mathf.Clamp(packetAge + lanSync.OneWayLatencySec * 0.5f, 0f, 0.075f) * staleDecay;
                    Vector3 predictedHead = pose.HeadPos + pose.HeadVel * leadSec;
                    Vector3 predictedShield = pose.ShieldPos + pose.ShieldVel * leadSec;

                    avatar.HeadY = predictedHead.y;
                    avatar.Head = predictedHead;
                    float standHeight = p.device == "PC" ? FpsStandHeight : 1.58f;
                    float crouchRatio = Mathf.Clamp(predictedHead.y / standHeight, 0.55f, 1.15f);
                    Vector3 footTarget = new Vector3(predictedHead.x, Mathf.Max(0f, predictedHead.y - standHeight), predictedHead.z);
                    Quaternion fallback = avatar.HasInitialPose ? avatar.Root.localRotation : Quaternion.Euler(0f, OnlineSpawnYaw(p.team), 0f);
                    Quaternion yawTarget = ArenaSpace.HorizontalViewRotation(pose.HeadRot, fallback);
                    if (!avatar.HasInitialPose || (avatar.Root.localPosition - footTarget).sqrMagnitude > 4.0f)
                    {
                        avatar.Root.localPosition = footTarget;
                        avatar.Root.localRotation = yawTarget;
                        avatar.PrevFootPos = footTarget;
                        avatar.HasInitialPose = true;
                    }
                    else
                    {
                        float posBlend = 1f - Mathf.Exp(-32f * deltaTime);
                        avatar.Root.localPosition = Vector3.Lerp(avatar.Root.localPosition, footTarget, posBlend);
                        avatar.Root.localRotation = Quaternion.Slerp(avatar.Root.localRotation, yawTarget, posBlend);
                    }

                    Vector3 deltaXZ = avatar.Root.localPosition - avatar.PrevFootPos;
                    deltaXZ.y = 0f;
                    float instSpeed = deltaTime > 0.0001f ? deltaXZ.magnitude / deltaTime : 0f;
                    avatar.SmoothedSpeed = Mathf.Lerp(avatar.SmoothedSpeed, instSpeed, 1f - Mathf.Exp(-14f * deltaTime));
                    avatar.PrevFootPos = avatar.Root.localPosition;

                    if (showAvatar)
                    {
                        CombatHandPose hand = pose.Hand;
                        if (avatar.HasFirePulse && hand.FirePulse != avatar.FirePulse)
                            avatar.FireRecoilUntil = stageTime + 0.22f;
                        avatar.HasFirePulse = true;
                        avatar.FirePulse = hand.FirePulse;
                        float recoil = Mathf.Clamp01((avatar.FireRecoilUntil - stageTime) / 0.22f);
                        float charge = hand.Tracked ? hand.Charge / 255f : 0f;
                        stage.AnimateHumanoid(avatar.Root, stageTime * 6f, avatar.SmoothedSpeed, crouchRatio, recoil, 0f);
                        UpdateTeammateClearance(avatar, p.team == lanSync.LocalTeam, localView, deltaTime);
                        stage.PoseRemoteHand(avatar.Root, hand, predictedHead, avatar.NearArmorScale, charge, recoil, stageTime, deltaTime, isRed);
                    }

                    avatar.ShieldActive = showAvatar && pose.ShieldActive && (!AuthoritativeCombat || avatar.ShieldHp > 0);
                    if (avatar.ShieldVisual)
                    {
                        bool wasVisible = avatar.ShieldVisual.activeSelf;
                        if (avatar.ShieldActive)
                        {
                            float shBlend = wasVisible ? 1f - Mathf.Exp(-40f * deltaTime) : 1f;
                            avatar.ShieldVisual.transform.localPosition = Vector3.Lerp(
                                avatar.ShieldVisual.transform.localPosition, predictedShield, shBlend);
                            avatar.ShieldVisual.transform.localRotation = Quaternion.Slerp(
                                avatar.ShieldVisual.transform.localRotation, pose.ShieldRot, shBlend);
                            stage.UpdateShieldColor(avatar.ShieldVisual, AuthoritativeCombat ? avatar.ShieldHp : onlineShieldHp,
                                AuthoritativeCombat ? avatar.MaxShieldHp : onlineShieldHp, stageTime);
                        }
                        if (wasVisible != avatar.ShieldActive)
                            avatar.ShieldVisual.SetActive(avatar.ShieldActive);
                    }
                }
                else
                {
                    // Fallback standby position before first pose packet arrives
                    if (!avatar.HasInitialPose)
                    {
                        avatar.Root.localPosition = RoomSpawnPosition(p.team, p.slot);
                        avatar.Root.localRotation = Quaternion.Euler(0f, OnlineSpawnYaw(p.team), 0f);
                    }
                    if (avatar.ShieldVisual && avatar.ShieldVisual.activeSelf)
                        avatar.ShieldVisual.SetActive(false);
                }

                UpdateAvatarTacticalVisuals(avatar, p, showAvatar);
                UpdateAvatarTags(avatar, showAvatar && p.overloadIn > 0f);
                if (avatar.PetalRing && avatar.HasInitialPose)
                    avatar.PetalRing.localPosition = Vector3.up * (avatar.HeadY - avatar.Root.localPosition.y + 0.08f);
                stage.UpdateLifeWings(avatar.Petals, p.petals, avatar.VisiblePetals,
                    avatar.HasInitialPose && (flowState == FlowState.Playing || flowState == FlowState.Summary), stageTime, isRed);
                avatar.VisiblePetals = p.petals;

                if (avatar.Core)
                {
                    bool flashing = stageTime < avatar.HitFlashUntil;
                    Material desired = flashing ? stage.Pulse : (isRed ? stage.EnemyOrb : stage.VrAccent);
                    if (avatar.Core.sharedMaterial != desired)
                        avatar.Core.sharedMaterial = desired;
                }
            }

            // Destroy avatars for players who left
            for (int i = 0; i < staleAvatarIds.Count; i++)
            {
                string id = staleAvatarIds[i];
                if (remoteAvatars.TryGetValue(id, out RemoteAvatarSlot gone))
                {
                    gone.DestroyAll();
                    remoteAvatars.Remove(id);
                }
            }
        }

        private RemoteAvatarSlot CreateRemoteAvatarSlot(string clientId, string displayName, bool isRedTeam, int maxPetals)
        {
            Transform root = stage.CreateHumanoidVisual(stage.Root, isRedTeam, maxPetals,
                out MeshRenderer core, out Transform petalRing, out GameObject[] petals);
            root.name = $"Remote_{displayName}";
            GameObject shield = stage.CreateShieldVisual(stage.Root, isRedTeam);
            TextMesh tag = CreateWorldLabel(root, string.IsNullOrEmpty(displayName) ? clientId : displayName,
                new Vector3(0f, 1.92f, 0f), .065f, isRedTeam ? PracticeStage.Crimson : PracticeStage.Cyan);
            var avatar = new RemoteAvatarSlot(clientId, root, core, petalRing, petals, shield, tag, isRedTeam, maxPetals);
            InitializeTacticalAvatar(avatar);
            return avatar;
        }

        private CombatHandPose CaptureCombatHand(bool paused)
        {
            Vector3 position = isDesktop
                ? view.transform.position + view.transform.right * 0.14f - view.transform.up * 0.08f
                : rightHandWorldPosition;
            Quaternion rotation = isDesktop ? view.transform.rotation : rightHandWorldRotation;
            return new CombatHandPose
            {
                Tracked = !paused && (isDesktop || rightHandTracked),
                Position = stage.Root.InverseTransformPoint(position),
                Rotation = Quaternion.Inverse(stage.Root.rotation) * rotation,
                Charge = (byte)Mathf.RoundToInt((paused ? 0f : ChargeRatio) * 255f),
                Build = (byte)currentBuild,
                ShieldRequested = shieldRequested && !paused && flowState == FlowState.Playing
            };
        }

        private void FirePredictedOnline(Ray ray, bool charged, float radius)
        {
            lanSync.SendCombatPose(stage.Root.InverseTransformPoint(view.transform.position),
                Quaternion.Inverse(stage.Root.rotation) * view.transform.rotation, shieldActive,
                shieldVisual.transform.localPosition, shieldVisual.transform.localRotation, localPetals, pveKoCount, CaptureCombatHand(false));
            int sequence = lanSync.SendFire(ray.origin, ray.direction, charged);
            if (sequence < 0 || !ArenaSpace.InOnlineOrbBounds(ray.origin, OnlineCourtSize))
                return;
            var model = stage.CreatePrismDart(ray.origin, ray.direction, radius * 2f, charged, LocalPrismRed);
            float speed = CurrentShotSpeed * (charged ? ChargedSpeedMultiplier : 1f);
            enemyShots.Add(new EnemyShot(model.transform, ray.direction, speed, isFriendly: true, lifetime: OnlineShotLifetime)
                { ClientSequence = sequence });
        }

        private void ApplyOnlineOrb(RemoteFireEvent shot)
        {
            bool mine = shot.ClientId == lanSync.LocalId;
            bool resolved = resolvedOnlineOrbIds.Contains(shot.SeqId.ToString());
            Vector3 direction = ArenaSpace.SafeLookRotation(shot.Direction, Vector3.up) * Vector3.forward;
            bool friendly = shot.Team == lanSync.LocalTeam;
            float speed = shot.Speed > 0f ? shot.Speed : onlineOrbSpeed * (shot.Charged ? 1.15f : 0.75f);
            float age = shot.TransitSec;
            Vector3 position = shot.Origin + direction * (speed * age);
            if (mine && shot.ClientSequence >= 0)
            {
                for (int i = enemyShots.Count - 1; i >= 0; i--)
                {
                    var existing = enemyShots[i];
                    if (existing.ClientSequence != shot.ClientSequence)
                        continue;
                    if (shot.Rejected || resolved)
                        RemoveOnlineOrb(i);
                    else
                    {
                        existing.OrbId = shot.SeqId;
                        existing.Speed = speed;
                        existing.Age = age;
                        if (existing.Body)
                        {
                            existing.Body.localPosition = position;
                            existing.Body.localRotation = ArenaSpace.SafeLookRotation(direction, Vector3.up);
                        }
                    }
                    return;
                }
                if (shot.Rejected)
                    return;
            }
            if (resolved || (AuthoritativeCombat && !ArenaSpace.InOnlineOrbBounds(position, OnlineCourtSize)))
                return;
            float radius = shot.Radius > 0f ? shot.Radius : (shot.Charged ? ChargedRadius : ShotRadius);
            GameObject orb = stage.CreatePrismDart(position, direction, radius * 2f, shot.Charged, shot.Team == 1);
            enemyShots.Add(new EnemyShot(orb.transform, direction, speed, shot.Slot, shot.Charged ? 2 : 1, friendly,
                shot.SeqId, AuthoritativeCombat ? OnlineShotLifetime : 2.8f, age));
            if (!friendly)
                audioFx?.PlayEnemyFire();
        }

        private void RemoveOnlineOrb(int index)
        {
            if (enemyShots[index].Body)
                Destroy(enemyShots[index].Body.gameObject);
            enemyShots.RemoveAt(index);
        }

        private void ShowOnlineContact(Vector3 localPoint, Color tint, float radius) =>
            stage.PlayOnlineContact(stage.Root.TransformPoint(localPoint), view.transform.position, tint, radius);

        private void ApplyShieldEvent(RemoteHitEvent hit, Quaternion localHeadRotation)
        {
            bool mine = hit.VictimId == lanSync.LocalId;
            bool byMe = hit.AttackerSlot == lanSync.LocalSlot;
            remoteAvatars.TryGetValue(hit.VictimId, out RemoteAvatarSlot avatar);
            GameObject shield = mine ? shieldVisual : avatar?.ShieldVisual;
            bool red = mine ? LocalPrismRed : avatar != null ? avatar.IsRedTeam : hit.AttackerSlot < 3;
            Color team = red ? PracticeStage.Crimson : PracticeStage.Cyan;
            Vector3 world = stage.Root.TransformPoint(hit.Position);
            bool parry = hit.Kind == CombatHitKind.Parry;
            bool broken = hit.Kind == CombatHitKind.ShieldBreak;
            bool freshLocal = mine && hit.ShieldRevision >= onlineShieldRevision;
            if (freshLocal)
                onlineShieldRevision = hit.ShieldRevision;
            if (avatar != null && hit.ShieldRevision >= avatar.ShieldRevision)
            {
                avatar.ShieldRevision = hit.ShieldRevision;
                avatar.ShieldHp = hit.ShieldHp;
                if (broken && avatar.ShieldVisual)
                    avatar.ShieldVisual.SetActive(false);
            }
            stage.MarkShieldContact(shield, world, stageTime, parry);
            if (broken || (!parry && !mine) || !shield || !shield.activeInHierarchy)
                ShowOnlineContact(hit.Position, parry ? PracticeStage.Burst : mine && !broken ? PracticeStage.ShieldBlue : team, parry ? .40f : broken ? .32f : .24f);
            if (broken)
            {
                stage.PlayOnlineShieldBreak(shield, world, stage.Root.rotation * localHeadRotation, red);
                audioFx?.PlayShieldBreak(world);
                if (freshLocal)
                {
                    shieldHp = 0;
                    onlineShieldReadyAt = stageTime + ShieldRechargeTime;
                    UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                    ShowCallout("护盾破碎 · 充能中", PracticeStage.Burst, 1.4f);
                    SendHaptic(XRNode.LeftHand, 0.9f, 0.18f);
                }
                return;
            }
            if (parry)
            {
                audioFx?.PlayPerfectParry(world);
                if (mine)
                {
                    parryCount++;
                    ShowCallout("完美弹反！", PracticeStage.Burst, 1.15f);
                    SendHaptic(XRNode.LeftHand, 0.85f, 0.14f);
                }
                else if (byMe)
                {
                    ShowCallout("你的棱梭被弹反 · 闪避", PracticeStage.Burst, 1.15f);
                    SendHaptic(XRNode.RightHand, 0.7f, 0.12f);
                }
                return;
            }
            if (mine)
            {
                if (freshLocal) shieldHp = hit.ShieldHp;
                PlayLocalBlock(world);
                ShowCallout("护盾格挡", PracticeStage.ShieldBlue, 0.9f);
                return;
            }
            if (byMe)
                SendHaptic(XRNode.RightHand, 0.35f, 0.06f);
            audioFx?.PlayShieldBlock(world);
        }

        private bool TryHitRemotePlayer(Ray ray, float travel, Pulse pulse, out float hitDistance)
        {
            hitDistance = travel;
            if (lanSync == null || !lanSync.InRoom || flowState != FlowState.Playing || remoteAvatars.Count == 0)
                return false;

            bool localIsRed = lanSync.LocalTeam == 1;
            RemoteAvatarSlot bestAvatar = null;

            foreach (KeyValuePair<string, RemoteAvatarSlot> kv in remoteAvatars)
            {
                RemoteAvatarSlot av = kv.Value;
                if (av.IsRedTeam == localIsRed || !av.Root || !av.Root.gameObject.activeSelf || pulse.HasHit(av))
                    continue;

                if (av.ShieldActive && av.ShieldVisual &&
                    ArenaSpace.IntersectShield(ray, av.ShieldVisual.transform.localPosition,
                        av.ShieldVisual.transform.localRotation * Vector3.forward, hitDistance, out float sDist))
                {
                    hitDistance = sDist;
                    bestAvatar = av;
                }

                Vector3 headPos = new Vector3(av.Root.localPosition.x, av.HeadY, av.Root.localPosition.z);
                float chestY = Mathf.Max(0.55f, av.HeadY - 0.36f);
                Vector3 chestCenter = new Vector3(av.Root.localPosition.x, chestY, av.Root.localPosition.z);
                if (ArenaSpace.Intersect(ray, chestCenter, 0.48f + pulse.Radius, hitDistance, out float bDist))
                {
                    hitDistance = bDist;
                    bestAvatar = av;
                }
                if (ArenaSpace.Intersect(ray, headPos, 0.32f + pulse.Radius, hitDistance, out float hDist))
                {
                    hitDistance = hDist;
                    bestAvatar = av;
                }
            }

            if (bestAvatar == null)
                return false;

            // Server _tick_orbs is authoritative for PvP damage, shield blocks, scoring, and VFX/SFX via MSG_HIT;
            // terminate local visual pulse cleanly on contact so it does not pass through the target.
            pulse.MarkHit(bestAvatar);
            return true;
        }

        private sealed class RemoteAvatarSlot
        {
            internal readonly string ClientId;
            internal readonly Transform Root;
            internal readonly MeshRenderer Core;
            internal readonly Transform PetalRing;
            internal readonly GameObject[] Petals;
            internal readonly GameObject ShieldVisual;
            internal readonly TextMesh NameTag;
            internal readonly bool IsRedTeam;
            internal readonly int MaxPetals;
            internal int VisiblePetals;
            internal uint ShieldRevision;
            internal int ShieldHp = 3;
            internal int MaxShieldHp = 3;
            internal bool HasFirePulse;
            internal byte FirePulse;
            internal float FireRecoilUntil;
            internal bool ShieldActive;
            internal bool HasInitialPose;
            internal float HitFlashUntil;
            internal float HeadY = 1.58f;
            internal Vector3 Head;
            internal Renderer[] BodyRenderers;
            internal bool IsPhysicalPlayer;
            internal GameObject DepthCapsule;
            internal Transform FootRing;
            internal Transform OverdriveRing;
            internal TextMesh OverloadTag;
            internal MeshRenderer NameBacking;
            internal MeshRenderer OverloadBacking;
            internal float NameWidth;
            internal float OverloadWidth;
            internal float NameClearance = 1f;
            internal float NearArmorScale = 1f;
            internal Transform[] ShoulderPlates;
            internal Vector3[] ShoulderScales;
            internal bool? Minimal;
            internal Vector3 PrevFootPos;
            internal float SmoothedSpeed;

            internal RemoteAvatarSlot(string clientId, Transform root, MeshRenderer core, Transform petalRing,
                GameObject[] petals, GameObject shieldVisual, TextMesh nameTag, bool isRedTeam, int maxPetals)
            {
                ClientId = clientId;
                Root = root;
                Core = core;
                PetalRing = petalRing;
                Petals = petals;
                ShieldVisual = shieldVisual;
                NameTag = nameTag;
                IsRedTeam = isRedTeam;
                MaxPetals = maxPetals;
                VisiblePetals = maxPetals;
            }

            internal void DestroyAll()
            {
                if (Root) UnityEngine.Object.Destroy(Root.gameObject);
                if (ShieldVisual) UnityEngine.Object.Destroy(ShieldVisual);
            }
        }
    }
}
