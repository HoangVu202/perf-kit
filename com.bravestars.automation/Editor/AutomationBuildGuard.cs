using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Bravestars.Automation.Editor
{
    /// <summary>
    /// An Android App Bundle (.aab) is a store build and must never contain the automation tools. Two independent checks:
    /// <list type="number">
    /// <item>Before the build: AUTOMATION_ENABLED in Player Settings or the active Build Profile → fail.</item>
    /// <item>After player scripts compiled: Bravestars.Automation.dll present in the build → fail. This is the
    /// authoritative check, since that assembly only compiles when the define is really active.</item>
    /// </list>
    /// There is deliberately no setting to bypass this.
    /// </summary>
    internal sealed class AutomationBuildGuard : IPreprocessBuildWithReport, IPostBuildPlayerScriptDLLs
    {
        const string RuntimeAssembly = "Bravestars.Automation.dll";

        public int callbackOrder => -1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!IsAppBundleBuild(report))
                return;

            if (ScriptingDefines.IsEnabledForBuild(NamedBuildTarget.Android, AutomationPaths.Define))
                throw new BuildFailedException(Message(AutomationPaths.Define + " is defined for Android"));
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
            var message = "[Automation] Build blocked: " + detail + " while building an .aab. " +
                          "Automation must never ship in a store build. Remove " + AutomationPaths.Define +
                          " (Tools/Automation/Disable " + AutomationPaths.Define + ", or the Build Profile's scripting defines) and build again.";
            Debug.LogError(message);
            return message;
        }
    }
}
