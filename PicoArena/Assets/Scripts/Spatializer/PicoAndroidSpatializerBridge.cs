#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine;
using UnityEngine.Scripting;

namespace PicoArena.Spatializer
{
    [Preserve]
    internal static class PicoAndroidSpatializerBridge
    {
        [Preserve]
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterSpatializerHook()
        {
            ArenaAudio.androidSpatializerInitHook = InitializeSpatializer;
        }

        [Preserve]
        private static bool InitializeSpatializer(
            AudioListener listener,
            GameObject[] spatialObjects,
            GameObject poolRoot,
            float minDistance,
            float maxDistance,
            out Component ownedContext)
        {
            ownedContext = null;
            if (listener != null)
            {
                if (!listener.TryGetComponent<PXR_Audio_Spatializer_AudioListener>(out _))
                    listener.gameObject.AddComponent<PXR_Audio_Spatializer_AudioListener>();
            }

            if (spatialObjects != null)
            {
                for (int i = 0; i < spatialObjects.Length; i++)
                {
                    GameObject go = spatialObjects[i];
                    if (!go)
                        continue;
                    if (!go.TryGetComponent<PXR_Audio_Spatializer_AudioSource>(out var pxrSrc))
                        pxrSrc = go.AddComponent<PXR_Audio_Spatializer_AudioSource>();
                    pxrSrc.SetDopplerStatus(false);
                    pxrSrc.SetMinAttenuationRange(minDistance);
                    pxrSrc.SetMaxAttenuationRange(maxDistance);
                    pxrSrc.SetSize(0.18f);
                    pxrSrc.SetReflectionGainDB(-12f);
                }
            }

            var ctx = PXR_Audio_Spatializer_Context.Instance ?? Object.FindObjectOfType<PXR_Audio_Spatializer_Context>();
            if (ctx == null && listener != null && poolRoot != null)
            {
                var added = poolRoot.AddComponent<PXR_Audio_Spatializer_Context>();
                added.spatializerApiImpl = PXR_Audio.Spatializer.SpatializerApiImpl.unity;
                ownedContext = added;
                ctx = added;
            }

            return listener != null && ctx != null;
        }
    }
}
#endif
