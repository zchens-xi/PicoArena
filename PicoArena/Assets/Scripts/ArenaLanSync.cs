using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Scripting;
using Debug = UnityEngine.Debug;

namespace PicoArena
{
    [Serializable, Preserve]
    internal sealed class CrewCallDto { public string room,kind,actor; public int team,serial,reference; }

    [Serializable, Preserve]
    internal sealed class RoomRulesDto
    {
        public int maxPetals = 4;
        public int shieldHp = 3;
        public int duration = 80;
        public float orbSpeed = 16f;
        public int winKo = 5;
        public bool standardMode;
        public bool overtimeEnabled = true;
        public float overtimeDuration = 20f;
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
        public bool online = true;
        public bool located = true;
        public bool isBot;
        public int shieldHp;
        public uint shieldRevision;
        public int maxShieldHp;
        public float shieldRechargeIn;
        public int build;
        public float damageProtectionIn;
        public int energy;
        public float overdriveIn;
        public float overloadIn;
        public int hits;
        public int breaks;
        public int parries;
        public int saves;
        public float offsetX;
        public float offsetZ;
        public float offsetYaw;
        public uint offsetRevision;
        public float[] courtCornerOffsets;
    }

    [Serializable, Preserve]
    internal sealed class TacticalEventDto
    {
        public int serial;
        public string kind;
        public string actor;
        public string target;
        public int team;
        public float[] pos;
    }

    [Serializable, Preserve]
    internal sealed class RoomStateDto
    {
        public string code = "";
        public int stateSerial;
        public bool canStart;
        public string state = "WAITING";
        public float countdown;
        public float timeLeft;
        public RoomRulesDto rules = new RoomRulesDto();
        public int blueScore;
        public int redScore;
        public int winner = -1;
        public int combatVersion = 3;
        public bool overtime;
        public string mvpId;
        public TacticalEventDto[] tactics = Array.Empty<TacticalEventDto>();
        public string anchorId = "";
        public bool touchCourt;
        public BoxLayout box;
        public float courtWidth;
        public float courtLength;
        public string error = "";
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
        public string buildHash = "";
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
        public float rttMs;
        public int wifiFreqMhz;
        public string wifiBand = "";
        public int wifiRssi;
        public int wifiLinkMbps;
        public int wifiStd;
        public string wifiStdLabel = "";
        public bool hasFpv;
        public float fpvUpdatedMs;
        public string whepUrl = "";
        public string castMode = "";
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

    internal struct CombatHandPose
    {
        internal Vector3 Position;
        internal Quaternion Rotation;
        internal byte Charge;
        internal byte FirePulse;
        internal byte Build;
        internal bool Tracked;
        internal bool ShieldRequested;
    }

    internal enum CombatHitKind : byte
    {
        Body, Block, Parry, ShieldBreak, Protected
    }

    internal struct RemotePoseState
    {
        internal string ClientId;
        internal byte Slot;
        internal Vector3 HeadPos;
        internal Quaternion HeadRot;
        internal float HeadYaw;
        internal Vector3 HeadVel;
        internal bool ShieldActive;
        internal Vector3 ShieldPos;
        internal Quaternion ShieldRot;
        internal Vector3 ShieldVel;
        internal CombatHandPose Hand;
        internal int PetalsLeft;
        internal int KoScore;
        internal float ReceivedAt;
        internal double ArrivedMonoSec;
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
        internal float TransitSec;
        internal int ClientSequence;
        internal float Speed;
        internal float Radius;
        internal bool Rejected;
    }

    internal struct RemoteHitEvent
    {
        internal byte AttackerSlot;
        internal string VictimId;
        internal int SeqId;
        internal int Damage;
        internal CombatHitKind Kind;
        internal int ShieldHp;
        internal uint ShieldRevision;
        internal Vector3 Position;
        internal bool AuthoritativeDetail;
    }

    [Serializable]
    internal sealed class DirectorJoinOffer
    {
        public string id;
        public string code;
        public int team = -1;
        public string requestId;
        public string token;
    }

    internal sealed class ArenaLanSync : IDisposable
    {
        internal const int ServerUdpPort = 47910;
        internal const int DiscoveryPort = 47911;
        internal const int DefaultHttpPort = 8765;
        internal const int ProtocolVersion = 3;
        internal const int CombatProtocolVersion = 4;
        private const int HandExtensionLength = 18;
        private const byte MsgPoseBatchV4 = 0x07;
        private const byte MsgFireReject = 0x08;

        internal const byte MsgPose = 0x01;
        internal const byte MsgFire = 0x02;
        internal const byte MsgHit = 0x03;
        internal const byte MsgPoseBatch = 0x04;
        internal const byte MsgPing = 0x05;
        internal const byte MsgPong = 0x06;
        private const byte MsgJoinRoom = 0x10;
        private const byte MsgLeaveRoom = 0x11;
        private const byte MsgSwitchTeam = 0x12;
        private const byte MsgListRooms = 0x13;
        internal const byte MsgClientAnnounce = 0x14;
        internal const byte MsgTracking = 0x15;
        private const byte MsgOverdrive = 0x16;
        internal const byte MsgCrewCall = 0x17;
        internal CrewCallDto CrewCall { get; private set; }
        internal float CrewCallUntil { get; private set; }
        private int crewLastSerial;
        private string crewRoom = "";
        internal bool HasCrewCall => CrewCall != null && Time.unscaledTime < CrewCallUntil && CurrentRoom != null
            && CrewCall.room == CurrentRoom.code && CurrentRoom.state == "PLAYING" && CrewCall.team == LocalTeam;
        internal enum CrewAction { Request, Respond, Waiting, Acknowledged }

        internal static CrewAction NextCrewAction(CrewCallDto call, string localId)
        {
            if (call == null) return CrewAction.Request;
            if (call.kind == "ack") return CrewAction.Acknowledged;
            return call.actor == localId ? CrewAction.Waiting : CrewAction.Respond;
        }

        internal CrewAction CurrentCrewAction => NextCrewAction(HasCrewCall ? CrewCall : null, LocalId);

        internal void SendCrewCall()
        {
            if (!InRoom || !HasRoomTraffic || CurrentRoom.state != "PLAYING") return;
            var action = CurrentCrewAction;
            if (action != CrewAction.Request && action != CrewAction.Respond) return;
            bool answer = action == CrewAction.Respond;
            string op = answer ? "ack" : "ask"; int id = answer ? CrewCall.reference : 0;
            SendJsonControl(MsgCrewCall, "{\"id\":\"" + EscapeJson(LocalId) + "\",\"kind\":\"" + op + "\",\"ref\":" + id + "}");
        }
        private void ReadCrewCall(string json, float now)
        {
            if (!InRoom || CurrentRoom.state != "PLAYING") return;
            CrewCallDto call;
            try { call = JsonUtility.FromJson<CrewCallDto>(json); }
            catch (ArgumentException) { return; }
            if (call == null || call.room != CurrentRoom.code || call.team != LocalTeam || call.reference <= 0 ||
                (call.kind != "ask" && call.kind != "ack")) return;
            if (crewRoom != call.room) { crewLastSerial = 0; crewRoom = call.room; }
            if (call.serial <= crewLastSerial) return;
            crewLastSerial = call.serial; CrewCall = call; CrewCallUntil = now + (call.kind == "ask" ? 3.8f : 2f);
        }
        private const byte MsgRoomState = 0x20;
        private const byte MsgRoomList = 0x21;
        private const byte MsgKicked = 0x22;
        internal const byte MsgDirectorJoin = 0x24;
        internal const byte MsgFpvCtrl = 0x23;

        private const string ServerBeaconPrefix = "PICO_SRV_HASH|";
        internal const int SeenKeyWindow = 512;
        private const float ServerSilenceTimeout = 5.5f;
        private const float InRoomSilenceRejoinSec = 6.5f;
        private const float HighRatePoseIntervalSec = 1f / 60f;
        private const float LobbyPoseIntervalSec = 0.10f;
        private const float PingIntervalInRoomSec = 0.50f;
        private const float PingIntervalIdleSec = 1.00f;
        private const double StaggeredFireRetrySec = 0.016;
        private const double FpvDemandExpirySec = 6.5;
        private const int UdpBufferBytes = 512 * 1024;
        private const int UdpDscpEfTos = 0xB8; // DSCP EF (46) -> WMM AC_VO low-latency queue

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatIntBits
        {
            [FieldOffset(0)] internal float FloatValue;
            [FieldOffset(0)] internal int IntValue;
        }

        private struct InboundBeacon
        {
            internal IPAddress Address;
            internal string Text;
            internal double MonoSec;
        }

        private struct InboundControl
        {
            internal byte Type;
            internal string Json;
            internal double MonoSec;
        }

        private struct InboundPose
        {
            internal byte Slot;
            internal string ClientId;
            internal int Seq;
            internal Vector3 HeadPos;
            internal Quaternion HeadRot;
            internal bool ShieldActive;
            internal Vector3 ShieldPos;
            internal Quaternion ShieldRot;
            internal int Petals;
            internal int Ko;
            internal CombatHandPose Hand;
            internal double ArrivedMonoSec;
        }

        private struct PendingRetryPacket
        {
            internal double DueMonoSec;
            internal byte[] Data;
            internal int Length;
        }

        private static readonly double InvStopwatchFreq = 1.0 / Stopwatch.Frequency;
        private static readonly long MonoOriginTicks = Stopwatch.GetTimestamp();

        private readonly byte[] wireSendBuffer = new byte[8192 + ArenaBuildHash.HeaderSize];
        private readonly UdpClient gameSocket;
        private readonly UdpClient discoverySocket;
        private readonly HttpClient httpClient;
        private readonly Thread gameRecvThread;
        private readonly Thread discRecvThread;
        private readonly string localId;
        private readonly string sessionKey = Guid.NewGuid().ToString("N");
        private readonly string directorJoinToken = Guid.NewGuid().ToString("N");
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
        private readonly List<PendingRetryPacket> delayedRetries = new List<PendingRetryPacket>(8);
        private readonly byte[] poseBuf = new byte[76 + HandExtensionLength];
        private readonly byte[] fireBuf = new byte[40];
        private readonly byte[] hitBuf = new byte[26];
        private readonly byte[] pingBuf = new byte[11];
        private readonly object httpFallbackLock = new object();

        // Lock-free cross-thread inbound queues (populated by high-priority background UDP threads)
        private readonly ConcurrentQueue<InboundBeacon> inboundBeacons = new ConcurrentQueue<InboundBeacon>();
        private readonly ConcurrentQueue<InboundControl> inboundControls = new ConcurrentQueue<InboundControl>();
        private readonly ConcurrentQueue<InboundPose> inboundPoses = new ConcurrentQueue<InboundPose>();
        private readonly ConcurrentQueue<RemoteFireEvent> inboundFires = new ConcurrentQueue<RemoteFireEvent>();
        private readonly ConcurrentQueue<RemoteHitEvent> inboundHits = new ConcurrentQueue<RemoteHitEvent>();

        private volatile IPEndPoint serverEndPoint;
        private volatile bool serverPinned;
        private volatile bool inRoomFlag;
        private volatile bool disposed;
        private int serverHttpPort = DefaultHttpPort;
        private float lastServerPacketTime = float.NegativeInfinity;
        private double lastServerPacketMonoSec = double.NegativeInfinity;
        private float lastBeaconTime = float.NegativeInfinity;
        private float nextPoseSendTime = float.NegativeInfinity;
        private float lastPingSentTime = float.NegativeInfinity;
        private float lastRoomStateTime = float.NegativeInfinity;
        private string lastRoomStateJson;
        private float lastTrackingSent = float.NegativeInfinity;
        private string lastTrackingJson;
        private float lastRoomListReqTime = float.NegativeInfinity;
        private float lastAnnounceSentTime = float.NegativeInfinity;
        private float lastHttpFallbackTime = float.NegativeInfinity;
        private readonly float startedAt;
        private int nextPoseSeq = 1;
        private int nextSeqId = 1;
        private uint nextPingSeq = 1;
        private bool roomStateDirty;
        private bool roomListDirty;
        private float lastRoomListTime = float.NegativeInfinity;
        internal bool HasRoomList { get; private set; }
        internal string PendingRoomCode => pendingRoomCode;
        internal bool JoiningRoom => !string.IsNullOrEmpty(pendingRoomCode);
        internal bool HasRoomOrPendingJoin => InRoom || JoiningRoom;
        private string incompatibleHash;
        private string displayedIncompatibleHash;
        private float incompatibleSeenAt;
        internal string VersionNotice { get; private set; } = "";
        private string pendingRoomCode;
        private int pendingTeam = -1;
        private bool pendingJoinManual;
        private string pendingDirectorJoinId;
        private float pendingJoinDeadline;
        private DirectorJoinOffer directorJoinOffer;
        private string kickedRoomCode;
        private string lastJoinedRoomCode;
        private int lastJoinedTeam = -1;
        private float lastJoinAttemptTime = float.NegativeInfinity;
        private volatile bool httpFallbackInFlight;
        private ServerInfoDto pendingFallbackInfo;
        private string pendingFallbackHost;

        // RTT / Clock Sync / On-Demand FPV state (updated immediately on background recv thread)
        private readonly object telemetryLock = new object();
        private float smoothedRttMs;
        private float minRttMs = float.PositiveInfinity;
        private float jitterMs;
        private double serverClockOffsetMs;
        private bool hasClockSync;
        private volatile int fpvDemandLevel;
        private volatile int fpvTargetFps;
        private double fpvDemandUpdatedMonoSec = double.NegativeInfinity;

        internal readonly Dictionary<string, RemotePoseState> RemotePoses = new Dictionary<string, RemotePoseState>();
        internal readonly List<RoomSummaryDto> DiscoveredRooms = new List<RoomSummaryDto>();

        // Kept for backward compatibility with ArenaPractice.HadoJuice.cs
        internal RemotePoseState RemotePose;
        private RoomStateDto currentRoom;
        internal RoomStateDto CurrentRoom
        {
            get => currentRoom;
            set
            {
                currentRoom = value;
                inRoomFlag = value != null && !string.IsNullOrEmpty(value.code);
            }
        }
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
        internal string RoomError { get; private set; } = "";
        internal bool HasRoomTraffic => InRoom && Time.unscaledTime - lastRoomStateTime <= 3.0f;
        internal bool InRoom => currentRoom != null && !string.IsNullOrEmpty(currentRoom.code);
        internal bool IsConnected => serverEndPoint != null &&
            (Time.unscaledTime - lastServerPacketTime <= ServerSilenceTimeout || Time.unscaledTime - lastBeaconTime <= ServerSilenceTimeout);
        internal string RemoteLabel => serverEndPoint != null
            ? (InRoom ? $"ROOM #{currentRoom.code}" : serverEndPoint.Address.ToString())
            : "SEARCHING SERVER...";

        internal float RttMs
        {
            get { lock (telemetryLock) return smoothedRttMs; }
        }

        internal float JitterMs
        {
            get { lock (telemetryLock) return jitterMs; }
        }

        internal float OneWayLatencySec
        {
            get
            {
                float rtt;
                lock (telemetryLock) rtt = smoothedRttMs;
                return Mathf.Clamp(rtt * 0.0005f, 0f, 0.12f);
            }
        }

        internal int FpvDemandLevel => fpvDemandLevel;
        internal int FpvTargetFps => fpvTargetFps;

        internal static double GetMonoSec() => (Stopwatch.GetTimestamp() - MonoOriginTicks) * InvStopwatchFreq;
        internal static uint GetMonoMs() => (uint)((long)(GetMonoSec() * 1000.0) & 0xFFFFFFFFL);

        internal ArenaLanSync(string device, string playerName = null, string explicitServerIp = null,
            int explicitServerPort = ServerUdpPort, int explicitHttpPort = DefaultHttpPort)
        {
            PicoAndroidWifiLock.EnsureNetDefaults();
            localDevice = string.IsNullOrEmpty(device) ? "PICO" : device;
            localId = Guid.NewGuid().ToString("N").Substring(0, 8);
            EncodeFixedId(localId, localIdBytes, 0);
            localName = string.IsNullOrEmpty(playerName) ? $"{localDevice}-{localId.Substring(0, 4).ToUpperInvariant()}" : playerName;
            if (explicitHttpPort > 0)
                serverHttpPort = explicitHttpPort;
            startedAt = Time.unscaledTime;
            if (ArenaBuildHash.Header != null)
                Buffer.BlockCopy(ArenaBuildHash.Header, 0, wireSendBuffer, 0, ArenaBuildHash.HeaderSize);

            gameSocket = BindEphemeralUdp();
            discoverySocket = BindBroadcastListener(DiscoveryPort);
            httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(1200) };

            if (!string.IsNullOrEmpty(explicitServerIp))
                SetServer(explicitServerIp, explicitServerPort, pin: true);

            if (gameSocket != null)
            {
                gameRecvThread = new Thread(GameReceiveLoop)
                {
                    Name = "PicoArena-UDP-Recv",
                    IsBackground = true,
                    Priority = System.Threading.ThreadPriority.AboveNormal
                };
                gameRecvThread.Start();
            }

            if (discoverySocket != null)
            {
                discRecvThread = new Thread(DiscoveryReceiveLoop)
                {
                    Name = "PicoArena-UDP-Disc",
                    IsBackground = true
                };
                discRecvThread.Start();
            }

            Debug.Log($"[PicoArena V3] Client started id={localId} name={localName} device={localDevice} buildHash={ArenaBuildHash.Value} disc={(discoverySocket != null ? "ok" : "fallback")}");
        }

        internal void SetServer(string ipText, int udpPort = ServerUdpPort, bool pin = true)
        {
            if (string.IsNullOrEmpty(ipText))
                return;
            if (IPAddress.TryParse(ipText.Trim(), out IPAddress ip))
            {
                int targetPort = udpPort > 0 ? udpPort : ServerUdpPort;
                IPEndPoint cur = serverEndPoint;
                bool changed = cur == null || !cur.Address.Equals(ip) || cur.Port != targetPort;
                serverEndPoint = new IPEndPoint(ip, targetPort);
                serverPinned = pin;
                if (changed)
                {
                    lastServerPacketTime = float.NegativeInfinity;
                    lastServerPacketMonoSec = double.NegativeInfinity;
                    lastBeaconTime = float.NegativeInfinity;
                    lastAnnounceSentTime = float.NegativeInfinity;
                    lastPingSentTime = float.NegativeInfinity;
                    InvalidateRoomList();
                    incompatibleHash = null;
                    ResetTelemetry();
                }
                Debug.Log($"[PicoArena V3] Server endpoint set: {serverEndPoint} (pinned={serverPinned})");
                RequestRoomList();
                SendPingNow();
            }
        }

        internal void SetHttpPort(int httpPort)
        {
            if (httpPort > 0)
                serverHttpPort = httpPort;
        }

        private void ResetTelemetry()
        {
            lock (telemetryLock)
            {
                smoothedRttMs = 0f;
                minRttMs = float.PositiveInfinity;
                jitterMs = 0f;
                serverClockOffsetMs = 0.0;
                hasClockSync = false;
            }
            fpvDemandLevel = 0;
            fpvTargetFps = 0;
            fpvDemandUpdatedMonoSec = double.NegativeInfinity;
        }

        /// <summary>
        /// Phase 1 (Start of Update, BEFORE input & simulation): drain background UDP packets,
        /// beacons, room state updates, and maintain room connection health.
        /// </summary>
        internal void PollInbound(float now)
        {
            if (disposed)
                return;

            double monoNow = GetMonoSec();
            ApplyPendingHttpFallback(now);
            DrainDiscoveryQueue(now);
            DrainGameQueues(now, monoNow);
            UpdateVersionNotice(now);
            if (HasRoomList && now - lastRoomListTime > ServerSilenceTimeout)
                InvalidateRoomList();
            MaybeStartHttpDiscoveryFallback(now);

            // Auto-expire FPV demand if server stops refreshing it (e.g., server restarted or network lost)
            double fpvTs = Volatile.Read(ref fpvDemandUpdatedMonoSec);
            if (fpvDemandLevel > 0 && (monoNow - fpvTs) > FpvDemandExpirySec)
            {
                fpvDemandLevel = 0;
                fpvTargetFps = 0;
            }

            // Detect silent eviction / Wi-Fi drop while InRoom so we auto-rejoin cleanly
            if (InRoom && serverEndPoint != null && !float.IsInfinity(lastServerPacketTime) &&
                now - lastServerPacketTime > InRoomSilenceRejoinSec)
            {
                Debug.LogWarning($"[PicoArena V3] Room #{currentRoom.code} silent for >{InRoomSilenceRejoinSec}s, queueing auto-rejoin.");
                string code = !string.IsNullOrEmpty(lastJoinedRoomCode) ? lastJoinedRoomCode : currentRoom.code;
                int team = lastJoinedTeam >= 0 ? lastJoinedTeam : LocalTeam;
                CurrentRoom = null;
                LocalSlot = 255;
                RemotePoses.Clear();
                lastTrackingJson = null;
                lastTrackingSent = float.NegativeInfinity;
                lastRoomStateTime = float.NegativeInfinity;
                lastRoomStateJson = null;
                roomStateDirty = true;
                if (!string.IsNullOrEmpty(code))
                {
                    pendingRoomCode = code;
                    pendingTeam = team;
                    pendingJoinManual = false;
                    lastJoinAttemptTime = float.NegativeInfinity;
                }
            }

            // Probe rejoin if room state traffic stalled transiently while still marked InRoom
            if (InRoom && serverEndPoint != null && !float.IsInfinity(lastRoomStateTime) &&
                now - lastRoomStateTime > 3.0f && now - lastJoinAttemptTime >= 0.75f)
            {
                lastJoinAttemptTime = now;
                SendJoinPacket(currentRoom.code, lastJoinedTeam >= 0 ? lastJoinedTeam : LocalTeam, manual: false);
            }

            // Bound an explicit join, but keep retrying an interrupted match until
            // the player leaves or the server replies.
            if (JoiningRoom && pendingJoinManual && now >= pendingJoinDeadline)
            {
                string message = pendingDirectorJoinId != null ? "代入房请求已超时" : "加入超时，请检查连接后重试";
                LeaveRoom();
                RoomError = message;
            }

            // Retry pending room join until acknowledged
            if (!string.IsNullOrEmpty(pendingRoomCode) && serverEndPoint != null)
            {
                if (InRoom && currentRoom.code == pendingRoomCode)
                {
                    pendingRoomCode = null;
                    pendingDirectorJoinId = null;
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
        }

        /// <summary>
        /// Phase 2 (End of Update, AFTER reading local controller/desktop input): flush staggered retries,
        /// RTT pings, and fresh-input compact binary POSE using an alias-free accumulator.
        /// </summary>
        internal void PollOutbound(float now, bool sendPose, bool highRatePose, Vector3 headPos, Quaternion headRot,
            bool shieldActive, Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore,
            CombatHandPose hand = default)
        {
            if (disposed || serverEndPoint == null)
                return;

            double monoNow = GetMonoSec();
            FlushDelayedRetries(monoNow);

            float pingInterval = InRoom ? PingIntervalInRoomSec : PingIntervalIdleSec;
            if (now - lastPingSentTime >= pingInterval)
            {
                lastPingSentTime = now;
                SendPingNow();
            }

            if (sendPose && InRoom)
            {
                float poseInterval = highRatePose ? HighRatePoseIntervalSec : LobbyPoseIntervalSec;
                if (float.IsInfinity(nextPoseSendTime) || now >= nextPoseSendTime)
                {
                    if (float.IsInfinity(nextPoseSendTime) || now - nextPoseSendTime > poseInterval * 2.5f)
                        nextPoseSendTime = now + poseInterval;
                    else
                        nextPoseSendTime += poseInterval;

                    SendCombatPose(headPos, headRot, shieldActive, shieldPos, shieldRot, petalsLeft, koScore, hand);
                }
            }
            else
            {
                nextPoseSendTime = float.NegativeInfinity;
            }
        }

        /// <summary>Backward-compatible combined Poll entry point.</summary>
        internal void Poll(float now, bool sendPose, Vector3 headPos, Quaternion headRot,
            bool shieldActive, Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore)
        {
            PollInbound(now);
            PollOutbound(now, sendPose, highRatePose: true, headPos, headRot, shieldActive, shieldPos, shieldRot, petalsLeft, koScore);
        }

        internal bool CanAcceptDirectorJoin => !InRoom && string.IsNullOrEmpty(pendingRoomCode) && serverEndPoint != null;

        internal DirectorJoinOffer ConsumeDirectorJoin()
        {
            DirectorJoinOffer offer = directorJoinOffer;
            directorJoinOffer = null;
            return offer;
        }

        internal void PollAnnounce(float now, string appState, string mode, string role,
            int petals, int maxPetals, int shieldHp, int maxShieldHp, bool anchorLocated, float fps, bool directorJoinReady = false)
        {
            if (disposed || now - lastAnnounceSentTime < 1.0f)
                return;
            lastAnnounceSentTime = now;
            SendClientAnnounce(appState, mode, role, petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps, directorJoinReady);
        }

        internal void NotifyApplicationResumed()
        {
            float now = Time.unscaledTime;
            lastAnnounceSentTime = float.NegativeInfinity;
            lastTrackingJson = null;
            lastPingSentTime = float.NegativeInfinity;
            string roomToRejoin = InRoom ? currentRoom.code : lastJoinedRoomCode;
            if (!string.IsNullOrEmpty(roomToRejoin) && serverEndPoint != null)
            {
                // Debounce duplicate resume/focus events so PICO doesn't fire 2-3 back-to-back JOINs
                bool recentlyJoined = !float.IsInfinity(lastJoinAttemptTime) && (now - lastJoinAttemptTime) < 0.75f;
                bool freshTraffic = InRoom && !float.IsInfinity(lastRoomStateTime) && (now - lastRoomStateTime) < 1.5f;
                if (!recentlyJoined && !freshTraffic)
                {
                    int team = InRoom ? LocalTeam : lastJoinedTeam;
                    lastJoinAttemptTime = now;
                    SendJoinPacket(roomToRejoin, team, manual: false);
                }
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
            return BuildClientAnnounceJson(id, name, device, roomCode, appState, mode, role,
                petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps, ProtocolVersion, -1f, 0, 0, 0, 0);
        }

        internal static string BuildClientAnnounceJson(string id, string name, string device, string roomCode,
            string appState, string mode, string role, int petals, int maxPetals, int shieldHp, int maxShieldHp,
            bool anchorLocated, float fps, int protoVersion, float rttMs)
        {
            return BuildClientAnnounceJson(id, name, device, roomCode, appState, mode, role,
                petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps, protoVersion, rttMs, 0, 0, 0, 0);
        }

        internal static string BuildClientAnnounceJson(string id, string name, string device, string roomCode,
            string appState, string mode, string role, int petals, int maxPetals, int shieldHp, int maxShieldHp,
            bool anchorLocated, float fps, int protoVersion, float rttMs,
            int wifiFreqMhz, int wifiRssi, int wifiLinkMbps, int wifiStd)
        {
            string code = roomCode ?? "";
            string safeState = string.IsNullOrEmpty(appState) ? "Title" : appState;
            string safeMode = string.IsNullOrEmpty(mode) ? "Offline" : mode;
            string safeRole = string.IsNullOrEmpty(role) ? "player" : role;
            string fpsText = (float.IsNaN(fps) || float.IsInfinity(fps) ? 0f : Mathf.Clamp(fps, 0f, 999f))
                .ToString("0.0", CultureInfo.InvariantCulture);
            string rttPart = rttMs >= 0f && !float.IsNaN(rttMs) && !float.IsInfinity(rttMs)
                ? $",\"rttMs\":{Mathf.Clamp(rttMs, 0f, 5000f).ToString("0.0", CultureInfo.InvariantCulture)}"
                : "";
            string wifiPart = wifiFreqMhz > 0
                ? $",\"wifiFreqMhz\":{wifiFreqMhz},\"wifiRssi\":{wifiRssi},\"wifiLinkMbps\":{wifiLinkMbps},\"wifiStd\":{wifiStd}"
                : "";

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
                $"\"role\":\"{EscapeJson(safeRole)}\"," +
                $"\"proto\":{protoVersion}{rttPart}{wifiPart}}}";
        }

        internal void SendClientAnnounce(string appState, string mode, string role,
            int petals, int maxPetals, int shieldHp, int maxShieldHp, bool anchorLocated, float fps, bool directorJoinReady = false)
        {
            string code = InRoom ? currentRoom.code : "";
            float rtt = RttMs;
            WifiTelemetrySnapshot wifi = PicoAndroidWifiLock.GetWifiTelemetry(Time.unscaledTime);
            string json = BuildClientAnnounceJson(localId, localName, localDevice, code,
                appState, mode, role, petals, maxPetals, shieldHp, maxShieldHp, anchorLocated, fps,
                ProtocolVersion, rtt > 0f ? rtt : -1f,
                wifi.FreqMhz, wifi.RssiDbm, wifi.LinkMbps, wifi.WifiStandard);
            // Only advertise a token on the already-discovered server's unicast path.
            if (serverEndPoint != null && role == "player")
                json = json.Substring(0, json.Length - 1) +
                    $",\"directorJoinToken\":\"{directorJoinToken}\",\"directorJoinReady\":{(directorJoinReady ? "true" : "false")}}}";

            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] packet = new byte[payload.Length + 1];
            packet[0] = MsgClientAnnounce;
            Buffer.BlockCopy(payload, 0, packet, 1, payload.Length);

            SendRaw(packet, packet.Length, serverEndPoint ?? new IPEndPoint(IPAddress.Broadcast, ServerUdpPort));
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
                var info = JsonUtility.FromJson<ServerInfoDto>(json);
                return info;
            }
            catch
            {
                return null;
            }
        }

        internal void ClearRoomError() => RoomError = "";

        internal static string BuildTrackingJson(string id, bool located, string anchorId, bool publish,
            Vector2 courtSize = default, uint offsetRevision = 0, string courtSampleId = null, bool? headsetWorn = null,
            Vector2 replaceCourt = default, int boxRev = 0)
        {
            return
                $"{{\"id\":\"{EscapeJson(id)}\"," +
                $"\"located\":{(located ? "true" : "false")}," +
                $"\"anchorId\":\"{EscapeJson(anchorId ?? "")}\"," +
                $"\"publish\":{(publish ? "true" : "false")}" +
                (courtSize.x > 0f ? FormattableString.Invariant($",\"courtWidth\":{courtSize.x:F3},\"courtLength\":{courtSize.y:F3},\"offsetRevision\":{offsetRevision}") : "") +
                (boxRev>0 ? $",\"boxRev\":{boxRev}" : "") +
                (located && replaceCourt.x > 0f ? FormattableString.Invariant($",\"replaceCourt\":[{replaceCourt.x:F3},{replaceCourt.y:F3}]") : "") +
                (courtSampleId != null ? $",\"courtSampleId\":\"{EscapeJson(courtSampleId)}\"" : "") +
                (headsetWorn.HasValue ? $",\"headsetWorn\":{(headsetWorn.Value ? "true" : "false")}" : "") + "}";
        }

        internal void SendTracking(float now, bool located, string anchorId, bool publish,
            Vector2 courtSize = default, uint offsetRevision = 0, string courtSampleId = null, bool? headsetWorn = null,
            Vector2 replaceCourt = default, int boxRev = 0)
        {
            if (disposed || !InRoom || serverEndPoint == null)
                return;
            string json = BuildTrackingJson(localId, located, anchorId, publish, courtSize, offsetRevision, courtSampleId, headsetWorn, replaceCourt, boxRev);
            if (json != lastTrackingJson || now - lastTrackingSent >= 0.8f)
            {
                lastTrackingSent = now;
                lastTrackingJson = json;
                SendJsonControl(MsgTracking, json);
            }
        }

        internal void RequestRoomList()
        {
            if (serverEndPoint == null)
                return;
            SendJsonControl(MsgListRooms, $"{{\"id\":\"{EscapeJson(localId)}\"}}");
        }

        internal void JoinRoom(string code, int team = -1, string directorJoinId = null)
        {
            if (string.IsNullOrEmpty(code))
                return;
            if (ArenaBuildHash.Header == null)
            {
                RoomError = "此安装包缺少联机版本哈希，请安装同版本客户端";
                roomStateDirty = true;
                return;
            }
            RoomError = "";
            pendingRoomCode = code.Trim();
            roomListDirty = true;
            pendingDirectorJoinId = directorJoinId;
            pendingJoinDeadline = Time.unscaledTime + 13f;
            pendingTeam = team;
            pendingJoinManual = true;
            kickedRoomCode = null;
            lastJoinedRoomCode = pendingRoomCode;
            lastJoinedTeam = team;
            lastJoinAttemptTime = float.NegativeInfinity;
            lastTrackingJson = null;
            lastTrackingSent = float.NegativeInfinity;
            lastRoomStateTime = float.NegativeInfinity;
            lastRoomStateJson = null;
            nextPoseSendTime = float.NegativeInfinity;
            RemotePoses.Clear();
            delayedRetries.Clear();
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
            CrewCall = null; crewRoom = ""; crewLastSerial = 0;
            RoomError = "";
            pendingRoomCode = null;
            pendingDirectorJoinId = null;
            pendingTeam = -1;
            pendingJoinManual = false;
            kickedRoomCode = null;
            lastJoinedRoomCode = null;
            lastJoinedTeam = -1;
            lastTrackingJson = null;
            lastTrackingSent = float.NegativeInfinity;
            lastRoomStateTime = float.NegativeInfinity;
            lastRoomStateJson = null;
            nextPoseSendTime = float.NegativeInfinity;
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
            RemotePose = default;
            fireQueue.Clear();
            hitQueue.Clear();
            delayedRetries.Clear();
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

        internal static int PackPingPacket(byte[] dst, uint clientMs, uint seq, ushort rttMs)
        {
            int o = 0;
            dst[o++] = MsgPing;
            PutUInt(dst, ref o, clientMs);
            PutUInt(dst, ref o, seq);
            dst[o++] = (byte)rttMs;
            dst[o++] = (byte)(rttMs >> 8);
            return o;
        }

        internal void RequestOverdrive()
        {
            if (InRoom)
                SendJsonControl(MsgOverdrive, $"{{\"id\":\"{EscapeJson(localId)}\"}}");
        }

        internal int SendFire(Vector3 origin, Vector3 direction, bool charged)
        {
            if (serverEndPoint == null || !InRoom)
                return -1;
            int sequence = nextSeqId++;
            int len = PackFirePacket(fireBuf, LocalSlot, localIdBytes, sequence, origin, direction, charged, LocalTeam);
            SendRaw(fireBuf, len);

            // Schedule a 16ms staggered redundant copy instead of microsecond back-to-back burst
            var copy = new byte[len];
            Buffer.BlockCopy(fireBuf, 0, copy, 0, len);
            delayedRetries.Add(new PendingRetryPacket
            {
                DueMonoSec = GetMonoSec() + StaggeredFireRetrySec,
                Data = copy,
                Length = len
            });
            if (delayedRetries.Count > 16)
                delayedRetries.RemoveAt(0);
            return sequence;
        }

        internal void SendHit(string victimId, int damage, int attackerSlot = -1)
        {
            if (serverEndPoint == null || !InRoom || string.IsNullOrEmpty(victimId))
                return;
            byte slot = attackerSlot >= 0 ? (byte)attackerSlot : LocalSlot;
            int len = PackHitPacket(hitBuf, slot, victimId, nextSeqId++, damage, localIdBytes);
            SendRaw(hitBuf, len);
        }

        internal static string BuildJoinJson(string id, string name, string device, string code,
            string sessionKey, int team = -1, bool manual = false, string directorJoinId = null, int protocolVersion = ProtocolVersion)
        {
            string sessionPart = !string.IsNullOrEmpty(sessionKey)
                ? $",\"sessionKey\":\"{EscapeJson(sessionKey)}\""
                : "";
            string teamPart = (team == 0 || team == 1) ? $",\"team\":{team}" : "";
            string manualPart = manual ? ",\"manual\":true" : "";
            string directorPart = directorJoinId == null ? "" : $",\"directorJoinId\":\"{EscapeJson(directorJoinId)}\"";
            string alignmentPart = device == "PICO" ? ",\"requiresArenaAlignment\":true" : "";
            return
                $"{{\"id\":\"{EscapeJson(id)}\"," +
                $"\"name\":\"{EscapeJson(name)}\"," +
                $"\"device\":\"{EscapeJson(device)}\"," +
                $"\"code\":\"{EscapeJson(code)}\"," +
                $"\"proto\":{protocolVersion}" +
                $"{sessionPart}{teamPart}{manualPart}{directorPart}{alignmentPart}}}";
        }

        private void SendJoinPacket(string code, int team, bool manual = false)
        {
            string directorJoinId = pendingRoomCode == code ? pendingDirectorJoinId : null;
            string json = BuildJoinJson(localId, localName, localDevice, code, sessionKey, team, manual, directorJoinId, CombatProtocolVersion);
            SendJsonControl(MsgJoinRoom, json);
        }

        private void SendPingNow()
        {
            if (serverEndPoint == null || disposed)
                return;
            ushort rttClamped = (ushort)Mathf.Clamp(Mathf.RoundToInt(RttMs), 0, 5000);
            int len = PackPingPacket(pingBuf, GetMonoMs(), nextPingSeq++, rttClamped);
            SendRaw(pingBuf, len);
        }

        private void FlushDelayedRetries(double monoNow)
        {
            for (int i = delayedRetries.Count - 1; i >= 0; i--)
            {
                if (monoNow >= delayedRetries[i].DueMonoSec)
                {
                    PendingRetryPacket p = delayedRetries[i];
                    delayedRetries.RemoveAt(i);
                    SendRaw(p.Data, p.Length);
                }
            }
        }

        internal void SendCombatPose(Vector3 headPos, Quaternion headRot, bool shieldActive,
            Vector3 shieldPos, Quaternion shieldRot, int petalsLeft, int koScore, CombatHandPose hand)
        {
            if (!InRoom)
                return;
            int len = PackPosePacket(poseBuf, LocalSlot, localIdBytes, nextPoseSeq++, headPos, headRot,
                shieldActive, shieldPos, shieldRot, petalsLeft, koScore);
            len = PackHandExtension(poseBuf, len, hand);
            SendRaw(poseBuf, len);
        }

        internal static int PackHandExtension(byte[] data, int offset, CombatHandPose hand)
        {
            PutShort(data, ref offset, Quantize(hand.Position.x, 100f, 32767));
            PutShort(data, ref offset, Quantize(hand.Position.y, 100f, 32767));
            PutShort(data, ref offset, Quantize(hand.Position.z, 100f, 32767));
            Quaternion rotation = hand.Tracked ? hand.Rotation : Quaternion.identity;
            PutShort(data, ref offset, Quantize(rotation.x, 32767f, 32767));
            PutShort(data, ref offset, Quantize(rotation.y, 32767f, 32767));
            PutShort(data, ref offset, Quantize(rotation.z, 32767f, 32767));
            PutShort(data, ref offset, Quantize(rotation.w, 32767f, 32767));
            data[offset++] = hand.Charge;
            data[offset++] = hand.FirePulse;
            data[offset++] = hand.Build;
            data[offset++] = (byte)((hand.Tracked ? 1 : 0) | (hand.ShieldRequested ? 2 : 0));
            return offset;
        }

        private static short Quantize(float value, float scale, int limit) =>
            (short)Mathf.RoundToInt(Mathf.Clamp(value * scale, -limit, limit));

        private static void PutShort(byte[] data, ref int offset, short value)
        {
            data[offset++] = (byte)value;
            data[offset++] = (byte)(value >> 8);
        }

        private static short GetShort(byte[] data, ref int offset)
        {
            int low = data[offset++];
            return unchecked((short)(low | (data[offset++] << 8)));
        }

        internal static CombatHandPose ReadHandExtension(byte[] data, ref int offset)
        {
            var pose = new CombatHandPose
            {
                Position = new Vector3(GetShort(data, ref offset), GetShort(data, ref offset), GetShort(data, ref offset)) * 0.01f,
                Rotation = new Quaternion(GetShort(data, ref offset) / 32767f, GetShort(data, ref offset) / 32767f,
                    GetShort(data, ref offset) / 32767f, GetShort(data, ref offset) / 32767f).normalized,
                Charge = data[offset++],
                FirePulse = data[offset++],
                Build = data[offset++]
            };
            byte flags = data[offset++];
            pose.Tracked = (flags & 1) != 0;
            pose.ShieldRequested = (flags & 2) != 0;
            return pose;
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

        private void SendRaw(byte[] data, int len, IPEndPoint target = null)
        {
            IPEndPoint ep = target ?? serverEndPoint;
            if (ep == null || gameSocket == null || disposed || ArenaBuildHash.Header == null)
                return;
            try
            {
                Buffer.BlockCopy(data, 0, wireSendBuffer, ArenaBuildHash.HeaderSize, len);
                gameSocket.Client.SendTo(wireSendBuffer, 0, len + ArenaBuildHash.HeaderSize, SocketFlags.None, ep);
            }
            catch
            {
            }
        }

        // ---- Background High-Priority UDP Receive Loops (Zero Unity API calls) ----

        private void DiscoveryReceiveLoop()
        {
            byte[] buf = new byte[4096];
            EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
            Socket sock = discoverySocket.Client;

            while (!disposed)
            {
                int n;
                try
                {
                    n = sock.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEp);
                }
                catch (SocketException se)
                {
                    if (disposed)
                        break;
                    if (se.SocketErrorCode == SocketError.Interrupted ||
                        se.SocketErrorCode == SocketError.ConnectionReset ||
                        se.SocketErrorCode == SocketError.TimedOut)
                        continue;
                    if (se.SocketErrorCode == SocketError.OperationAborted ||
                        se.SocketErrorCode == SocketError.NotSocket)
                        break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (disposed)
                        break;
                    continue;
                }

                if (n <= 0 || !(remoteEp is IPEndPoint ipEp))
                    continue;

                try
                {
                    string text = Encoding.UTF8.GetString(buf, 0, n);
                    if (text.StartsWith(ServerBeaconPrefix, StringComparison.Ordinal))
                    {
                        inboundBeacons.Enqueue(new InboundBeacon
                        {
                            Address = ipEp.Address,
                            Text = text,
                            MonoSec = GetMonoSec()
                        });
                    }
                }
                catch
                {
                }
            }
        }

        private void GameReceiveLoop()
        {
            byte[] buf = new byte[8192 + ArenaBuildHash.HeaderSize];
            EndPoint remoteEp = new IPEndPoint(IPAddress.Any, 0);
            Socket sock = gameSocket.Client;
            var idCache = new Dictionary<ulong, string>(32);

            while (!disposed)
            {
                int n;
                try
                {
                    n = sock.ReceiveFrom(buf, 0, buf.Length, SocketFlags.None, ref remoteEp);
                }
                catch (SocketException se)
                {
                    if (disposed)
                        break;
                    if (se.SocketErrorCode == SocketError.Interrupted ||
                        se.SocketErrorCode == SocketError.ConnectionReset ||
                        se.SocketErrorCode == SocketError.TimedOut)
                        continue;
                    if (se.SocketErrorCode == SocketError.OperationAborted ||
                        se.SocketErrorCode == SocketError.NotSocket)
                        break;
                    continue;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch
                {
                    if (disposed)
                        break;
                    continue;
                }

                n = ArenaBuildHash.Unwrap(buf, n);
                if (n < 1 || !(remoteEp is IPEndPoint ipEp))
                    continue;

                IPEndPoint curSrv = serverEndPoint;
                if (curSrv == null && (buf[0] == MsgDirectorJoin || buf[0] == MsgCrewCall))
                    continue;
                if (curSrv == null && !serverPinned)
                {
                    curSrv = new IPEndPoint(ipEp.Address, ipEp.Port);
                    serverEndPoint = curSrv;
                }
                if (curSrv != null && (!ipEp.Address.Equals(curSrv.Address) || ipEp.Port != curSrv.Port))
                    continue;

                double monoNow = GetMonoSec();
                Volatile.Write(ref lastServerPacketMonoSec, monoNow);

                try
                {
                    byte type = buf[0];
                    if (type == MsgPong && n >= 15)
                    {
                        HandlePongBackground(buf, monoNow);
                    }
                    else if (type == MsgFpvCtrl && n >= 3)
                    {
                        fpvDemandLevel = buf[1];
                        fpvTargetFps = buf[2];
                        Volatile.Write(ref fpvDemandUpdatedMonoSec, monoNow);
                    }
                    else if ((type == MsgRoomState || type == MsgDirectorJoin || (type == MsgCrewCall && n < 384)) && n > 1)
                    {
                        inboundControls.Enqueue(new InboundControl
                        {
                            Type = type,
                            Json = Encoding.UTF8.GetString(buf, 1, n - 1),
                            MonoSec = monoNow
                        });
                    }
                    else if (type == MsgRoomList && n > 1)
                    {
                        inboundControls.Enqueue(new InboundControl
                        {
                            Type = MsgRoomList,
                            Json = Encoding.UTF8.GetString(buf, 1, n - 1),
                            MonoSec = monoNow
                        });
                    }
                    else if (type == MsgKicked)
                    {
                        inboundControls.Enqueue(new InboundControl
                        {
                            Type = MsgKicked,
                            Json = n > 1 ? Encoding.UTF8.GetString(buf, 1, n - 1) : "",
                            MonoSec = monoNow
                        });
                    }
                    else if (!inRoomFlag)
                    {
                        continue;
                    }
                    else if ((type == MsgPoseBatch || type == MsgPoseBatchV4) && n >= 6)
                    {
                        int o = 1;
                        uint _serverMs = GetUInt(buf, ref o);
                        int count = buf[o++];
                        bool extended = type == MsgPoseBatchV4;
                        int size = 75 + (extended ? HandExtensionLength : 0);
                        for (int i = 0; i < count && o + size <= n; i++)
                            ParsePoseEntry(buf, ref o, monoNow, idCache, extended);
                    }
                    else if (type == MsgPose && n >= 76)
                    {
                        int o = 1;
                        ParsePoseEntry(buf, ref o, monoNow, idCache);
                    }
                    else if (type == MsgFire && n >= 40)
                    {
                        ParseFireBackground(buf, n, monoNow, idCache);
                    }
                    else if (type == MsgHit && n >= 18)
                    {
                        ParseHitBackground(buf, n, idCache);
                    }
                    else if (type == MsgFireReject && n >= 5)
                    {
                        int o = 1;
                        inboundFires.Enqueue(new RemoteFireEvent
                        {
                            ClientId = localId, ClientSequence = GetInt(buf, ref o), Rejected = true
                        });
                    }
                }
                catch
                {
                }
            }
        }

        private void HandlePongBackground(byte[] buf, double monoNow)
        {
            int o = 1;
            uint echoedClientMs = GetUInt(buf, ref o);
            uint _seq = GetUInt(buf, ref o);
            uint serverMs = GetUInt(buf, ref o);
            byte demand = buf[o++];
            byte tfps = buf[o++];

            fpvDemandLevel = demand;
            fpvTargetFps = tfps;
            Volatile.Write(ref fpvDemandUpdatedMonoSec, monoNow);

            uint nowMs = (uint)((long)(monoNow * 1000.0) & 0xFFFFFFFFL);
            uint diff = unchecked(nowMs - echoedClientMs);
            if (diff > 5000U)
                return;

            float sampleRtt = diff;
            double sampleOffset = serverMs - (nowMs - sampleRtt * 0.5);

            lock (telemetryLock)
            {
                if (!hasClockSync)
                {
                    smoothedRttMs = sampleRtt;
                    minRttMs = sampleRtt;
                    jitterMs = 0f;
                    serverClockOffsetMs = sampleOffset;
                    hasClockSync = true;
                }
                else
                {
                    float delta = Math.Abs(sampleRtt - smoothedRttMs);
                    jitterMs = jitterMs * 0.85f + delta * 0.15f;
                    smoothedRttMs = smoothedRttMs * 0.75f + sampleRtt * 0.25f;
                    if (sampleRtt < minRttMs)
                        minRttMs = sampleRtt;
                    else
                        minRttMs = minRttMs * 0.99f + sampleRtt * 0.01f;

                    // Prefer low-RTT samples for clock offset convergence (Cristian's algorithm)
                    double offsetAlpha = sampleRtt <= minRttMs + 8f ? 0.30 : 0.08;
                    serverClockOffsetMs += (sampleOffset - serverClockOffsetMs) * offsetAlpha;
                }
            }
        }

        private void ParsePoseEntry(byte[] data, ref int o, double monoNow, Dictionary<ulong, string> idCache, bool extended = false)
        {
            byte slot = data[o++];
            string cid = DecodeFixedIdCached(data, o, idCache);
            o += 8;
            int seq = GetInt(data, ref o);
            Vector3 headPos = GetVec3(data, ref o);
            Quaternion headRot = GetQuat(data, ref o);
            bool shieldOn = data[o++] != 0;
            Vector3 shieldPos = GetVec3(data, ref o);
            Quaternion shieldRot = GetQuat(data, ref o);
            int petals = data[o++];
            int ko = GetInt(data, ref o);
            CombatHandPose hand = extended ? ReadHandExtension(data, ref o) : default;

            if (string.IsNullOrEmpty(cid) || cid == localId)
                return;

            inboundPoses.Enqueue(new InboundPose
            {
                Slot = slot,
                ClientId = cid,
                Seq = seq,
                HeadPos = headPos,
                HeadRot = headRot,
                ShieldActive = shieldOn,
                ShieldPos = shieldPos,
                ShieldRot = shieldRot,
                Petals = petals,
                Ko = ko,
                Hand = hand,
                ArrivedMonoSec = monoNow
            });
        }

        private void ParseFireBackground(byte[] data, int n, double monoNow, Dictionary<ulong, string> idCache)
        {
            byte slot = data[1];
            string cid = DecodeFixedIdCached(data, 2, idCache);
            if (string.IsNullOrEmpty(cid) || (cid == localId && n < 56))
                return;

            int o = 10;
            int seq = GetInt(data, ref o);
            Vector3 origin = GetVec3(data, ref o);
            Vector3 dir = GetVec3(data, ref o);
            bool charged = data[o++] != 0;
            int team = data[o++];

            float transitSec = OneWayLatencySec;
            if (n >= 44)
            {
                uint sentServerMs = GetUInt(data, ref o);
                double estServerMs;
                bool synced;
                lock (telemetryLock)
                {
                    synced = hasClockSync;
                    estServerMs = (monoNow * 1000.0) + serverClockOffsetMs;
                }
                if (synced)
                {
                    double diffMs = estServerMs - sentServerMs;
                    if (diffMs >= 0.0 && diffMs <= 200.0)
                        transitSec = (float)(diffMs * 0.001);
                }
            }

            inboundFires.Enqueue(new RemoteFireEvent
            {
                Slot = slot,
                ClientId = cid,
                SeqId = seq,
                Origin = origin,
                Direction = dir,
                Charged = charged,
                Team = team,
                TransitSec = Mathf.Clamp(transitSec, 0f, 0.14f),
                ClientSequence = n >= 56 ? GetInt(data, ref o) : -1,
                Speed = n >= 56 ? GetFloat(data, ref o) : 0f,
                Radius = n >= 56 ? GetFloat(data, ref o) : 0f
            });
        }

        private void ParseHitBackground(byte[] data, int length, Dictionary<ulong, string> idCache)
        {
            byte attackerSlot = data[1];
            string victimId = DecodeFixedIdCached(data, 2, idCache);
            int o = 10;
            int seq = GetInt(data, ref o);
            int dmg = GetInt(data, ref o);

            inboundHits.Enqueue(new RemoteHitEvent
            {
                AttackerSlot = attackerSlot,
                VictimId = victimId,
                SeqId = seq,
                Damage = dmg,
                Kind = length >= 36 ? (CombatHitKind)data[o++] : (dmg == 0 ? CombatHitKind.Block : CombatHitKind.Body),
                ShieldHp = length >= 36 ? data[o++] : -1,
                ShieldRevision = length >= 36 ? GetUInt(data, ref o) : 0,
                Position = length >= 36 ? GetVec3(data, ref o) : Vector3.zero,
                AuthoritativeDetail = length >= 36
            });
        }

        private static string DecodeFixedIdCached(byte[] src, int offset, Dictionary<ulong, string> cache)
        {
            if (src == null || offset < 0 || offset + 8 > src.Length)
                return string.Empty;
            ulong key =
                ((ulong)src[offset]) |
                ((ulong)src[offset + 1] << 8) |
                ((ulong)src[offset + 2] << 16) |
                ((ulong)src[offset + 3] << 24) |
                ((ulong)src[offset + 4] << 32) |
                ((ulong)src[offset + 5] << 40) |
                ((ulong)src[offset + 6] << 48) |
                ((ulong)src[offset + 7] << 56);
            if (cache.TryGetValue(key, out string existing))
                return existing;
            string decoded = DecodeFixedId(src, offset);
            if (cache.Count < 128)
                cache[key] = decoded;
            return decoded;
        }

        // ---- Main-Thread Queue Draining ----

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

            if (!ArenaBuildHash.Matches(info.buildHash))
            {
                // A pinned client may use a non-default discovery port. Only report
                // the version of the requested game endpoint, never another console.
                if (!InRoom && (!serverPinned || (host == ServerIp && info.udpPort == ServerUdpPortActual)))
                    RecordIncompatibleBuild(info.buildHash, now);
                return;
            }

            if (!serverPinned && !InRoom &&
                (serverEndPoint == null || (now - lastBeaconTime > ServerSilenceTimeout && now - lastServerPacketTime > ServerSilenceTimeout)))
            {
                if (IPAddress.TryParse(host, out IPAddress ip))
                {
                    int udpPort = info.udpPort > 0 ? info.udpPort : ServerUdpPort;
                    IPEndPoint cur = serverEndPoint;
                    bool changed = cur == null || !cur.Address.Equals(ip) || cur.Port != udpPort;
                    serverEndPoint = new IPEndPoint(ip, udpPort);
                    if (info.httpPort > 0)
                        serverHttpPort = info.httpPort;
                    lastBeaconTime = now;
                    if (changed)
                    {
                        lastServerPacketTime = float.NegativeInfinity;
                        lastServerPacketMonoSec = double.NegativeInfinity;
                        Debug.Log($"[PicoArena V3] HTTP /api/info fallback discovered server at {serverEndPoint} (HTTP :{serverHttpPort})");
                        RequestRoomList();
                        SendPingNow();
                    }
                }
            }
        }

        private void MaybeStartHttpDiscoveryFallback(float now)
        {
            // Localhost HTTP fallback only makes sense on desktop; on PICO headsets 127.0.0.1 is the headset itself.
            if (!Application.isEditor && Application.platform == RuntimePlatform.Android)
                return;
            if (disposed || httpFallbackInFlight || InRoom)
                return;
            bool pinned = serverPinned;
            string host = pinned ? ServerIp : "127.0.0.1";
            bool needFallback = (!pinned && discoverySocket == null)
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
                    int[] candidatePorts = pinned ? new[] { basePort }
                        : basePort == DefaultHttpPort
                        ? new[] { 8765, 8766, 8767, 8768 }
                        : new[] { basePort, 8765, 8766 };

                    ServerInfoDto candidate = null;
                    foreach (int port in candidatePorts)
                    {
                        if (disposed)
                            return;
                        ServerInfoDto info = await FetchServerInfoAsync(host, port).ConfigureAwait(false);
                        if (info == null || info.udpPort <= 0 || string.IsNullOrEmpty(info.buildHash))
                            continue;
                        candidate = info;
                        if (ArenaBuildHash.Matches(info.buildHash))
                            break;
                    }
                    if (candidate != null)
                    {
                        lock (httpFallbackLock)
                        {
                            pendingFallbackInfo = candidate;
                            pendingFallbackHost = host;
                        }
                    }
                }
                finally
                {
                    httpFallbackInFlight = false;
                }
            });
        }

        private void RecordIncompatibleBuild(string hash, float now)
        {
            if (hash == null || hash.Length != 64)
                return;
            foreach (char c in hash)
                if (!Uri.IsHexDigit(c)) return;

            incompatibleSeenAt = now;
            incompatibleHash = hash;
        }

        private void UpdateVersionNotice(float now)
        {
            if (IsConnected || InRoom || now - incompatibleSeenAt > ServerSilenceTimeout)
                incompatibleHash = null;
            if (displayedIncompatibleHash == incompatibleHash) return;
            displayedIncompatibleHash = incompatibleHash;
            string local = ArenaBuildHash.Header == null ? "未知" : ArenaBuildHash.Value.Substring(0, 8);
            VersionNotice = incompatibleHash == null ? ""
                : $"已找到服务器，版本不匹配\n本机 {local} · 服务端 {incompatibleHash.Substring(0, 8)}";
            roomListDirty = true;
        }

        private void DrainDiscoveryQueue(float now)
        {
            int budget = 64;
            while (budget-- > 0 && inboundBeacons.TryDequeue(out InboundBeacon beacon))
            {
                try
                {
                    string[] parts = beacon.Text.Substring(ServerBeaconPrefix.Length).Split('|');
                    if (parts.Length != 4)
                        continue;
                    if (!int.TryParse(parts[0], out int udpPort) || udpPort <= 0)
                        udpPort = ServerUdpPort;
                    int.TryParse(parts[1], out int httpPort);

                    IPEndPoint cur = serverEndPoint;
                    bool sameEndpoint = cur != null &&
                        cur.Address.Equals(beacon.Address) &&
                        cur.Port == udpPort;

                    if (!ArenaBuildHash.Matches(parts[3]))
                    {
                        if (!serverPinned || sameEndpoint)
                            RecordIncompatibleBuild(parts[3], now);
                        continue;
                    }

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

                        bool currentAlive = cur != null &&
                            (now - lastServerPacketTime <= ServerSilenceTimeout || now - lastBeaconTime <= ServerSilenceTimeout);
                        if (!sameEndpoint && currentAlive)
                            continue;

                        if (!sameEndpoint)
                        {
                            serverEndPoint = new IPEndPoint(beacon.Address, udpPort);
                            lastServerPacketTime = float.NegativeInfinity;
                            lastServerPacketMonoSec = double.NegativeInfinity;
                            Debug.Log($"[PicoArena V3] Discovered control server at {serverEndPoint} (HTTP :{(httpPort > 0 ? httpPort : serverHttpPort)})");
                            SendPingNow();
                        }
                        if (httpPort > 0)
                            serverHttpPort = httpPort;
                        lastBeaconTime = now;
                    }

                    ParseBeaconRooms(parts[2], now);
                }
                catch
                {
                }
            }
        }

        private void DrainGameQueues(float now, double monoNow)
        {
            double lastMono = Volatile.Read(ref lastServerPacketMonoSec);
            if (!double.IsInfinity(lastMono))
            {
                float ageSec = (float)Math.Max(0.0, monoNow - lastMono);
                lastServerPacketTime = now - ageSec;
            }

            int budget = 64;
            while (budget-- > 0 && inboundControls.TryDequeue(out InboundControl ctrl))
            {
                if (ctrl.Type == MsgCrewCall && monoNow - ctrl.MonoSec < 1.0) ReadCrewCall(ctrl.Json, now);
                else if (ctrl.Type == MsgRoomState)
                    HandleRoomState(ctrl.Json, now);
                else if (ctrl.Type == MsgRoomList)
                    HandleRoomList(ctrl.Json, now);
                else if (ctrl.Type == MsgKicked)
                    HandleKickedPacket(ctrl.Json);
                else if (ctrl.Type == MsgDirectorJoin && monoNow - ctrl.MonoSec <= 3.0 && CanAcceptDirectorJoin)
                    directorJoinOffer = ParseDirectorJoinOffer(ctrl.Json, localId, directorJoinToken);
            }

            budget = 256;
            while (budget-- > 0 && inboundPoses.TryDequeue(out InboundPose p))
            {
                if (!InRoom)
                    continue;
                ApplyInboundPose(p, now);
            }

            budget = 64;
            while (budget-- > 0 && inboundFires.TryDequeue(out RemoteFireEvent fe))
            {
                if (!InRoom)
                    continue;
                string key = fe.Rejected ? $"reject:{fe.ClientSequence}" : $"{fe.ClientId}:{fe.SeqId}";
                if (TryMarkSeen(seenFireKeys, seenFireOrder, key))
                    fireQueue.Enqueue(fe);
            }

            budget = 64;
            while (budget-- > 0 && inboundHits.TryDequeue(out RemoteHitEvent he))
            {
                if (!InRoom)
                    continue;
                string key = $"{he.AttackerSlot}:{he.VictimId}:{he.SeqId}";
                if (TryMarkSeen(seenHitKeys, seenHitOrder, key))
                    hitQueue.Enqueue(he);
            }
        }

        private void ApplyInboundPose(InboundPose p, float now)
        {
            Vector3 headVel = Vector3.zero;
            Vector3 shieldVel = Vector3.zero;
            if (RemotePoses.TryGetValue(p.ClientId, out RemotePoseState existing))
            {
                if (p.Seq <= existing.LastSeq && existing.LastSeq - p.Seq < 10000)
                    return;

                double dt = p.ArrivedMonoSec - existing.ArrivedMonoSec;
                if (dt > 0.004 && dt < 0.25)
                {
                    float invDt = (float)(1.0 / dt);
                    Vector3 instHeadVel = (p.HeadPos - existing.HeadPos) * invDt;
                    if (instHeadVel.sqrMagnitude > 36f) // Clamp unrealistic teleports (>6 m/s)
                        instHeadVel = instHeadVel.normalized * 6f;
                    headVel = Vector3.Lerp(existing.HeadVel, instHeadVel, 0.45f);

                    if (p.ShieldActive && existing.ShieldActive)
                    {
                        Vector3 instShieldVel = (p.ShieldPos - existing.ShieldPos) * invDt;
                        if (instShieldVel.sqrMagnitude > 64f)
                            instShieldVel = instShieldVel.normalized * 8f;
                        shieldVel = Vector3.Lerp(existing.ShieldVel, instShieldVel, 0.45f);
                    }
                }
            }

            var state = new RemotePoseState
            {
                ClientId = p.ClientId,
                Slot = p.Slot,
                HeadPos = p.HeadPos,
                HeadRot = p.HeadRot,
                HeadYaw = p.HeadRot.eulerAngles.y,
                HeadVel = headVel,
                ShieldActive = p.ShieldActive,
                ShieldPos = p.ShieldPos,
                ShieldRot = p.ShieldRot,
                ShieldVel = shieldVel,
                PetalsLeft = p.Petals,
                KoScore = p.Ko,
                Hand = p.Hand,
                ReceivedAt = now,
                ArrivedMonoSec = p.ArrivedMonoSec,
                LastSeq = p.Seq,
                Valid = true
            };
            RemotePoses[p.ClientId] = state;
            RemotePose = state;
        }

        private void ParseBeaconRooms(string csv, float now)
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
            ApplyDiscoveredRoomsIfChanged(tempRooms, now);
        }

        private void InvalidateRoomList()
        {
            DiscoveredRooms.Clear();
            HasRoomList = false;
            roomListDirty = true;
        }

        private void ApplyDiscoveredRoomsIfChanged(List<RoomSummaryDto> nextRooms, float now)
        {
            // An empty reply is distinct from an endpoint that has never responded.
            bool changed = !HasRoomList || DiscoveredRooms.Count != nextRooms.Count;
            HasRoomList = true;
            lastRoomListTime = now;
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

        internal static DirectorJoinOffer ParseDirectorJoinOffer(string json, string localId, string token)
        {
            try
            {
                DirectorJoinOffer offer = JsonUtility.FromJson<DirectorJoinOffer>(json);
                if (offer == null || offer.id != localId || offer.token != token
                    || !Guid.TryParseExact(offer.requestId, "N", out _) || offer.team < -1 || offer.team > 1
                    || offer.code == null || offer.code.Length != 4)
                    return null;
                foreach (char digit in offer.code)
                    if (digit < '0' || digit > '9')
                        return null;
                return offer;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private void HandleRoomState(string json, float now)
        {
            try
            {
                // Fast-path skip identical unchanged 2Hz heartbeats when already synced
                if (InRoom && json == lastRoomStateJson)
                {
                    lastRoomStateTime = now;
                    return;
                }

                RoomStateDto dto = JsonUtility.FromJson<RoomStateDto>(json);
                if (dto != null && InRoom && dto.code == currentRoom.code && dto.stateSerial > 0 &&
                    dto.stateSerial <= currentRoom.stateSerial && now - lastRoomStateTime < 3f)
                    return;
                if (dto == null)
                    return;

                if (!string.IsNullOrEmpty(dto.error))
                {
                    if (pendingRoomCode == null && !InRoom)
                        return;
                    RoomError = dto.error;
                    pendingRoomCode = null;
                    pendingDirectorJoinId = null;
                    pendingTeam = -1;
                    pendingJoinManual = false;
                    lastJoinedRoomCode = null;
                    lastJoinedTeam = -1;
                    CurrentRoom = null;
                    LocalSlot = 255;
                    RemotePoses.Clear();
                    lastTrackingJson = null;
                    lastTrackingSent = float.NegativeInfinity;
                    lastRoomStateTime = float.NegativeInfinity;
                    lastRoomStateJson = null;
                    roomStateDirty = true;
                    return;
                }

                if (string.IsNullOrEmpty(dto.code))
                    return;
                string expectedCode = pendingRoomCode ?? currentRoom?.code ?? lastJoinedRoomCode;
                if (string.IsNullOrEmpty(expectedCode) || dto.code != expectedCode)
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
                    bool wasInThisRoom = InRoom && currentRoom.code == dto.code;
                    CurrentRoom = null;
                    LocalSlot = 255;
                    RemotePoses.Clear();
                    lastTrackingJson = null;
                    lastTrackingSent = float.NegativeInfinity;
                    lastRoomStateTime = float.NegativeInfinity;
                    lastRoomStateJson = null;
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

                RoomError = "";
                lastRoomStateTime = now;
                lastRoomStateJson = json;
                CurrentRoom = dto;
                if (dto.code == pendingRoomCode)
                {
                    pendingRoomCode = null;
                    pendingDirectorJoinId = null;
                    pendingJoinManual = false;
                }
                lastJoinedRoomCode = dto.code;
                roomStateDirty = true;
                RemotePose.KoScore = LocalTeam == 0 ? dto.redScore : dto.blueScore;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena V3] Failed to parse ROOM_STATE: {ex.Message}");
            }
        }

        private void HandleKickedPacket(string json)
        {
            string code = currentRoom != null ? currentRoom.code : lastJoinedRoomCode;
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

            RoomError = "";
            pendingRoomCode = null;
            pendingDirectorJoinId = null;
            pendingTeam = -1;
            pendingJoinManual = false;
            lastJoinedRoomCode = null;
            lastJoinedTeam = -1;
            lastTrackingJson = null;
            lastTrackingSent = float.NegativeInfinity;
            lastRoomStateTime = float.NegativeInfinity;
            lastRoomStateJson = null;
            CurrentRoom = null;
            LocalSlot = 255;
            LocalTeam = 0;
            RemotePoses.Clear();
            RemotePose = default;
            fireQueue.Clear();
            hitQueue.Clear();
            delayedRetries.Clear();
            seenFireKeys.Clear();
            seenFireOrder.Clear();
            seenHitKeys.Clear();
            seenHitOrder.Clear();
            if (wasRelevant)
                kickedRoomCode = code ?? "";
            roomStateDirty = true;
        }

        private void HandleRoomList(string json, float now)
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
                ApplyDiscoveredRoomsIfChanged(tempRooms, now);
            }
            catch
            {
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
                client.Client.ReceiveBufferSize = UdpBufferBytes;
                client.Client.SendBufferSize = UdpBufferBytes;
            }
            catch
            {
            }
            try
            {
                client.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.TypeOfService, UdpDscpEfTos);
            }
            catch
            {
            }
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

        internal static void PutUInt(byte[] b, ref int o, uint v)
        {
            b[o++] = (byte)v;
            b[o++] = (byte)(v >> 8);
            b[o++] = (byte)(v >> 16);
            b[o++] = (byte)(v >> 24);
        }

        internal static void PutFloat(byte[] b, ref int o, float v)
        {
            var bits = new FloatIntBits { FloatValue = v };
            PutInt(b, ref o, bits.IntValue);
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

        internal static uint GetUInt(byte[] b, ref int o)
        {
            uint v = (uint)b[o] | ((uint)b[o + 1] << 8) | ((uint)b[o + 2] << 16) | ((uint)b[o + 3] << 24);
            o += 4;
            return v;
        }

        internal static float GetFloat(byte[] b, ref int o)
        {
            var bits = new FloatIntBits { IntValue = GetInt(b, ref o) };
            return bits.FloatValue;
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
            try { gameRecvThread?.Join(150); } catch { }
            try { discRecvThread?.Join(150); } catch { }
            try { httpClient?.Dispose(); } catch { }
        }
    }
}
