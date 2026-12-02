using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;

namespace PicoArena
{
    internal enum DirectorCameraMode
    {
        FreeCruise = 0,
        PlayerFpv = 1,
        OverShoulder = 2,
        MultiWall = 3
    }

    [Serializable, Preserve]
    internal sealed class SpectatorPlayerDto
    {
        public string id = "";
        public string name = "";
        public string device = "PICO";
        public int team;
        public int slot;
        public int petals = 4;
        public int maxPetals = 4;
        public int ko;
        public bool alive = true;
        public float respawnIn;
        public bool invuln;
        public float invulnIn;
        public bool isBot;
        public float hitFlash;
        public float lastPoseGapMs;
        public float lastSeenMs;
        public string freshness = "LIVE";
        public bool hasFpv;
        public float fpvUpdatedMs;
        public float[] headPos = Array.Empty<float>();
        public float[] headRot = Array.Empty<float>();
        public bool shieldActive;
        public float[] shieldPos = Array.Empty<float>();
        public float[] shieldRot = Array.Empty<float>();
    }

    [Serializable, Preserve]
    internal sealed class SpectatorOrbDto
    {
        public int id;
        public int team;
        public bool charged;
        public float[] pos = Array.Empty<float>();
        public float[] dir = Array.Empty<float>();
        public float age;
    }

    [Serializable, Preserve]
    internal sealed class SpectatorImpactDto
    {
        public int id;
        public float[] pos = Array.Empty<float>();
        public string kind = "hit";
        public int team;
        public float age;
        public float ttl = 0.55f;
    }

    [Serializable, Preserve]
    internal sealed class SpectatorEventDto
    {
        public double t;
        public string kind = "info";
        public string text = "";
    }

    [Serializable, Preserve]
    internal sealed class SpectatorStateDto
    {
        public string error = "";
        public string code = "";
        public string state = "WAITING";
        public float countdown;
        public float timeLeft;
        public RoomRulesDto rules = new RoomRulesDto();
        public int blueScore;
        public int redScore;
        public int winner = -1;
        public SpectatorPlayerDto[] players = Array.Empty<SpectatorPlayerDto>();
        public SpectatorOrbDto[] orbs = Array.Empty<SpectatorOrbDto>();
        public SpectatorImpactDto[] impacts = Array.Empty<SpectatorImpactDto>();
        public SpectatorEventDto[] events = Array.Empty<SpectatorEventDto>();
        public DeviceInfoDto[] devices = Array.Empty<DeviceInfoDto>();
    }

    [Serializable, Preserve]
    internal sealed class MonitorRoomEntryDto
    {
        public string code = "";
        public int count;
        public int max = 6;
        public string state = "WAITING";
        public RoomRulesDto rules = new RoomRulesDto();
        public int blueScore;
        public int redScore;
        public float timeLeft;
    }

    [Serializable, Preserve]
    internal sealed class MonitorRoomsResponseDto
    {
        public MonitorRoomEntryDto[] rooms = Array.Empty<MonitorRoomEntryDto>();
    }

    internal sealed class ArenaDirectorMonitor : MonoBehaviour
    {
        private static readonly Color Ink = new Color32(8, 18, 29, 238);
        private static readonly Color InkSoft = new Color32(12, 26, 42, 212);
        private static readonly Color Line = new Color32(45, 78, 98, 255);
        private static readonly Color Muted = new Color32(151, 179, 193, 255);
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private Camera viewCam;
        private PracticeStage stage;
        private Shader glowShader;
        private Action onExitRequested;

        private bool active;
        private bool destroyed;
        private string serverHost = "127.0.0.1";
        private int serverHttpPort = ArenaLanSync.DefaultHttpPort;
        private string currentRoomCode = "4829";
        private string serverHostInput = "127.0.0.1";
        private string serverPortInput = "8765";

        private DirectorCameraMode cameraMode = DirectorCameraMode.FreeCruise;
        private string selectedPlayerId = "";
        private string autoLockedPlayerId = "";
        private bool fpvFullscreen;
        private bool panelCollapsed;

        // Cruise camera state (in stage.Root local space)
        private Vector3 cruisePos = new Vector3(0f, 3.05f, -3.15f);
        private float cruiseYaw;
        private float cruisePitch = 23f;
        private Vector3 chaseCamPos = new Vector3(0f, 2.2f, -2.0f);
        private Quaternion chaseCamRot = Quaternion.identity;
        private bool chaseInitialized;

        // Room creator form fields
        private string createCodeInput = "5100";
        private int rulePetals = 4;
        private int ruleShield = 3;
        private int ruleDuration = 80;
        private int ruleOrbSpeed = 16;
        private int ruleWinKo = 5;
        private int createDemoCount = 2;

        // Network & SSE state
        private HttpClient apiClient;
        private HttpClient sseClient;
        private CancellationTokenSource streamCts;
        private int streamGeneration;
        private readonly object stateLock = new object();
        private string latestSseJson;
        private string latestRoomsJson;
        private string latestDevicesJson;
        private volatile bool sseConnected;
        private SpectatorStateDto currentSnapshot;
        private readonly List<MonitorRoomEntryDto> roomsList = new List<MonitorRoomEntryDto>();
        private readonly List<DeviceInfoDto> devicesList = new List<DeviceInfoDto>();
        private readonly Dictionary<string, DeviceInfoDto> deviceById = new Dictionary<string, DeviceInfoDto>();
        private string statusToast = "";
        private Color statusToastColor = PracticeStage.Cyan;
        private float statusToastUntil;

        // 3D Scene pools
        private readonly Dictionary<string, MonitorPlayerSlot> playerSlots = new Dictionary<string, MonitorPlayerSlot>();
        private readonly List<string> staleIds = new List<string>();
        private readonly Dictionary<int, MonitorOrbSlot> orbSlots = new Dictionary<int, MonitorOrbSlot>();
        private readonly List<int> staleOrbIds = new List<int>();
        private readonly Dictionary<int, MonitorImpactSlot> impactSlots = new Dictionary<int, MonitorImpactSlot>();
        private readonly List<int> staleImpactIds = new List<int>();
        private Material arLineMaterial;
        private readonly MaterialPropertyBlock sharedProps = new MaterialPropertyBlock();

        // FPV live image textures
        private readonly Dictionary<string, FpvTextureEntry> fpvTextures = new Dictionary<string, FpvTextureEntry>();
        private readonly ConcurrentQueue<FpvFetchResult> completedFpvFetches = new ConcurrentQueue<FpvFetchResult>();
        private readonly ConcurrentQueue<PendingRestUiAction> pendingRestActions = new ConcurrentQueue<PendingRestUiAction>();
        private float nextFpvPollAt;

        // GUI state
        private GUIStyle headingStyle;
        private GUIStyle bodyStyle;
        private GUIStyle smallStyle;
        private GUIStyle buttonStyle;
        private Vector2 panelScroll;
        private Rect lastPanelRect = new Rect(16, 16, 372, 760);

        internal bool IsActive => active;
        internal string CurrentRoomCode => currentRoomCode;

        internal void Initialize(Camera cam, PracticeStage practiceStage, Shader practiceGlowShader, Action onExit)
        {
            viewCam = cam;
            stage = practiceStage;
            glowShader = practiceGlowShader;
            onExitRequested = onExit;

            if (apiClient == null)
                apiClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(2200) };
            if (sseClient == null)
                sseClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            if (arLineMaterial == null && glowShader != null)
            {
                arLineMaterial = new Material(glowShader) { color = PracticeStage.Cyan };
                arLineMaterial.SetFloat("_FresnelBoost", 0f);
                arLineMaterial.SetFloat("_PulseSpeed", 0f);
                arLineMaterial.SetFloat("_PulseAmount", 0f);
            }
        }

        internal void SetEndpoint(string host, int httpPort, string roomCode = null)
        {
            if (!string.IsNullOrEmpty(host))
            {
                serverHost = host.Trim();
                serverHostInput = serverHost;
            }
            if (httpPort > 0)
            {
                serverHttpPort = httpPort;
                serverPortInput = serverHttpPort.ToString(CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrEmpty(roomCode))
                currentRoomCode = roomCode.Trim();

            if (active)
                RestartBackgroundLoops();
        }

        internal void EnterMonitor(string host, int httpPort, string roomCode = null)
        {
            if (!string.IsNullOrEmpty(host))
            {
                serverHost = host.Trim();
                serverHostInput = serverHost;
            }
            if (httpPort > 0)
            {
                serverHttpPort = httpPort;
                serverPortInput = serverHttpPort.ToString(CultureInfo.InvariantCulture);
            }
            if (!string.IsNullOrEmpty(roomCode))
                currentRoomCode = roomCode.Trim();

            active = true;
            cameraMode = DirectorCameraMode.FreeCruise;
            fpvFullscreen = false;
            cruisePos = new Vector3(0f, 3.05f, -3.15f);
            cruiseYaw = 0f;
            cruisePitch = 23f;
            chaseInitialized = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            SetToast($"导播监控台已连接 {serverHost}:{serverHttpPort}", PracticeStage.Cyan, 2.5f);
            RestartBackgroundLoops();
        }

        internal void ExitMonitor()
        {
            active = false;
            StopBackgroundLoops();
            ClearAll3DVisuals();
            ClearFpvTextures();
            while (pendingRestActions.TryDequeue(out _)) { }
            lock (stateLock)
            {
                latestSseJson = null;
                latestRoomsJson = null;
                latestDevicesJson = null;
            }
            currentSnapshot = null;
            sseConnected = false;
        }

        private void RestartBackgroundLoops()
        {
            StopBackgroundLoops();
            if (!active || destroyed)
                return;

            streamCts = new CancellationTokenSource();
            int gen = ++streamGeneration;
            CancellationToken token = streamCts.Token;
            string host = serverHost;
            int port = serverHttpPort;
            string code = currentRoomCode;

            Task.Run(() => RunSseLoopAsync(gen, host, port, code, token), token);
            Task.Run(() => RunMetaPollLoopAsync(gen, host, port, token), token);
        }

        private void StopBackgroundLoops()
        {
            streamGeneration++;
            if (streamCts != null)
            {
                try { streamCts.Cancel(); } catch { }
                try { streamCts.Dispose(); } catch { }
                streamCts = null;
            }
        }

        private async Task RunSseLoopAsync(int gen, string host, int port, string roomCode, CancellationToken token)
        {
            while (!token.IsCancellationRequested && !destroyed && gen == streamGeneration)
            {
                string codeParam = string.IsNullOrEmpty(roomCode) ? "" : Uri.EscapeDataString(roomCode);
                string url = $"http://{host}:{port}/api/stream?code={codeParam}";
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    using (HttpResponseMessage resp = await sseClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        resp.EnsureSuccessStatusCode();
                        sseConnected = true;
                        using (Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                        {
                            while (!token.IsCancellationRequested && gen == streamGeneration)
                            {
                                string line = await reader.ReadLineAsync().ConfigureAwait(false);
                                if (line == null)
                                    break;
                                if (line.StartsWith("data: ", StringComparison.Ordinal))
                                {
                                    string json = line.Substring(6).Trim();
                                    if (!string.IsNullOrEmpty(json))
                                    {
                                        lock (stateLock)
                                            latestSseJson = json;
                                    }
                                }
                            }
                        }
                    }
                }
                catch
                {
                    sseConnected = false;
                }

                if (token.IsCancellationRequested || destroyed || gen != streamGeneration)
                    break;
                try { await Task.Delay(750, token).ConfigureAwait(false); } catch { break; }
            }
            sseConnected = false;
        }

        private async Task RunMetaPollLoopAsync(int gen, string host, int port, CancellationToken token)
        {
            while (!token.IsCancellationRequested && !destroyed && gen == streamGeneration)
            {
                try
                {
                    string roomsJson = await apiClient.GetStringAsync($"http://{host}:{port}/api/rooms").ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(roomsJson))
                    {
                        lock (stateLock)
                            latestRoomsJson = roomsJson;
                    }
                }
                catch
                {
                }

                try
                {
                    string devJson = await apiClient.GetStringAsync($"http://{host}:{port}/api/devices").ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(devJson))
                    {
                        lock (stateLock)
                            latestDevicesJson = devJson;
                    }
                }
                catch
                {
                }

                if (!sseConnected && !string.IsNullOrEmpty(currentRoomCode))
                {
                    try
                    {
                        string stJson = await apiClient.GetStringAsync($"http://{host}:{port}/api/state?code={Uri.EscapeDataString(currentRoomCode)}").ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(stJson))
                        {
                            lock (stateLock)
                                latestSseJson = stJson;
                        }
                    }
                    catch
                    {
                    }
                }

                try { await Task.Delay(900, token).ConfigureAwait(false); } catch { break; }
            }
        }

        private void Update()
        {
            if (!active || stage == null || viewCam == null)
                return;

            DrainPendingRestActions();
            DrainNetworkPayloads();
            DrainCompletedFpvTextures();
            HandleHotkeys();
            Update3DPlayersAndArOverlays(Time.deltaTime);
            Update3DOrbsAndImpacts();
            UpdateDirectorCamera(Time.deltaTime);
            PollVisibleFpvFrames();
        }

        private void DrainNetworkPayloads()
        {
            string sseJson = null;
            string roomsJson = null;
            string devicesJson = null;
            lock (stateLock)
            {
                if (latestSseJson != null)
                {
                    sseJson = latestSseJson;
                    latestSseJson = null;
                }
                if (latestRoomsJson != null)
                {
                    roomsJson = latestRoomsJson;
                    latestRoomsJson = null;
                }
                if (latestDevicesJson != null)
                {
                    devicesJson = latestDevicesJson;
                    latestDevicesJson = null;
                }
            }

            if (!string.IsNullOrEmpty(roomsJson))
            {
                try
                {
                    MonitorRoomsResponseDto dto = JsonUtility.FromJson<MonitorRoomsResponseDto>(roomsJson);
                    if (dto != null && dto.rooms != null)
                    {
                        roomsList.Clear();
                        for (int i = 0; i < dto.rooms.Length; i++)
                            if (dto.rooms[i] != null && !string.IsNullOrEmpty(dto.rooms[i].code))
                                roomsList.Add(dto.rooms[i]);

                        // If currentRoomCode is missing or no_room, auto-select first available room
                        if ((currentSnapshot == null || !string.IsNullOrEmpty(currentSnapshot.error)) && roomsList.Count > 0)
                        {
                            bool found = false;
                            for (int i = 0; i < roomsList.Count; i++)
                            {
                                if (roomsList[i].code == currentRoomCode)
                                {
                                    found = true;
                                    break;
                                }
                            }
                            if (!found)
                            {
                                currentRoomCode = roomsList[0].code;
                                RestartBackgroundLoops();
                            }
                        }
                    }
                }
                catch
                {
                }
            }

            if (!string.IsNullOrEmpty(devicesJson))
            {
                try
                {
                    DeviceListDto devDto = JsonUtility.FromJson<DeviceListDto>(devicesJson);
                    if (devDto != null && devDto.devices != null)
                        ApplyDevicesSnapshot(devDto.devices);
                }
                catch
                {
                }
            }

            if (!string.IsNullOrEmpty(sseJson))
            {
                try
                {
                    SpectatorStateDto snap = JsonUtility.FromJson<SpectatorStateDto>(sseJson);
                    if (snap != null)
                    {
                        if (snap.devices != null && snap.devices.Length > 0)
                            ApplyDevicesSnapshot(snap.devices);

                        if (string.IsNullOrEmpty(snap.error) && !string.IsNullOrEmpty(snap.code))
                        {
                            currentSnapshot = snap;
                            EnsureValidSelectedPlayer();
                        }
                        else if (snap.error == "no_room")
                        {
                            currentSnapshot = snap;
                        }
                    }
                }
                catch
                {
                }
            }
        }

        private void ApplyDevicesSnapshot(DeviceInfoDto[] devices)
        {
            devicesList.Clear();
            deviceById.Clear();
            for (int i = 0; i < devices.Length; i++)
            {
                DeviceInfoDto d = devices[i];
                if (d == null || string.IsNullOrEmpty(d.id))
                    continue;
                devicesList.Add(d);
                deviceById[d.id] = d;
            }
        }

        private void EnsureValidSelectedPlayer()
        {
            if (currentSnapshot == null || currentSnapshot.players == null || currentSnapshot.players.Length == 0)
            {
                selectedPlayerId = "";
                return;
            }
            for (int i = 0; i < currentSnapshot.players.Length; i++)
            {
                if (currentSnapshot.players[i] != null && currentSnapshot.players[i].id == selectedPlayerId)
                    return;
            }
            selectedPlayerId = currentSnapshot.players[0].id;
        }

        private void HandleHotkeys()
        {
            if (!Application.isFocused)
                return;
            if (GUIUtility.keyboardControl != 0)
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                    GUIUtility.keyboardControl = 0;
                return;
            }

            if (Input.GetKeyDown(KeyCode.Alpha1))
                SetCameraMode(DirectorCameraMode.FreeCruise);
            else if (Input.GetKeyDown(KeyCode.Alpha2))
                SetCameraMode(DirectorCameraMode.PlayerFpv);
            else if (Input.GetKeyDown(KeyCode.Alpha3))
                SetCameraMode(DirectorCameraMode.OverShoulder);
            else if (Input.GetKeyDown(KeyCode.Alpha4))
                SetCameraMode(DirectorCameraMode.MultiWall);
            else if (Input.GetKeyDown(KeyCode.Tab))
                SetCameraMode((DirectorCameraMode)(((int)cameraMode + 1) % 4));
            else if (Input.GetKeyDown(KeyCode.LeftBracket) || Input.GetKeyDown(KeyCode.LeftArrow))
                CycleSelectedPlayer(-1);
            else if (Input.GetKeyDown(KeyCode.RightBracket) || Input.GetKeyDown(KeyCode.RightArrow))
                CycleSelectedPlayer(1);
            else if (Input.GetKeyDown(KeyCode.F))
            {
                if (cameraMode == DirectorCameraMode.PlayerFpv)
                    fpvFullscreen = !fpvFullscreen;
                else
                    panelCollapsed = !panelCollapsed;
            }
            else if (Input.GetKeyDown(KeyCode.Escape))
            {
                onExitRequested?.Invoke();
            }
        }

        private void SetCameraMode(DirectorCameraMode mode)
        {
            cameraMode = mode;
            if (mode != DirectorCameraMode.PlayerFpv)
                fpvFullscreen = false;
            if ((mode == DirectorCameraMode.PlayerFpv || mode == DirectorCameraMode.OverShoulder) &&
                !string.IsNullOrEmpty(autoLockedPlayerId))
            {
                selectedPlayerId = autoLockedPlayerId;
            }
            EnsureValidSelectedPlayer();
            chaseInitialized = false;
        }

        private void CycleSelectedPlayer(int delta)
        {
            if (currentSnapshot == null || currentSnapshot.players == null || currentSnapshot.players.Length == 0)
                return;
            int idx = 0;
            for (int i = 0; i < currentSnapshot.players.Length; i++)
            {
                if (currentSnapshot.players[i].id == selectedPlayerId)
                {
                    idx = i;
                    break;
                }
            }
            int next = (idx + delta + currentSnapshot.players.Length) % currentSnapshot.players.Length;
            selectedPlayerId = currentSnapshot.players[next].id;
            chaseInitialized = false;
        }

        private void Update3DPlayersAndArOverlays(float deltaTime)
        {
            if (currentSnapshot == null || currentSnapshot.players == null || !string.IsNullOrEmpty(currentSnapshot.error))
            {
                ClearPlayerSlots();
                return;
            }

            staleIds.Clear();
            foreach (string id in playerSlots.Keys)
                staleIds.Add(id);

            float now = Time.unscaledTime;
            int maxPetals = currentSnapshot.rules != null ? Mathf.Max(1, currentSnapshot.rules.maxPetals) : 4;

            for (int i = 0; i < currentSnapshot.players.Length; i++)
            {
                SpectatorPlayerDto p = currentSnapshot.players[i];
                if (p == null || string.IsNullOrEmpty(p.id))
                    continue;
                staleIds.Remove(p.id);

                bool isRed = p.team == 1;
                if (!playerSlots.TryGetValue(p.id, out MonitorPlayerSlot slot) || slot.IsRedTeam != isRed || slot.MaxPetals != maxPetals)
                {
                    if (slot != null)
                        slot.DestroyAll();
                    slot = CreateMonitorPlayerSlot(p, isRed, maxPetals);
                    playerSlots[p.id] = slot;
                }

                slot.LatestDto = p;
                Vector3 headPos = ToVec3(p.headPos, new Vector3(((p.slot % 3) - 1) * 1.15f, 1.58f, isRed ? 3.35f : -0.85f));
                Quaternion headRot = ToQuat(p.headRot, Quaternion.Euler(0f, isRed ? 180f : 0f, 0f));

                if (!slot.HasInitialPose)
                {
                    slot.SmoothedHeadPos = headPos;
                    slot.SmoothedHeadRot = headRot;
                    slot.PrevFootPos = new Vector3(headPos.x, Mathf.Max(0f, headPos.y - 1.58f), headPos.z);
                    slot.HasInitialPose = true;
                }
                else
                {
                    float t = 1f - Mathf.Exp(-16f * deltaTime);
                    slot.SmoothedHeadPos = Vector3.Lerp(slot.SmoothedHeadPos, headPos, t);
                    slot.SmoothedHeadRot = Quaternion.Slerp(slot.SmoothedHeadRot, headRot, t);
                }

                bool hideSelfHeadModel = cameraMode == DirectorCameraMode.PlayerFpv && p.id == selectedPlayerId;
                bool showBody = p.alive && !hideSelfHeadModel;
                if (slot.Root.gameObject.activeSelf != showBody)
                    slot.Root.gameObject.SetActive(showBody);

                Vector3 footPos = new Vector3(slot.SmoothedHeadPos.x, Mathf.Max(0f, slot.SmoothedHeadPos.y - 1.58f), slot.SmoothedHeadPos.z);
                Quaternion yawRot = Quaternion.Euler(0f, slot.SmoothedHeadRot.eulerAngles.y, 0f);
                slot.Root.localPosition = footPos;
                slot.Root.localRotation = yawRot;

                Vector3 deltaXZ = footPos - slot.PrevFootPos;
                deltaXZ.y = 0f;
                float instSpeed = deltaTime > 0.0001f ? deltaXZ.magnitude / deltaTime : 0f;
                slot.SmoothedSpeed = Mathf.Lerp(slot.SmoothedSpeed, instSpeed, 1f - Mathf.Exp(-10f * deltaTime));
                slot.PrevFootPos = footPos;

                float crouchRatio = Mathf.Clamp(slot.SmoothedHeadPos.y / 1.58f, 0.55f, 1.15f);
                if (showBody)
                    stage.AnimateHumanoid(slot.Root, now * 6f, slot.SmoothedSpeed, crouchRatio, 0f, 0f);

                if (slot.PetalRing)
                    slot.PetalRing.localRotation = Quaternion.Euler(0f, 0f, now * 68f);

                if (slot.VisiblePetals != p.petals)
                {
                    slot.VisiblePetals = p.petals;
                    for (int k = 0; k < slot.Petals.Length; k++)
                        if (slot.Petals[k]) slot.Petals[k].SetActive(k < p.petals);
                }

                if (slot.Core)
                {
                    Material desired = p.hitFlash > 0.01f ? stage.Pulse : (isRed ? stage.EnemyOrb : stage.VrAccent);
                    if (slot.Core.sharedMaterial != desired)
                        slot.Core.sharedMaterial = desired;
                }

                bool showShield = showBody && p.shieldActive;
                if (slot.ShieldVisual)
                {
                    if (slot.ShieldVisual.activeSelf != showShield)
                        slot.ShieldVisual.SetActive(showShield);
                    if (showShield)
                    {
                        Vector3 sPos = ToVec3(p.shieldPos, slot.SmoothedHeadPos + (slot.SmoothedHeadRot * Vector3.forward) * 0.72f);
                        Quaternion sRot = ToQuat(p.shieldRot, slot.SmoothedHeadRot);
                        slot.ShieldVisual.transform.localPosition = sPos;
                        slot.ShieldVisual.transform.localRotation = sRot;
                        stage.UpdateShieldColor(slot.ShieldVisual, currentSnapshot.rules != null ? currentSnapshot.rules.shieldHp : 3,
                            currentSnapshot.rules != null ? currentSnapshot.rules.shieldHp : 3, now);
                    }
                }

                // Update AR overlays (FOV Frustum, Sight Ray + Hit Reticle, Floor Tactical Ring + Tag)
                bool isLocked = p.id == selectedPlayerId || (cameraMode == DirectorCameraMode.FreeCruise && p.id == autoLockedPlayerId);
                UpdatePlayerArOverlays(slot, p, isRed, isLocked, hideSelfHeadModel, now);
            }

            for (int i = 0; i < staleIds.Count; i++)
            {
                string goneId = staleIds[i];
                if (playerSlots.TryGetValue(goneId, out MonitorPlayerSlot gone))
                {
                    gone.DestroyAll();
                    playerSlots.Remove(goneId);
                }
            }
        }

        private void UpdatePlayerArOverlays(MonitorPlayerSlot slot, SpectatorPlayerDto p, bool isRed, bool isLocked, bool hideSelfHeadModel, float now)
        {
            bool showAr = p.alive && !hideSelfHeadModel;
            if (slot.ArRoot.gameObject.activeSelf != showAr)
                slot.ArRoot.gameObject.SetActive(showAr);
            if (!showAr)
                return;

            Color teamColor = isRed ? PracticeStage.Crimson : PracticeStage.Cyan;
            Color arColor = isLocked ? PracticeStage.Gold : teamColor;

            // 1) Holographic FOV Pyramid Frustum
            Vector3 head = slot.SmoothedHeadPos;
            Quaternion hRot = slot.SmoothedHeadRot;
            Vector3 fwd = hRot * Vector3.forward;
            Vector3 right = hRot * Vector3.right;
            Vector3 up = hRot * Vector3.up;

            const float range = 2.05f;
            float halfW = range * Mathf.Tan(21f * Mathf.Deg2Rad);
            float halfH = range * Mathf.Tan(13f * Mathf.Deg2Rad);
            Vector3 centerFar = head + fwd * range;
            Vector3 tl = centerFar - right * halfW + up * halfH;
            Vector3 tr = centerFar + right * halfW + up * halfH;
            Vector3 br = centerFar + right * halfW - up * halfH;
            Vector3 bl = centerFar - right * halfW - up * halfH;

            slot.FovFrustum.SetPosition(0, head);
            slot.FovFrustum.SetPosition(1, tl);
            slot.FovFrustum.SetPosition(2, tr);
            slot.FovFrustum.SetPosition(3, br);
            slot.FovFrustum.SetPosition(4, bl);
            slot.FovFrustum.SetPosition(5, tl);
            slot.FovFrustum.SetPosition(6, head);
            slot.FovFrustum.SetPosition(7, tr);
            slot.FovFrustum.SetPosition(8, head);
            slot.FovFrustum.SetPosition(9, br);
            slot.FovFrustum.SetPosition(10, head);
            slot.FovFrustum.SetPosition(11, bl);

            Color frustumCol = arColor;
            frustumCol.a = isLocked ? 0.72f : 0.34f;
            sharedProps.SetColor(ColorId, frustumCol);
            slot.FovFrustum.SetPropertyBlock(sharedProps);
            slot.FovFrustum.widthMultiplier = isLocked ? 0.018f : 0.011f;

            // 2) Sight Ray + Target Hit Reticle
            var sightRay = new Ray(head + fwd * 0.14f, fwd);
            float hitDist = 8.0f;
            bool hitTarget = false;
            if (currentSnapshot != null && currentSnapshot.players != null)
            {
                for (int j = 0; j < currentSnapshot.players.Length; j++)
                {
                    SpectatorPlayerDto other = currentSnapshot.players[j];
                    if (other == null || other.id == p.id || !other.alive || other.team == p.team)
                        continue;
                    if (!playerSlots.TryGetValue(other.id, out MonitorPlayerSlot oSlot))
                        continue;
                    Vector3 oHead = oSlot.SmoothedHeadPos;
                    Vector3 oChest = new Vector3(oHead.x, Mathf.Max(0.55f, oHead.y - 0.36f), oHead.z);
                    if (ArenaSpace.Intersect(sightRay, oChest, 0.48f, hitDist, out float dChest))
                    {
                        hitDist = dChest;
                        hitTarget = true;
                    }
                    if (ArenaSpace.Intersect(sightRay, oHead, 0.32f, hitDist, out float dHead))
                    {
                        hitDist = dHead;
                        hitTarget = true;
                    }
                }
            }

            // Clamp sight ray against arena floor/walls
            if (fwd.y < -0.01f)
            {
                float tFloor = -sightRay.origin.y / fwd.y;
                if (tFloor > 0.05f && tFloor < hitDist)
                    hitDist = tFloor;
            }
            Vector3 hitPt = sightRay.GetPoint(hitDist);
            slot.SightRay.SetPosition(0, sightRay.origin);
            slot.SightRay.SetPosition(1, hitPt);

            Color rayCol = hitTarget ? PracticeStage.Gold : arColor;
            rayCol.a = hitTarget ? 0.92f : (isLocked ? 0.65f : 0.36f);
            sharedProps.SetColor(ColorId, rayCol);
            slot.SightRay.SetPropertyBlock(sharedProps);
            slot.SightRay.widthMultiplier = hitTarget ? 0.022f : 0.010f;

            if (slot.ReticleRing)
            {
                slot.ReticleRing.transform.localPosition = hitPt;
                slot.ReticleRing.transform.rotation = ArenaSpace.SafeLookRotation(viewCam.transform.position - slot.ReticleRing.transform.position, Vector3.up, slot.ReticleRing.transform.rotation);
                slot.ReticleRing.transform.localScale = Vector3.one * (hitTarget ? 0.28f : 0.14f);
                sharedProps.SetColor(ColorId, rayCol);
                slot.ReticleRing.SetPropertyBlock(sharedProps);
            }

            // 3) Floor Tactical Lock Ring
            if (slot.FloorRing)
            {
                slot.FloorRing.transform.localPosition = new Vector3(head.x, 0.018f, head.z);
                slot.FloorRing.transform.localRotation = Quaternion.Euler(90f, now * (isLocked ? 90f : 35f), 0f);
                float ringScale = isLocked ? (0.60f + 0.05f * Mathf.Sin(now * 6f)) : 0.44f;
                slot.FloorRing.transform.localScale = Vector3.one * ringScale;
                Color ringCol = arColor;
                ringCol.a = isLocked ? 0.90f : 0.48f;
                sharedProps.SetColor(ColorId, ringCol);
                slot.FloorRing.SetPropertyBlock(sharedProps);
            }

            // 4) Floating AR Tag
            if (slot.ArTag)
            {
                slot.ArTag.transform.localPosition = new Vector3(head.x, head.y + 0.44f, head.z);
                slot.ArTag.transform.rotation = ArenaSpace.SafeLookRotation(
                    slot.ArTag.transform.position - viewCam.transform.position, Vector3.up, slot.ArTag.transform.rotation);

                string devFps = "";
                if (deviceById.TryGetValue(p.id, out DeviceInfoDto dev) && dev.fps > 0.1f)
                    devFps = $" {dev.fps:0}fps";
                string fpvTag = p.hasFpv ? " [FPV]" : "";
                string lockTag = isLocked ? "★ " : "";
                string botTag = p.isBot ? " [AI]" : $" [{p.device}]";
                slot.ArTag.text = $"{lockTag}{p.name}{botTag}{fpvTag}\nHP {p.petals}/{p.maxPetals} · KO {p.ko}{devFps}";
                slot.ArTag.color = arColor;
            }
        }

        private void Update3DOrbsAndImpacts()
        {
            if (currentSnapshot == null || !string.IsNullOrEmpty(currentSnapshot.error))
            {
                ClearOrbsAndImpacts();
                return;
            }

            // Orbs
            staleOrbIds.Clear();
            foreach (int id in orbSlots.Keys)
                staleOrbIds.Add(id);

            if (currentSnapshot.orbs != null)
            {
                for (int i = 0; i < currentSnapshot.orbs.Length; i++)
                {
                    SpectatorOrbDto o = currentSnapshot.orbs[i];
                    if (o == null)
                        continue;
                    staleOrbIds.Remove(o.id);
                    if (!orbSlots.TryGetValue(o.id, out MonitorOrbSlot slot))
                    {
                        Material coreMat = o.charged ? stage.ChargedPulse : (o.team == 1 ? stage.EnemyOrb : stage.Pulse);
                        Material haloMat = o.charged ? stage.ChargedHalo : (o.team == 1 ? stage.EnemyHalo : stage.Halo);
                        GameObject go = stage.Shape(stage.Root, PrimitiveType.Sphere, Vector3.zero,
                            Vector3.one * (o.charged ? 0.24f : 0.18f), coreMat);
                        go.name = $"MonitorOrb_{o.id}";
                        stage.Shape(go.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.1f, haloMat);
                        stage.AttachOrbRings(go.transform, o.charged);
                        slot = new MonitorOrbSlot(go.transform);
                        orbSlots[o.id] = slot;
                    }
                    slot.Body.localPosition = ToVec3(o.pos, Vector3.zero);
                }
            }

            for (int i = 0; i < staleOrbIds.Count; i++)
            {
                int id = staleOrbIds[i];
                if (orbSlots.TryGetValue(id, out MonitorOrbSlot gone))
                {
                    if (gone.Body) Destroy(gone.Body.gameObject);
                    orbSlots.Remove(id);
                }
            }

            // Impacts
            staleImpactIds.Clear();
            foreach (int id in impactSlots.Keys)
                staleImpactIds.Add(id);

            if (currentSnapshot.impacts != null)
            {
                for (int i = 0; i < currentSnapshot.impacts.Length; i++)
                {
                    SpectatorImpactDto imp = currentSnapshot.impacts[i];
                    if (imp == null)
                        continue;
                    staleImpactIds.Remove(imp.id);
                    if (!impactSlots.TryGetValue(imp.id, out MonitorImpactSlot slot))
                    {
                        var holder = new GameObject($"MonitorImpact_{imp.id}").transform;
                        holder.SetParent(stage.Root, false);
                        MeshRenderer ring = stage.HitRing(holder);
                        Color col = imp.kind == "shield" ? PracticeStage.ShieldBlue
                            : imp.kind == "ko" ? PracticeStage.Crimson
                            : PracticeStage.Gold;
                        slot = new MonitorImpactSlot(holder, ring, col);
                        impactSlots[imp.id] = slot;
                    }
                    slot.Body.localPosition = ToVec3(imp.pos, Vector3.zero);
                    slot.Body.rotation = ArenaSpace.SafeLookRotation(viewCam.transform.position - slot.Body.position, Vector3.up, slot.Body.rotation);
                    float progress = Mathf.Clamp01(imp.ttl > 0.01f ? imp.age / imp.ttl : 0f);
                    slot.Body.localScale = Vector3.one * Mathf.Lerp(0.18f, 0.95f, progress);
                    Color c = slot.Tint;
                    c.a = (1f - progress) * 0.85f;
                    sharedProps.SetColor(ColorId, c);
                    slot.Ring.SetPropertyBlock(sharedProps);
                }
            }

            for (int i = 0; i < staleImpactIds.Count; i++)
            {
                int id = staleImpactIds[i];
                if (impactSlots.TryGetValue(id, out MonitorImpactSlot gone))
                {
                    if (gone.Body) Destroy(gone.Body.gameObject);
                    impactSlots.Remove(id);
                }
            }
        }

        private void UpdateDirectorCamera(float deltaTime)
        {
            if (cameraMode == DirectorCameraMode.FreeCruise || cameraMode == DirectorCameraMode.MultiWall)
            {
                UpdateFreeCruiseCamera(deltaTime);
                UpdateFreeCruiseAutoLock();
                return;
            }

            if (string.IsNullOrEmpty(selectedPlayerId) || !playerSlots.TryGetValue(selectedPlayerId, out MonitorPlayerSlot target))
            {
                UpdateFreeCruiseCamera(deltaTime);
                return;
            }

            Vector3 headLocal = target.SmoothedHeadPos;
            Quaternion headRot = target.SmoothedHeadRot;

            if (cameraMode == DirectorCameraMode.PlayerFpv)
            {
                viewCam.transform.position = stage.Root.TransformPoint(headLocal);
                viewCam.transform.rotation = stage.Root.rotation * headRot;
            }
            else if (cameraMode == DirectorCameraMode.OverShoulder)
            {
                Vector3 flatFwd = headRot * Vector3.forward;
                flatFwd.y = Mathf.Clamp(flatFwd.y, -0.35f, 0.35f);
                if (flatFwd.sqrMagnitude < 1e-4f)
                    flatFwd = Vector3.forward;
                flatFwd.Normalize();
                Vector3 right = Vector3.Cross(Vector3.up, flatFwd).normalized;

                Vector3 desiredLocal = headLocal - flatFwd * 1.45f + right * 0.42f + Vector3.up * 0.38f;
                desiredLocal.y = Mathf.Max(0.35f, desiredLocal.y);
                Vector3 lookTargetLocal = headLocal + flatFwd * 3.2f;
                Quaternion desiredRot = ArenaSpace.SafeLookRotation(lookTargetLocal - desiredLocal, Vector3.up, headRot);

                if (!chaseInitialized)
                {
                    chaseCamPos = desiredLocal;
                    chaseCamRot = desiredRot;
                    chaseInitialized = true;
                }
                else
                {
                    float t = 1f - Mathf.Exp(-10f * deltaTime);
                    chaseCamPos = Vector3.Lerp(chaseCamPos, desiredLocal, t);
                    chaseCamRot = Quaternion.Slerp(chaseCamRot, desiredRot, t);
                }

                viewCam.transform.position = stage.Root.TransformPoint(chaseCamPos);
                viewCam.transform.rotation = stage.Root.rotation * chaseCamRot;
            }
        }

        private void UpdateFreeCruiseCamera(float deltaTime)
        {
            if (Application.isFocused)
            {
                bool allowDrag = Input.GetMouseButton(1) && (panelCollapsed || !IsMouseOverPanel());
                if (allowDrag)
                {
                    cruiseYaw += Input.GetAxis("Mouse X") * 2.6f;
                    cruisePitch = Mathf.Clamp(cruisePitch - Input.GetAxis("Mouse Y") * 2.2f, -75f, 75f);
                }

                if (GUIUtility.keyboardControl == 0)
                {
                    Quaternion rot = Quaternion.Euler(cruisePitch, cruiseYaw, 0f);
                    Vector3 fwd = rot * Vector3.forward;
                    Vector3 right = rot * Vector3.right;
                    float moveX = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
                    float moveZ = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
                    float moveY = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
                    Vector3 delta = fwd * moveZ + right * moveX + Vector3.up * moveY;
                    if (delta.sqrMagnitude > 1f)
                        delta.Normalize();
                    float speed = (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) ? 6.2f : 3.2f;
                    cruisePos += delta * (speed * deltaTime);
                    cruisePos.x = Mathf.Clamp(cruisePos.x, -7.5f, 7.5f);
                    cruisePos.y = Mathf.Clamp(cruisePos.y, 0.35f, 6.5f);
                    cruisePos.z = Mathf.Clamp(cruisePos.z, -6.5f, 9.5f);
                }
            }

            viewCam.transform.position = stage.Root.TransformPoint(cruisePos);
            viewCam.transform.rotation = stage.Root.rotation * Quaternion.Euler(cruisePitch, cruiseYaw, 0f);
        }

        private void UpdateFreeCruiseAutoLock()
        {
            autoLockedPlayerId = "";
            Vector3 camPos = viewCam.transform.position;
            Vector3 camFwd = viewCam.transform.forward;
            float bestAngle = 12f;

            foreach (KeyValuePair<string, MonitorPlayerSlot> kv in playerSlots)
            {
                MonitorPlayerSlot slot = kv.Value;
                if (slot.LatestDto == null || !slot.LatestDto.alive)
                    continue;
                Vector3 chestWorld = stage.Root.TransformPoint(new Vector3(slot.SmoothedHeadPos.x, Mathf.Max(0.55f, slot.SmoothedHeadPos.y - 0.36f), slot.SmoothedHeadPos.z));
                Vector3 dir = chestWorld - camPos;
                float dist = dir.magnitude;
                if (dist < 0.3f || dist > 18f)
                    continue;
                float angle = Vector3.Angle(camFwd, dir / dist);
                if (angle < bestAngle)
                {
                    bestAngle = angle;
                    autoLockedPlayerId = kv.Key;
                }
            }
        }

        private bool IsMouseOverPanel()
        {
            if (Screen.width <= 0 || Screen.height <= 0)
                return false;
            float scale = Screen.width / 1440f;
            Vector2 guiMouse = new Vector2(Input.mousePosition.x / scale, (Screen.height - Input.mousePosition.y) / scale);
            return lastPanelRect.Contains(guiMouse);
        }

        private void PollVisibleFpvFrames()
        {
            if (Time.unscaledTime < nextFpvPollAt)
                return;
            nextFpvPollAt = Time.unscaledTime + 0.08f;

            if (cameraMode == DirectorCameraMode.PlayerFpv && !string.IsNullOrEmpty(selectedPlayerId))
            {
                RequestFpvFrame(selectedPlayerId);
            }
            else if (cameraMode == DirectorCameraMode.MultiWall)
            {
                int polled = 0;
                var polledIds = new HashSet<string>(StringComparer.Ordinal);
                if (currentSnapshot != null && currentSnapshot.players != null)
                {
                    int count = Mathf.Min(6, currentSnapshot.players.Length);
                    for (int i = 0; i < count; i++)
                    {
                        SpectatorPlayerDto p = currentSnapshot.players[i];
                        if (p != null && !string.IsNullOrEmpty(p.id) && p.hasFpv && polledIds.Add(p.id))
                        {
                            RequestFpvFrame(p.id);
                            polled++;
                        }
                    }
                }
                for (int i = 0; i < devicesList.Count && polled < 6; i++)
                {
                    DeviceInfoDto d = devicesList[i];
                    if (d != null && !string.IsNullOrEmpty(d.id) && d.hasFpv && polledIds.Add(d.id))
                    {
                        RequestFpvFrame(d.id);
                        polled++;
                    }
                }
            }
        }

        private void RequestFpvFrame(string clientId)
        {
            if (string.IsNullOrEmpty(clientId) || apiClient == null || destroyed)
                return;
            if (!fpvTextures.TryGetValue(clientId, out FpvTextureEntry entry))
            {
                entry = new FpvTextureEntry();
                fpvTextures[clientId] = entry;
            }
            if (entry.InFlight)
                return;

            entry.InFlight = true;
            string url = $"http://{serverHost}:{serverHttpPort}/api/fpv/{Uri.EscapeDataString(clientId)}.jpg";
            Task.Run(async () =>
            {
                try
                {
                    using (HttpResponseMessage resp = await apiClient.GetAsync(url).ConfigureAwait(false))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            byte[] bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            if (bytes != null && bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
                                completedFpvFetches.Enqueue(new FpvFetchResult { ClientId = clientId, Jpeg = bytes });
                        }
                    }
                }
                catch
                {
                }
                finally
                {
                    entry.InFlight = false;
                }
            });
        }

        private void DrainCompletedFpvTextures()
        {
            while (completedFpvFetches.TryDequeue(out FpvFetchResult res))
            {
                if (!fpvTextures.TryGetValue(res.ClientId, out FpvTextureEntry entry))
                {
                    entry = new FpvTextureEntry();
                    fpvTextures[res.ClientId] = entry;
                }
                if (entry.Tex == null)
                    entry.Tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (entry.Tex.LoadImage(res.Jpeg, false))
                    entry.UpdatedAt = Time.unscaledTime;
            }
        }

        private void OnGUI()
        {
            if (!active || stage == null || Screen.width <= 0 || Screen.height <= 0)
                return;

            EnsureGuiStyles();
            Matrix4x4 prevMatrix = GUI.matrix;
            Color prevColor = GUI.color;
            const float LayoutWidth = 1440f;
            float scale = Screen.width / LayoutWidth;
            float height = Screen.height / scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

            // 1. AR Target Lock Reticle Overlay in 3D modes
            if (cameraMode == DirectorCameraMode.FreeCruise)
                DrawFreeCruiseArReticle(LayoutWidth, height, scale);

            // 2. Multi-View Wall (Mode 4)
            if (cameraMode == DirectorCameraMode.MultiWall)
                DrawMultiViewWall(LayoutWidth, height);

            // 3. Player FPV PIP / Fullscreen (Mode 2)
            if (cameraMode == DirectorCameraMode.PlayerFpv)
                DrawPlayerFpvOverlay(LayoutWidth, height);

            // 4. Top Match Scoreboard Bar
            DrawTopMatchHeader(LayoutWidth);

            // 5. Left Director Control Panel (Room Creator, Controls, Roster, LAN Devices)
            if (panelCollapsed)
            {
                lastPanelRect = new Rect(16, 16, 210, 44);
                Fill(lastPanelRect, Ink);
                if (GUI.Button(new Rect(24, 22, 194, 32), "展开导播总控台 [F]", buttonStyle))
                    panelCollapsed = false;
            }
            else
            {
                DrawDirectorControlPanel(height);
            }

            // 6. Status toast
            if (!string.IsNullOrEmpty(statusToast) && Time.unscaledTime < statusToastUntil)
            {
                Fill(new Rect(490, height - 56, 460, 38), Ink);
                Fill(new Rect(490, height - 56, 4, 38), statusToastColor);
                Label(new Rect(504, height - 48, 434, 24), statusToast, bodyStyle, statusToastColor);
            }

            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }

        private void DrawTopMatchHeader(float layoutWidth)
        {
            float left = panelCollapsed ? 240f : 404f;
            float w = layoutWidth - left - 18f;
            Fill(new Rect(left, 16, w, 64), Ink);
            Fill(new Rect(left, 16, w, 2), sseConnected ? PracticeStage.Cyan : PracticeStage.Amber);

            string roomState = currentSnapshot != null && string.IsNullOrEmpty(currentSnapshot.error)
                ? $"{currentSnapshot.state} · 蓝 {currentSnapshot.blueScore} : {currentSnapshot.redScore} 红 · 剩余 {Mathf.CeilToInt(currentSnapshot.timeLeft)}s"
                : "等待房间状态...";
            Label(new Rect(left + 14, 22, 540, 26), $"HADO 导播AR监控台  |  房间 #{currentRoomCode}  ·  {roomState}", headingStyle, Color.white);

            string modeName = cameraMode == DirectorCameraMode.FreeCruise ? "1:自由AR寻像"
                : cameraMode == DirectorCameraMode.PlayerFpv ? "2:选手第一视角"
                : cameraMode == DirectorCameraMode.OverShoulder ? "3:越肩追随"
                : "4:多视角监控墙";
            Label(new Rect(left + 14, 50, 460, 20), $"视角：{modeName}  |  设备 {devicesList.Count}  |  [1-4/Tab]切视角  [ / ]换选手  [Esc]退出", smallStyle, Muted);

            // Quick camera mode buttons on right side of header
            float bx = left + w - 416f;
            if (DrawPillButton(new Rect(bx, 28, 76, 36), "1自由", cameraMode == DirectorCameraMode.FreeCruise))
                SetCameraMode(DirectorCameraMode.FreeCruise);
            if (DrawPillButton(new Rect(bx + 82, 28, 76, 36), "2视角", cameraMode == DirectorCameraMode.PlayerFpv))
                SetCameraMode(DirectorCameraMode.PlayerFpv);
            if (DrawPillButton(new Rect(bx + 164, 28, 76, 36), "3越肩", cameraMode == DirectorCameraMode.OverShoulder))
                SetCameraMode(DirectorCameraMode.OverShoulder);
            if (DrawPillButton(new Rect(bx + 246, 28, 76, 36), "4多屏", cameraMode == DirectorCameraMode.MultiWall))
                SetCameraMode(DirectorCameraMode.MultiWall);
            if (GUI.Button(new Rect(bx + 328, 28, 76, 36), "返回菜单", buttonStyle))
                onExitRequested?.Invoke();
        }

        private void DrawFreeCruiseArReticle(float layoutWidth, float height, float scale)
        {
            float cx = layoutWidth * 0.5f;
            float cy = height * 0.5f;
            MonitorPlayerSlot lockedSlot = null;
            bool hasLock = !string.IsNullOrEmpty(autoLockedPlayerId) && playerSlots.TryGetValue(autoLockedPlayerId, out lockedSlot) && lockedSlot.LatestDto != null;
            Color retCol = hasLock ? PracticeStage.Gold : new Color(0.38f, 0.96f, 0.88f, 0.72f);

            Fill(new Rect(cx - 14, cy - 1, 8, 2), retCol);
            Fill(new Rect(cx + 6, cy - 1, 8, 2), retCol);
            Fill(new Rect(cx - 1, cy - 14, 2, 8), retCol);
            Fill(new Rect(cx - 1, cy + 6, 2, 8), retCol);

            if (!hasLock)
                return;

            SpectatorPlayerDto p = lockedSlot.LatestDto;
            Vector3 worldHead = stage.Root.TransformPoint(lockedSlot.SmoothedHeadPos);
            Vector3 sp = viewCam.WorldToScreenPoint(worldHead);
            if (sp.z > 0.1f)
            {
                float sx = Mathf.Clamp(sp.x / scale, 420f, layoutWidth - 180f);
                float sy = Mathf.Clamp(height - sp.y / scale, 110f, height - 120f);
                float box = 54f;
                Fill(new Rect(sx - box, sy - box, 18, 2), PracticeStage.Gold);
                Fill(new Rect(sx - box, sy - box, 2, 18), PracticeStage.Gold);
                Fill(new Rect(sx + box - 18, sy - box, 18, 2), PracticeStage.Gold);
                Fill(new Rect(sx + box - 2, sy - box, 2, 18), PracticeStage.Gold);
                Fill(new Rect(sx - box, sy + box - 2, 18, 2), PracticeStage.Gold);
                Fill(new Rect(sx - box, sy + box - 18, 2, 18), PracticeStage.Gold);
                Fill(new Rect(sx + box - 18, sy + box - 2, 18, 2), PracticeStage.Gold);
                Fill(new Rect(sx + box - 2, sy + box - 18, 2, 18), PracticeStage.Gold);

                Fill(new Rect(sx + box + 8, sy - 34, 204, 68), InkSoft);
                Fill(new Rect(sx + box + 8, sy - 34, 3, 68), p.team == 0 ? PracticeStage.Cyan : PracticeStage.Crimson);
                Label(new Rect(sx + box + 16, sy - 30, 190, 20), $"AR锁定 · {p.name}", smallStyle, PracticeStage.Gold);
                Label(new Rect(sx + box + 16, sy - 10, 190, 20), $"HP {p.petals}/{p.maxPetals} · KO {p.ko} · {p.freshness}", smallStyle, Color.white);
                Label(new Rect(sx + box + 16, sy + 10, 190, 18), "[2]切FPV  [3]越肩  [RClick]环绕", smallStyle, Muted);
            }
        }

        private void DrawPlayerFpvOverlay(float layoutWidth, float height)
        {
            SpectatorPlayerDto sel = FindPlayerDto(selectedPlayerId);
            string title = sel != null ? $"{sel.name} ({(sel.team == 0 ? "蓝队" : "红队")}) · HP {sel.petals}/{sel.maxPetals}" : "无选手";
            FpvTextureEntry entry = null;
            bool hasLiveTex = !string.IsNullOrEmpty(selectedPlayerId) &&
                              fpvTextures.TryGetValue(selectedPlayerId, out entry) &&
                              entry.Tex != null &&
                              (Time.unscaledTime - entry.UpdatedAt <= 3.0f);

            if (fpvFullscreen && hasLiveTex)
            {
                float left = panelCollapsed ? 24f : 404f;
                float top = 92f;
                float w = layoutWidth - left - 20f;
                float h = height - top - 24f;
                Fill(new Rect(left, top, w, h), Ink);
                GUI.DrawTexture(new Rect(left + 6, top + 34, w - 12, h - 40), entry.Tex, ScaleMode.ScaleToFit);
                Label(new Rect(left + 12, top + 6, 480, 22), $"真实第一视角图传 · {title}", bodyStyle, PracticeStage.Gold);
                if (GUI.Button(new Rect(left + w - 130, top + 4, 120, 26), "退出全屏 [F]", buttonStyle))
                    fpvFullscreen = false;
                return;
            }

            float pipW = 360f;
            float pipH = 232f;
            float pipX = layoutWidth - pipW - 20f;
            float pipY = height - pipH - 20f;
            Fill(new Rect(pipX, pipY, pipW, pipH), Ink);
            Fill(new Rect(pipX, pipY, pipW, 2), PracticeStage.Gold);
            Label(new Rect(pipX + 10, pipY + 6, 250, 20), $"FPV 画中画 · {title}", smallStyle, PracticeStage.Gold);
            if (GUI.Button(new Rect(pipX + pipW - 84, pipY + 4, 76, 22), fpvFullscreen ? "画中画" : "全屏[F]", buttonStyle))
                fpvFullscreen = !fpvFullscreen;

            if (hasLiveTex)
                GUI.DrawTexture(new Rect(pipX + 8, pipY + 30, pipW - 16, pipH - 38), entry.Tex, ScaleMode.ScaleToFit);
            else
                Label(new Rect(pipX + 20, pipY + 100, pipW - 40, 44), "正在以 3D 选手头显位姿实时跟随\n（等待客户端上传 /api/fpv 画面）", smallStyle, Muted);
        }

        private void DrawMultiViewWall(float layoutWidth, float height)
        {
            float left = panelCollapsed ? 24f : 404f;
            float top = 92f;
            float areaW = layoutWidth - left - 20f;
            float areaH = height - top - 20f;

            Fill(new Rect(left, top, areaW, areaH), InkSoft);
            SpectatorPlayerDto[] players = currentSnapshot != null && currentSnapshot.players != null
                ? currentSnapshot.players
                : Array.Empty<SpectatorPlayerDto>();

            if (players.Length == 0)
            {
                Label(new Rect(left + 30, top + 40, 400, 30), "当前房间暂无选手，可在左侧添加 AI 演示或等待头显加入。", bodyStyle, PracticeStage.Amber);
                return;
            }

            int count = Mathf.Min(6, players.Length);
            int cols = count <= 4 ? 2 : 3;
            int rows = Mathf.CeilToInt(count / (float)cols);
            float pad = 12f;
            float cellW = (areaW - pad * (cols + 1)) / cols;
            float cellH = (areaH - pad * (rows + 1)) / rows;

            for (int i = 0; i < count; i++)
            {
                SpectatorPlayerDto p = players[i];
                int c = i % cols;
                int r = i / cols;
                float x = left + pad + c * (cellW + pad);
                float y = top + pad + r * (cellH + pad);
                bool selected = p.id == selectedPlayerId;
                Color accent = selected ? PracticeStage.Gold : (p.team == 0 ? PracticeStage.Cyan : PracticeStage.Crimson);

                Fill(new Rect(x, y, cellW, cellH), Ink);
                Fill(new Rect(x, y, cellW, 3), accent);
                Label(new Rect(x + 10, y + 8, cellW - 96, 20), $"{p.name} ({(p.team == 0 ? "蓝" : "红")}) · HP {p.petals}/{p.maxPetals} · KO {p.ko}", smallStyle, accent);
                if (GUI.Button(new Rect(x + cellW - 84, y + 6, 76, 22), "切入视角", buttonStyle))
                {
                    selectedPlayerId = p.id;
                    SetCameraMode(DirectorCameraMode.PlayerFpv);
                }

                Rect imgRect = new Rect(x + 8, y + 32, cellW - 16, cellH - 40);
                if (fpvTextures.TryGetValue(p.id, out FpvTextureEntry entry) && entry.Tex != null && Time.unscaledTime - entry.UpdatedAt <= 4.0f)
                {
                    GUI.DrawTexture(imgRect, entry.Tex, ScaleMode.ScaleToFit);
                }
                else
                {
                    Fill(imgRect, new Color32(14, 28, 46, 255));
                    string note = p.isBot ? "AI 虚拟选手（无 FPV 推流）" : (p.hasFpv ? "正在拉取 FPV..." : "等待头显上传 FPV...");
                    Label(new Rect(imgRect.x + 14, imgRect.y + imgRect.height * 0.42f, imgRect.width - 28, 28), note, smallStyle, Muted);
                }
            }
        }

        private void DrawDirectorControlPanel(float height)
        {
            float panelW = 376f;
            float panelH = height - 32f;
            lastPanelRect = new Rect(16, 16, panelW, panelH);
            Fill(lastPanelRect, Ink);
            Fill(new Rect(16, 16, 4, panelH), PracticeStage.Cyan);

            GUILayout.BeginArea(new Rect(26, 24, panelW - 18f, panelH - 16f));
            panelScroll = GUILayout.BeginScrollView(panelScroll);

            GUILayout.BeginHorizontal();
            GUILayout.Label("导播控制与房间总控", headingStyle);
            if (GUILayout.Button("收起[F]", buttonStyle, GUILayout.Width(68)))
                panelCollapsed = true;
            GUILayout.EndHorizontal();

            GUILayout.Space(4);
            GUILayout.Label("1. 云控服务器连接", smallStyle);
            GUILayout.BeginHorizontal();
            serverHostInput = GUILayout.TextField(serverHostInput, GUILayout.Width(136));
            serverPortInput = GUILayout.TextField(serverPortInput, GUILayout.Width(60));
            if (GUILayout.Button("重连", buttonStyle, GUILayout.Width(58)))
            {
                if (int.TryParse(serverPortInput, out int p) && p > 0)
                    SetEndpoint(serverHostInput, p, currentRoomCode);
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label($"2. 在线房间 ({roomsList.Count})", smallStyle);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < Mathf.Min(4, roomsList.Count); i++)
            {
                MonitorRoomEntryDto r = roomsList[i];
                string cap = r.code == currentRoomCode ? $"★#{r.code}({r.count})" : $"#{r.code}({r.count})";
                if (GUILayout.Button(cap, buttonStyle))
                {
                    currentRoomCode = r.code;
                    RestartBackgroundLoops();
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label("3. 导播创建房间 / 修改规则", smallStyle);
            GUILayout.BeginHorizontal();
            GUILayout.Label("房号:", smallStyle, GUILayout.Width(36));
            createCodeInput = GUILayout.TextField(createCodeInput, 8, GUILayout.Width(68));
            GUILayout.Label($"AI:{createDemoCount}", smallStyle, GUILayout.Width(38));
            if (GUILayout.Button("-", buttonStyle, GUILayout.Width(24))) createDemoCount = Mathf.Max(0, createDemoCount - 1);
            if (GUILayout.Button("+", buttonStyle, GUILayout.Width(24))) createDemoCount = Mathf.Min(6, createDemoCount + 1);
            if (GUILayout.Button("+创建房间", buttonStyle))
                PostCreateRoom();
            GUILayout.EndHorizontal();

            DrawStepperRow("血量花瓣", ref rulePetals, 1, 8, "格");
            DrawStepperRow("护盾耐久", ref ruleShield, 1, 6, "格");
            DrawStepperRow("对局时长", ref ruleDuration, 30, 180, "秒", 10);
            DrawStepperRow("能量球速", ref ruleOrbSpeed, 8, 24, "m/s", 2);
            DrawStepperRow("胜利击倒", ref ruleWinKo, 3, 15, "KO");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("应用规则到当前房", buttonStyle))
                PostApplyRules();
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label($"4. 赛程控制 (#{currentRoomCode})", smallStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("开始比赛", buttonStyle)) PostRoomAction("start", "{\"countdown\":3}");
            if (GUILayout.Button("重置等待", buttonStyle)) PostRoomAction("reset", "{}");
            if (GUILayout.Button("删房", buttonStyle)) DeleteCurrentRoom();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("+1 AI", buttonStyle)) PostRoomAction("demo", "{\"count\":1}");
            if (GUILayout.Button("3v3 演示", buttonStyle)) PostRoomAction("demo", "{\"fill\":true,\"autoStart\":true,\"countdown\":2}");
            if (GUILayout.Button("清空 AI", buttonStyle)) DeleteDemoBots();
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            int pCount = currentSnapshot != null && currentSnapshot.players != null ? currentSnapshot.players.Length : 0;
            GUILayout.Label($"5. 房间选手名册 ({pCount}/6)", smallStyle);
            if (currentSnapshot != null && currentSnapshot.players != null)
            {
                for (int i = 0; i < currentSnapshot.players.Length; i++)
                {
                    SpectatorPlayerDto p = currentSnapshot.players[i];
                    if (p == null) continue;
                    string prefix = p.id == selectedPlayerId ? "★" : "";
                    string teamTag = p.team == 0 ? "蓝" : "红";
                    string fpvTag = p.hasFpv ? "[FPV]" : "";
                    GUILayout.BeginHorizontal();
                    if (GUILayout.Button($"{prefix}[{teamTag}] {p.name} ({p.petals}♥/{p.ko}KO){fpvTag}", buttonStyle))
                    {
                        selectedPlayerId = p.id;
                        if (cameraMode == DirectorCameraMode.MultiWall)
                            SetCameraMode(DirectorCameraMode.PlayerFpv);
                    }
                    if (GUILayout.Button("换队", buttonStyle, GUILayout.Width(42)))
                        PostSwitchPlayerTeam(p.id, 1 - p.team);
                    if (GUILayout.Button("踢", buttonStyle, GUILayout.Width(28)))
                        DeleteKickPlayer(p.id);
                    GUILayout.EndHorizontal();
                }
            }

            GUILayout.Space(6);
            GUILayout.Label($"6. 局域网自动发现设备 ({devicesList.Count})", smallStyle);
            for (int i = 0; i < devicesList.Count; i++)
            {
                DeviceInfoDto d = devicesList[i];
                string roomStr = string.IsNullOrEmpty(d.roomCode) ? "未进房" : $"#{d.roomCode}";
                string anchorStr = d.anchorLocated ? "锚定" : "未锚";
                string roleStr = d.role == "director" ? "导播" : d.device;
                GUILayout.Label($"• {d.name} [{roleStr}] {d.ip} · {d.appState} · {roomStr} · {anchorStr} · {d.fps:0}fps", smallStyle);
            }

            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        private void DrawStepperRow(string label, ref int value, int min, int max, string unit, int step = 1)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label($"{label}: {value} {unit}", smallStyle, GUILayout.Width(160));
            if (GUILayout.Button("-", buttonStyle, GUILayout.Width(36)))
                value = Mathf.Max(min, value - step);
            if (GUILayout.Button("+", buttonStyle, GUILayout.Width(36)))
                value = Mathf.Min(max, value + step);
            GUILayout.EndHorizontal();
        }

        private bool DrawPillButton(Rect rect, string text, bool activePill)
        {
            Color prev = GUI.backgroundColor;
            GUI.backgroundColor = activePill ? PracticeStage.Gold : Color.white;
            bool clicked = GUI.Button(rect, text, buttonStyle);
            GUI.backgroundColor = prev;
            return clicked;
        }

        private void PostCreateRoom()
        {
            string code = string.IsNullOrEmpty(createCodeInput) ? UnityEngine.Random.Range(1000, 9999).ToString(CultureInfo.InvariantCulture) : createCodeInput.Trim();
            string json =
                $"{{\"code\":\"{EscapeJson(code)}\"," +
                $"\"demoCount\":{createDemoCount}," +
                $"\"rules\":{{\"maxPetals\":{rulePetals},\"shieldHp\":{ruleShield},\"duration\":{ruleDuration},\"orbSpeed\":{ruleOrbSpeed},\"winKo\":{ruleWinKo}}}}}";
            SendRestAsync(HttpMethod.Post, "/api/rooms", json, $"已创建房间 #{code}", switchToRoom: code);
        }

        private void PostApplyRules()
        {
            if (string.IsNullOrEmpty(currentRoomCode))
                return;
            string json =
                $"{{\"maxPetals\":{rulePetals},\"shieldHp\":{ruleShield},\"duration\":{ruleDuration},\"orbSpeed\":{ruleOrbSpeed},\"winKo\":{ruleWinKo}}}";
            SendRestAsync(HttpMethod.Post, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}/rules", json, $"已更新 #{currentRoomCode} 规则");
        }

        private void PostRoomAction(string action, string jsonBody)
        {
            if (string.IsNullOrEmpty(currentRoomCode))
                return;
            SendRestAsync(HttpMethod.Post, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}/{action}", jsonBody, $"操作完成: {action}");
        }

        private void DeleteDemoBots()
        {
            if (string.IsNullOrEmpty(currentRoomCode))
                return;
            SendRestAsync(HttpMethod.Delete, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}/demo", null, "已清空演示 AI");
        }

        private void DeleteCurrentRoom()
        {
            if (string.IsNullOrEmpty(currentRoomCode))
                return;
            SendRestAsync(HttpMethod.Delete, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}", null, $"已删除房间 #{currentRoomCode}");
        }

        private void PostSwitchPlayerTeam(string pid, int targetTeam)
        {
            if (string.IsNullOrEmpty(currentRoomCode) || string.IsNullOrEmpty(pid))
                return;
            SendRestAsync(HttpMethod.Post, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}/players/{Uri.EscapeDataString(pid)}/switch",
                $"{{\"team\":{targetTeam}}}", "已调整选手队伍");
        }

        private void DeleteKickPlayer(string pid)
        {
            if (string.IsNullOrEmpty(currentRoomCode) || string.IsNullOrEmpty(pid))
                return;
            SendRestAsync(HttpMethod.Delete, $"/api/rooms/{Uri.EscapeDataString(currentRoomCode)}/players/{Uri.EscapeDataString(pid)}", null, "已移出房间");
        }

        private void SendRestAsync(HttpMethod method, string path, string jsonBody, string okToast, string switchToRoom = null)
        {
            if (apiClient == null || destroyed)
                return;
            string url = $"http://{serverHost}:{serverHttpPort}{path}";
            Task.Run(async () =>
            {
                try
                {
                    using (var req = new HttpRequestMessage(method, url))
                    {
                        if (jsonBody != null)
                            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
                        using (HttpResponseMessage resp = await apiClient.SendAsync(req).ConfigureAwait(false))
                        {
                            if (resp.IsSuccessStatusCode)
                            {
                                pendingRestActions.Enqueue(new PendingRestUiAction
                                {
                                    ToastMsg = okToast,
                                    ToastColor = PracticeStage.Cyan,
                                    ToastDuration = 2.0f,
                                    SwitchToRoom = switchToRoom
                                });
                            }
                            else
                            {
                                pendingRestActions.Enqueue(new PendingRestUiAction
                                {
                                    ToastMsg = $"请求失败 HTTP {(int)resp.StatusCode}",
                                    ToastColor = PracticeStage.Crimson,
                                    ToastDuration = 2.5f
                                });
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    pendingRestActions.Enqueue(new PendingRestUiAction
                    {
                        ToastMsg = $"网络异常: {ex.Message}",
                        ToastColor = PracticeStage.Crimson,
                        ToastDuration = 2.5f
                    });
                }
            });
        }

        private void DrainPendingRestActions()
        {
            while (pendingRestActions.TryDequeue(out PendingRestUiAction action))
            {
                if (!string.IsNullOrEmpty(action.SwitchToRoom))
                {
                    currentRoomCode = action.SwitchToRoom;
                    RestartBackgroundLoops();
                }
                if (!string.IsNullOrEmpty(action.ToastMsg))
                    SetToast(action.ToastMsg, action.ToastColor, action.ToastDuration);
            }
        }

        private void SetToast(string msg, Color color, float duration)
        {
            statusToast = msg;
            statusToastColor = color;
            statusToastUntil = Time.unscaledTime + duration;
        }

        private SpectatorPlayerDto FindPlayerDto(string pid)
        {
            if (string.IsNullOrEmpty(pid) || currentSnapshot == null || currentSnapshot.players == null)
                return null;
            for (int i = 0; i < currentSnapshot.players.Length; i++)
                if (currentSnapshot.players[i] != null && currentSnapshot.players[i].id == pid)
                    return currentSnapshot.players[i];
            return null;
        }

        private MonitorPlayerSlot CreateMonitorPlayerSlot(SpectatorPlayerDto p, bool isRed, int maxPetals)
        {
            Transform root = stage.CreateHumanoidVisual(stage.Root, isRed, maxPetals,
                out MeshRenderer core, out Transform petalRing, out GameObject[] petals);
            root.name = $"Monitor_{p.name}";
            GameObject shield = stage.CreateShieldVisual(stage.Root);

            var arRoot = new GameObject($"MonitorAR_{p.name}").transform;
            arRoot.SetParent(stage.Root, false);

            var frustumGo = new GameObject("FOV_Frustum", typeof(LineRenderer));
            frustumGo.transform.SetParent(arRoot, false);
            var frustumLr = frustumGo.GetComponent<LineRenderer>();
            ConfigureLineRenderer(frustumLr, 12, 0.012f);

            var rayGo = new GameObject("Sight_Ray", typeof(LineRenderer));
            rayGo.transform.SetParent(arRoot, false);
            var rayLr = rayGo.GetComponent<LineRenderer>();
            ConfigureLineRenderer(rayLr, 2, 0.012f);

            MeshRenderer floorRing = stage.HitRing(arRoot);
            floorRing.name = "Floor_Lock_Ring";

            MeshRenderer reticleRing = stage.HitRing(arRoot);
            reticleRing.name = "Sight_Hit_Reticle";

            var tagGo = new GameObject("AR_Tag", typeof(TextMesh));
            tagGo.transform.SetParent(arRoot, false);
            var arTag = tagGo.GetComponent<TextMesh>();
            PracticeStage.ApplyUiFont(arTag);
            arTag.fontSize = 54;
            arTag.characterSize = 0.011f;
            arTag.fontStyle = FontStyle.Bold;
            arTag.anchor = TextAnchor.MiddleCenter;
            arTag.alignment = TextAlignment.Center;

            return new MonitorPlayerSlot(p.id, root, core, petalRing, petals, shield, arRoot, frustumLr, rayLr, floorRing, reticleRing, arTag, isRed, maxPetals);
        }

        private void ConfigureLineRenderer(LineRenderer lr, int count, float width)
        {
            lr.useWorldSpace = false;
            lr.loop = false;
            lr.positionCount = count;
            lr.widthMultiplier = width;
            lr.numCapVertices = 2;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            if (arLineMaterial != null)
                lr.sharedMaterial = arLineMaterial;
        }

        private void ClearPlayerSlots()
        {
            foreach (KeyValuePair<string, MonitorPlayerSlot> kv in playerSlots)
                kv.Value.DestroyAll();
            playerSlots.Clear();
        }

        private void ClearOrbsAndImpacts()
        {
            foreach (KeyValuePair<int, MonitorOrbSlot> kv in orbSlots)
                if (kv.Value.Body) Destroy(kv.Value.Body.gameObject);
            orbSlots.Clear();
            foreach (KeyValuePair<int, MonitorImpactSlot> kv in impactSlots)
                if (kv.Value.Body) Destroy(kv.Value.Body.gameObject);
            impactSlots.Clear();
        }

        private void ClearAll3DVisuals()
        {
            ClearPlayerSlots();
            ClearOrbsAndImpacts();
        }

        private void ClearFpvTextures()
        {
            foreach (KeyValuePair<string, FpvTextureEntry> kv in fpvTextures)
                if (kv.Value.Tex) Destroy(kv.Value.Tex);
            fpvTextures.Clear();
            while (completedFpvFetches.TryDequeue(out _)) { }
        }

        private void EnsureGuiStyles()
        {
            if (headingStyle != null)
                return;
            Font font = PracticeStage.UiFont;
            headingStyle = new GUIStyle(GUI.skin.label) { font = font, fontSize = 17, fontStyle = FontStyle.Bold };
            bodyStyle = new GUIStyle(GUI.skin.label) { font = font, fontSize = 14, fontStyle = FontStyle.Normal };
            smallStyle = new GUIStyle(GUI.skin.label) { font = font, fontSize = 12, fontStyle = FontStyle.Bold, wordWrap = true };
            buttonStyle = new GUIStyle(GUI.skin.button) { font = font, fontSize = 12, fontStyle = FontStyle.Bold };
        }

        private static void Label(Rect rect, string value, GUIStyle style, Color color)
        {
            GUI.color = Color.white;
            style.normal.textColor = color;
            GUI.Label(rect, value, style);
        }

        private static void Fill(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
        }

        private static Vector3 ToVec3(float[] arr, Vector3 fallback)
        {
            if (arr == null || arr.Length < 3)
                return fallback;
            float x = arr[0], y = arr[1], z = arr[2];
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z))
                return fallback;
            return new Vector3(x, y, z);
        }

        private static Quaternion ToQuat(float[] arr, Quaternion fallback)
        {
            if (arr == null || arr.Length < 4)
                return fallback;
            float x = arr[0], y = arr[1], z = arr[2], w = arr[3];
            float sq = x * x + y * y + z * z + w * w;
            if (float.IsNaN(sq) || float.IsInfinity(sq) || sq < 1e-6f)
                return fallback;
            return new Quaternion(x, y, z, w).normalized;
        }

        private static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "";
            var sb = new StringBuilder(value.Length + 8);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            return sb.ToString();
        }

        private void OnDestroy()
        {
            destroyed = true;
            active = false;
            StopBackgroundLoops();
            ClearAll3DVisuals();
            ClearFpvTextures();
            while (pendingRestActions.TryDequeue(out _)) { }
            try { apiClient?.Dispose(); } catch { }
            try { sseClient?.Dispose(); } catch { }
            if (arLineMaterial)
            {
                Destroy(arLineMaterial);
                arLineMaterial = null;
            }
        }

        private sealed class FpvTextureEntry
        {
            internal Texture2D Tex;
            internal float UpdatedAt = float.NegativeInfinity;
            internal volatile bool InFlight;
        }

        private struct FpvFetchResult
        {
            internal string ClientId;
            internal byte[] Jpeg;
        }

        private struct PendingRestUiAction
        {
            internal string ToastMsg;
            internal Color ToastColor;
            internal float ToastDuration;
            internal string SwitchToRoom;
        }

        private sealed class MonitorOrbSlot
        {
            internal readonly Transform Body;
            internal MonitorOrbSlot(Transform body) { Body = body; }
        }

        private sealed class MonitorImpactSlot
        {
            internal readonly Transform Body;
            internal readonly MeshRenderer Ring;
            internal readonly Color Tint;
            internal MonitorImpactSlot(Transform body, MeshRenderer ring, Color tint)
            {
                Body = body;
                Ring = ring;
                Tint = tint;
            }
        }

        private sealed class MonitorPlayerSlot
        {
            internal readonly string ClientId;
            internal readonly Transform Root;
            internal readonly MeshRenderer Core;
            internal readonly Transform PetalRing;
            internal readonly GameObject[] Petals;
            internal readonly GameObject ShieldVisual;
            internal readonly Transform ArRoot;
            internal readonly LineRenderer FovFrustum;
            internal readonly LineRenderer SightRay;
            internal readonly MeshRenderer FloorRing;
            internal readonly MeshRenderer ReticleRing;
            internal readonly TextMesh ArTag;
            internal readonly bool IsRedTeam;
            internal readonly int MaxPetals;
            internal int VisiblePetals;
            internal bool HasInitialPose;
            internal Vector3 SmoothedHeadPos;
            internal Quaternion SmoothedHeadRot;
            internal Vector3 PrevFootPos;
            internal float SmoothedSpeed;
            internal SpectatorPlayerDto LatestDto;

            internal MonitorPlayerSlot(string clientId, Transform root, MeshRenderer core, Transform petalRing, GameObject[] petals,
                GameObject shieldVisual, Transform arRoot, LineRenderer fovFrustum, LineRenderer sightRay,
                MeshRenderer floorRing, MeshRenderer reticleRing, TextMesh arTag, bool isRedTeam, int maxPetals)
            {
                ClientId = clientId;
                Root = root;
                Core = core;
                PetalRing = petalRing;
                Petals = petals;
                ShieldVisual = shieldVisual;
                ArRoot = arRoot;
                FovFrustum = fovFrustum;
                SightRay = sightRay;
                FloorRing = floorRing;
                ReticleRing = reticleRing;
                ArTag = arTag;
                IsRedTeam = isRedTeam;
                MaxPetals = maxPetals;
                VisiblePetals = maxPetals;
            }

            internal void DestroyAll()
            {
                if (Root) Destroy(Root.gameObject);
                if (ShieldVisual) Destroy(ShieldVisual);
                if (ArRoot) Destroy(ArRoot.gameObject);
            }
        }
    }
}
