using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Bravestars.Automation
{
    /// <summary>Implemented by the generated <c>Automation.Generated.AutomationGeneratedRegistry</c> (Tools/Automation/Regenerate Registry).</summary>
    public interface IGeneratedCommandRegistry
    {
        void Register(CommandRegistry registry);
    }

    /// <summary>
    /// Commands known to a tool. In the Editor they are found by reflection (new files work immediately); in a player
    /// they come from the generated registry, which creates them with <c>new</c> so the linker keeps them.
    /// Every tool builds its own registry with <see cref="Build"/>, adding the commands it ships as built-ins.
    /// </summary>
    public sealed class CommandRegistry
    {
        public const string GeneratedNamespace = "Automation.Generated";
        public const string GeneratedClassName = "AutomationGeneratedRegistry";
        public const string GeneratedTypeName = GeneratedNamespace + "." + GeneratedClassName;

        readonly Dictionary<string, IAutomationCommand> commands = new Dictionary<string, IAutomationCommand>(StringComparer.Ordinal);
        readonly List<IAutomationCommand> commandList = new List<IAutomationCommand>();
        readonly List<string> errors = new List<string>();
        readonly HashSet<IAutomationCommand> builtinCommands = new HashSet<IAutomationCommand>();

        public IReadOnlyList<IAutomationCommand> Commands => commandList;
        /// <summary>Duplicate ids and types that failed to load.</summary>
        public IReadOnlyList<string> Errors => errors;
        /// <summary>"reflection", "generated" or "builtin-only".</summary>
        public string Source { get; private set; } = "builtin-only";

        public void AddCommand(IAutomationCommand command)
        {
            if (command == null)
                return;
            var id = SafeId(command);
            if (string.IsNullOrEmpty(id))
            {
                errors.Add("command " + command.GetType().FullName + " has an empty Id");
                return;
            }
            if (commands.TryGetValue(id, out var existing))
            {
                if (existing.GetType() != command.GetType())
                    errors.Add("duplicate command id '" + id + "': " + existing.GetType().FullName + " and " + command.GetType().FullName);
                return;
            }
            commands.Add(id, command);
            commandList.Add(command);
        }

        /// <summary>Adds a command shipped by a package (flagged as built-in in listings).</summary>
        public void AddBuiltin(IAutomationCommand command)
        {
            var before = commandList.Count;
            AddCommand(command);
            if (commandList.Count > before)
                builtinCommands.Add(command);
        }

        public bool TryGetCommand(string id, out IAutomationCommand command)
        {
            command = null;
            return !string.IsNullOrEmpty(id) && commands.TryGetValue(id, out command);
        }

        public bool HasCommand(string id) => !string.IsNullOrEmpty(id) && commands.ContainsKey(id);

        public bool IsBuiltin(IAutomationCommand command) => builtinCommands.Contains(command);

        // ---- building ---------------------------------------------------------------------------------------------

        /// <summary>
        /// The generic built-in commands, then <paramref name="toolBuiltins"/> (commands a tool creates itself, from an
        /// assembly marked <see cref="SelfRegisteredCommandsAttribute"/>), then the game's commands: by reflection in
        /// the Editor, from the generated registry in a player.
        /// </summary>
        public static CommandRegistry Build(IEnumerable<IAutomationCommand> toolBuiltins = null)
        {
            var registry = new CommandRegistry();
            foreach (var command in BuiltinCommands.Create())
                registry.AddBuiltin(command);
            if (toolBuiltins != null)
            {
                foreach (var command in toolBuiltins)
                    registry.AddBuiltin(command);
            }

            if (Application.isEditor)
            {
                registry.ScanByReflection();
                registry.Source = "reflection";
            }
            else if (registry.LoadGenerated())
            {
                registry.Source = "generated";
            }
            return registry;
        }

        bool LoadGenerated()
        {
            var type = Type.GetType(GeneratedTypeName + ", Assembly-CSharp", false);
            if (type == null)
            {
                // Game code may live in its own assembly (Assets/Automation with an asmdef).
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    type = assembly.GetType(GeneratedTypeName, false);
                    if (type != null)
                        break;
                }
            }
            if (type == null)
                return false;

            try
            {
                ((IGeneratedCommandRegistry)Activator.CreateInstance(type)).Register(this);
                return true;
            }
            catch (Exception e)
            {
                errors.Add("generated registry failed: " + e.Message);
                Debug.LogWarning("[Automation] Generated registry failed: " + e);
                return false;
            }
        }

        /// <summary>Editor and Play Mode: instantiate every concrete command type with a parameterless constructor.</summary>
        void ScanByReflection()
        {
            var runtimeAssembly = typeof(CommandRegistry).Assembly;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == runtimeAssembly || assembly.IsDynamic || IsFrameworkAssembly(assembly.GetName().Name)
                    || IsTestAssembly(assembly) || IsSelfRegistered(assembly))
                    continue;

                foreach (var type in LoadableTypes(assembly))
                {
                    if (type == null || type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                        continue;
                    if (!typeof(IAutomationCommand).IsAssignableFrom(type))
                        continue;
                    if (type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        errors.Add(type.FullName + " needs a public parameterless constructor");
                        continue;
                    }

                    try
                    {
                        AddCommand((IAutomationCommand)Activator.CreateInstance(type));
                    }
                    catch (Exception e)
                    {
                        errors.Add(type.FullName + ": " + (e.InnerException ?? e).Message);
                    }
                }
            }
        }

        /// <summary>Types of <paramref name="assembly"/>, skipping the ones that fail to load.</summary>
        public static Type[] LoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types;
            }
        }

        public static bool IsSelfRegistered(Assembly assembly) =>
            assembly.IsDefined(typeof(SelfRegisteredCommandsAttribute), false);

        /// <summary>Test assemblies define fake commands (duplicates, missing commands) that must not show up in the Editor.</summary>
        public static bool IsTestAssembly(Assembly assembly)
        {
            try
            {
                foreach (var reference in assembly.GetReferencedAssemblies())
                {
                    if (reference.Name.Equals("nunit.framework", StringComparison.OrdinalIgnoreCase) || reference.Name == "UnityEngine.TestRunner")
                        return true;
                }
            }
            catch (Exception)
            {
                // reflection-only edge cases: treat as a normal assembly
            }
            return false;
        }

        public static bool IsFrameworkAssembly(string name)
        {
            return name.StartsWith("System", StringComparison.Ordinal)
                || name.StartsWith("Unity", StringComparison.Ordinal)
                || name.StartsWith("Mono.", StringComparison.Ordinal)
                || name.StartsWith("nunit", StringComparison.OrdinalIgnoreCase)
                || name == "mscorlib"
                || name == "netstandard"
                || name == "Bee.BeeDriver"
                || name.StartsWith("JetBrains", StringComparison.Ordinal)
                || name.StartsWith("Newtonsoft", StringComparison.Ordinal);
        }

        string SafeId(IAutomationCommand command)
        {
            try
            {
                return command.Id;
            }
            catch (Exception e)
            {
                errors.Add(command.GetType().FullName + ".Id threw " + e.Message);
                return null;
            }
        }
    }
}
