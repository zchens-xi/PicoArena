using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace PicoArena.Tests.EditMode
{
    public sealed class ArenaPracticeRulesTests
    {
        private GameObject go;
        private ArenaPractice practice;
        private bool hadPrefDifficulty;
        private int savedPrefDifficulty;
        private bool hadPrefHealth;
        private int savedPrefHealth;
        private bool hadPrefOffset;
        private int savedPrefOffset;

        [SetUp]
        public void SetUp()
        {
            hadPrefDifficulty = PlayerPrefs.HasKey("practice.difficulty");
            savedPrefDifficulty = PlayerPrefs.GetInt("practice.difficulty", 1);
            hadPrefHealth = PlayerPrefs.HasKey("practice.health");
            savedPrefHealth = PlayerPrefs.GetInt("practice.health", 4);
            hadPrefOffset = PlayerPrefs.HasKey("practice.distanceOffset");
            savedPrefOffset = PlayerPrefs.GetInt("practice.distanceOffset", 0);

            go = new GameObject("ArenaPracticeRuleHost");
            // ArenaProbe is added automatically by [RequireComponent(typeof(ArenaProbe))]
            practice = go.AddComponent<ArenaPractice>();
        }

        [TearDown]
        public void TearDown()
        {
            if (practice != null && practice.lanSync != null)
            {
                practice.lanSync.Dispose();
                practice.lanSync = null;
            }
            if (go)
                Object.DestroyImmediate(go);

            RestorePref("practice.difficulty", hadPrefDifficulty, savedPrefDifficulty);
            RestorePref("practice.health", hadPrefHealth, savedPrefHealth);
            RestorePref("practice.distanceOffset", hadPrefOffset, savedPrefOffset);
            PlayerPrefs.Save();
        }

        private static void RestorePref(string key, bool existed, int value)
        {
            if (existed)
                PlayerPrefs.SetInt(key, value);
            else
                PlayerPrefs.DeleteKey(key);
        }

        [TestCase(-0.001f, false)]
        [TestCase(0f, true)]
        [TestCase(0.38f, true)]
        [TestCase(0.381f, false)]
        public void ParryUsesTheInclusiveLanWindow(float shieldAge, bool expected)
        {
            Assert.AreEqual(expected, ArenaPractice.IsTimedParry(shieldAge));
        }

        [Test]
        public void PveDummyHp_ClampsStrictlyTo1Through8AndMaxDummiesIs3()
        {
            Assert.AreEqual(3, ArenaPractice.MaxPracticeDummies);
            Assert.AreEqual(1, ArenaPractice.MinDummyHp);
            Assert.AreEqual(8, ArenaPractice.MaxDummyHp);

            practice.AdjustPracticeDummyHp(-100);
            Assert.AreEqual(1, practice.practiceDummyHp);

            practice.AdjustPracticeDummyHp(100);
            Assert.AreEqual(8, practice.practiceDummyHp);

            practice.AdjustPracticeDummyHp(-3);
            Assert.AreEqual(5, practice.practiceDummyHp);
        }

        [Test]
        public void PveDifficulty_IsMonotonicAcrossEasyNormalHard()
        {
            practice.SetPracticeDifficulty(PracticeDifficulty.Easy);
            float easyStrafe = practice.CurrentDummyStrafeRange;
            float easyFreq = practice.CurrentDummyStrafeFreq;
            float easyInterval = practice.CurrentDummyAttackInterval;
            float easySpeed = practice.CurrentDummyOrbSpeed;

            practice.SetPracticeDifficulty(PracticeDifficulty.Normal);
            float normStrafe = practice.CurrentDummyStrafeRange;
            float normFreq = practice.CurrentDummyStrafeFreq;
            float normInterval = practice.CurrentDummyAttackInterval;
            float normSpeed = practice.CurrentDummyOrbSpeed;

            practice.SetPracticeDifficulty(PracticeDifficulty.Hard);
            float hardStrafe = practice.CurrentDummyStrafeRange;
            float hardFreq = practice.CurrentDummyStrafeFreq;
            float hardInterval = practice.CurrentDummyAttackInterval;
            float hardSpeed = practice.CurrentDummyOrbSpeed;

            Assert.Less(easyStrafe, normStrafe);
            Assert.Less(normStrafe, hardStrafe);
            Assert.Less(easyFreq, normFreq);
            Assert.Less(normFreq, hardFreq);
            Assert.Greater(easyInterval, normInterval);
            Assert.Greater(normInterval, hardInterval);
            Assert.Less(easySpeed, normSpeed);
            Assert.Less(normSpeed, hardSpeed);
        }

        [Test]
        public void EffectiveMaxShield_UsesBuildOfflineAndCapsToRoomRuleOnline()
        {
            practice.selectedMode = ArenaMode.PveCampaign;
            practice.currentBuild = HadoBuild.Aegis;
            Assert.AreEqual(5, practice.EffectiveMaxShield);

            practice.currentBuild = HadoBuild.Rapid;
            Assert.AreEqual(3, practice.EffectiveMaxShield);

            // Online room rule shieldHp=2 must cap even Aegis build down to 2 (never Mathf.Max(5, 2))
            practice.lanSync = new ArenaLanSync("Test", "RuleTest", null, 47910, 8765);
            practice.lanSync.CurrentRoom = new RoomStateDto { code = "4829" };
            practice.selectedMode = ArenaMode.LanDuel;
            practice.currentBuild = HadoBuild.Aegis;
            practice.onlineShieldHp = 2;

            Assert.AreEqual(2, practice.EffectiveMaxShield);
        }

        [Test]
        public void IsBetterButtonHit_Applies005fTieBreakerByCenterDistance()
        {
            var btnA = new ArenaPractice.SpatialButton(null, Vector2.one, Color.cyan, null, null, null);
            var btnB = new ArenaPractice.SpatialButton(null, Vector2.one, Color.cyan, null, null, null);

            Assert.IsTrue(ArenaPractice.IsBetterButtonHit(2.0f, 0.5f, 99f, 99f, null));
            // Within 0.005f tie window -> smaller centerDistSq wins
            Assert.IsTrue(ArenaPractice.IsBetterButtonHit(2.002f, 0.04f, 2.000f, 0.16f, btnA));
            Assert.IsFalse(ArenaPractice.IsBetterButtonHit(2.002f, 0.25f, 2.000f, 0.16f, btnA));
            // Outside tie window -> smaller ray distance d wins
            Assert.IsTrue(ArenaPractice.IsBetterButtonHit(1.90f, 0.90f, 2.00f, 0.01f, btnB));
            Assert.IsFalse(ArenaPractice.IsBetterButtonHit(2.10f, 0.01f, 2.00f, 0.90f, btnB));
        }

        [Test]
        public void PickNextKind_FollowsModulo7GoldAndModulo4BlastCadence()
        {
            practice.spawnCounter = 0;
            Assert.AreEqual(TargetKind.Standard, practice.PickNextKind()); // 1
            Assert.AreEqual(TargetKind.Standard, practice.PickNextKind()); // 2
            Assert.AreEqual(TargetKind.Standard, practice.PickNextKind()); // 3
            Assert.AreEqual(TargetKind.Blast, practice.PickNextKind());    // 4
            Assert.AreEqual(TargetKind.Standard, practice.PickNextKind()); // 5
            Assert.AreEqual(TargetKind.Standard, practice.PickNextKind()); // 6
            Assert.AreEqual(TargetKind.Gold, practice.PickNextKind());     // 7
            Assert.AreEqual(TargetKind.Blast, practice.PickNextKind());    // 8
        }

        [Test]
        public void DualSphereHitboxContract_CoversStandingAndCrouchingChestAndHead()
        {
            // Matches AdvanceEnemyShots & TryHitRemotePlayer contract:
            // head sphere (headPos, 0.32f), chest sphere ((headPos.x, Max(0.55f, headPos.y - 0.36f), headPos.z), 0.48f)
            Vector3 standHead = new Vector3(0f, 1.62f, 0f);
            Vector3 standChest = new Vector3(standHead.x, Mathf.Max(0.55f, standHead.y - 0.36f), standHead.z);
            Assert.That(standChest.y, Is.EqualTo(1.26f).Within(1e-4f));

            var chestShot = new Ray(new Vector3(0.40f, 1.26f, -2f), Vector3.forward);
            Assert.IsTrue(ArenaSpace.Intersect(chestShot, standChest, 0.48f, 5f, out _));
            Assert.IsFalse(ArenaSpace.Intersect(chestShot, standHead, 0.32f, 5f, out _));

            var headShot = new Ray(new Vector3(0f, 1.85f, -2f), Vector3.forward);
            Assert.IsTrue(ArenaSpace.Intersect(headShot, standHead, 0.32f, 5f, out _));

            // Crouching / low head clamps chest floor at 0.55f
            Vector3 lowHead = new Vector3(0f, 0.80f, 0f);
            Vector3 lowChest = new Vector3(lowHead.x, Mathf.Max(0.55f, lowHead.y - 0.36f), lowHead.z);
            Assert.That(lowChest.y, Is.EqualTo(0.55f).Within(1e-4f));
        }

        [Test]
        public void IsPlacementSpotOverlapping_RejectsSpotsWithinMinDistanceAndAllowsFarSpots()
        {
            var existing = new List<Vector3>
            {
                new Vector3(0f, 0f, 3.0f),
                new Vector3(2.0f, 0f, 4.0f)
            };

            Assert.IsFalse(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0f, 0f, 3.0f), null));
            Assert.IsFalse(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0f, 0f, 3.0f), new List<Vector3>()));

            // Within default 0.9m spacing -> overlapping
            Assert.IsTrue(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0f, 0f, 3.0f), existing));
            Assert.IsTrue(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0.5f, 0f, 3.5f), existing));
            Assert.IsTrue(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0.89f, 1.5f, 3.0f), existing));

            // At or beyond 0.9m spacing -> allowed
            Assert.IsFalse(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(0.95f, 0f, 3.0f), existing));
            Assert.IsFalse(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(-1.5f, 0f, 3.0f), existing));

            // Custom minDistance override
            Assert.IsTrue(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(1.2f, 0f, 3.0f), existing, 1.5f));
            Assert.IsFalse(ArenaPractice.IsPlacementSpotOverlapping(new Vector3(1.2f, 0f, 3.0f), existing, 1.0f));
        }

        [Test]
        public void PracticeExtraDistance_CyclesThrough0_2_4_6_AndWrapsTo0()
        {
            practice.practiceExtraDistance = 0;
            Assert.AreEqual(0, practice.practiceExtraDistance);

            practice.CyclePracticeExtraDistance();
            Assert.AreEqual(2, practice.practiceExtraDistance);

            practice.CyclePracticeExtraDistance();
            Assert.AreEqual(4, practice.practiceExtraDistance);

            practice.CyclePracticeExtraDistance();
            Assert.AreEqual(6, practice.practiceExtraDistance);

            practice.CyclePracticeExtraDistance();
            Assert.AreEqual(0, practice.practiceExtraDistance);
        }

        [Test]
        public void MultiplayerWait_NeverShowsLegacyHoldDeployWhileManualCourtEditStillWorks()
        {
            Assert.IsFalse(ArenaPractice.AllowsLegacyHoldDeploy(FlowState.OnlineRoomWait, ArenaMode.LanDuel));
            Assert.IsFalse(ArenaPractice.AllowsLegacyHoldDeploy(FlowState.OnlineRoomBrowse, ArenaMode.LanDuel));
            Assert.IsFalse(ArenaPractice.AllowsLegacyHoldDeploy(FlowState.PracticeSetup, ArenaMode.LanDuel));
            Assert.IsTrue(ArenaPractice.AllowsLegacyHoldDeploy(FlowState.PracticeSetup, ArenaMode.PveCampaign));

            // Manual court editing (short-press A / corner drag) still works while waiting.
            Assert.IsTrue(ArenaPractice.AllowsManualCourtEdit(FlowState.OnlineRoomWait));
            Assert.IsTrue(ArenaPractice.AllowsManualCourtEdit(FlowState.PracticeSetup));
            Assert.IsFalse(ArenaPractice.AllowsManualCourtEdit(FlowState.OnlineRoomBrowse));
        }
    }
}
