using Bravestars.Automation.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEngine;

namespace Bravestars.Perf.Editor
{
    /// <summary>
    /// Reads and toggles PERFKIT_ENABLED in Player Settings and in the active Build Profile. PerfKit.Runtime needs the
    /// Automation package, so PERFKIT_ENABLED always comes with AUTOMATION_ENABLED: enabling adds both, and a project
    /// with only PERFKIT_ENABLED gets AUTOMATION_ENABLED added (otherwise game code under #if PERFKIT_ENABLED would not compile).
    /// </summary>
    [InitializeOnLoad]
    internal static class PerfKitDefines
    {
        public const string Symbol = PerfKit.Define;

        static PerfKitDefines()
        {
            EditorApplication.delayCall += EnsureAutomationDefine;
            // Also from the previous domain when the current compilation fails because of the missing define.
            CompilationPipeline.compilationFinished += _ => EnsureAutomationDefine();
        }

        public static NamedBuildTarget CurrentTarget => ScriptingDefines.CurrentTarget;

        public static bool IsInPlayerSettings(NamedBuildTarget target) => ScriptingDefines.IsInPlayerSettings(target, Symbol);

        public static bool IsEnabledForBuild(NamedBuildTarget target) => ScriptingDefines.IsEnabledForBuild(target, Symbol);

        public static void SetInPlayerSettings(NamedBuildTarget target, bool enabled)
        {
            ScriptingDefines.SetInPlayerSettings(target, Symbol, enabled);
            if (enabled && !ScriptingDefines.IsInPlayerSettings(target, AutomationPaths.Define))
                ScriptingDefines.SetInPlayerSettings(target, AutomationPaths.Define, true);
        }

        static void EnsureAutomationDefine()
        {
            var target = CurrentTarget;
            if (!IsInPlayerSettings(target) || ScriptingDefines.IsInPlayerSettings(target, AutomationPaths.Define))
                return;
            ScriptingDefines.SetInPlayerSettings(target, AutomationPaths.Define, true);
            Debug.LogWarning("[PerfKit] " + Symbol + " needs " + AutomationPaths.Define + " (PerfKit runs commands of the Automation " +
                             "package): added it for " + target.TargetName + ".");
        }
    }
}
