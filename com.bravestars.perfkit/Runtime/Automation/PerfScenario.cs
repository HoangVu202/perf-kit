using System;
using System.Collections;

namespace Bravestars.Perf
{
    public enum FailPolicy
    {
        /// <summary>Stop the scenario.</summary>
        Abort,
        /// <summary>Skip the rest of the loop, run the recovery command, continue with the next loop.</summary>
        SkipLoop,
        /// <summary>Record the failure and keep going.</summary>
        Continue,
    }

    public sealed class ScenarioOptions
    {
        public int DefaultDurationSeconds = 300;
        /// <summary>Frames during warmup are flagged and excluded from statistics.</summary>
        public float WarmupSeconds = 5f;
        /// <summary>Frames waited at the end of each loop before memory is recorded.</summary>
        public int SettleFramesAtLoopEnd = 30;
        /// <summary>Memory snapshot every N loops (0 = only the config rules). Needs memory snapshots enabled.</summary>
        public int SnapshotEveryLoops = 0;
        /// <summary>0 = no limit (the duration still applies).</summary>
        public int MaxLoops = 0;
        public FailPolicy OnStepFailed = FailPolicy.SkipLoop;
        /// <summary>Command run after a failed loop to return to the loop's start state, e.g. "game.return_to_home".</summary>
        public string RecoveryCommand = null;
        /// <summary>The scenario is greyed out (and refuses to start) while any of these is missing.</summary>
        public string[] RequiredCommands = Array.Empty<string>();
        /// <summary>The scenario aborts after this many failed loops in a row.</summary>
        public int MaxConsecutiveFailedLoops = 3;
    }

    public interface IPerfScenario
    {
        /// <summary>snake_case, e.g. "level_soak". Used by launch arguments and remote control.</summary>
        string Id { get; }
        string DisplayName { get; }
        string Description { get; }
        ScenarioOptions Options { get; }
        IEnumerator Run(ScenarioContext ctx);
    }

    public abstract class PerfScenario : IPerfScenario
    {
        public abstract string Id { get; }
        public virtual string DisplayName => Id;
        public virtual string Description => "";
        public virtual ScenarioOptions Options => new ScenarioOptions();
        public abstract IEnumerator Run(ScenarioContext ctx);
    }
}
