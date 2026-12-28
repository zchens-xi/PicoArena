using System;
using System.IO;
using System.Linq;
using Unity.XR.CoreUtils;
using Unity.XR.PXR;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.SpatialTracking;
using UnityEngine.XR.Management;

namespace PicoArena.Editor
{
    public static class PicoArenaSetup
    {
        private const string ScenePath = "Assets/Scenes/ArenaProbe.unity";
        private const string PxrSettingsKey = "Unity.XR.PXR.Settings";

        [MenuItem("PICO Arena/Set Up Probe")]
        public static void Configure()
        {
            PlayerSettings.companyName = "PicoArena";
            PlayerSettings.productName = "PicoArena";
            PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.picoarena.phasebreak");
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });

            ConfigureXr();
            UpdatePracticeScene();

            var scenes = EditorBuildSettings.scenes;
            int probeIndex = Array.FindIndex(scenes, scene => scene.path == ScenePath);
            if (probeIndex < 0)
                EditorBuildSettings.scenes = scenes.Append(new EditorBuildSettingsScene(ScenePath, true)).ToArray();
            else if (!scenes[probeIndex].enabled)
            {
                scenes[probeIndex].enabled = true;
                EditorBuildSettings.scenes = scenes;
            }

            AssetDatabase.SaveAssets();
            Debug.Log("[PicoArena] Practice scene and Android XR settings are ready.");
        }

        private static void ConfigureXr()
        {
            const BuildTargetGroup android = BuildTargetGroup.Android;
            if (!EditorBuildSettings.TryGetConfigObject(
                    XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget xrSettings))
            {
                EnsureAssetFolder("Assets", "XR");
                xrSettings = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                AssetDatabase.CreateAsset(xrSettings, "Assets/XR/XRGeneralSettings.asset");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, xrSettings, true);
            }

            if (!xrSettings.HasSettingsForBuildTarget(android))
                xrSettings.CreateDefaultSettingsForBuildTarget(android);
            if (!xrSettings.HasManagerSettingsForBuildTarget(android))
                xrSettings.CreateDefaultManagerSettingsForBuildTarget(android);

            var general = xrSettings.SettingsForBuildTarget(android);
            general.InitManagerOnStart = true;
            var manager = general.Manager;
            if (!manager.activeLoaders.Any(loader => loader is PXR_Loader)
                && !XRPackageMetadataStore.AssignLoader(manager, typeof(PXR_Loader).FullName, android))
            {
                throw new InvalidOperationException("The PICO Android XR loader could not be assigned.");
            }
            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(xrSettings);

            if (!EditorBuildSettings.TryGetConfigObject(PxrSettingsKey, out PXR_Settings pxrSettings))
            {
                EnsureAssetFolder("Assets", "XR");
                EnsureAssetFolder("Assets/XR", "Settings");
                pxrSettings = ScriptableObject.CreateInstance<PXR_Settings>();
                AssetDatabase.CreateAsset(pxrSettings, "Assets/XR/Settings/PXR Settings.asset");
                EditorBuildSettings.AddConfigObject(PxrSettingsKey, pxrSettings, true);
            }
            pxrSettings.optimizeBufferDiscards = true;
            EditorUtility.SetDirty(pxrSettings);

            PXR_ProjectSetting project = PXR_ProjectSetting.GetProjectConfig();
            project.videoSeeThrough = true;
            project.spatialAnchor = true;
            project.sharedAnchor = true;
            project.spatialMesh = true;
            project.mrSafeguard = true;
            project.openMRC = false;
            PXR_ProjectSetting.SaveAssets();
        }

        private static void CreateProbeScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                throw new OperationCanceledException("Probe scene creation was cancelled.");

            EnsureAssetFolder("Assets", "Scenes");
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var player = new GameObject("XR Origin");
            var offset = new GameObject("Camera Offset");
            offset.transform.SetParent(player.transform, false);
            var cameraObject = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
            cameraObject.tag = "MainCamera";
            cameraObject.transform.SetParent(offset.transform, false);
            cameraObject.transform.localPosition = Vector3.up * 1.6f;

            Camera camera = cameraObject.GetComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            camera.allowHDR = false;
            camera.nearClipPlane = 0.05f;
            cameraObject.AddComponent<TrackedPoseDriver>();

            var origin = player.AddComponent<XROrigin>();
            origin.Camera = camera;
            origin.CameraFloorOffsetObject = offset;
            origin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
            player.AddComponent<PXR_Manager>();

            var arena = new GameObject("ArenaRoot");
            arena.transform.position = new Vector3(0f, 0f, 2.5f);
            var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.name = "Anchor Marker";
            cube.transform.SetParent(arena.transform, false);
            cube.transform.localPosition = Vector3.up * 1.25f;
            cube.transform.localScale = Vector3.one * 0.25f;
            var renderer = cube.GetComponent<MeshRenderer>();
            var material = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.17f, 0.65f, 1f) };
            AssetDatabase.CreateAsset(material, "Assets/Scenes/Anchor Marker.mat");
            renderer.sharedMaterial = material;

            var probe = new SerializedObject(player.AddComponent<ArenaProbe>());
            probe.FindProperty("arenaRoot").objectReferenceValue = arena.transform;
            probe.FindProperty("marker").objectReferenceValue = renderer;
            probe.ApplyModifiedPropertiesWithoutUndo();

            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new IOException($"Could not save {ScenePath}.");
        }

        private static void UpdatePracticeScene()
        {
            if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) == null)
                CreateProbeScene();

            Scene scene = SceneManager.GetSceneByPath(ScenePath);
            if (!scene.isLoaded)
            {
                if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    throw new OperationCanceledException("Opening the practice scene was cancelled.");
                scene = EditorSceneManager.OpenScene(ScenePath);
            }

            ArenaProbe probe = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<ArenaProbe>(true)).Single();
            Shader shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PracticeSurface.shader");
            Shader glow = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PracticeGlow.shader");
            Shader hexShield = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/HadoHexShield.shader");
            Shader energyOrb = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/HadoEnergyOrb.shader");
            Shader fpvCameraBlit = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/FpvCameraBlit.shader");
            Shader torsoDepth = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PrismTorsoDepth.shader");
            Camera view = probe.GetComponentInChildren<Camera>(true);
            if (!torsoDepth || !shader || !glow || !hexShield || !energyOrb || !fpvCameraBlit || !view)
                throw new InvalidOperationException("Target practice requires shaders and a probe camera.");
            EnsureAlwaysIncludedShaders(hexShield, energyOrb, glow, shader, fpvCameraBlit, torsoDepth);

            if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(probe.gameObject) != 0)
                throw new InvalidOperationException("XR Origin has an unresolved scene script.");
            bool added = !probe.TryGetComponent(out ArenaPractice component);
            if (added)
                component = probe.gameObject.AddComponent<ArenaPractice>();
            var practice = new SerializedObject(component);
            var glowProperty = practice.FindProperty("practiceGlow");
            if (added)
            {
                practice.FindProperty("view").objectReferenceValue = view;
                practice.FindProperty("practiceSurface").objectReferenceValue = shader;
                practice.FindProperty("cube").objectReferenceValue = GetPrimitiveMesh(PrimitiveType.Cube);
                practice.FindProperty("sphere").objectReferenceValue = GetPrimitiveMesh(PrimitiveType.Sphere);
                practice.FindProperty("cylinder").objectReferenceValue = GetPrimitiveMesh(PrimitiveType.Cylinder);
            }
            glowProperty.objectReferenceValue = glow;
            bool modified = practice.ApplyModifiedPropertiesWithoutUndo();
            if ((added || modified) && !EditorSceneManager.SaveScene(scene))
                throw new IOException($"Could not save {ScenePath}.");
        }

        private static void EnsureAlwaysIncludedShaders(params Shader[] shaders)
        {
            var graphicsSettings = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/GraphicsSettings.asset").FirstOrDefault();
            if (graphicsSettings == null)
                return;

            var so = new SerializedObject(graphicsSettings);
            SerializedProperty prop = so.FindProperty("m_AlwaysIncludedShaders");
            if (prop == null || !prop.isArray)
                return;

            bool changed = false;
            foreach (Shader shader in shaders)
            {
                if (!shader)
                    continue;
                bool exists = false;
                for (int i = 0; i < prop.arraySize; i++)
                {
                    if (prop.GetArrayElementAtIndex(i).objectReferenceValue == shader)
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    int idx = prop.arraySize;
                    prop.InsertArrayElementAtIndex(idx);
                    prop.GetArrayElementAtIndex(idx).objectReferenceValue = shader;
                    changed = true;
                }
            }

            if (changed)
            {
                so.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssets();
            }
        }

        private static Mesh GetPrimitiveMesh(PrimitiveType type)
        {
            GameObject primitive = GameObject.CreatePrimitive(type);
            Mesh result = primitive.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(primitive);
            return result;
        }

        private static void EnsureAssetFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder($"{parent}/{name}"))
                AssetDatabase.CreateFolder(parent, name);
        }

        public static void BuildAndroid()
        {
            Configure();
            EditorUserBuildSettings.buildAppBundle = false;
            string apk = Path.GetFullPath("Builds/PicoArena-MR.apk");
            Directory.CreateDirectory(Path.GetDirectoryName(apk));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                locationPathName = apk,
                target = BuildTarget.Android,
                options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Android build ended with {report.summary.result}.");
            Debug.Log($"[PicoArena] Android build succeeded: {apk}");
            Debug.Log("Build succeeded!");
        }

        [MenuItem("PICO Arena/Build Windows Preview")]
        public static void BuildDesktop()
        {
            UpdatePracticeScene();
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1440;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.resizableWindow = true;
            string executable = Path.GetFullPath("Builds/Windows/PicoArena.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(executable));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = executable,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Windows build ended with {report.summary.result}.");
            Debug.Log($"[PicoArena] Windows preview built: {executable}");
            Debug.Log("Build succeeded!");
        }

        [MenuItem("PICO Arena/Build Linux Preview")]
        public static void BuildLinux()
        {
            UpdatePracticeScene();
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            string executable = Path.GetFullPath("Builds/Linux/PicoArena.x86_64");
            Directory.CreateDirectory(Path.GetDirectoryName(executable));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = executable,
                target = BuildTarget.StandaloneLinux64,
                options = BuildOptions.None
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"Linux build ended with {report.summary.result}.");
            Debug.Log($"[PicoArena] Linux preview built: {executable}");
            Debug.Log("Build succeeded!");
        }
    }
}
