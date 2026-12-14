using System;
using System.Collections.Generic;

namespace Bravestars.Automation
{
    /// <summary>Passed to <see cref="IAutomationCommand.Execute"/>: arguments plus the shared wait helpers.</summary>
    public sealed class CommandContext : AutomationContext
    {
        readonly Dictionary<string, object> args;
        readonly Func<bool> cancelled;

        internal CommandContext(IAutomationCommand command, Dictionary<string, object> args, Func<bool> cancelled, Action<string> logSink)
            : base(logSink)
        {
            Command = command;
            this.args = args ?? new Dictionary<string, object>();
            this.cancelled = cancelled;
        }

        public IAutomationCommand Command { get; }
        public override bool Cancelled => cancelled != null && cancelled();

        public bool HasArg(string name) => args.ContainsKey(name) && args[name] != null;

        /// <summary>
        /// Required argument. Falls back to the parameter's declared default; when there is none (or it does not
        /// convert), the command fails and default(T) is returned.
        /// </summary>
        public T Arg<T>(string name)
        {
            if (args.TryGetValue(name, out var raw) && CommandArgConvert.TryConvert<T>(raw, out var value))
                return value;

            var param = FindParam(name);
            if (param != null && param.DefaultValue != null && CommandArgConvert.TryConvert<T>(param.DefaultValue, out var declared))
                return declared;

            Fail(raw == null ? "missing argument '" + name + "'" : "argument '" + name + "' is not a " + typeof(T).Name);
            return default;
        }

        public T ArgOr<T>(string name, T fallback)
        {
            if (args.TryGetValue(name, out var raw) && CommandArgConvert.TryConvert<T>(raw, out var value))
                return value;
            var param = FindParam(name);
            if (param != null && param.DefaultValue != null && CommandArgConvert.TryConvert<T>(param.DefaultValue, out var declared))
                return declared;
            return fallback;
        }

        protected override string LogPrefix() => "[" + Command.Id + "] ";

        CommandParam FindParam(string name)
        {
            var parameters = Command.Parameters;
            if (parameters == null)
                return null;
            foreach (var p in parameters)
            {
                if (p != null && p.Name == name)
                    return p;
            }
            return null;
        }
    }
}
