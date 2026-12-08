using System.IO;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace PicoArena.Editor
{
    internal sealed class ArenaBuildHashProcessor : BuildPlayerProcessor, IPostprocessBuildWithReport
    {
        private static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        private static string StampPath => Path.Combine(ProjectRoot, "Library", ArenaBuildHash.FileName);

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            string hash = ArenaBuildHashSources.Compute(ProjectRoot);
            File.WriteAllText(StampPath, hash + "\n");
            context.AddAdditionalPathToStreamingAssets(StampPath, ArenaBuildHash.FileName);
            Debug.Log($"[PicoArena] LAN build hash: {hash}");
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            // The sidecar also lets a deployment with only the Server folder use the same version.
            File.Copy(StampPath, report.summary.outputPath + ".arena-build-hash.txt", overwrite: true);
        }
    }
}
