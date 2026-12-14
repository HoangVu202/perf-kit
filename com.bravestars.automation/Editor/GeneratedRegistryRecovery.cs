using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace Bravestars.Automation.Editor
{
    /// <summary>
    /// A generated registry references game types with <c>new</c>. When one of them is deleted or renamed the file
    /// stops compiling, and since generators only run after a successful compilation it could never fix itself.
    /// This hook (in an always-compiled editor assembly) replaces a watched file with its empty registry on such an
    /// error; the next successful compilation regenerates the real one. Tool packages add their own file with
    /// <see cref="Watch"/> from an [InitializeOnLoad] class.
    /// </summary>
    [InitializeOnLoad]
    public static class GeneratedRegistryRecovery
    {
        static readonly Dictionary<string, string> watched = new Dictionary<string, string>();

        static GeneratedRegistryRecovery()
        {
            Watch(AutomationPaths.GeneratedRegistryPath, AutomationPaths.EmptyRegistrySource);
            CompilationPipeline.assemblyCompilationFinished += OnAssemblyCompiled;
        }

        /// <param name="path">Project-relative path, e.g. "Assets/PerfKit/Generated/PerfKitGeneratedRegistry.cs".</param>
        public static void Watch(string path, string emptySource)
        {
            watched[path] = emptySource;
        }

        static void OnAssemblyCompiled(string assemblyPath, CompilerMessage[] messages)
        {
            foreach (var message in messages)
            {
                if (message.type != CompilerMessageType.Error || string.IsNullOrEmpty(message.file))
                    continue;
                var file = message.file.Replace('\\', '/');
                foreach (var entry in watched)
                {
                    if (!file.EndsWith(entry.Key))
                        continue;
                    Reset(entry.Key, entry.Value, message.message);
                    return;
                }
            }
        }

        static void Reset(string path, string emptySource, string error)
        {
            if (File.Exists(path) && File.ReadAllText(path).Replace("\r\n", "\n") == emptySource)
                return; // already reset; the error comes from elsewhere

            File.WriteAllText(path, emptySource, new UTF8Encoding(false));
            Debug.LogWarning("[Automation] " + path + " no longer compiled (" + error + "). It was reset to an empty " +
                             "registry and is regenerated after the next successful compilation.");
            EditorApplication.delayCall += AssetDatabase.Refresh;
        }
    }
}
