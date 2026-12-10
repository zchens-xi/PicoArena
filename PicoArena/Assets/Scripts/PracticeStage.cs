using System.Collections.Generic;
using UnityEngine;

namespace PicoArena
{
    internal enum TargetKind
    {
        Standard,
        Blast,
        Gold
    }

    internal sealed partial class PracticeStage
    {
        internal const float CourtHalfWidth = 3.55f;
        internal const float CourtMinZ = -2.95f;
        internal const float CourtMaxZ = 5.55f;
        private const float CourtMidlineZ = 1.55f;

        private readonly List<Material> palette = new List<Material>();
        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly Shader surface;
        private readonly Transform root;
        private readonly bool desktop;
        private Transform desktopVenue;
        private Transform targetStands;
        private readonly Mesh cube;
        private readonly Mesh sphere;
        private readonly Mesh cylinder;
        private readonly Mesh hexShieldMesh;
        private readonly Mesh hexFrameMesh;
        private readonly Mesh chestMesh;
        private readonly Mesh reactorCoreMesh;
        private readonly Mesh helmetMesh;
        private readonly Mesh visorMesh;
        private readonly Mesh dorsalCrestMesh;
        private readonly Mesh pauldronMesh;
        private readonly Mesh bracerMesh;
        private readonly Mesh limbSegmentMesh;
        private readonly Mesh bootMesh;
        private readonly Mesh pelvisMesh;
        private readonly Mesh backpackMesh;
        private readonly Mesh sparkBoltMesh;
        private readonly Mesh chamferedPanelMesh;
        private readonly Mesh cornerBracketsMesh;
        private readonly Mesh chevronMesh;

        private readonly Material shockwave;
        private readonly Material lightMat;
        private readonly Material blastMat;
        private readonly Material warnMat;
        private readonly Material practiceArmor;
        private readonly Material practiceJoints;
        private readonly Material practiceVisor;
        private readonly Material practiceAccent;
        private readonly Material warriorBlueArmor;
        private readonly Material warriorBlueUndersuit;
        private readonly Material warriorBlueJoints;
        private readonly Material warriorBlueGlow;
        private readonly Material warriorBlueAccent;
        private readonly Material warriorRedArmor;
        private readonly Material warriorRedUndersuit;
        private readonly Material warriorRedJoints;
        private readonly Material warriorRedGlow;
        private readonly Material warriorRedAccent;
        private readonly Material arenaColMainMat;
        private readonly Material arenaColDarkMat;
        private readonly Material arenaPadAccentBlue;
        private readonly Material arenaPadAccentRed;
        private readonly Material lightBeamBlue;
        private readonly Material lightBeamRed;
        private readonly GameObject practiceOpponentPrefab;
        private readonly GameObject cyberWarriorPrefab;
        private readonly GameObject arenaColumnPrefab;
        private readonly GameObject arenaPadPrefab;
        private readonly MaterialPropertyBlock shieldBlock = new MaterialPropertyBlock();

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int RippleOriginId = Shader.PropertyToID("_RippleOrigin");
        private static readonly int RippleColorId = Shader.PropertyToID("_RippleColor");
        private static readonly int RippleAgeId = Shader.PropertyToID("_RippleAge");
        private static readonly int CrackAmountId = Shader.PropertyToID("_CrackAmount");

        internal static readonly Color Cyan = new Color32(0, 232, 198, 255);
        internal static readonly Color Crimson = new Color32(255, 74, 38, 255);
        internal static Color PracticeMint => Cyan;
        internal static Color ShieldBlue => Cyan;
        internal static Color Amber => Titanium;
        internal static Color Gold => Titanium;
        internal static Color NeonPurple => Titanium;

        internal readonly List<PracticeTarget> Targets = new List<PracticeTarget>();
        internal Material Pulse { get; }
        internal Material ChargedPulse { get; }
        internal Material Trail { get; }
        internal Material ChargedTrail { get; }
        internal Material Spark { get; }
        internal Material Halo { get; }
        internal Material ChargedHalo { get; }
        internal Material EnemyOrb { get; }
        internal Material EnemyHalo { get; }
        internal Material SoftFlash { get; }
        internal Material ShieldSurface { get; }
        internal Material ShieldEdge { get; }
        internal Material PracticePanel { get; }
        internal Material PracticeControl { get; }
        internal Material PracticePrimary { get; }
        internal Material VrFloor { get; }
        internal Material VrWall { get; }
        internal Material VrGrid { get; }
        internal Material VrAccent { get; }
        internal Material PetalMat { get; }
        internal Material AimBeamMat { get; }
        internal Material PowerupMat { get; }
        internal Mesh CrystalMesh => prismCore;
        internal Mesh BracerMesh => bracerMesh;
        internal Mesh EnergyRingMesh => prismImpactOutline;
        internal Transform Root => root;

        private static Font uiFont;
        internal static Font UiFont
        {
            get
            {
                if (!uiFont)
                    uiFont = Resources.Load<Font>("PicoArenaChinese");
                return uiFont;
            }
        }

        internal static void ApplyUiFont(TextMesh tm)
        {
            if (!tm)
                return;
            Font f = UiFont;
            if (f)
            {
                tm.font = f;
                MeshRenderer mr = tm.GetComponent<MeshRenderer>();
                if (mr && f.material)
                    mr.sharedMaterial = f.material;
            }
        }

        private TextMesh scoreboard;
        private readonly GameObject legacyScoreBacking;
        private readonly GameObject damageFrame;
        private readonly Material damageFrameMaterial;
        private TextMesh callout;
        private readonly GameObject calloutBacking;
        private string scoreLabel;
        private float calloutUntil;
        private Transform hudHolder;
        private HadoShieldFx localShieldFx;
        private int lastKnownShieldHp = 3;
        private bool isDisposing;

        internal PracticeStage(Transform arena, Shader surface, Shader glow, Mesh cube, Mesh sphere, Mesh cylinder, bool desktop)
        {
            this.surface = surface;
            this.desktop = desktop;
            this.cube = cube;
            this.sphere = sphere;
            this.cylinder = cylinder;
            root = new GameObject("Target Practice").transform;
            root.SetParent(arena, false);

            hexShieldMesh = TrackMesh(HadoMeshFactory.CreatePrismShield(false));
            hexFrameMesh = TrackMesh(HadoMeshFactory.CreatePrismShield(true));

            chestMesh = TrackMesh(HadoMeshFactory.CreateChamferedChestMesh());
            reactorCoreMesh = TrackMesh(HadoMeshFactory.CreateReactorCoreMesh());
            helmetMesh = TrackMesh(HadoMeshFactory.CreateHelmetMesh());
            visorMesh = TrackMesh(HadoMeshFactory.CreateVisorMesh());
            dorsalCrestMesh = TrackMesh(HadoMeshFactory.CreateDorsalCrestMesh());
            pauldronMesh = TrackMesh(HadoMeshFactory.CreatePauldronMesh());
            bracerMesh = TrackMesh(HadoMeshFactory.CreateBracerMesh());
            limbSegmentMesh = TrackMesh(HadoMeshFactory.CreateLimbSegmentMesh());
            bootMesh = TrackMesh(HadoMeshFactory.CreateArmoredBootMesh());
            pelvisMesh = TrackMesh(HadoMeshFactory.CreatePelvisArmorMesh());
            backpackMesh = TrackMesh(HadoMeshFactory.CreateBackpackMesh());
            sparkBoltMesh = TrackMesh(HadoMeshFactory.CreateSparkBoltMesh());
            chamferedPanelMesh = TrackMesh(HadoMeshFactory.CreateChamferedPanelMesh());
            cornerBracketsMesh = TrackMesh(HadoMeshFactory.CreateCornerBracketsMesh());
            chevronMesh = TrackMesh(HadoMeshFactory.CreateChevronMesh());

            Shader hexShader = Shader.Find("PicoArena/Hado Hex Shield") ?? glow;
            Shader orbShader = Shader.Find("PicoArena/Hado Energy Orb") ?? surface;
            shockwave = new Material(glow);
            palette.Add(shockwave);

            InitializePrism(glow);
            Halo = CreateSoftGlow(glow, WithAlpha(Cyan, 0.44f));
            ChargedHalo = CreateSoftGlow(glow, WithAlpha(Titanium, 0.56f));
            EnemyHalo = CreateSoftGlow(glow, WithAlpha(Crimson, 0.52f));
            SoftFlash = CreateSoftGlow(glow, WithAlpha(Titanium, 0.75f));

            ShieldSurface = new Material(hexShader) { color = WithAlpha(Cyan, 0.72f) };
            palette.Add(ShieldSurface);
            ShieldEdge = CreateGlow(glow, WithAlpha(Cyan, 0.86f));
            AimBeamMat = CreateGlow(glow, WithAlpha(Cyan, 0.30f));
            PowerupMat = CreateGlow(glow, WithAlpha(Titanium, 0.88f));

            lightBeamBlue = CreateSoftGlow(glow, WithAlpha(Cyan, 0.11f));
            lightBeamRed = CreateSoftGlow(glow, WithAlpha(Crimson, 0.11f));
            Pulse = CreateOrbMat(orbShader, Titanium, Cyan, 8f, 1f, 0.028f);
            ChargedPulse = CreateOrbMat(orbShader, Titanium, Cyan, 28f, 1.12f, 0.065f);
            EnemyOrb = CreateOrbMat(orbShader, Titanium, Crimson, 9f, 1f, 0.036f);
            prismRedHeavyCore = CreateOrbMat(orbShader, Titanium, Crimson, 28f, 1.12f, 0.065f);

            Material rail = Colorize(Obsidian, 0.45f, Cyan, 0.55f, metallic: 0.65f, smoothness: 0.78f);
            Material panel = Colorize(Obsidian, 0.72f, Cyan, 0.48f, metallic: 0.52f, smoothness: 0.72f);
            Material rim = Colorize(Obsidian, 0.62f, Cyan, 0.60f, metallic: 0.70f, smoothness: 0.80f);
            lightMat = Colorize(Cyan, 0.08f, Color.white, 0.65f, pulseSpeed: 3.2f, pulseStrength: 0.08f, emissionBoost: 0.55f);
            blastMat = Colorize(Crimson, 0.12f, Titanium, 0.80f, pulseSpeed: 5.5f, pulseStrength: 0.14f, emissionBoost: 0.60f);
            warnMat = Colorize(Crimson, 0.05f, Color.white, 0.95f, pulseSpeed: 10.5f, pulseStrength: 0.26f, emissionBoost: 0.85f);
            Material warm = Colorize(Amber, 0.15f, Gold, 0.68f, pulseSpeed: 3.6f, pulseStrength: 0.10f, emissionBoost: 0.48f);
            Trail = lightMat;
            ChargedTrail = warm;
            Spark = warm;

            VrFloor = Colorize(Obsidian, 0.25f, ShieldBlue, 0.28f, metallic: 0.40f, smoothness: 0.72f);

            VrWall = Colorize(Obsidian, 0.52f, Cyan, 0.65f, rimPower: 2.4f, metallic: 0.52f, smoothness: 0.72f);

            VrGrid = Colorize(Obsidian, 0.15f, Cyan, 0.48f);
            VrAccent = Colorize(Cyan, 0.05f, Color.white, 0.75f, pulseSpeed: 3.5f, pulseStrength: 0.10f, emissionBoost: 0.55f);
            PetalMat = Colorize(Crimson, 0.06f, Titanium, 0.92f, pulseSpeed: 4.4f, pulseStrength: 0.14f, emissionBoost: 0.58f);
            PracticePanel = Colorize(Obsidian, 0.10f, Cyan, 0.22f);
            PracticeControl = Colorize(Obsidian, 0.18f, Cyan, 0.20f);
            PracticePrimary = Colorize(PracticeMint, 0.04f, Color.white, 0.35f, emissionBoost: 0.28f);

            // Upgraded Pro Tactical Cyber-Bot materials for TrainingOpponent.fbx
            practiceArmor = Colorize(Titanium, 0.74f, Crimson, 0.32f, rimPower: 2.5f, metallic: 0.42f, smoothness: 0.76f);
            practiceJoints = Colorize(Obsidian, 0.78f, Crimson, 0.28f, rimPower: 2.8f, metallic: 0.72f, smoothness: 0.68f);
            practiceVisor = Colorize(Obsidian, 0.65f, Crimson, 0.95f, rimPower: 2.0f, metallic: 0.85f, smoothness: 0.95f);
            practiceAccent = Colorize(Crimson, 0.12f, Crimson, 0.57f, pulseSpeed: 5.5f, pulseStrength: 0.18f, emissionBoost: 0.75f);

            // Bespoke Tri-Tone Cyber-Exosuit Team Armor Sets for CyberWarrior.fbx
            warriorBlueArmor = Colorize(Titanium, 0.78f, Cyan, 0.56f, rimPower: 2.5f, metallic: 0.40f, smoothness: 0.78f);
            warriorBlueUndersuit = Colorize(Obsidian, 0.80f, ShieldBlue, 0.30f, rimPower: 2.8f, metallic: 0.24f, smoothness: 0.45f);
            warriorBlueJoints = Colorize(Obsidian, 0.82f, Cyan, 0.42f, rimPower: 2.6f, metallic: 0.78f, smoothness: 0.76f);
            warriorBlueGlow = Colorize(Cyan, 0.14f, Color.white, 0.72f, pulseSpeed: 3.6f, pulseStrength: 0.09f, emissionBoost: 0.42f);
            warriorBlueAccent = Colorize(Cyan, 0.14f, Cyan, 0.68f, pulseSpeed: 4.8f, pulseStrength: 0.10f, emissionBoost: 0.38f);

            warriorRedArmor = Colorize(Titanium, 0.80f, Crimson, 0.65f, rimPower: 2.4f, metallic: 0.48f, smoothness: 0.78f);
            warriorRedUndersuit = Colorize(Obsidian, 0.82f, Crimson, 0.32f, rimPower: 2.8f, metallic: 0.26f, smoothness: 0.44f);
            warriorRedJoints = Colorize(Obsidian, 0.82f, Amber, 0.40f, rimPower: 2.6f, metallic: 0.78f, smoothness: 0.76f);
            warriorRedGlow = Colorize(Crimson, 0.14f, Titanium, 0.74f, pulseSpeed: 4.0f, pulseStrength: 0.10f, emissionBoost: 0.44f);
            warriorRedAccent = Colorize(Crimson, 0.14f, Gold, 0.68f, pulseSpeed: 5.0f, pulseStrength: 0.10f, emissionBoost: 0.40f);

            // Cyber Target Drone & Neo-Esports Arena Props materials

            arenaColMainMat = Colorize(Obsidian, 0.72f, Cyan, 0.42f, rimPower: 2.6f, metallic: 0.55f, smoothness: 0.70f);
            arenaColDarkMat = Colorize(Obsidian, 0.75f, ShieldBlue, 0.30f, rimPower: 2.8f, metallic: 0.42f, smoothness: 0.55f);
            arenaPadAccentBlue = Colorize(Cyan, 0.08f, Color.white, 0.70f, pulseSpeed: 2.8f, pulseStrength: 0.10f, emissionBoost: 0.52f);
            arenaPadAccentRed = Colorize(Crimson, 0.08f, Titanium, 0.70f, pulseSpeed: 2.8f, pulseStrength: 0.10f, emissionBoost: 0.52f);

            practiceOpponentPrefab = Resources.Load<GameObject>("Practice/TrainingOpponent");
            cyberWarriorPrefab = Resources.Load<GameObject>("Models/CyberWarrior");
            arenaColumnPrefab = Resources.Load<GameObject>("Models/ArenaColumn");
            arenaPadPrefab = Resources.Load<GameObject>("Models/ArenaPad");

            if (desktop)
                CreateDesktopVenue(rail, panel, rim, lightMat);
            else
                CreateMrFloorMarkings();

            AddTarget(new Vector3(-2.05f, 1.36f, 0.85f), 0.04f, 0.16f);
            AddTarget(new Vector3(2.05f, 1.10f, 0.98f), 0.65f, 0.18f);
            AddTarget(new Vector3(-1.06f, 1.83f, 2.25f), 1.27f, 0.24f);
            AddTarget(new Vector3(1.06f, 1.78f, 2.42f), 1.8f, 0.24f);
            AddTarget(new Vector3(0f, 1.37f, 3.05f), 2.55f, 0.30f);

            if (!desktop)
            {
                hudHolder = new GameObject("HADO Floating HUD").transform;
                hudHolder.SetParent(root, false);
                hudHolder.localPosition = Vector3.zero;

                legacyScoreBacking = TacticalPanel(hudHolder, new Vector3(0f, 2.13f, 2.38f), new Vector3(1.62f, 0.26f, 0.025f), prismBlue);
                var notice = TacticalPanel(hudHolder, new Vector3(0f, 1.86f, 2.34f), new Vector3(1.46f, 0.16f, 0.024f), prismBlue);
                scoreboard = Label("0 分", new Vector3(0f, 2.15f, 2.34f), 0.165f, Cyan, hudHolder);
                callout = Label("", new Vector3(0f, 1.86f, 2.29f), 0.145f, Titanium, hudHolder);
                damageFrameMaterial = CreateGlow(glow, Crimson);
                damageFrame = CreateMeshObject(hudHolder, "Body hit corners", cornerBracketsMesh,
                    new Vector3(0f, 1.55f, 1.6f), new Vector3(1.8f, 1.2f, 0.01f), damageFrameMaterial);
                damageFrame.SetActive(false);
                calloutBacking = notice;
                calloutBacking.SetActive(false);
            }
        }

        internal void SetActive(bool active) => root.gameObject.SetActive(active);

        internal void UpdateHudPose(Transform viewTransform, float damageFeedback = 0f)
        {
            if (desktop || !hudHolder || !viewTransform)
                return;
            bool showDamage = damageFeedback > 0f;
            if (damageFrame.activeSelf != showDamage)
                damageFrame.SetActive(showDamage);
            if (showDamage)
                damageFrameMaterial.color = WithAlpha(Crimson, 0.85f * damageFeedback);

            Vector3 playerLocal = root.InverseTransformPoint(viewTransform.position);
            Vector3 fwdLocal = root.InverseTransformDirection(viewTransform.forward);
            Vector3 flatFwd = new Vector3(fwdLocal.x, 0f, fwdLocal.z);
            if (flatFwd.sqrMagnitude < 0.0001f)
                flatFwd = Vector3.forward;
            flatFwd.Normalize();

            Quaternion targetRot = ArenaSpace.SafeLookRotation(flatFwd, Vector3.up);
            Vector3 targetPos = new Vector3(playerLocal.x, Mathf.Max(0f, playerLocal.y - 1.55f), playerLocal.z);
            float t = Mathf.Clamp01(Time.deltaTime * 5.5f);
            hudHolder.localPosition = Vector3.Lerp(hudHolder.localPosition, targetPos, t);
            hudHolder.localRotation = Quaternion.Slerp(hudHolder.localRotation, targetRot, t);
        }

        // The multiplayer world ribbon replaces only the old scoreboard. Leave
        // tracking / recovery notices, shield FX and system callouts independent.
        internal void SetMatchdayScoreVisible(bool replaced)
        {
            if (legacyScoreBacking && legacyScoreBacking.activeSelf == replaced)
                legacyScoreBacking.SetActive(!replaced);
            if (scoreboard && scoreboard.gameObject.activeSelf == replaced)
                scoreboard.gameObject.SetActive(!replaced);
        }

        internal void SetScore(int score, int seconds, int streak, float feedback,
            int shieldHp = 3, bool overdrive = false, float now = 0f, string extraLine = null, bool detectShieldBreak = true, bool lessonHud = false)
        {
            // Detect shield shatter transition even on desktop where scoreboard is null
            if (detectShieldBreak && lastKnownShieldHp > 0 && shieldHp <= 0 && !isDisposing && localShieldFx && localShieldFx.HasCachedPose)
                SpawnPrismBurst(localShieldFx.LastWorldPos, localShieldFx.LastWorldRot, 1f, true, localShieldFx.Red);
            lastKnownShieldHp = shieldHp;

            if (!scoreboard)
                return;
            string shieldGlyph = shieldHp <= 0 ? "冷却中" : new string('■', shieldHp);
            string od = overdrive ? "  [双倍积分]" : "";
            string top = streak < 2
                ? $"剩余 {seconds:00}秒 · 积分 {score} · 护盾 {shieldGlyph}{od}"
                : $"剩余 {seconds:00}秒 · 积分 {score} · 连击 ×{streak} · 护盾 {shieldGlyph}{od}";
            string label = lessonHud ? extraLine : string.IsNullOrEmpty(extraLine) ? top : $"{top}\n{extraLine}";
            if (scoreLabel != label)
            {
                scoreboard.text = label;
                scoreLabel = label;
            }
            Color baseColor = overdrive ? Gold : (seconds <= 10 ? Amber : Cyan);
            scoreboard.color = Color.Lerp(baseColor, Color.white, feedback * 0.75f);

            if (callout && now > calloutUntil && !string.IsNullOrEmpty(callout.text))
            {
                callout.text = "";
                calloutBacking.SetActive(false);
            }
        }

        internal void ShowCallout(string message, Color color, float now, float duration = 1.25f)
        {
            if (!callout)
                return;
            calloutBacking.SetActive(true);
            callout.text = message;
            callout.color = color;
            calloutUntil = now + duration;
        }

        internal GameObject CreateShieldVisual(Transform parent, bool red = false, bool local = false)
        {
            var holder = new GameObject("Aero-Prism kite shield");
            holder.transform.SetParent(parent, false);
            var fx = holder.AddComponent<HadoShieldFx>();
            fx.Red = red;
            fx.ColoredRed = red;
            if (local)
                localShieldFx = fx;
            fx.Face = CreateMeshObject(holder.transform, "Translucent folded field", hexShieldMesh, Vector3.zero,
                Vector3.one, ShieldSurface).GetComponent<MeshRenderer>();
            CreateMeshObject(holder.transform, "Obsidian shield silhouette", hexFrameMesh, Vector3.forward * 0.004f,
                Vector3.one * 1.039f, prismInk);
            fx.Edge = CreateMeshObject(holder.transform, "Continuous team edge", hexFrameMesh, Vector3.forward * 0.005f,
                Vector3.one, red ? prismRed : prismBlue).GetComponent<MeshRenderer>();
            fx.Anchors = new MeshRenderer[4];
            int[] anchorCorners = { 0, 3, 4, 7 };
            for (int i = 0; i < anchorCorners.Length; i++)
            {
                Vector2 corner = HadoMeshFactory.PrismShieldOutline[anchorCorners[i]];
                var anchor = CreateTrimmedFin(holder.transform, "Maglev anchor buckle",
                    new Vector3(corner.x * 1.10f, corner.y * 1.08f, 0.028f), new Vector3(0.13f, 0.095f, 0.14f),
                    prismInk, red ? prismRed : prismBlue);
                anchor.localRotation = Quaternion.Euler(0, 0, corner.x > 0 ? -23f : 203f);
                fx.Anchors[i] = anchor.GetChild(0).GetComponent<MeshRenderer>();
            }

            fx.Ticks = new MeshRenderer[6];
            for (int i = 0; i < fx.Ticks.Length; i++)
                fx.Ticks[i] = CreateMeshObject(holder.transform, "Shield capacity tick", prismPanel,
                    new Vector3(0f, 0.33f, 0.038f), new Vector3(0.068f, 0.022f, 0.015f),
                    red ? prismRed : prismBlue).GetComponent<MeshRenderer>();
            UpdateShieldColor(holder, 3, 3, 0f);
            holder.SetActive(false);
            return holder;
        }

        internal GameObject CreateCrystalVisual(Transform parent, Vector3 point, Vector3 scale, Material material) =>
            CreateMeshObject(parent, "Crystal", prismCore, point, scale, material);

        internal GameObject CreatePlayerOrb(Vector3 origin, Vector3 direction, float diameter, bool charged, bool red = false) =>
            CreatePrismDart(origin, direction, diameter, charged, red);

        internal GameObject CreateIncomingOrb(Vector3 origin, Vector3 direction, float diameter, bool charged, bool red = true) =>
            CreatePrismDart(origin, direction, diameter, charged, red);

        internal Transform CreatePracticeOpponentVisual(Transform parent, out MeshRenderer coreRenderer, out Animation motion)
        {
            Transform targetParent = parent ? parent : root;
            motion = null;
            if (!practiceOpponentPrefab)
                return CreateHumanoidVisual(targetParent, true, 0, out coreRenderer, out _, out _);

            var body = new GameObject("Practice Opponent").transform;
            body.SetParent(targetParent, false);
            var avatar = new GameObject("Robot Visual").transform;
            avatar.SetParent(body, false);
            GameObject model = Object.Instantiate(practiceOpponentPrefab, avatar, false);
            motion = model.GetComponentInChildren<Animation>(true);
            if (motion)
                motion.playAutomatically = false;

            Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
            {
                Object.Destroy(body.gameObject);
                motion = null;
                return CreateHumanoidVisual(targetParent, true, 0, out coreRenderer, out _, out _);
            }

            Bounds modelBounds = renderers[0].bounds;
            Bounds headAndFeet = default;
            bool foundHead = false;
            bool foundFoot = false;
            foreach (Renderer renderer in renderers)
            {
                if (renderer is SkinnedMeshRenderer smr)
                    smr.updateWhenOffscreen = true;
                modelBounds.Encapsulate(renderer.bounds);
                bool isHead = renderer.name == "Head";
                bool isFoot = renderer.name.StartsWith("Foot.", System.StringComparison.Ordinal);
                if (isHead || isFoot)
                {
                    if (foundHead || foundFoot) headAndFeet.Encapsulate(renderer.bounds);
                    else headAndFeet = renderer.bounds;
                    foundHead |= isHead;
                    foundFoot |= isFoot;
                }
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    string matName = materials[i] ? materials[i].name : "";
                    materials[i] = matName.IndexOf("Black", System.StringComparison.OrdinalIgnoreCase) >= 0 ? practiceVisor
                        : matName.IndexOf("Grey", System.StringComparison.OrdinalIgnoreCase) >= 0 ? practiceJoints : practiceArmor;
                }
                renderer.sharedMaterials = materials;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }

            if (foundHead && foundFoot)
                modelBounds = headAndFeet;
            float boundsHeight = modelBounds.size.y;
            if (boundsHeight > 0.05f)
            {
                Vector3 feet = body.InverseTransformPoint(new Vector3(modelBounds.center.x, modelBounds.min.y, modelBounds.center.z));
                float scale = 1.74f * Mathf.Max(0.01f, Mathf.Abs(body.lossyScale.y)) / boundsHeight;
                avatar.localScale = Vector3.one * scale;
                avatar.localPosition = -feet * scale;
            }

            // A rig mismatch falls back to the unmodified original training appearance.
            bool fitted = RiftRunnerSuit.TryFit(body, model);
            if (!fitted)
            {
                var armor = AddArmorFins(body, 1.36f, true);
                body.gameObject.AddComponent<PrismArmorPose>().Initialize(armor);
                CreateMeshObject(body, "Obsidian visor chassis", prismPanel, new Vector3(0f, 1.53f, 0.21f),
                    new Vector3(0.225f, 0.061f, 0.047f), prismInk);
                CreateMeshObject(body, "Enemy visor blade", prismFin, new Vector3(0f, 1.534f, 0.241f),
                    new Vector3(0.181f, 0.034f, 0.035f), prismRed);
            }
            var coreObj = CreateMeshObject(body, "Reactor Core", reactorCoreMesh, new Vector3(0f, 1.12f, 0.25f),
                new Vector3(0.17f, 0.17f, 0.11f), practiceAccent);
            if (!fitted)
                Shape(coreObj.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.25f, EnemyHalo);
            coreRenderer = coreObj.GetComponent<MeshRenderer>();
            // Keep the exact gameplay transform and SetActive timing. The custom skin
            // owns the visible charge cue; the legacy oversized crystal would obscure it.
            if (fitted) coreRenderer.enabled = false;
            return body;
        }

        internal Transform CreateHumanoidVisual(Transform parent, bool redTeam, int petalCount,
            out MeshRenderer coreRenderer, out Transform petalRing, out GameObject[] petals)
        {
            var body = new GameObject(redTeam ? "HADO Warrior (Red)" : "HADO Warrior (Blue)").transform;
            body.SetParent(parent, false);

            Material accent = redTeam ? PetalMat : VrAccent;
            Material coreMat = redTeam ? EnemyOrb : Pulse;
            Material coreAura = redTeam ? EnemyHalo : Halo;
            Material groundMat = redTeam ? EnemyHalo : ShieldEdge;

            var groundRing = CreateMeshObject(body, "Ground Anchor", prismImpactOutline, new Vector3(0f, 0.014f, 0f), Vector3.one * 0.78f, groundMat);
            groundRing.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var innerRing = CreateMeshObject(groundRing.transform, "Ground reference stripe", chevronMesh, Vector3.zero, Vector3.one * 0.42f, accent);
            var groundSpin = innerRing.AddComponent<OrbRingSpinner>();
            groundSpin.Axis = Vector3.forward;
            groundSpin.Speed = redTeam ? -45f : 45f;

            if (cyberWarriorPrefab)
            {
                // High-craft CC0 rigged Sci-Fi Cyber-Exosuit Warrior (Quaternius Spacesuit)
                var upperBody = new GameObject("UpperBody").transform;
                upperBody.SetParent(body, false);
                upperBody.localPosition = new Vector3(0f, 0.80f, 0f);

                // Keep named rig anchors for compatibility with E2E & animation hooks
                var leftLeg = new GameObject("LeftLeg").transform;
                leftLeg.SetParent(body, false);
                leftLeg.localPosition = new Vector3(-0.11f, 0.80f, 0f);
                var rightLeg = new GameObject("RightLeg").transform;
                rightLeg.SetParent(body, false);
                rightLeg.localPosition = new Vector3(0.11f, 0.80f, 0f);
                var rightArm = new GameObject("RightArm").transform;
                rightArm.SetParent(upperBody, false);
                rightArm.localPosition = new Vector3(0.26f, 0.48f, 0f);
                var leftArm = new GameObject("LeftArm").transform;
                leftArm.SetParent(upperBody, false);
                leftArm.localPosition = new Vector3(-0.26f, 0.48f, 0f);

                var avatarHolder = new GameObject("CyberWarrior Visual").transform;
                avatarHolder.SetParent(upperBody, false);
                avatarHolder.localPosition = new Vector3(0f, -0.80f, 0f);
                GameObject model = Object.Instantiate(cyberWarriorPrefab, avatarHolder, false);
                Animation anim = model.GetComponentInChildren<Animation>(true);
                if (anim)
                    anim.playAutomatically = false;

                var rig = body.gameObject.AddComponent<HumanoidRig>();
                rig.InitAnimation(anim);
                if (anim)
                    anim.Sample();

                Material mainArmor = redTeam ? warriorRedArmor : warriorBlueArmor;
                Material underSuit = redTeam ? warriorRedUndersuit : warriorBlueUndersuit;
                Material jointsMat = redTeam ? warriorRedJoints : warriorBlueJoints;
                Material neonGlow = redTeam ? warriorRedGlow : warriorBlueGlow;
                Material neonAccent = redTeam ? warriorRedAccent : warriorBlueAccent;

                Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true);
                if (renderers.Length > 0)
                {
                    Bounds b = default;
                    bool hasBounds = false;
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        Renderer r = renderers[i];
                        if (r is SkinnedMeshRenderer smr)
                            smr.updateWhenOffscreen = true;
                        if (r.bounds.size.sqrMagnitude > 1e-6f)
                        {
                            if (!hasBounds) { b = r.bounds; hasBounds = true; }
                            else b.Encapsulate(r.bounds);
                        }
                        Material[] mats = r.sharedMaterials;
                        for (int m = 0; m < mats.Length; m++)
                        {
                            string mn = mats[m] ? mats[m].name : "";
                            if (mn.IndexOf("Light_Accent", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                mats[m] = neonAccent;
                            else if (mn.IndexOf("Light", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                mats[m] = neonGlow;
                            else if (mn.IndexOf("MainDark", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                mats[m] = underSuit;
                            else if (mn.IndexOf("Grey", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                mats[m] = jointsMat;
                            else
                                mats[m] = mainArmor;
                        }
                        r.sharedMaterials = mats;
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                        r.receiveShadows = false;
                    }

                    float h = hasBounds ? b.size.y : 0f;
                    if (h > 0.05f)
                    {
                        Vector3 feetInHolder = avatarHolder.InverseTransformPoint(new Vector3(b.center.x, b.min.y, b.center.z));
                        float scale = 1.74f * Mathf.Max(0.01f, Mathf.Abs(body.lossyScale.y)) / h;
                        avatarHolder.localScale = Vector3.one * scale;
                        avatarHolder.localPosition = new Vector3(0f, -0.80f, 0f) - feetInHolder * scale;
                    }
                    else
                    {
                        Debug.LogWarning($"[PicoArena] CyberWarrior zero bounds (renderers={renderers.Length}, b={b})");
                    }
                }

                // Chest reactor core gem + soft bloom halo
                var coreObj = CreateMeshObject(upperBody, "Reactor Core", reactorCoreMesh, new Vector3(0f, 0.39f, 0.145f),
                    new Vector3(0.14f, 0.14f, 0.08f), coreMat);
                Shape(coreObj.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.15f, coreAura);
                coreRenderer = coreObj.GetComponent<MeshRenderer>();

                // HandChargeOrb with swirling plasma vortex on firing hand
                var handChargeOrb = Shape(rightArm, PrimitiveType.Sphere, new Vector3(0.02f, -0.17f, 0.42f), Vector3.one * 0.10f,
                    redTeam ? EnemyOrb : ChargedPulse);
                handChargeOrb.name = "HandChargeOrb";
                Shape(handChargeOrb.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.4f, redTeam ? EnemyHalo : ChargedHalo);
                AttachPalmVortex(handChargeOrb.transform, redTeam ? EnemyHalo : ChargedHalo, redTeam ? PetalMat : ShieldEdge);
                handChargeOrb.SetActive(false);

                AddArmorFins(upperBody, 0.55f, redTeam);
                petals = CreateLifeWings(body, redTeam, petalCount, out petalRing);

                rig.UpperBody = upperBody;
                rig.LeftLeg = leftLeg;
                rig.RightLeg = rightLeg;
                rig.RightArm = rightArm;
                rig.LeftArm = leftArm;
                rig.HandChargeOrb = handChargeOrb.transform;
                rig.AvatarRoot = avatarHolder;
                rig.BaseAvatarScale = avatarHolder.localScale;
                return body;
            }

            // Procedural fallback when Resources/Models/CyberWarrior is unavailable (e.g., isolated unit tests)
            Material armor = prismPorcelain;
            Material joint = prismInk;
            Material visor = redTeam ? EnemyOrb : VrAccent;

            Transform CreateLeg(string legName, float side)
            {
                var leg = new GameObject(legName).transform;
                leg.SetParent(body, false);
                leg.localPosition = new Vector3(side * 0.11f, 0.80f, 0f);
                CreateMeshObject(leg, "Thigh Armor", limbSegmentMesh, new Vector3(0f, -0.15f, 0f), new Vector3(0.145f, 0.21f, 0.155f), armor);
                CreateMeshObject(leg, "Knee Guard", pauldronMesh, new Vector3(0f, -0.34f, 0.055f), new Vector3(0.10f, 0.095f, 0.07f), accent);
                CreateMeshObject(leg, "Greave Armor", limbSegmentMesh, new Vector3(0f, -0.53f, -0.01f), new Vector3(0.115f, 0.20f, 0.130f), armor);
                CreateMeshObject(leg, "Armored Boot", bootMesh, new Vector3(0f, -0.755f, 0.03f), new Vector3(0.125f, 0.09f, 0.24f), armor);
                CreateMeshObject(leg, "Boot Trim", pauldronMesh, new Vector3(0f, -0.765f, 0.138f), new Vector3(0.095f, 0.030f, 0.032f), accent);
                return leg;
            }

            Transform fLeftLeg = CreateLeg("LeftLeg", -1f);
            Transform fRightLeg = CreateLeg("RightLeg", 1f);

            var fUpperBody = new GameObject("UpperBody").transform;
            fUpperBody.SetParent(body, false);
            fUpperBody.localPosition = new Vector3(0f, 0.80f, 0f);

            CreateMeshObject(fUpperBody, "Pelvis Armor", pelvisMesh, new Vector3(0f, 0.06f, 0f), new Vector3(0.32f, 0.135f, 0.20f), joint);
            CreateMeshObject(fUpperBody, "Cyber Belt", pelvisMesh, new Vector3(0f, 0.115f, 0.01f), new Vector3(0.34f, 0.042f, 0.215f), accent);
            CreateMeshObject(fUpperBody, "Abdomen Core", chestMesh, new Vector3(0f, 0.215f, 0f), new Vector3(0.28f, 0.18f, 0.185f), joint);
            CreateMeshObject(fUpperBody, "Chest Cuirass", chestMesh, new Vector3(0f, 0.405f, 0.01f), new Vector3(0.41f, 0.29f, 0.25f), armor);
            CreateMeshObject(fUpperBody, "Collar Guard", pelvisMesh, new Vector3(0f, 0.535f, 0.035f), new Vector3(0.34f, 0.048f, 0.21f), accent);
            coreRenderer = CreateMeshObject(fUpperBody, "Reactor Core", reactorCoreMesh, new Vector3(0f, 0.38f, 0.132f),
                new Vector3(0.17f, 0.17f, 0.10f), coreMat).GetComponent<MeshRenderer>();

            CreateMeshObject(fUpperBody, "Thruster Pack", backpackMesh, new Vector3(0f, 0.39f, -0.155f), new Vector3(0.27f, 0.24f, 0.13f), armor);
            CreateMeshObject(fUpperBody, "Pack Spine", dorsalCrestMesh, new Vector3(0f, 0.46f, -0.215f), new Vector3(0.18f, 0.042f, 0.035f), accent);
            for (int side = -1; side <= 1; side += 2)
            {
                var vent = CreateMeshObject(fUpperBody, "Thruster Nozzle", bracerMesh,
                    new Vector3(side * 0.082f, 0.31f, -0.195f), new Vector3(0.075f, 0.072f, 0.075f), joint);
                vent.transform.localRotation = Quaternion.Euler(-16f, 0f, 0f);
                CreateMeshObject(fUpperBody, "Thruster Core", reactorCoreMesh,
                    new Vector3(side * 0.082f, 0.255f, -0.215f), new Vector3(0.056f, 0.072f, 0.056f), accent);
            }

            CreateMeshObject(fUpperBody, "Neck Collar", limbSegmentMesh, new Vector3(0f, 0.60f, 0f), new Vector3(0.10f, 0.07f, 0.10f), joint);
            CreateMeshObject(fUpperBody, "Cyber Helmet", helmetMesh, new Vector3(0f, 0.785f, 0f), new Vector3(0.245f, 0.27f, 0.265f), armor);
            CreateMeshObject(fUpperBody, "Helmet Crest", dorsalCrestMesh, new Vector3(0f, 0.915f, -0.015f), new Vector3(0.044f, 0.085f, 0.22f), accent);

            var visorObj = CreateMeshObject(fUpperBody, "Cyber Visor", visorMesh, new Vector3(0f, 0.79f, 0.105f), new Vector3(0.22f, 0.072f, 0.092f), visor);
            visorObj.transform.localRotation = Quaternion.Euler(8f, 0f, 0f);
            var browObj = CreateMeshObject(fUpperBody, "Helmet Brow", pelvisMesh, new Vector3(0f, 0.842f, 0.095f), new Vector3(0.22f, 0.026f, 0.085f), armor);
            browObj.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);

            for (int side = -1; side <= 1; side += 2)
            {
                var earFin = CreateMeshObject(fUpperBody, "Helmet EarFin", dorsalCrestMesh,
                    new Vector3(side * 0.128f, 0.81f, -0.02f), new Vector3(0.026f, 0.135f, 0.07f), accent);
                earFin.transform.localRotation = Quaternion.Euler(-24f, 0f, -side * 14f);
                var pauldron = CreateMeshObject(fUpperBody, "Shoulder Pauldron", pauldronMesh,
                    new Vector3(side * 0.265f, 0.495f, 0f), new Vector3(0.165f, 0.13f, 0.175f), accent);
                pauldron.transform.localRotation = Quaternion.Euler(0f, 0f, -side * 16f);
            }

            var fRightArm = new GameObject("RightArm").transform;
            fRightArm.SetParent(fUpperBody, false);
            fRightArm.localPosition = new Vector3(0.26f, 0.48f, 0f);
            var rUpper = CreateMeshObject(fRightArm, "Right Upper Arm", limbSegmentMesh, new Vector3(0f, -0.15f, 0.06f), new Vector3(0.095f, 0.14f, 0.095f), armor);
            rUpper.transform.localRotation = Quaternion.Euler(32f, 0f, -10f);
            var rFore = CreateMeshObject(fRightArm, "Right Forearm Bracer", bracerMesh, new Vector3(0.01f, -0.23f, 0.22f), new Vector3(0.095f, 0.145f, 0.095f), armor);
            rFore.transform.localRotation = Quaternion.Euler(76f, 0f, 0f);
            var rCuff = CreateMeshObject(fRightArm, "Right Emitter Cuff", bracerMesh, new Vector3(0.01f, -0.21f, 0.34f), new Vector3(0.115f, 0.055f, 0.115f), accent);
            rCuff.transform.localRotation = Quaternion.Euler(76f, 0f, 0f);

            var fHandChargeOrb = Shape(fRightArm, PrimitiveType.Sphere, new Vector3(0.01f, -0.19f, 0.44f), Vector3.one * 0.10f,
                redTeam ? EnemyOrb : ChargedPulse);
            fHandChargeOrb.name = "HandChargeOrb";
            Shape(fHandChargeOrb.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.2f, redTeam ? EnemyHalo : ChargedHalo);
            AttachPalmVortex(fHandChargeOrb.transform, redTeam ? EnemyHalo : ChargedHalo, redTeam ? PetalMat : ShieldEdge);
            fHandChargeOrb.SetActive(false);

            var fLeftArm = new GameObject("LeftArm").transform;
            fLeftArm.SetParent(fUpperBody, false);
            fLeftArm.localPosition = new Vector3(-0.26f, 0.48f, 0f);
            var lUpper = CreateMeshObject(fLeftArm, "Left Upper Arm", limbSegmentMesh, new Vector3(0f, -0.16f, 0.04f), new Vector3(0.095f, 0.14f, 0.095f), armor);
            lUpper.transform.localRotation = Quaternion.Euler(20f, 0f, 12f);
            var lFore = CreateMeshObject(fLeftArm, "Left Forearm Bracer", bracerMesh, new Vector3(0.03f, -0.26f, 0.18f), new Vector3(0.092f, 0.135f, 0.092f), armor);
            lFore.transform.localRotation = Quaternion.Euler(62f, 18f, 0f);
            CreateMeshObject(fLeftArm, "Left Shield Gauntlet", pauldronMesh, new Vector3(0.07f, -0.22f, 0.28f), new Vector3(0.105f, 0.062f, 0.105f), accent);

            AddArmorFins(fUpperBody, 0.55f, redTeam);
            petals = CreateLifeWings(body, redTeam, petalCount, out petalRing);

            var fRig = body.gameObject.AddComponent<HumanoidRig>();
            fRig.UpperBody = fUpperBody;
            fRig.LeftLeg = fLeftLeg;
            fRig.RightLeg = fRightLeg;
            fRig.RightArm = fRightArm;
            fRig.LeftArm = fLeftArm;
            fRig.HandChargeOrb = fHandChargeOrb.transform;

            return body;
        }

        internal void AnimateHumanoid(Transform body, float stridePhase, float moveSpeed, float crouchRatio, float shootRecoil, float chargeRatio)
        {
            if (!body)
                return;
            var rig = body.GetComponent<HumanoidRig>();
            if (!rig)
                return;

            float crouch = Mathf.Clamp(crouchRatio, 0.55f, 1.15f);
            float legScaleY = Mathf.Clamp(crouch, 0.55f, 1.10f);
            float hipY = 0.80f * legScaleY;

            if (rig.Motion != null)
            {
                rig.UpdateSkeletal(moveSpeed, shootRecoil);
                if (rig.AvatarRoot)
                {
                    Vector3 bs = rig.BaseAvatarScale;
                    rig.AvatarRoot.localScale = new Vector3(bs.x, bs.y * Mathf.Lerp(1f, legScaleY, 0.55f), bs.z);
                }
                if (rig.UpperBody)
                    rig.UpperBody.localPosition = new Vector3(0f, hipY, 0f);
                if (rig.HandChargeOrb)
                {
                    bool showCharge = chargeRatio > 0.01f;
                    if (rig.HandChargeOrb.gameObject.activeSelf != showCharge)
                        rig.HandChargeOrb.gameObject.SetActive(showCharge);
                    if (showCharge)
                    {
                        float s = 0.06f + Mathf.Clamp01(chargeRatio) * 0.16f;
                        rig.HandChargeOrb.localScale = Vector3.one * s;
                    }
                }
                return;
            }

            if (rig.UpperBody)
                rig.UpperBody.localPosition = new Vector3(0f, hipY, 0f);

            float swing = moveSpeed > 0.05f
                ? Mathf.Sin(stridePhase) * Mathf.Clamp01(moveSpeed / 2.2f) * 26f
                : 0f;

            if (rig.LeftLeg)
            {
                rig.LeftLeg.localPosition = new Vector3(-0.11f, hipY, 0f);
                rig.LeftLeg.localScale = new Vector3(1f, legScaleY, 1f);
                rig.LeftLeg.localRotation = Quaternion.Euler(swing, 0f, 0f);
            }
            if (rig.RightLeg)
            {
                rig.RightLeg.localPosition = new Vector3(0.11f, hipY, 0f);
                rig.RightLeg.localScale = new Vector3(1f, legScaleY, 1f);
                rig.RightLeg.localRotation = Quaternion.Euler(-swing, 0f, 0f);
            }

            float recoil = Mathf.Clamp01(shootRecoil);
            if (rig.RightArm)
            {
                rig.RightArm.localPosition = new Vector3(0.26f, 0.48f, -recoil * 0.07f);
                rig.RightArm.localRotation = Quaternion.Euler(-recoil * 28f + swing * 0.22f, 0f, 0f);
            }
            if (rig.LeftArm)
            {
                rig.LeftArm.localRotation = Quaternion.Euler(-swing * 0.35f, 0f, 0f);
            }
            if (rig.HandChargeOrb)
            {
                bool showCharge = chargeRatio > 0.01f;
                if (rig.HandChargeOrb.gameObject.activeSelf != showCharge)
                    rig.HandChargeOrb.gameObject.SetActive(showCharge);
                if (showCharge)
                {
                    float s = 0.06f + Mathf.Clamp01(chargeRatio) * 0.16f;
                    rig.HandChargeOrb.localScale = Vector3.one * s;
                }
            }
        }

        internal Vector3 GetHumanoidHandWorldPosition(Transform body)
        {
            if (body)
            {
                var rig = body.GetComponent<HumanoidRig>();
                if (rig && rig.HandChargeOrb)
                    return rig.HandChargeOrb.position;
                return body.TransformPoint(new Vector3(0.27f, 1.07f, 0.42f));
            }
            return Vector3.zero;
        }

        internal void MarkShieldContact(GameObject shieldObj, Vector3 worldPoint, float now, bool parry = false)
        {
            if (!shieldObj || !shieldObj.TryGetComponent(out HadoShieldFx fx))
                return;
            Vector3 local = shieldObj.transform.InverseTransformPoint(worldPoint);
            fx.RippleOrigin = new Vector4(local.x + 0.5f, local.y + 0.5f, 0f, 0f);
            fx.RippleStartTime = now;
            fx.RippleColor = parry ? Burst : fx == localShieldFx ? ShieldBlue : Titanium;
        }

        internal void UpdateShieldColor(GameObject shieldObj, int hp, int maxHp, float now)
        {
            if (!shieldObj || !shieldObj.TryGetComponent(out HadoShieldFx fx))
                return;

            fx.LastWorldPos = shieldObj.transform.position;
            fx.LastWorldRot = shieldObj.transform.rotation;
            fx.HasCachedPose = true;
            float ratio = maxHp > 0 ? (float)hp / maxHp : 0f;
            Color team = fx.Red ? Crimson : Cyan;
            if (fx.ColoredRed != fx.Red)
            {
                Material material = fx.Red ? prismRed : prismBlue;
                fx.Edge.sharedMaterial = material;
                foreach (MeshRenderer anchor in fx.Anchors) anchor.sharedMaterial = material;
                foreach (MeshRenderer tick in fx.Ticks) tick.sharedMaterial = material;
                fx.ColoredRed = fx.Red;
            }
            shieldBlock.Clear();
            shieldBlock.SetColor(ColorId, WithAlpha(team, 0.72f));
            shieldBlock.SetColor(RippleColorId, fx.RippleColor);
            shieldBlock.SetVector(RippleOriginId, fx.RippleOrigin);
            shieldBlock.SetFloat(RippleAgeId, fx.RippleStartTime < 0f ? -10f : now - fx.RippleStartTime);
            shieldBlock.SetFloat(CrackAmountId, ratio > 0.66f ? 0f : (ratio > 0.34f ? 0.38f : 0.86f));
            fx.Face.SetPropertyBlock(shieldBlock);

            shieldBlock.Clear();
            for (int i = 0; i < fx.Anchors.Length; i++)
            {
                bool lit = i < Mathf.CeilToInt(ratio * fx.Anchors.Length);
                shieldBlock.SetColor(ColorId, lit ? team : Obsidian);
                fx.Anchors[i].SetPropertyBlock(shieldBlock);
            }
            for (int i = 0; i < fx.Ticks.Length; i++)
            {
                var tick = fx.Ticks[i];
                tick.gameObject.SetActive(i < maxHp);
                tick.transform.localPosition = new Vector3((i - (maxHp - 1) * 0.5f) * 0.086f, 0.33f, 0.038f);
                shieldBlock.SetColor(ColorId, i < hp ? team : Obsidian);
                tick.SetPropertyBlock(shieldBlock);
            }
        }

        internal MeshRenderer HitRing(Transform parent, bool enemyAccent = false)
        {
            var item = CreateMeshObject(parent, "Prism impact outline", prismImpactOutline, Vector3.zero, Vector3.one, shockwave);
            if (parent && parent.name == "Hit feedback")
            {
                var arc = CreateMeshObject(item.transform, "Crossed prism impulse", prismImpactOutline,
                    Vector3.zero, Vector3.one * 0.96f, enemyAccent ? prismEnemyImpact : ShieldEdge);
                var burst = arc.AddComponent<HadoArcBurst>();
                burst.SpinSpeed = 520f;
            }
            return item.GetComponent<MeshRenderer>();
        }

        internal GameObject CreateGauntletEmitter(Transform parent, Material mat)
        {
            var frame = CreateMeshObject(parent, "Obsidian emitter frame", prismPanel, Vector3.zero,
                new Vector3(0.10f, 0.125f, 0.045f), mat);
            for (int side = -1; side <= 1; side += 2)
            {
                var plate = CreateMeshObject(parent, "Ceramic gauntlet plate", prismFin,
                    new Vector3(side * 0.045f, 0.027f, -0.01f), new Vector3(0.041f, 0.089f, 0.044f), prismFacetCeramic);
                plate.transform.localRotation = Quaternion.Euler(17f, side * -28f, side * -22f);
            }
            return frame;
        }

        private void AttachPalmVortex(Transform chargeGo, Material finMat, Material edgeMat)
        {
            var holder = new GameObject("Charge rotor").transform;
            holder.SetParent(chargeGo, false);
            var spin = holder.gameObject.AddComponent<OrbRingSpinner>();
            spin.Axis = Vector3.forward;
            spin.Speed = -270f;
            for (int i = 0; i < 3; i++)
            {
                Quaternion radial = Quaternion.Euler(0f, 0f, i * 120f);
                var fin = CreateTrimmedFin(holder, "Charge vane", radial * Vector3.right * 0.52f,
                    new Vector3(0.64f, 0.72f, 0.31f), finMat, edgeMat);
                fin.localRotation = radial * Quaternion.Euler(48f, 22f, 0f);
            }
        }

        private static GameObject CreateMeshObject(Transform parent, string name, Mesh mesh, Vector3 point, Vector3 scale, Material material)
        {
            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(parent, false);
            go.transform.localPosition = point;
            go.transform.localScale = scale;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        private void CreateMrFloorMarkings()
        {
            // Subtle tactical floor chevrons along forward center lane for MR depth orientation
            for (int i = 0; i < 3; i++)
            {
                float z = 0.25f + i * 1.15f;
                CreateMeshObject(root, $"MR Court Chevron {i}", chevronMesh, new Vector3(0f, 0.004f, z),
                    new Vector3(0.75f, 0.008f, 0.40f), ShieldEdge);
            }
        }

        private void CreateDesktopVenue(Material rail, Material panel, Material rim, Material light)
        {
            // Preserve arena-local transforms while grouping the desktop-only venue for capture.
            desktopVenue = new GameObject("Desktop venue").transform;
            desktopVenue.SetParent(root, false);
            int first = root.childCount;
            CreateRoom(rail, panel, rim, light);
            while (root.childCount > first)
                root.GetChild(first).SetParent(desktopVenue, false);
            targetStands = new GameObject("Target launch pads").transform;
            targetStands.SetParent(desktopVenue, false);
        }

        internal void SetPracticeLaunchPadsVisible(bool visible)
        {
            if (targetStands && targetStands.gameObject.activeSelf != visible)
                targetStands.gameObject.SetActive(visible);
        }

        internal void SetPreviewVenue(bool visible)
        {
            if (desktopVenue)
                desktopVenue.gameObject.SetActive(visible);
        }

        private void CreateRoom(Material rail, Material panel, Material rim, Material light)
        {
            Material floor = Colorize(Obsidian, 0.30f, ShieldBlue, 0.25f, metallic: 0.45f, smoothness: 0.86f);
            floor.SetFloat("_FloorMode", 1.0f);
            Material wall = Colorize(Obsidian, 0.62f, ShieldBlue, 0.26f, metallic: 0.35f, smoothness: 0.65f);
            wall.SetFloat("_TechGridStrength", 0.04f);

            // Reflective architectural cyber-court slab
            Box(root, new Vector3(0f, -0.10f, 1.25f), new Vector3(9.4f, 0.16f, 13.4f), floor);

            // Extend the cross-court rails slightly past the sidelines so they overlap.
            const float crossCourtRailWidth = 2f * CourtHalfWidth + 0.04f;
            Box(root, new Vector3(0f, -0.008f, CourtMidlineZ), new Vector3(crossCourtRailWidth, 0.016f, 0.052f), light);
            Box(root, new Vector3(0f, -0.008f, CourtMaxZ), new Vector3(crossCourtRailWidth, 0.016f, 0.044f), arenaPadAccentRed);
            Box(root, new Vector3(0f, -0.008f, CourtMinZ), new Vector3(crossCourtRailWidth, 0.016f, 0.044f), arenaPadAccentBlue);

            for (int i = 0; i < 3; i++)
            {
                float z = -0.35f + i * 0.90f;
                CreateMeshObject(root, $"Court Chevron {i}", chevronMesh, new Vector3(0f, -0.004f, z),
                    new Vector3(0.95f, 0.010f, 0.45f), ShieldEdge);
            }
            var centerReticle = CreateMeshObject(root, "Center court perimeter", prismImpactOutline, new Vector3(0f, -0.003f, 1.55f),
                Vector3.one * 1.75f, ShieldEdge);
            centerReticle.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var centerInner = CreateMeshObject(root, "Center court index", prismImpactOutline, new Vector3(0f, -0.002f, 1.55f),
                Vector3.one * 0.56f, light);
            centerInner.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

            // Back stadium end-wall + architectural upper gantry
            Box(root, new Vector3(0f, 2.2f, 6.05f), new Vector3(9.4f, 4.4f, 0.18f), wall);
            Box(root, new Vector3(0f, 0.04f, 5.86f), new Vector3(8.5f, 0.032f, 0.12f), arenaPadAccentRed);

            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * CourtHalfWidth;
                // Dual-zone sideline neon rails (Blue half & Red half)
                Box(root, new Vector3(x, 0.035f, (CourtMinZ + CourtMidlineZ) * 0.5f),
                    new Vector3(0.052f, 0.028f, CourtMidlineZ - CourtMinZ), arenaPadAccentBlue);
                Box(root, new Vector3(x, 0.035f, (CourtMidlineZ + CourtMaxZ) * 0.5f),
                    new Vector3(0.052f, 0.028f, CourtMaxZ - CourtMidlineZ), arenaPadAccentRed);

                // Side architectural walls & low armored parapet bench
                Box(root, new Vector3(side * 4.35f, 2.0f, 1.8f), new Vector3(0.18f, 4.2f, 9.6f), wall);
                Box(root, new Vector3(side * 3.98f, 0.24f, 1.35f), new Vector3(0.48f, 0.38f, 9.2f), panel);
                Box(root, new Vector3(side * 4.18f, 1.05f, 1.85f), new Vector3(0.036f, 0.032f, 8.4f), rail);
                Box(root, new Vector3(side * 4.18f, 3.35f, 1.85f), new Vector3(0.036f, 0.042f, 8.4f), rim);

                // Sculpted CC0 Sci-Fi Arena Columns + recessed neon beacons + soft volumetric light beams
                for (int bay = 0; bay < 4; bay++)
                {
                    float z = -1.9f + bay * 2.15f;
                    bool redHalf = z >= 1.55f;
                    Material bayNeon = redHalf ? arenaPadAccentRed : arenaPadAccentBlue;

                    if (arenaColumnPrefab)
                    {
                        var colHolder = new GameObject($"Arena Column {side}_{bay}").transform;
                        colHolder.SetParent(root, false);
                        colHolder.localPosition = new Vector3(side * 4.08f, 0f, z);
                        colHolder.localRotation = Quaternion.Euler(0f, side > 0 ? -90f : 90f, 0f);
                        InstantiateStaticProp(arenaColumnPrefab, colHolder, 3.95f, arenaColMainMat, arenaColDarkMat, bayNeon);
                    }
                    else
                    {
                        Box(root, new Vector3(side * 4.12f, 1.97f, z), new Vector3(0.34f, 3.92f, 0.20f), panel);
                    }

                    // Recessed vertical stadium light strip
                    Box(root, new Vector3(side * 3.84f, 2.05f, z), new Vector3(0.032f, 2.15f, 0.065f), bayNeon);
                }

                // Corner cyber energy pylons
                var pylon = CreateCrystalVisual(root, new Vector3(side * 3.55f, 0.32f, 5.45f), Vector3.one * 0.22f, arenaPadAccentRed);
                Shape(pylon.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 2.1f, EnemyHalo);
            }

        }

        private void AddTarget(Vector3 center, float phase, float swayX)
        {
            var target = new GameObject("Prism target drone").transform;
            target.SetParent(root, false);
            target.localPosition = center;
            const float radius = 0.45f;

            CreateMeshObject(target, "Obsidian flight chassis", prismCore, Vector3.zero,
                new Vector3(0.67f, 0.46f, 0.53f), prismInk).transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            CreateMeshObject(target, "Ceramic faceted shell", chestMesh, new Vector3(0f, 0.018f, -0.031f),
                new Vector3(0.54f, 0.30f, 0.31f), prismPorcelain);
            CreateMeshObject(target, "Dark optic surround", prismPanel, new Vector3(0f, 0.01f, -0.188f),
                new Vector3(0.292f, 0.105f, 0.079f), prismInk);
            var accents = new List<Renderer>(3);
            var optic = CreateMeshObject(target, "Vermilion slit optic", prismFin, new Vector3(0f, 0.010f, -0.231f),
                new Vector3(0.242f, 0.094f, 0.044f), prismRed);
            accents.Add(optic.GetComponent<MeshRenderer>());

            for (int side = -1; side <= 1; side += 2)
            {
                var wing = CreateTrimmedFin(target, "Ceramic swept flight plate", new Vector3(side * 0.302f, 0.034f, 0.035f),
                    new Vector3(0.35f, 0.163f, 0.25f), prismPorcelain, prismRed);
                wing.localRotation = Quaternion.Euler(-9f, side > 0 ? 24f : 156f, side * 21f);
                accents.Add(wing.GetChild(0).GetComponent<MeshRenderer>());
            }

            if (desktop)
            {
                var pad = new GameObject("Vermilion launch pad").transform;
                pad.SetParent(targetStands, false);
                pad.localPosition = new Vector3(center.x, 0.07f, center.z + 0.04f);
                if (arenaPadPrefab)
                    InstantiateStaticProp(arenaPadPrefab, pad, 0.32f, prismPorcelain, prismInk, prismRed, maxFootprint: 0.78f);
                else
                    CreateMeshObject(pad, "Pad roof", prismPanel, Vector3.zero, new Vector3(0.58f, 0.40f, 0.10f), prismInk)
                        .transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                CreateMeshObject(pad, "Vermilion ground field", prismImpactOutline, Vector3.up * 0.032f,
                    Vector3.one * 0.72f, arenaPadAccentRed).transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            }

            // The shot and collision radius still use the target's original center and dimensions.
            Targets.Add(new PracticeTarget(target, center, radius, phase, swayX,
                accents.ToArray(), prismRed, blastMat, prismRed, warnMat));
        }

        private static void InstantiateStaticProp(GameObject prefab, Transform holder, float targetHeight,
            Material mainMat, Material darkMat, Material accentMat, float maxFootprint = 0f)
        {
            var scalePivot = new GameObject("Prop Scale Pivot").transform;
            scalePivot.SetParent(holder, false);
            GameObject inst = Object.Instantiate(prefab, scalePivot, false);
            Renderer[] renderers = inst.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                return;

            Bounds b = default;
            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r.bounds.size.sqrMagnitude > 1e-6f)
                {
                    if (!hasBounds) { b = r.bounds; hasBounds = true; }
                    else b.Encapsulate(r.bounds);
                }
                Material[] mats = r.sharedMaterials;
                for (int m = 0; m < mats.Length; m++)
                {
                    string mn = mats[m] ? mats[m].name : "";
                    if (mn.IndexOf("Accent", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        mats[m] = accentMat;
                    else if (mn.IndexOf("Dark", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        mats[m] = darkMat;
                    else
                        mats[m] = mainMat;
                }
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }

            if (!hasBounds)
                return;
            float scale = b.size.y > 0.01f ? (targetHeight / b.size.y) : 1f;
            if (maxFootprint > 0.01f)
            {
                float fp = Mathf.Max(b.size.x, b.size.z);
                if (fp > 0.01f)
                    scale = Mathf.Min(scale, maxFootprint / fp);
            }
            Vector3 baseLocal = holder.InverseTransformPoint(new Vector3(b.center.x, b.min.y, b.center.z));
            scalePivot.localScale = Vector3.one * scale;
            scalePivot.localPosition = -baseLocal * scale;
        }

        internal GameObject Shape(Transform parent, PrimitiveType primitive, Vector3 point, Vector3 scale, Material material)
        {
            Mesh chosen;
            bool attachCornerBrackets = false;

            if (primitive == PrimitiveType.Cube)
            {
                if (material == PowerupMat)
                {
                    chosen = prismCore;
                }
                else if (material == Spark)
                {
                    chosen = sparkBoltMesh;
                }
                else if (parent && parent.name.StartsWith("Btn_") && material == VrWall && scale.y >= 0.08f)
                {
                    chosen = chamferedPanelMesh;
                    attachCornerBrackets = true;
                }
                else if ((material == VrFloor || material == VrWall) && scale.z <= 0.09f && scale.x >= 0.18f && scale.y >= 0.08f)
                {
                    chosen = chamferedPanelMesh;
                    attachCornerBrackets = true;
                }
                else
                {
                    chosen = cube;
                }
            }
            else if (primitive == PrimitiveType.Sphere)
            {
                chosen = material == Halo || material == ChargedHalo || material == EnemyHalo || material == SoftFlash ||
                    material == Pulse || material == ChargedPulse || material == EnemyOrb ? prismCore : sphere;
            }
            else
            {
                chosen = cylinder;
            }

            var shape = new GameObject(primitive.ToString(), typeof(MeshFilter), typeof(MeshRenderer));
            shape.GetComponent<MeshFilter>().sharedMesh = chosen;
            shape.transform.SetParent(parent, false);
            shape.transform.localPosition = point;
            shape.transform.localScale = scale;
            var renderer = shape.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;

            if (attachCornerBrackets)
                CreateMeshObject(shape.transform, "Corner Brackets", cornerBracketsMesh, Vector3.zero, Vector3.one, VrAccent);

            return shape;
        }

        private MeshRenderer Box(Transform parent, Vector3 point, Vector3 scale, Material material) =>
            Shape(parent, PrimitiveType.Cube, point, scale, material).GetComponent<MeshRenderer>();

        private MeshRenderer Cylinder(Transform parent, Vector3 point, float diameter, float depth, Material material, bool faceCamera = true)
        {
            var item = Shape(parent, PrimitiveType.Cylinder, point, new Vector3(diameter, depth * 0.5f, diameter), material);
            if (faceCamera)
                item.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            return item.GetComponent<MeshRenderer>();
        }

        private TextMesh Label(string value, Vector3 point, float size, Color color, Transform parent = null)
        {
            var label = new GameObject(value, typeof(TextMesh)).GetComponent<TextMesh>();
            label.transform.SetParent(parent ? parent : root, false);
            label.transform.localPosition = point;
            ApplyUiFont(label);
            label.text = value;
            label.color = color;
            label.fontStyle = FontStyle.Bold;
            label.fontSize = 62;
            label.characterSize = size * 0.08f;
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            return label;
        }

        private Material Colorize(Color color, float shade = 0.65f, Color? rimColor = null, float rimStrength = 0.35f,
            float rimPower = 2.8f, float pulseSpeed = 0f, float pulseStrength = 0f, float emissionBoost = 0f,
            float metallic = 0.35f, float smoothness = 0.58f)
        {
            var material = new Material(surface) { color = color };
            material.SetFloat("_Shade", shade);
            material.SetFloat("_Metallic", metallic);
            material.SetFloat("_Smoothness", smoothness);
            material.SetColor("_RimColor", rimColor ?? Cyan);
            material.SetFloat("_RimStrength", rimStrength);
            material.SetFloat("_RimPower", rimPower);
            material.SetFloat("_PulseSpeed", pulseSpeed);
            material.SetFloat("_PulseStrength", pulseStrength);
            material.SetFloat("_EmissionBoost", emissionBoost);
            palette.Add(material);
            return material;
        }

        private Material CreateSoftGlow(Shader glow, Color color, float falloff = 2.4f, float pulseSpeed = 0f, float pulseAmount = 0f)
        {
            var material = new Material(glow) { color = color };
            material.SetFloat("_SoftGlow", 1.0f);
            material.SetFloat("_SoftFalloff", falloff);
            material.SetFloat("_PulseSpeed", pulseSpeed);
            material.SetFloat("_PulseAmount", pulseAmount);
            palette.Add(material);
            return material;
        }

        private Material CreateOrbMat(Shader orbShader, Color coreColor, Color rimColor, float speed, float intensity, float pulseAmp)
        {
            var material = new Material(orbShader) { color = coreColor };
            material.SetColor("_RimColor", rimColor);
            material.SetFloat("_TurbulenceSpeed", speed);
            material.SetFloat("_Intensity", intensity);
            material.SetFloat("_PulseAmp", pulseAmp);
            palette.Add(material);
            return material;
        }

        private Material CreateGlow(Shader glow, Color color, float fresnelBoost = 0f, float fresnelPower = 2.0f,
            float pulseSpeed = 0f, float pulseAmount = 0f, float scanDensity = 0f, float scanStrength = 0f)
        {
            var material = new Material(glow) { color = color };
            material.SetFloat("_FresnelBoost", fresnelBoost);
            material.SetFloat("_FresnelPower", fresnelPower);
            material.SetFloat("_PulseSpeed", pulseSpeed);
            material.SetFloat("_PulseAmount", pulseAmount);
            material.SetFloat("_ScanlineDensity", scanDensity);
            material.SetFloat("_ScanlineStrength", scanStrength);
            palette.Add(material);
            return material;
        }

        private Mesh TrackMesh(Mesh mesh)
        {
            if (mesh)
                ownedMeshes.Add(mesh);
            return mesh;
        }

        internal void Dispose()
        {
            isDisposing = true;
            if (root)
                Object.Destroy(root.gameObject);
            for (int i = 0; i < ownedMeshes.Count; i++)
            {
                if (ownedMeshes[i])
                    Object.Destroy(ownedMeshes[i]);
            }
            ownedMeshes.Clear();
            foreach (Material material in palette)
            {
                if (material)
                    Object.Destroy(material);
            }
            palette.Clear();
        }
    }

    internal sealed class PracticeTarget
    {
        internal readonly Transform Body;
        internal readonly float Radius;
        private readonly Vector3 center;
        private readonly float phase;
        private readonly float swayX;
        private readonly Renderer[] accents;
        private readonly Material defaultAccent;
        private readonly Material blastAccent;
        private readonly Material goldAccent;
        private readonly Material warnAccent;
        private bool warning;

        internal TargetKind Kind { get; private set; }
        internal float VisibleAt { get; private set; }
        internal bool IsVisible => Body.gameObject.activeSelf;

        internal PracticeTarget(Transform body, Vector3 center, float radius, float phase, float swayX,
            Renderer[] accents, Material defaultAccent, Material blastAccent, Material goldAccent, Material warnAccent)
        {
            Body = body;
            this.center = center;
            Radius = radius;
            this.phase = phase;
            this.swayX = swayX;
            this.accents = accents;
            this.defaultAccent = defaultAccent;
            this.blastAccent = blastAccent;
            this.goldAccent = goldAccent;
            this.warnAccent = warnAccent;
        }

        internal void Reset()
        {
            VisibleAt = 0f;
            warning = false;
            Kind = TargetKind.Standard;
            ApplyAccent();
            Body.localPosition = center;
            Body.localScale = Vector3.one;
            Body.gameObject.SetActive(true);
        }

        internal void SetKind(TargetKind kind)
        {
            Kind = kind;
            Body.localScale = kind == TargetKind.Gold ? Vector3.one * 0.86f : Vector3.one;
            ApplyAccent();
        }

        internal void SetWarning(bool active)
        {
            if (warning == active)
                return;
            warning = active;
            ApplyAccent();
        }

        internal void Advance(float time, bool dynamicMotion, bool overdrive)
        {
            if (time < VisibleAt)
                return;
            if (!IsVisible)
            {
                Body.gameObject.SetActive(true);
                warning = false;
                ApplyAccent();
            }
            float speed = overdrive ? 2.4f : 1.8f;
            float lift = Mathf.Sin(time * speed + phase) * 0.11f;
            float slide = dynamicMotion
                ? Mathf.Sin(time * (Kind == TargetKind.Gold ? 2.6f : 1.15f) + phase * 1.7f) * (Kind == TargetKind.Gold ? swayX * 2.2f : swayX)
                : 0f;
            Body.localPosition = center + new Vector3(slide, lift, 0f);
        }

        internal void Hit(float time, TargetKind nextKind)
        {
            VisibleAt = time + 2.2f;
            warning = false;
            Kind = nextKind;
            Body.localScale = nextKind == TargetKind.Gold ? Vector3.one * 0.86f : Vector3.one;
            Body.gameObject.SetActive(false);
        }

        private void ApplyAccent()
        {
            Material mat = warning
                ? warnAccent
                : Kind == TargetKind.Blast ? blastAccent
                : Kind == TargetKind.Gold ? goldAccent
                : defaultAccent;
            foreach (Renderer r in accents)
            {
                if (r)
                    r.sharedMaterial = mat;
            }
        }
    }

    internal sealed class HumanoidRig : MonoBehaviour
    {
        internal Transform UpperBody;
        internal Transform LeftLeg;
        internal Transform RightLeg;
        internal Transform RightArm;
        internal Transform LeftArm;
        internal Transform HandChargeOrb;
        internal Transform AvatarRoot;
        internal Vector3 BaseAvatarScale = Vector3.one;
        internal Animation Motion;

        private string idleClip;
        private string runClip;
        private string shootClip;
        private string activeClip;

        internal void InitAnimation(Animation anim)
        {
            Motion = anim;
            if (!anim)
                return;
            foreach (AnimationState st in anim)
            {
                if (string.IsNullOrEmpty(st.name))
                    continue;
                if (st.name.IndexOf("Idle_Gun_Pointing", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    idleClip = st.name;
                    st.wrapMode = WrapMode.Loop;
                }
                else if (string.IsNullOrEmpty(idleClip) && st.name.IndexOf("Idle", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    idleClip = st.name;
                    st.wrapMode = WrapMode.Loop;
                }
                else if (st.name.IndexOf("Run_Shoot", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    runClip = st.name;
                    st.wrapMode = WrapMode.Loop;
                }
                else if (string.IsNullOrEmpty(runClip) && (st.name.IndexOf("Run", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || st.name.IndexOf("Walk", System.StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    runClip = st.name;
                    st.wrapMode = WrapMode.Loop;
                }
                else if (st.name.IndexOf("Gun_Shoot", System.StringComparison.OrdinalIgnoreCase) >= 0
                    || st.name.IndexOf("Punch_Right", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    shootClip = st.name;
                    st.wrapMode = WrapMode.Once;
                }
            }
            if (!string.IsNullOrEmpty(idleClip))
            {
                anim.Play(idleClip);
                activeClip = idleClip;
            }
        }

        internal void UpdateSkeletal(float moveSpeed, float shootRecoil)
        {
            if (!Motion)
                return;
            string desired = shootRecoil > 0.35f && !string.IsNullOrEmpty(shootClip) ? shootClip
                : (moveSpeed > 0.22f && !string.IsNullOrEmpty(runClip) ? runClip : idleClip);
            if (!string.IsNullOrEmpty(desired) && (activeClip != desired || !Motion.isPlaying))
            {
                Motion.CrossFade(desired, 0.14f);
                activeClip = desired;
            }
        }
    }

    internal sealed class OrbRingSpinner : MonoBehaviour
    {
        internal Vector3 Axis = Vector3.up;
        internal float Speed = 280f;
        internal bool EmitFlightWhoosh;

        private bool hasLastPos;
        private Vector3 lastPos;
        private float nextWhooshAt;

        private void Update()
        {
            float dt = Time.deltaTime;
            transform.Rotate(Axis, Speed * dt, Space.Self);

            if (!EmitFlightWhoosh || dt <= 0.0001f)
                return;

            Vector3 pos = transform.position;
            if (!hasLastPos)
            {
                hasLastPos = true;
                lastPos = pos;
                return;
            }

            float speed = (pos - lastPos).magnitude / dt;
            lastPos = pos;

            float now = Time.unscaledTime;
            if (speed > 2.5f && now >= nextWhooshAt)
            {
                Camera cam = Camera.main;
                float dist = cam ? Vector3.Distance(pos, cam.transform.position) : 2.5f;
                if (dist < 4.5f)
                {
                    nextWhooshAt = now + 0.24f;
                    ArenaAudio.Active?.PlayOrbFlightWhoosh(pos, speed);
                }
            }
        }
    }

    internal sealed class HadoShieldFx : MonoBehaviour
    {
        internal bool Red;
        internal bool ColoredRed;
        internal Vector3 LastWorldPos;
        internal Quaternion LastWorldRot;
        internal bool HasCachedPose;
        internal Color RippleColor;
        internal float RippleStartTime = -10f;
        internal Vector4 RippleOrigin = new Vector4(0.5f, 0.5f, 0f, 0f);
        internal MeshRenderer Face;
        internal MeshRenderer Edge;
        internal MeshRenderer[] Anchors;
        internal MeshRenderer[] Ticks;
    }

    internal sealed class HadoArcBurst : MonoBehaviour
    {
        internal float SpinSpeed = 480f;

        private void Update()
        {
            transform.Rotate(Vector3.forward, SpinSpeed * Time.deltaTime, Space.Self);
        }
    }

    internal sealed class ShieldShatterEffect : MonoBehaviour
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private float duration;

        private Transform[] shards;
        private Vector3[] velocities;
        private Vector3[] spins;
        private Vector3[] baseScales;
        private MeshRenderer[] renderers;
        private Color baseColor;
        private bool shield;
        private MaterialPropertyBlock props;
        private float age;

        internal void Init(Transform[] shards, Vector3[] velocities, Vector3[] spins,
            MeshRenderer[] renderers, Color color, bool shield, float lifetime)
        {
            duration = lifetime;
            this.shards = shards;
            this.velocities = velocities;
            this.spins = spins;
            baseScales = new Vector3[shards.Length];
            for (int i = 0; i < shards.Length; i++) baseScales[i] = shards[i].localScale;
            this.shield = shield;
            this.renderers = renderers;
            baseColor = color;
        }

        private static Color BurstTint(float progress) =>
            Color.Lerp(PracticeStage.Burst, PracticeStage.Titanium, Mathf.Clamp01(progress * 4f));

        private void Update()
        {
            float dt = Time.deltaTime;
            age += dt;
            if (age >= duration)
            {
                Destroy(gameObject);
                return;
            }

            float p = age / duration;
            props ??= new MaterialPropertyBlock();

            if (shards != null)
            {
                for (int i = 0; i < shards.Length; i++)
                {
                    if (!shards[i])
                        continue;
                    velocities[i].y -= 3.2f * dt;
                    shards[i].localPosition += velocities[i] * dt;
                    shards[i].Rotate(spins[i] * dt, Space.Self);
                    shards[i].localScale = baseScales[i] * (1f - p * 0.7f);
                }
            }

            for (int i = 0; i < renderers.Length; i++)
            {
                if (!renderers[i])
                    continue;
                Color highlight = shield && i % 3 == 0 ? BurstTint(p) : PracticeStage.Titanium;
                Color color = Color.Lerp(baseColor, highlight, shield ? 0.88f : 0.47f);
                props.SetColor(ColorId, PracticeStage.WithAlpha(color, (1f - p) * 0.92f));
                renderers[i].SetPropertyBlock(props);
            }
        }
    }
}
