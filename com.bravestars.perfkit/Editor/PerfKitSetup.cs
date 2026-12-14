using System.Collections.Generic;
using System.IO;
using Bravestars.Automation.Editor;
using UnityEditor;
using UnityEngine;

namespace Bravestars.Perf.Editor
{
    /// <summary>
    /// Tools/PerfKit/Setup Project: creates Assets/Automation (commands) and Assets/PerfKit (folders, config, budget,
    /// empty generated registry) and copies the agent skills to .claude/skills. Safe to run again: existing files are kept.
    /// </summary>
    internal static class PerfKitSetup
    {
        static readonly string[] Folders = { "Events", "Scenarios", "Generated", "Resources" };

        [MenuItem("Tools/PerfKit/Setup Project", priority = 10)]
        static void SetupMenu()
        {
            var report = Setup(overwriteSkills: false);
            Debug.Log("[PerfKit] Setup Project:\n- " + string.Join("\n- ", report));
        }

        [MenuItem("Tools/PerfKit/Update Agent Skills", priority = 11)]
        static void UpdateSkillsMenu()
        {
            var report = new List<string>();
            CopySkills(overwrite: true, report);
            Debug.Log("[PerfKit] Skills:\n- " + string.Join("\n- ", report));
        }

        internal static List<string> Setup(bool overwriteSkills)
        {
            // Commands live in Assets/Automation (Automation package).
            var report = AutomationMenu.Setup();
            foreach (var folder in Folders)
            {
                var path = PerfKitPaths.GameFolder + "/" + folder;
                if (Directory.Exists(path))
                    continue;
                Directory.CreateDirectory(path);
                report.Add("created " + path);
            }

            if (!File.Exists(PerfKitPaths.GeneratedRegistryPath))
            {
                File.WriteAllText(PerfKitPaths.GeneratedRegistryPath, PerfKitPaths.EmptyRegistrySource);
                report.Add("created " + PerfKitPaths.GeneratedRegistryPath + " (filled after the next compilation with PERFKIT_ENABLED)");
            }

            var packageRoot = PerfKitPaths.PackageRoot();
            if (packageRoot == null)
            {
                report.Add("package folder not found: budget and skills were not copied");
            }
            else
            {
                var budget = Path.Combine(packageRoot, "Samples~", "Budget", "perfkit.budget.json");
                if (!File.Exists(PerfKitPaths.BudgetPath) && File.Exists(budget))
                {
                    File.Copy(budget, PerfKitPaths.BudgetPath);
                    report.Add("created " + PerfKitPaths.BudgetPath + " (edit the limits and device tiers)");
                }
                CopySkills(overwriteSkills, report);
            }

            AssetDatabase.Refresh();

            if (AssetDatabase.LoadAssetAtPath<PerfKitConfig>(PerfKitPaths.ConfigPath) == null)
            {
                var config = ScriptableObject.CreateInstance<PerfKitConfig>();
                AssetDatabase.CreateAsset(config, PerfKitPaths.ConfigPath);
                AssetDatabase.SaveAssets();
                report.Add("created " + PerfKitPaths.ConfigPath);
            }

            if (!PerfKitDefines.IsInPlayerSettings(PerfKitDefines.CurrentTarget))
                report.Add("PERFKIT_ENABLED is off: enable it (Tools/PerfKit/Enable PERFKIT_ENABLED, also adds AUTOMATION_ENABLED) to write commands/scenarios");
            if (report.Count == 0)
                report.Add("nothing to do, the project is already set up");
            return report;
        }

        static void CopySkills(bool overwrite, List<string> report)
        {
            var packageRoot = PerfKitPaths.PackageRoot();
            var source = packageRoot != null ? Path.Combine(packageRoot, "Samples~", "Skill") : null;
            if (source == null || !Directory.Exists(source))
            {
                report.Add("skills not found in the package");
                return;
            }

            var target = Path.Combine(PerfKitPaths.ProjectRoot(), ".claude", "skills");
            foreach (var skillDir in Directory.GetDirectories(source))
            {
                var name = Path.GetFileName(skillDir);
                var destination = Path.Combine(target, name);
                if (Directory.Exists(destination) && !overwrite)
                {
                    report.Add("kept .claude/skills/" + name + " (Tools/PerfKit/Update Agent Skills overwrites)");
                    continue;
                }
                CopyDirectory(skillDir, destination);
                report.Add("copied skill .claude/skills/" + name);
            }

            // Templates are read by the authoring skill: scenario/event from PerfKit, command from Automation.
            var templatesTarget = Path.Combine(target, "perfkit-authoring", "templates");
            if (!Directory.Exists(Path.Combine(target, "perfkit-authoring")))
                return;
            foreach (var root in new[] { packageRoot, AutomationPaths.PackageRoot() })
            {
                var templates = root != null ? Path.Combine(root, "Samples~", "Templates") : null;
                if (templates != null && Directory.Exists(templates))
                    CopyDirectory(templates, templatesTarget);
            }
        }

        static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source))
            {
                if (file.EndsWith(".meta"))
                    continue;
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }
            foreach (var dir in Directory.GetDirectories(source))
                CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
        }
    }
}
