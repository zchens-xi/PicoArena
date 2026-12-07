#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace PicoArena.Editor
{
    internal sealed class PicoArenaSpatialPermission : IPostGenerateGradleAndroidProject
    {
        private const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        private static readonly string[] RequiredPermissions =
        {
            "com.picovr.permission.SPATIAL_DATA",
            "android.permission.CAMERA",
            "android.permission.RECORD_AUDIO",
            "android.permission.ACCESS_WIFI_STATE",
            "android.permission.CHANGE_WIFI_MULTICAST_STATE",
            "android.permission.WAKE_LOCK"
        };

        public int callbackOrder => 1000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src/main/AndroidManifest.xml");
            var document = new XmlDocument { PreserveWhitespace = true };
            document.Load(manifestPath);
            XmlElement manifest = document.DocumentElement;
            XmlNode applicationNode = manifest.SelectSingleNode("application");
            bool modified = false;

            // Integration SDK 3.4 declares SPATIAL_DATA for scene/mesh and PICO 4 Ultra Enterprise
            // camera streaming (OpenCameraAsyncfor4U) requires android.permission.CAMERA.
            foreach (string requiredPermission in RequiredPermissions)
            {
                bool exists = false;
                foreach (XmlElement permission in manifest.GetElementsByTagName("uses-permission"))
                {
                    if (permission.GetAttribute("name", AndroidNamespace) == requiredPermission)
                    {
                        exists = true;
                        break;
                    }
                }

                if (!exists)
                {
                    XmlElement entry = document.CreateElement("uses-permission");
                    entry.SetAttribute("name", AndroidNamespace, requiredPermission);
                    manifest.InsertBefore(entry, applicationNode);
                    modified = true;
                }
            }

            if (modified)
                document.Save(manifestPath);
        }
    }
}
#endif
