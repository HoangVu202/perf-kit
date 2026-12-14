using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;

namespace Bravestars.Automation.Editor
{
    /// <summary>Reads and toggles a scripting define in Player Settings and in the active Build Profile. Shared by tool packages.</summary>
    public static class ScriptingDefines
    {
        public static NamedBuildTarget CurrentTarget =>
            NamedBuildTarget.FromBuildTargetGroup(BuildPipeline.GetBuildTargetGroup(EditorUserBuildSettings.activeBuildTarget));

        public static bool IsInPlayerSettings(NamedBuildTarget target, string symbol)
        {
            return PlayerSettings.GetScriptingDefineSymbols(target)
                .Split(';')
                .Any(d => d.Trim() == symbol);
        }

        /// <summary>
        /// Defines of the active Build Profile (Unity 6). Read by reflection so the guard compiles on any version
        /// and on Unity versions where the property is not public. Empty when there is no active profile.
        /// </summary>
        public static string[] ActiveBuildProfileDefines()
        {
            try
            {
                var profileType = Type.GetType("UnityEditor.Build.Profile.BuildProfile, UnityEditor.CoreModule");
                var getActive = profileType?.GetMethod("GetActiveBuildProfile", BindingFlags.Public | BindingFlags.Static);
                var profile = getActive?.Invoke(null, null);
                if (profile == null)
                    return Array.Empty<string>();

                var prop = profileType.GetProperty("scriptingDefines", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                return prop?.GetValue(profile) as string[] ?? Array.Empty<string>();
            }
            catch (Exception)
            {
                return Array.Empty<string>();
            }
        }

        public static bool IsEnabledForBuild(NamedBuildTarget target, string symbol)
        {
            return IsInPlayerSettings(target, symbol) || ActiveBuildProfileDefines().Any(d => d.Trim() == symbol);
        }

        public static void SetInPlayerSettings(NamedBuildTarget target, string symbol, bool enabled)
        {
            var defines = PlayerSettings.GetScriptingDefineSymbols(target)
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Trim())
                .Where(d => d.Length > 0 && d != symbol)
                .ToList();
            if (enabled)
                defines.Add(symbol);
            PlayerSettings.SetScriptingDefineSymbols(target, string.Join(";", defines));
        }
    }
}
