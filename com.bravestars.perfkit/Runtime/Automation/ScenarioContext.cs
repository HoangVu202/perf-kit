using System;
using System.Collections;
using UnityEngine;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>
    /// Passed to <see cref="IPerfScenario.Run"/>. Standard shape:
    /// <code>
    /// yield return c.Step("boot", c.Run("game.boot_to_home"));
    /// yield return c.Warmup();
    /// while (c.ShouldContinue)
    /// {
    ///     yield return c.Step("play", c.Run("level.play", ("level", 3)));
    ///     yield return c.EndOfLoop();
    /// }
    /// </code>
    /// </summary>
    public sealed class ScenarioContext : AutomationContext
    {
        readonly ScenarioRunner runner;
        readonly PerfSession session;
        readonly double startTime;
        string stepFailure;
        bool skippingLoop;
        bool loopFailed;
        bool warmedUp;
        int consecutiveFailedLoops;

        internal ScenarioContext(PerfKitServices services, ScenarioRunner runner, IPerfScenario scenario, ScenarioOptions options,
            PerfSession session, float durationSeconds)
            : base(services.Log.Add)
        {
            Services = services;
            this.runner = runner;
            this.session = session;
            Scenario = scenario;
            Options = options;
            DurationSeconds = durationSeconds;
            startTime = Time.realtimeSinceStartupAsDouble;
        }

        internal PerfKitServices Services { get; }
        public IPerfScenario Scenario { get; }
        public ScenarioOptions Options { get; }
        public float DurationSeconds { get; }
        /// <summary>Completed loops so far (0 during the first loop).</summary>
        public int LoopIndex { get; private set; }
        public float Elapsed => (float)(Time.realtimeSinceStartupAsDouble - startTime);
        public string CurrentStep { get; private set; }
        public bool InStep => CurrentStep != null;

        /// <summary>Stopped by the user/remote, or measuring was stopped underneath the scenario.</summary>
        public override bool Cancelled => runner.CancelRequested || Services.CurrentSession != session;

        /// <summary>False once the duration is over, the loop limit is reached, the run was stopped or aborted.</summary>
        public bool ShouldContinue =>
            !Cancelled && !Failed && Elapsed < DurationSeconds && (Options.MaxLoops <= 0 || LoopIndex < Options.MaxLoops);

        /// <summary>Inside a step: fails the step (FailPolicy applies). Outside a step: aborts the scenario.</summary>
        public override void Fail(string reason)
        {
            if (InStep)
                stepFailure ??= string.IsNullOrEmpty(reason) ? "failed" : reason;
            else
                base.Fail(reason);
        }

        /// <summary>Measures <paramref name="body"/> as one segment of steps.json.</summary>
        public IEnumerator Step(string name, IEnumerator body)
        {
            if (Cancelled || Failed || skippingLoop || string.IsNullOrEmpty(name))
                yield break;

            var loop = warmedUp ? LoopIndex : -1;
            CurrentStep = name;
            stepFailure = null;
            Services.Snapshots.InStep = true;
            Services.Events.EmitBuiltin(BuiltinEventIds.StepStarted, ("step", name), ("loop", loop));

            var segment = Services.Sampler.OpenSegment(name, loop, session.Now);
            yield return CoroutineDriver.Drive(body, 0f, () => Cancelled || Failed || stepFailure != null, Fail);
            var result = Services.Sampler.CloseSegment(segment, session.Now);

            var failure = stepFailure ?? (Cancelled ? "cancelled" : null);
            if (result != null)
            {
                result.Failed = failure != null;
                result.FailReason = failure;
                session.AddStep(result);
            }

            Services.Events.EmitBuiltin(BuiltinEventIds.StepFinished,
                ("step", name),
                ("loop", loop),
                ("ok", failure == null),
                ("reason", failure),
                ("seconds", result != null ? Math.Round(result.DurationSeconds, 3) : 0.0));

            CurrentStep = null;
            Services.Snapshots.InStep = false;
            yield return Services.Snapshots.RunDeferred();

            if (stepFailure != null && !Cancelled)
                HandleFailure("step '" + name + "': " + stepFailure);
        }

        /// <summary>Runs a command through the registry with its timeout. A failure fails the current step.</summary>
        public IEnumerator Run(string commandId, params (string key, object value)[] args)
        {
            if (Cancelled || Failed || (!InStep && skippingLoop))
                yield break;

            var run = new CommandRun();
            yield return Services.Commands.Execute(commandId, CommandArgConvert.ToDictionary(args), () => Cancelled || Failed, run);
            if (!run.Failed || Cancelled)
                yield break;

            var reason = "command '" + commandId + "': " + run.FailReason;
            if (InStep)
                stepFailure ??= reason;
            else
                HandleFailure(reason);
        }

        /// <summary>Waits <see cref="ScenarioOptions.WarmupSeconds"/>; those frames are excluded from statistics.</summary>
        public IEnumerator Warmup()
        {
            var end = Time.realtimeSinceStartupAsDouble + Math.Max(0f, Options.WarmupSeconds);
            Services.Log.Add("warmup " + Options.WarmupSeconds + " s");
            while (Time.realtimeSinceStartupAsDouble < end && !Cancelled && !Failed)
            {
                Services.Sampler.FlagNextFrame(FrameFlagBits.Warmup);
                yield return null;
            }
            Services.Sampler.FlagNextFrame(FrameFlagBits.Warmup);
            warmedUp = true;
        }

        /// <summary>
        /// Ends a loop: recovers after a failure, waits the settle frames, records memory (always in the same game
        /// state), takes the loop snapshot when due, then increments <see cref="LoopIndex"/>.
        /// </summary>
        public IEnumerator EndOfLoop()
        {
            if (Cancelled || Failed)
                yield break;

            if (skippingLoop && !string.IsNullOrEmpty(Options.RecoveryCommand))
            {
                Services.Log.Add("recovery: " + Options.RecoveryCommand);
                var recovery = new CommandRun();
                yield return Services.Commands.Execute(Options.RecoveryCommand, null, () => Cancelled, recovery);
                if (recovery.Failed)
                {
                    base.Fail("recovery command '" + Options.RecoveryCommand + "' failed: " + recovery.FailReason);
                    yield break;
                }
            }

            for (var i = 0; i < Options.SettleFramesAtLoopEnd && !Cancelled; i++)
                yield return null;
            if (Cancelled)
                yield break;

            var catalog = Services.Catalog;
            var loop = new LoopResult
            {
                Index = LoopIndex,
                Time = Math.Round(session.Now, 4),
                Failed = loopFailed,
                ManagedHeapBytes = GC.GetTotalMemory(false),
                SystemUsedBytes = catalog.GetLong(Metric.SystemUsedMemory),
                TotalReservedBytes = catalog.GetLong(Metric.TotalReservedMemory),
                GcReservedBytes = catalog.GetLong(Metric.GcReservedMemory),
                GfxUsedBytes = catalog.GetLong(Metric.GfxUsedMemory),
            };
            session.AddLoop(loop);
            Services.Events.EmitBuiltin(BuiltinEventIds.LoopEnded,
                ("loop", loop.Index),
                ("failed", loop.Failed),
                ("managed_heap_bytes", loop.ManagedHeapBytes),
                ("system_used_bytes", loop.SystemUsedBytes),
                ("total_reserved_bytes", loop.TotalReservedBytes));

            consecutiveFailedLoops = loopFailed ? consecutiveFailedLoops + 1 : 0;
            LoopIndex++;
            skippingLoop = false;
            loopFailed = false;

            Services.Snapshots.OnLoopEnded(LoopIndex, Options.SnapshotEveryLoops);
            yield return Services.Snapshots.RunDeferred();

            if (Options.MaxConsecutiveFailedLoops > 0 && consecutiveFailedLoops >= Options.MaxConsecutiveFailedLoops)
                base.Fail(consecutiveFailedLoops + " failed loops in a row");
        }

        public void Raise<T>(params (string key, object value)[] payload) where T : PerfEvent, new()
        {
            Services.Raise(PerfEventId<T>.Value, payload);
        }

        public void Mark(string label) => Services.Mark(label);

        protected override string LogTag => "[PerfKit]";

        protected override string LogPrefix() => "[" + Scenario.Id + (CurrentStep != null ? "/" + CurrentStep : "") + "] ";

        void HandleFailure(string reason)
        {
            Services.Log.Add("lỗi " + reason);
            if (!warmedUp && Options.OnStepFailed != FailPolicy.Continue)
            {
                base.Fail("setup failed, " + reason);
                return;
            }

            loopFailed = true;
            switch (Options.OnStepFailed)
            {
                case FailPolicy.Abort:
                    base.Fail(reason);
                    break;
                case FailPolicy.SkipLoop:
                    skippingLoop = true;
                    break;
            }
        }
    }
}
