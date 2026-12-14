using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Bravestars.Automation.Editor
{
    /// <summary>Tools/Automation: toggle AUTOMATION_ENABLED and create Assets/Automation.</summary>
    public static class AutomationMenu
    {
        const string Root = "Tools/Automation/";

        [MenuItem(Root + "Enable " + AutomationPaths.Define, priority = 1)]
        static void Enable() => SetEnabled(true);

        [MenuItem(Root + "Enable " + AutomationPaths.Define, true)]
        static bool EnableValidate() => !IsEnabled();

        [MenuItem(Root + "Disable " + AutomationPaths.Define, priority = 2)]
        static void Disable() => SetEnabled(false);

        [MenuItem(Root + "Disable " + AutomationPaths.Define, true)]
        static bool DisableValidate() => IsEnabled();

        [MenuItem(Root + "Setup Project", priority = 10)]
        static void SetupMenu()
        {
            Debug.Log("[Automation] Setup Project:\n- " + string.Join("\n- ", Setup()));
        }

        public static bool IsEnabled() => ScriptingDefines.IsInPlayerSettings(ScriptingDefines.CurrentTarget, AutomationPaths.Define);

        public static void SetEnabled(bool enabled)
        {
            var target = ScriptingDefines.CurrentTarget;
            ScriptingDefines.SetInPlayerSettings(target, AutomationPaths.Define, enabled);
            Debug.Log("[Automation] " + AutomationPaths.Define + (enabled ? " added for " : " removed for ") + target.TargetName +
                      (enabled ? ". Remember: .aab builds are blocked while it is defined." : "."));
        }

        /// <summary>Creates Assets/Automation (Commands, Generated with an empty registry). Safe to run again.</summary>
        public static List<string> Setup()
        {
            var report = new List<string>();
            foreach (var path in new[] { AutomationPaths.CommandsFolder, AutomationPaths.GeneratedFolder })
            {
                if (Directory.Exists(path))
                    continue;
                Directory.CreateDirectory(path);
                report.Add("created " + path);
            }

            if (!File.Exists(AutomationPaths.GeneratedRegistryPath))
            {
                File.WriteAllText(AutomationPaths.GeneratedRegistryPath, AutomationPaths.EmptyRegistrySource);
                report.Add("created " + AutomationPaths.GeneratedRegistryPath + " (filled after the next compilation with " +
                           AutomationPaths.Define + ")");
            }

            AssetDatabase.Refresh();
            if (!IsEnabled())
                report.Add(AutomationPaths.Define + " is off: enable it (Tools/Automation/Enable " + AutomationPaths.Define + ") to write commands");
            return report;
        }
    }
}
