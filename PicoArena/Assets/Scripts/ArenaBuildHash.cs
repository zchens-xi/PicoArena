using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace PicoArena
{
    internal static class ArenaBuildHash
    {
        internal const string FileName = "arena-build-hash.txt";
        internal const byte PacketMarker = 0xfa;
        internal const int HeaderSize = 33;
        internal static readonly string Value = Read();
        internal static readonly byte[] Header = BuildHeader();

        private static string Read()
        {
            try
            {
#if UNITY_EDITOR
                return ArenaBuildHashSources.Compute(Path.GetDirectoryName(Application.dataPath));
#elif UNITY_ANDROID
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                using var assets = activity.Call<AndroidJavaObject>("getAssets");
                using var stream = assets.Call<AndroidJavaObject>("open", FileName);
                using var reader = new AndroidJavaObject("java.io.InputStreamReader", stream, "UTF-8");
                using var lines = new AndroidJavaObject("java.io.BufferedReader", reader);
                try { return lines.Call<string>("readLine")?.Trim() ?? ""; }
                finally { lines.Call("close"); }
#else
                return File.ReadAllText(Path.Combine(Application.streamingAssetsPath, FileName)).Trim();
#endif
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[PicoArena] 联机版本哈希读取失败：{ex.Message}");
                return "";
            }
        }

        private static byte[] BuildHeader()
        {
            if (Value.Length != (HeaderSize - 1) * 2)
                return null;
            var header = new byte[HeaderSize];
            header[0] = PacketMarker;
            for (int i = 1; i < header.Length; i++)
            {
                if (!byte.TryParse(Value.Substring((i - 1) * 2, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out header[i]))
                    return null;
            }
            return header;
        }

        internal static bool Matches(string value) => Header != null &&
            string.Equals(Value, value, StringComparison.Ordinal);

        internal static int Unwrap(byte[] packet, int length)
        {
            if (Header == null || length <= HeaderSize)
                return 0;
            for (int i = 0; i < HeaderSize; i++)
            {
                if (packet[i] != Header[i])
                    return 0;
            }
            int payloadLength = length - HeaderSize;
            Buffer.BlockCopy(packet, HeaderSize, packet, 0, payloadLength);
            return payloadLength;
        }
    }
}
