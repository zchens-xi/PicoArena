using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaLanSyncTests
    {
        [Serializable]
        private sealed class JoinPayloadDto
        {
            public string id = "";
            public string name = "";
            public string device = "";
            public string code = "";
            public string sessionKey = "";
            public int team = -1;
            public bool manual;
        }

        [Serializable]
        private sealed class TrackingPayloadDto
        {
            public string id = "";
            public bool located;
            public string anchorId = "";
            public bool publish;
        }

        [Test]
        public void WirePackets_PackAndUnpackExact76_40_26ByteLayouts()
        {
            byte[] idBytes = new byte[8];
            ArenaLanSync.EncodeFixedId("ab12cd34", idBytes, 0);

            // 1) 0x01 POSE = 76 bytes
            var poseBuf = new byte[76];
            var headPos = new Vector3(1.25f, 1.62f, -3.1f);
            var headRot = new Quaternion(0.1f, 0.2f, -0.3f, 0.9f);
            var shieldPos = new Vector3(0.5f, 1.3f, -2.5f);
            var shieldRot = Quaternion.Euler(10f, 45f, 0f);
            int poseLen = ArenaLanSync.PackPosePacket(poseBuf, 2, idBytes, 99, headPos, headRot, true, shieldPos, shieldRot, 3, 7);
            Assert.AreEqual(76, poseLen);
            Assert.AreEqual(ArenaLanSync.MsgPose, poseBuf[0]);
            Assert.AreEqual(2, poseBuf[1]);
            Assert.AreEqual("ab12cd34", ArenaLanSync.DecodeFixedId(poseBuf, 2));
            int o = 10;
            Assert.AreEqual(99, ArenaLanSync.GetInt(poseBuf, ref o));
            Assert.That(Vector3.Distance(ArenaLanSync.GetVec3(poseBuf, ref o), headPos), Is.LessThan(1e-5f));
            Quaternion unpackedHeadRot = ArenaLanSync.GetQuat(poseBuf, ref o);
            Assert.That(Mathf.Abs(unpackedHeadRot.x - headRot.x), Is.LessThan(1e-5f));
            Assert.AreEqual(1, poseBuf[o++]);
            Assert.That(Vector3.Distance(ArenaLanSync.GetVec3(poseBuf, ref o), shieldPos), Is.LessThan(1e-5f));
            ArenaLanSync.GetQuat(poseBuf, ref o);
            Assert.AreEqual(3, poseBuf[o++]);
            Assert.AreEqual(7, ArenaLanSync.GetInt(poseBuf, ref o));
            Assert.AreEqual(76, o);

            // 2) 0x02 FIRE = 40 bytes
            var fireBuf = new byte[40];
            var fireOrigin = new Vector3(-0.2f, 1.4f, 0.5f);
            var fireDir = new Vector3(0.1f, 0.0f, 0.99f).normalized;
            int fireLen = ArenaLanSync.PackFirePacket(fireBuf, 4, idBytes, 1234, fireOrigin, fireDir, charged: true, team: 1);
            Assert.AreEqual(40, fireLen);
            Assert.AreEqual(ArenaLanSync.MsgFire, fireBuf[0]);
            Assert.AreEqual(4, fireBuf[1]);
            Assert.AreEqual("ab12cd34", ArenaLanSync.DecodeFixedId(fireBuf, 2));
            o = 10;
            Assert.AreEqual(1234, ArenaLanSync.GetInt(fireBuf, ref o));
            Assert.That(Vector3.Distance(ArenaLanSync.GetVec3(fireBuf, ref o), fireOrigin), Is.LessThan(1e-5f));
            Assert.That(Vector3.Distance(ArenaLanSync.GetVec3(fireBuf, ref o), fireDir), Is.LessThan(1e-5f));
            Assert.AreEqual(1, fireBuf[o++]);
            Assert.AreEqual(1, fireBuf[o++]);
            Assert.AreEqual(40, o);

            // 3) 0x03 HIT = 26 bytes
            var hitBuf = new byte[26];
            int hitLen = ArenaLanSync.PackHitPacket(hitBuf, 1, "vic01", 555, 2, idBytes);
            Assert.AreEqual(26, hitLen);
            Assert.AreEqual(ArenaLanSync.MsgHit, hitBuf[0]);
            Assert.AreEqual(1, hitBuf[1]);
            Assert.AreEqual("vic01", ArenaLanSync.DecodeFixedId(hitBuf, 2));
            o = 10;
            Assert.AreEqual(555, ArenaLanSync.GetInt(hitBuf, ref o));
            Assert.AreEqual(2, ArenaLanSync.GetInt(hitBuf, ref o));
            Assert.AreEqual("ab12cd34", ArenaLanSync.DecodeFixedId(hitBuf, o));
            Assert.AreEqual(26, o + 8);
        }

        [Test]
        public void TryMarkSeen_Maintains512EntryFifoSlidingWindow()
        {
            var set = new HashSet<string>();
            var order = new Queue<string>();

            for (int i = 1; i <= ArenaLanSync.SeenKeyWindow; i++)
                Assert.IsTrue(ArenaLanSync.TryMarkSeen(set, order, $"k:{i}"));

            // All 512 keys must still be deduplicated
            Assert.IsFalse(ArenaLanSync.TryMarkSeen(set, order, "k:1"));
            Assert.IsFalse(ArenaLanSync.TryMarkSeen(set, order, "k:512"));

            // Insert 513th key -> evicts ONLY k:1, keeps k:2..k:513
            Assert.IsTrue(ArenaLanSync.TryMarkSeen(set, order, "k:513"));
            Assert.AreEqual(ArenaLanSync.SeenKeyWindow, set.Count);
            Assert.IsFalse(ArenaLanSync.TryMarkSeen(set, order, "k:2"));
            Assert.IsFalse(ArenaLanSync.TryMarkSeen(set, order, "k:513"));
            Assert.IsTrue(ArenaLanSync.TryMarkSeen(set, order, "k:1"));
        }

        [Test]
        public void EscapeJsonAndClientAnnounceJson_FormatValidDeserializableJson()
        {
            string escaped = ArenaLanSync.EscapeJson("a\"b\\c\nd\te");
            Assert.AreEqual("a\\\"b\\\\c\\nd\\te", escaped);

            string json = ArenaLanSync.BuildClientAnnounceJson(
                "dev00001", "Player \"1\"", "PICO 4 Ultra", "4829",
                "Playing", "LanDuel", "director", 3, 4, 2, 3, true, 89.74f);

            var dto = JsonUtility.FromJson<DeviceInfoDto>(json);
            Assert.IsNotNull(dto);
            Assert.AreEqual("dev00001", dto.id);
            Assert.AreEqual("Player \"1\"", dto.name);
            Assert.AreEqual("PICO 4 Ultra", dto.device);
            Assert.AreEqual("4829", dto.roomCode);
            Assert.AreEqual("Playing", dto.appState);
            Assert.AreEqual("LanDuel", dto.mode);
            Assert.AreEqual("director", dto.role);
            Assert.AreEqual(3, dto.petals);
            Assert.AreEqual(4, dto.maxPetals);
            Assert.AreEqual(2, dto.shieldHp);
            Assert.AreEqual(3, dto.maxShieldHp);
            Assert.IsTrue(dto.anchorLocated);
            Assert.That(dto.fps, Is.EqualTo(89.7f).Within(0.1f));
        }

        [Test]
        public void ServerDtos_DeserializeExpectedJsonPayloads()
        {
            const string roomJson =
                "{\"code\":\"4829\",\"state\":\"PLAYING\",\"countdown\":0,\"timeLeft\":62.5," +
                "\"rules\":{\"maxPetals\":5,\"shieldHp\":2,\"duration\":90,\"orbSpeed\":18.5,\"winKo\":6}," +
                "\"blueScore\":2,\"redScore\":1,\"winner\":-1," +
                "\"players\":[{\"id\":\"p0000001\",\"name\":\"Alpha\",\"device\":\"PICO\",\"team\":0,\"slot\":0,\"petals\":4,\"ko\":1,\"alive\":true}]}";

            RoomStateDto room = JsonUtility.FromJson<RoomStateDto>(roomJson);
            Assert.IsNotNull(room);
            Assert.AreEqual("4829", room.code);
            Assert.AreEqual("PLAYING", room.state);
            Assert.AreEqual(5, room.rules.maxPetals);
            Assert.AreEqual(2, room.rules.shieldHp);
            Assert.AreEqual(1, room.players.Length);
            Assert.AreEqual("Alpha", room.players[0].name);

            const string infoJson = "{\"version\":\"V2\",\"udpPort\":47910,\"httpPort\":8765,\"discoveryPort\":47911,\"lanIps\":[\"192.168.1.50\"],\"uptime\":12.3}";
            ServerInfoDto info = JsonUtility.FromJson<ServerInfoDto>(infoJson);
            Assert.AreEqual(47910, info.udpPort);
            Assert.AreEqual(8765, info.httpPort);
            Assert.AreEqual("192.168.1.50", info.lanIps[0]);
        }

        [Test]
        public void TacticalSnapshot_DeserializesOvertimeEnergyOffsetsAndCrossfire()
        {
            const string json = @"{""code"":""4829"",""stateSerial"":91,""overtime"":true,""mvpId"":""blue2201"",
                ""players"":[{""id"":""blue2201"",""energy"":97,""overdriveIn"":2.6,""overloadIn"":0.9,
                  ""hits"":5,""breaks"":1,""parries"":2,""saves"":1,""offsetX"":0.05,""offsetYaw"":-2,""offsetRevision"":3}],
                ""tactics"":[{""serial"":33,""kind"":""crossfire"",""actor"":""blue2201"",""pos"":[0,1.24,2.3]}]}";
            var snap = JsonUtility.FromJson<RoomStateDto>(json);
            Assert.AreEqual(91, snap.stateSerial);
            Assert.IsTrue(snap.overtime);
            Assert.AreEqual("blue2201", snap.mvpId);
            Assert.AreEqual(97, snap.players[0].energy);
            Assert.AreEqual(3, snap.players[0].offsetRevision);
            Assert.AreEqual(-2, snap.players[0].offsetYaw);
            Assert.AreEqual(3, snap.players[0].parries + snap.players[0].saves);
            Assert.AreEqual(33, snap.tactics[0].serial);
            Assert.AreEqual("crossfire", snap.tactics[0].kind);
            Assert.AreEqual(3, snap.tactics[0].pos.Length);
        }

        [Test]
        public void ProtocolMessageIds_KeepTrackingDistinctFromClientAnnounce()
        {
            Assert.AreEqual(0x14, ArenaLanSync.MsgClientAnnounce);
            Assert.AreEqual(0x15, ArenaLanSync.MsgTracking);
            Assert.AreNotEqual(ArenaLanSync.MsgClientAnnounce, ArenaLanSync.MsgTracking);
        }

        [Test]
        public void RoomStateDto_DeserializesSharedAnchorErrorAndPlayerPresenceFlags()
        {
            const string pausedRoomJson =
                "{\"code\":\"4829\",\"state\":\"PAUSED\",\"countdown\":0,\"timeLeft\":45.0," +
                "\"anchorId\":\"11111111-2222-3333-4444-555555555555\",\"error\":\"\"," +
                "\"rules\":{\"maxPetals\":4,\"shieldHp\":3,\"duration\":80,\"orbSpeed\":16.0,\"winKo\":5}," +
                "\"blueScore\":1,\"redScore\":2,\"winner\":-1," +
                "\"players\":[" +
                "{\"id\":\"p0000001\",\"name\":\"Alpha\",\"device\":\"PICO\",\"team\":0,\"slot\":0,\"petals\":4,\"ko\":1,\"alive\":true,\"online\":true,\"located\":false}," +
                "{\"id\":\"p0000002\",\"name\":\"Beta\",\"device\":\"PICO\",\"team\":1,\"slot\":1,\"petals\":3,\"ko\":2,\"alive\":true,\"online\":false,\"located\":true}" +
                "]}";

            RoomStateDto paused = JsonUtility.FromJson<RoomStateDto>(pausedRoomJson);
            Assert.IsNotNull(paused);
            Assert.AreEqual("PAUSED", paused.state);
            Assert.AreEqual("11111111-2222-3333-4444-555555555555", paused.anchorId);
            Assert.AreEqual("", paused.error);
            Assert.AreEqual(2, paused.players.Length);
            Assert.IsTrue(paused.players[0].online);
            Assert.IsFalse(paused.players[0].located);
            Assert.IsFalse(paused.players[1].online);
            Assert.IsTrue(paused.players[1].located);

            // Error payload without room fields
            const string errorJson = "{\"error\":\"房间不存在或已满\"}";
            RoomStateDto errRoom = JsonUtility.FromJson<RoomStateDto>(errorJson);
            Assert.IsNotNull(errRoom);
            Assert.AreEqual("房间不存在或已满", errRoom.error);

            // Legacy payload omitting online/located retains safe true defaults
            const string legacyPlayerJson =
                "{\"code\":\"1234\",\"players\":[{\"id\":\"p3\",\"name\":\"Legacy\",\"device\":\"PC\",\"team\":0,\"slot\":0,\"petals\":4,\"ko\":0,\"alive\":true}]}";
            RoomStateDto legacy = JsonUtility.FromJson<RoomStateDto>(legacyPlayerJson);
            Assert.AreEqual(1, legacy.players.Length);
            Assert.IsTrue(legacy.players[0].online);
            Assert.IsTrue(legacy.players[0].located);
        }

        [Test]
        public void DirectorJoinOffer_RequiresThisDeviceTokenAndValidAssignment()
        {
            const string request = "a18dffa1bc0a4f0f88d92adb23f2cb14";
            string json = $"{{\"id\":\"headset1\",\"code\":\"4829\",\"team\":1,\"requestId\":\"{request}\",\"token\":\"expected-token\"}}";
            DirectorJoinOffer offer = ArenaLanSync.ParseDirectorJoinOffer(json, "headset1", "expected-token");
            Assert.NotNull(offer);
            Assert.AreEqual("4829", offer.code);
            Assert.AreEqual(1, offer.team);
            Assert.IsNull(ArenaLanSync.ParseDirectorJoinOffer(json, "another", "expected-token"));
            Assert.IsNull(ArenaLanSync.ParseDirectorJoinOffer(json, "headset1", "wrong-token"));
            Assert.IsNull(ArenaLanSync.ParseDirectorJoinOffer(json.Replace("4829", "room"), "headset1", "expected-token"));
            StringAssert.Contains($"\"directorJoinId\":\"{request}\"",
                ArenaLanSync.BuildJoinJson("headset1", "Player", "PICO", offer.code, "session", offer.team, true, offer.requestId));
        }

        [Test]
        public void BuildJoinJsonAndTrackingJson_FormatSessionKeyAndAnchorFields()
        {
            string joinJson = ArenaLanSync.BuildJoinJson(
                "p0000001", "Alpha \"1\"", "PICO", "4829", "sesskey0123456789abcdef", team: 1, manual: true);

            StringAssert.Contains("\"sessionKey\":\"sesskey0123456789abcdef\"", joinJson);
            JoinPayloadDto joinDto = JsonUtility.FromJson<JoinPayloadDto>(joinJson);
            Assert.IsNotNull(joinDto);
            Assert.AreEqual("p0000001", joinDto.id);
            Assert.AreEqual("Alpha \"1\"", joinDto.name);
            Assert.AreEqual("PICO", joinDto.device);
            Assert.AreEqual("4829", joinDto.code);
            Assert.AreEqual("sesskey0123456789abcdef", joinDto.sessionKey);
            Assert.AreEqual(1, joinDto.team);
            Assert.IsTrue(joinDto.manual);

            string trackingJson = ArenaLanSync.BuildTrackingJson(
                "p0000001", located: true, anchorId: "11111111-2222-3333-4444-555555555555", publish: true);
            TrackingPayloadDto trackingDto = JsonUtility.FromJson<TrackingPayloadDto>(trackingJson);
            Assert.IsNotNull(trackingDto);
            Assert.AreEqual("p0000001", trackingDto.id);
            Assert.IsTrue(trackingDto.located);
            Assert.AreEqual("11111111-2222-3333-4444-555555555555", trackingDto.anchorId);
            Assert.IsTrue(trackingDto.publish);
            StringAssert.DoesNotContain("headsetWorn", trackingJson);

            string resized = ArenaLanSync.BuildTrackingJson("p0000001", true, "manual:room", false,
                new Vector2(4, 6), replaceCourt: new Vector2(2.181f, 3.03f));
            StringAssert.Contains("\\"replaceCourt\\":[2.181,3.030]", resized);
            StringAssert.Contains("\\"courtWidth\\":4.000,\\"courtLength\\":6.000", resized);
            string unwornJson = ArenaLanSync.BuildTrackingJson("p0000001", located: false,
                anchorId: "manual:room", publish: false, courtSampleId: "", headsetWorn: false);
            StringAssert.Contains("\"headsetWorn\":false", unwornJson);
            StringAssert.Contains("\"courtSampleId\":\"\"", unwornJson);
        }

        [Test]
        public void ZeroGcFloatAndPingPacking_RoundtripExactBitPatterns()
        {
            float[] samples = { 0f, -0f, 1.25f, -3.75f, 1e-6f, 9999.5f, float.MaxValue * 0.5f };
            var buf = new byte[samples.Length * 4];
            int o = 0;
            for (int i = 0; i < samples.Length; i++)
                ArenaLanSync.PutFloat(buf, ref o, samples[i]);
            Assert.AreEqual(buf.Length, o);

            o = 0;
            for (int i = 0; i < samples.Length; i++)
                Assert.AreEqual(samples[i], ArenaLanSync.GetFloat(buf, ref o));

            var pingBuf = new byte[11];
            int plen = ArenaLanSync.PackPingPacket(pingBuf, 0x11223344u, 42u, 19);
            Assert.AreEqual(11, plen);
            Assert.AreEqual(ArenaLanSync.MsgPing, pingBuf[0]);
            int po = 1;
            Assert.AreEqual(0x11223344u, ArenaLanSync.GetUInt(pingBuf, ref po));
            Assert.AreEqual(42u, ArenaLanSync.GetUInt(pingBuf, ref po));
            Assert.AreEqual(19, pingBuf[po] | (pingBuf[po + 1] << 8));

            string joinJson = ArenaLanSync.BuildJoinJson("p0000001", "Alpha", "PICO", "4829", "sess");
            StringAssert.Contains("\"proto\":3", joinJson);
            StringAssert.Contains("\"requiresArenaAlignment\":true", joinJson);
            string annJson = ArenaLanSync.BuildClientAnnounceJson(
                "p0000001", "Alpha", "PICO", "4829", "Playing", "Online", "player", 4, 4, 3, 3, true, 90f, 3, 12.5f);
            StringAssert.Contains("\"proto\":3", annJson);
            StringAssert.Contains("\"rttMs\":12.5", annJson);
            StringAssert.DoesNotContain("\"wifiFreqMhz\"", annJson);

            string wifiAnnJson = ArenaLanSync.BuildClientAnnounceJson(
                "p0000001", "Alpha", "PICO", "4829", "Playing", "Online", "player", 4, 4, 3, 3, true, 90f, 3, 3.2f,
                6175, -48, 2400, 8);
            StringAssert.Contains("\"wifiFreqMhz\":6175", wifiAnnJson);
            StringAssert.Contains("\"wifiRssi\":-48", wifiAnnJson);
            StringAssert.Contains("\"wifiLinkMbps\":2400", wifiAnnJson);
            StringAssert.Contains("\"wifiStd\":8", wifiAnnJson);
        }

        [Test]
        public void DiscoveryReportsWrongBuildAndStillAcceptsMatchingBeacon()
        {
            using var sender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var sync = new ArenaLanSync("PC", "DiscoveryTest");
            int port = ((IPEndPoint)sender.Client.LocalEndPoint).Port;
            void AdvertiseUntil(string hash, Func<bool> accepted)
            {
                byte[] packet = Encoding.UTF8.GetBytes($"PICO_SRV_HASH|{port}|8765||{hash}");
                for (int i = 0; i < 50 && !accepted(); i++)
                {
                    sender.Send(packet, packet.Length, new IPEndPoint(IPAddress.Loopback, ArenaLanSync.DiscoveryPort));
                    Thread.Sleep(10);
                    sync.PollInbound(Time.unscaledTime);
                }
                Assert.IsTrue(accepted());
            }

            string wrong = new string(ArenaBuildHash.Value[0] == 'a' ? 'b' : 'a', 64);
            AdvertiseUntil(wrong, () => sync.VersionNotice.Contains(wrong.Substring(0, 8)));
            Assert.IsFalse(sync.HasServer);
            StringAssert.Contains(ArenaBuildHash.Value.Substring(0, 8), sync.VersionNotice);
            AdvertiseUntil(ArenaBuildHash.Value, () => sync.HasServer && sync.VersionNotice == "");
            Assert.AreEqual(port, sync.ServerUdpPortActual);
        }

        [Test]
        public void BackgroundUdpReceiver_HandlesPongFpvCtrlPoseBatchAndTimestampedFire()
        {
            using (var mockSrv = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                int srvPort = ((IPEndPoint)mockSrv.Client.LocalEndPoint).Port;
                using (var sync = new ArenaLanSync("PC", "TestPC", "127.0.0.1", srvPort, 8765))
                {
                    sync.CurrentRoom = new RoomStateDto { code = "4829", state = "PLAYING" };
                    // Wait for client's initial PING / LIST_ROOMS packet so we know its ephemeral port
                    mockSrv.Client.ReceiveTimeout = 2000;
                    IPEndPoint clientEp = new IPEndPoint(IPAddress.Any, 0);
                    void SendPayload(byte[] payload)
                    {
                        var datagram = new byte[ArenaBuildHash.HeaderSize + payload.Length];
                        Buffer.BlockCopy(ArenaBuildHash.Header, 0, datagram, 0, ArenaBuildHash.HeaderSize);
                        Buffer.BlockCopy(payload, 0, datagram, ArenaBuildHash.HeaderSize, payload.Length);
                        mockSrv.Send(datagram, datagram.Length, clientEp);
                    }

                    byte[] pingOrCtrl = null;
                    for (int tries = 0; tries < 6; tries++)
                    {
                        byte[] pkt = mockSrv.Receive(ref clientEp);
                        if (ArenaBuildHash.Unwrap(pkt, pkt.Length) >= 9 && pkt[0] == ArenaLanSync.MsgPing)
                        {
                            pingOrCtrl = pkt;
                            break;
                        }
                    }
                    Assert.IsNotNull(pingOrCtrl, "Expected client to send initial 0x05 PING");

                    // Reply with 0x06 PONG carrying server_ms & fpv_demand=2, target_fps=10
                    int po = 1;
                    uint clientMs = ArenaLanSync.GetUInt(pingOrCtrl, ref po);
                    uint pingSeq = ArenaLanSync.GetUInt(pingOrCtrl, ref po);
                    byte[] pong = new byte[15];
                    int wo = 0;
                    pong[wo++] = ArenaLanSync.MsgPong;
                    ArenaLanSync.PutUInt(pong, ref wo, clientMs);
                    ArenaLanSync.PutUInt(pong, ref wo, pingSeq);
                    ArenaLanSync.PutUInt(pong, ref wo, 50000u);
                    pong[wo++] = 2;
                    pong[wo++] = 10;
                    SendPayload(pong);

                    // Send a 0x04 POSE_BATCH with 1 remote player entry
                    byte[] peerId = new byte[8];
                    ArenaLanSync.EncodeFixedId("peer9999", peerId, 0);
                    byte[] poseEntry76 = new byte[76];
                    ArenaLanSync.PackPosePacket(poseEntry76, 3, peerId, 5,
                        new Vector3(1.5f, 1.6f, 2.5f), Quaternion.identity, true,
                        new Vector3(1.5f, 1.3f, 2.0f), Quaternion.identity, 4, 2);
                    byte[] batch = new byte[6 + 75];
                    int bo = 0;
                    batch[bo++] = ArenaLanSync.MsgPoseBatch;
                    ArenaLanSync.PutUInt(batch, ref bo, 50016u);
                    batch[bo++] = 1;
                    Buffer.BlockCopy(poseEntry76, 1, batch, bo, 75);
                    SendPayload(batch);

                    // Send a 44-byte timestamped 0x02 FIRE
                    byte[] fire44 = new byte[44];
                    int fo = ArenaLanSync.PackFirePacket(fire44, 3, peerId, 77,
                        new Vector3(1.5f, 1.5f, 2.5f), Vector3.back, true, 1);
                    ArenaLanSync.PutUInt(fire44, ref fo, 50000u);
                    SendPayload(fire44);

                    // Give background recv thread a few ms, then drain on main thread
                    Thread.Sleep(40);
                    sync.PollInbound(1.0f);

                    Assert.AreEqual(2, sync.FpvDemandLevel);
                    Assert.AreEqual(10, sync.FpvTargetFps);
                    Assert.IsTrue(sync.RemotePoses.TryGetValue("peer9999", out RemotePoseState rp));
                    Assert.That(Vector3.Distance(rp.HeadPos, new Vector3(1.5f, 1.6f, 2.5f)), Is.LessThan(1e-4f));
                    Assert.IsTrue(sync.TryDequeueFire(out RemoteFireEvent fe));
                    Assert.AreEqual("peer9999", fe.ClientId);
                    Assert.AreEqual(77, fe.SeqId);
                    Assert.IsTrue(fe.Charged);

                    // Send 0x23 FPV_CTRL turning demand off
                    byte[] fpvOff = { ArenaLanSync.MsgFpvCtrl, 0, 0 };
                    SendPayload(fpvOff);
                    Thread.Sleep(25);
                    Assert.AreEqual(0, sync.FpvDemandLevel);
                }
            }
        }
        [Test]
        public void CombatHandExtension_RoundTripsCentimetersChargeAndIndependentFlags()
        {
            var buffer = new byte[18];
            var input = new CombatHandPose
            {
                Position = new Vector3(-1.234f, 1.567f, 3.062f),
                Rotation = Quaternion.Euler(24f, 115f, -11f),
                Charge = 192,
                FirePulse = 255,
                Build = 2,
                ShieldRequested = true,
                Tracked = true
            };
            Assert.AreEqual(18, ArenaLanSync.PackHandExtension(buffer, 0, input));
            int offset = 0;
            var output = ArenaLanSync.ReadHandExtension(buffer, ref offset);
            Assert.AreEqual(18, offset);
            Assert.That(Vector3.Distance(input.Position, output.Position), Is.LessThan(0.01f));
            Assert.That(Quaternion.Angle(input.Rotation, output.Rotation), Is.LessThan(0.05f));
            Assert.AreEqual(192, output.Charge);
            Assert.AreEqual(255, output.FirePulse);
            Assert.AreEqual(2, output.Build);
            Assert.IsTrue(output.Tracked && output.ShieldRequested);
            input.Tracked = false;
            ArenaLanSync.PackHandExtension(buffer, 0, input);
            offset = 0;
            output = ArenaLanSync.ReadHandExtension(buffer, ref offset);
            Assert.IsFalse(output.Tracked);
            Assert.IsTrue(output.ShieldRequested);
        }

    }
}
