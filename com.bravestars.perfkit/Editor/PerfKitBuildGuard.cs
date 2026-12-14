using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Bravestars.Perf.Editor
{
    /// <summary>
    /// An Android App Bundle (.aab) is a store build and must never contain PerfKit. Two independent checks:
    /// <list type="number">
    /// <item>Before the build: PERFKIT_ENABLED in Player Settings or the active Build Profile → fail.</item>
    /// <item>After player scripts compiled: PerfKit.Runtime.dll present in the build → fail. This is the
    /// authoritative check, since that assembly only compiles when the define is really active.</item>
    /// </list>
    /// There is deliberately no setting to bypass this. The build fails instead of removing the define, because a
    /// define change in the middle of a build is not guaranteed to recompile the scripts in time.
    /// </summary>
    internal sealed class PerfKitBuildGuard : IPreprocessBuildWithReport, IPostBuildPlayerScriptDLLs
    {
        const string RuntimeAssembly = "PerfKit.Runtime.dll";

        public int callbackOrder => -1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!IsAppBundleBuild(report))
                return;

            if (PerfKitDefines.IsEnabledForBuild(NamedBuildTarget.Android))
                throw new BuildFailedException(Message("PERFKIT_ENABLED is defined for Android"));
        }

        public void OnPostBuildPlayerScriptDLLs(BuildReport report)
        {
            if (!IsAppBundleBuild(report))
                return;

            foreach (var file in report.GetFiles())
            {
                if (string.Equals(Path.GetFileName(file.path), RuntimeAssembly, StringComparison.OrdinalIgnoreCase))
                    throw new BuildFailedException(Message(RuntimeAssembly + " was compiled into the build"));
            }
        }

        static bool IsAppBundleBuild(BuildReport report)
        {
            return report.summary.platform == BuildTarget.Android && EditorUserBuildSettings.buildAppBundle;
        }

        static string Message(string detail)
        {
            var message = "[PerfKit] Build blocked: " + detail + " while building an .aab. " +
                          "PerfKit must never ship in a store build. Remove PERFKIT_ENABLED " +
                          "(Tools/PerfKit/Disable PERFKIT_ENABLED, or the Build Profile's scripting defines) and build again.";
            Debug.LogError(message);
            return message;
        }
    }
}
