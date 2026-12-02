using System.Collections.Generic;
using System.Text;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaLanSyncTests
    {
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
    }
}
