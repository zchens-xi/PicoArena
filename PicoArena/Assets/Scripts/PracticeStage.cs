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

    internal sealed class PracticeStage
    {
        private readonly List<Material> palette = new List<Material>();
        private readonly List<Mesh> ownedMeshes = new List<Mesh>();
        private readonly Shader surface;
        private readonly Transform root;
        private readonly bool desktop;
        private readonly Mesh cube;
        private readonly Mesh sphere;
        private readonly Mesh cylinder;
        private readonly Mesh ring;
        private readonly Mesh hexShieldMesh;
        private readonly Mesh hexFrameMesh;
        private readonly Mesh crystalMesh;
        private readonly Mesh segmentedRingMesh;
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
        private readonly Mesh petalMesh;
        private readonly Mesh targetDroneMesh;
        private readonly Mesh energyRingMesh;
        private readonly Mesh taperedWakeMesh;
        private readonly Mesh sparkBoltMesh;
        private readonly Mesh electricArcRingMesh;
        private readonly Mesh chamferedPanelMesh;
        private readonly Mesh cornerBracketsMesh;
        private readonly Mesh chevronMesh;

        private readonly Material shockwave;
        private readonly Material lightMat;
        private readonly Material blastMat;
        private readonly Material goldMat;
        private readonly Material warnMat;
        private readonly Material orbTrailMat;
        private readonly Material orbChargedTrailMat;
        private readonly Material enemyOrbTrailMat;
        private readonly MaterialPropertyBlock shieldBlock = new MaterialPropertyBlock();

        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int RippleOriginId = Shader.PropertyToID("_RippleOrigin");
        private static readonly int RippleAgeId = Shader.PropertyToID("_RippleAge");
        private static readonly int CrackAmountId = Shader.PropertyToID("_CrackAmount");

        internal static readonly Color Cyan = new Color32(96, 251, 222, 255);
        internal static readonly Color Amber = new Color32(255, 179, 108, 255);
        internal static readonly Color Crimson = new Color32(255, 76, 98, 255);
        internal static readonly Color Gold = new Color32(255, 224, 92, 255);
        internal static readonly Color ShieldBlue = new Color32(84, 212, 255, 255);
        internal static readonly Color NeonPurple = new Color32(214, 112, 255, 255);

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
        internal Material ShieldSurface { get; }
        internal Material ShieldEdge { get; }
        internal Material VrFloor { get; }
        internal Material VrWall { get; }
        internal Material VrGrid { get; }
        internal Material VrAccent { get; }
        internal Material PetalMat { get; }
        internal Material AimBeamMat { get; }
        internal Material PowerupMat { get; }
        internal Mesh CrystalMesh => crystalMesh;
        internal Mesh BracerMesh => bracerMesh;
        internal Mesh EnergyRingMesh => energyRingMesh;
        internal Transform Root => root;

        private static Font uiFont;
        internal static Font UiFont
        {
            get
            {
                if (!uiFont)
                    uiFont = Resources.Load<Font>("Fonts/ChineseFont");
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
        private TextMesh callout;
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

            ring = TrackMesh(CreateRing());
            hexShieldMesh = TrackMesh(HadoMeshFactory.CreateCurvedHexDomeShieldMesh());
            hexFrameMesh = TrackMesh(HadoMeshFactory.CreateCurvedHexDomeFrameMesh());
            crystalMesh = TrackMesh(CreateCrystalMesh());
            segmentedRingMesh = TrackMesh(CreateSegmentedRingMesh());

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
            petalMesh = TrackMesh(HadoMeshFactory.CreateHadoPetalMesh());
            targetDroneMesh = TrackMesh(HadoMeshFactory.CreateTargetDroneMesh());
            energyRingMesh = TrackMesh(HadoMeshFactory.CreateEnergyRingMesh());
            taperedWakeMesh = TrackMesh(HadoMeshFactory.CreateTaperedOrbWakeMesh());
            sparkBoltMesh = TrackMesh(HadoMeshFactory.CreateSparkBoltMesh());
            electricArcRingMesh = TrackMesh(HadoMeshFactory.CreateElectricArcRingMesh());
            chamferedPanelMesh = TrackMesh(HadoMeshFactory.CreateChamferedPanelMesh());
            cornerBracketsMesh = TrackMesh(HadoMeshFactory.CreateCornerBracketsMesh());
            chevronMesh = TrackMesh(HadoMeshFactory.CreateChevronMesh());

            Shader hexShader = Shader.Find("PicoArena/Hado Hex Shield") ?? glow;
            shockwave = new Material(glow);
            palette.Add(shockwave);

            Halo = CreateGlow(glow, new Color(0.16f, 0.95f, 1f, 0.24f), fresnelBoost: 1.45f, fresnelPower: 1.8f, pulseSpeed: 4.0f, pulseAmount: 0.12f);
            ChargedHalo = CreateGlow(glow, new Color(1f, 0.74f, 0.22f, 0.36f), fresnelBoost: 1.65f, fresnelPower: 1.7f, pulseSpeed: 6.5f, pulseAmount: 0.16f);
            EnemyHalo = CreateGlow(glow, new Color(1f, 0.20f, 0.34f, 0.38f), fresnelBoost: 1.55f, fresnelPower: 1.8f, pulseSpeed: 7.5f, pulseAmount: 0.18f);

            ShieldSurface = CreateGlow(hexShader, new Color(0.24f, 0.84f, 1f, 0.34f), fresnelBoost: 1.55f, fresnelPower: 2.1f, pulseSpeed: 3.2f, pulseAmount: 0.09f, scanDensity: 44f, scanStrength: 0.16f);
            ShieldSurface.SetFloat("_HexMode", 1.0f);
            ShieldSurface.SetFloat("_HexScale", 7.5f);
            ShieldSurface.SetFloat("_RippleAge", -10.0f);
            ShieldSurface.SetFloat("_CrackAmount", 0.0f);
            ShieldSurface.SetColor("_CrackColor", Crimson);

            ShieldEdge = CreateGlow(glow, new Color(0.58f, 0.97f, 1f, 0.86f), fresnelBoost: 0.55f, fresnelPower: 2.2f, pulseSpeed: 4.5f, pulseAmount: 0.12f);
            AimBeamMat = CreateGlow(glow, new Color(0.35f, 0.96f, 1f, 0.32f), fresnelBoost: 0.35f, fresnelPower: 2.0f, pulseSpeed: 6.0f, pulseAmount: 0.12f);
            PowerupMat = CreateGlow(glow, new Color(0.86f, 0.42f, 1f, 0.90f), fresnelBoost: 1.35f, fresnelPower: 1.9f, pulseSpeed: 5.2f, pulseAmount: 0.18f);

            orbTrailMat = CreateGlow(glow, new Color(Cyan.r, Cyan.g, Cyan.b, 0.68f), fresnelBoost: 0.4f, fresnelPower: 1.5f, pulseSpeed: 8.0f, pulseAmount: 0.14f);
            orbTrailMat.SetFloat("_TrailFade", 1.0f);
            orbChargedTrailMat = CreateGlow(glow, new Color(Gold.r, Gold.g, Gold.b, 0.84f), fresnelBoost: 0.5f, fresnelPower: 1.4f, pulseSpeed: 10.0f, pulseAmount: 0.18f);
            orbChargedTrailMat.SetFloat("_TrailFade", 1.0f);
            enemyOrbTrailMat = CreateGlow(glow, new Color(Crimson.r, Crimson.g, Crimson.b, 0.72f), fresnelBoost: 0.45f, fresnelPower: 1.5f, pulseSpeed: 9.0f, pulseAmount: 0.16f);
            enemyOrbTrailMat.SetFloat("_TrailFade", 1.0f);

            Material rail = Colorize(new Color32(42, 133, 125, 255), 0.25f, Cyan, 0.42f);
            Material panel = Colorize(new Color32(18, 36, 54, 255), 0.65f, Cyan, 0.45f);
            Material rim = Colorize(new Color32(29, 88, 106, 255), 0.55f, Cyan, 0.55f);
            lightMat = Colorize(Cyan, 0.08f, Color.white, 0.55f, pulseSpeed: 3.2f, pulseStrength: 0.08f, emissionBoost: 0.18f);
            blastMat = Colorize(Crimson, 0.12f, new Color(1f, 0.65f, 0.72f, 1f), 0.70f, pulseSpeed: 5.5f, pulseStrength: 0.14f, emissionBoost: 0.22f);
            goldMat = Colorize(Gold, 0.06f, Color.white, 0.75f, pulseSpeed: 4.8f, pulseStrength: 0.12f, emissionBoost: 0.24f);
            warnMat = Colorize(new Color32(255, 50, 72, 255), 0.05f, Color.white, 0.85f, pulseSpeed: 9.5f, pulseStrength: 0.24f, emissionBoost: 0.30f);
            Material warm = Colorize(Amber, 0.15f, Gold, 0.60f, pulseSpeed: 3.6f, pulseStrength: 0.10f, emissionBoost: 0.16f);
            Material face = Colorize(new Color32(12, 45, 58, 255), 0.28f, Cyan, 0.38f);
            Pulse = Colorize(new Color32(224, 255, 248, 255), 0.06f, Cyan, 0.75f, pulseSpeed: 6.0f, pulseStrength: 0.10f, emissionBoost: 0.35f);
            ChargedPulse = Colorize(new Color32(255, 240, 178, 255), 0.04f, Gold, 0.85f, pulseSpeed: 7.5f, pulseStrength: 0.14f, emissionBoost: 0.40f);
            Trail = lightMat;
            ChargedTrail = warm;
            Spark = warm;
            EnemyOrb = Colorize(new Color32(255, 86, 108, 255), 0.06f, new Color(1f, 0.75f, 0.55f, 1f), 0.90f, pulseSpeed: 7.2f, pulseStrength: 0.16f, emissionBoost: 0.28f);

            VrFloor = Colorize(new Color32(8, 16, 32, 255), 0.14f, ShieldBlue, 0.26f);
            VrFloor.SetFloat("_TechGridStrength", 0.09f);
            VrFloor.SetFloat("_ScanlineStrength", 0.05f);

            VrWall = Colorize(new Color32(13, 25, 48, 255), 0.40f, Cyan, 0.62f, rimPower: 2.5f);
            VrWall.SetFloat("_TechGridStrength", 0.08f);
            VrWall.SetFloat("_ScanlineStrength", 0.04f);

            VrGrid = Colorize(new Color32(24, 66, 98, 255), 0.08f, Cyan, 0.45f);
            VrAccent = Colorize(new Color32(0, 232, 255, 255), 0.04f, Color.white, 0.68f, pulseSpeed: 3.5f, pulseStrength: 0.10f, emissionBoost: 0.22f);
            PetalMat = Colorize(new Color32(255, 58, 120, 255), 0.05f, new Color(1f, 0.78f, 0.90f, 1f), 0.85f, pulseSpeed: 4.4f, pulseStrength: 0.14f, emissionBoost: 0.22f);

            if (desktop)
                CreateRoom(rail, panel, rim, lightMat, warm);
            else
                CreateMrFloorMarkings();

            AddTarget(new Vector3(-2.05f, 1.36f, 0.85f), 0.04f, panel, rim, lightMat, face, 0.16f);
            AddTarget(new Vector3(2.05f, 1.10f, 0.98f), 0.65f, panel, rim, lightMat, face, 0.18f);
            AddTarget(new Vector3(-1.06f, 1.83f, 2.25f), 1.27f, panel, rim, lightMat, face, 0.24f);
            AddTarget(new Vector3(1.06f, 1.78f, 2.42f), 1.8f, panel, rim, lightMat, face, 0.24f);
            AddTarget(new Vector3(0f, 1.37f, 3.05f), 2.55f, panel, rim, warm, face, 0.30f);

            if (!desktop)
            {
                hudHolder = new GameObject("HADO Floating HUD").transform;
                hudHolder.SetParent(root, false);
                hudHolder.localPosition = Vector3.zero;

                var hudBacking = CreateMeshObject(hudHolder, "HUD Frame", chamferedPanelMesh, new Vector3(0f, 2.13f, 2.38f),
                    new Vector3(1.52f, 0.26f, 0.025f), VrFloor);
                CreateMeshObject(hudBacking.transform, "Corner Brackets", cornerBracketsMesh, Vector3.zero, Vector3.one, VrAccent);

                scoreboard = Label("0 分", new Vector3(0f, 2.15f, 2.34f), 0.165f, Cyan, hudHolder);
                callout = Label("", new Vector3(0f, 1.86f, 2.29f), 0.145f, Gold, hudHolder);
            }
        }

        internal void SetActive(bool active) => root.gameObject.SetActive(active);

        internal void UpdateHudPose(Transform viewTransform)
        {
            if (desktop || !hudHolder || !viewTransform)
                return;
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

        internal void SetScore(int score, int seconds, int streak, float feedback,
            int shieldHp = 3, bool overdrive = false, float now = 0f, string extraLine = null)
        {
            // Detect shield shatter transition even on desktop where scoreboard is null
            if (lastKnownShieldHp > 0 && shieldHp <= 0 && !isDisposing && localShieldFx && localShieldFx.HasCachedPose)
                SpawnShieldShatterBurst(localShieldFx.LastWorldPos, localShieldFx.LastWorldRot);
            lastKnownShieldHp = shieldHp;

            if (!scoreboard)
                return;
            string shieldGlyph = shieldHp <= 0 ? "冷却中" : new string('■', shieldHp);
            string od = overdrive ? "  [双倍积分]" : "";
            string top = streak < 2
                ? $"剩余 {seconds:00}秒 · 积分 {score} · 护盾 {shieldGlyph}{od}"
                : $"剩余 {seconds:00}秒 · 积分 {score} · 连击 ×{streak} · 护盾 {shieldGlyph}{od}";
            string label = string.IsNullOrEmpty(extraLine) ? top : $"{top}\n{extraLine}";
            if (scoreLabel != label)
            {
                scoreboard.text = label;
                scoreLabel = label;
            }
            Color baseColor = overdrive ? Gold : (seconds <= 10 ? Amber : Cyan);
            scoreboard.color = Color.Lerp(baseColor, Color.white, feedback * 0.75f);

            if (callout && now > calloutUntil && !string.IsNullOrEmpty(callout.text))
                callout.text = "";
        }

        internal void ShowCallout(string message, Color color, float now, float duration = 1.25f)
        {
            if (!callout)
                return;
            callout.text = message;
            callout.color = color;
            calloutUntil = now + duration;
        }

        internal GameObject CreateShieldVisual(Transform parent)
        {
            var holder = new GameObject("Energy Shield");
            holder.transform.SetParent(parent, false);

            var fill = CreateMeshObject(holder.transform, "Shield Fill", hexShieldMesh, Vector3.zero, Vector3.one, ShieldSurface);
            fill.GetComponent<MeshRenderer>().sharedMaterial = ShieldSurface;

            CreateMeshObject(holder.transform, "Shield Hex Frame", hexFrameMesh, Vector3.zero, Vector3.one, ShieldEdge);
            CreateMeshObject(holder.transform, "Shield Ring", ring, new Vector3(0f, 0f, 0.006f), Vector3.one * 0.565f, ShieldEdge);
            CreateMeshObject(holder.transform, "Shield Outer Reticle", segmentedRingMesh, new Vector3(0f, 0f, -0.012f), Vector3.one * 1.13f, ShieldSurface);

            holder.AddComponent<HadoShieldFx>();
            holder.SetActive(false);
            return holder;
        }

        internal GameObject CreateCrystalVisual(Transform parent, Vector3 point, Vector3 scale, Material material) =>
            CreateMeshObject(parent, "Crystal", crystalMesh, point, scale, material);

        internal Transform CreateHumanoidVisual(Transform parent, bool redTeam, int petalCount,
            out MeshRenderer coreRenderer, out Transform petalRing, out GameObject[] petals)
        {
            var body = new GameObject(redTeam ? "HADO Warrior (Red)" : "HADO Warrior (Blue)").transform;
            body.SetParent(parent, false);

            Material armor = VrWall;
            Material joint = VrFloor;
            Material accent = redTeam ? PetalMat : VrAccent;
            Material visor = redTeam ? EnemyOrb : VrAccent;
            Material coreMat = redTeam ? EnemyOrb : Pulse;
            Material groundMat = redTeam ? EnemyHalo : ShieldEdge;

            // Subtle glowing ground anchor ring at y = 0.012
            var groundRing = CreateMeshObject(body, "Ground Anchor", segmentedRingMesh, new Vector3(0f, 0.014f, 0f), Vector3.one * 0.72f, groundMat);
            groundRing.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

            // Pivoted LeftLeg & RightLeg (hip pivot at y = 0.80, soles at y = 0.00)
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

            Transform leftLeg = CreateLeg("LeftLeg", -1f);
            Transform rightLeg = CreateLeg("RightLeg", 1f);

            // UpperBody pivot at hip height y = 0.80 (compresses smoothly on crouch)
            var upperBody = new GameObject("UpperBody").transform;
            upperBody.SetParent(body, false);
            upperBody.localPosition = new Vector3(0f, 0.80f, 0f);

            // Pelvis, glowing cyber belt & ribbed abdomen
            CreateMeshObject(upperBody, "Pelvis Armor", pelvisMesh, new Vector3(0f, 0.06f, 0f), new Vector3(0.32f, 0.135f, 0.20f), joint);
            CreateMeshObject(upperBody, "Cyber Belt", pelvisMesh, new Vector3(0f, 0.115f, 0.01f), new Vector3(0.34f, 0.042f, 0.215f), accent);
            CreateMeshObject(upperBody, "Abdomen Core", chestMesh, new Vector3(0f, 0.215f, 0f), new Vector3(0.28f, 0.18f, 0.185f), joint);

            // Sculpted chamfered chest cuirass + collar trim + faceted glowing reactor core (world y = 1.18)
            CreateMeshObject(upperBody, "Chest Cuirass", chestMesh, new Vector3(0f, 0.405f, 0.01f), new Vector3(0.41f, 0.29f, 0.25f), armor);
            CreateMeshObject(upperBody, "Collar Guard", pelvisMesh, new Vector3(0f, 0.535f, 0.035f), new Vector3(0.34f, 0.048f, 0.21f), accent);
            coreRenderer = CreateMeshObject(upperBody, "Reactor Core", reactorCoreMesh, new Vector3(0f, 0.38f, 0.132f),
                new Vector3(0.17f, 0.17f, 0.10f), coreMat).GetComponent<MeshRenderer>();

            // Faceted thruster backpack
            CreateMeshObject(upperBody, "Thruster Pack", backpackMesh, new Vector3(0f, 0.39f, -0.155f), new Vector3(0.27f, 0.24f, 0.13f), armor);
            CreateMeshObject(upperBody, "Pack Spine", dorsalCrestMesh, new Vector3(0f, 0.46f, -0.215f), new Vector3(0.18f, 0.042f, 0.035f), accent);
            for (int side = -1; side <= 1; side += 2)
            {
                var vent = CreateMeshObject(upperBody, "Thruster Nozzle", bracerMesh,
                    new Vector3(side * 0.082f, 0.31f, -0.195f), new Vector3(0.075f, 0.072f, 0.075f), joint);
                vent.transform.localRotation = Quaternion.Euler(-16f, 0f, 0f);
                CreateMeshObject(upperBody, "Thruster Core", reactorCoreMesh,
                    new Vector3(side * 0.082f, 0.255f, -0.215f), new Vector3(0.056f, 0.072f, 0.056f), accent);
            }

            // Neck, sleek cyber helmet, dorsal crest fin, wrap-around visor & ear-fins (head center world y = 1.58)
            CreateMeshObject(upperBody, "Neck Collar", limbSegmentMesh, new Vector3(0f, 0.60f, 0f), new Vector3(0.10f, 0.07f, 0.10f), joint);
            CreateMeshObject(upperBody, "Cyber Helmet", helmetMesh, new Vector3(0f, 0.785f, 0f), new Vector3(0.245f, 0.27f, 0.265f), armor);
            CreateMeshObject(upperBody, "Helmet Crest", dorsalCrestMesh, new Vector3(0f, 0.915f, -0.015f), new Vector3(0.044f, 0.085f, 0.22f), accent);

            var visorObj = CreateMeshObject(upperBody, "Cyber Visor", visorMesh, new Vector3(0f, 0.79f, 0.105f), new Vector3(0.22f, 0.072f, 0.092f), visor);
            visorObj.transform.localRotation = Quaternion.Euler(8f, 0f, 0f);
            var browObj = CreateMeshObject(upperBody, "Helmet Brow", pelvisMesh, new Vector3(0f, 0.842f, 0.095f), new Vector3(0.22f, 0.026f, 0.085f), armor);
            browObj.transform.localRotation = Quaternion.Euler(12f, 0f, 0f);

            for (int side = -1; side <= 1; side += 2)
            {
                var earFin = CreateMeshObject(upperBody, "Helmet EarFin", dorsalCrestMesh,
                    new Vector3(side * 0.128f, 0.81f, -0.02f), new Vector3(0.026f, 0.135f, 0.07f), accent);
                earFin.transform.localRotation = Quaternion.Euler(-24f, 0f, -side * 14f);
            }

            // Sculpted shoulder pauldrons
            for (int side = -1; side <= 1; side += 2)
            {
                var pauldron = CreateMeshObject(upperBody, "Shoulder Pauldron", pauldronMesh,
                    new Vector3(side * 0.265f, 0.495f, 0f), new Vector3(0.165f, 0.13f, 0.175f), accent);
                pauldron.transform.localRotation = Quaternion.Euler(0f, 0f, -side * 16f);
            }

            // Pivoted RightArm (shoulder at (0.26, 0.48, 0)) + HandChargeOrb with vortex rings
            var rightArm = new GameObject("RightArm").transform;
            rightArm.SetParent(upperBody, false);
            rightArm.localPosition = new Vector3(0.26f, 0.48f, 0f);
            var rUpper = CreateMeshObject(rightArm, "Right Upper Arm", limbSegmentMesh, new Vector3(0f, -0.15f, 0.06f), new Vector3(0.095f, 0.14f, 0.095f), armor);
            rUpper.transform.localRotation = Quaternion.Euler(32f, 0f, -10f);
            var rFore = CreateMeshObject(rightArm, "Right Forearm Bracer", bracerMesh, new Vector3(0.01f, -0.23f, 0.22f), new Vector3(0.095f, 0.145f, 0.095f), armor);
            rFore.transform.localRotation = Quaternion.Euler(76f, 0f, 0f);
            var rCuff = CreateMeshObject(rightArm, "Right Emitter Cuff", bracerMesh, new Vector3(0.01f, -0.21f, 0.34f), new Vector3(0.115f, 0.055f, 0.115f), accent);
            rCuff.transform.localRotation = Quaternion.Euler(76f, 0f, 0f);

            var handChargeOrb = Shape(rightArm, PrimitiveType.Sphere, new Vector3(0.01f, -0.19f, 0.44f), Vector3.one * 0.10f,
                redTeam ? EnemyOrb : ChargedPulse);
            handChargeOrb.name = "HandChargeOrb";
            Shape(handChargeOrb.transform, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 1.9f, redTeam ? EnemyHalo : ChargedHalo);
            AttachPalmVortex(handChargeOrb.transform, redTeam ? EnemyHalo : ChargedHalo, redTeam ? PetalMat : ShieldEdge);
            handChargeOrb.SetActive(false);

            // Pivoted LeftArm (shoulder at (-0.26, 0.48, 0))
            var leftArm = new GameObject("LeftArm").transform;
            leftArm.SetParent(upperBody, false);
            leftArm.localPosition = new Vector3(-0.26f, 0.48f, 0f);
            var lUpper = CreateMeshObject(leftArm, "Left Upper Arm", limbSegmentMesh, new Vector3(0f, -0.16f, 0.04f), new Vector3(0.095f, 0.14f, 0.095f), armor);
            lUpper.transform.localRotation = Quaternion.Euler(20f, 0f, 12f);
            var lFore = CreateMeshObject(leftArm, "Left Forearm Bracer", bracerMesh, new Vector3(0.03f, -0.26f, 0.18f), new Vector3(0.092f, 0.135f, 0.092f), armor);
            lFore.transform.localRotation = Quaternion.Euler(62f, 18f, 0f);
            CreateMeshObject(leftArm, "Left Shield Gauntlet", pauldronMesh, new Vector3(0.07f, -0.22f, 0.28f), new Vector3(0.105f, 0.062f, 0.105f), accent);

            // Orbiting sculpted lotus-blade HADO armor petals around chest (world y = 1.18)
            petalRing = new GameObject("HADO Petals").transform;
            petalRing.SetParent(upperBody, false);
            petalRing.localPosition = new Vector3(0f, 0.38f, 0.23f);

            int count = Mathf.Max(0, petalCount);
            petals = new GameObject[count];
            for (int p = 0; p < count; p++)
            {
                float deg = p * (360f / count);
                float rad = deg * Mathf.Deg2Rad;
                Vector3 offset = new Vector3(Mathf.Cos(rad) * 0.35f, Mathf.Sin(rad) * 0.35f, 0f);
                var petal = CreateMeshObject(petalRing, $"HADO Petal {p + 1}", petalMesh, offset, new Vector3(0.115f, 0.165f, 0.055f), accent);
                petal.transform.localRotation = Quaternion.Euler(0f, 0f, deg - 90f);
                petals[p] = petal;
            }

            var rig = body.gameObject.AddComponent<HumanoidRig>();
            rig.UpperBody = upperBody;
            rig.LeftLeg = leftLeg;
            rig.RightLeg = rightLeg;
            rig.RightArm = rightArm;
            rig.LeftArm = leftArm;
            rig.HandChargeOrb = handChargeOrb.transform;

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

        internal void UpdateShieldColor(GameObject shieldObj, int hp, int maxHp, float now)
        {
            if (!shieldObj)
                return;

            var fx = shieldObj.GetComponent<HadoShieldFx>();
            if (!fx)
                fx = shieldObj.AddComponent<HadoShieldFx>();

            if (shieldObj.transform.parent == root)
                localShieldFx = fx;
            fx.LastWorldPos = shieldObj.transform.position;
            fx.LastWorldRot = shieldObj.transform.rotation;
            fx.HasCachedPose = true;

            if (fx.LastHp > hp && fx.LastHp > 0)
            {
                fx.RippleStartTime = now;
                float ang = (now * 7.3f) % (Mathf.PI * 2f);
                float r = 0.22f;
                fx.RippleOrigin = new Vector4(0.5f + Mathf.Cos(ang) * r, 0.5f + Mathf.Sin(ang) * r, 0f, 0f);
            }
            else if (fx.LastHp < 0)
            {
                fx.RippleStartTime = now;
                fx.RippleOrigin = new Vector4(0.5f, 0.5f, 0f, 0f);
            }
            fx.LastHp = hp;

            float ratio = maxHp > 0 ? (float)hp / maxHp : 0f;
            float pulse = 0.5f + 0.5f * Mathf.Sin(now * 16f);
            Color tint = hp <= 1
                ? Color.Lerp(Crimson, new Color(1f, 0.52f, 0.62f, 1f), pulse)
                : ratio <= 0.55f
                    ? Amber
                    : ShieldBlue;

            float crackAmount = ratio > 0.66f ? 0f : (ratio > 0.34f ? 0.38f : 0.86f);
            float rippleAge = fx.RippleStartTime >= 0f ? Mathf.Max(0f, now - fx.RippleStartTime) : -10f;

            MeshRenderer[] renderers = shieldObj.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer r = renderers[i];
                if (!r)
                    continue;
                bool isSurface = r.sharedMaterial == ShieldSurface;
                float alpha = isSurface
                    ? (hp <= 1 ? 0.32f + 0.18f * pulse : 0.34f)
                    : (hp <= 1 ? 0.80f + 0.18f * pulse : 0.88f);
                shieldBlock.Clear();
                shieldBlock.SetColor(ColorId, new Color(tint.r, tint.g, tint.b, alpha));
                if (isSurface)
                {
                    shieldBlock.SetVector(RippleOriginId, fx.RippleOrigin);
                    shieldBlock.SetFloat(RippleAgeId, rippleAge);
                    shieldBlock.SetFloat(CrackAmountId, crackAmount);
                }
                r.SetPropertyBlock(shieldBlock);
            }
        }

        internal void AttachOrbRings(Transform orb, bool charged)
        {
            if (!orb)
                return;

            var ringA = CreateMeshObject(orb, "OrbRingA", energyRingMesh, Vector3.zero,
                Vector3.one * (charged ? 0.78f : 0.68f), charged ? ChargedHalo : ShieldEdge);
            ringA.transform.localRotation = Quaternion.Euler(65f, 25f, 0f);
            var spinnerA = ringA.AddComponent<OrbRingSpinner>();
            spinnerA.Axis = new Vector3(0.35f, 0.90f, 0.25f).normalized;
            spinnerA.Speed = charged ? 410f : 290f;
            spinnerA.EmitFlightWhoosh = true;

            var ringB = CreateMeshObject(orb, "OrbRingB", segmentedRingMesh, Vector3.zero,
                Vector3.one * (charged ? 1.76f : 1.44f), charged ? ShieldEdge : Halo);
            ringB.transform.localRotation = Quaternion.Euler(-55f, 65f, 35f);
            var spinnerB = ringB.AddComponent<OrbRingSpinner>();
            spinnerB.Axis = new Vector3(-0.80f, 0.30f, 0.52f).normalized;
            spinnerB.Speed = charged ? -460f : -340f;

            // Suppress raw cube tail from ArenaPractice.cs and attach tapered plasma wake ribbon
            MeshRenderer orbRend = orb.GetComponent<MeshRenderer>();
            bool isEnemy = orbRend && orbRend.sharedMaterial == EnemyOrb;
            Material wakeMat = charged ? orbChargedTrailMat : (isEnemy ? enemyOrbTrailMat : orbTrailMat);
            var orbFx = orb.gameObject.AddComponent<HadoOrbFx>();
            orbFx.Init(taperedWakeMesh, wakeMat, charged);
        }

        internal MeshRenderer HitRing(Transform parent)
        {
            var item = CreateMeshObject(parent, "Impact ring", ring, Vector3.zero, Vector3.one, shockwave);
            if (parent && parent.name == "Hit feedback")
            {
                var arc = CreateMeshObject(item.transform, "Impact Arc Burst", electricArcRingMesh,
                    Vector3.zero, Vector3.one * 0.96f, ShieldEdge);
                var burst = arc.AddComponent<HadoArcBurst>();
                burst.SpinSpeed = 520f;
            }
            return item.GetComponent<MeshRenderer>();
        }

        internal GameObject CreateGauntletEmitter(Transform parent, Material mat) =>
            CreateMeshObject(parent, "Gauntlet Emitter", bracerMesh, Vector3.zero, new Vector3(0.088f, 0.048f, 0.088f), mat);

        private void SpawnShieldShatterBurst(Vector3 worldPos, Quaternion worldRot)
        {
            if (isDisposing || !root)
                return;
            var burstGo = new GameObject("Shield Shatter Burst");
            burstGo.transform.SetParent(root, false);
            burstGo.transform.SetPositionAndRotation(worldPos, worldRot);

            var effect = burstGo.AddComponent<ShieldShatterEffect>();
            const int shardCount = 14;
            var shards = new Transform[shardCount];
            var vels = new Vector3[shardCount];
            var spins = new Vector3[shardCount];
            var renderers = new MeshRenderer[shardCount + 1];

            for (int i = 0; i < shardCount; i++)
            {
                float angle = (i / (float)shardCount) * Mathf.PI * 2f + (i % 2) * 0.22f;
                float ringR = (i % 3 == 0) ? 0.14f : 0.34f;
                Vector3 localOffset = new Vector3(Mathf.Cos(angle) * ringR, Mathf.Sin(angle) * ringR, 0.06f);
                var shard = CreateMeshObject(burstGo.transform, $"ShatterShard_{i}", crystalMesh, localOffset,
                    new Vector3(0.055f, 0.085f, 0.032f), i % 3 == 0 ? ShieldEdge : PowerupMat);
                shard.transform.localRotation = Quaternion.Euler(i * 37f, i * 53f, angle * Mathf.Rad2Deg);
                shards[i] = shard.transform;
                vels[i] = new Vector3(Mathf.Cos(angle) * (1.8f + (i % 3) * 0.65f),
                    Mathf.Sin(angle) * (1.6f + (i % 2) * 0.55f) + 0.35f,
                    0.95f + (i % 3) * 0.45f);
                spins[i] = new Vector3(240f + i * 25f, -310f + i * 19f, 190f);
                renderers[i] = shard.GetComponent<MeshRenderer>();
            }

            var ringGo = CreateMeshObject(burstGo.transform, "Shatter Shock Ring", electricArcRingMesh,
                Vector3.zero, Vector3.one * 0.42f, ShieldEdge);
            renderers[shardCount] = ringGo.GetComponent<MeshRenderer>();
            effect.Init(shards, vels, spins, ringGo.transform, renderers, Crimson);
        }

        private void AttachPalmVortex(Transform chargeGo, Material ringMatA, Material ringMatB)
        {
            if (!chargeGo)
                return;
            var vA = CreateMeshObject(chargeGo, "VortexRingA", energyRingMesh, Vector3.zero, Vector3.one * 1.18f, ringMatA);
            vA.transform.localRotation = Quaternion.Euler(48f, 18f, 0f);
            var sA = vA.AddComponent<OrbRingSpinner>();
            sA.Axis = Vector3.forward;
            sA.Speed = 480f;

            var vB = CreateMeshObject(chargeGo, "VortexRingB", segmentedRingMesh, Vector3.zero, Vector3.one * 2.35f, ringMatB);
            vB.transform.localRotation = Quaternion.Euler(-42f, 55f, 20f);
            var sB = vB.AddComponent<OrbRingSpinner>();
            sB.Axis = Vector3.forward;
            sB.Speed = -560f;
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

        private static Mesh CreateCrystalMesh()
        {
            const int sides = 6;
            const float radius = 0.46f;
            const float halfHeight = 0.78f;

            var verts = new Vector3[sides * 6];
            var tris = new int[sides * 6];
            Vector3 top = new Vector3(0f, halfHeight, 0f);
            Vector3 bot = new Vector3(0f, -halfHeight, 0f);

            var eq = new Vector3[sides];
            for (int i = 0; i < sides; i++)
            {
                float a = Mathf.PI * 2f * i / sides;
                eq[i] = new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius);
            }

            int v = 0;
            for (int i = 0; i < sides; i++)
            {
                Vector3 p0 = eq[i];
                Vector3 p1 = eq[(i + 1) % sides];

                verts[v] = top;
                verts[v + 1] = p1;
                verts[v + 2] = p0;
                tris[v] = v;
                tris[v + 1] = v + 1;
                tris[v + 2] = v + 2;
                v += 3;

                verts[v] = bot;
                verts[v + 1] = p0;
                verts[v + 2] = p1;
                tris[v] = v;
                tris[v + 1] = v + 1;
                tris[v + 2] = v + 2;
                v += 3;
            }

            var mesh = new Mesh { name = "Cyber Crystal", vertices = verts, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateSegmentedRingMesh()
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();

            void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int start = verts.Count;
                verts.Add(a);
                verts.Add(b);
                verts.Add(c);
                verts.Add(d);
                tris.Add(start);
                tris.Add(start + 1);
                tris.Add(start + 2);
                tris.Add(start);
                tris.Add(start + 2);
                tris.Add(start + 3);
            }

            const int arcSubdivisions = 7;
            const float arcSpanDeg = 56f;
            const float outerR = 0.505f;
            const float innerR = 0.460f;
            for (int q = 0; q < 4; q++)
            {
                float startDeg = q * 90f + 45f - arcSpanDeg * 0.5f;
                for (int s = 0; s < arcSubdivisions; s++)
                {
                    float a0 = (startDeg + arcSpanDeg * s / arcSubdivisions) * Mathf.Deg2Rad;
                    float a1 = (startDeg + arcSpanDeg * (s + 1) / arcSubdivisions) * Mathf.Deg2Rad;
                    Vector3 d0 = new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0f);
                    Vector3 d1 = new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0f);
                    AddQuad(d0 * outerR, d1 * outerR, d1 * innerR, d0 * innerR);
                }
            }

            for (int q = 0; q < 4; q++)
            {
                float a = q * 90f * Mathf.Deg2Rad;
                Vector3 dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                Vector3 perp = new Vector3(-dir.y, dir.x, 0f) * 0.022f;
                AddQuad(dir * 0.425f - perp, dir * 0.535f - perp, dir * 0.535f + perp, dir * 0.425f + perp);
            }

            var mesh = new Mesh { name = "Cyber Target Ring" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateRing()
        {
            const int segments = 48;
            var vertices = new Vector3[segments * 2];
            var indices = new int[segments * 6];
            for (int i = 0; i < segments; i++)
            {
                float angle = Mathf.PI * 2f * i / segments;
                Vector3 edge = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                int current = i * 2;
                int next = (current + 2) % vertices.Length;
                vertices[current] = edge;
                vertices[current + 1] = edge * 0.88f;
                int index = i * 6;
                indices[index] = current;
                indices[index + 1] = next;
                indices[index + 2] = current + 1;
                indices[index + 3] = next;
                indices[index + 4] = next + 1;
                indices[index + 5] = current + 1;
            }
            var mesh = new Mesh { name = "Impact ring", vertices = vertices, triangles = indices };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private void CreateMrFloorMarkings()
        {
            // Subtle tactical floor chevrons along forward center lane for MR depth orientation
            for (int i = 0; i < 3; i++)
            {
                float z = 0.25f + i * 1.15f;
                CreateMeshObject(root, $"MR Court Chevron {i}", chevronMesh, new Vector3(0f, 0.004f, z),
                    new Vector3(0.75f, 0.008f, 0.40f), ShieldSurface);
            }
        }

        private void CreateRoom(Material rail, Material panel, Material rim, Material light, Material warm)
        {
            Material floor = Colorize(new Color32(15, 25, 40, 255), 0.12f, ShieldBlue, 0.18f);
            Material grid = Colorize(new Color32(28, 54, 74, 255), 0.10f, Cyan, 0.35f);
            Material wall = Colorize(new Color32(14, 28, 46, 255), 0.45f, Cyan, 0.32f);
            Box(root, new Vector3(0f, -0.10f, 1.25f), new Vector3(9.0f, 0.16f, 13f), floor);
            for (int line = -4; line <= 4; line++)
            {
                Box(root, new Vector3(line, -0.013f, 1.2f), new Vector3(0.012f, 0.015f, 12f), grid);
                Box(root, new Vector3(0f, -0.012f, line + 1f), new Vector3(8.5f, 0.015f, 0.012f), grid);
            }
            // Holographic mid-court HADO center divider strip + tactical court chevrons
            Box(root, new Vector3(0f, -0.008f, 1.55f), new Vector3(7.1f, 0.016f, 0.045f), light);
            for (int i = 0; i < 3; i++)
            {
                float z = -0.35f + i * 0.90f;
                CreateMeshObject(root, $"Court Chevron {i}", chevronMesh, new Vector3(0f, -0.004f, z),
                    new Vector3(0.95f, 0.010f, 0.45f), light);
            }
            var centerReticle = CreateMeshObject(root, "Center Court Ring", segmentedRingMesh, new Vector3(0f, -0.003f, 1.55f),
                Vector3.one * 1.65f, ShieldEdge);
            centerReticle.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);

            Box(root, new Vector3(0f, 2.1f, 6f), new Vector3(9f, 4.2f, 0.15f), wall);
            Box(root, new Vector3(0f, 0.03f, 5.86f), new Vector3(8.5f, 0.028f, 0.11f), rail);
            for (int side = -1; side <= 1; side += 2)
            {
                float x = side * 3.55f;
                Box(root, new Vector3(x, 0.04f, 1f), new Vector3(0.055f, 0.032f, 9.1f), light);
                Box(root, new Vector3(side * 4.28f, 1.85f, 2.0f), new Vector3(0.17f, 3.8f, 7.9f), wall);
                Box(root, new Vector3(side * 3.96f, 0.28f, 1.25f), new Vector3(0.46f, 0.44f, 8.9f), panel);
                Box(root, new Vector3(side * 4.16f, 1.0f, 2.25f), new Vector3(0.04f, 0.034f, 7.2f), rail);
                for (int bay = 0; bay < 4; bay++)
                {
                    float z = -1.9f + bay * 2.15f;
                    Box(root, new Vector3(side * 4.12f, 1.97f, z), new Vector3(0.34f, 3.92f, 0.20f), panel);
                    Box(root, new Vector3(side * 3.944f, 2.1f, z), new Vector3(0.03f, 1.5f, 0.09f), bay % 3 == 0 ? warm : rim);
                }
                CreateCrystalVisual(root, new Vector3(side * 3.55f, 0.24f, 5.45f), Vector3.one * 0.18f, light);
            }
            Box(root, new Vector3(0, 3.48f, 5.58f), new Vector3(5.05f, 0.44f, 0.13f), panel);
            Box(root, new Vector3(0, 3.70f, 5.48f), new Vector3(5.05f, 0.028f, 0.08f), rim);
            Box(root, new Vector3(0, 3.48f, 5.49f), new Vector3(2.1f, 0.019f, 0.07f), rail);
            Box(root, new Vector3(0, 3.48f, 5.45f), new Vector3(0.22f, 0.028f, 0.06f), warm);
        }

        private void AddTarget(Vector3 center, float phase, Material shell, Material rim, Material glow, Material face, float swayX)
        {
            var target = new GameObject("Practice Target").transform;
            target.SetParent(root, false);
            target.localPosition = center;
            const float radius = 0.45f;

            var accentRenderers = new List<MeshRenderer>(8);
            DronePart(target, Vector3.zero, 0.99f, 0.19f, shell, targetDroneMesh);
            DronePart(target, new Vector3(0, 0, -0.118f), 0.92f, 0.07f, rim, targetDroneMesh);
            accentRenderers.Add(DronePart(target, new Vector3(0, 0, -0.16f), 0.83f, 0.025f, glow, targetDroneMesh));
            DronePart(target, new Vector3(0, 0, -0.182f), 0.73f, 0.025f, face, targetDroneMesh);
            DronePart(target, new Vector3(0, 0, -0.202f), 0.51f, 0.025f, rim, targetDroneMesh);
            DronePart(target, new Vector3(0, 0, -0.220f), 0.43f, 0.024f, face, targetDroneMesh);
            accentRenderers.Add(DronePart(target, new Vector3(0, 0, -0.239f), 0.22f, 0.024f, glow, targetDroneMesh));

            var coreObj = CreateMeshObject(target, "Drone Core", reactorCoreMesh, new Vector3(0, 0, -0.256f),
                new Vector3(0.095f, 0.095f, 0.045f), Pulse);
            accentRenderers.Add(coreObj.GetComponent<MeshRenderer>());

            var hudRing = CreateMeshObject(target, "Target Cyber Ring", segmentedRingMesh, new Vector3(0f, 0f, -0.264f), Vector3.one * 0.94f, glow);
            accentRenderers.Add(hudRing.GetComponent<MeshRenderer>());

            CreateMeshObject(target, "Target Aura", energyRingMesh, new Vector3(0f, 0f, -0.04f), Vector3.one * 0.54f, Halo);

            for (int side = -1; side <= 1; side += 2)
            {
                var fin = CreateMeshObject(target, "Side Fin", dorsalCrestMesh,
                    new Vector3(side * 0.53f, 0f, -0.06f), new Vector3(0.09f, 0.16f, 0.14f), glow);
                accentRenderers.Add(fin.GetComponent<MeshRenderer>());

                var stab = CreateMeshObject(target, "Stab Fin", dorsalCrestMesh,
                    new Vector3(0f, side * 0.51f, -0.08f), new Vector3(0.11f, 0.05f, 0.10f), glow);
                accentRenderers.Add(stab.GetComponent<MeshRenderer>());
            }

            if (desktop)
            {
                Vector3 stand = new Vector3(center.x, 0.03f, center.z + 0.05f);
                DronePart(root, stand, 0.79f, 0.11f, shell, targetDroneMesh, false);
                DronePart(root, stand + Vector3.up * 0.06f, 0.71f, 0.015f, glow, targetDroneMesh, false);
                DronePart(root, stand + Vector3.up * 0.071f, 0.60f, 0.022f, rim, targetDroneMesh, false);
            }

            Targets.Add(new PracticeTarget(target, center, radius, phase, swayX,
                accentRenderers.ToArray(), glow, blastMat, goldMat, warnMat));
        }

        private static MeshRenderer DronePart(Transform parent, Vector3 point, float diameter, float depth,
            Material material, Mesh mesh, bool faceCamera = true)
        {
            var go = CreateMeshObject(parent, "Drone Part", mesh, point, new Vector3(diameter, depth * 0.5f, diameter), material);
            if (faceCamera)
                go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            return go.GetComponent<MeshRenderer>();
        }

        internal GameObject Shape(Transform parent, PrimitiveType primitive, Vector3 point, Vector3 scale, Material material)
        {
            Mesh chosen;
            bool attachCornerBrackets = false;
            bool attachPalmVortex = false;

            if (primitive == PrimitiveType.Cube)
            {
                if (material == PowerupMat)
                {
                    chosen = crystalMesh;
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
                chosen = sphere;
                if (material == ChargedHalo && parent == root)
                    attachPalmVortex = true;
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
            if (attachPalmVortex)
                AttachPalmVortex(shape.transform, ChargedHalo, ShieldEdge);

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
            float rimPower = 2.8f, float pulseSpeed = 0f, float pulseStrength = 0f, float emissionBoost = 0f)
        {
            var material = new Material(surface) { color = color };
            material.SetFloat("_Shade", shade);
            material.SetColor("_RimColor", rimColor ?? Cyan);
            material.SetFloat("_RimStrength", rimStrength);
            material.SetFloat("_RimPower", rimPower);
            material.SetFloat("_PulseSpeed", pulseSpeed);
            material.SetFloat("_PulseStrength", pulseStrength);
            material.SetFloat("_EmissionBoost", emissionBoost);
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
        private readonly MeshRenderer[] accents;
        private readonly Material defaultAccent;
        private readonly Material blastAccent;
        private readonly Material goldAccent;
        private readonly Material warnAccent;
        private bool warning;

        internal TargetKind Kind { get; private set; }
        internal float VisibleAt { get; private set; }
        internal bool IsVisible => Body.gameObject.activeSelf;

        internal PracticeTarget(Transform body, Vector3 center, float radius, float phase, float swayX,
            MeshRenderer[] accents, Material defaultAccent, Material blastAccent, Material goldAccent, Material warnAccent)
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
            foreach (MeshRenderer r in accents)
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

    internal sealed class HadoOrbFx : MonoBehaviour
    {
        private bool checkedRawTrail;
        private Transform wakeTransform;
        private float spinAngle;

        internal void Init(Mesh wakeMesh, Material wakeMat, bool charged)
        {
            if (!wakeMesh || !wakeMat)
                return;
            var wakeGo = new GameObject("HADO Flow Wake", typeof(MeshFilter), typeof(MeshRenderer));
            wakeGo.transform.SetParent(transform, false);
            wakeGo.transform.localPosition = Vector3.zero;
            wakeGo.transform.localScale = charged ? new Vector3(1.15f, 1.15f, 1.25f) : Vector3.one;
            wakeGo.GetComponent<MeshFilter>().sharedMesh = wakeMesh;
            var mr = wakeGo.GetComponent<MeshRenderer>();
            mr.sharedMaterial = wakeMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            wakeTransform = wakeGo.transform;
        }

        private void Start() => SuppressRawTrail();

        private void Update()
        {
            if (!checkedRawTrail)
                SuppressRawTrail();
            if (wakeTransform)
            {
                spinAngle += 520f * Time.deltaTime;
                wakeTransform.localRotation = Quaternion.Euler(0f, 0f, spinAngle);
            }
        }

        private void SuppressRawTrail()
        {
            checkedRawTrail = true;
            Transform raw = transform.Find("Pulse Trail");
            if (raw && raw.gameObject.activeSelf)
                raw.gameObject.SetActive(false);
        }
    }

    internal sealed class HadoShieldFx : MonoBehaviour
    {
        internal int LastHp = -1;
        internal float RippleStartTime = -10f;
        internal Vector4 RippleOrigin = new Vector4(0.5f, 0.5f, 0f, 0f);
        internal Vector3 LastWorldPos;
        internal Quaternion LastWorldRot = Quaternion.identity;
        internal bool HasCachedPose;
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
        private const float Duration = 0.65f;

        private Transform[] shards;
        private Vector3[] velocities;
        private Vector3[] spins;
        private Transform ring;
        private MeshRenderer[] renderers;
        private Color baseColor;
        private MaterialPropertyBlock props;
        private float age;

        internal void Init(Transform[] shards, Vector3[] velocities, Vector3[] spins, Transform ring,
            MeshRenderer[] renderers, Color color)
        {
            this.shards = shards;
            this.velocities = velocities;
            this.spins = spins;
            this.ring = ring;
            this.renderers = renderers;
            baseColor = color;
        }

        private void Update()
        {
            float dt = Time.deltaTime;
            age += dt;
            if (age >= Duration)
            {
                Destroy(gameObject);
                return;
            }

            float p = age / Duration;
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
                    shards[i].localScale = new Vector3(0.055f, 0.085f, 0.032f) * (1f - p * 0.7f);
                }
            }

            if (ring)
                ring.localScale = Vector3.one * Mathf.Lerp(0.42f, 1.45f, 1f - (1f - p) * (1f - p));

            if (renderers != null)
            {
                Color c = Color.Lerp(baseColor, Color.white, 0.25f * (1f - p));
                c.a = (1f - p) * 0.92f;
                props.SetColor(ColorId, c);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i])
                        renderers[i].SetPropertyBlock(props);
                }
            }
        }
    }
}
