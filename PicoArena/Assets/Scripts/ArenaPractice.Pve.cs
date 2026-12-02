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

        private readonly List<HadoOpponent> pveOpponents = new List<HadoOpponent>();
        private readonly List<Vector3> savedDummySpots = new List<Vector3>();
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

        // Pre-match configurable AI settings for offline Practice mode
        internal int practiceDummyHp = 4;
        internal PracticeDifficulty practiceDifficulty = PracticeDifficulty.Normal;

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

            placementReticleLabel = CreateWorldLabel(holder, "落点预览\n按左手 X 放置", new Vector3(0f, 1.12f, 0f), 0.115f, PracticeStage.Cyan);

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
            ClearPveOpponents();
            pveMode = true;
            domainTransitioning = false;
            pveWave = 1;
            pveKoCount = 0;

            // Unbounded transparent MR passthrough: no boundary walls or box
            if (pveSpaceRoot)
                pveSpaceRoot.gameObject.SetActive(false);
            probe.SetPassthrough(true);
            if (!isDesktop)
                view.backgroundColor = Color.clear;

            EnsurePlacementReticle();
            placementReticle.gameObject.SetActive(true);
            if (anchorOriginBeacon)
                anchorOriginBeacon.gameObject.SetActive(true);
            RefreshPracticeSetupPanel();
            ShowCallout("请瞄准地面 · 按左手 X 放置假人 (0/3) · 按右手 B 开始训练", PracticeStage.Cyan, 5.0f);
        }

        internal void AdjustPracticeDummyHp(int delta)
        {
            int next = Mathf.Clamp(practiceDummyHp + delta, MinDummyHp, MaxDummyHp);
            if (next == practiceDummyHp)
                return;
            practiceDummyHp = next;
            audioFx?.PlayDodge();
            SendHaptic(XRNode.RightHand, 0.30f, 0.04f);

            // Rebuild any already-placed dummies in place with the updated petal HP count!
            if (flowState == FlowState.PracticeSetup && pveOpponents.Count > 0)
            {
                Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
                var existingSpots = new List<Vector3>(pveOpponents.Count);
                for (int i = 0; i < pveOpponents.Count; i++)
                {
                    existingSpots.Add(pveOpponents[i].Home);
                    if (pveOpponents[i].Body)
                        Destroy(pveOpponents[i].Body.gameObject);
                }
                pveOpponents.Clear();
                for (int i = 0; i < existingSpots.Count; i++)
                    SpawnPracticeDummy(existingSpots[i], playerLocal);
            }

            RefreshPracticeSetupPanel();
            ShowCallout($"AI 假人血量已设为 {practiceDummyHp} 格", PracticeStage.Gold, 1.8f);
        }

        internal void SetPracticeDifficulty(PracticeDifficulty difficulty)
        {
            practiceDifficulty = difficulty;
            audioFx?.PlayDodge();
            SendHaptic(XRNode.RightHand, 0.32f, 0.05f);
            RefreshPracticeSetupPanel();
            ShowCallout($"AI 难度已切换：{PracticeDifficultyName}（{PracticeDifficultyDesc}）",
                difficulty == PracticeDifficulty.Hard ? PracticeStage.Crimson
                : difficulty == PracticeDifficulty.Easy ? PracticeStage.Cyan : PracticeStage.Gold,
                2.0f);
        }

        private void ClearPlacedPracticeDummies()
        {
            if (pveOpponents.Count == 0)
            {
                ShowCallout("当前尚未放置任何假人", PracticeStage.Amber, 1.6f);
                return;
            }
            for (int i = 0; i < pveOpponents.Count; i++)
                if (pveOpponents[i].Body) Destroy(pveOpponents[i].Body.gameObject);
            pveOpponents.Clear();
            audioFx?.PlayDodge();
            SendHaptic(XRNode.LeftHand, 0.30f, 0.05f);
            RefreshPracticeSetupPanel();
            ShowCallout("已清空全部假人 (0/3) · 按左手 X 重新放置", PracticeStage.Amber, 2.5f);
        }

        private void RequestStartPracticeCombat()
        {
            if (flowState != FlowState.PracticeSetup)
                return;

            if (pveOpponents.Count == 0)
            {
                audioFx?.PlayDamaged();
                SendHaptic(XRNode.LeftHand, 0.45f, 0.08f);
                ShowCallout("请先瞄准地面，按左手 X 放置至少 1 个假人！", PracticeStage.Crimson, 2.8f);
                return;
            }

            // Save exact anchor-relative floor spots for one-click retry from Summary
            savedDummySpots.Clear();
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                savedDummySpots.Add(pveOpponents[i].Home);
                if (pveOpponents[i].StatusLabel)
                    pveOpponents[i].StatusLabel.text = $"假人 #{i + 1} · {PracticeDifficultyName}";
            }

            if (placementReticle)
                placementReticle.gameObject.SetActive(false);
            if (anchorOriginBeacon)
                anchorOriginBeacon.gameObject.SetActive(false);

            float firstInterval = CurrentDummyAttackInterval;
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                pveOpponents[i].Telegraphing = false;
                pveOpponents[i].NextAttackAt = stageTime + CountdownDuration + 1.15f + i * (firstInterval * 0.35f);
            }

            Debug.Log($"[PicoArena] 明确开始单人训练: 假人={pveOpponents.Count}, 血量={practiceDummyHp}, 难度={PracticeDifficultyName}");
            BeginPracticeCombat();
        }

        private void UpdatePracticePlacement(float deltaTime, Ray aimRay, bool placePressed, bool startPressed, bool clearPressed = false)
        {
            EnsurePlacementReticle();

            Vector3 playerLocal = stage.Root.InverseTransformPoint(view.transform.position);
            bool hoveringUi = hoveredButton != null;

            if (placementReticle.gameObject.activeSelf == hoveringUi)
                placementReticle.gameObject.SetActive(!hoveringUi);

            if (anchorOriginBeacon && !anchorOriginBeacon.gameObject.activeSelf)
                anchorOriginBeacon.gameObject.SetActive(true);
            if (anchorOriginLabel)
            {
                anchorOriginLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                    anchorOriginLabel.transform.position - view.transform.position,
                    Vector3.up,
                    anchorOriginLabel.transform.rotation);
            }

            Vector3 spot = ProjectAimToFloor(aimRay, playerLocal);
            if (!hoveringUi)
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
                    placementReticleLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                        placementReticleLabel.transform.position - view.transform.position,
                        Vector3.up,
                        placementReticleLabel.transform.rotation);
                }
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
                if (op.PetalRing)
                    op.PetalRing.localRotation = Quaternion.Euler(0f, 0f, stageTime * 55f);
                if (op.StatusLabel)
                {
                    op.StatusLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                        op.StatusLabel.transform.position - view.transform.position,
                        Vector3.up,
                        op.StatusLabel.transform.rotation);
                }
                stage.AnimateHumanoid(op.Body, stageTime * 2f + op.Phase, 0f, 1f, 0f, 0f);
            }

            if (clearPressed)
                ClearPlacedPracticeDummies();

            if (placePressed && !hoveringUi)
            {
                bool replaced = false;
                if (pveOpponents.Count >= MaxPracticeDummies)
                {
                    if (pveOpponents[0].Body)
                        Destroy(pveOpponents[0].Body.gameObject);
                    pveOpponents.RemoveAt(0);
                    replaced = true;
                }

                SpawnPracticeDummy(spot, playerLocal);
                RelabelPracticeDummies();
                audioFx?.PlayDodge();
                ShowImpact(spot + Vector3.up * 0.25f, PracticeStage.Cyan, 1.25f);
                SendHaptic(XRNode.LeftHand, 0.42f, 0.06f);
                SendHaptic(XRNode.RightHand, 0.25f, 0.04f);
                RefreshPracticeSetupPanel();

                string msg = replaced
                    ? $"已达上限({pveOpponents.Count}/{MaxPracticeDummies})，已替换最早假人 · 按右手 B 开始训练"
                    : $"假人已锁定地面 ({pveOpponents.Count}/{MaxPracticeDummies}) · 左手 X 续放 · 右手 B 开始";
                ShowCallout(msg, replaced ? PracticeStage.Gold : PracticeStage.Cyan, 3.0f);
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
                if (op.StatusLabel)
                    op.StatusLabel.text = $"假人 #{i + 1}（已锁定位置）\n血量 {op.PetalsLeft} 格";
            }
        }

        private void RetrySavedPracticeDummies()
        {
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
                Vector3 defaultSpot = new Vector3(playerLocal.x, 0f, playerLocal.z) + flatFwd * 3.2f;
                savedDummySpots.Add(defaultSpot);
            }

            for (int i = 0; i < savedDummySpots.Count; i++)
                SpawnPracticeDummy(savedDummySpots[i], playerLocal);

            float firstInterval = CurrentDummyAttackInterval;
            for (int i = 0; i < pveOpponents.Count; i++)
            {
                pveOpponents[i].Telegraphing = false;
                pveOpponents[i].NextAttackAt = stageTime + CountdownDuration + 1.15f + i * (firstInterval * 0.35f);
                if (pveOpponents[i].StatusLabel)
                    pveOpponents[i].StatusLabel.text = $"假人 #{i + 1} · {PracticeDifficultyName}";
            }

            BeginPracticeCombat();
        }

        private Vector3 ProjectAimToFloor(Ray aimRay, Vector3 playerLocal)
        {
            Vector3 localOrigin = stage.Root.InverseTransformPoint(aimRay.origin);
            Vector3 localDir = stage.Root.InverseTransformDirection(aimRay.direction).normalized;

            Vector3 spot;
            if (localDir.y < -0.02f)
            {
                float t = -localOrigin.y / localDir.y;
                spot = localOrigin + localDir * Mathf.Max(0.5f, t);
            }
            else
            {
                Vector3 flatDir = new Vector3(localDir.x, 0f, localDir.z);
                if (flatDir.sqrMagnitude < 0.0001f)
                    flatDir = Vector3.forward;
                flatDir.Normalize();
                spot = new Vector3(playerLocal.x, 0f, playerLocal.z) + flatDir * 3.2f;
            }

            Vector3 deltaXZ = new Vector3(spot.x - playerLocal.x, 0f, spot.z - playerLocal.z);
            float dist = deltaXZ.magnitude;
            if (dist < 0.001f)
            {
                deltaXZ = Vector3.forward;
                dist = 1f;
            }
            float clamped = Mathf.Clamp(dist, 1.5f, 7.5f);
            Vector3 result = new Vector3(playerLocal.x, 0f, playerLocal.z) + (deltaXZ / dist) * clamped;
            result.y = 0f;
            return result;
        }

        private void SpawnPracticeDummy(Vector3 floorLocalPos, Vector3 playerLocal)
        {
            floorLocalPos.y = 0f;
            int hp = Mathf.Clamp(practiceDummyHp, MinDummyHp, MaxDummyHp);
            Transform body = stage.CreateHumanoidVisual(stage.Root, true, hp,
                out MeshRenderer core, out Transform petalRing, out GameObject[] petals);
            int idx = pveOpponents.Count + 1;
            body.name = $"Practice Dummy {idx}";
            body.localPosition = floorLocalPos;

            // Distinct locked anchor base ring under placed dummy
            MeshRenderer lockRing = stage.HitRing(body);
            lockRing.name = "Ground Anchor";
            lockRing.sharedMaterial = stage.PetalMat;
            lockRing.transform.localPosition = new Vector3(0f, 0.018f, 0f);
            lockRing.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            lockRing.transform.localScale = Vector3.one * 0.50f;

            TextMesh statusLabel = CreateWorldLabel(body, $"假人 #{idx}（已锁定位置）\n血量 {hp} 格",
                new Vector3(0f, 2.02f, 0f), 0.095f, PracticeStage.Gold);

            Vector3 toPlayer = new Vector3(playerLocal.x - floorLocalPos.x, 0f, playerLocal.z - floorLocalPos.z);
            if (toPlayer.sqrMagnitude < 0.0001f)
                toPlayer = Vector3.back;
            toPlayer.Normalize();

            Vector3 strafeAxis = Vector3.Cross(Vector3.up, toPlayer).normalized;
            if (strafeAxis.sqrMagnitude < 0.0001f)
                strafeAxis = Vector3.right;

            body.localRotation = ArenaSpace.SafeLookRotation(toPlayer, Vector3.up);

            MeshRenderer[] allRenderers = body.GetComponentsInChildren<MeshRenderer>(true);
            var flashList = new List<MeshRenderer>(allRenderers.Length);
            for (int i = 0; i < allRenderers.Length; i++)
            {
                MeshRenderer r = allRenderers[i];
                if (!r || r == core || r.transform.IsChildOf(petalRing) || r.name == "Ground Anchor" || r.name == "HandChargeOrb")
                    continue;
                if (r.GetComponent<TextMesh>() != null)
                    continue;
                if (r.transform.parent && r.transform.parent.name == "HandChargeOrb")
                    continue;
                flashList.Add(r);
            }

            float phase = pveOpponents.Count * 1.9f + Random.Range(0f, 0.7f);
            float firstDelay = 1.6f + pveOpponents.Count * 0.75f;
            pveOpponents.Add(new HadoOpponent(
                EnemyArchetype.Scout,
                body,
                core,
                petalRing,
                petals,
                flashList.ToArray(),
                null,
                statusLabel,
                floorLocalPos,
                strafeAxis,
                phase,
                stageTime + firstDelay,
                DummyHitRadius,
                0,
                1f));

            Debug.Log($"[PicoArena] 假人 #{idx} 锚定完成: anchorLocal={floorLocalPos}, worldPos={body.position}, headWorld={view.transform.position}, anchorWorld={stage.Root.position}");
        }

        private void UpdatePve(float deltaTime) => UpdatePracticeCombat(deltaTime);

        private void UpdatePracticeCombat(float deltaTime)
        {
            if (flowState != FlowState.Playing)
                return;

            float strafeRange = CurrentDummyStrafeRange;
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

                if (op.PetalRing)
                    op.PetalRing.localRotation = Quaternion.Euler(0f, 0f, stageTime * 68f);
                if (op.StatusLabel)
                {
                    op.StatusLabel.transform.rotation = ArenaSpace.SafeLookRotation(
                        op.StatusLabel.transform.position - view.transform.position,
                        Vector3.up,
                        op.StatusLabel.transform.rotation);
                }

                float chargeRatio = 0f;
                if (op.Telegraphing)
                {
                    chargeRatio = Mathf.Clamp01(1f - (op.FireAt - stageTime) / Mathf.Max(0.05f, telegraphDur));
                    float pulse = 1f + Mathf.Sin(stageTime * 32f) * 0.20f;
                    if (op.Core)
                        op.Core.transform.localScale = new Vector3(0.19f, 0.19f, 0.11f) * pulse;
                    if (stageTime >= op.FireAt)
                    {
                        op.Telegraphing = false;
                        chargeRatio = 0f;
                        op.ShootRecoilUntil = stageTime + 0.22f;
                        if (op.Core)
                        {
                            op.Core.transform.localScale = new Vector3(0.17f, 0.17f, 0.10f);
                            op.Core.sharedMaterial = stage.EnemyOrb;
                        }
                        FireOpponentAttack(op, playerLocal);
                        op.NextAttackAt = stageTime + attackInterval + Random.Range(0f, attackJitter);
                    }
                }
                else if (stageTime >= op.NextAttackAt)
                {
                    op.Telegraphing = true;
                    op.FireAt = stageTime + telegraphDur;
                    if (op.Core)
                        op.Core.sharedMaterial = stage.ChargedPulse;
                    audioFx?.PlayEnemyFire();
                }

                float shootRecoil = stageTime < op.ShootRecoilUntil
                    ? Mathf.Clamp01((op.ShootRecoilUntil - stageTime) / 0.22f)
                    : 0f;
                stage.AnimateHumanoid(op.Body, stageTime * 6.5f + op.Phase, lateralSpeed, 1f, shootRecoil, chargeRatio);
            }
        }

        private void FireOpponentAttack(HadoOpponent op, Vector3 playerLocal)
        {
            Vector3 handWorld = stage.GetHumanoidHandWorldPosition(op.Body);
            Vector3 origin = stage.Root.InverseTransformPoint(handWorld);
            Vector3 diff = playerLocal - Vector3.up * 0.08f - origin;
            Vector3 toPlayer = diff.sqrMagnitude > 1e-6f ? diff.normalized : Vector3.back;
            SpawnEnemyOrbDir(origin, toPlayer, CurrentDummyOrbSpeed);
        }

        private void SpawnEnemyOrbDir(Vector3 localOrigin, Vector3 dir, float speed, float scaleMultiplier = 1f, bool heavy = false)
        {
            GameObject orb = stage.Shape(stage.Root, PrimitiveType.Sphere, localOrigin,
                Vector3.one * (EnemyOrbRadius * 2f * scaleMultiplier), heavy ? stage.ChargedPulse : stage.EnemyOrb);
            stage.Shape(orb.transform, PrimitiveType.Sphere, Vector3.zero,
                Vector3.one * (heavy ? 2.4f : 2.1f), heavy ? stage.ChargedHalo : stage.EnemyHalo);
            stage.AttachOrbRings(orb.transform, heavy);
            enemyShots.Add(new EnemyShot(orb.transform, dir, speed));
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
            target.PetalsLeft -= dmg;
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
                lastPopupColor = PracticeStage.Gold;
                SpawnPopup3D(lastPopupText, PracticeStage.Gold, impactPos);
                ShowImpact(impactPos, PracticeStage.Crimson, 1.95f);
                ShowImpact(target.Body.localPosition + Vector3.up * 0.9f, PracticeStage.Gold, 1.35f);
                audioFx?.PlayBlast();
                SendHaptic(XRNode.RightHand, 0.95f, 0.18f);
                Destroy(target.Body.gameObject);
                pveOpponents.RemoveAt(bestIdx);

                if (pveOpponents.Count == 0 && flowState == FlowState.Playing)
                    EnterSummary(true, "全部假人已清除！");
            }
            else
            {
                for (int p = 0; p < target.Petals.Length; p++)
                    if (target.Petals[p]) target.Petals[p].SetActive(p < target.PetalsLeft);
                if (target.StatusLabel)
                    target.StatusLabel.text = $"剩余血量 {target.PetalsLeft}/{target.Petals.Length}";

                float recoilDur = pulse.Charged ? 0.21f : 0.14f;
                float recoilPower = pulse.Charged ? 1.35f : 0.90f;
                target.ApplyHitRecoil(stageTime, pulse.Direction, recoilDur, recoilPower,
                    pulse.Charged ? stage.ChargedPulse : stage.Pulse, 0.095f);

                int gained = (pulse.Charged ? 150 : 75) * (IsOverdrive ? 2 : 1);
                score += gained;
                lastPopupText = $"破甲 +{gained}";
                lastPopupColor = PracticeStage.Amber;
                SpawnPopup3D($"+{gained}", PracticeStage.Amber, impactPos);
                ShowImpact(impactPos, PracticeStage.Amber, pulse.Charged ? 1.45f : 1.05f);
                audioFx?.PlayHit(chain);
                SendHaptic(XRNode.RightHand, pulse.Charged ? 0.65f : 0.4f, 0.07f);
            }
            return true;
        }

        private void ClearPveOpponents()
        {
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
            internal readonly Transform PetalRing;
            internal readonly GameObject[] Petals;
            internal readonly MeshRenderer[] FlashRenderers;
            internal readonly Material[] BaseMaterials;
            internal readonly GameObject ShieldObj;
            internal readonly TextMesh StatusLabel;
            internal readonly Vector3 Home;
            internal readonly Vector3 StrafeAxis;
            internal readonly float Phase;
            internal readonly float HitRadius;
            internal readonly float BaseScale;
            internal int PetalsLeft;
            internal int ShieldHp;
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

            internal HadoOpponent(EnemyArchetype kind, Transform body, MeshRenderer core, Transform petalRing,
                GameObject[] petals, MeshRenderer[] flashRenderers, GameObject shieldObj, TextMesh statusLabel,
                Vector3 home, Vector3 strafeAxis, float phase, float firstAttack, float hitRadius, int shieldHp, float baseScale)
            {
                Kind = kind;
                Body = body;
                Core = core;
                PetalRing = petalRing;
                Petals = petals;
                FlashRenderers = flashRenderers;
                BaseMaterials = new Material[flashRenderers.Length];
                for (int i = 0; i < flashRenderers.Length; i++)
                    BaseMaterials[i] = flashRenderers[i] ? flashRenderers[i].sharedMaterial : null;
                ShieldObj = shieldObj;
                StatusLabel = statusLabel;
                Home = home;
                StrafeAxis = strafeAxis;
                Phase = phase;
                NextAttackAt = firstAttack;
                HitRadius = hitRadius;
                BaseScale = baseScale;
                PetalsLeft = petals.Length;
                ShieldHp = shieldHp;
            }

            internal void ApplyHitRecoil(float now, Vector3 hitDir, float recoilDuration, float recoilStrength, Material flashMat, float flashDuration)
            {
                HitRecoilDuration = recoilDuration;
                HitRecoilUntil = now + recoilDuration;
                HitRecoilStrength = recoilStrength;
                HitKnockbackDir = hitDir.sqrMagnitude > 0.001f ? hitDir.normalized : Vector3.forward;

                if (flashMat != null)
                {
                    HitFlashUntil = now + flashDuration;
                    FlashActive = true;
                    for (int i = 0; i < FlashRenderers.Length; i++)
                        if (FlashRenderers[i]) FlashRenderers[i].sharedMaterial = flashMat;
                }
            }

            internal void RestoreFlash()
            {
                FlashActive = false;
                for (int i = 0; i < FlashRenderers.Length; i++)
                    if (FlashRenderers[i] && BaseMaterials[i]) FlashRenderers[i].sharedMaterial = BaseMaterials[i];
            }
        }
    }
}
