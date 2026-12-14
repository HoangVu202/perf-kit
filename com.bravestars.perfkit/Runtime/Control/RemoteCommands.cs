using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>
    /// Text protocol of the remote control server. Main thread. Every response is one JSON object with "ok".
    /// <code>
    /// ping | status | list | start [label] | stop | scenario &lt;id&gt; [seconds] | stop_scenario
    /// run &lt;command&gt; [key=value ...] | mark &lt;label&gt; | snapshot [reason] | screenshot [reason]
    /// overlay show|hide | quit
    /// </code>
    /// </summary>
    internal sealed class RemoteCommands
    {
        readonly PerfKitServices services;

        public RemoteCommands(PerfKitServices services)
        {
            this.services = services;
        }

        public string Handle(string line)
        {
            var tokens = Tokenize(line);
            if (tokens.Count == 0)
                return Error("empty request");

            var verb = tokens[0].ToLowerInvariant();
            var arg1 = tokens.Count > 1 ? tokens[1] : null;
            string error;
            switch (verb)
            {
                case "ping":
                    return Ok(w => w.Prop("version", PerfKitVersion.Value).Prop("app", Application.identifier));

                case "status":
                    return Status();

                case "list":
                {
                    var w = new PerfJsonWriter();
                    w.BeginObject().Prop("ok", true).Name("manifest");
                    services.Registry.WriteManifestJson(w);
                    w.EndObject();
                    return w.ToString();
                }

                case "start":
                    if (services.IsMeasuring)
                        return Error("already measuring");
                    services.StartMeasuring(arg1 ?? "remote");
                    return services.IsMeasuring ? Ok(w => w.Prop("session", services.CurrentSession.Directory)) : Error(services.LastError ?? "could not start");

                case "stop":
                {
                    if (!services.IsMeasuring)
                        return Error("not measuring");
                    var dir = services.CurrentSession.Directory;
                    services.StopMeasuring();
                    return Ok(w => w.Prop("session", dir));
                }

                case "scenario":
                {
                    if (arg1 == null)
                        return Error("usage: scenario <id> [seconds]");
                    var seconds = tokens.Count > 2 && float.TryParse(tokens[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0f;
                    return services.Scenarios.TryStart(arg1, seconds, null, false, out error)
                        ? Ok(w => w.Prop("session", services.CurrentSession?.Directory))
                        : Error(error);
                }

                case "stop_scenario":
                    if (!services.Scenarios.IsRunning)
                        return Error("no scenario running");
                    services.Scenarios.Cancel();
                    return Ok(null);

                case "run":
                {
                    if (arg1 == null)
                        return Error("usage: run <command> [key=value ...]");
                    if (!services.Registry.TryGetCommand(arg1, out var command))
                        return Error("unknown command '" + arg1 + "'");
                    var args = ParseArgs(command, tokens, out error);
                    if (error != null)
                        return Error(error);
                    return services.Commands.StartStandalone(arg1, args, null)
                        ? Ok(w => w.Prop("started", arg1))
                        : Error("another command is running");
                }

                case "mark":
                    if (arg1 == null)
                        return Error("usage: mark <label>");
                    services.Mark(string.Join(" ", tokens.GetRange(1, tokens.Count - 1)));
                    return Ok(null);

                case "snapshot":
                    return services.Snapshots.TryRequest(arg1 ?? "remote", SnapshotTiming.Immediate, CaptureDepth.Full, null, out error)
                        ? Ok(null)
                        : Error(error);

                case "screenshot":
                    return services.Screenshots.TryCapture(arg1 ?? "remote", ignoreCooldown: true, out error) ? Ok(null) : Error(error);

                case "overlay":
                    services.Overlay.Visible = arg1 is not ("hide" or "off" or "false" or "0");
                    return Ok(null);

                case "quit":
                    services.StopMeasuring();
                    services.Host.Invoke(nameof(PerfKitRoot.QuitApplication), 0.2f);
                    return Ok(null);

                default:
                    return Error("unknown request '" + verb + "'");
            }
        }

        string Status()
        {
            var w = new PerfJsonWriter();
            var session = services.CurrentSession;
            var ctx = services.Scenarios.Context;
            w.BeginObject()
                .Prop("ok", true)
                .Prop("measuring", session != null)
                .Name("session").Value(session?.Directory)
                .Prop("elapsedSeconds", session != null ? Math.Round(session.Now, 1) : 0)
                .Prop("frames", services.Sampler.TotalFrames)
                .Prop("hitches", services.Sampler.TotalHitches)
                .Prop("fps", Math.Round(services.Sampler.RecentAverageFps(), 1))
                .Name("scenario").Value(ctx?.Scenario.Id)
                .Name("step").Value(ctx?.CurrentStep)
                .Prop("loop", ctx?.LoopIndex ?? -1)
                .Name("lastScenarioResult").Value(services.Scenarios.LastResult)
                .Prop("snapshots", services.Snapshots.Count)
                .Prop("screenshots", services.Screenshots.Count)
                .Prop("errors", services.Errors.Distinct)
                .Prop("freezes", services.Watchdog.FreezeCount)
                .Name("lastSession").Value(services.LastSessionDirectory)
                .Name("lastError").Value(services.LastError)
                .EndObject();
            return w.ToString();
        }

        static Dictionary<string, object> ParseArgs(IAutomationCommand command, List<string> tokens, out string error)
        {
            error = null;
            var args = new Dictionary<string, object>(StringComparer.Ordinal);
            for (var i = 2; i < tokens.Count; i++)
            {
                var eq = tokens[i].IndexOf('=');
                if (eq <= 0)
                {
                    error = "argument '" + tokens[i] + "' is not key=value";
                    return null;
                }
                var key = tokens[i].Substring(0, eq);
                var text = tokens[i].Substring(eq + 1);
                CommandParam param = null;
                foreach (var p in command.Parameters ?? Array.Empty<CommandParam>())
                {
                    if (p != null && p.Name == key)
                        param = p;
                }
                if (param == null)
                {
                    args[key] = text;
                    continue;
                }
                if (!param.TryParse(text, out var value))
                {
                    error = "'" + key + "' must be " + param.TypeName;
                    return null;
                }
                args[key] = value;
            }
            return args;
        }

        /// <summary>Splits on spaces; double quotes group a token.</summary>
        internal static List<string> Tokenize(string line)
        {
            var tokens = new List<string>();
            var current = new StringBuilder();
            var quoted = false;
            foreach (var c in line ?? "")
            {
                if (c == '"')
                {
                    quoted = !quoted;
                    continue;
                }
                if (c == ' ' && !quoted)
                {
                    if (current.Length > 0)
                        tokens.Add(current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0)
                tokens.Add(current.ToString());
            return tokens;
        }

        static string Ok(Action<PerfJsonWriter> extra)
        {
            var w = new PerfJsonWriter();
            w.BeginObject().Prop("ok", true);
            extra?.Invoke(w);
            w.EndObject();
            return w.ToString();
        }

        static string Error(string message)
        {
            var w = new PerfJsonWriter();
            w.BeginObject().Prop("ok", false).Prop("error", message ?? "error").EndObject();
            return w.ToString();
        }
    }
}
