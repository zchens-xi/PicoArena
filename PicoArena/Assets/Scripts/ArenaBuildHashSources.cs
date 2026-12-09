#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace PicoArena
{
    internal static class ArenaBuildHashSources
    {
        // Keep these source inputs and the record format in sync with Server/arena_build_hash.py.
        private static readonly string[] Files =
        {
            "Packages/manifest.json", "Server/arena_build_hash.py", "Server/arena_server.py",
            "Server/camera_calibrator.py", "Server/eight_point_camera.py", "Server/room_codes.py", "Server/room_scan.py"
        };
        private static readonly string[] Folders = { "Assets/Scripts", "Assets/Shaders", "Assets/Resources/Models", "Assets/Resources/Practice" };
        private static readonly HashSet<string> TextExtensions = new HashSet<string>
        {
            ".asmdef", ".cs", ".hlsl", ".json", ".py", ".shader"
        };

        internal static string Compute(string projectRoot)
        {
            var files = new List<string>(Files);
            foreach (string folder in Folders)
            {
                string path = Path.Combine(projectRoot, folder);
                files.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(projectRoot, file).Replace('\\', '/'))
                    .Where(file => TextExtensions.Contains(Path.GetExtension(file)) || Path.GetExtension(file) == ".fbx"));
            }

            using var sha = SHA256.Create();
            var records = new StringBuilder();
            foreach (string file in files.OrderBy(file => file, StringComparer.Ordinal))
            {
                byte[] content = File.ReadAllBytes(Path.Combine(projectRoot, file));
                if (TextExtensions.Contains(Path.GetExtension(file)))
                    content = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(content).Replace("\r\n", "\n"));
                records.Append(Hex(sha.ComputeHash(content))).Append("  ").Append(file).Append('\n');
            }
            return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(records.ToString())));
        }

        private static string Hex(byte[] value) => BitConverter.ToString(value).Replace("-", "").ToLowerInvariant();
    }
}
#endif
