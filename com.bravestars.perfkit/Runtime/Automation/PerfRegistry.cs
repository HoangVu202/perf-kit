using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bravestars.Automation;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Implemented by the generated <c>PerfKit.Generated.PerfKitGeneratedRegistry</c> (Tools/PerfKit/Regenerate Registry).</summary>
    public interface IGeneratedRegistry
    {
        void Register(PerfRegistry registry);
    }

    public sealed class PerfEventInfo
    {
        public string Id;
        public string DisplayName;
        public string Source;
        public bool Builtin;
        public string TypeName;
    }

    /// <summary>
    /// Scenarios and events known to PerfKit, plus the commands of the Automation package (<see cref="CommandRegistry"/>).
    /// In the Editor they are found by reflection (new files work immediately); in a player they come from the
    /// generated registries, which create them with <c>new</c> so the linker keeps them.
    /// </summary>
    public sealed class PerfRegistry
    {
        public const string GeneratedNamespace = "PerfKit.Generated";
        public const string GeneratedClassName = "PerfKitGeneratedRegistry";
        public const string GeneratedTypeName = GeneratedNamespace + "." + GeneratedClassName;

        readonly Dictionary<string, IPerfScenario> scenarios = new Dictionary<string, IPerfScenario>(StringComparer.Ordinal);
        readonly Dictionary<string, PerfEventInfo> events = new Dictionary<string, PerfEventInfo>(StringComparer.Ordinal);
        readonly List<IPerfScenario> scenarioList = new List<IPerfScenario>();
        readonly List<PerfEventInfo> eventList = new List<PerfEventInfo>();
        readonly List<string> errors = new List<string>();

        public PerfRegistry(CommandRegistry commands)
        {
            CommandRegistry = commands ?? new CommandRegistry();
        }

        public CommandRegistry CommandRegistry { get; }
        public IReadOnlyList<IAutomationCommand> Commands => CommandRegistry.Commands;
        public IReadOnlyList<IPerfScenario> Scenarios => scenarioList;
        public IReadOnlyList<PerfEventInfo> Events => eventList;
        /// <summary>Duplicate ids and types that failed to load (commands first).</summary>
        public IReadOnlyList<string> Errors => CommandRegistry.Errors.Concat(errors).ToList();
        /// <summary>Scenarios and events: "reflection", "generated" or "builtin-only".</summary>
        public string Source { get; private set; } = "builtin-only";

        public void AddScenario(IPerfScenario scenario)
        {
            if (scenario == null)
                return;
            string id;
            try { id = scenario.Id; }
            catch (Exception e) { errors.Add(scenario.GetType().FullName + ".Id threw " + e.Message); return; }

            if (string.IsNullOrEmpty(id))
            {
                errors.Add("scenario " + scenario.GetType().FullName + " has an empty Id");
                return;
            }
            if (scenarios.TryGetValue(id, out var existing))
            {
                if (existing.GetType() != scenario.GetType())
                    errors.Add("duplicate scenario id '" + id + "': " + existing.GetType().FullName + " and " + scenario.GetType().FullName);
                return;
            }
            scenarios.Add(id, scenario);
            scenarioList.Add(scenario);
        }

        public void AddEvent<T>() where T : PerfEvent, new()
        {
            var info = typeof(T).GetCustomAttribute<PerfEventInfoAttribute>();
            AddEvent(PerfEventId<T>.Value, typeof(T).FullName, info?.DisplayName, info?.Source, false);
        }

        public bool TryGetCommand(string id, out IAutomationCommand command) => CommandRegistry.TryGetCommand(id, out command);

        public bool TryGetScenario(string id, out IPerfScenario scenario)
        {
            scenario = null;
            return !string.IsNullOrEmpty(id) && scenarios.TryGetValue(id, out scenario);
        }

        public bool IsBuiltin(IAutomationCommand command) => CommandRegistry.IsBuiltin(command);

        /// <summary>Required (and recovery) commands of <paramref name="scenario"/> that are not registered.</summary>
        public List<string> MissingCommands(IPerfScenario scenario)
        {
            var missing = new List<string>();
            ScenarioOptions options;
            try { options = scenario.Options; }
            catch (Exception) { return missing; }
            if (options == null)
                return missing;

            foreach (var id in options.RequiredCommands ?? Array.Empty<string>())
            {
                if (!string.IsNullOrEmpty(id) && !CommandRegistry.HasCommand(id) && !missing.Contains(id))
                    missing.Add(id);
            }
            if (!string.IsNullOrEmpty(options.RecoveryCommand) && !CommandRegistry.HasCommand(options.RecoveryCommand)
                && !missing.Contains(options.RecoveryCommand))
                missing.Add(options.RecoveryCommand);
            return missing;
        }

        internal void AddEvent(string id, string typeName, string displayName, string source, bool builtin)
        {
            if (string.IsNullOrEmpty(id))
                return;
            if (events.TryGetValue(id, out var existing))
            {
                if (!builtin && existing.TypeName != typeName)
                    errors.Add("duplicate event id '" + id + "': " + existing.TypeName + " and " + typeName);
                return;
            }
            var info = new PerfEventInfo { Id = id, TypeName = typeName, DisplayName = displayName, Source = source, Builtin = builtin };
            events.Add(id, info);
            eventList.Add(info);
        }

        // ---- building ---------------------------------------------------------------------------------------------

        /// <param name="services">Passed to the perf.* commands. Null is fine for listings (manifest generation).</param>
        internal static PerfRegistry Build(PerfKitServices services)
        {
            var registry = new PerfRegistry(CommandRegistry.Build(PerfCommands.Create(services)));
            foreach (var id in BuiltinEventIds.All)
                registry.AddEvent(id, null, null, null, true);
            // Scenarios shipped with PerfKit: the codegen and the reflection scan skip this assembly.
            registry.AddScenario(new GpuRootCauseScenario());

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
                // Game code may live in its own assembly (Assets/PerfKit with an asmdef).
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
                ((IGeneratedRegistry)Activator.CreateInstance(type)).Register(this);
                return true;
            }
            catch (Exception e)
            {
                errors.Add("generated registry failed: " + e.Message);
                Debug.LogWarning("[PerfKit] Generated registry failed: " + e);
                return false;
            }
        }

        /// <summary>Editor and Play Mode: instantiate every concrete scenario/event type with a parameterless constructor.</summary>
        void ScanByReflection()
        {
            var runtimeAssembly = typeof(PerfRegistry).Assembly;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly == runtimeAssembly || assembly.IsDynamic || CommandRegistry.IsFrameworkAssembly(assembly.GetName().Name)
                    || CommandRegistry.IsTestAssembly(assembly))
                    continue;

                foreach (var type in CommandRegistry.LoadableTypes(assembly))
                {
                    if (type == null || type.IsAbstract || type.IsInterface || type.IsGenericTypeDefinition || type.ContainsGenericParameters)
                        continue;
                    var isScenario = typeof(IPerfScenario).IsAssignableFrom(type);
                    var isEvent = typeof(PerfEvent).IsAssignableFrom(type);
                    if (!isScenario && !isEvent)
                        continue;
                    if (type.GetConstructor(Type.EmptyTypes) == null)
                    {
                        errors.Add(type.FullName + " needs a public parameterless constructor");
                        continue;
                    }

                    try
                    {
                        var instance = Activator.CreateInstance(type);
                        if (isScenario) AddScenario((IPerfScenario)instance);
                        if (isEvent)
                        {
                            var id = ((PerfEvent)instance).Id;
                            var info = type.GetCustomAttribute<PerfEventInfoAttribute>();
                            AddEvent(string.IsNullOrEmpty(id) ? PerfEventIdRules.FromTypeName(type.Name) : id, type.FullName,
                                info?.DisplayName, info?.Source, false);
                        }
                    }
                    catch (Exception e)
                    {
                        errors.Add(type.FullName + ": " + (e.InnerException ?? e).Message);
                    }
                }
            }
        }

        // ---- manifest -----------------------------------------------------------------------------------------------

        internal void WriteManifestJson(PerfJsonWriter w)
        {
            w.BeginObject()
                .Prop("schemaVersion", ArtifactSchema.SchemaVersion)
                .Prop("packageVersion", PerfKitVersion.Value)
                .Prop("registrySource", Source)
                .Prop("commandRegistrySource", CommandRegistry.Source);

            w.Name("commands").BeginArray();
            foreach (var c in Commands)
            {
                w.BeginObject()
                    .Prop("id", c.Id)
                    .Prop("builtin", IsBuiltin(c))
                    .Prop("type", c.GetType().FullName)
                    .Prop("description", c.Description ?? "")
                    .Prop("timeoutSeconds", c.DefaultTimeout);
                w.Name("parameters").BeginArray();
                foreach (var p in c.Parameters ?? Array.Empty<CommandParam>())
                {
                    if (p == null) continue;
                    w.BeginObject()
                        .Prop("name", p.Name)
                        .Prop("type", p.TypeName)
                        .Prop("required", p.Required)
                        .Prop("description", p.Description)
                        .PropObject("default", p.DefaultValue)
                        .EndObject();
                }
                w.EndArray();
                w.EndObject();
            }
            w.EndArray();

            w.Name("scenarios").BeginArray();
            foreach (var s in scenarioList)
            {
                ScenarioOptions options;
                try { options = s.Options ?? new ScenarioOptions(); }
                catch (Exception) { options = new ScenarioOptions(); }

                w.BeginObject()
                    .Prop("id", s.Id)
                    .Prop("type", s.GetType().FullName)
                    .Prop("displayName", s.DisplayName ?? s.Id)
                    .Prop("description", s.Description ?? "")
                    .Prop("defaultDurationSeconds", options.DefaultDurationSeconds)
                    .Prop("warmupSeconds", options.WarmupSeconds)
                    .Prop("onStepFailed", options.OnStepFailed.ToString())
                    .Name("recoveryCommand").Value(options.RecoveryCommand);
                w.Name("requiredCommands").BeginArray();
                foreach (var id in options.RequiredCommands ?? Array.Empty<string>())
                    w.Value(id);
                w.EndArray();
                w.Name("missingCommands").BeginArray();
                foreach (var id in MissingCommands(s))
                    w.Value(id);
                w.EndArray();
                w.EndObject();
            }
            w.EndArray();

            w.Name("events").BeginArray();
            foreach (var e in eventList)
            {
                w.BeginObject().Prop("id", e.Id).Prop("builtin", e.Builtin);
                if (!e.Builtin)
                {
                    w.Name("type").Value(e.TypeName)
                        .Name("displayName").Value(e.DisplayName)
                        .Name("source").Value(e.Source);
                }
                w.EndObject();
            }
            w.EndArray();

            w.Name("errors").BeginArray();
            foreach (var error in Errors)
                w.Value(error);
            w.EndArray();
            w.EndObject();
        }
    }
}
