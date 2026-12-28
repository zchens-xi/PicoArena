using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using Unity.XR.PICO.TOBSupport;
#endif

namespace PicoArena
{
    /// <summary>
    /// Coordinates the process-wide PICO Enterprise TOB service binding so multiple subsystems
    /// (PICOCast in ArenaFpvCapture and offline ArUco marker alignment in ArenaProbe) safely share
    /// one Init/Bind/UnBind lifecycle without conflicting or prematurely unbinding each other.
    /// </summary>
    internal static class PicoEnterpriseBridge
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private static readonly List<Action<bool>> Listeners = new List<Action<bool>>();
        private static bool initialized;
        private static bool? retail;
        internal static bool Retail
        {
            get
            {
                if (!retail.HasValue)
                {
                    using var build = new AndroidJavaClass("android.os.Build");
                    retail = string.Equals(build.GetStatic<string>("MODEL"), "A8110", StringComparison.OrdinalIgnoreCase);
                }
                return retail.Value;
            }
        }
        private static bool binding;
        private static bool isBound;
        private static int refCount;
#endif

        internal static bool IsBound
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                return isBound;
#else
                return false;
#endif
            }
        }

        internal static void Acquire(Action<bool> onBoundChanged)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (Retail) { onBoundChanged?.Invoke(false); return; }
            refCount++;
            if (onBoundChanged != null && !Listeners.Contains(onBoundChanged))
                Listeners.Add(onBoundChanged);

            if (isBound)
            {
                try { onBoundChanged?.Invoke(true); } catch { }
                return;
            }
            EnsureBindStarted();
#else
            onBoundChanged?.Invoke(false);
#endif
        }

        internal static void RetryBind()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (isBound || binding || refCount <= 0)
                return;
            EnsureBindStarted();
#endif
        }

        internal static void Release(Action<bool> onBoundChanged)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (onBoundChanged != null)
                Listeners.Remove(onBoundChanged);
            refCount = Mathf.Max(0, refCount - 1);
            if (refCount == 0 && initialized)
            {
                initialized = false;
                binding = false;
                isBound = false;
                try
                {
                    PXR_Enterprise.UnBindEnterpriseService();
                }
                catch
                {
                }
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void EnsureBindStarted()
        {
            if (binding || isBound)
                return;
            binding = true;
            try
            {
                if (!initialized)
                {
                    bool initOk = PXR_Enterprise.InitEnterpriseService(false);
                    initialized = true;
                    Debug.Log($"[PicoArena][Enterprise] InitEnterpriseService={initOk}");
                }
                PXR_Enterprise.BindEnterpriseService(bound =>
                {
                    binding = false;
                    isBound = bound;
                    Debug.Log($"[PicoArena][Enterprise] BindEnterpriseService bound={bound} (listeners={Listeners.Count})");
                    var snapshot = Listeners.ToArray();
                    for (int i = 0; i < snapshot.Length; i++)
                    {
                        try { snapshot[i]?.Invoke(bound); } catch { }
                    }
                });
            }
            catch (Exception ex)
            {
                binding = false;
                isBound = false;
                Debug.LogWarning($"[PicoArena][Enterprise] Service bind failed: {ex.Message}");
                var snapshot = Listeners.ToArray();
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i]?.Invoke(false); } catch { }
                }
            }
        }
#endif
    }
}
