using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Bravestars.Automation.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Bravestars.Perf.Editor
{
    /// <summary>
    /// Writes Assets/PerfKit/Generated/PerfKitGeneratedRegistry.cs after every script compilation (and from the menu),
    /// only when its content changes. It creates every scenario/event with <c>new</c>, so IL2CPP keeps them without
    /// link.xml and the player needs no reflection. Commands have their own generated registry (Automation package).
    /// Builds only check that the file is up to date: a script generated during a build is not reliably compiled into it.
    /// Also writes Generated/manifest.json (commands, scenarios with missing commands, events) for agents and reviews.
    /// </summary>
    [InitializeOnLoad]
    internal static class RegistryCodeGen
    {
        static RegistryCodeGen()
        {
            // After each domain reload (= each successful compilation).
            EditorApplication.delayCall += AutoGenerate;
        }

        [MenuItem("Tools/PerfKit/Regenerate Registry", priority = 30)]
        static void RegenerateMenu()
        {
            if (!PerfKitPaths.GameFolderExists())
            {
                Debug.LogWarning("[PerfKit] " + PerfKitPaths.GameFolder + " does not exist. Run Tools/PerfKit/Setup Project first.");
                return;
            }
            var changed = Generate(out var skipped);
            Debug.Log("[PerfKit] Registry " + (changed ? "regenerated" : "already up to date") + ": " + PerfKitPaths.GeneratedRegistryPath
                      + (skipped.Count > 0 ? "\nSkipped:\n- " + string.Join("\n- ", skipped) : ""));
        }

        static void AutoGenerate()
        {
            if (!PerfKitPaths.GameFolderExists() || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                return;
            try
            {
                Generate(out var skipped);
                foreach (var reason in skipped)
                    Debug.LogWarning("[PerfKit] Registry skipped " + reason);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Registry generation failed: " + e);
            }
        }

        /// <returns>True when a file was written.</returns>
        internal static bool Generate(out List<string> skipped)
        {
            var source = BuildSource(out skipped);
            var changed = CodeGenUtil.WriteIfChanged(PerfKitPaths.GeneratedRegistryPath, source);
            changed |= CodeGenUtil.WriteIfChanged(PerfKitPaths.GeneratedManifestPath, BuildManifest());
            if (changed)
                AssetDatabase.Refresh();
            return changed;
        }

        internal static bool IsUpToDate(out string reason)
        {
            reason = null;
            var path = PerfKitPaths.GeneratedRegistryPath;
            if (!File.Exists(path))
            {
                reason = path + " is missing";
                return false;
            }
            if (!CodeGenUtil.SameContent(path, BuildSource(out _)))
            {
                reason = path + " does not match the scenarios/events in the project";
                return false;
            }
            return true;
        }

        internal static string BuildSource(out List<string> skipped)
        {
            skipped = new List<string>();
            var runtimeAssembly = typeof(PerfRegistry).Assembly;
            var path = PerfKitPaths.GeneratedRegistryPath;
            var scenarios = CodeGenUtil.CollectCreatableTypes(TypeCache.GetTypesDerivedFrom<IPerfScenario>(), "scenario", path,
                a => a == runtimeAssembly, skipped);
            var events = CodeGenUtil.CollectCreatableTypes(TypeCache.GetTypesDerivedFrom<PerfEvent>(), "event", path,
                a => a == runtimeAssembly, skipped);

            var sb = new StringBuilder();
            sb.Append(PerfKitPaths.GeneratedHeader);
            sb.Append("#if PERFKIT_ENABLED\n");
            sb.Append("namespace ").Append(PerfRegistry.GeneratedNamespace).Append('\n');
            sb.Append("{\n");
            sb.Append("    [UnityEngine.Scripting.Preserve]\n");
            sb.Append("    public sealed class ").Append(PerfRegistry.GeneratedClassName).Append(" : global::Bravestars.Perf.IGeneratedRegistry\n");
            sb.Append("    {\n");
            sb.Append("        [UnityEngine.Scripting.Preserve]\n");
            sb.Append("        public ").Append(PerfRegistry.GeneratedClassName).Append("()\n");
            sb.Append("        {\n");
            sb.Append("        }\n");
            sb.Append('\n');
            sb.Append("        public void Register(global::Bravestars.Perf.PerfRegistry r)\n");
            sb.Append("        {\n");
            foreach (var type in scenarios)
                sb.Append("            r.AddScenario(new ").Append(CodeGenUtil.TypeName(type)).Append("());\n");
            foreach (var type in events)
                sb.Append("            r.AddEvent<").Append(CodeGenUtil.TypeName(type)).Append(">();\n");
            sb.Append("        }\n");
            sb.Append("    }\n");
            sb.Append("}\n");
            sb.Append("#endif\n");
            return sb.ToString();
        }

        static string BuildManifest()
        {
            var registry = PerfRegistry.Build(null); // reflection in the Editor: same content as the generated registries
            var w = new PerfJsonWriter(indented: true);
            registry.WriteManifestJson(w);
            return w.ToString() + "\n";
        }
    }

    /// <summary>Fails the build when the generated registry is stale (the auto-generation did not run or failed).</summary>
    internal sealed class RegistryBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (!PerfKitPaths.GameFolderExists())
                return;
            if (RegistryCodeGen.IsUpToDate(out var reason))
                return;

            var message = "[PerfKit] Build blocked: " + reason + ". Run Tools/PerfKit/Regenerate Registry, wait for the " +
                          "script compilation to finish, then build again. Without it the player cannot see new scenarios/events.";
            Debug.LogError(message);
            throw new BuildFailedException(message);
        }
    }
}
