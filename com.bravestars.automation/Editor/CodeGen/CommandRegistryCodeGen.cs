using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Bravestars.Automation.Editor
{
    /// <summary>
    /// Writes Assets/Automation/Generated/AutomationGeneratedRegistry.cs after every script compilation (and from the
    /// menu), only when its content changes. It creates every command with <c>new</c>, so IL2CPP keeps them without
    /// link.xml and the player needs no reflection. Builds only check that the file is up to date: a script generated
    /// during a build is not reliably compiled into it.
    /// </summary>
    [InitializeOnLoad]
    internal static class CommandRegistryCodeGen
    {
        static CommandRegistryCodeGen()
        {
            // After each domain reload (= each successful compilation).
            EditorApplication.delayCall += AutoGenerate;
        }

        [MenuItem("Tools/Automation/Regenerate Registry", priority = 30)]
        static void RegenerateMenu()
        {
            if (!AutomationPaths.GameFolderExists())
            {
                Debug.LogWarning("[Automation] " + AutomationPaths.GameFolder + " does not exist. Run Tools/Automation/Setup Project first.");
                return;
            }
            var changed = Generate(out var skipped);
            Debug.Log("[Automation] Registry " + (changed ? "regenerated" : "already up to date") + ": " + AutomationPaths.GeneratedRegistryPath
                      + (skipped.Count > 0 ? "\nSkipped:\n- " + string.Join("\n- ", skipped) : ""));
        }

        static void AutoGenerate()
        {
            if (!AutomationPaths.GameFolderExists() || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                return;
            try
            {
                Generate(out var skipped);
                foreach (var reason in skipped)
                    Debug.LogWarning("[Automation] Registry skipped " + reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Automation] Registry generation failed: " + e);
            }
        }

        /// <returns>True when the file was written.</returns>
        internal static bool Generate(out List<string> skipped)
        {
            var changed = CodeGenUtil.WriteIfChanged(AutomationPaths.GeneratedRegistryPath, BuildSource(out skipped));
            if (changed)
                AssetDatabase.Refresh();
            return changed;
        }

        internal static bool IsUpToDate(out string reason)
        {
            reason = null;
            var path = AutomationPaths.GeneratedRegistryPath;
            if (!System.IO.File.Exists(path))
            {
                reason = path + " is missing";
                return false;
            }
            if (!CodeGenUtil.SameContent(path, BuildSource(out _)))
            {
                reason = path + " does not match the commands in the project";
                return false;
            }
            return true;
        }

        internal static string BuildSource(out List<string> skipped)
        {
            skipped = new List<string>();
            var runtimeAssembly = typeof(CommandRegistry).Assembly;
            var commands = CodeGenUtil.CollectCreatableTypes(TypeCache.GetTypesDerivedFrom<IAutomationCommand>(), "command",
                AutomationPaths.GeneratedRegistryPath, a => a == runtimeAssembly || CommandRegistry.IsSelfRegistered(a), skipped);

            var sb = new StringBuilder();
            sb.Append(AutomationPaths.GeneratedHeader);
            sb.Append("#if AUTOMATION_ENABLED\n");
            sb.Append("namespace ").Append(CommandRegistry.GeneratedNamespace).Append('\n');
            sb.Append("{\n");
            sb.Append("    [UnityEngine.Scripting.Preserve]\n");
            sb.Append("    public sealed class ").Append(CommandRegistry.GeneratedClassName).Append(" : global::Bravestars.Automation.IGeneratedCommandRegistry\n");
            sb.Append("    {\n");
            sb.Append("        [UnityEngine.Scripting.Preserve]\n");
            sb.Append("        public ").Append(CommandRegistry.GeneratedClassName).Append("()\n");
            sb.Append("        {\n");
            sb.Append("        }\n");
            sb.Append('\n');
            sb.Append("        public void Register(global::Bravestars.Automation.CommandRegistry r)\n");
            sb.Append("        {\n");
            foreach (var type in commands)
                sb.Append("            r.AddCommand(new ").Append(CodeGenUtil.TypeName(type)).Append("());\n");
            sb.Append("        }\n");
            sb.Append("    }\n");
            sb.Append("}\n");
            sb.Append("#endif\n");
            return sb.ToString();
        }
    }

    /// <summary>Fails the build when the generated registry is stale (the auto-generation did not run or failed).</summary>
    internal sealed class CommandRegistryBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!AutomationPaths.GameFolderExists())
                return;
            if (CommandRegistryCodeGen.IsUpToDate(out var reason))
                return;

            var message = "[Automation] Build blocked: " + reason + ". Run Tools/Automation/Regenerate Registry, wait for the " +
                          "script compilation to finish, then build again. Without it the player cannot see new commands.";
            Debug.LogError(message);
            throw new BuildFailedException(message);
        }
    }
}
