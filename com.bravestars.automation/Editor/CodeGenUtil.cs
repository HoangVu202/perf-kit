using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEditor.Compilation;

namespace Bravestars.Automation.Editor
{
    /// <summary>Helpers for writing a generated registry that creates game types with <c>new</c> (IL2CPP-safe, no reflection in players).</summary>
    public static class CodeGenUtil
    {
        /// <summary>
        /// Concrete types of <paramref name="candidates"/> that the generated file at <paramref name="generatedPath"/>
        /// can create, sorted by name. Unusable types are reported in <paramref name="skipped"/>, except the ones of
        /// editor/test assemblies and of assemblies <paramref name="ignoreAssembly"/> returns true for (tool packages
        /// that register their types themselves).
        /// </summary>
        public static List<Type> CollectCreatableTypes(IEnumerable<Type> candidates, string kind, string generatedPath,
            Func<System.Reflection.Assembly, bool> ignoreAssembly, List<string> skipped)
        {
            var targetAssembly = TargetAssemblyName(generatedPath);
            var playerAssemblies = new HashSet<string>(
                CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies).Select(a => a.name));

            var result = new List<Type>();
            foreach (var type in candidates)
            {
                if (type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                    continue;
                if (ignoreAssembly != null && ignoreAssembly(type.Assembly))
                    continue;
                var assembly = type.Assembly.GetName().Name;
                if (!playerAssemblies.Contains(assembly))
                {
                    if (!IsTestOrEditor(assembly))
                        skipped.Add(kind + " " + type.FullName + ": assembly " + assembly + " is not part of the player build");
                    continue;
                }
                if (type.GetConstructor(Type.EmptyTypes) == null)
                {
                    skipped.Add(kind + " " + type.FullName + ": needs a public parameterless constructor");
                    continue;
                }
                if (!IsAccessibleFrom(type, targetAssembly))
                {
                    skipped.Add(kind + " " + type.FullName + ": not accessible from " + targetAssembly + " (make it public)");
                    continue;
                }
                result.Add(type);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.FullName, b.FullName));
            return result;
        }

        /// <summary>Assembly the script at <paramref name="scriptPath"/> compiles into (Assembly-CSharp when unknown).</summary>
        public static string TargetAssemblyName(string scriptPath)
        {
            var name = CompilationPipeline.GetAssemblyNameFromScriptPath(scriptPath);
            if (string.IsNullOrEmpty(name))
                return "Assembly-CSharp";
            return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        public static bool IsAccessibleFrom(Type type, string assemblyName)
        {
            var sameAssembly = type.Assembly.GetName().Name == assemblyName;
            for (var t = type; t != null; t = t.DeclaringType)
            {
                var visible = t.IsNested
                    ? t.IsNestedPublic || (sameAssembly && (t.IsNestedAssembly || t.IsNestedFamORAssem))
                    : t.IsPublic || (sameAssembly && t.IsNotPublic);
                if (!visible)
                    return false;
            }
            var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            return ctor != null && (ctor.IsPublic || (sameAssembly && (ctor.IsAssembly || ctor.IsFamilyOrAssembly)));
        }

        public static bool IsTestOrEditor(string assembly) =>
            assembly.EndsWith("Editor", StringComparison.Ordinal) || assembly.Contains(".Editor") || assembly.Contains("Test");

        public static string TypeName(Type type) => "global::" + type.FullName.Replace('+', '.');

        /// <returns>True when the file was written.</returns>
        public static bool WriteIfChanged(string path, string content)
        {
            if (SameContent(path, content))
                return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return true;
        }

        public static bool SameContent(string path, string content) =>
            File.Exists(path) && Normalize(File.ReadAllText(path)) == Normalize(content);

        static string Normalize(string text) => text.Replace("\r\n", "\n");
    }
}
