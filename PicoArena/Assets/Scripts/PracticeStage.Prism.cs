using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PicoArena
{
    internal sealed partial class PracticeStage
    {
        internal static readonly Color Obsidian = new Color32(16, 19, 26, 255);
        internal static readonly Color Titanium = new Color32(244, 246, 250, 255);
        internal static readonly Color Burst = new Color32(223, 255, 0, 255);

        private Mesh prismFin;
        private Mesh prismCore;
        private Mesh prismPanel;
        private Mesh prismGlintPlane;
        private Mesh prismImpactOutline;
        private Mesh prismContactOutline;
        private Material prismContactInk;
        private Material prismContactStroke;
        private readonly Dictionary<int, Mesh> tacticalPanelMeshes = new Dictionary<int, Mesh>();
        private Material prismInk;
        private Material prismPorcelain;
        private Material prismFacetCeramic;
        private Material prismFacetBlue;
        private Material prismFacetRed;
        private Material prismEnemyImpact;
        private Material prismTorsoDepth;
        private Material prismTacticalVstBlue;
        private Material prismTacticalVstRed;
        private Material prismKeyline;
        private Material prismOutline;
        private Material prismRibbon;
        private Material prismGlint;
        private Material prismBlue;
        private Material prismRed;
        private Material prismBurst;
        private Material prismShards;
        private Material prismRedHeavyCore;

        private void InitializePrism(Shader glow)
        {
            prismFin = TrackMesh(HadoMeshFactory.CreatePrismFin());
            prismCore = TrackMesh(HadoMeshFactory.CreatePrismCore());
            prismPanel = TrackMesh(HadoMeshFactory.CreatePrismPanel());
            prismGlintPlane = TrackMesh(HadoMeshFactory.CreatePrismGlint());
            prismImpactOutline = TrackMesh(HadoMeshFactory.CreatePrismShield(true, flat: true));
            prismContactOutline = TrackMesh(HadoMeshFactory.CreatePrismContactOutline());
            prismContactInk = CreateGlow(glow, WithAlpha(Obsidian, .84f));
            prismContactInk.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            prismContactStroke = CreateGlow(glow, Titanium);
            prismContactStroke.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            prismInk = Colorize(Obsidian, 0f, Titanium, 0f, metallic: 0f, smoothness: 0f);
            prismInk.SetFloat("_FlatColor", 1f);
            prismKeyline = Colorize(Titanium);
            prismKeyline.SetFloat("_FlatColor", 1f);
            prismPorcelain = Colorize(Titanium, 0.22f, Titanium, 0.06f, metallic: 0f, smoothness: 0.44f);
            prismBlue = Colorize(Cyan, 0.10f, Cyan, 0.28f, emissionBoost: 0.26f, metallic: 0f);
            prismRed = Colorize(Crimson, 0.10f, Crimson, 0.28f, emissionBoost: 0.26f, metallic: 0f);
            prismFacetCeramic = CreateFacetMaterial(Titanium);
            prismFacetBlue = CreateFacetMaterial(Cyan);
            prismFacetRed = CreateFacetMaterial(Crimson);
            prismEnemyImpact = CreateGlow(glow, WithAlpha(Crimson, 0.86f));
            prismBurst = CreateGlow(glow, Burst);
            prismTacticalVstBlue = CreateGlow(glow, WithAlpha(Cyan, .54f));
            prismTacticalVstRed = CreateGlow(glow, WithAlpha(Crimson, .54f));
            Shader depth = Shader.Find("PicoArena/Prism Torso Depth");
            if (depth)
            {
                prismTorsoDepth = new Material(depth);
                palette.Add(prismTorsoDepth);
            }
            prismShards = CreateGlow(glow, Titanium);
            prismOutline = CreateGlow(glow, WithAlpha(Obsidian, 0.74f));
            prismOutline.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            prismOutline.SetFloat("_Cull", (float)CullMode.Front);
            prismRibbon = CreateGlow(glow, Color.white);
            prismRibbon.SetFloat("_PrismTrail", 1f);
            prismGlint = CreateGlow(glow, Cyan);
            prismGlint.SetFloat("_GroundGlint", 1f);
        }

        private Material CreateFacetMaterial(Color tint)
        {
            var material = Colorize(tint);
            material.SetFloat("_FacetContrast", 0.20f);
            return material;
        }

        internal static Color WithAlpha(Color color, float alpha)
        {
            color.a = alpha;
            return color;
        }

        internal GameObject TacticalPanel(Transform parent, Vector3 position, Vector3 size, Material accent)
        {
            // Layers are ordered along -Z, towards the reader.
            var panel = new GameObject("Aero-Prism panel");
            panel.transform.SetParent(parent, false);
            panel.transform.localPosition = position;
            Mesh panelMesh = TacticalPanelMesh(size.x / size.y);
            CreateMeshObject(panel.transform, "Fine ceramic keyline", panelMesh, Vector3.zero, size, prismKeyline);
            var inset = new Vector3(Mathf.Max(0.01f, size.x - 0.009f), Mathf.Max(0.01f, size.y - 0.009f), size.z);
            CreateMeshObject(panel.transform, "Opaque obsidian backing", TacticalPanelMesh(inset.x / inset.y), Vector3.back * 0.002f, inset, prismInk);
            CreateMeshObject(panel.transform, "Identification fin", prismPanel,
                new Vector3(-size.x * 0.464f, 0f, -size.z * 0.58f),
                new Vector3(size.x * 0.036f, size.y * 0.74f, 0.006f), accent);
            return panel;
        }

        private Mesh TacticalPanelMesh(float aspect)
        {
            int key = Mathf.RoundToInt(aspect * 100f);
            if (!tacticalPanelMeshes.TryGetValue(key, out Mesh mesh))
            {
                mesh = TrackMesh(HadoMeshFactory.CreatePrismPanel(aspect));
                tacticalPanelMeshes.Add(key, mesh);
            }
            return mesh;
        }

        internal MeshRenderer WristSegment(Transform parent, string name, Material material) =>
            CreateMeshObject(parent, name, prismPanel, Vector3.zero, Vector3.one, material).GetComponent<MeshRenderer>();

        internal Transform[] CreateEmitterFins(Transform parent)
        {
            var fins = new Transform[3];
            for (int i = 0; i < fins.Length; i++)
                fins[i] = CreateTrimmedFin(parent, "Emitter fin", Vector3.zero, Vector3.one * 0.063f, prismFacetBlue, prismFacetCeramic);
            return fins;
        }

        internal MeshRenderer CreateEmitterCore(Transform parent) =>
            CreateMeshObject(parent, "Titanium charge core", prismCore, new Vector3(0, 0, 0.085f),
                Vector3.one * 0.04f, prismFacetCeramic).GetComponent<MeshRenderer>();

        internal static Vector3 EmitterCoreOffset(float opening) =>
            new Vector3(0f, Mathf.Lerp(0f, 0.094f, opening), Mathf.Lerp(0.085f, 0.178f, opening));

        internal void PoseEmitterFins(Transform[] fins, float opening, float time, bool red)
        {
            Vector3 center = EmitterCoreOffset(opening) + Vector3.back * Mathf.Lerp(0.018f, 0.025f, opening);
            Material team = red ? prismFacetRed : prismFacetBlue;
            for (int i = 0; i < fins.Length; i++)
            {
                float angle = i * 120f + (opening > 0f ? time * 420f * opening : 0f);
                Quaternion radial = Quaternion.Euler(0, 0, angle);
                fins[i].localPosition = center + radial * Vector3.right * Mathf.Lerp(0.043f, 0.094f, opening);
                fins[i].localRotation = radial * Quaternion.Euler(Mathf.Lerp(55f, 31f, opening), -26f, -18f);
                fins[i].GetComponent<MeshRenderer>().sharedMaterial = team;
            }
        }

        private Transform CreateTrimmedFin(Transform parent, string name, Vector3 position, Vector3 size,
            Material shell, Material accent)
        {
            var fin = CreateMeshObject(parent, name, prismFin, position, size, shell).transform;
            CreateMeshObject(fin, "Floating blade edge", prismFin,
                new Vector3(0.18f, 0.12f, 0.08f), new Vector3(0.66f, 0.38f, 0.54f), accent);
            return fin;
        }

        private Transform[] AddArmorFins(Transform parent, float height, bool red)
        {
            var plates = new Transform[2];
            Material accent = red ? prismRed : prismBlue;
            for (int side = -1; side <= 1; side += 2)
            {
                Transform plate = CreateTrimmedFin(parent, "Split ceramic shoulder plate", new Vector3(side * 0.30f, height, -0.015f),
                    new Vector3(0.20f, 0.14f, 0.17f), prismPorcelain, accent);
                plate.localRotation = Quaternion.Euler(0f, side > 0 ? 18f : 162f, side * 22f);
                plates[(side + 1) / 2] = plate;
            }
            return plates;
        }

        internal GameObject[] CreateLifeWings(Transform body, bool red, int count, out Transform holder)
        {
            holder = new GameObject("Maglev life wings").transform;
            holder.SetParent(body, false);
            holder.localPosition = Vector3.up * 1.64f;
            var wings = new GameObject[Mathf.Max(0, count)];
            for (int i = 0; i < wings.Length; i++)
            {
                int side = i % 2 == 0 ? -1 : 1;
                int level = i / 2;
                float x = (count == 1 ? 0.24f : 0.32f) + level * 0.095f;
                var wing = CreateTrimmedFin(holder, $"Life wing {i + 1}",
                    new Vector3(side * x, 0.04f + level * 0.065f, -0.03f + level * 0.025f),
                    new Vector3(0.17f, 0.107f, 0.094f), prismInk, red ? prismRed : prismBlue);
                wing.gameObject.AddComponent<PrismWing>().Initialize(side);
                wings[i] = wing.gameObject;
            }
            return wings;
        }

        internal void UpdateLifeWings(GameObject[] wings, int visible, int previous, bool animateLoss, float now, bool red)
        {
            for (int i = 0; i < wings.Length; i++)
            {
                GameObject wing = wings[i];
                if (!wing)
                    continue;
                if (animateLoss && i >= visible && i < previous)
                    SpawnPrismBurst(wing.transform.position, wing.transform.rotation, wing.transform.lossyScale.x, false, red);
                bool active = i < visible;
                if (wing.activeSelf != active)
                    wing.SetActive(active);
                if (active)
                    wing.GetComponent<PrismWing>().SetWarning(visible == 1, now);
            }
        }

        internal void PlayOnlineShieldBreak(GameObject shield, Vector3 worldContact, Quaternion fallback, bool red)
        {
            var shieldPose = shield ? shield.GetComponent<HadoShieldFx>() : null;
            bool havePose = shieldPose && shieldPose.HasCachedPose &&
                (shieldPose.LastWorldPos - worldContact).sqrMagnitude < 1f;
            SpawnPrismBurst(havePose ? shieldPose.LastWorldPos : worldContact,
                havePose ? shieldPose.LastWorldRot : fallback, 1f, true, red, compact: true);
        }

        internal GameObject CreatePrismDepthCapsule(Transform parent)
        {
            if (!prismTorsoDepth)
                return null;
            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "VST depth only torso";
            body.transform.SetParent(parent, false);
            Collider collider = body.GetComponent<Collider>();
            collider.enabled = false;
            Object.Destroy(collider);
            Renderer renderer = body.GetComponent<Renderer>();
            renderer.sharedMaterial = prismTorsoDepth;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return body;
        }

        internal Transform CreateTacticalRing(Transform parent, string label, bool red, bool overdrive)
        {
            var ring = new GameObject(label).transform;
            ring.SetParent(parent, false);
            Material mat = overdrive ? prismBurst : red ? prismTacticalVstRed : prismTacticalVstBlue;
            float radius = overdrive ? .43f : .29f;
            for (int i = 0; i < 8; i++)
            {
                Vector3 point = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward * radius;
                Transform blade = CreateMeshObject(ring, label + " fin", prismFin, point,
                    new Vector3(.18f, .052f, .004f), mat).transform;
                blade.localRotation = Quaternion.Euler(90f, i * 45f, 0f);
            }
            ring.gameObject.SetActive(false);
            return ring;
        }

        internal MeshRenderer CreateRemoteTagBacking(Transform label, float width, float height)
        {
            return CreateMeshObject(label, "Translucent name backing", TacticalPanelMesh(width / height),
                Vector3.forward * .012f, new Vector3(width, height, .003f), prismContactInk).GetComponent<MeshRenderer>();
        }

        internal void PlayOnlineContact(Vector3 point, Vector3 eye, Color tint, float radius = .40f, bool diagonal = false)
        {
            var mark = CreateMeshObject(root, "Hollow combat contact", prismContactOutline, Vector3.zero,
                Vector3.one, prismContactStroke);
            Quaternion facing = ArenaSpace.SafeLookRotation(point - eye, Vector3.up);
            mark.transform.SetPositionAndRotation(point, facing * Quaternion.Euler(0f, 0f, diagonal ? 45f : 0f));
            mark.AddComponent<PrismContactMark>().Initialize(mark.GetComponent<MeshRenderer>(), tint, radius);
        }

        internal void PoseRemoteHand(Transform avatar, CombatHandPose pose, Vector3 head, float clearance, float charge, float recoil,
            float now, float deltaTime, bool red)
        {
            bool tracked = pose.Tracked && (pose.Position - head).sqrMagnitude <= 1.25f * 1.25f;
            if (!avatar.TryGetComponent(out PrismRemoteHand hand))
            {
                if (!tracked)
                    return;
                var wrist = new GameObject("Tracked prism wrist").transform;
                wrist.SetParent(avatar, false);
                var shell = CreateGauntletEmitter(wrist, prismInk);
                shell.transform.localScale *= 1.18f;
                var fins = CreateEmitterFins(wrist);
                var core = CreateEmitterCore(wrist);
                hand = avatar.gameObject.AddComponent<PrismRemoteHand>();
                hand.Wrist = wrist;
                hand.Fins = fins;
                hand.Core = core.transform;
            }
            hand.Wrist.gameObject.SetActive(tracked);
            if (!tracked)
            {
                hand.HasPose = false;
                return;
            }

            Vector3 worldPosition = root.TransformPoint(pose.Position);
            Quaternion worldRotation = root.rotation * pose.Rotation;
            Vector3 target = worldPosition - (worldRotation * Vector3.forward) * (recoil * 0.13f);
            float blend = hand.HasPose ? 1f - Mathf.Exp(-24f * deltaTime) : 1f;
            hand.Wrist.SetPositionAndRotation(Vector3.Lerp(hand.Wrist.position, target, blend),
                Quaternion.Slerp(hand.Wrist.rotation, worldRotation, blend));
            hand.HasPose = true;
            PoseEmitterFins(hand.Fins, charge, now, red);
            hand.Core.localPosition = EmitterCoreOffset(charge);
            hand.Core.localScale = Vector3.one * Mathf.Lerp(0.028f, 0.135f, charge);
            hand.Wrist.localScale = Vector3.one * clearance;
        }

        private void SpawnPrismBurst(Vector3 position, Quaternion rotation, float size, bool shield, bool red, bool compact = false)
        {
            var effect = new GameObject(shield ? "Fractured shield" : "Fractured life wing");
            effect.transform.SetParent(root, false);
            effect.transform.SetPositionAndRotation(position, rotation);
            int count = compact ? 10 : shield ? 14 : 5;
            var shards = new Transform[count];
            var velocities = new Vector3[count];
            var spins = new Vector3[count];
            var renderers = new MeshRenderer[count];
            for (int i = 0; i < count; i++)
            {
                float step = i * 2.399963f;
                var radial = new Vector3(Mathf.Cos(step), Mathf.Sin(step), 0f);
                Vector3 origin = shield ? radial * (i < 8 ? 0.36f : 0.16f) : radial * size * 0.22f;
                Vector3 scale = Vector3.one * (shield ? 0.13f + 0.016f * (i % 4) : size * 0.36f);
                if (compact)
                {
                    origin = radial * (i < 6 ? .26f : .14f);
                    scale = new Vector3(.030f, .080f + .007f * (i % 3), .018f);
                }
                var item = CreateMeshObject(effect.transform, "Fractured facet", i % 2 == 0 ? prismCore : prismFin, origin, scale,
                    shield && i % 3 == 0 ? prismBurst : prismShards);
                shards[i] = item.transform;
                renderers[i] = item.GetComponent<MeshRenderer>();
                velocities[i] = radial * (shield ? 1.55f : 0.64f) + new Vector3(0f, 0.42f, 0.25f + (i % 3) * 0.23f);
                if (compact) velocities[i] = radial * .47f + new Vector3(0f, .21f, .12f);
                spins[i] = new Vector3(185f + i * 22f, -250f + i * 29f, 152f);
            }
            effect.AddComponent<ShieldShatterEffect>().Init(shards, velocities, spins, renderers, red ? Crimson : Cyan, shield, compact ? .28f : .65f);
        }

        internal GameObject CreatePrismDart(Vector3 origin, Vector3 direction, float diameter, bool heavy, bool red)
        {
            var dart = new GameObject("Aero-Prism dart");
            dart.transform.SetParent(root, false);
            dart.transform.localPosition = origin;
            dart.transform.localRotation = ArenaSpace.SafeLookRotation(direction, Vector3.up);

            Color team = red ? Crimson : Cyan;
            float size = diameter * (heavy ? 1.12f : 1f);
            var core = CreateMeshObject(dart.transform, "White faceted core", prismCore, Vector3.zero,
                new Vector3(size, size * 1.54f, size), heavy ? (red ? prismRedHeavyCore : ChargedPulse) : (red ? EnemyOrb : Pulse));
            core.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            var outline = CreateMeshObject(dart.transform, "Translucent obsidian rim", prismCore, Vector3.zero,
                core.transform.localScale * 1.23f, prismOutline);
            outline.transform.localRotation = core.transform.localRotation;

            var rotor = new GameObject("Three floating fins").transform;
            rotor.SetParent(dart.transform, false);
            var spinner = rotor.gameObject.AddComponent<OrbRingSpinner>();
            spinner.Axis = Vector3.forward;
            spinner.Speed = heavy ? 680f : 505f;
            spinner.EmitFlightWhoosh = true;
            for (int i = 0; i < 3; i++)
            {
                Quaternion radial = Quaternion.Euler(0f, 0f, i * 120f);
                var fin = CreateTrimmedFin(rotor, "Maglev flight fin", radial * new Vector3(size * (heavy ? 0.67f : 0.50f), 0f, -size * 0.20f),
                    new Vector3(size * (heavy ? 0.85f : 0.64f), size, size * 0.66f), red ? prismFacetRed : prismFacetBlue, prismFacetCeramic);
                fin.localRotation = radial * Quaternion.Euler(74f, 23f, 0f);
            }
            if (heavy)
            {
                AddPrismRibbon(rotor, new Vector3(size * 0.59f, 0f, -size * 0.52f), size * 0.34f, team, 0.24f);
                AddPrismRibbon(rotor, new Vector3(-size * 0.59f, 0f, -size * 0.52f), size * 0.34f, team, 0.24f);
            }
            else
            {
                AddPrismRibbon(dart.transform, Vector3.back * size * 0.55f, size * 0.78f, team, 0.18f);
            }

            var glint = CreateMeshObject(root, "Arena-floor glint", prismGlintPlane, Vector3.zero, Vector3.one, prismGlint);
            dart.AddComponent<PrismFloorGlint>().Initialize(glint.GetComponent<MeshRenderer>(), team, size);
            return dart;
        }

        private void AddPrismRibbon(Transform parent, Vector3 offset, float width, Color tint, float lifetime)
        {
            var emitter = new GameObject("World-space prism ribbon", typeof(TrailRenderer));
            emitter.transform.SetParent(parent, false);
            emitter.transform.localPosition = offset;
            var trail = emitter.GetComponent<TrailRenderer>();
            trail.sharedMaterial = prismRibbon;
            trail.time = lifetime;
            trail.minVertexDistance = 0.018f;
            trail.widthMultiplier = width;
            trail.widthCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Titanium, 0f), new GradientColorKey(tint, 0.32f), new GradientColorKey(tint, 1f) },
                new[] { new GradientAlphaKey(0.92f, 0f), new GradientAlphaKey(0.65f, 0.47f), new GradientAlphaKey(0f, 1f) });
            trail.colorGradient = gradient;
            trail.numCornerVertices = 3;
            trail.textureMode = LineTextureMode.Stretch;
            trail.shadowCastingMode = ShadowCastingMode.Off;
            trail.receiveShadows = false;
        }
    }

    internal sealed class PrismContactMark : MonoBehaviour
    {
        internal const float Duration = .26f;
        internal const float MaxRadius = .42f;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private MeshRenderer target;
        private MaterialPropertyBlock properties;
        private Color tint;
        private float radius;
        private float age;

        internal void Initialize(MeshRenderer renderer, Color color, float size)
        {
            target = renderer;
            tint = color;
            radius = Mathf.Min(size, MaxRadius);
            properties = new MaterialPropertyBlock();
            Apply(0f);
        }

        private void Update()
        {
            age += Time.deltaTime;
            if (age >= Duration)
            {
                Destroy(gameObject);
                return;
            }
            Apply(age / Duration);
        }

        private void Apply(float progress)
        {
            transform.localScale = Vector3.one * radius * Mathf.Lerp(.70f, 1f, Mathf.SmoothStep(0f, 1f, progress));
            properties.SetColor(ColorId, PracticeStage.WithAlpha(tint, .85f * (1f - progress) * (1f - progress)));
            target.SetPropertyBlock(properties);
        }
    }

    internal sealed class PrismRemoteHand : MonoBehaviour
    {
        internal Transform Wrist;
        internal Transform[] Fins;
        internal Transform Core;
        internal bool HasPose;
    }

    internal sealed class PrismWing : MonoBehaviour
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private int side;
        private Vector3 size;
        private MeshRenderer edge;
        private MaterialPropertyBlock properties;
        private bool wasWarning;

        internal void Initialize(int direction)
        {
            side = direction;
            size = transform.localScale;
            edge = transform.GetChild(0).GetComponent<MeshRenderer>();
            wasWarning = true;
            SetWarning(false, 0f);
        }

        internal void SetWarning(bool warning, float time)
        {
            if (!warning && !wasWarning)
                return;
            wasWarning = warning;
            float pulse = warning ? 0.5f + 0.5f * Mathf.Sin(time * 32f) : 0f;
            transform.localRotation = Quaternion.Euler(0f, side > 0 ? 18f : 162f, side * (warning ? 37f : 24f));
            transform.localScale = size * (1f + 0.10f * pulse);
            properties ??= new MaterialPropertyBlock();
            properties.SetColor(ColorId, Color.Lerp(edge.sharedMaterial.color, PracticeStage.Titanium, pulse * 0.82f));
            edge.SetPropertyBlock(properties);
        }
    }

    internal sealed class PrismArmorPose : MonoBehaviour
    {
        private Transform[] plates;

        internal void Initialize(Transform[] armor) => plates = armor;

        internal void Pose(float lean, float recoil)
        {
            for (int i = 0; i < plates.Length; i++)
            {
                int side = i * 2 - 1;
                plates[i].localRotation = Quaternion.Euler(recoil * 21f, side > 0 ? 18f : 162f,
                    side * (22f + recoil * 17f) + lean);
            }
        }
    }

    internal sealed class PrismFloorGlint : MonoBehaviour
    {
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private MeshRenderer glint;
        private Color tint;
        private float size;
        private MaterialPropertyBlock properties;

        internal void Initialize(MeshRenderer renderer, Color color, float diameter)
        {
            glint = renderer;
            tint = color;
            size = diameter;
            properties = new MaterialPropertyBlock();
            LateUpdate();
        }

        private void LateUpdate()
        {
            if (!glint)
                return;
            Vector3 local = transform.localPosition;
            float height = Mathf.Max(0f, local.y);
            float spread = size * 2.4f + height * 0.08f;
            glint.transform.localPosition = new Vector3(local.x, 0.004f, local.z);
            glint.transform.localRotation = Quaternion.Euler(90f, transform.localEulerAngles.y, 0f);
            glint.transform.localScale = new Vector3(spread, spread * 1.75f, 0.001f);
            properties.SetColor(ColorId, PracticeStage.WithAlpha(tint, local.y >= 0f ? 0.40f / (1f + height * 1.2f) : 0f));
            glint.SetPropertyBlock(properties);
        }

        private void OnDestroy()
        {
            if (glint)
                Destroy(glint.gameObject);
        }
    }
}
