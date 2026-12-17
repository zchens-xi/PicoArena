using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    internal enum EnemyArchetype
    {
        Scout,
        Bulwark,
        Boss
    }

    internal enum PracticeDifficulty
    {
        Easy = 0,
        Normal = 1,
        Hard = 2
    }

    public sealed partial class ArenaPractice
    {
        internal const int MaxPracticeDummies = 3;
        internal const int MinDummyHp = 1;
        internal const int MaxDummyHp = 8;
        internal const float DummyHitHeight = 1.15f;
        internal const float DummyHitRadius = 0.48f;
        internal const float MinPlacementSpacing = 0.9f;

        private const float DummyHealthBarWidth = 0.46f;
        private const string PracticeDifficultyKey = "practice.difficulty";
        private const string PracticeHealthKey = "practice.health";
        private const string PracticeOffsetKey = "practice.distanceOffset";

        private readonly List<HadoOpponent> pveOpponents = new List<HadoOpponent>();
        private readonly List<Vector3> savedDummySpots = new List<Vector3>();
        private readonly List<Vector3> placementCheckSpots = new List<Vector3>(MaxPracticeDummies);
        private Transform pveSpaceRoot;
        private Transform placementReticle;
        private Transform placementReticleRing;
        private TextMesh placementReticleLabel;
        private Transform anchorOriginBeacon;
        private TextMesh anchorOriginLabel;
        private bool pveMode;
        private bool domainTransitioning;
        private int pveWave;
        private int pveKoCount;
        private float readyAtTime;
        private bool practicePrefsLoaded;
        private string practiceNoticeText = "";
        private Color practiceNoticeColor = PracticeStage.Cyan;
        private float practiceNoticeUntil = float.NegativeInfinity;

        // Pre-match configurable AI settings for offline Practice mode
        internal int practiceDummyHp = 4;
        internal PracticeDifficulty practiceDifficulty = PracticeDifficulty.Normal;
        internal int practiceExtraDistance;

        private int PlacedDummyCount => pveOpponents.Count;
        private bool HasSavedPracticeDummies => savedDummySpots.Count > 0;

        private string PracticeDifficultyName =>
            practiceDifficulty == PracticeDifficulty.Easy ? "简单"
            : practiceDifficulty == PracticeDifficulty.Hard ? "困难" : "普通";

        private string PracticeDifficultyDesc =>
            practiceDifficulty == PracticeDifficulty.Easy ? "慢速横移 · 3.4秒/发 · 慢速光球"
            : practiceDifficulty == PracticeDifficulty.Hard ? "敏捷闪避 · 1.6秒/发 · 高速光球"
            : "标准横移 · 2.4秒/发 · 中速光球";

        internal float CurrentDummyStrafeRange =>
            practiceDifficulty == PracticeDifficulty.Easy ? 0.42f
            : practiceDifficulty == PracticeDifficulty.Hard ? 1.05f : 0.72f;

        internal float CurrentDummyStrafeFreq =>
            practiceDifficulty == PracticeDifficulty.Easy ? 0.92f
            : practiceDifficulty == PracticeDifficulty.Hard ? 1.85f : 1.35f;

        internal float CurrentDummyAttackInterval =>
            practiceDifficulty == PracticeDifficulty.Easy ? 3.40f
            : practiceDifficulty == PracticeDifficulty.Hard ? 1.55f : 2.40f;

        internal float CurrentDummyAttackJitter =>
            practiceDifficulty == PracticeDifficulty.Easy ? 0.70f
            : practiceDifficulty == PracticeDifficulty.Hard ? 0.42f : 0.58f;

        internal float CurrentDummyTelegraphDuration =>
            practiceDifficulty == PracticeDifficulty.Easy ? 0.78f
            : practiceDifficulty == PracticeDifficulty.Hard ? 0.42f : 0.58f;

        internal float CurrentDummyOrbSpeed =>
            practiceDifficulty == PracticeDifficulty.Easy ? 3.6f
            : practiceDifficulty == PracticeDifficulty.Hard ? 6.2f : 4.8f;

        internal static bool IsPlacementSpotOverlapping(Vector3 spot, IReadOnlyList<Vector3> existing, float minDistance = 0.9f)
        {
            if (existing == null || existing.Count == 0 || minDistance <= 0f)
                return false;
            if (float.IsNaN(spot.x) || float.IsNaN(spot.z) || float.IsInfinity(spot.x) || float.IsInfinity(spot.z))
                return false;
            float minDistSq = minDistance * minDistance;
            for (int i = 0; i < existing.Count; i++)
            {
                Vector3 other = existing[i];
                if (float.IsNaN(other.x) || float.IsNaN(other.z) || float.IsInfinity(other.x) || float.IsInfinity(other.z))
                    continue;
                float dx = spot.x - other.x;
                float dz = spot.z - other.z;
                if (dx * dx + dz * dz < minDistSq)
                    return true;
            }
            return false;
        }

        private void LoadPracticePreferences()
        {
            int diff = Mathf.Clamp(PlayerPrefs.GetInt(PracticeDifficultyKey, (int)PracticeDifficulty.Normal),
                (int)PracticeDifficulty.Easy, (int)PracticeDifficulty.Hard);
            practiceDifficulty = (PracticeDifficulty)diff;
            practiceDummyHp = Mathf.Clamp(PlayerPrefs.GetInt(PracticeHealthKey, 4), MinDummyHp, MaxDummyHp);
            int offset = Mathf.Clamp(PlayerPrefs.GetInt(PracticeOffsetKey, 0), 0, 6);
            practiceExtraDistance = (offset / 2) * 2;
            practicePrefsLoaded = true;
        }

        private void SavePracticePreferences()
        {
            PlayerPrefs.SetInt(PracticeDifficultyKey, (int)practiceDifficulty);
            PlayerPrefs.SetInt(PracticeHealthKey, practiceDummyHp);
            PlayerPrefs.SetInt(PracticeOffsetKey, practiceExtraDistance);
            PlayerPrefs.Save();
        }

        private void ShowPracticePlacementNotice(string message, Color color, float duration = 2.8f)
        {
            practiceNoticeText = message;
            practiceNoticeColor = color;
            practiceNoticeUntil = stageTime + duration;
            if (practiceNoticeLabel)
            {
                practiceNoticeLabel.text = message;
                practiceNoticeLabel.color = color;
            }
            ShowCallout(message, color, duration);
        }

        private void EnsureHadoDomain()
        {
            if (pveSpaceRoot)
                return;

            // Lightweight floor-only court markers (never used in unbounded offline Practice)
            pveSpaceRoot = new GameObject("HADO MR Court Lines").transform;
            pveSpaceRoot.SetParent(stage.Root, false);
            stage.Shape(pveSpaceRoot, PrimitiveType.Cube, new Vector3(0f, 0.008f, 1.55f), new Vector3(5.8f, 0.012f, 0.06f), stage.VrAccent);
            stage.Shape(pveSpaceRoot, PrimitiveType.Cube, new Vector3(0f, 0.008f, -1.6f), new Vector3(5.8f, 0.012f, 0.045f), stage.ShieldEdge);
            stage.Shape(pveSpaceRoot, PrimitiveType.Cube, new Vector3(0f, 0.008f, 4.7f), new Vector3(5.8f, 0.012f, 0.045f), stage.PetalMat);
            pveSpaceRoot.gameObject.SetActive(false);
        }

        private void EnsurePlacementReticle()
        {
            if (placementReticle)
                return;

            // Clean floor target beacon (NO confusing full-size moving humanoid!)
            var holder = new GameObject("Practice Placement Reticle").transform;
            holder.SetParent(stage.Root, false);

            MeshRenderer outer = stage.HitRing(holder);
            outer.name = "Reticle Ring";
            outer.sharedMaterial = stage.ShieldEdge;
            outer.transform.localPosition = new Vector3(0f, 0.025f, 0f);
            outer.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            outer.transform.localScale = Vector3.one * 0.46f;
            placementReticleRing = outer.transform;

            // Floor crosshair ticks
            stage.Shape(holder, PrimitiveType.Cube, new Vector3(0f, 0.022f, 0f), new Vector3(0.54f, 0.01f, 0.026f), stage.VrAccent);
            stage.Shape(holder, PrimitiveType.Cube, new Vector3(0f, 0.022f, 0f), new Vector3(0.026f, 0.01f, 0.54f), stage.VrAccent);

            // Slender glowing vertical aim beacon (clearly a cursor, not a placed dummy)
            stage.Shape(holder, PrimitiveType.Cylinder, new Vector3(0f, 0.42f, 0f), new Vector3(0.032f, 0.42f, 0.032f), stage.ShieldSurface);
            stage.Shape(holder, PrimitiveType.Sphere, new Vector3(0f, 0.86f, 0f), Vector3.one * 0.11f, stage.VrAccent);

            placementReticleLabel = CreateWorldLabel(holder, $"落点预览\n按{PracticePlaceKey} 放置", new Vector3(0f, 1.12f, 0f), 0.115f, PracticeStage.Cyan);

            placementReticle = holder;
            placementReticle.gameObject.SetActive(false);

            // Subtle physical room anchor reference marker at stage.Root (0, 0, 0)
            var originHolder = new GameObject("Room Anchor Origin Beacon").transform;
            originHolder.SetParent(stage.Root, false);
            originHolder.localPosition = Vector3.zero;
            MeshRenderer originRing = stage.HitRing(originHolder);
            originRing.sharedMaterial = stage.ChargedHalo;
            originRing.transform.localPosition = new Vector3(0f, 0.018f, 0f);
            originRing.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            originRing.transform.localScale = Vector3.one * 0.28f;
            stage.Shape(originHolder, PrimitiveType.Cube, new Vector3(0f, 0.02f, 0f), new Vector3(0.24f, 0.01f, 0.02f), stage.ChargedPulse);
            stage.Shape(originHolder, PrimitiveType.Cube, new Vector3(0f, 0.02f, 0f), new Vector3(0.02f, 0.01f, 0.24f), stage.ChargedPulse);
            anchorOriginLabel = CreateWorldLabel(originHolder, "空间锚点基准", new Vector3(0f, 0.24f, 0f), 0.085f, PracticeStage.Gold);
            anchorOriginBeacon = originHolder;
            anchorOriginBeacon.gameObject.SetActive(false);
        }

        private void BeginPracticePlacement()
        {
            if (!practicePrefsLoaded)
                LoadPracticePreferences();

            ClearPveOpponents();
            pveMode = true;
            domainTransitioning = false;
            pveWave = 1;
            pveKoCount = 0;
            practiceNoticeUntil = float.NegativeInfinity;
            practiceNoticeText = "";

            // Unbounded transparent MR passthrough: no boundary walls or box
            if (pveSpaceRoot)
                pveSpaceRoot.gameObject.SetActive(false);
            probe.SetPassthrough(true);
            if (!isDesktop)
                view.backgroundColor = Color.clear;

            EnsurePlacementReticle();
            placementReticle.gameObject.SetActive(false);
            if (anchorOriginBeacon)
                anchorOriginBeacon.gameObject.SetActive(true);
            RefreshPracticeSetupPanel();
            ShowCallout(isDesktop ? "点击地面放置假人，按 B 开始训练" :
                $"请瞄准地面 · 按{PracticePlaceKey} 放置假人 (0/3) · 按{PracticeStartKey} 开始训练", PracticeStage.Cyan, 5.0f);
        }

        internal void AdjustPracticeDummyHp(int delta)
        {
            int next = Mathf.Clamp(practiceDummyHp + delta, MinDummyHp, MaxDummyHp);
            if (next == practiceDummyHp)
                return;
            practiceDummyHp = next;
            SavePracticePreferences();
            audioFx?.PlayDodge();
            SendHaptic(XRNode.RightHand, 0.30f, 0.04f);

            // Update any already-placed dummies in place with the new HP count
            if (flowState == FlowState.PracticeSetup && pveOpponents.Count > 0)
            {
                foreach (var opponent in pveOpponents)
                {
                    opponent.ResetHealth(practiceDummyHp, setupMode: true);
                    stage.UpdateLifeWings(opponent.LifeWings, opponent.PetalsLeft, 0, false, stageTime, true);
                }
            }

            RefreshPracticeSetupPanel();
            ShowCallout($"AI 假人血量已设为 {practiceDummyHp} 格", PracticeStage.Gold, 1.8f);
        }

        internal void SetPracticeDifficulty(PracticeDifficulty difficulty)
        {
            practiceDifficulty = difficulty;
            SavePracticePreferences();
            audioFx?.PlayDodge();
            SendHaptic(XRNode.RightHand, 0.32f, 0.05f);
            RefreshPracticeSetupPanel();
            ShowCallout($"AI 难度已切换：{PracticeDifficultyName}（{PracticeDifficultyDesc}）",
                difficulty == PracticeDifficulty.Hard ? PracticeStage.Crimson
                : difficulty == PracticeDifficulty.Easy ? PracticeStage.Cyan : PracticeStage.Gold,
                2.0f);
        }

        internal void CyclePracticeExtraDistance()
        {
            int normalized = Mathf.Clamp(practiceExtraDistance, 0, 6) / 2 * 2;
            practiceExtraDistance = (normalized + 2) % 8;
            SavePracticePreferences();
            audioFx?.PlayDodge();
            SendHaptic(XRNode.RightHand, 0.30f, 0.04f);
            RefreshPracticeSetupPanel();
            ShowCallout($"摆位加距已设为 +{practiceExtraDistance} 米", PracticeStage.Cyan, 1.8f);
        }

        private void ClearPlacedPracticeDummies()
        {
            if (pveOpponents.Count == 0)
            {
                ShowPracticePlacementNotice("当前尚未放置任何假人", PracticeStage.Amber, 1.6f);
                return;
            }
            for (int i = 0; i < pveOpponents.Count; i++)
                if (pveOpponents[i].Body) Destroy(pveOpponents[i].Body.gameObject);
            pveOpponents.Clear();
            audioFx?.PlayDodge();
            SendHaptic(XRNode.LeftHand, 0.30f, 0.05f);
            RefreshPracticeSetupPanel();
            ShowPracticePlacementNotice($"已清空全部假人 (0/3) · 按{PracticePlaceKey} 重新放置", PracticeStage.Amber, 2.5f);
        }

        private void RequestStartPracticeCombat()
        {
            if (flowState != FlowState.PracticeSetup)
                return;

            if (pveOpponents.Count == 0)
            {
                audioFx?.PlayDamaged();
                SendHaptic(XRNode.LeftHand, 0.45f, 0.08f);
                ShowPracticePlacementNotice($"请先瞄准地面，按{PracticePlaceKey} 放置至少 1 个假人！", PracticeStage.Crimson, 2.8f);
                return;
            }

            // Save exact anchor-relative floor spots for one-click retry from Summary
            savedDummySpots.Clear();
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                savedDummySpots.Add(pveOpponents[i].Home);
                pveOpponents[i].SetCombatLabel(i + 1, PracticeDifficultyName);
            }

            if (placementReticle)
                placementReticle.gameObject.SetActive(false);
            if (anchorOriginBeacon)
                anchorOriginBeacon.gameObject.SetActive(false);

            float firstInterval = CurrentDummyAttackInterval;
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                pveOpponents[i].SetTelegraph(false);
                pveOpponents[i].NextAttackAt = stageTime + CountdownDuration + 1.15f + i * (firstInterval * 0.35f);
            }

            Debug.Log($"[PicoArena] 明确开始单人训练: 假人={pveOpponents.Count}, 血量={practiceDummyHp}, 难度={PracticeDifficultyName}, 加距=+{practiceExtraDistance}m");
            BeginPracticeCombat();
        }

        private void UpdatePracticePlacement(float deltaTime, Ray aimRay, bool placePressed, bool startPressed, bool clearPressed = false)
        {
            EnsurePlacementReticle();

            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            bool hoveringUi = hoveredButton != null;
            if (isDesktop && practiceSetupRoot && practiceSetupRoot.gameObject.activeInHierarchy)
            {
                // The non-button parts of the panel must not place a dummy through it.
                Vector3 point = practiceSetupRoot.InverseTransformPoint(aimRay.origin);
                Vector3 direction = practiceSetupRoot.InverseTransformDirection(aimRay.direction);
                hoveringUi |= new Bounds(new Vector3(0, 1.38f, 0), new Vector3(2f, 2.5f, .18f))
                    .IntersectRay(new Ray(point, direction));
            }

            placementCheckSpots.Clear();
            for (int i = 0; i < pveOpponents.Count; i++)
                placementCheckSpots.Add(pveOpponents[i].Home);

            Vector3 spot = default;
            bool floorValid = !hoveringUi && TryProjectAimToFloor(aimRay, playerLocal, out spot);
            bool overlapping = floorValid && IsPlacementSpotOverlapping(spot, placementCheckSpots, MinPlacementSpacing);
            float aimDistance = floorValid
                ? Vector2.Distance(new Vector2(playerLocal.x, playerLocal.z), new Vector2(spot.x, spot.z))
                : 0f;

            // A successful placement leaves the pointer at the occupied spot.
            // Suppress the red preview over the dummy until the player aims elsewhere.
            bool showReticle = floorValid && !overlapping && PlacedDummyCount < MaxPracticeDummies;
            if (placementReticle.gameObject.activeSelf != showReticle)
                placementReticle.gameObject.SetActive(showReticle);

            if (anchorOriginBeacon && !anchorOriginBeacon.gameObject.activeSelf)
                anchorOriginBeacon.gameObject.SetActive(true);
            if (anchorOriginLabel)
            {
                anchorOriginLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                    anchorOriginLabel.transform.position - view.transform.position,
                    Vector3.up,
                    anchorOriginLabel.transform.rotation);
            }

            if (showReticle)
            {
                placementReticle.localPosition = spot;
                if (placementReticleRing)
                {
                    float pulse = 0.44f + Mathf.Sin(stageTime * 5.2f) * 0.04f;
                    placementReticleRing.localScale = Vector3.one * pulse;
                    placementReticleRing.localRotation = Quaternion.Euler(90f, stageTime * 90f, 0f);
                }
                if (placementReticleLabel)
                {
                    placementReticleLabel.text = $"落点 {aimDistance:0.0} 米 (+{practiceExtraDistance}米)\n"
                        + (isDesktop ? "左键 / X 放置" : $"按{PracticePlaceKey} 放置");
                    placementReticleLabel.color = PracticeStage.Cyan;
                    placementReticleLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                        placementReticleLabel.transform.position - view.transform.position,
                        Vector3.up,
                        placementReticleLabel.transform.rotation);
                }
            }

            if (practiceNoticeLabel && stageTime >= practiceNoticeUntil)
            {
                string statusText;
                Color statusColor;
                if (PlacedDummyCount >= MaxPracticeDummies)
                {
                    statusText = $"最多放置 3 个假人，按{PracticeStartKey} 开始";
                    statusColor = PracticeStage.Gold;
                }
                else if (overlapping)
                {
                    statusText = $"此处已有假人 · 换个位置或按{PracticeStartKey} 开始";
                    statusColor = PracticeStage.Amber;
                }
                else if (floorValid)
                {
                    statusText = $"当前落点：{aimDistance:0.0} 米 · 已放置 {PlacedDummyCount}/{MaxPracticeDummies}";
                    statusColor = PracticeStage.Cyan;
                }
                else
                {
                    statusText = $"{PracticeAimHint} · 按{PracticePlaceKey} 放置";
                    statusColor = PracticeStage.Amber;
                }
                if (practiceNoticeLabel.text != statusText)
                    practiceNoticeLabel.text = statusText;
                practiceNoticeLabel.color = statusColor;
            }

            // Placed dummies stay 100% LOCKED to their anchor-relative floor position (op.Home) — NEVER follow the player!
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                HadoOpponent op = pveOpponents[i];
                if (!op.Body)
                    continue;
                op.Body.localPosition = op.Home;
                Vector3 flatToPlayer = new Vector3(playerLocal.x - op.Home.x, 0f, playerLocal.z - op.Home.z);
                op.Body.localRotation = ArenaSpace.SafeLookRotation(flatToPlayer, Vector3.up, op.Body.localRotation);
                op.FaceStatus(view.transform.position);
                op.UpdateMotion(stageTime, 0f, stage, stageTime * 2f + op.Phase, 0f, 0f);
            }

            if (clearPressed)
                ClearPlacedPracticeDummies();

            if (placePressed && !hoveringUi)
            {
                if (PlacedDummyCount >= MaxPracticeDummies)
                {
                    audioFx?.PlayDamaged();
                    SendHaptic(XRNode.LeftHand, 0.35f, 0.06f);
                    ShowPracticePlacementNotice($"最多放置 3 个假人，按{PracticeStartKey} 开始", PracticeStage.Amber, 2.8f);
                }
                else if (!floorValid)
                {
                    audioFx?.PlayDamaged();
                    SendHaptic(XRNode.LeftHand, 0.35f, 0.06f);
                    ShowPracticePlacementNotice($"{PracticeAimHint}", PracticeStage.Amber, 2.4f);
                }
                else if (overlapping)
                {
                    audioFx?.PlayDamaged();
                    SendHaptic(XRNode.LeftHand, 0.45f, 0.08f);
                    ShowPracticePlacementNotice("与已有假人过近，请换个位置", PracticeStage.Crimson, 2.6f);
                }
                else
                {
                    SpawnPracticeDummy(spot, playerLocal);
                    placementReticle.gameObject.SetActive(false);
                    RelabelPracticeDummies();
                    audioFx?.PlayDodge();
                    ShowImpact(spot + Vector3.up * 0.25f, PracticeStage.Cyan, 1.25f);
                    SendHaptic(XRNode.LeftHand, 0.42f, 0.06f);
                    SendHaptic(XRNode.RightHand, 0.25f, 0.04f);
                    RefreshPracticeSetupPanel();

                    string msg = PlacedDummyCount >= MaxPracticeDummies
                        ? $"假人已锁定地面 ({PlacedDummyCount}/{MaxPracticeDummies}) · 按{PracticeStartKey} 开始训练"
                        : $"假人已锁定地面 ({PlacedDummyCount}/{MaxPracticeDummies}) · {PracticePlaceKey} 续放 · {PracticeStartKey} 开始";
                    ShowPracticePlacementNotice(msg, PracticeStage.Cyan, 3.0f);
                }
            }

            // ONLY explicit Right B starts combat (never X!)
            if (startPressed)
                RequestStartPracticeCombat();
        }

        private void RelabelPracticeDummies()
        {
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                HadoOpponent op = pveOpponents[i];
                if (op.Body)
                    op.Body.name = $"Practice Dummy {i + 1}";
                op.SetSetupLabel(i + 1);
            }
        }

        private void RetrySavedPracticeDummies()
        {
            if (!practicePrefsLoaded)
                LoadPracticePreferences();

            ClearPveOpponents();
            pveMode = true;
            domainTransitioning = false;
            pveWave = 1;
            pveKoCount = 0;

            if (pveSpaceRoot)
                pveSpaceRoot.gameObject.SetActive(false);
            probe.SetPassthrough(true);
            if (!isDesktop)
                view.backgroundColor = Color.clear;

            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            if (savedDummySpots.Count == 0)
            {
                Vector3 fwdLocal = stage.Root.InverseTransformDirection(view.transform.forward);
                Vector3 flatFwd = new Vector3(fwdLocal.x, 0f, fwdLocal.z);
                if (flatFwd.sqrMagnitude < 0.0001f)
                    flatFwd = Vector3.forward;
                flatFwd.Normalize();
                Vector3 defaultSpot = new Vector3(playerLocal.x, 0f, playerLocal.z) + flatFwd * (3.2f + practiceExtraDistance);
                savedDummySpots.Add(defaultSpot);
            }

            for (int i = 0; i < savedDummySpots.Count; i++)
                SpawnPracticeDummy(savedDummySpots[i], playerLocal);

            float firstInterval = CurrentDummyAttackInterval;
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                pveOpponents[i].SetTelegraph(false);
                pveOpponents[i].NextAttackAt = stageTime + CountdownDuration + 1.15f + i * (firstInterval * 0.35f);
                pveOpponents[i].SetCombatLabel(i + 1, PracticeDifficultyName);
            }

            BeginPracticeCombat();
        }

        private bool TryProjectAimToFloor(Ray aimRay, Vector3 playerLocal, out Vector3 spot)
        {
            spot = default;
            Vector3 localOrigin = stage.Root.InverseTransformPoint(aimRay.origin);
            Vector3 localDir = stage.Root.InverseTransformDirection(aimRay.direction);
            if (localDir.sqrMagnitude < 1e-6f)
                return false;
            localDir.Normalize();
            if (!ArenaSpace.ProjectPracticeFloor(new Ray(localOrigin, localDir), playerLocal, practiceExtraDistance, out spot))
                return false;

            float dx = spot.x - playerLocal.x;
            float dz = spot.z - playerLocal.z;
            float distSq = dx * dx + dz * dz;
            if (distSq < 0.64f || distSq > 484f)
                return false;

            spot.y = 0f;
            return true;
        }

        private void SpawnPracticeDummy(Vector3 floorLocalPos, Vector3 playerLocal)
        {
            floorLocalPos.y = 0f;
            int hp = Mathf.Clamp(practiceDummyHp, MinDummyHp, MaxDummyHp);
            Transform body = stage.CreatePracticeOpponentVisual(stage.Root, out MeshRenderer core, out Animation motion);
            int idx = pveOpponents.Count + 1;
            body.name = $"Practice Dummy {idx}";
            body.localPosition = floorLocalPos;

            // Collect body renderers BEFORE adding ground lock ring and head-over health bar
            Renderer[] allRenderers = body.GetComponentsInChildren<Renderer>(true);
            var flashList = new List<Renderer>(allRenderers.Length);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                Renderer r = allRenderers[i];
                if (!r || !r.enabled || r == core || r.name == "Ground Anchor" || r.name == "HandChargeOrb")
                    continue;
                if (r.GetComponent<TextMesh>() != null)
                    continue;
                if (r.transform.parent && r.transform.parent.name == "HandChargeOrb")
                    continue;
                flashList.Add(r);
            }

            // Distinct locked anchor base ring under placed dummy
            MeshRenderer lockRing = stage.HitRing(body);
            lockRing.name = "Ground Anchor";
            lockRing.sharedMaterial = stage.PetalMat;
            lockRing.transform.localPosition = new Vector3(0f, 0.018f, 0f);
            lockRing.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            lockRing.transform.localScale = Vector3.one * 0.50f;

            // Head-over status & HP bar (works cleanly for both FBX and procedural dummies)
            Transform statusRoot = new GameObject("Practice Dummy Health").transform;
            statusRoot.SetParent(body, false);
            statusRoot.localPosition = new Vector3(0f, 2.13f, 0f);
            statusRoot.localScale = Vector3.one * 1.8f;
            stage.TacticalPanel(statusRoot, Vector3.zero, new Vector3(0.64f, 0.22f, 0.024f), stage.PetalMat);
            stage.Shape(statusRoot, PrimitiveType.Cube, new Vector3(0f, -0.062f, -0.015f),
                new Vector3(DummyHealthBarWidth, 0.026f, 0.01f), stage.PracticeControl);
            Transform healthFill = stage.Shape(statusRoot, PrimitiveType.Cube, new Vector3(0f, -0.062f, -0.022f),
                new Vector3(DummyHealthBarWidth, 0.026f, 0.01f), stage.PetalMat).transform;
            TextMesh statusLabel = CreateWorldLabel(statusRoot, "", new Vector3(0f, 0.028f, -0.022f), 0.066f, PracticeStage.Gold);

            Vector3 toPlayer = new Vector3(playerLocal.x - floorLocalPos.x, 0f, playerLocal.z - floorLocalPos.z);
            if (toPlayer.sqrMagnitude < 0.0001f)
                toPlayer = Vector3.back;
            toPlayer.Normalize();

            Vector3 strafeAxis = Vector3.Cross(Vector3.up, toPlayer).normalized;
            if (strafeAxis.sqrMagnitude < 0.0001f)
                strafeAxis = Vector3.right;

            body.localRotation = ArenaSpace.SafeLookRotation(toPlayer, Vector3.up);

            float phase = pveOpponents.Count * 1.9f + UnityEngine.Random.Range(0f, 0.7f);
            float firstDelay = 1.6f + pveOpponents.Count * 0.75f;
            var opponent = new HadoOpponent(
                EnemyArchetype.Scout,
                body,
                core,
                motion,
                statusRoot,
                statusLabel,
                healthFill,
                idx,
                flashList.ToArray(),
                floorLocalPos,
                strafeAxis,
                phase,
                stageTime + firstDelay,
                DummyHitRadius,
                1f);
            opponent.LifeWings = stage.CreateLifeWings(body, true, MaxDummyHp, out _);
            opponent.ArmorPose = body.GetComponent<PrismArmorPose>();
            opponent.ResetHealth(hp, setupMode: flowState == FlowState.PracticeSetup);
            stage.UpdateLifeWings(opponent.LifeWings, hp, 0, false, stageTime, true);
            opponent.FaceStatus(view.transform.position);
            pveOpponents.Add(opponent);

            Debug.Log($"[PicoArena] 假人 #{idx} 锚定完成: fbx={(motion != null)}, anchorLocal={floorLocalPos}, worldPos={body.position}, headWorld={view.transform.position}, anchorWorld={stage.Root.position}");
        }

        private void UpdatePve(float deltaTime) => UpdatePracticeCombat(deltaTime);

        private void UpdatePracticeCombat(float deltaTime)
        {
            if (flowState != FlowState.Playing)
                return;

            float strafeRange = parryLesson == ParryLesson.Off ? CurrentDummyStrafeRange : 0f;
            float strafeFreq = CurrentDummyStrafeFreq;
            float telegraphDur = CurrentDummyTelegraphDuration;
            float attackInterval = CurrentDummyAttackInterval;
            float attackJitter = CurrentDummyAttackJitter;

            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            for (int i = pveOpponents.Count - 1; i >= 0; i--)
            {
                HadoOpponent op = pveOpponents[i];
                if (!op.Body)
                {
                    pveOpponents.RemoveAt(i);
                    continue;
                }

                float strafeAngle = stageTime * strafeFreq + op.Phase;
                float strafeOffset = Mathf.Sin(strafeAngle) * strafeRange;
                float lateralSpeed = Mathf.Abs(Mathf.Cos(strafeAngle) * strafeFreq * strafeRange);
                float bobY = Mathf.Abs(Mathf.Sin(stageTime * (strafeFreq * 2f) + op.Phase)) * 0.032f;

                Vector3 recoilOffset = Vector3.zero;
                float recoilT = 0f;
                if (stageTime < op.HitRecoilUntil)
                {
                    recoilT = Mathf.Clamp01((op.HitRecoilUntil - stageTime) / Mathf.Max(0.01f, op.HitRecoilDuration));
                    recoilOffset = op.HitKnockbackDir * (recoilT * recoilT * 0.22f * op.HitRecoilStrength);
                    recoilOffset.y = 0f;
                    op.Body.localScale = new Vector3(
                        1f + recoilT * 0.12f * op.HitRecoilStrength,
                        1f - recoilT * 0.10f * op.HitRecoilStrength,
                        1f + recoilT * 0.12f * op.HitRecoilStrength) * op.BaseScale;
                }
                else if (op.Body.localScale != Vector3.one * op.BaseScale)
                {
                    op.Body.localScale = Vector3.one * op.BaseScale;
                }

                if (op.FlashActive && stageTime >= op.HitFlashUntil)
                    op.RestoreFlash();

                // Always anchored around op.Home in stage.Root (Spatial Anchor local space)
                op.Body.localPosition = op.Home + op.StrafeAxis * strafeOffset + Vector3.up * bobY + recoilOffset;

                Vector3 flatToPlayer = new Vector3(playerLocal.x - op.Body.localPosition.x, 0f, playerLocal.z - op.Body.localPosition.z);
                op.Body.localRotation = ArenaSpace.SafeLookRotation(flatToPlayer, Vector3.up, op.Body.localRotation);
                if (recoilT > 0f)
                    op.Body.Rotate(-recoilT * 14f * op.HitRecoilStrength, 0f, 0f, Space.Self);

                op.FaceStatus(view.transform.position);
                if (op.ArmorPose)
                    op.ArmorPose.Pose(Mathf.Cos(strafeAngle) * Mathf.Min(12f, strafeFreq * strafeRange * 9f), recoilT);
                if (op.PetalsLeft == 1)
                    stage.UpdateLifeWings(op.LifeWings, 1, 1, false, stageTime, true);

                float chargeRatio = 0f;
                if (op.Telegraphing)
                {
                    chargeRatio = Mathf.Clamp01(1f - (op.FireAt - stageTime) / Mathf.Max(0.05f, telegraphDur));
                    float pulse = 1f + Mathf.Sin(stageTime * 32f) * 0.20f;
                    if (op.Core)
                        op.Core.transform.localScale = new Vector3(0.19f, 0.19f, 0.11f) * pulse;
                    if (stageTime >= op.FireAt)
                    {
                        op.SetTelegraph(false);
                        chargeRatio = 0f;
                        op.ShootRecoilUntil = stageTime + 0.22f;
                        if (op.Core)
                        {
                            op.Core.transform.localScale = new Vector3(0.17f, 0.17f, 0.10f);
                            op.Core.sharedMaterial = stage.EnemyOrb;
                        }
                        op.PlayAttack(stageTime);
                        FireOpponentAttack(op, playerLocal);
                        op.NextAttackAt = stageTime + attackInterval + UnityEngine.Random.Range(0f, attackJitter);
                    }
                }
                else if (stageTime >= op.NextAttackAt && (parryLesson == ParryLesson.Off || enemyShots.Count == 0))
                {
                    op.SetTelegraph(true);
                    op.FireAt = stageTime + telegraphDur;
                    if (op.Core)
                        op.Core.sharedMaterial = stage.EnemyOrb;
                    audioFx?.PlayEnemyFire();
                }

                float shootRecoil = stageTime < op.ShootRecoilUntil
                    ? Mathf.Clamp01((op.ShootRecoilUntil - stageTime) / 0.22f)
                    : 0f;
                op.UpdateMotion(stageTime, lateralSpeed, stage, stageTime * 6.5f + op.Phase, shootRecoil, chargeRatio);
            }
        }

        private enum ParryLesson { Off, Block, Reflect }
        private ParryLesson parryLesson;
        private string LessonStep => parryLesson == ParryLesson.Block ? "① 格挡 → ② 弹反" : "① 已格挡 → ② 弹反";
        private string LessonHint => parryLesson == ParryLesson.Reflect
            ? "松开盾，等下一球靠近再举盾"
            : isDesktop ? "按住右键格挡；球靠近时按下可直接弹反" : "按住左扳机举盾；球靠近时举盾可直接弹反";

        private void FireOpponentAttack(HadoOpponent op, Vector3 playerLocal)
        {
            Vector3 origin = (op.Motion != null && op.Core)
                ? stage.Root.InverseTransformPoint(op.Core.transform.position)
                : stage.Root.InverseTransformPoint(stage.GetHumanoidHandWorldPosition(op.Body));
            Vector3 diff = playerLocal - Vector3.up * 0.08f - origin;
            float dist = diff.magnitude;
            Vector3 toPlayer = dist > 1e-4f ? (diff / dist) : Vector3.back;
            float speed = CurrentDummyOrbSpeed;
            if (parryLesson != ParryLesson.Off)
            {
                speed = 2.3f;
                ShowCallout(LessonHint, PracticeStage.ShieldBlue, 2.2f);
            }
            float lifetime = Mathf.Max(3.2f, dist / Mathf.Max(1f, speed) + 0.45f);
            SpawnEnemyOrbDir(origin, toPlayer, speed, lifetime: lifetime);
        }

        private void SpawnEnemyOrbDir(Vector3 localOrigin, Vector3 dir, float speed, float scaleMultiplier = 1f, bool heavy = false, float lifetime = 3.2f)
        {
            GameObject orb = stage.CreateIncomingOrb(localOrigin, dir, EnemyOrbRadius * 2f * scaleMultiplier, heavy);
            enemyShots.Add(new EnemyShot(orb.transform, dir, speed, lifetime: lifetime));
        }

        private bool HasEnragedBoss() => false;

        private void PollPveToggle(InputDevice left, InputDevice right) { }

        private void BeginDomainToggle() { }

        private void SpawnCampaignWave()
        {
            if (pveOpponents.Count > 0)
                return;
            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            SpawnPracticeDummy(new Vector3(0f, 0f, 3.2f), playerLocal);
        }

        private bool TryHitPveDrone(Ray ray, float travel, Pulse pulse, out float hitDistance)
        {
            hitDistance = travel;
            if (!pveMode || pveOpponents.Count == 0)
                return false;

            int bestIdx = -1;
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                HadoOpponent op = pveOpponents[i];
                if (!op.Body || pulse.HasHit(op))
                    continue;
                Vector3 bodyCenter = op.Body.localPosition + Vector3.up * DummyHitHeight;
                if (ArenaSpace.Intersect(ray, bodyCenter, op.HitRadius + pulse.Radius, hitDistance, out float dist))
                {
                    hitDistance = dist;
                    bestIdx = i;
                }
            }
            if (bestIdx < 0)
                return false;

            HadoOpponent target = pveOpponents[bestIdx];
            pulse.MarkHit(target);
            Vector3 impactPos = ray.GetPoint(hitDistance);

            int dmg = CurrentHitDamage(pulse.Charged);
            int previousLife = target.PetalsLeft;
            target.PetalsLeft = Mathf.Max(0, previousLife - dmg);
            stage.UpdateLifeWings(target.LifeWings, target.PetalsLeft, previousLife, true, stageTime, true);
            target.UpdateCombatStatus();
            hits++;
            chain = ActiveChain + 1;
            if (chain > maxChain) maxChain = chain;
            lastHit = stageTime;
            lastImpact = impactPos;
            AddUlt(pulse.Charged ? 22f : 14f);

            if (target.PetalsLeft <= 0)
            {
                pveKoCount++;
                int gained = IsOverdrive ? 600 : 300;
                score += gained;
                lastPopupText = $"击倒! +{gained}";
                lastPopupColor = PracticeStage.Burst;
                SpawnPopup3D(lastPopupText, PracticeStage.Burst, impactPos);
                ShowImpact(impactPos, PracticeStage.Crimson, 1.95f, enemyAccent: true);
                ShowImpact(target.Body.localPosition + Vector3.up * 0.9f, PracticeStage.Burst, 1.35f, enemyAccent: true);
                audioFx?.PlayBlast();
                SendHaptic(XRNode.RightHand, 0.95f, 0.18f);
                Destroy(target.Body.gameObject);
                pveOpponents.RemoveAt(bestIdx);

                if (pveOpponents.Count == 0 && flowState == FlowState.Playing)
                    EnterSummary(true, "全部假人已清除！");
            }
            else
            {
                float recoilDur = pulse.Charged ? 0.21f : 0.14f;
                float recoilPower = pulse.Charged ? 1.35f : 0.90f;
                target.ApplyHitRecoil(stageTime, pulse.Direction, recoilDur, recoilPower, 0.095f);
                target.PlayHit(stageTime);

                int gained = (pulse.Charged ? 150 : 75) * (IsOverdrive ? 2 : 1);
                score += gained;
                lastPopupText = $"破甲 +{gained}";
                lastPopupColor = PracticeStage.Amber;
                SpawnPopup3D($"+{gained}", PracticeStage.Amber, impactPos);
                ShowImpact(impactPos, PracticeStage.Crimson, pulse.Charged ? 1.45f : 1.05f, enemyAccent: true);
                audioFx?.PlayHit(chain);
                SendHaptic(XRNode.RightHand, pulse.Charged ? 0.65f : 0.4f, 0.07f);
            }
            return true;
        }

        private void ClearPveOpponents()
        {
            parryLesson = ParryLesson.Off;
            foreach (HadoOpponent op in pveOpponents)
                if (op.Body) Destroy(op.Body.gameObject);
            pveOpponents.Clear();
            if (placementReticle)
                placementReticle.gameObject.SetActive(false);
            if (anchorOriginBeacon)
                anchorOriginBeacon.gameObject.SetActive(false);
        }

        private sealed class HadoOpponent
        {
            internal readonly EnemyArchetype Kind;
            internal readonly Transform Body;
            internal readonly MeshRenderer Core;
            internal readonly Animation Motion;
            private readonly RiftRunnerSuit presentation;
            internal readonly Transform StatusRoot;
            internal readonly TextMesh StatusLabel;
            internal readonly Transform HealthFill;
            internal readonly Renderer[] FlashRenderers;
            private static readonly int HitFlashId = Shader.PropertyToID("_HitFlash");
            private readonly MaterialPropertyBlock hitFlashProperties = new MaterialPropertyBlock();
            internal readonly Vector3 Home;
            internal readonly Vector3 StrafeAxis;
            internal readonly float Phase;
            internal readonly float HitRadius;
            internal readonly float BaseScale;
            private readonly bool hideCoreWhenIdle;
            private readonly string idleClip;
            private readonly string walkClip;
            private readonly string attackClip;
            private readonly string hitClip;
            private float oneShotUntil;
            private string activeLoopClip;
            internal GameObject[] LifeWings;
            internal PrismArmorPose ArmorPose;
            internal int Number;
            internal int MaxHealth;
            internal int PetalsLeft;
            internal float NextAttackAt;
            internal bool Telegraphing;
            internal float FireAt;
            internal float ShootRecoilUntil;
            internal float HitRecoilUntil;
            internal float HitRecoilDuration;
            internal float HitRecoilStrength;
            internal Vector3 HitKnockbackDir;
            internal float HitFlashUntil;
            internal bool FlashActive;

            internal HadoOpponent(EnemyArchetype kind, Transform body, MeshRenderer core, Animation motion,
                Transform statusRoot, TextMesh statusLabel, Transform healthFill, int number,
                Renderer[] flashRenderers, Vector3 home, Vector3 strafeAxis, float phase,
                float firstAttack, float hitRadius, float baseScale)
            {
                Kind = kind;
                Body = body;
                Core = core;
                Motion = motion;
                presentation = body.GetComponentInChildren<RiftRunnerSuit>();
                hideCoreWhenIdle = motion != null;
                StatusRoot = statusRoot;
                StatusLabel = statusLabel;
                HealthFill = healthFill;
                Number = number;
                FlashRenderers = flashRenderers;
                Home = home;
                StrafeAxis = strafeAxis;
                Phase = phase;
                NextAttackAt = firstAttack;
                HitRadius = hitRadius;
                BaseScale = baseScale;

                if (motion)
                {
                    foreach (AnimationState clip in motion)
                    {
                        if (string.IsNullOrEmpty(clip.name))
                            continue;
                        if (clip.name.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (string.IsNullOrEmpty(idleClip) || clip.name.IndexOf("Robot_Idle", StringComparison.OrdinalIgnoreCase) >= 0)
                                idleClip = clip.name;
                            clip.wrapMode = WrapMode.Loop;
                        }
                        else if (clip.name.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0
                            && clip.name.IndexOf("Jump", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            walkClip = clip.name;
                            clip.wrapMode = WrapMode.Loop;
                        }
                        else if (clip.name.IndexOf("Punch", StringComparison.OrdinalIgnoreCase) >= 0
                            || clip.name.IndexOf("Attack", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            attackClip = clip.name;
                            clip.wrapMode = WrapMode.Once;
                        }
                        else if (clip.name.IndexOf("Hit", StringComparison.OrdinalIgnoreCase) >= 0
                            || clip.name.IndexOf("Robot_No", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            if (string.IsNullOrEmpty(hitClip) || clip.name.IndexOf("Hit", StringComparison.OrdinalIgnoreCase) >= 0)
                                hitClip = clip.name;
                            clip.wrapMode = WrapMode.Once;
                        }
                    }
                    if (!string.IsNullOrEmpty(idleClip))
                    {
                        motion.Play(idleClip);
                        activeLoopClip = idleClip;
                    }
                }
                if (Core && hideCoreWhenIdle)
                    Core.gameObject.SetActive(false);
            }

            internal void ResetHealth(int hp, bool setupMode)
            {
                MaxHealth = Mathf.Max(1, hp);
                PetalsLeft = MaxHealth;
                if (setupMode)
                    SetSetupLabel(Number);
                else
                    UpdateCombatStatus();
            }

            internal void SetSetupLabel(int index)
            {
                Number = index;
                if (StatusLabel)
                {
                    StatusLabel.text = $"假人 #{Number}（已锁定位置）\n血量 {PetalsLeft}/{MaxHealth}";
                    StatusLabel.color = PracticeStage.Gold;
                }
                UpdateHealthBar();
            }

            internal void SetCombatLabel(int index, string difficultyName)
            {
                Number = index;
                if (StatusLabel)
                {
                    StatusLabel.text = $"假人 #{Number} · {difficultyName}\n血量 {PetalsLeft}/{MaxHealth}";
                    StatusLabel.color = Color.white;
                }
                UpdateHealthBar();
            }

            internal void UpdateCombatStatus()
            {
                if (StatusLabel)
                {
                    StatusLabel.text = Telegraphing
                        ? $"蓄力中！ {PetalsLeft}/{MaxHealth}"
                        : $"假人 #{Number} · 血量 {PetalsLeft}/{MaxHealth}";
                    StatusLabel.color = Telegraphing ? PracticeStage.Gold : Color.white;
                }
                UpdateHealthBar();
            }

            internal void SetTelegraph(bool active)
            {
                Telegraphing = active;
                if (Core && hideCoreWhenIdle)
                    Core.gameObject.SetActive(active);
                UpdateCombatStatus();
            }

            internal void FaceStatus(Vector3 viewerWorldPos)
            {
                if (!StatusRoot)
                    return;
                StatusRoot.rotation = ArenaSpace.SafeLookRotation(
                    StatusRoot.position - viewerWorldPos,
                    Vector3.up,
                    StatusRoot.rotation);
            }

            internal void UpdateMotion(float now, float moveSpeed, PracticeStage stageRef, float stridePhase, float shootRecoil, float chargeRatio)
            {
                if (presentation) presentation.SetCharge(chargeRatio);
                if (Motion)
                {
                    if (now >= oneShotUntil)
                    {
                        string desired = (moveSpeed > 0.25f && !string.IsNullOrEmpty(walkClip)) ? walkClip : idleClip;
                        if (!string.IsNullOrEmpty(desired) && (activeLoopClip != desired || !Motion.isPlaying))
                        {
                            Motion.CrossFade(desired, 0.14f);
                            activeLoopClip = desired;
                        }
                    }
                    return;
                }
                stageRef?.AnimateHumanoid(Body, stridePhase, moveSpeed, 1f, shootRecoil, chargeRatio);
            }

            internal void PlayAttack(float now)
            {
                if (!Motion || string.IsNullOrEmpty(attackClip))
                    return;
                Motion.CrossFade(attackClip, 0.07f);
                oneShotUntil = now + 0.45f;
                activeLoopClip = null;
                if (!string.IsNullOrEmpty(idleClip))
                    Motion.CrossFadeQueued(idleClip, 0.11f, QueueMode.CompleteOthers);
            }

            internal void PlayHit(float now)
            {
                if (!Motion || string.IsNullOrEmpty(hitClip))
                    return;
                Motion.CrossFade(hitClip, 0.05f);
                oneShotUntil = now + 0.30f;
                activeLoopClip = null;
                if (!string.IsNullOrEmpty(idleClip))
                    Motion.CrossFadeQueued(idleClip, 0.12f, QueueMode.CompleteOthers);
            }

            internal void ApplyHitRecoil(float now, Vector3 hitDir, float recoilDuration, float recoilStrength, float flashDuration)
            {
                HitRecoilDuration = recoilDuration;
                HitRecoilUntil = now + recoilDuration;
                HitRecoilStrength = recoilStrength;
                HitKnockbackDir = hitDir.sqrMagnitude > 0.001f ? hitDir.normalized : Vector3.forward;
                HitFlashUntil = now + flashDuration;
                FlashActive = true;
                SetArmorFlash(0.18f);
            }

            internal void RestoreFlash()
            {
                FlashActive = false;
                SetArmorFlash(0f);
            }

            private void SetArmorFlash(float strength)
            {
                foreach (Renderer renderer in FlashRenderers)
                {
                    if (!renderer)
                        continue;
                    renderer.GetPropertyBlock(hitFlashProperties);
                    hitFlashProperties.SetFloat(HitFlashId, strength);
                    renderer.SetPropertyBlock(hitFlashProperties);
                }
            }

            private void UpdateHealthBar()
            {
                if (!HealthFill || MaxHealth <= 0)
                    return;
                float ratio = Mathf.Clamp01((float)PetalsLeft / MaxHealth);
                float width = DummyHealthBarWidth * ratio;
                HealthFill.localScale = new Vector3(Mathf.Max(0.001f, width), 0.026f, 0.01f);
                HealthFill.localPosition = new Vector3((width - DummyHealthBarWidth) * 0.5f, -0.062f, -0.022f);
            }
        }
    }
}
