#if UNITY_ANDROID
using System.IO;
using System.Xml;
using UnityEditor.Android;

namespace PicoArena.Editor
{
    internal sealed class PicoArenaSpatialPermission : IPostGenerateGradleAndroidProject
    {
        private const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        private const string SpatialPermission = "com.picovr.permission.SPATIAL_DATA";

        public int callbackOrder => 1000;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            string manifestPath = Path.Combine(path, "src/main/AndroidManifest.xml");
            var document = new XmlDocument { PreserveWhitespace = true };
            document.Load(manifestPath);
            XmlElement manifest = document.DocumentElement;

            // Integration SDK 3.4 declares this for scene and mesh features. Anchor-only builds also request it.
            foreach (XmlElement permission in manifest.GetElementsByTagName("uses-permission"))
            {
                if (permission.GetAttribute("name", AndroidNamespace) == SpatialPermission)
                    return;
            }

            XmlElement entry = document.CreateElement("uses-permission");
            entry.SetAttribute("name", AndroidNamespace, SpatialPermission);
            manifest.InsertBefore(entry, manifest.SelectSingleNode("application"));
            document.Save(manifestPath);
        }
    }
}
#endif
