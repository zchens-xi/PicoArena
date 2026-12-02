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
        private int localPetals = 4;
        private string lastAppliedRoomState = "";
        private string cliMonitorRoomCode;
        private string cliMonitorScreenshotPath;
        private float cliQuitAfterSec = -1f;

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
            if (lanSync != null && lanSync.InRoom)
                lanSync.LeaveRoom();
            lastAppliedRoomState = "";
            ClearRemoteAvatars();
        }

        private void StopLanSync()
        {
            if (directorMonitor != null && directorMonitor.IsActive)
                directorMonitor.ExitMonitor();
            if (lanSync != null)
            {
                if (lanSync.InRoom)
                    lanSync.LeaveRoom();
                lanSync.Dispose();
                lanSync = null;
            }
            lastAppliedRoomState = "";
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
            if (!isDesktop)
                return;
            int team = lanSync != null ? lanSync.LocalTeam : 1;
            int slot = lanSync != null ? lanSync.LocalSlot : 0;
            float laneX = ((slot % 3) - 1) * 1.15f;
            if (team == 0)
            {
                fpsPos = new Vector3(laneX, 0f, -0.85f);
                fpsYaw = 0f;
            }
            else
            {
                fpsPos = new Vector3(laneX, 0f, 3.35f);
                fpsYaw = 180f;
            }
            fpsVelY = 0f;
            fpsEyeHeight = FpsStandHeight;
            fpsPitch = 2f;
        }

        private void UpdateDesktopFpsController(float deltaTime)
        {
            if (!desktopLanMode)
                return;

            if (Input.GetKeyDown(KeyCode.Escape))
                LockFpsCursor(false);
            else if (!fpsMouseLocked && Input.GetMouseButtonDown(0) && view.pixelRect.Contains(Input.mousePosition))
                LockFpsCursor(true);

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

            // Clamp inside active court bounds
            fpsPos.x = Mathf.Clamp(fpsPos.x, -2.75f, 2.75f);
            fpsPos.z = Mathf.Clamp(fpsPos.z, -1.45f, 4.55f);

            // Position desktop camera in ArenaRoot space
            Vector3 localHead = fpsPos + Vector3.up * fpsEyeHeight;
            view.transform.position = stage.Root.TransformPoint(localHead);
            view.transform.rotation = stage.Root.rotation * Quaternion.Euler(fpsPitch, fpsYaw, 0f);

            if (flowState != FlowState.Playing)
            {
                charging = false;
                chargeElapsed = 0f;
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);
                return;
            }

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
                    chargeElapsed += deltaTime;
                }
                else if (Input.GetMouseButtonUp(0) && charging)
                {
                    bool charged = chargeElapsed >= ChargeMinTime;
                    charging = false;
                    chargeElapsed = 0f;
                    Fire(new Ray(view.transform.position + view.transform.right * 0.14f - view.transform.up * 0.08f, view.transform.forward), charged);
                }
            }

            // Right mouse: Energy Shield
            bool wantShield = shieldHp > 0 && Input.GetMouseButton(1);
            UpdateShieldPose(wantShield, view.transform.position + view.transform.forward * 0.85f, view.transform.rotation);
        }

        private void UpdateLanMultiplayer(float deltaTime, bool pumpOnly = false)
        {
            if (lanSync == null)
                return;

            Vector3 localHead = stage.Root.InverseTransformPoint(view.transform.position);
            Quaternion localHeadRot = Quaternion.Inverse(stage.Root.rotation) * view.transform.rotation;
            Vector3 localShieldPos = shieldActive && shieldVisual ? shieldVisual.transform.localPosition : Vector3.zero;
            Quaternion localShieldRot = shieldActive && shieldVisual ? shieldVisual.transform.localRotation : Quaternion.identity;

            bool isDirector = flowState == FlowState.DirectorMonitor;
            bool sendPose = !pumpOnly && isReady && !isDirector && lanSync.InRoom &&
                (flowState == FlowState.OnlineRoomWait || flowState == FlowState.Countdown || flowState == FlowState.Playing);
            lanSync.Poll(Time.unscaledTime, sendPose, localHead, localHeadRot, shieldActive, localShieldPos, localShieldRot, localPetals, pveKoCount);

            string appState = isDirector ? "Monitor" : flowState.ToString();
            string role = isDirector ? "director" : "player";
            string mode = isDirector ? "Director"
                : selectedMode == ArenaMode.LanDuel ? "Online"
                : selectedMode == ArenaMode.PveCampaign ? "Practice"
                : "TargetDrill";
            int maxPet = selectedMode == ArenaMode.LanDuel ? onlineMaxPetals : 4;
            int maxShd = EffectiveMaxShield;
            float fps = Time.unscaledDeltaTime > 0.0001f ? (1f / Time.unscaledDeltaTime) : 60f;
            bool anchorOk = isDesktop || probe.AnchorLocated;
            lanSync.PollAnnounce(Time.unscaledTime, appState, mode, role,
                isDirector ? 0 : localPetals, maxPet,
                isDirector ? 0 : shieldHp, maxShd,
                anchorOk, fps);

            if (fpvCapture != null)
            {
                bool fpvActive = !isCapturing && !isDirector && lanSync.HasServer && isReady;
                bool highRate = flowState == FlowState.Playing || flowState == FlowState.Countdown ||
                    flowState == FlowState.PracticeSetup || flowState == FlowState.OnlineRoomWait;
                fpvCapture.Configure(view, lanSync.ServerIp, lanSync.ServerHttpPort, lanSync.LocalId, fpvActive, highRate);
            }

            if (pumpOnly || isDirector)
                return;

            if (lanSync.ConsumeRoomListChanged() && flowState == FlowState.OnlineRoomBrowse)
                RefreshOnlineRoomBrowseUI();

            if (lanSync.ConsumeRoomStateChanged())
                ApplyServerRoomState();

            if (!lanSync.InRoom)
                return;

            // Update up to 5 remote 3v3 humanoid avatars
            UpdateRemoteAvatars(deltaTime);

            if (flowState != FlowState.Playing)
                return;

            if (IsOnlineDead)
                UpdateShieldPose(false, Vector3.zero, Quaternion.identity);

            // Process incoming remote fire events (render teammate orbs as cyan friendly orbs, enemy orbs with attackerSlot & damage)
            while (lanSync.TryDequeueFire(out RemoteFireEvent fe))
            {
                bool friendly = fe.Team == lanSync.LocalTeam;
                float speed = Mathf.Clamp(onlineOrbSpeed, 8f, 24f) * (fe.Charged ? 1.15f : 0.75f);
                Material coreMat = friendly
                    ? (fe.Charged ? stage.ChargedPulse : stage.Pulse)
                    : (fe.Charged ? stage.ChargedPulse : stage.EnemyOrb);
                Material haloMat = friendly
                    ? (fe.Charged ? stage.ChargedHalo : stage.Halo)
                    : (fe.Charged ? stage.ChargedHalo : stage.EnemyHalo);
                GameObject orb = stage.Shape(stage.Root, PrimitiveType.Sphere, fe.Origin,
                    Vector3.one * (fe.Charged ? 0.24f : EnemyOrbRadius * 2f), coreMat);
                stage.Shape(orb.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.2f, haloMat);
                stage.AttachOrbRings(orb.transform, fe.Charged);
                enemyShots.Add(new EnemyShot(orb.transform, fe.Direction.normalized, speed, fe.Slot, fe.Charged ? 2 : 1, friendly));
                if (!friendly)
                    audioFx?.PlayEnemyFire();
            }

            // Drain any relayed hit broadcasts (victim-authoritative hit & server ROOM_STATE already handle petals/KO)
            while (lanSync.TryDequeueHit(out RemoteHitEvent he))
            {
                if (he.VictimId == lanSync.LocalId && localPetals <= 0)
                    ShowCallout("你已被击倒 · 正在复活...", PracticeStage.Crimson, 1.8f);
            }
        }

        private void ApplyServerRoomState()
        {
            if (lanSync.ConsumeKicked(out string kickedRoom))
            {
                lastAppliedRoomState = "";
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
                ClearRemoteAvatars();
                return;
            }

            if (room.rules != null)
            {
                onlineMaxPetals = Mathf.Clamp(room.rules.maxPetals, 1, 8);
                onlineShieldHp = Mathf.Clamp(room.rules.shieldHp, 1, 6);
                onlineDuration = Mathf.Clamp(room.rules.duration, 30, 180);
                onlineOrbSpeed = Mathf.Clamp(room.rules.orbSpeed, 8f, 24f);
                onlineWinKo = Mathf.Clamp(room.rules.winKo, 3, 15);
            }

            // Transition flow state BEFORE syncing player petals/KO so ResetMatchCounters never clobbers mid-match join values!
            bool enteredPlayingThisTick = false;
            string srvState = string.IsNullOrEmpty(room.state) ? "WAITING" : room.state.ToUpperInvariant();
            if (srvState == "WAITING")
            {
                if (flowState == FlowState.OnlineRoomBrowse || (flowState != FlowState.OnlineRoomWait && lastAppliedRoomState != "WAITING"))
                    EnterOnlineRoomWait();
                else if (flowState == FlowState.OnlineRoomWait)
                    RefreshOnlineRoomWaitUI();
                shieldHp = EffectiveMaxShield;
            }
            else if (srvState == "COUNTDOWN")
            {
                if (flowState != FlowState.Countdown || lastAppliedRoomState != "COUNTDOWN")
                    BeginOnlineMatchCountdown(room.countdown);
                else
                    countdownRemaining = Mathf.Max(0f, room.countdown);
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            }
            else if (srvState == "PLAYING")
            {
                if (flowState != FlowState.Playing || lastAppliedRoomState != "PLAYING")
                {
                    enteredPlayingThisTick = flowState != FlowState.Playing;
                    BeginOnlineMatchPlaying();
                }
                roundTime = Mathf.Clamp(onlineDuration - room.timeLeft, 0f, onlineDuration);
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            }
            else if (srvState == "SUMMARY")
            {
                // Only enter summary on transition so clicking Leave/Back is never bounced back by 2Hz heartbeats
                if (lastAppliedRoomState != "SUMMARY" && flowState != FlowState.Summary)
                {
                    bool won = room.winner == lanSync.LocalTeam || (room.winner < 0 && (lanSync.LocalTeam == 0 ? room.blueScore >= room.redScore : room.redScore >= room.blueScore));
                    string reason = $"蓝队 {room.blueScore} - {room.redScore} 红队";
                    EnterSummary(won, reason);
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
                        localPetals = p.petals;
                        pveKoCount = p.ko;
                        if (flowState == FlowState.Playing)
                        {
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
        }

        private void UpdateRemoteAvatars(float deltaTime)
        {
            RoomStateDto room = lanSync.CurrentRoom;
            if (room == null || room.players == null)
                return;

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

                bool showAvatar = (flowState == FlowState.Countdown || flowState == FlowState.Playing) && p.alive;
                if (avatar.Root.gameObject.activeSelf != showAvatar)
                    avatar.Root.gameObject.SetActive(showAvatar);

                if (lanSync.RemotePoses.TryGetValue(p.id, out RemotePoseState pose) && pose.Valid)
                {
                    avatar.HeadY = pose.HeadPos.y;
                    float crouchRatio = Mathf.Clamp(pose.HeadPos.y / 1.58f, 0.55f, 1.15f);
                    Vector3 footTarget = new Vector3(pose.HeadPos.x, Mathf.Max(0f, pose.HeadPos.y - 1.58f), pose.HeadPos.z);
                    Quaternion yawTarget = Quaternion.Euler(0f, pose.HeadRot.eulerAngles.y, 0f);
                    if (!avatar.HasInitialPose)
                    {
                        avatar.Root.localPosition = footTarget;
                        avatar.Root.localRotation = yawTarget;
                        avatar.PrevFootPos = footTarget;
                        avatar.HasInitialPose = true;
                    }
                    else
                    {
                        avatar.Root.localPosition = Vector3.Lerp(avatar.Root.localPosition, footTarget, 1f - Mathf.Exp(-14f * deltaTime));
                        avatar.Root.localRotation = Quaternion.Slerp(avatar.Root.localRotation, yawTarget, 1f - Mathf.Exp(-14f * deltaTime));
                    }

                    Vector3 deltaXZ = avatar.Root.localPosition - avatar.PrevFootPos;
                    deltaXZ.y = 0f;
                    float instSpeed = deltaTime > 0.0001f ? deltaXZ.magnitude / deltaTime : 0f;
                    avatar.SmoothedSpeed = Mathf.Lerp(avatar.SmoothedSpeed, instSpeed, 1f - Mathf.Exp(-10f * deltaTime));
                    avatar.PrevFootPos = avatar.Root.localPosition;

                    if (showAvatar)
                        stage.AnimateHumanoid(avatar.Root, stageTime * 6f, avatar.SmoothedSpeed, crouchRatio, 0f, 0f);

                    avatar.ShieldActive = showAvatar && pose.ShieldActive;
                    if (avatar.ShieldVisual)
                    {
                        if (avatar.ShieldVisual.activeSelf != avatar.ShieldActive)
                            avatar.ShieldVisual.SetActive(avatar.ShieldActive);
                        if (avatar.ShieldActive)
                        {
                            avatar.ShieldVisual.transform.localPosition = Vector3.Lerp(
                                avatar.ShieldVisual.transform.localPosition, pose.ShieldPos, 1f - Mathf.Exp(-20f * deltaTime));
                            avatar.ShieldVisual.transform.localRotation = Quaternion.Slerp(
                                avatar.ShieldVisual.transform.localRotation, pose.ShieldRot, 1f - Mathf.Exp(-20f * deltaTime));
                        }
                    }
                }
                else
                {
                    // Fallback standby position before first pose packet arrives
                    if (!avatar.HasInitialPose)
                    {
                        float laneX = ((p.slot % 3) - 1) * 1.15f;
                        avatar.Root.localPosition = new Vector3(laneX, 0f, isRed ? 3.35f : -0.85f);
                        avatar.Root.localRotation = Quaternion.Euler(0f, isRed ? 180f : 0f, 0f);
                    }
                    if (avatar.ShieldVisual && avatar.ShieldVisual.activeSelf)
                        avatar.ShieldVisual.SetActive(false);
                }

                if (avatar.PetalRing)
                    avatar.PetalRing.localRotation = Quaternion.Euler(0f, 0f, stageTime * 68f);

                if (avatar.VisiblePetals != p.petals)
                {
                    avatar.VisiblePetals = p.petals;
                    for (int k = 0; k < avatar.Petals.Length; k++)
                        if (avatar.Petals[k]) avatar.Petals[k].SetActive(k < p.petals);
                }

                if (avatar.NameTag)
                    avatar.NameTag.transform.rotation = ArenaSpace.SafeLookRotation(
                        avatar.NameTag.transform.position - view.transform.position, Vector3.up, avatar.NameTag.transform.rotation);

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
            GameObject shield = stage.CreateShieldVisual(stage.Root);
            TextMesh tag = CreateWorldLabel(root, string.IsNullOrEmpty(displayName) ? clientId : displayName,
                new Vector3(0f, 1.92f, 0f), 0.11f, isRedTeam ? PracticeStage.Crimson : PracticeStage.Cyan);
            return new RemoteAvatarSlot(clientId, root, core, petalRing, petals, shield, tag, isRedTeam, maxPetals);
        }

        private bool TryHitRemotePlayer(Ray ray, float travel, Pulse pulse, out float hitDistance)
        {
            hitDistance = travel;
            if (lanSync == null || !lanSync.InRoom || flowState != FlowState.Playing || remoteAvatars.Count == 0)
                return false;

            bool localIsRed = lanSync.LocalTeam == 1;
            RemoteAvatarSlot bestAvatar = null;
            bool bestWasShield = false;

            foreach (KeyValuePair<string, RemoteAvatarSlot> kv in remoteAvatars)
            {
                RemoteAvatarSlot av = kv.Value;
                if (av.IsRedTeam == localIsRed || !av.Root || !av.Root.gameObject.activeSelf || pulse.HasHit(av))
                    continue;

                if (av.ShieldActive && av.ShieldVisual &&
                    ArenaSpace.Intersect(ray, av.ShieldVisual.transform.localPosition, 0.52f + pulse.Radius, hitDistance, out float sDist))
                {
                    hitDistance = sDist;
                    bestAvatar = av;
                    bestWasShield = true;
                }

                Vector3 headPos = new Vector3(av.Root.localPosition.x, av.HeadY, av.Root.localPosition.z);
                float chestY = Mathf.Max(0.55f, av.HeadY - 0.36f);
                Vector3 chestCenter = new Vector3(av.Root.localPosition.x, chestY, av.Root.localPosition.z);
                if (ArenaSpace.Intersect(ray, chestCenter, 0.48f + pulse.Radius, hitDistance, out float bDist))
                {
                    hitDistance = bDist;
                    bestAvatar = av;
                    bestWasShield = false;
                }
                if (ArenaSpace.Intersect(ray, headPos, 0.32f + pulse.Radius, hitDistance, out float hDist))
                {
                    hitDistance = hDist;
                    bestAvatar = av;
                    bestWasShield = false;
                }
            }

            if (bestAvatar == null)
                return false;

            pulse.MarkHit(bestAvatar);
            Vector3 pt = ray.GetPoint(hitDistance);
            if (bestWasShield)
            {
                ShowImpact(pt, PracticeStage.ShieldBlue, 1.3f);
                audioFx?.PlayShieldBlock();
                return true;
            }

            // Victim-authoritative hit sync: show crisp local visual/audio feedback; victim reports confirmed body hit after shield check!
            bestAvatar.HitFlashUntil = stageTime + 0.12f;
            hits++;
            chain = ActiveChain + 1;
            if (chain > maxChain) maxChain = chain;
            lastHit = stageTime;
            lastImpact = pt;
            AddUlt(pulse.Charged ? 22f : 15f);

            int dmg = pulse.Charged ? 2 : 1;
            bool willKo = bestAvatar.VisiblePetals > 0 && bestAvatar.VisiblePetals - dmg <= 0;
            if (willKo)
            {
                score += 300;
                lastPopupText = "击倒! +300";
                lastPopupColor = PracticeStage.Gold;
                SpawnPopup3D("击倒! +300", PracticeStage.Gold, pt);
                ShowImpact(pt, PracticeStage.Crimson, 1.9f);
                audioFx?.PlayBlast();
                ShowCallout("成功击倒对手！", PracticeStage.Gold, 1.4f);
                SendHaptic(XRNode.RightHand, 0.9f, 0.16f);
            }
            else
            {
                score += pulse.Charged ? 150 : 75;
                lastPopupText = pulse.Charged ? "重击命中!" : "命中!";
                lastPopupColor = PracticeStage.Amber;
                SpawnPopup3D(lastPopupText, PracticeStage.Amber, pt);
                ShowImpact(pt, PracticeStage.Amber, pulse.Charged ? 1.4f : 1.0f);
                audioFx?.PlayHit(chain);
                SendHaptic(XRNode.RightHand, 0.55f, 0.08f);
            }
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
            internal bool ShieldActive;
            internal bool HasInitialPose;
            internal float HitFlashUntil;
            internal float HeadY = 1.58f;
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
