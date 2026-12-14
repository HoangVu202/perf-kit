using System.Diagnostics;

namespace Bravestars.Perf
{
    /// <summary>
    /// Entry point that game code may call from anywhere without <c>#if</c>.
    /// Without the PERFKIT_ENABLED define, calls to the void methods are removed by the compiler
    /// (<see cref="ConditionalAttribute"/>), arguments included, so they cost nothing.
    /// With the define but before PerfKit has booted (or after it was destroyed), every call returns immediately.
    /// </summary>
    public static class PerfKit
    {
        public const string Define = "PERFKIT_ENABLED";

        /// <summary>Set by PerfKit.Runtime while a PerfKitRoot is alive.</summary>
        internal static IPerfKitBackend Backend;

        public static bool IsActive => Backend != null;

        /// <summary>True while a measuring session is open.</summary>
        public static bool IsMeasuring => Backend != null && Backend.IsMeasuring;

        [Conditional(Define)]
        public static void Mark(string label)
        {
            var backend = Backend;
            if (backend == null) return;
            backend.Mark(label);
        }

        [Conditional(Define)]
        public static void Raise<T>(params (string key, object value)[] payload) where T : PerfEvent, new()
        {
            var backend = Backend;
            if (backend == null) return;
            backend.Raise(PerfEventId<T>.Value, payload);
        }

        [Conditional(Define)]
        public static void TakeSnapshot(string reason)
        {
            var backend = Backend;
            if (backend == null) return;
            backend.TakeSnapshot(reason);
        }

        [Conditional(Define)]
        public static void StartMeasuring(string label = null)
        {
            var backend = Backend;
            if (backend == null) return;
            backend.StartMeasuring(label);
        }

        [Conditional(Define)]
        public static void StopMeasuring()
        {
            var backend = Backend;
            if (backend == null) return;
            backend.StopMeasuring();
        }

        /// <summary>Returns false when PerfKit is not running or the scenario could not start.</summary>
        public static bool StartScenario(string scenarioId, float durationSeconds)
        {
            var backend = Backend;
            return backend != null && backend.StartScenario(scenarioId, durationSeconds);
        }

        [Conditional(Define)]
        public static void StopScenario()
        {
            var backend = Backend;
            if (backend == null) return;
            backend.StopScenario();
        }
    }
}
