using UnityEngine;

namespace PicoArena
{
    internal sealed partial class PracticeStage
    {
        private GameObject safetyCourt;
        private Transform safetyGrating;
        private MeshRenderer[] gratingPanels;
        private MaterialPropertyBlock safetyProperties;
        private Transform safetyPrompt;
        private Vector2 safetyCourtSize;

        private void CreateCourtSafety(Vector2 size)
        {
            safetyCourt = new GameObject("MR standing court safety guides");
            safetyCourt.transform.SetParent(root, false);
            if (desktop)
            {
                var previewFloor = Colorize(Color.Lerp(Obsidian, Titanium, 0.12f), 0.16f, Titanium, 0.08f);
                CreateMeshObject(safetyCourt.transform, "MR preview floor", prismPanel, new Vector3(0f, -0.024f, 1.55f),
                    new Vector3(12f, 13f, 0.021f), previewFloor).transform.localRotation = Quaternion.Euler(90, 0, 0);
            }
            Shader glow = Shader.Find("PicoArena/Practice Glow");
            Material neutral = CreateGlow(glow, WithAlpha(Titanium, 0.24f));
            Material blue = CreateGlow(glow, WithAlpha(Cyan, 0.25f));
            Material red = CreateGlow(glow, WithAlpha(Crimson, 0.25f));

            float w = size.x > 0f ? size.x * 0.5f : ArenaSpace.SafetyHalfWidth;
            float near = size.y > 0f ? ArenaSpace.CourtMidline - size.y * 0.5f : ArenaSpace.SafetyNearZ;
            float far = size.y > 0f ? ArenaSpace.CourtMidline + size.y * 0.5f : ArenaSpace.SafetyFarZ;
            float cut = size.x > 0f ? 0f : 0.22f;
            safetyCourtSize = size;
            var corners = new[]
            {
                new Vector3(-w + cut, 0f, near), new Vector3(w - cut, 0f, near),
                new Vector3(w, 0f, near + cut), new Vector3(w, 0f, far - cut),
                new Vector3(w - cut, 0f, far), new Vector3(-w + cut, 0f, far),
                new Vector3(-w, 0f, far - cut), new Vector3(-w, 0f, near + cut)
            };
            for (int i = 0; i < corners.Length; i++)
                if (corners[i] != corners[(i + 1) % corners.Length])
                    AddSafetyLine(corners[i], corners[(i + 1) % corners.Length], neutral);
            AddSafetyLine(new Vector3(-w, 0f, ArenaSpace.CourtMidline), new Vector3(0f, 0f, ArenaSpace.CourtMidline), blue);
            AddSafetyLine(new Vector3(0f, 0f, ArenaSpace.CourtMidline), new Vector3(w, 0f, ArenaSpace.CourtMidline), red);

            safetyGrating = new GameObject("Nearby boundary warning").transform;
            safetyGrating.SetParent(safetyCourt.transform, false);
            safetyProperties = new MaterialPropertyBlock();
            gratingPanels = new MeshRenderer[7];
            for (int i = 0; i < gratingPanels.Length; i++)
            {
                GameObject panel = CreateMeshObject(safetyGrating, "Floating warning facet", prismFin,
                    new Vector3((i - 3) * 0.14f, 0.082f, 0f), new Vector3(0.15f, 0.15f, 0.014f), ShieldEdge);
                gratingPanels[i] = panel.GetComponent<MeshRenderer>();
            }

            safetyPrompt = new GameObject("Return to half").transform;
            safetyPrompt.SetParent(safetyCourt.transform, false);
            TacticalPanel(safetyPrompt, Vector3.zero, new Vector3(0.93f, 0.12f, 0.012f), prismRed);
            Label("退回己方半场 · 开火已锁定", new Vector3(0f, 0f, -0.012f), 0.083f, Titanium, safetyPrompt);
        }

        private void AddSafetyLine(Vector3 a, Vector3 b, Material material)
        {
            Vector3 delta = b - a;
            Transform line = CreateMeshObject(safetyCourt.transform, "Low-contrast court line", prismGlintPlane,
                (a + b) * 0.5f + Vector3.up * 0.002f, new Vector3(0.028f, delta.magnitude, 1f), material).transform;
            line.localRotation = ArenaSpace.SafeLookRotation(delta, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);
        }

        internal void SetCourtSafety(bool active, Vector3 edge, Vector3 along, float intensity, bool locked, Transform camera, bool preview = false, Vector2 court = default)
        {
            if ((desktop && !preview) || (!active && !safetyCourt))
                return;
            if (active && (!safetyCourt || safetyCourtSize != court))
            {
                if (safetyCourt)
                {
                    safetyCourt.SetActive(false);
                    Object.Destroy(safetyCourt);
                }
                CreateCourtSafety(court);
            }
            safetyCourt.SetActive(active);
            if (!active)
                return;
            safetyGrating.gameObject.SetActive(intensity > 0f);
            if (intensity > 0f)
            {
                safetyGrating.localPosition = edge;
                safetyGrating.localRotation = ArenaSpace.SafeLookRotation(Vector3.Cross(along, Vector3.up), Vector3.up);
                float pulse = 0.78f + 0.22f * Mathf.Sin(Time.unscaledTime * 6f);
                for (int i = 0; i < gratingPanels.Length; i++)
                {
                    float fade = 1f - Mathf.Abs(i - 3) * 0.19f;
                    safetyProperties.SetColor(ColorId, WithAlpha(locked ? Crimson : Titanium, 0.40f * intensity * pulse * fade));
                    gratingPanels[i].SetPropertyBlock(safetyProperties);
                }
            }
            safetyPrompt.gameObject.SetActive(locked);
            if (locked && camera)
                safetyPrompt.SetPositionAndRotation(camera.position + camera.forward * 1.25f - camera.up * 0.43f, camera.rotation);
        }
    }
}
