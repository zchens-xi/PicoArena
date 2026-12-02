using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;

namespace PicoArena
{
    [Serializable, Preserve]
    internal sealed class RoomRulesDto
    {
        public int maxPetals = 4;
        public int shieldHp = 3;
        public int duration = 80;
        public float orbSpeed = 16f;
        public int winKo = 5;
    }

    [Serializable, Preserve]
    internal sealed class RoomPlayerDto
    {
        public string id = "";
        public string name = "";
        public string device = "PICO";
        public int team;
        public int slot;
        public int petals = 4;
        public int ko;
        public bool alive = true;
    }

    [Serializable, Preserve]
    internal sealed class RoomStateDto
    {
        public string code = "";
        public string state = "WAITING";
        public float countdown;
        public float timeLeft;
        public RoomRulesDto rules = new RoomRulesDto();
        public int blueScore;
        public int redScore;
        public int winner = -1;
        public RoomPlayerDto[] players = Array.Empty<RoomPlayerDto>();
    }

    [Serializable, Preserve]
    internal sealed class RoomSummaryDto
    {
        public string code = "";
        public int count;
        public int max = 6;
        public string state = "WAITING";
        public int maxPetals = 4;
        public int duration = 80;
    }

    [Serializable, Preserve]
    internal sealed class RoomListDto
    {
        public RoomSummaryDto[] rooms = Array.Empty<RoomSummaryDto>();
    }

    [Serializable, Preserve]
    internal sealed class ServerInfoDto
    {
        public string version = "V2";
        public int udpPort = ArenaLanSync.ServerUdpPort;
        public int httpPort = ArenaLanSync.DefaultHttpPort;
        public int discoveryPort = ArenaLanSync.DiscoveryPort;
        public string[] lanIps = Array.Empty<string>();
        public float uptime;
    }

    [Serializable, Preserve]
    internal sealed class DeviceInfoDto
    {
        public string id = "";
        public string ip = "";
        public string name = "";
        public string device = "";
        public string appState = "";
        public string roomCode = "";
        public int petals;
        public int maxPetals = 4;
        public int shieldHp;
        public int maxShieldHp = 3;
        public bool anchorLocated;
        public float fps;
        public string mode = "";
        public string role = "player";
        public float lastSeenMs;
        public bool hasFpv;
        public float fpvUpdatedMs;
    }

    [Serializable, Preserve]
    internal sealed class DeviceListDto
    {
        public DeviceInfoDto[] devices = Array.Empty<DeviceInfoDto>();
        public double serverTime;
    }

    [Serializable, Preserve]
    internal sealed class KickedNoticeDto
    {
        public string code = "";
        public string id = "";
        public string reason = "";
    }

    internal struct RemotePoseState
    {
        internal string ClientId;
        internal byte Slot;
        internal Vector3 HeadPos;
        internal Quaternion HeadRot;
        internal float HeadYaw;
        internal bool ShieldActive;
        internal Vector3 ShieldPos;
        internal Quaternion ShieldRot;
        internal int PetalsLeft;
        internal int KoScore;
        internal float ReceivedAt;
        internal int LastSeq;
        internal bool Valid;
    }

    internal struct RemoteFireEvent
    {
        internal byte Slot;
        internal string ClientId;
        internal int SeqId;
        internal Vector3 Origin;
        internal Vector3 Direction;
        internal bool Charged;
        internal int Team;
    }

    internal struct RemoteHitEvent
    {
        internal byte AttackerSlot;
        internal string VictimId;
        internal int SeqId;
        internal int Damage;
    }

    internal sealed class ArenaLanSync : IDisposable
    {
        internal const int ServerUdpPort = 47910;
        internal const int DiscoveryPort = 47911;
        internal const int DefaultHttpPort = 8765;

        internal const byte MsgPose = 0x01;
        internal const byte MsgFire = 0x02;
        internal const byte MsgHit = 0x03;
        private const byte MsgJoinRoom = 0x10;
        private const byte MsgLeaveRoom = 0x11;
        private const byte MsgSwitchTeam = 0x12;
        private const byte MsgListRooms = 0x13;
        internal const byte MsgClientAnnounce = 0x14;
        private const byte MsgRoomState = 0x20;
        private const byte MsgRoomList = 0x21;
        private const byte MsgKicked = 0x22;
        private const string ServerBeaconPrefix = "PICO_SRV_V2|";
        internal const int SeenKeyWindow = 512;
        private const float ServerSilenceTimeout = 5.5f;
        private const float InRoomSilenceRejoinSec = 6.5f;

        private readonly UdpClient gameSocket;
        private readonly UdpClient discoverySocket;
        private readonly HttpClient httpClient;
        private readonly string localId;
        private readonly byte[] localIdBytes = new byte[8];
        private readonly string localDevice;
        private readonly string localName;
        private readonly Queue<RemoteFireEvent> fireQueue = new Queue<RemoteFireEvent>();
        private readonly Queue<RemoteHitEvent> hitQueue = new Queue<RemoteHitEvent>();
        private readonly HashSet<string> seenFireKeys = new HashSet<string>();
        private readonly Queue<string> seenFireOrder = new Queue<string>();
        private readonly HashSet<string> seenHitKeys = new HashSet<string>();
        private readonly Queue<string> seenHitOrder = new Queue<string>();
        private readonly List<RoomSummaryDto> tempRooms = new List<RoomSummaryDto>();
        private readonly byte[] poseBuf = new byte[76];
        private readonly byte[] fireBuf = new byte[40];
        private readonly byte[] hitBuf = new byte[26];
        private readonly object httpFallbackLock = new object();

        private IPEndPoint serverEndPoint;
        private bool serverPinned;
        private int serverHttpPort = DefaultHttpPort;
        private float lastServerPacketTime = float.NegativeInfinity;
        private float lastBeaconTime = float.NegativeInfinity;
        private float lastPoseSentTime = float.NegativeInfinity;
        private float lastRoomListReqTime = float.NegativeInfinity;
        private float lastAnnounceSentTime = float.NegativeInfinity;
        private float lastHttpFallbackTime = float.NegativeInfinity;
        private readonly float startedAt;
        private int nextPoseSeq = 1;
        private int nextSeqId = 1;
        private bool roomStateDirty;
        private bool roomListDirty;
        private string pendingRoomCode;
        private int pendingTeam = -1;
        private bool pendingJoinManual;
        private string kickedRoomCode;
        private string lastJoinedRoomCode;
        private int lastJoinedTeam = -1;
        private float lastJoinAttemptTime = float.NegativeInfinity;
        private bool disposed;
        private volatile bool httpFallbackInFlight;
        private ServerInfoDto pendingFallbackInfo;
        private string pendingFallbackHost;

        internal readonly Dictionary<string, RemotePoseState> RemotePoses = new Dictionary<string, RemotePoseState>();
        internal readonly List<RoomSummaryDto> DiscoveredRooms = new List<RoomSummaryDto>();

        // Kept for backward compatibility with ArenaPractice.HadoJuice.cs
        internal RemotePoseState RemotePose;
        internal RoomStateDto CurrentRoom { get; set; }
        internal string LocalId => localId;
        internal string LocalName => localName;
        internal string LocalDevice => localDevice;
        internal int LocalTeam { get; private set; }
        internal byte LocalSlot { get; private set; } = 255;
        internal bool HasServer => serverEndPoint != null;
        internal string ServerIp => serverEndPoint != null ? serverEndPoint.Address.ToString() : "";
        internal int ServerUdpPortActual => serverEndPoint != null ? serverEndPoint.Port : ServerUdpPort;
        internal int ServerHttpPort => serverHttpPort;
        internal bool IsServerPinned => serverPinned;
        internal bool InRoom => CurrentRoom != null && !string.IsNullOrEmpty(CurrentRoom.code);
        internal bool IsConnected => serverEndPoint != null &&
            (Time.unscaledTime - lastServerPacketTime <= ServerSilenceTimeout || Time.unscaledTime - lastBeaconTime <= ServerSilenceTimeout);
        internal string RemoteLabel => serverEndPoint != null
            ? (InRoom ? $"ROOM #{CurrentRoom.code}" : serverEndPoint.Address.ToString())
            : "SEARCHING SERVER...";

        internal ArenaLanSync(string device, string playerName = null, string explicitServerIp = null,
            int explicitServerPort = ServerUdpPort, int explicitHttpPort = DefaultHttpPort)
        {
            localDevice = string.IsNullOrEmpty(device) ? "PICO" : device;
            localId = Guid.NewGuid().ToString("N").Substring(0, 8);
            EncodeFixedId(localId, localIdBytes, 0);
            localName = string.IsNullOrEmpty(playerName) ? $"{localDevice}-{localId.Substring(0, 4).ToUpperInvariant()}" : playerName;
            if (explicitHttpPort > 0)
                serverHttpPort = explicitHttpPort;
            startedAt = Time.unscaledTime;

            gameSocket = BindEphemeralUdp();
            discoverySocket = BindBroadcastListener(DiscoveryPort);
            httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) };

            if (!string.IsNullOrEmpty(explicitServerIp))
                SetServer(explicitServerIp, explicitServerPort, pin: true);

            Debug.Log($"[PicoArena V2] Client started id={localId} name={localName} device={localDevice} disc={(discoverySocket != null ? "ok" : "fallback")}");
        }

        internal void SetServer(string ipText, int udpPort = ServerUdpPort, bool pin = true)
        {
            if (string.IsNullOrEmpty(ipText))
                return;
            if (IPAddress.TryParse(ipText.Trim(), out IPAddress ip))
            {
                int targetPort = udpPort > 0 ? udpPort : ServerUdpPort;
                bool changed = serverEndPoint == null || !serverEndPoint.Address.Equals(ip) || serverEndPoint.Port != targetPort;
                serverEndPoint = new IPEndPoint(ip, targetPort);
                serverPinned = pin;
                if (changed)
                {
                    lastServerPacketTime = float.NegativeInfinity;
                    lastBeaconTime = float.NegativeInfinity;
                    lastAnnounceSentTime = float.NegativeInfinity;
                }
                Debug.Log($"[PicoArena V2] Server endpoint set: {serverEndPoint} (pinned={serverPinned})");
                RequestRoomList();
            }
        }

        internal void SetHttpPort(int httpPort)
        {
            if (httpPort > 0)
                serverHttpPort = httpPort;
        }

        internal void Poll(float now, bool sendPose, Vector3 headPos, Quaternion headRot,
            bool shieldActive, Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore)
        {
            ApplyPendingHttpFallback(now);
            DrainDiscovery(now);
            DrainGame(now);
            MaybeStartHttpDiscoveryFallback(now);

            // Detect silent eviction / Wi-Fi drop while InRoom so we auto-rejoin cleanly
            if (InRoom && serverEndPoint != null && !float.IsInfinity(lastServerPacketTime) &&
                now - lastServerPacketTime > InRoomSilenceRejoinSec)
            {
                Debug.LogWarning($"[PicoArena V2] Room #{CurrentRoom.code} silent for >{InRoomSilenceRejoinSec}s, queueing auto-rejoin.");
                string code = !string.IsNullOrEmpty(lastJoinedRoomCode) ? lastJoinedRoomCode : CurrentRoom.code;
                int team = lastJoinedTeam >= 0 ? lastJoinedTeam : LocalTeam;
                CurrentRoom = null;
                LocalSlot = 255;
                RemotePoses.Clear();
                roomStateDirty = true;
                if (!string.IsNullOrEmpty(code))
                {
                    pendingRoomCode = code;
                    pendingTeam = team;
                    pendingJoinManual = false;
                    lastJoinAttemptTime = float.NegativeInfinity;
                }
            }

            // Retry pending room join until acknowledged
            if (!string.IsNullOrEmpty(pendingRoomCode) && serverEndPoint != null)
            {
                if (InRoom && CurrentRoom.code == pendingRoomCode)
                {
                    pendingRoomCode = null;
                    pendingJoinManual = false;
                }
                else if (now - lastJoinAttemptTime >= 0.75f)
                {
                    lastJoinAttemptTime = now;
                    SendJoinPacket(pendingRoomCode, pendingTeam, manual: pendingJoinManual);
                }
            }

            // Periodically refresh room list when browsing
            if (!InRoom && serverEndPoint != null && now - lastRoomListReqTime >= 2.0f)
            {
                lastRoomListReqTime = now;
                RequestRoomList();
            }

            // 60 Hz compact binary pose stream when in a room
            if (sendPose && InRoom && serverEndPoint != null && now - lastPoseSentTime >= 0.016f)
            {
                lastPoseSentTime = now;
                SendPose(headPos, headRot, shieldActive, shieldPos, shieldRot, petalsLeft, koScore);
            }
        }

        internal void PollAnnounce(float now, string appState, string mode, string role,
            int petals, int maxPetals, int shieldHp, int maxShieldHp, bool anchorLocated, float fps)
        {
            if (disposed || now - lastAnnounceSentTime < 1.0f)
                return;
            lastAnnounceSentTime = now;
            SendClientAnnounce(appState, mode, role, petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps);
        }

        internal void NotifyApplicationResumed()
        {
            lastAnnounceSentTime = float.NegativeInfinity;
            string roomToRejoin = InRoom ? CurrentRoom.code : lastJoinedRoomCode;
            if (!string.IsNullOrEmpty(roomToRejoin) && serverEndPoint != null)
            {
                int team = InRoom ? LocalTeam : lastJoinedTeam;
                lastJoinAttemptTime = Time.unscaledTime;
                SendJoinPacket(roomToRejoin, team, manual: false);
            }
            else if (serverEndPoint != null)
            {
                RequestRoomList();
            }
        }

        internal static string BuildClientAnnounceJson(string id, string name, string device, string roomCode,
            string appState, string mode, string role, int petals, int maxPetals, int shieldHp, int maxShieldHp,
            bool anchorLocated, float fps)
        {
            string code = roomCode ?? "";
            string safeState = string.IsNullOrEmpty(appState) ? "Title" : appState;
            string safeMode = string.IsNullOrEmpty(mode) ? "Offline" : mode;
            string safeRole = string.IsNullOrEmpty(role) ? "player" : role;
            string fpsText = (float.IsNaN(fps) || float.IsInfinity(fps) ? 0f : Mathf.Clamp(fps, 0f, 999f))
                .ToString("0.0", CultureInfo.InvariantCulture);

            return
                $"{{\"id\":\"{EscapeJson(id)}\"," +
                $"\"name\":\"{EscapeJson(name)}\"," +
                $"\"device\":\"{EscapeJson(device)}\"," +
                $"\"appState\":\"{EscapeJson(safeState)}\"," +
                $"\"roomCode\":\"{EscapeJson(code)}\"," +
                $"\"petals\":{petals}," +
                $"\"maxPetals\":{maxPetals}," +
                $"\"shieldHp\":{shieldHp}," +
                $"\"maxShieldHp\":{maxShieldHp}," +
                $"\"anchorLocated\":{(anchorLocated ? "true" : "false")}," +
                $"\"fps\":{fpsText}," +
                $"\"mode\":\"{EscapeJson(safeMode)}\"," +
                $"\"role\":\"{EscapeJson(safeRole)}\"}}";
        }

        internal void SendClientAnnounce(string appState, string mode, string role,
            int petals, int maxPetals, int shieldHp, int maxShieldHp, bool anchorLocated, float fps)
        {
            string code = InRoom ? CurrentRoom.code : "";
            string json = BuildClientAnnounceJson(localId, localName, localDevice, code,
                appState, mode, role, petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps);

            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] packet = new byte[payload.Length + 1];
            packet[0] = MsgClientAnnounce;
            Buffer.BlockCopy(payload, 0, packet, 1, payload.Length);

            if (serverEndPoint != null)
            {
                SendRaw(packet, packet.Length);
            }
            else if (gameSocket != null)
            {
                try
                {
                    gameSocket.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, ServerUdpPort));
                }
                catch
                {
                }
            }
        }

        internal async Task<DeviceListDto> FetchDevicesAsync(string host = null, int port = -1)
        {
            if (disposed || httpClient == null)
                return null;
            string targetHost = !string.IsNullOrEmpty(host) ? host : ServerIp;
            int targetPort = port > 0 ? port : serverHttpPort;
            if (string.IsNullOrEmpty(targetHost) || targetPort <= 0)
                return null;
            try
            {
                string json = await httpClient.GetStringAsync($"http://{targetHost}:{targetPort}/api/devices").ConfigureAwait(false);
                if (string.IsNullOrEmpty(json))
                    return null;
                return JsonUtility.FromJson<DeviceListDto>(json);
            }
            catch
            {
                return null;
            }
        }

        internal async Task<ServerInfoDto> FetchServerInfoAsync(string host = null, int port = -1)
        {
            if (disposed || httpClient == null)
                return null;
            string targetHost = !string.IsNullOrEmpty(host) ? host : ServerIp;
            int targetPort = port > 0 ? port : serverHttpPort;
            if (string.IsNullOrEmpty(targetHost) || targetPort <= 0)
                return null;
            try
            {
                string json = await httpClient.GetStringAsync($"http://{targetHost}:{targetPort}/api/info").ConfigureAwait(false);
                if (string.IsNullOrEmpty(json))
                    return null;
                return JsonUtility.FromJson<ServerInfoDto>(json);
            }
            catch
            {
                return null;
            }
        }

        internal void RequestRoomList()
        {
            if (serverEndPoint == null)
                return;
            SendJsonControl(MsgListRooms, $"{{\"id\":\"{EscapeJson(localId)}\"}}");
        }

        internal void JoinRoom(string code, int team = -1)
        {
            if (string.IsNullOrEmpty(code))
                return;
            pendingRoomCode = code.Trim();
            pendingTeam = team;
            pendingJoinManual = true;
            kickedRoomCode = null;
            lastJoinedRoomCode = pendingRoomCode;
            lastJoinedTeam = team;
            lastJoinAttemptTime = float.NegativeInfinity;
            RemotePoses.Clear();
            seenFireKeys.Clear();
            seenFireOrder.Clear();
            seenHitKeys.Clear();
            seenHitOrder.Clear();
            if (serverEndPoint != null)
            {
                lastJoinAttemptTime = Time.unscaledTime;
                SendJoinPacket(pendingRoomCode, pendingTeam, manual: true);
            }
        }

        internal void LeaveRoom()
        {
            pendingRoomCode = null;
            pendingTeam = -1;
            pendingJoinManual = false;
            kickedRoomCode = null;
            lastJoinedRoomCode = null;
            lastJoinedTeam = -1;
            if (serverEndPoint != null)
            {
                string json = $"{{\"id\":\"{EscapeJson(localId)}\"}}";
                for (int i = 0; i < 3; i++)
                    SendJsonControl(MsgLeaveRoom, json);
            }
            CurrentRoom = null;
            LocalSlot = 255;
            LocalTeam = 0;
            RemotePoses.Clear();
            seenFireKeys.Clear();
            seenFireOrder.Clear();
            seenHitKeys.Clear();
            seenHitOrder.Clear();
            roomStateDirty = true;
        }

        internal void SwitchTeam(int team)
        {
            if (serverEndPoint == null || !InRoom)
                return;
            int clamped = team == 1 ? 1 : 0;
            lastJoinedTeam = clamped;
            SendJsonControl(MsgSwitchTeam, $"{{\"id\":\"{EscapeJson(localId)}\",\"team\":{clamped}}}");
        }

        internal bool ConsumeRoomStateChanged()
        {
            if (!roomStateDirty)
                return false;
            roomStateDirty = false;
            return true;
        }

        internal bool ConsumeKicked(out string roomCode)
        {
            if (kickedRoomCode == null)
            {
                roomCode = "";
                return false;
            }
            roomCode = kickedRoomCode;
            kickedRoomCode = null;
            return true;
        }

        internal bool ConsumeRoomListChanged()
        {
            if (!roomListDirty)
                return false;
            roomListDirty = false;
            return true;
        }

        internal bool TryDequeueFire(out RemoteFireEvent ev)
        {
            if (fireQueue.Count > 0)
            {
                ev = fireQueue.Dequeue();
                return true;
            }
            ev = default;
            return false;
        }

        internal bool TryDequeueHit(out RemoteHitEvent ev)
        {
            if (hitQueue.Count > 0)
            {
                ev = hitQueue.Dequeue();
                return true;
            }
            ev = default;
            return false;
        }

        internal static int PackFirePacket(byte[] dst, byte slot, byte[] idBytes, int seq, Vector3 origin, Vector3 direction, bool charged, int team)
        {
            int o = 0;
            dst[o++] = MsgFire;
            dst[o++] = slot;
            Buffer.BlockCopy(idBytes, 0, dst, o, 8);
            o += 8;
            PutInt(dst, ref o, seq);
            PutVec3(dst, ref o, origin);
            PutVec3(dst, ref o, direction);
            dst[o++] = charged ? (byte)1 : (byte)0;
            dst[o++] = (byte)(team == 1 ? 1 : 0);
            return o;
        }

        internal static int PackHitPacket(byte[] dst, byte attackerSlot, string victimId, int seq, int damage, byte[] localIdBytes)
        {
            int o = 0;
            dst[o++] = MsgHit;
            dst[o++] = attackerSlot;
            EncodeFixedId(victimId, dst, o);
            o += 8;
            PutInt(dst, ref o, seq);
            PutInt(dst, ref o, damage);
            Buffer.BlockCopy(localIdBytes, 0, dst, o, 8);
            o += 8;
            return o;
        }

        internal static int PackPosePacket(byte[] dst, byte slot, byte[] idBytes, int seq, Vector3 headPos, Quaternion headRot,
            bool shieldActive, Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore)
        {
            int o = 0;
            dst[o++] = MsgPose;
            dst[o++] = slot;
            Buffer.BlockCopy(idBytes, 0, dst, o, 8);
            o += 8;
            PutInt(dst, ref o, seq);
            PutVec3(dst, ref o, headPos);
            PutQuat(dst, ref o, headRot);
            dst[o++] = shieldActive ? (byte)1 : (byte)0;
            PutVec3(dst, ref o, shieldPos);
            PutQuat(dst, ref o, shieldRot);
            dst[o++] = (byte)Mathf.Clamp(petalsLeft, 0, 255);
            PutInt(dst, ref o, koScore);
            return o;
        }

        internal void SendFire(Vector3 origin, Vector3 direction, bool charged)
        {
            if (serverEndPoint == null || !InRoom)
                return;
            int len = PackFirePacket(fireBuf, LocalSlot, localIdBytes, nextSeqId++, origin, direction, charged, LocalTeam);
            SendRaw(fireBuf, len);
            SendRaw(fireBuf, len);
        }

        internal void SendHit(string victimId, int damage, int attackerSlot = -1)
        {
            if (serverEndPoint == null || !InRoom || string.IsNullOrEmpty(victimId))
                return;
            byte slot = attackerSlot >= 0 ? (byte)attackerSlot : LocalSlot;
            int len = PackHitPacket(hitBuf, slot, victimId, nextSeqId++, damage, localIdBytes);
            SendRaw(hitBuf, len);
            SendRaw(hitBuf, len);
        }

        private void SendJoinPacket(string code, int team, bool manual = false)
        {
            string teamPart = (team == 0 || team == 1) ? $",\"team\":{team}" : "";
            string manualPart = manual ? ",\"manual\":true" : "";
            string json = $"{{\"id\":\"{EscapeJson(localId)}\",\"name\":\"{EscapeJson(localName)}\",\"device\":\"{EscapeJson(localDevice)}\",\"code\":\"{EscapeJson(code)}\"{teamPart}{manualPart}}}";
            SendJsonControl(MsgJoinRoom, json);
        }

        private void SendPose(Vector3 headPos, Quaternion headRot,
            bool shieldActive, Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore)
        {
            int len = PackPosePacket(poseBuf, LocalSlot, localIdBytes, nextPoseSeq++, headPos, headRot, shieldActive, shieldPos, shieldRot, petalsLeft, koScore);
            SendRaw(poseBuf, len);
        }

        private void SendJsonControl(byte msgType, string json)
        {
            if (serverEndPoint == null)
                return;
            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] packet = new byte[payload.Length + 1];
            packet[0] = msgType;
            Buffer.BlockCopy(payload, 0, packet, 1, payload.Length);
            SendRaw(packet, packet.Length);
        }

        private void SendRaw(byte[] data, int len)
        {
            if (serverEndPoint == null || gameSocket == null || disposed)
                return;
            try
            {
                gameSocket.Send(data, len, serverEndPoint);
            }
            catch
            {
            }
        }

        private void ApplyPendingHttpFallback(float now)
        {
            ServerInfoDto info = null;
            string host = null;
            lock (httpFallbackLock)
            {
                if (pendingFallbackInfo != null)
                {
                    info = pendingFallbackInfo;
                    host = pendingFallbackHost;
                    pendingFallbackInfo = null;
                    pendingFallbackHost = null;
                }
            }
            if (info == null || string.IsNullOrEmpty(host))
                return;

            if (!serverPinned && !InRoom &&
                (serverEndPoint == null || (now - lastBeaconTime > ServerSilenceTimeout && now - lastServerPacketTime > ServerSilenceTimeout)))
            {
                if (IPAddress.TryParse(host, out IPAddress ip))
                {
                    int udpPort = info.udpPort > 0 ? info.udpPort : ServerUdpPort;
                    bool changed = serverEndPoint == null || !serverEndPoint.Address.Equals(ip) || serverEndPoint.Port != udpPort;
                    serverEndPoint = new IPEndPoint(ip, udpPort);
                    if (info.httpPort > 0)
                        serverHttpPort = info.httpPort;
                    lastBeaconTime = now;
                    if (changed)
                    {
                        lastServerPacketTime = float.NegativeInfinity;
                        Debug.Log($"[PicoArena V2] HTTP /api/info fallback discovered server at {serverEndPoint} (HTTP :{serverHttpPort})");
                        RequestRoomList();
                    }
                }
            }
        }

        private void MaybeStartHttpDiscoveryFallback(float now)
        {
            if (disposed || httpFallbackInFlight || serverPinned || InRoom)
                return;
            bool needFallback = discoverySocket == null
                || (serverEndPoint == null && now - startedAt >= 1.5f)
                || (serverEndPoint != null && now - lastBeaconTime > ServerSilenceTimeout && now - lastServerPacketTime > ServerSilenceTimeout);
            if (!needFallback || now - lastHttpFallbackTime < 2.5f)
                return;

            lastHttpFallbackTime = now;
            httpFallbackInFlight = true;
            int basePort = serverHttpPort > 0 ? serverHttpPort : DefaultHttpPort;
            Task.Run(async () =>
            {
                try
                {
                    int[] candidatePorts = basePort == DefaultHttpPort
                        ? new[] { 8765, 8766, 8767, 8768 }
                        : new[] { basePort, 8765, 8766 };

                    foreach (int port in candidatePorts)
                    {
                        if (disposed)
                            return;
                        ServerInfoDto info = await FetchServerInfoAsync("127.0.0.1", port).ConfigureAwait(false);
                        if (info != null && info.udpPort > 0)
                        {
                            lock (httpFallbackLock)
                            {
                                pendingFallbackInfo = info;
                                pendingFallbackHost = "127.0.0.1";
                            }
                            return;
                        }
                    }
                }
                finally
                {
                    httpFallbackInFlight = false;
                }
            });
        }

        private void DrainDiscovery(float now)
        {
            if (discoverySocket == null)
                return;
            int budget = 64;
            while (discoverySocket.Available > 0 && budget-- > 0)
            {
                byte[] data;
                var ep = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    data = discoverySocket.Receive(ref ep);
                }
                catch (SocketException se)
                {
                    if (se.SocketErrorCode == SocketError.WouldBlock)
                        break;
                    if (se.SocketErrorCode == SocketError.ConnectionReset ||
                        se.SocketErrorCode == SocketError.Interrupted)
                        continue;
                    break;
                }
                catch
                {
                    break;
                }

                if (data == null || data.Length == 0)
                    continue;

                try
                {
                    string text = Encoding.UTF8.GetString(data);
                    if (!text.StartsWith(ServerBeaconPrefix, StringComparison.Ordinal))
                        continue;

                    string[] parts = text.Substring(ServerBeaconPrefix.Length).Split('|');
                    if (parts.Length < 2)
                        continue;
                    if (!int.TryParse(parts[0], out int udpPort) || udpPort <= 0)
                        udpPort = ServerUdpPort;
                    int.TryParse(parts[1], out int httpPort);

                    bool sameEndpoint = serverEndPoint != null &&
                        serverEndPoint.Address.Equals(ep.Address) &&
                        serverEndPoint.Port == udpPort;

                    if (serverPinned)
                    {
                        if (!sameEndpoint)
                            continue;
                        if (httpPort > 0)
                            serverHttpPort = httpPort;
                        lastBeaconTime = now;
                    }
                    else
                    {
                        if (InRoom && !sameEndpoint)
                            continue;

                        bool currentAlive = serverEndPoint != null &&
                            (now - lastServerPacketTime <= ServerSilenceTimeout || now - lastBeaconTime <= ServerSilenceTimeout);
                        if (!sameEndpoint && currentAlive)
                            continue;

                        if (!sameEndpoint)
                        {
                            serverEndPoint = new IPEndPoint(ep.Address, udpPort);
                            lastServerPacketTime = float.NegativeInfinity;
                            Debug.Log($"[PicoArena V2] Discovered control server at {serverEndPoint} (HTTP :{(httpPort > 0 ? httpPort : serverHttpPort)})");
                        }
                        if (httpPort > 0)
                            serverHttpPort = httpPort;
                        lastBeaconTime = now;
                    }

                    // Parse rooms_csv: code:count:max:hp:dur:state;...
                    if (parts.Length >= 3)
                        ParseBeaconRooms(parts[2]);
                }
                catch
                {
                }
            }
        }

        private void ParseBeaconRooms(string csv)
        {
            tempRooms.Clear();
            if (!string.IsNullOrEmpty(csv))
            {
                string[] entries = csv.Split(';');
                for (int i = 0; i < entries.Length; i++)
                {
                    if (string.IsNullOrEmpty(entries[i]))
                        continue;
                    string[] f = entries[i].Split(':');
                    if (f.Length < 6)
                        continue;
                    tempRooms.Add(new RoomSummaryDto
                    {
                        code = f[0],
                        count = ParseIntOr(f[1], 0),
                        max = ParseIntOr(f[2], 6),
                        maxPetals = ParseIntOr(f[3], 4),
                        duration = ParseIntOr(f[4], 80),
                        state = f[5]
                    });
                }
            }
            ApplyDiscoveredRoomsIfChanged(tempRooms);
        }

        private void ApplyDiscoveredRoomsIfChanged(List<RoomSummaryDto> nextRooms)
        {
            bool changed = DiscoveredRooms.Count != nextRooms.Count;
            if (!changed)
            {
                for (int i = 0; i < nextRooms.Count; i++)
                {
                    RoomSummaryDto a = DiscoveredRooms[i];
                    RoomSummaryDto b = nextRooms[i];
                    if (a.code != b.code || a.count != b.count || a.max != b.max ||
                        a.maxPetals != b.maxPetals || a.duration != b.duration || a.state != b.state)
                    {
                        changed = true;
                        break;
                    }
                }
            }
            if (!changed)
                return;

            DiscoveredRooms.Clear();
            DiscoveredRooms.AddRange(nextRooms);
            roomListDirty = true;
        }

        private void DrainGame(float now)
        {
            if (gameSocket == null)
                return;
            int budget = 128;
            while (gameSocket.Available > 0 && budget-- > 0)
            {
                byte[] data;
                var ep = new IPEndPoint(IPAddress.Any, 0);
                try
                {
                    data = gameSocket.Receive(ref ep);
                }
                catch (SocketException se)
                {
                    if (se.SocketErrorCode == SocketError.WouldBlock)
                        break;
                    if (se.SocketErrorCode == SocketError.ConnectionReset ||
                        se.SocketErrorCode == SocketError.Interrupted)
                        continue;
                    break;
                }
                catch
                {
                    break;
                }

                if (data == null || data.Length < 1)
                    continue;

                if (serverEndPoint == null && !serverPinned)
                    serverEndPoint = ep;
                if (serverEndPoint != null && (serverPinned || InRoom) &&
                    (!ep.Address.Equals(serverEndPoint.Address) || ep.Port != serverEndPoint.Port))
                    continue;
                lastServerPacketTime = now;

                try
                {
                    byte type = data[0];
                    if (type == MsgRoomState && data.Length > 1)
                    {
                        string json = Encoding.UTF8.GetString(data, 1, data.Length - 1);
                        HandleRoomState(json);
                    }
                    else if (type == MsgRoomList && data.Length > 1)
                    {
                        string json = Encoding.UTF8.GetString(data, 1, data.Length - 1);
                        HandleRoomList(json);
                    }
                    else if (type == MsgKicked)
                    {
                        string json = data.Length > 1 ? Encoding.UTF8.GetString(data, 1, data.Length - 1) : "";
                        HandleKickedPacket(json);
                    }
                    else if (type == MsgPose && data.Length >= 76)
                    {
                        HandlePosePacket(data, now);
                    }
                    else if (type == MsgFire && data.Length >= 40)
                    {
                        HandleFirePacket(data);
                    }
                    else if (type == MsgHit && data.Length >= 18)
                    {
                        HandleHitPacket(data);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[PicoArena V2] Packet parse error: {ex.Message}");
                }
            }
        }

        private void HandleRoomState(string json)
        {
            try
            {
                RoomStateDto dto = JsonUtility.FromJson<RoomStateDto>(json);
                if (dto == null || string.IsNullOrEmpty(dto.code))
                    return;
                if (dto.rules == null)
                    dto.rules = new RoomRulesDto();
                if (dto.players == null)
                    dto.players = Array.Empty<RoomPlayerDto>();

                bool foundSelf = false;
                for (int i = 0; i < dto.players.Length; i++)
                {
                    RoomPlayerDto p = dto.players[i];
                    if (p != null && p.id == localId)
                    {
                        foundSelf = true;
                        LocalTeam = p.team == 1 ? 1 : 0;
                        LocalSlot = (byte)Mathf.Clamp(p.slot, 0, 255);
                        lastJoinedTeam = LocalTeam;
                        break;
                    }
                }

                if (!foundSelf)
                {
                    bool wasInThisRoom = InRoom && CurrentRoom.code == dto.code;
                    CurrentRoom = null;
                    LocalSlot = 255;
                    RemotePoses.Clear();
                    roomStateDirty = true;
                    if (wasInThisRoom && kickedRoomCode == null && !string.IsNullOrEmpty(lastJoinedRoomCode))
                    {
                        pendingRoomCode = lastJoinedRoomCode;
                        pendingTeam = lastJoinedTeam;
                        pendingJoinManual = false;
                        lastJoinAttemptTime = float.NegativeInfinity;
                    }
                    return;
                }

                CurrentRoom = dto;
                if (dto.code == pendingRoomCode)
                {
                    pendingRoomCode = null;
                    pendingJoinManual = false;
                }
                lastJoinedRoomCode = dto.code;
                roomStateDirty = true;
                RemotePose.KoScore = LocalTeam == 0 ? dto.redScore : dto.blueScore;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena V2] Failed to parse ROOM_STATE: {ex.Message}");
            }
        }

        private void HandleKickedPacket(string json)
        {
            string code = CurrentRoom != null ? CurrentRoom.code : lastJoinedRoomCode;
            if (!string.IsNullOrEmpty(json))
            {
                try
                {
                    KickedNoticeDto dto = JsonUtility.FromJson<KickedNoticeDto>(json);
                    if (dto != null)
                    {
                        if (!string.IsNullOrEmpty(dto.id) && dto.id != localId)
                            return;
                        if (!string.IsNullOrEmpty(dto.code))
                            code = dto.code;
                    }
                }
                catch
                {
                }
            }

            bool wasRelevant = InRoom
                || !string.IsNullOrEmpty(pendingRoomCode)
                || !string.IsNullOrEmpty(lastJoinedRoomCode);

            pendingRoomCode = null;
            pendingTeam = -1;
            pendingJoinManual = false;
            lastJoinedRoomCode = null;
            lastJoinedTeam = -1;
            CurrentRoom = null;
            LocalSlot = 255;
            LocalTeam = 0;
            RemotePoses.Clear();
            seenFireKeys.Clear();
            seenFireOrder.Clear();
            seenHitKeys.Clear();
            seenHitOrder.Clear();
            if (wasRelevant)
                kickedRoomCode = code ?? "";
            roomStateDirty = true;
        }

        private void HandleRoomList(string json)
        {
            try
            {
                RoomListDto dto = JsonUtility.FromJson<RoomListDto>(json);
                if (dto == null || dto.rooms == null)
                    return;
                tempRooms.Clear();
                for (int i = 0; i < dto.rooms.Length; i++)
                    if (dto.rooms[i] != null && !string.IsNullOrEmpty(dto.rooms[i].code))
                        tempRooms.Add(dto.rooms[i]);
                ApplyDiscoveredRoomsIfChanged(tempRooms);
            }
            catch
            {
            }
        }

        private void HandlePosePacket(byte[] data, float now)
        {
            byte slot = data[1];
            string cid = DecodeFixedId(data, 2);
            if (string.IsNullOrEmpty(cid) || cid == localId)
                return;

            int o = 10;
            int seq = GetInt(data, ref o);
            if (RemotePoses.TryGetValue(cid, out RemotePoseState existing))
            {
                if (seq <= existing.LastSeq && existing.LastSeq - seq < 10000)
                    return;
            }

            Vector3 headPos = GetVec3(data, ref o);
            Quaternion headRot = GetQuat(data, ref o);
            bool shieldOn = data[o++] != 0;
            Vector3 shieldPos = GetVec3(data, ref o);
            Quaternion shieldRot = GetQuat(data, ref o);
            int petals = data[o++];
            int ko = GetInt(data, ref o);

            var state = new RemotePoseState
            {
                ClientId = cid,
                Slot = slot,
                HeadPos = headPos,
                HeadRot = headRot,
                HeadYaw = headRot.eulerAngles.y,
                ShieldActive = shieldOn,
                ShieldPos = shieldPos,
                ShieldRot = shieldRot,
                PetalsLeft = petals,
                KoScore = ko,
                ReceivedAt = now,
                LastSeq = seq,
                Valid = true
            };
            RemotePoses[cid] = state;
            RemotePose = state;
        }

        private void HandleFirePacket(byte[] data)
        {
            byte slot = data[1];
            string cid = DecodeFixedId(data, 2);
            if (string.IsNullOrEmpty(cid) || cid == localId)
                return;

            int o = 10;
            int seq = GetInt(data, ref o);
            Vector3 origin = GetVec3(data, ref o);
            Vector3 dir = GetVec3(data, ref o);
            bool charged = data[o++] != 0;
            int team = data[o++];

            string key = $"{cid}:{seq}";
            if (TryMarkSeen(seenFireKeys, seenFireOrder, key))
            {
                fireQueue.Enqueue(new RemoteFireEvent
                {
                    Slot = slot,
                    ClientId = cid,
                    SeqId = seq,
                    Origin = origin,
                    Direction = dir,
                    Charged = charged,
                    Team = team
                });
            }
        }

        private void HandleHitPacket(byte[] data)
        {
            byte attackerSlot = data[1];
            string victimId = DecodeFixedId(data, 2);
            int o = 10;
            int seq = GetInt(data, ref o);
            int dmg = GetInt(data, ref o);

            string key = $"{attackerSlot}:{victimId}:{seq}";
            if (TryMarkSeen(seenHitKeys, seenHitOrder, key))
            {
                hitQueue.Enqueue(new RemoteHitEvent
                {
                    AttackerSlot = attackerSlot,
                    VictimId = victimId,
                    SeqId = seq,
                    Damage = dmg
                });
            }
        }

        internal static bool TryMarkSeen(HashSet<string> set, Queue<string> order, string key)
        {
            if (!set.Add(key))
                return false;
            order.Enqueue(key);
            while (order.Count > SeenKeyWindow)
            {
                string oldest = order.Dequeue();
                set.Remove(oldest);
            }
            return true;
        }

        private static UdpClient BindEphemeralUdp()
        {
            var client = new UdpClient(0) { EnableBroadcast = true };
            try
            {
                const int SioUdpConnReset = -1744830452;
                client.Client.IOControl((IOControlCode)SioUdpConnReset, new byte[] { 0 }, null);
            }
            catch
            {
            }
            return client;
        }

#if UNITY_STANDALONE_LINUX || UNITY_ANDROID || UNITY_EDITOR_LINUX || UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
        [DllImport("libc", SetLastError = true)]
        private static extern int setsockopt(int sockfd, int level, int optname, ref int optval, int optlen);
#endif

        private static UdpClient BindBroadcastListener(int port)
        {
            try
            {
                var client = new UdpClient();
                try { client.Client.ExclusiveAddressUse = false; } catch { }
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
#if UNITY_STANDALONE_LINUX || UNITY_ANDROID || UNITY_EDITOR_LINUX
                try
                {
                    int reuse = 1;
                    setsockopt(client.Client.Handle.ToInt32(), 1 /* SOL_SOCKET */, 15 /* SO_REUSEPORT */, ref reuse, sizeof(int));
                }
                catch { }
#elif UNITY_STANDALONE_OSX || UNITY_EDITOR_OSX
                try
                {
                    int reuse = 1;
                    setsockopt(client.Client.Handle.ToInt32(), 0xffff /* SOL_SOCKET */, 0x0200 /* SO_REUSEPORT */, ref reuse, sizeof(int));
                }
                catch { }
#endif
                client.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                client.EnableBroadcast = true;
                return client;
            }
            catch
            {
                return null;
            }
        }

        internal static void EncodeFixedId(string id, byte[] dst, int offset)
        {
            string safe = id ?? string.Empty;
            for (int i = 0; i < 8; i++)
                dst[offset + i] = i < safe.Length ? (byte)safe[i] : (byte)' ';
        }

        internal static string DecodeFixedId(byte[] src, int offset)
        {
            if (src == null || offset < 0 || offset + 8 > src.Length)
                return string.Empty;
            string raw = Encoding.ASCII.GetString(src, offset, 8);
            int nul = raw.IndexOf('\0');
            if (nul >= 0)
                raw = raw.Substring(0, nul);
            return raw.Trim();
        }

        internal static string EscapeJson(string value)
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

        private static int ParseIntOr(string s, int fallback) =>
            int.TryParse(s, out int v) ? v : fallback;

        internal static void PutInt(byte[] b, ref int o, int v)
        {
            b[o++] = (byte)v;
            b[o++] = (byte)(v >> 8);
            b[o++] = (byte)(v >> 16);
            b[o++] = (byte)(v >> 24);
        }

        internal static void PutFloat(byte[] b, ref int o, float v)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(v), 0, b, o, 4);
            o += 4;
        }

        internal static void PutVec3(byte[] b, ref int o, Vector3 v)
        {
            PutFloat(b, ref o, v.x);
            PutFloat(b, ref o, v.y);
            PutFloat(b, ref o, v.z);
        }

        internal static void PutQuat(byte[] b, ref int o, Quaternion q)
        {
            PutFloat(b, ref o, q.x);
            PutFloat(b, ref o, q.y);
            PutFloat(b, ref o, q.z);
            PutFloat(b, ref o, q.w);
        }

        internal static int GetInt(byte[] b, ref int o)
        {
            int v = b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
            o += 4;
            return v;
        }

        internal static float GetFloat(byte[] b, ref int o)
        {
            float v = BitConverter.ToSingle(b, o);
            o += 4;
            return v;
        }

        internal static Vector3 GetVec3(byte[] b, ref int o) =>
            new Vector3(GetFloat(b, ref o), GetFloat(b, ref o), GetFloat(b, ref o));

        internal static Quaternion GetQuat(byte[] b, ref int o) =>
            new Quaternion(GetFloat(b, ref o), GetFloat(b, ref o), GetFloat(b, ref o), GetFloat(b, ref o));

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            try { gameSocket?.Close(); } catch { }
            try { discoverySocket?.Close(); } catch { }
            try { httpClient?.Dispose(); } catch { }
        }
    }
}
