using System;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using Unity.XR.PICO.TOBSupport;
#endif

namespace PicoArena
{
    /// <summary>
    /// Keeps the PICO headset awake while PicoArena is running in the foreground.
    /// Screen.sleepTimeout maps to Android's FLAG_KEEP_SCREEN_ON on every PICO model.
    /// Enterprise devices additionally disable the PICO system auto-sleep timeout while
    /// the app is active, restoring the previous setting when the app pauses or exits.
    /// </summary>
    internal static class PicoKeepAwake
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool enabled;
        private static bool paused;
        private static int previousScreenTimeout;
        private static bool enterpriseAcquired;
        private static bool enterpriseBound;
        private static bool sleepConfigured;
        private static bool sleepChanged;
        private static SleepDelayTimeEnum previousSleepDelay;
        private static float nextSleepApplyAt;
        private static Action<bool> enterpriseBoundHandler;
#endif

        internal static void Enable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (enabled)
                return;
            enabled = true;
            paused = false;
            previousScreenTimeout = Screen.sleepTimeout;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            if (!enterpriseAcquired)
            {
                enterpriseAcquired = true;
                enterpriseBoundHandler ??= OnEnterpriseBound;
                PicoEnterpriseBridge.Acquire(enterpriseBoundHandler);
            }
            else if (PicoEnterpriseBridge.IsBound)
            {
                enterpriseBound = true;
            }
            Debug.Log("[PicoArena][Power] Keep-awake enabled (Screen.sleepTimeout=NeverSleep).");
#endif
        }

        internal static void Tick()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled || paused || !enterpriseBound || sleepConfigured)
                return;
            if (Time.unscaledTime < nextSleepApplyAt)
                return;
            ApplySystemSleepTimeout();
#endif
        }

        internal static void SetPaused(bool value)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled || paused == value)
                return;
            paused = value;
            Screen.sleepTimeout = paused ? previousScreenTimeout : SleepTimeout.NeverSleep;
            if (paused)
                RestoreSystemSleepTimeout();
#endif
        }

        internal static void Disable()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!enabled)
                return;
            RestoreSystemSleepTimeout();
            Screen.sleepTimeout = previousScreenTimeout;
            enabled = false;
            enterpriseBound = false;
            if (enterpriseAcquired)
            {
                enterpriseAcquired = false;
                PicoEnterpriseBridge.Release(enterpriseBoundHandler);
                enterpriseBoundHandler = null;
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void OnEnterpriseBound(bool bound)
        {
            if (!enabled)
                return;
            enterpriseBound = bound;
            if (!bound)
                return;
            sleepConfigured = false;
            nextSleepApplyAt = 0f;
        }

        private static void ApplySystemSleepTimeout()
        {
            sleepConfigured = true;
            try
            {
                SleepDelayTimeEnum current = PXR_Enterprise.GetSleepDelay();
                if (!sleepChanged)
                    previousSleepDelay = current;
                if (current == SleepDelayTimeEnum.NEVER)
                    return;

                var requested = SleepDelayTimeEnum.NEVER;
                int result = PXR_Enterprise.SetSystemAutoSleepTime(requested);
                if (result != 0)
                {
                    Debug.LogWarning($"[PicoArena][Power] Could not set system auto-sleep to never ({result}); trying 30 minutes.");
                    requested = SleepDelayTimeEnum.ONE_THOUSAND_AND_EIGHT_HUNDRED;
                    result = PXR_Enterprise.SetSystemAutoSleepTime(requested);
                }
                if (result != 0)
                {
                    Debug.LogWarning($"[PicoArena][Power] Could not extend system auto-sleep timeout ({result}).");
                    sleepConfigured = false;
                    nextSleepApplyAt = Time.unscaledTime + 5f;
                    return;
                }
                sleepChanged = true;
                Debug.Log($"[PicoArena][Power] System sleep policy set to {requested} (was {current}).");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Power] System sleep timeout unavailable: {ex.Message}");
                sleepConfigured = false;
                nextSleepApplyAt = Time.unscaledTime + 5f;
            }
        }

        private static void RestoreSystemSleepTimeout()
        {
            if (!sleepConfigured && !sleepChanged)
                return;
            sleepConfigured = false;
            nextSleepApplyAt = 0f;
            if (!sleepChanged)
                return;
            try
            {
                int result = PXR_Enterprise.SetSystemAutoSleepTime(previousSleepDelay);
                if (result != 0)
                    Debug.LogWarning($"[PicoArena][Power] Could not restore system auto-sleep timeout ({result}).");
                else
                {
                    sleepChanged = false;
                    Debug.Log($"[PicoArena][Power] Restored system auto-sleep timeout ({previousSleepDelay}).");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Power] Could not restore system sleep timeout: {ex.Message}");
            }
        }
#endif
    }
}
