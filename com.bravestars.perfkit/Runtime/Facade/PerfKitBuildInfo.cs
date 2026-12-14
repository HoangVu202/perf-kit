using System.IO;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Where the player was built from. For builds with PERFKIT_ENABLED the Editor writes
    /// <c>Resources/PerfKitBuildInfo.txt</c> for the duration of the build (PerfKitBuildInfoWriter); sessions record it in
    /// meta.json as "projectPath" so perfkit Desktop can find the game repo without a manual mapping.
    /// </summary>
    public static class PerfKitBuildInfo
    {
        public const string ResourcesPath = "PerfKitBuildInfo";

        static bool loaded;
        static string projectPath;

        /// <summary>The project folder of the build (the open project in the Editor), or null when the build has none.</summary>
        public static string ProjectPath
        {
            get
            {
                if (Application.isEditor)
                    return Path.GetDirectoryName(Application.dataPath);
                if (!loaded)
                {
                    loaded = true;
                    var asset = Resources.Load<TextAsset>(ResourcesPath);
                    if (asset != null)
                    {
                        var text = asset.text.Trim();
                        projectPath = text.Length == 0 ? null : text;
                        Resources.UnloadAsset(asset);
                    }
                }
                return projectPath;
            }
        }
    }
}
