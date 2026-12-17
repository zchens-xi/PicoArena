using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    internal enum HadoBuild
    {
        Rapid, // Fast fire & high speed
        Titan, // Huge energy balls & heavy damage
        Aegis  // 5-HP shield
    }

    internal enum PowerUpKind
    {
        Overclock,
        Restore,
        UltSurge
    }

    public sealed partial class ArenaPractice
    {
        private static readonly int JuiceColorId = Shader.PropertyToID("_Color");
        private readonly List<FloatingPopup> popups3D = new List<FloatingPopup>();
        private readonly HashSet<Transform> observedPveBodies = new HashSet<Transform>();
        private readonly Dictionary<Transform, bool> observedPveTelegraph = new Dictionary<Transform, bool>();
        internal HadoBuild currentBuild = HadoBuild.Rapid;
        private float ultMeter; // 0..100
        private float overclockUntil = float.NegativeInfinity;
        private float shieldRaisedAt = float.NegativeInfinity;
        private bool buildButtonHeld;
        private bool ultButtonHeld;
        private Transform aimBeam;
        private MeshRenderer aimBeamRenderer;
        private Color aimBeamColor = PracticeStage.Cyan;
        private Transform rightGauntlet;
        private GameObject rightGauntletShell;
        private Transform[] rightGauntletFins;
        private bool wasFullyCharged;
        private float fullChargeFlashUntil;
        private MeshRenderer rightGauntletCore;
        private Transform leftWristHud;
        private TextMesh leftWristText;
        private MeshRenderer[] leftWristShieldTicks;
        private MeshRenderer[] leftWristLifeTicks;
        private MeshRenderer[] leftWristProgressTicks;
        private MaterialPropertyBlock juiceProps;

        // Mid-court power-up crystal
        private Transform powerUpBody;
        private PowerUpKind powerUpKind;
        private float nextPowerUpAt = 9.0f;

        // R4 Audio state-observer tracking
        private bool audioObserverInit;
        private bool prevChargingAudio;
        private SpatialButton prevHoveredButtonAudio;
        private int prevDummyHpAudio;
        private PracticeDifficulty prevDifficultyAudio;
        private int prevExtraDistanceAudio;
        private FlowState prevFlowStateAudio;
        private int prevCountdownIntAudio;
        private bool prevOverdriveAudio;
        private float prevUltMeterAudio;
        private int prevPveKoAudio;
        private int prevLocalPetalsAudio;
        private Vector3 prevHeadPosAudio;
        private float prevFpsVelYAudio;
        private float nextDashAudioAt;
        private float nextEnemyWhooshAt;

        private bool IsOverclocked => stageTime < overclockUntil;
        internal int CurrentMaxShield => currentBuild == HadoBuild.Aegis ? 5 : MaxShieldHp;
        private int CurrentMaxPetals => (selectedMode == ArenaMode.LanDuel && lanSync != null && lanSync.InRoom)
            ? (onlineOvertime ? 1 : Mathf.Max(1, onlineMaxPetals))
            : 4;
        private int BallisticBuild => AuthoritativeCombat ? onlineBuild : (int)currentBuild;
        private static float BaseShotInterval(int build) => build == 0 ? 0.14f : build == 1 ? 0.34f : 0.23f;
        private static float BaseShotSpeed(int build) => build == 0 ? 25f : build == 1 ? 15.5f : 19.5f;
        private float CurrentShotInterval => !AuthoritativeCombat && IsOverclocked ? 0.10f :
            BaseShotInterval(BallisticBuild)
            * (OnlineOverdrive ? 0.65f : 1f) * (OnlineOverload ? 1.4f : 1f);
        private float CurrentShotSpeed
        {
            get
            {
                float baseSpeed = BaseShotSpeed(BallisticBuild);
                return AuthoritativeCombat ? baseSpeed * onlineOrbSpeed / 16f : IsOverclocked ? 26f : baseSpeed;
            }
        }

        private float CurrentShotRadius(bool charged)
        {
            float baseRadius = BallisticBuild == 1 ? 0.098f : ShotRadius;
            float chargedRadius = BallisticBuild == 1 ? 0.195f : ChargedRadius;
            return charged ? chargedRadius : baseRadius;
        }
        private int CurrentHitDamage(bool charged)
        {
            if (currentBuild == HadoBuild.Titan)
                return charged ? 3 : 2;
            return charged ? 2 : 1;
        }
        private string BuildDisplayName => AuthoritativeCombat && onlineBuild == 3 ? "统一标准" : currentBuild == HadoBuild.Rapid ? "疾风"
            : currentBuild == HadoBuild.Titan ? "泰坦" : "铁壁";

        private void CycleHadoBuild(int explicitIndex = -1)
        {
            if (selectedMode == ArenaMode.LanDuel && flowState == FlowState.Playing)
            {
                audioFx?.PlayDodge();
                ShowCallout("对局进行中，流派已锁定", PracticeStage.Amber, 1.2f);
                return;
            }
            currentBuild = explicitIndex >= 0
                ? (HadoBuild)(explicitIndex % 3)
                : (HadoBuild)(((int)currentBuild + 1) % 3);
            RefreshBuildButtons();
            if (flowState == FlowState.Playing)
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            else
                shieldHp = EffectiveMaxShield;
            audioFx?.PlayDodge();
            string desc = currentBuild == HadoBuild.Rapid ? "流派：疾风（极速连射）"
                : currentBuild == HadoBuild.Titan ? "流派：泰坦（巨型重炮）"
                : "流派：铁壁（5格护盾）";
            Color c = currentBuild == HadoBuild.Rapid ? PracticeStage.Cyan
                : currentBuild == HadoBuild.Titan ? PracticeStage.Gold
                : PracticeStage.ShieldBlue;
            ShowCallout(desc, c, 1.5f);
            SendHaptic(XRNode.LeftHand, 0.45f, 0.07f);
        }

        private string UltimateHint => isDesktop ? "按 Q 释放大招" : "按右手侧握键释放大招";

        private void AddUlt(float amount)
        {
            if (isCapturing || AuthoritativeCombat)
                return;
            bool wasReady = ultMeter >= 100f;
            ultMeter = Mathf.Min(100f, ultMeter + amount);
            if (!wasReady && ultMeter >= 100f)
            {
                audioFx?.PlayBonus();
                ShowCallout($"能量已满 · {UltimateHint}", PracticeStage.Gold, 1.8f);
                SendHaptic(XRNode.RightHand, 0.7f, 0.14f);
            }
        }

        private void TriggerUltimate(Ray centerRay)
        {
            if (ultMeter < 100f || flowState != FlowState.Playing || IsOnlineDead || MatchPaused)
                return;
            if (AuthoritativeCombat)
            {
                lanSync.RequestOverdrive();
                return;
            }
            if (shieldActive || safetyFireLocked)
                return;
            ultMeter = 0f;
            ultUsedCount++;
            audioFx?.PlayDomainExpand();
            ShowCallout("超新星五连齐射！", PracticeStage.Gold, 1.5f);
            SendHaptic(XRNode.RightHand, 1.0f, 0.22f);
            SendHaptic(XRNode.LeftHand, 0.8f, 0.16f);

            // Fire a 5-orb fan of giant charged golden energy balls!
            float[] yawOffsets = { -11f, -5.5f, 0f, 5.5f, 11f };
            foreach (float yaw in yawOffsets)
            {
                Vector3 dir = Quaternion.AngleAxis(yaw, Vector3.up) * centerRay.direction;
                lastShot = float.NegativeInfinity;
                Fire(new Ray(centerRay.origin, dir.normalized), true);
            }
        }

        private void PollJuiceInputs(InputDevice left, InputDevice right, Vector3 rightOrigin, Vector3 rightDir, bool rightTracked,
            Vector3 leftOrigin, Quaternion leftRot, bool leftTracked)
        {
            // Left Y button -> cycle HADO build (skip during PracticeSetup where Y clears dummies)
            bool yPressed = left.isValid && left.TryGetFeatureValue(CommonUsages.secondaryButton, out bool y) && y;
            if (flowState != FlowState.PracticeSetup && yPressed && !buildButtonHeld)
                CycleHadoBuild();
            buildButtonHeld = yPressed;

            // Right Grip button -> unleash Ultimate Nova Barrage when 100%
            bool gripPressed = rightTracked && (AuthoritativeCombat
                ? (right.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool stick) && stick ||
                   right.TryGetFeatureValue(CommonUsages.secondaryButton, out bool button) && button)
                : right.TryGetFeatureValue(CommonUsages.gripButton, out bool grip) && grip);
            if (gripPressed && !ultButtonHeld && ultMeter >= 100f)
                TriggerUltimate(new Ray(rightOrigin, rightDir));
            ultButtonHeld = gripPressed;

            // Holographic right-hand HADO Gauntlet + Aim Laser + Left Wrist HUD
            UpdateAimBeam(rightTracked, rightOrigin, rightDir);
            UpdateRightGauntlet(rightTracked, rightOrigin, rightDir);
            UpdateLeftWristHud(leftTracked, leftOrigin, leftRot);
        }

        private Color BuildAccentColor() => LocalPrismRed ? PracticeStage.Crimson : PracticeStage.Cyan;

        private void UpdateRightGauntlet(bool show, Vector3 worldOrigin, Vector3 worldDir)
        {
            if (!rightGauntlet && show)
            {
                rightGauntlet = new GameObject("Aero-Prism right gauntlet").transform;
                rightGauntlet.SetParent(stage.Root, false);
                rightGauntletShell = new GameObject("Virtual controller shell");
                rightGauntletShell.transform.SetParent(rightGauntlet, false);
                stage.CreateGauntletEmitter(rightGauntletShell.transform, stage.VrWall);
                rightGauntletFins = stage.CreateEmitterFins(rightGauntletShell.transform);
                rightGauntletCore = stage.CreateEmitterCore(rightGauntlet);
            }
            if (!rightGauntlet)
                return;
            rightGauntlet.gameObject.SetActive(show);
            if (!show)
            {
                wasFullyCharged = false;
                return;
            }

            float ratio = ChargeRatio;
            bool exposePhysicalButtons = !isDesktop && probe && probe.PassthroughRequested;
            rightGauntletShell.SetActive(!exposePhysicalButtons);
            rightGauntletCore.gameObject.SetActive(!exposePhysicalButtons || charging);
            bool fullCharge = charging && ratio >= 1f;
            if (fullCharge && !wasFullyCharged)
                fullChargeFlashUntil = stageTime + 0.15f;
            wasFullyCharged = fullCharge;
            bool flash = charging && stageTime < fullChargeFlashUntil;
            rightGauntlet.SetPositionAndRotation(worldOrigin, ArenaSpace.SafeLookRotation(worldDir, Vector3.up, rightGauntlet.rotation));
            if (!exposePhysicalButtons)
                stage.PoseEmitterFins(rightGauntletFins, ratio, stageTime, LocalPrismRed);
            float pulse = fullCharge ? 1f + Mathf.Sin(stageTime * 34f) * 0.095f : 1f;
            Transform core = rightGauntletCore.transform;
            core.localPosition = PracticeStage.EmitterCoreOffset(exposePhysicalButtons ? 0f : ratio);
            core.localRotation = Quaternion.Euler(41f, -16f, 25f);
            core.localScale = Vector3.one * (Mathf.Lerp(0.035f, exposePhysicalButtons ? 0.060f : 0.132f, ratio) * pulse);
            juiceProps ??= new MaterialPropertyBlock();
            juiceProps.Clear();
            juiceProps.SetColor(JuiceColorId, flash ? PracticeStage.Burst : PracticeStage.Titanium);
            rightGauntletCore.SetPropertyBlock(juiceProps);
        }

        private void UpdateLeftWristHud(bool show, Vector3 worldOrigin, Quaternion worldRot)
        {
            if (!leftWristHud && show)
            {
                leftWristHud = new GameObject("Aero-Prism wrist display").transform;
                leftWristHud.SetParent(stage.Root, false);
                stage.TacticalPanel(leftWristHud, new Vector3(0f, 0.092f, 0f), new Vector3(0.264f, 0.136f, 0.008f), stage.VrAccent);
                leftWristText = CreateWorldLabel(leftWristHud, "", new Vector3(0f, 0.096f, -0.012f), 0.040f, PracticeStage.Titanium);
                leftWristLifeTicks = MakeWristRow("Life wing", 8);
                leftWristShieldTicks = MakeWristRow("Shield capacity", 6);
                leftWristProgressTicks = MakeWristRow("Charge progress", 10);
            }
            if (!leftWristHud)
                return;
            leftWristHud.gameObject.SetActive(show);
            if (!show)
                return;

            bool exposePhysicalButtons = !isDesktop && probe && probe.PassthroughRequested && view;
            leftWristHud.position = exposePhysicalButtons ? worldOrigin - view.transform.right * 0.22f : worldOrigin;
            leftWristHud.localScale = Vector3.one * (exposePhysicalButtons ? 0.68f : 1f);
            if (view)
                leftWristHud.rotation = ArenaSpace.SafeLookRotation(leftWristHud.position - view.transform.position, Vector3.up, worldRot);

            float remaining = AuthoritativeCombat ? Mathf.Max(0f, onlineShieldReadyAt - stageTime) : ShieldRechargeTime - (stageTime - shieldBrokenAt);
            float shieldLevel = shieldHp <= 0 ? Mathf.Clamp01(1f - remaining / ShieldRechargeTime) * EffectiveMaxShield : shieldHp;
            Color team = BuildAccentColor();
            leftWristText.text = localPetals > 0
                ? $"翼 {localPetals:00}   盾 {shieldHp:00}"
                : "复活中";
            DrawWristRow(leftWristLifeTicks, CurrentMaxPetals, localPetals, 0.132f, team);
            DrawWristRow(leftWristShieldTicks, EffectiveMaxShield, shieldLevel, 0.060f, team);
            float progress = OnlineOverdrive ? Mathf.Clamp01((onlineOverdriveUntil - stageTime) / 6f) : charging ? ChargeRatio : ultMeter / 100f;
            Color progressTint = OnlineOverdrive ? Color.Lerp(PracticeStage.Titanium, PracticeStage.Burst,
                0.72f + 0.28f * Mathf.Sin(stageTime * 19f)) : PracticeStage.Titanium;
            DrawWristRow(leftWristProgressTicks, 10, progress * 10f, 0.039f, progressTint);
        }

        private MeshRenderer[] MakeWristRow(string name, int count)
        {
            var row = new MeshRenderer[count];
            for (int i = 0; i < count; i++)
                row[i] = stage.WristSegment(leftWristHud, name, stage.ShieldEdge);
            return row;
        }

        private void DrawWristRow(MeshRenderer[] row, int count, float level, float height, Color lit)
        {
            const float width = 0.186f;
            count = Mathf.Clamp(count, 1, row.Length);
            float step = width / count;
            juiceProps ??= new MaterialPropertyBlock();
            juiceProps.Clear();
            for (int i = 0; i < row.Length; i++)
            {
                MeshRenderer tick = row[i];
                tick.gameObject.SetActive(i < count);
                if (i >= count)
                    continue;
                float side = (i + 0.5f) / count * 2f - 1f;
                tick.transform.localPosition = new Vector3(side * width * 0.5f, height + side * side * 0.008f, -0.011f);
                tick.transform.localRotation = Quaternion.Euler(0f, 0f, side * 18f);
                tick.transform.localScale = new Vector3(step * 0.72f, 0.008f, 0.004f);
                juiceProps.SetColor(JuiceColorId, PracticeStage.WithAlpha(lit, Mathf.Lerp(0.24f, 0.99f, Mathf.Clamp01(level - i))));
                tick.SetPropertyBlock(juiceProps);
            }
        }

        private void PollDesktopJuiceInputs()
        {
            // Digits belong to the room code while browsing.
            if (flowState != FlowState.OnlineRoomBrowse)
            {
                if (Input.GetKeyDown(KeyCode.Alpha1)) CycleHadoBuild(0);
                if (Input.GetKeyDown(KeyCode.Alpha2)) CycleHadoBuild(1);
                if (Input.GetKeyDown(KeyCode.Alpha3)) CycleHadoBuild(2);
            }
            if (Input.GetKeyDown(KeyCode.N) && audioFx != null)
            {
                audioFx.ToggleBattlePulse();
                ShowCallout(audioFx.BattlePulseEnabled ? "战斗节拍音：已开启" : "战斗节拍音：已关闭",
                    PracticeStage.Cyan, 1.1f);
            }
            if (Input.GetKeyDown(KeyCode.Q) && ultMeter >= 100f)
            {
                Ray r = desktopLanMode
                    ? new Ray(view.transform.position + view.transform.right * 0.14f - view.transform.up * 0.08f, view.transform.forward)
                    : view.ScreenPointToRay(desktopAim);
                TriggerUltimate(r);
            }
        }

        private void UpdateAimBeam(bool show, Vector3 worldOrigin, Vector3 worldDir)
        {
            if (!aimBeam && show)
            {
                var go = stage.Shape(stage.Root, PrimitiveType.Cube, Vector3.zero, new Vector3(0.006f, 0.006f, 3.6f), stage.AimBeamMat);
                go.name = "Aim Laser";
                aimBeam = go.transform;
                aimBeamRenderer = go.GetComponent<MeshRenderer>();
                aimBeamColor = BuildAccentColor();
            }
            if (!aimBeam)
                return;
            if (aimBeam.gameObject.activeSelf != show)
                aimBeam.gameObject.SetActive(show);
            if (!show)
                return;
            Vector3 localO = stage.Root.InverseTransformPoint(worldOrigin);
            Vector3 localD = stage.Root.InverseTransformDirection(worldDir);
            if (localD.sqrMagnitude > 1e-6f)
                localD.Normalize();
            else
                localD = Vector3.forward;
            aimBeam.localPosition = localO + localD * 1.85f;
            aimBeam.localRotation = ArenaSpace.SafeLookRotation(localD, Vector3.up, aimBeam.localRotation);

            // Smooth Build color accent + charge width/glow feedback on Aim Laser
            float ratio = ChargeRatio;
            bool chargeReady = charging && chargeElapsed >= ChargeMinTime;
            float beamWidth = charging ? Mathf.Lerp(0.0065f, 0.0115f, ratio) : 0.006f;
            aimBeam.localScale = new Vector3(beamWidth, beamWidth, 3.6f);

            Color targetCol = chargeReady ? PracticeStage.Gold
                : IsOverclocked ? Color.Lerp(BuildAccentColor(), PracticeStage.Gold, 0.45f + 0.35f * Mathf.Sin(stageTime * 14f))
                : charging ? Color.Lerp(BuildAccentColor(), PracticeStage.Amber, ratio * 0.75f)
                : BuildAccentColor();
            aimBeamColor = Color.Lerp(aimBeamColor, targetCol, Mathf.Clamp01(Time.deltaTime * 9f));
            if (aimBeamRenderer)
            {
                juiceProps ??= new MaterialPropertyBlock();
                Color c = aimBeamColor;
                c.a = chargeReady ? 0.56f : (charging ? Mathf.Lerp(0.32f, 0.48f, ratio) : 0.32f);
                juiceProps.SetColor(JuiceColorId, c);
                aimBeamRenderer.SetPropertyBlock(juiceProps);
            }
        }

        private void UpdatePowerUp(float deltaTime)
        {
            if (isCapturing || flowState != FlowState.Playing || Finished || !started ||
                parryLesson != ParryLesson.Off || selectedMode == ArenaMode.LanDuel)
                return;

            if (powerUpBody)
            {
                powerUpBody.localRotation = Quaternion.Euler(stageTime * 65f, stageTime * 95f, 0f);
                Vector3 p = powerUpBody.localPosition;
                p.y = 1.52f + Mathf.Sin(stageTime * 2.4f) * 0.22f;
                powerUpBody.localPosition = p;
                return;
            }

            if (stageTime < nextPowerUpAt)
                return;

            powerUpKind = (PowerUpKind)Random.Range(0, 3);
            float x = Random.Range(-1.45f, 1.45f);
            Vector3 pos = new Vector3(x, 1.52f, 1.55f); // Mid-court contested line!
            Material mat = powerUpKind == PowerUpKind.Overclock ? stage.ChargedPulse
                : powerUpKind == PowerUpKind.Restore ? stage.ShieldEdge
                : stage.PowerupMat;
            Material auraMat = powerUpKind == PowerUpKind.Overclock ? stage.ChargedHalo
                : powerUpKind == PowerUpKind.Restore ? stage.Halo
                : stage.EnemyHalo;
            var go = stage.CreateCrystalVisual(stage.Root, pos, Vector3.one * 0.28f, mat);
            go.name = "PowerUp Crystal";
            stage.Shape(go.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.4f, auraMat);
            var gyro = new GameObject("PowerUp Gyro", typeof(MeshFilter), typeof(MeshRenderer));
            gyro.transform.SetParent(go.transform, false);
            gyro.transform.localScale = Vector3.one * 1.15f;
            gyro.GetComponent<MeshFilter>().sharedMesh = stage.EnergyRingMesh;
            var gMr = gyro.GetComponent<MeshRenderer>();
            gMr.sharedMaterial = stage.ShieldEdge;
            gMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            gMr.receiveShadows = false;
            var spinner = gyro.AddComponent<OrbRingSpinner>();
            spinner.Axis = new Vector3(0.4f, 0.9f, 0.2f).normalized;
            spinner.Speed = 220f;
            powerUpBody = go.transform;
            audioFx?.PlayDodge();
            ShowCallout("中场强化水晶已刷新！", PracticeStage.NeonPurple, 1.2f);
        }

        private bool TryHitPowerUp(Ray ray, float travel, float radius, out float hitDist)
        {
            hitDist = travel;
            if (!powerUpBody)
                return false;
            if (!ArenaSpace.Intersect(ray, powerUpBody.localPosition, 0.30f + radius, travel, out float d))
                return false;

            hitDist = d;
            Vector3 pos = powerUpBody.localPosition;
            Destroy(powerUpBody.gameObject);
            powerUpBody = null;
            nextPowerUpAt = stageTime + 11.5f;

            audioFx?.PlayBonus();
            SendHaptic(XRNode.RightHand, 0.7f, 0.12f);

            if (powerUpKind == PowerUpKind.Overclock)
            {
                overclockUntil = stageTime + 6.0f;
                SpawnPopup3D("极速过载 6秒!", PracticeStage.Gold, pos);
                ShowCallout("极速连射过载 (6秒)！", PracticeStage.Gold, 1.6f);
                ShowImpact(pos, PracticeStage.Gold, 1.5f);
            }
            else if (powerUpKind == PowerUpKind.Restore)
            {
                shieldHp = EffectiveMaxShield;
                localPetals = CurrentMaxPetals;
                SpawnPopup3D("护盾生命全满!", PracticeStage.ShieldBlue, pos);
                ShowCallout("护盾与护翼已补满！", PracticeStage.ShieldBlue, 1.6f);
                ShowImpact(pos, PracticeStage.ShieldBlue, 1.5f);
            }
            else
            {
                AddUlt(50f);
                SpawnPopup3D("大招 +50%!", PracticeStage.NeonPurple, pos);
                ShowCallout("大招能量 +50%！", PracticeStage.NeonPurple, 1.6f);
                ShowImpact(pos, PracticeStage.NeonPurple, 1.5f);
            }
            return true;
        }

        private void SpawnPopup3D(string msg, Color color, Vector3 localPos)
        {
            if (isCapturing)
                return;
            var go = new GameObject("Popup3D", typeof(TextMesh));
            go.transform.SetParent(stage.Root, false);
            go.transform.localPosition = localPos + Vector3.up * 0.14f;
            var tm = go.GetComponent<TextMesh>();
            PracticeStage.ApplyUiFont(tm);
            tm.text = msg;
            tm.color = color;
            tm.fontStyle = FontStyle.Bold;
            tm.fontSize = 54;
            tm.characterSize = 0.014f;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.alignment = TextAlignment.Center;
            popups3D.Add(new FloatingPopup(go.transform, tm, color));
        }

        private void AdvancePopups3D(float deltaTime)
        {
            if (audioFx != null)
            {
                bool activeBattle = !isCapturing && flowState == FlowState.Playing && started;
                bool isBossWave = pveMode && pveWave >= 3 && pveOpponents.Count > 0;
                audioFx.UpdateBattlePulse(deltaTime, activeBattle, IsOverdrive, isBossWave, isBossWave && HasEnragedBoss());
                ObserveHadoAudio(deltaTime);
            }

            for (int i = popups3D.Count - 1; i >= 0; i--)
            {
                FloatingPopup p = popups3D[i];
                p.Age += deltaTime;
                if (p.Age >= 0.85f)
                {
                    if (p.Body) Destroy(p.Body.gameObject);
                    popups3D.RemoveAt(i);
                    continue;
                }
                p.Body.localPosition += Vector3.up * (0.55f * deltaTime);
                if (view)
                {
                    p.Body.rotation = ArenaSpace.SafeLookRotation(
                        p.Body.position - view.transform.position,
                        Vector3.up,
                        p.Body.rotation);
                }
                Color c = p.BaseColor;
                c.a = 1f - p.Age / 0.85f;
                p.Label.color = c;
            }
        }

        private void ObserveHadoAudio(float deltaTime)
        {
            if (audioFx == null || stage == null || !view)
                return;

            Vector3 headPos = view.transform.position;
            Vector3 rightHandPos = rightGauntlet && rightGauntlet.gameObject.activeSelf
                ? rightGauntlet.position
                : headPos + view.transform.right * 0.22f - view.transform.up * 0.18f + view.transform.forward * 0.35f;
            Vector3 leftHandPos = leftWristHud && leftWristHud.gameObject.activeSelf
                ? leftWristHud.position
                : headPos - view.transform.right * 0.22f - view.transform.up * 0.18f + view.transform.forward * 0.35f;
            Vector3 shieldPos = shieldActive && shieldVisual ? shieldVisual.transform.position : leftHandPos;

            audioFx.UpdateSpatialContext(deltaTime, headPos, rightHandPos, leftHandPos,
                shieldActive, shieldPos, charging, ChargeRatio, shieldHp, EffectiveMaxShield);

            if (!audioObserverInit)
            {
                audioObserverInit = true;
                prevChargingAudio = charging;
                prevHoveredButtonAudio = hoveredButton;
                prevDummyHpAudio = practiceDummyHp;
                prevDifficultyAudio = practiceDifficulty;
                prevExtraDistanceAudio = practiceExtraDistance;
                prevFlowStateAudio = flowState;
                prevCountdownIntAudio = lastCountdownInt;
                prevOverdriveAudio = IsOverdrive;
                prevUltMeterAudio = ultMeter;
                prevPveKoAudio = pveKoCount;
                prevLocalPetalsAudio = localPetals;
                prevHeadPosAudio = headPos;
                prevFpsVelYAudio = fpsVelY;
                SyncObservedPveOpponents(emitAudio: false);
                return;
            }

            if (!prevChargingAudio && charging)
                audioFx.PlayChargeStart(rightHandPos);
            prevChargingAudio = charging;

            if (isCapturing)
            {
                prevHeadPosAudio = headPos;
                return;
            }

            if (hoveredButton != prevHoveredButtonAudio)
            {
                if (hoveredButton != null)
                    audioFx.PlayUiHover();
                prevHoveredButtonAudio = hoveredButton;
            }

            if (practiceDummyHp != prevDummyHpAudio || practiceDifficulty != prevDifficultyAudio || practiceExtraDistance != prevExtraDistanceAudio)
            {
                audioFx.PlayUiSlider();
                prevDummyHpAudio = practiceDummyHp;
                prevDifficultyAudio = practiceDifficulty;
                prevExtraDistanceAudio = practiceExtraDistance;
            }

            FlowState priorFlowState = prevFlowStateAudio;
            if (flowState != prevFlowStateAudio)
            {
                if (flowState == FlowState.Playing)
                    audioFx.PlayVoiceCue("start");
                else if (flowState == FlowState.ModeSelect || flowState == FlowState.PracticeSetup
                    || flowState == FlowState.OnlineRoomBrowse || flowState == FlowState.OnlineRoomWait)
                    audioFx.PlayMenuClick();
                prevFlowStateAudio = flowState;
            }

            if (flowState == FlowState.Countdown && lastCountdownInt != prevCountdownIntAudio)
            {
                if (lastCountdownInt >= 1 && lastCountdownInt <= 3)
                    audioFx.PlayVoiceCue($"countdown_{lastCountdownInt}");
                prevCountdownIntAudio = lastCountdownInt;
            }
            else if (flowState != FlowState.Countdown)
            {
                prevCountdownIntAudio = lastCountdownInt;
            }

            if (!prevOverdriveAudio && IsOverdrive)
                audioFx.PlayVoiceCue("overdrive");
            prevOverdriveAudio = IsOverdrive;

            if (ultMeter >= 100f && prevUltMeterAudio < 100f)
                audioFx.PlayVoiceCue("ult_ready");
            prevUltMeterAudio = ultMeter;

            if (pveKoCount > prevPveKoAudio)
            {
                Vector3 koWorld = stage.Root.TransformPoint(lastImpact);
                audioFx.PlayKO(koWorld);
                if (flowState != FlowState.Summary)
                    audioFx.PlayVoiceCue("ko");
                prevPveKoAudio = pveKoCount;
            }
            else if (pveKoCount < prevPveKoAudio)
            {
                prevPveKoAudio = pveKoCount;
            }

            if (priorFlowState == FlowState.Playing
                && (flowState == FlowState.Playing || flowState == FlowState.Summary)
                && localPetals < prevLocalPetalsAudio)
            {
                if (selectedMode == ArenaMode.LanDuel || localPetals <= 0)
                    audioFx.PlayPlayerHit(headPos);
                audioFx.PlayPetalDrop(headPos);
                if (localPetals <= 0)
                {
                    audioFx.PlayKO(headPos);
                    if (flowState != FlowState.Summary || !matchWon)
                        audioFx.PlayVoiceCue("ko");
                }
            }
            prevLocalPetalsAudio = localPetals;

            if (flowState == FlowState.Playing && deltaTime > 0.001f && stageTime >= nextDashAudioAt)
            {
                Vector3 deltaXZ = headPos - prevHeadPosAudio;
                deltaXZ.y = 0f;
                float horizSpeed = deltaXZ.magnitude / deltaTime;
                bool jumpBurst = fpsVelY > 3.5f && prevFpsVelYAudio <= 3.5f;
                if (horizSpeed > 2.35f || jumpBurst)
                {
                    nextDashAudioAt = stageTime + 0.45f;
                    audioFx.PlayDash(headPos);
                }
            }
            prevHeadPosAudio = headPos;
            prevFpsVelYAudio = fpsVelY;

            SyncObservedPveOpponents(emitAudio: true);

            // TargetDrill enemy orbs do not attach OrbRingSpinner, so emit spatial whoosh when near player
            if (stageTime >= nextEnemyWhooshAt)
            {
                for (int i = 0; i < enemyShots.Count; i++)
                {
                    EnemyShot es = enemyShots[i];
                    if (!es.Body || es.IsFriendly)
                        continue;
                    if (es.Body.GetComponentInChildren<OrbRingSpinner>() != null)
                        continue;
                    if (Vector3.Distance(es.Body.position, headPos) < 4.0f)
                    {
                        nextEnemyWhooshAt = stageTime + 0.22f;
                        audioFx.PlayOrbFlightWhoosh(es.Body.position, es.Speed);
                        break;
                    }
                }
            }
        }

        private void SyncObservedPveOpponents(bool emitAudio)
        {
            if (pveOpponents.Count == 0)
            {
                observedPveBodies.Clear();
                observedPveTelegraph.Clear();
                return;
            }

            for (int i = 0; i < pveOpponents.Count; i++)
            {
                HadoOpponent op = pveOpponents[i];
                if (!op.Body)
                    continue;

                if (observedPveBodies.Add(op.Body) && emitAudio)
                {
                    if (flowState == FlowState.PracticeSetup)
                        audioFx.PlayPveDummyPlace(op.Body.position);
                    else if (flowState == FlowState.Playing)
                        audioFx.PlayPveSpawn(op.Body.position);
                }

                observedPveTelegraph.TryGetValue(op.Body, out bool wasTelegraph);
                if (op.Telegraphing && !wasTelegraph && emitAudio)
                    audioFx.PlayPveTelegraph(op.Body.position);
                observedPveTelegraph[op.Body] = op.Telegraphing;
            }
        }

        private void ClearJuiceEffects()
        {
            audioFx?.StopBattlePulse();
            observedPveBodies.Clear();
            observedPveTelegraph.Clear();
            prevChargingAudio = false;
            prevHoveredButtonAudio = null;
            if (flowState != FlowState.Summary)
            {
                prevPveKoAudio = 0;
                prevLocalPetalsAudio = localPetals;
            }
            if (powerUpBody)
            {
                Destroy(powerUpBody.gameObject);
                powerUpBody = null;
            }
            foreach (FloatingPopup p in popups3D)
                if (p.Body) Destroy(p.Body.gameObject);
            popups3D.Clear();
            if (aimBeam)
                aimBeam.gameObject.SetActive(false);
            if (rightGauntlet)
                rightGauntlet.gameObject.SetActive(false);
            if (leftWristHud)
                leftWristHud.gameObject.SetActive(false);
        }

        private string BuildHudExtraLine()
        {
            if (MatchPaused)
            {
                return lanSync != null && lanSync.HasRoomTraffic
                    ? "比赛已暂停 · 等待设备恢复定位"
                    : "连接已中断 · 正在重新连接";
            }
            if (parryLesson != ParryLesson.Off) return LessonStep + "\n" + LessonHint;
            string ultStr = ultMeter >= 100f ? UltimateHint : $"大招 {Mathf.FloorToInt(ultMeter)}%";
            if (lanSync != null && lanSync.InRoom)
                return $"3v3 击倒 {pveKoCount} · 生命 {localPetals}/{CurrentMaxPetals} · {BuildDisplayName} · {ultStr}";
            if (flowState == FlowState.PracticeSetup)
                return $"布阵模式 · 已放假人 {PlacedDummyCount}/3 · 血量 {practiceDummyHp}格 · 难度 {PracticeDifficultyName} · 加距 +{practiceExtraDistance}米";
            if (pveMode)
                return $"单人训练({PracticeDifficultyName}) · 剩余假人 {PlacedDummyCount} · 生命 {localPetals}/{CurrentMaxPetals} · {BuildDisplayName} · {ultStr}";
            return $"{BuildDisplayName} · {ultStr}";
        }

        private sealed class FloatingPopup
        {
            internal readonly Transform Body;
            internal readonly TextMesh Label;
            internal readonly Color BaseColor;
            internal float Age;

            internal FloatingPopup(Transform body, TextMesh label, Color baseColor)
            {
                Body = body;
                Label = label;
                BaseColor = baseColor;
            }
        }
    }
}
