using System.IO;
using UnityEditor;
using UnityEngine;

namespace Bravestars.Perf.Editor
{
    internal static class PerfKitMenu
    {
        const string Root = "Tools/PerfKit/";
        const string ConfigFolder = PerfKitPaths.ConfigFolder;
        const string ConfigPath = PerfKitPaths.ConfigPath;

        [MenuItem(Root + "Enable PERFKIT_ENABLED", priority = 1)]
        static void Enable()
        {
            PerfKitDefines.SetInPlayerSettings(PerfKitDefines.CurrentTarget, true);
            Debug.Log("[PerfKit] PERFKIT_ENABLED (and AUTOMATION_ENABLED) added for " + PerfKitDefines.CurrentTarget.TargetName +
                      ". Remember: .aab builds are blocked while it is defined.");
        }

        [MenuItem(Root + "Enable PERFKIT_ENABLED", true)]
        static bool EnableValidate() => !PerfKitDefines.IsInPlayerSettings(PerfKitDefines.CurrentTarget);

        [MenuItem(Root + "Disable PERFKIT_ENABLED", priority = 2)]
        static void Disable()
        {
            PerfKitDefines.SetInPlayerSettings(PerfKitDefines.CurrentTarget, false);
            Debug.Log("[PerfKit] PERFKIT_ENABLED removed for " + PerfKitDefines.CurrentTarget.TargetName +
                      ". AUTOMATION_ENABLED stays (Tools/Automation/Disable AUTOMATION_ENABLED removes it).");
        }

        [MenuItem(Root + "Disable PERFKIT_ENABLED", true)]
        static bool DisableValidate() => PerfKitDefines.IsInPlayerSettings(PerfKitDefines.CurrentTarget);

        [MenuItem(Root + "Create Config", priority = 20)]
        static void CreateConfig()
        {
            var existing = AssetDatabase.LoadAssetAtPath<PerfKitConfig>(ConfigPath);
            if (existing == null)
            {
                Directory.CreateDirectory(ConfigFolder);
                existing = ScriptableObject.CreateInstance<PerfKitConfig>();
                AssetDatabase.CreateAsset(existing, ConfigPath);
                AssetDatabase.SaveAssets();
                Debug.Log("[PerfKit] Created " + ConfigPath);
            }

            Selection.activeObject = existing;
            EditorGUIUtility.PingObject(existing);
        }

        [MenuItem(Root + "Open Artifact Folder", priority = 40)]
        static void OpenArtifactFolder()
        {
            var path = Path.Combine(Application.persistentDataPath, ArtifactSchema.DefaultRootFolder);
            Directory.CreateDirectory(path);
            EditorUtility.RevealInFinder(path);
        }
    }
}
