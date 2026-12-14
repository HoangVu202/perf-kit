using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>Starts, drives and stops one scenario at a time. Starts measuring itself when nothing is being measured.</summary>
    internal sealed class ScenarioRunner
    {
        readonly PerfKitServices services;
        bool startedMeasuring;
        bool quitWhenDone;

        public ScenarioRunner(PerfKitServices services)
        {
            this.services = services;
        }

        public bool IsRunning => Context != null;
        public bool CancelRequested { get; private set; }
        public ScenarioContext Context { get; private set; }
        /// <summary>"completed", "aborted: ..." or "cancelled" for the last finished run.</summary>
        public string LastResult { get; private set; }

        /// <summary>Required commands missing from the registry (empty when the scenario can run).</summary>
        public List<string> MissingCommands(IPerfScenario scenario) => services.Registry.MissingCommands(scenario);

        /// <param name="durationSeconds">0 or less = the scenario's default duration.</param>
        public bool TryStart(string scenarioId, float durationSeconds, string label, bool quitAfter, out string error)
        {
            error = null;
            if (IsRunning)
            {
                error = "scenario '" + Context.Scenario.Id + "' is already running";
                return false;
            }
            if (!services.Registry.TryGetScenario(scenarioId, out var scenario))
            {
                error = "unknown scenario '" + scenarioId + "'";
                return false;
            }

            var options = SafeOptions(scenario, out error);
            if (options == null)
                return false;
            var missing = MissingCommands(scenario);
            if (missing.Count > 0)
            {
                error = "missing commands: " + string.Join(", ", missing);
                return false;
            }

            var duration = durationSeconds > 0 ? durationSeconds : Math.Max(1, options.DefaultDurationSeconds);
            startedMeasuring = !services.IsMeasuring;
            if (startedMeasuring)
                services.StartMeasuring(string.IsNullOrEmpty(label) ? scenario.Id : label);
            var session = services.CurrentSession;
            if (session == null)
            {
                error = "could not start measuring" + (services.LastError != null ? ": " + services.LastError : "");
                return false;
            }

            session.ScenarioId = scenario.Id;
            session.ScenarioDisplayName = scenario.DisplayName;
            session.ScenarioDurationSeconds = duration;
            session.ScenarioResult = "running";

            CancelRequested = false;
            quitWhenDone = quitAfter;
            Context = new ScenarioContext(services, this, scenario, options, session, duration);
            services.Events.EmitBuiltin(BuiltinEventIds.ScenarioStarted, ("scenario", scenario.Id), ("duration_s", duration));
            services.Log.Add("scenario " + scenario.Id + " bắt đầu (" + duration + " s)");
            services.Host.StartCoroutine(Drive(scenario, Context, session));
            return true;
        }

        public void Cancel()
        {
            if (IsRunning)
                CancelRequested = true;
        }

        IEnumerator Drive(IPerfScenario scenario, ScenarioContext ctx, PerfSession session)
        {
            IEnumerator body = null;
            try
            {
                body = scenario.Run(ctx);
            }
            catch (Exception e)
            {
                ctx.Fail("Run threw " + e.GetType().Name + ": " + e.Message);
            }

            if (body != null)
                yield return CoroutineDriver.Drive(body, 0f, () => ctx.Cancelled || ctx.Failed, ctx.Fail);

            var result = ctx.Failed ? "aborted" : ctx.Cancelled ? "cancelled" : "completed";
            session.ScenarioResult = result;
            session.ScenarioReason = ctx.FailReason;
            services.Events.EmitBuiltin(BuiltinEventIds.ScenarioFinished,
                ("scenario", scenario.Id),
                ("result", result),
                ("reason", ctx.FailReason),
                ("loops", ctx.LoopIndex),
                ("seconds", Math.Round(ctx.Elapsed, 3)));

            LastResult = result + (ctx.FailReason != null ? ": " + ctx.FailReason : "") + " · " + ctx.LoopIndex + " vòng";
            services.Log.Add("scenario " + scenario.Id + " " + LastResult);
            Context = null;
            CancelRequested = false;

            if (startedMeasuring && services.CurrentSession == session)
                services.StopMeasuring();
            startedMeasuring = false;

            if (quitWhenDone)
            {
                quitWhenDone = false;
                Debug.Log("[PerfKit] Scenario finished, quitting (perfkit.quit).");
                Application.Quit();
            }
        }

        static ScenarioOptions SafeOptions(IPerfScenario scenario, out string error)
        {
            error = null;
            try
            {
                return scenario.Options ?? new ScenarioOptions();
            }
            catch (Exception e)
            {
                error = "Options threw " + e.Message;
                return null;
            }
        }
    }
}
