using System;
using System.Net;
using UnityEngine;

namespace PicoArena
{
    internal struct WifiTelemetrySnapshot
    {
        internal int FreqMhz;
        internal int RssiDbm;
        internal int LinkMbps;
        internal int WifiStandard;
    }

    /// <summary>
    /// Acquires Android WIFI_MODE_FULL_LOW_LATENCY WifiLock and MulticastLock on PICO 4 Ultra
    /// to prevent 802.11 PSM/DTIM sleep (100-300 ms UDP spikes) and broadcast filtering,
    /// exposes low-overhead Android Wi-Fi diagnostics (6GHz/5GHz/2.4GHz, Wi-Fi 7/6, RSSI, LinkSpeed),
    /// and raises .NET HTTP concurrent connection limits on all platforms.
    /// </summary>
    internal sealed class PicoAndroidWifiLock : IDisposable
    {
        private static bool netDefaultsConfigured;
        private static WifiTelemetrySnapshot cachedTelemetry;
        private static float lastTelemetrySampleAt = float.NegativeInfinity;

#if UNITY_ANDROID && !UNITY_EDITOR
        private const int WifiModeFullHighPerf = 3;
        private const int WifiModeFullLowLatency = 4; // Android API 29+ (PICO 4 Ultra is API 34)
        private AndroidJavaObject wifiLock;
        private AndroidJavaObject multicastLock;
        private bool locksHeld;
#endif
        private bool disposed;

        internal static WifiTelemetrySnapshot GetWifiTelemetry(float now)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (now - lastTelemetrySampleAt < 2.0f)
                return cachedTelemetry;
            lastTelemetrySampleAt = now;
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (AndroidJavaObject appContext = activity?.Call<AndroidJavaObject>("getApplicationContext"))
                using (AndroidJavaObject wifiManager = appContext?.Call<AndroidJavaObject>("getSystemService", "wifi"))
                using (AndroidJavaObject info = wifiManager?.Call<AndroidJavaObject>("getConnectionInfo"))
                {
                    if (info != null)
                    {
                        var snap = new WifiTelemetrySnapshot
                        {
                            FreqMhz = info.Call<int>("getFrequency"),
                            RssiDbm = info.Call<int>("getRssi"),
                            LinkMbps = info.Call<int>("getLinkSpeed"),
                            WifiStandard = 0
                        };
                        try
                        {
                            // Android API 30+: 4=11n, 5=11ac, 6=11ax (Wi-Fi 6), 8=11be (Wi-Fi 7)
                            snap.WifiStandard = info.Call<int>("getWifiStandard");
                        }
                        catch
                        {
                            snap.WifiStandard = 0;
                        }
                        cachedTelemetry = snap;
                    }
                }
            }
            catch
            {
            }
            return cachedTelemetry;
#else
            return cachedTelemetry;
#endif
        }

        internal static void EnsureNetDefaults()
        {
            if (netDefaultsConfigured)
                return;
            netDefaultsConfigured = true;
            try
            {
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.UseNagleAlgorithm = false;
            }
            catch
            {
            }
        }

        internal PicoAndroidWifiLock()
        {
            EnsureNetDefaults();
#if UNITY_ANDROID && !UNITY_EDITOR
            AcquireAndroidLocks();
#endif
        }

        internal void SetPaused(bool paused)
        {
            if (disposed)
                return;
#if UNITY_ANDROID && !UNITY_EDITOR
            if (paused)
                ReleaseAndroidLocks();
            else
                AcquireAndroidLocks();
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void AcquireAndroidLocks()
        {
            if (locksHeld)
                return;
            try
            {
                if (wifiLock == null || multicastLock == null)
                {
                    using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    using (AndroidJavaObject activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                    using (AndroidJavaObject appContext = activity?.Call<AndroidJavaObject>("getApplicationContext"))
                    using (AndroidJavaObject wifiManager = appContext?.Call<AndroidJavaObject>("getSystemService", "wifi"))
                    {
                        if (wifiManager == null)
                            return;

                        if (wifiLock == null)
                        {
                            try
                            {
                                wifiLock = wifiManager.Call<AndroidJavaObject>(
                                    "createWifiLock", WifiModeFullLowLatency, "PicoArenaLowLatency");
                            }
                            catch
                            {
                                wifiLock = wifiManager.Call<AndroidJavaObject>(
                                    "createWifiLock", WifiModeFullHighPerf, "PicoArenaHighPerf");
                            }
                            wifiLock?.Call("setReferenceCounted", false);
                        }

                        if (multicastLock == null)
                        {
                            multicastLock = wifiManager.Call<AndroidJavaObject>(
                                "createMulticastLock", "PicoArenaLanDiscovery");
                            multicastLock?.Call("setReferenceCounted", false);
                        }
                    }
                }

                wifiLock?.Call("acquire");
                multicastLock?.Call("acquire");
                locksHeld = true;
                Debug.Log("[PicoArena][Net] Acquired Android LOW_LATENCY WifiLock + MulticastLock.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena][Net] Failed to acquire Android Wi-Fi locks: {ex.Message}");
            }
        }

        private void ReleaseAndroidLocks()
        {
            if (!locksHeld)
                return;
            locksHeld = false;
            try
            {
                if (wifiLock != null && wifiLock.Call<bool>("isHeld"))
                    wifiLock.Call("release");
            }
            catch
            {
            }
            try
            {
                if (multicastLock != null && multicastLock.Call<bool>("isHeld"))
                    multicastLock.Call("release");
            }
            catch
            {
            }
        }
#endif

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
#if UNITY_ANDROID && !UNITY_EDITOR
            ReleaseAndroidLocks();
            try { wifiLock?.Dispose(); } catch { }
            try { multicastLock?.Dispose(); } catch { }
            wifiLock = null;
            multicastLock = null;
#endif
        }
    }
}
