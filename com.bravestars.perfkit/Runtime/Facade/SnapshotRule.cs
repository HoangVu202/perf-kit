using System;
using UnityEngine;

namespace Bravestars.Perf
{
    public enum SnapshotTriggerKind
    {
        Interval,
        Event,
        LoopEvery,
        MemoryThreshold,
        Manual,
    }

    public enum SnapshotTiming
    {
        Immediate,
        /// <summary>Wait for the end of the running scenario step, so the capture freeze does not land inside a step.</summary>
        AtEndOfStep,
    }

    public enum CaptureDepth
    {
        ManagedOnly,
        Full,
    }

    /// <summary>When to take a memory snapshot (.snap). Rules are evaluated only while measuring.</summary>
    [Serializable]
    public sealed class SnapshotRule
    {
        public bool enabled = true;
        public SnapshotTriggerKind kind = SnapshotTriggerKind.Manual;
        [Tooltip("Interval: seconds between captures.")]
        public float intervalSeconds = 120f;
        [Tooltip("Event: event id that triggers a capture, e.g. level.started.")]
        public string eventId;
        [Tooltip("LoopEvery: capture at the end of every N scenario loops.")]
        public int everyNLoops = 10;
        [Tooltip("MemoryThreshold: capture when system used memory (or total reserved) exceeds this.")]
        public int thresholdMB = 1024;
        [Tooltip("Captures allowed for this rule per session. 0 = unlimited (still bounded by the global limit).")]
        public int maxCaptures = 5;
        public float minSecondsBetween = 30f;
        public SnapshotTiming timing = SnapshotTiming.AtEndOfStep;
        public CaptureDepth depth = CaptureDepth.Full;

        public string Describe()
        {
            switch (kind)
            {
                case SnapshotTriggerKind.Interval: return "mỗi " + intervalSeconds + " s";
                case SnapshotTriggerKind.Event: return "khi có event " + eventId;
                case SnapshotTriggerKind.LoopEvery: return "mỗi " + everyNLoops + " vòng";
                case SnapshotTriggerKind.MemoryThreshold: return "memory > " + thresholdMB + " MB";
                default: return "thủ công";
            }
        }
    }
}
