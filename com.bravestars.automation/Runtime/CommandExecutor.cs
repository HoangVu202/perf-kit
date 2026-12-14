using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Bravestars.Automation
{
    /// <summary>Result of one command run.</summary>
    public sealed class CommandRun
    {
        public string CommandId;
        public bool Done;
        public bool Failed;
        public string FailReason;
        public double StartTime;
        public double EndTime;
        public double DurationSeconds => EndTime - StartTime;
    }

    /// <summary>Looks up and runs commands of a <see cref="CommandRegistry"/> with their timeout.</summary>
    public sealed class CommandExecutor
    {
        readonly CommandRegistry registry;
        readonly MonoBehaviour host;

        /// <param name="host">Runs standalone commands as coroutines.</param>
        public CommandExecutor(CommandRegistry registry, MonoBehaviour host)
        {
            this.registry = registry;
            this.host = host;
        }

        public CommandRegistry Registry => registry;

        /// <summary>Receives log lines of the commands and failures. Optional.</summary>
        public Action<string> LogSink { get; set; }
        /// <summary>A known command passed its argument checks and starts executing.</summary>
        public event Action<CommandRun> Started;
        /// <summary>A command that <see cref="Started"/> ended (success, failure, timeout or cancellation).</summary>
        public event Action<CommandRun> Finished;

        /// <summary>The run currently executing outside any caller coroutine (overlay / remote), if any.</summary>
        public CommandRun Standalone { get; private set; }

        public bool StandaloneBusy => Standalone != null && !Standalone.Done;

        /// <summary>Runs one command to completion; the outcome is written to <paramref name="result"/>. Never throws.</summary>
        public IEnumerator Execute(string commandId, Dictionary<string, object> args, Func<bool> cancelled, CommandRun result)
        {
            result.CommandId = commandId;
            result.StartTime = Time.realtimeSinceStartupAsDouble;

            if (!registry.TryGetCommand(commandId, out var command))
            {
                Finish(result, "unknown command '" + commandId + "'");
                yield break;
            }

            var ctx = new CommandContext(command, args, cancelled, LogSink);
            var missing = MissingRequired(command, args);
            if (missing != null)
            {
                Finish(result, "missing argument '" + missing + "'");
                yield break;
            }

            Started?.Invoke(result);

            IEnumerator body;
            try
            {
                body = command.Execute(ctx);
            }
            catch (Exception e)
            {
                body = null;
                ctx.Fail(e.GetType().Name + ": " + e.Message);
            }

            var timeout = command.DefaultTimeout > 0 ? command.DefaultTimeout : 30f;
            if (body != null)
                yield return CoroutineDriver.Drive(body, timeout, () => ctx.Failed || ctx.Cancelled, ctx.Fail);

            if (!ctx.Failed && ctx.Cancelled)
                ctx.Fail("cancelled");

            Finish(result, ctx.Failed ? ctx.FailReason : null);
            if (result.Failed)
                LogSink?.Invoke("[" + commandId + "] lỗi: " + result.FailReason);
            Finished?.Invoke(result);
        }

        /// <summary>Runs one command outside any scenario (overlay button, remote "run"). False when one is already running.</summary>
        public bool StartStandalone(string commandId, Dictionary<string, object> args, Action<CommandRun> onDone)
        {
            if (StandaloneBusy)
                return false;
            var run = new CommandRun { CommandId = commandId };
            Standalone = run;
            host.StartCoroutine(RunStandalone(commandId, args, run, onDone));
            return true;
        }

        IEnumerator RunStandalone(string commandId, Dictionary<string, object> args, CommandRun run, Action<CommandRun> onDone)
        {
            yield return Execute(commandId, args, () => false, run);
            onDone?.Invoke(run);
        }

        static string MissingRequired(IAutomationCommand command, Dictionary<string, object> args)
        {
            var parameters = command.Parameters;
            if (parameters == null)
                return null;
            foreach (var p in parameters)
            {
                if (p != null && p.Required && (args == null || !args.TryGetValue(p.Name, out var v) || v == null))
                    return p.Name;
            }
            return null;
        }

        static void Finish(CommandRun result, string failReason)
        {
            result.Done = true;
            result.Failed = failReason != null;
            result.FailReason = failReason;
            result.EndTime = Time.realtimeSinceStartupAsDouble;
        }
    }
}
