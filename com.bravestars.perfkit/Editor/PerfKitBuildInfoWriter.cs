using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Bravestars.Perf.Editor
{
    /// <summary>
    /// Puts the project folder into PerfKit builds (Resources/<see cref="PerfKitBuildInfo.ResourcesPath"/>.txt) so each
    /// session's meta.json can name the repo it was built from. The file exists only during the build: it is written
    /// before, deleted after, and a leftover from a failed build is deleted on the next Editor load. Builds without
    /// PERFKIT_ENABLED get nothing (an .aab with the define is already blocked by <see cref="PerfKitBuildGuard"/>).
    /// </summary>
    internal sealed class PerfKitBuildInfoWriter : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        internal const string Root = PerfKitPaths.GameFolder + "/BuildInfo";
        internal const string AssetPath = Root + "/Resources/" + PerfKitBuildInfo.ResourcesPath + ".txt";

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            Remove();
            var group = BuildPipeline.GetBuildTargetGroup(report.summary.platform);
            if (!PerfKitDefines.IsEnabledForBuild(NamedBuildTarget.FromBuildTargetGroup(group)))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(AssetPath));
            File.WriteAllText(AssetPath, PerfKitPaths.ProjectRoot());
            AssetDatabase.ImportAsset(AssetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        public void OnPostprocessBuild(BuildReport report) => Remove();

        internal static void Remove()
        {
            if (AssetDatabase.IsValidFolder(Root))
                AssetDatabase.DeleteAsset(Root);
            else if (Directory.Exists(Root))
                Directory.Delete(Root, true);
            if (File.Exists(Root + ".meta"))
                File.Delete(Root + ".meta");
        }
    }

    /// <summary>Deletes the build-info file left behind by a build that failed before its post-process step.</summary>
    [InitializeOnLoad]
    internal static class PerfKitBuildInfoCleanup
    {
        static PerfKitBuildInfoCleanup()
        {
            EditorApplication.delayCall += () =>
            {
                if (!BuildPipeline.isBuildingPlayer && Directory.Exists(PerfKitBuildInfoWriter.Root))
                    PerfKitBuildInfoWriter.Remove();
            };
        }
    }
}
