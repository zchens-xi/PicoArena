using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace PicoArena
{
    internal enum HadoBuild
    {
        Rapid, // Fast fire & high speed
        Titan, // Huge energy balls & heavy damage
        Aegis  // 5-HP shield & easy Parry Reflect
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
        private MeshRenderer rightGauntletRing;
        private Transform rightGauntletVortex;
        private MeshRenderer rightGauntletCore;
        private Color gauntletCurrentColor = PracticeStage.Cyan;
        private Transform leftWristHud;
        private TextMesh leftWristText;
        private MeshRenderer[] leftWristShieldTicks;
        private Transform leftWristUltBar;
        private MeshRenderer leftWristUltRenderer;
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
            ? Mathf.Max(1, onlineMaxPetals)
            : 4;
        private float CurrentShotInterval => IsOverclocked ? 0.10f : (currentBuild == HadoBuild.Rapid ? 0.14f : currentBuild == HadoBuild.Titan ? 0.34f : 0.23f);
        private float CurrentShotSpeed => IsOverclocked ? 26f : (currentBuild == HadoBuild.Rapid ? 25f : currentBuild == HadoBuild.Titan ? 15.5f : 19.5f);
        private float CurrentShotRadius(bool charged)
        {
            float baseR = currentBuild == HadoBuild.Titan ? 0.098f : ShotRadius;
            float chgR = currentBuild == HadoBuild.Titan ? 0.195f : ChargedRadius;
            return charged ? chgR : baseR;
        }
        private int CurrentHitDamage(bool charged)
        {
            if (currentBuild == HadoBuild.Titan)
                return charged ? 3 : 2;
            return charged ? 2 : 1;
        }
        private string BuildDisplayName => currentBuild == HadoBuild.Rapid ? "疾风"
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
            if (flowState == FlowState.Playing)
                shieldHp = Mathf.Min(shieldHp, EffectiveMaxShield);
            else
                shieldHp = EffectiveMaxShield;
            audioFx?.PlayDodge();
            string desc = currentBuild == HadoBuild.Rapid ? "流派：疾风（极速连射）"
                : currentBuild == HadoBuild.Titan ? "流派：泰坦（巨型重炮）"
                : "流派：铁壁（5格护盾+弹反）";
            Color c = currentBuild == HadoBuild.Rapid ? PracticeStage.Cyan
                : currentBuild == HadoBuild.Titan ? PracticeStage.Gold
                : PracticeStage.ShieldBlue;
            ShowCallout(desc, c, 1.5f);
            SendHaptic(XRNode.LeftHand, 0.45f, 0.07f);
        }

        private void AddUlt(float amount)
        {
            if (isCapturing)
                return;
            bool wasReady = ultMeter >= 100f;
            ultMeter = Mathf.Min(100f, ultMeter + amount);
            if (!wasReady && ultMeter >= 100f)
            {
                audioFx?.PlayBonus();
                ShowCallout("能量已满！按右手侧握键释放大招", PracticeStage.Gold, 1.8f);
                SendHaptic(XRNode.RightHand, 0.7f, 0.14f);
            }
        }

        private void TriggerUltimate(Ray centerRay)
        {
            if (ultMeter < 100f || flowState != FlowState.Playing || IsOnlineDead)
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
            bool gripPressed = rightTracked && right.TryGetFeatureValue(CommonUsages.gripButton, out bool g) && g;
            if (gripPressed && !ultButtonHeld && ultMeter >= 100f)
                TriggerUltimate(new Ray(rightOrigin, rightDir));
            ultButtonHeld = gripPressed;

            // Holographic right-hand HADO Gauntlet + Aim Laser + Left Wrist HUD
            UpdateAimBeam(rightTracked, rightOrigin, rightDir);
            UpdateRightGauntlet(rightTracked, rightOrigin, rightDir);
            UpdateLeftWristHud(leftTracked, leftOrigin, leftRot);
        }

        private Color BuildAccentColor() => currentBuild == HadoBuild.Rapid ? PracticeStage.Cyan
            : currentBuild == HadoBuild.Titan ? PracticeStage.Gold
            : PracticeStage.ShieldBlue;

        private void UpdateRightGauntlet(bool show, Vector3 worldOrigin, Vector3 worldDir)
        {
            if (!rightGauntlet && show)
            {
                rightGauntlet = new GameObject("HADO Right Gauntlet").transform;
                rightGauntlet.SetParent(stage.Root, false);

                var emitter = stage.CreateGauntletEmitter(rightGauntlet, stage.VrWall);
                emitter.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

                rightGauntletRing = stage.HitRing(rightGauntlet);
                rightGauntletRing.transform.localPosition = new Vector3(0f, 0f, 0.06f);
                rightGauntletRing.transform.localScale = Vector3.one * 0.075f;
                rightGauntletRing.sharedMaterial = stage.ShieldEdge;

                var vortexGo = new GameObject("Gauntlet Vortex", typeof(MeshFilter), typeof(MeshRenderer));
                vortexGo.transform.SetParent(rightGauntlet, false);
                vortexGo.transform.localPosition = new Vector3(0f, 0f, 0.068f);
                vortexGo.transform.localScale = Vector3.one * 0.055f;
                vortexGo.GetComponent<MeshFilter>().sharedMesh = stage.EnergyRingMesh;
                var vMr = vortexGo.GetComponent<MeshRenderer>();
                vMr.sharedMaterial = stage.ChargedHalo;
                vMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                vMr.receiveShadows = false;
                rightGauntletVortex = vortexGo.transform;

                rightGauntletCore = stage.Shape(rightGauntlet, PrimitiveType.Sphere, new Vector3(0f, 0f, 0.068f),
                    Vector3.one * 0.032f, stage.Halo).GetComponent<MeshRenderer>();
                rightGauntletCore.name = "Gauntlet Charge Core";
            }
            if (!rightGauntlet)
                return;
            if (rightGauntlet.gameObject.activeSelf != show)
                rightGauntlet.gameObject.SetActive(show);
            if (!show)
                return;

            float ratio = ChargeRatio;
            bool chargeReady = charging && chargeElapsed >= ChargeMinTime;
            bool ultReady = ultMeter >= 100f;
            float spinSpeed = charging ? Mathf.Lerp(140f, 520f, ratio) : (ultReady ? 160f : 70f);

            rightGauntlet.position = worldOrigin;
            rightGauntlet.rotation = ArenaSpace.SafeLookRotation(worldDir, Vector3.up, rightGauntlet.rotation)
                * Quaternion.Euler(0f, 0f, stageTime * spinSpeed);

            if (rightGauntletVortex)
            {
                rightGauntletVortex.Rotate(Vector3.forward, -spinSpeed * 1.45f * Time.deltaTime, Space.Self);
                float vScale = charging ? Mathf.Lerp(0.055f, 0.115f, ratio) : (ultReady ? 0.072f : 0.048f);
                rightGauntletVortex.localScale = Vector3.one * vScale;
            }

            Color buildCol = BuildAccentColor();
            Color targetCol = chargeReady
                ? Color.Lerp(PracticeStage.Amber, PracticeStage.Gold, 0.5f + 0.5f * Mathf.Sin(stageTime * 24f))
                : charging ? Color.Lerp(buildCol, PracticeStage.Amber, ratio)
                : ultReady ? Color.Lerp(buildCol, PracticeStage.Gold, 0.45f + 0.35f * Mathf.Sin(stageTime * 7f))
                : buildCol;
            gauntletCurrentColor = Color.Lerp(gauntletCurrentColor, targetCol, Mathf.Clamp01(Time.deltaTime * 12f));
            juiceProps ??= new MaterialPropertyBlock();

            if (rightGauntletRing)
            {
                float ringPulse = chargeReady ? (1f + Mathf.Sin(stageTime * 22f) * 0.12f)
                    : (1f + Mathf.Sin(stageTime * 5f) * 0.04f);
                float ringScale = Mathf.Lerp(0.075f, 0.115f, ratio) * ringPulse;
                rightGauntletRing.transform.localScale = Vector3.one * ringScale;
                Color ringCol = gauntletCurrentColor;
                ringCol.a = charging ? Mathf.Lerp(0.72f, 0.96f, ratio) : 0.72f;
                juiceProps.SetColor(JuiceColorId, ringCol);
                rightGauntletRing.SetPropertyBlock(juiceProps);
            }

            if (rightGauntletCore)
            {
                float breath = Mathf.Sin(stageTime * (chargeReady ? 26f : 6f)) * (chargeReady ? 0.012f : 0.004f);
                float coreScale = charging
                    ? Mathf.Lerp(0.036f, 0.098f, ratio) + breath
                    : (ultReady ? 0.046f : 0.028f) + breath;
                rightGauntletCore.transform.localScale = Vector3.one * Mathf.Max(0.015f, coreScale);
                Color coreCol = gauntletCurrentColor;
                coreCol.a = charging ? Mathf.Lerp(0.45f, 0.92f, ratio) : (ultReady ? 0.65f : 0.35f);
                juiceProps.SetColor(JuiceColorId, coreCol);
                rightGauntletCore.SetPropertyBlock(juiceProps);
            }
        }

        private void UpdateLeftWristHud(bool show, Vector3 worldOrigin, Quaternion worldRot)
        {
            if (!leftWristHud && show)
            {
                leftWristHud = new GameObject("HADO Left Wrist HUD").transform;
                leftWristHud.SetParent(stage.Root, false);
                stage.Shape(leftWristHud, PrimitiveType.Cube, new Vector3(0f, 0.09f, 0f), new Vector3(0.20f, 0.088f, 0.008f), stage.VrFloor);
                leftWristText = CreateWorldLabel(leftWristHud, "", new Vector3(0f, 0.095f, -0.006f), 0.023f, PracticeStage.Cyan);

                // Shield HP bar ticks along lower edge of Wrist HUD (supports up to 6 online/Aegis ticks)
                leftWristShieldTicks = new MeshRenderer[6];
                for (int i = 0; i < 6; i++)
                {
                    var tick = stage.Shape(leftWristHud, PrimitiveType.Cube, new Vector3(0f, 0.056f, -0.006f),
                        new Vector3(0.024f, 0.011f, 0.004f), stage.ShieldEdge).GetComponent<MeshRenderer>();
                    tick.name = $"WristShieldTick_{i}";
                    leftWristShieldTicks[i] = tick;
                }

                // ULT progress bar along upper edge of Wrist HUD
                var ultObj = stage.Shape(leftWristHud, PrimitiveType.Cube, new Vector3(0f, 0.128f, -0.006f),
                    new Vector3(0.17f, 0.007f, 0.004f), stage.ChargedHalo);
                ultObj.name = "WristUltBar";
                leftWristUltBar = ultObj.transform;
                leftWristUltRenderer = ultObj.GetComponent<MeshRenderer>();
            }
            if (!leftWristHud)
                return;
            if (leftWristHud.gameObject.activeSelf != show)
                leftWristHud.gameObject.SetActive(show);
            if (!show)
                return;

            leftWristHud.position = worldOrigin;
            if (view)
            {
                leftWristHud.rotation = ArenaSpace.SafeLookRotation(
                    leftWristHud.position - view.transform.position,
                    Vector3.up,
                    leftWristHud.rotation);
            }
            string hpStr = localPetals > 0 ? new string('♥', localPetals) : "阵亡";
            string ultStr = ultMeter >= 100f ? "大招就绪!" : $"大招 {Mathf.FloorToInt(ultMeter)}%";
            leftWristText.text = $"{hpStr} | {BuildDisplayName}\n护盾 {shieldHp}/{EffectiveMaxShield} · {ultStr}";
            leftWristText.color = ultMeter >= 100f ? PracticeStage.Gold : BuildAccentColor();
            juiceProps ??= new MaterialPropertyBlock();

            // Update Shield HP bar ticks
            if (leftWristShieldTicks != null)
            {
                int maxShd = Mathf.Clamp(EffectiveMaxShield, 1, leftWristShieldTicks.Length);
                const float totalWidth = 0.172f;
                const float gap = 0.006f;
                float tickWidth = (totalWidth - gap * (maxShd - 1)) / maxShd;
                float startX = -totalWidth * 0.5f + tickWidth * 0.5f;
                float rechargeProgress = shieldHp <= 0
                    ? Mathf.Clamp01((stageTime - shieldBrokenAt) / ShieldRechargeTime)
                    : 1f;

                for (int i = 0; i < leftWristShieldTicks.Length; i++)
                {
                    MeshRenderer tick = leftWristShieldTicks[i];
                    if (!tick)
                        continue;
                    bool visible = i < maxShd;
                    if (tick.gameObject.activeSelf != visible)
                        tick.gameObject.SetActive(visible);
                    if (!visible)
                        continue;

                    tick.transform.localPosition = new Vector3(startX + i * (tickWidth + gap), 0.056f, -0.006f);
                    bool filled = i < shieldHp;
                    Color tickCol;
                    if (filled)
                    {
                        tickCol = currentBuild == HadoBuild.Aegis
                            ? Color.Lerp(PracticeStage.ShieldBlue, PracticeStage.Cyan, 0.35f + 0.25f * Mathf.Sin(stageTime * 6f))
                            : PracticeStage.ShieldBlue;
                        tickCol.a = 0.92f;
                        tick.transform.localScale = new Vector3(tickWidth, 0.011f, 0.004f);
                    }
                    else if (shieldHp <= 0)
                    {
                        float segFilled = Mathf.Clamp01(rechargeProgress * maxShd - i);
                        float pulse = 0.45f + 0.35f * Mathf.Sin(stageTime * 10f);
                        tickCol = Color.Lerp(PracticeStage.Crimson, PracticeStage.Amber, segFilled);
                        tickCol.a = Mathf.Lerp(0.18f, 0.72f * pulse, segFilled);
                        tick.transform.localScale = new Vector3(tickWidth, 0.008f + segFilled * 0.003f, 0.004f);
                    }
                    else
                    {
                        tickCol = new Color(0.18f, 0.32f, 0.45f, 0.22f);
                        tick.transform.localScale = new Vector3(tickWidth, 0.007f, 0.004f);
                    }
                    juiceProps.SetColor(JuiceColorId, tickCol);
                    tick.SetPropertyBlock(juiceProps);
                }
            }

            // Update ULT progress bar
            if (leftWristUltBar && leftWristUltRenderer)
            {
                float u = Mathf.Clamp01(ultMeter / 100f);
                bool ready = ultMeter >= 100f;
                float barWidth = Mathf.Max(0.006f, 0.172f * u);
                leftWristUltBar.localPosition = new Vector3(-0.086f + barWidth * 0.5f, 0.128f, -0.006f);
                leftWristUltBar.localScale = new Vector3(barWidth, ready ? 0.009f : 0.0065f, 0.004f);
                Color ultCol = ready
                    ? Color.Lerp(PracticeStage.Amber, PracticeStage.Gold, 0.5f + 0.5f * Mathf.Sin(stageTime * 14f))
                    : Color.Lerp(BuildAccentColor(), PracticeStage.NeonPurple, u);
                ultCol.a = ready ? 0.95f : (0.35f + u * 0.5f);
                juiceProps.SetColor(JuiceColorId, ultCol);
                leftWristUltRenderer.SetPropertyBlock(juiceProps);
            }
        }

        private void PollDesktopJuiceInputs()
        {
            if (Input.GetKeyDown(KeyCode.Alpha1)) CycleHadoBuild(0);
            if (Input.GetKeyDown(KeyCode.Alpha2)) CycleHadoBuild(1);
            if (Input.GetKeyDown(KeyCode.Alpha3)) CycleHadoBuild(2);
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
            if (isCapturing || Finished || !started || selectedMode == ArenaMode.LanDuel)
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
            var go = stage.Shape(stage.Root, PrimitiveType.Cube, pos, Vector3.one * 0.28f, mat);
            go.name = "PowerUp Crystal";
            stage.Shape(go.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 1.55f, stage.Halo);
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
                ShowCallout("护盾与花瓣生命已回满！", PracticeStage.ShieldBlue, 1.6f);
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

            if (practiceDummyHp != prevDummyHpAudio || practiceDifficulty != prevDifficultyAudio)
            {
                audioFx.PlayUiSlider();
                prevDummyHpAudio = practiceDummyHp;
                prevDifficultyAudio = practiceDifficulty;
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
            string ultStr = ultMeter >= 100f ? "大招就绪!" : $"大招 {Mathf.FloorToInt(ultMeter)}%";
            if (lanSync != null && lanSync.InRoom)
                return $"3v3 击倒 {pveKoCount} · 生命 {localPetals}/{CurrentMaxPetals} · {BuildDisplayName} · {ultStr}";
            if (flowState == FlowState.PracticeSetup)
                return $"布阵模式 · 已放假人 {PlacedDummyCount}/3 · 血量 {practiceDummyHp}格 · 难度 {PracticeDifficultyName}";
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
