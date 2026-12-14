using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PerfKit.Runtime")]
[assembly: InternalsVisibleTo("PerfKit.Editor")]
[assembly: InternalsVisibleTo("PerfKit.Tests.Editor")]

namespace Bravestars.Perf
{
    /// <summary>Implemented by PerfKit.Runtime. Lets the always-compiled facade stay free of runtime types.</summary>
    internal interface IPerfKitBackend
    {
        bool IsMeasuring { get; }
        void Mark(string label);
        void Raise(string eventId, (string key, object value)[] payload);
        void TakeSnapshot(string reason);
        void StartMeasuring(string label);
        void StopMeasuring();
        bool StartScenario(string scenarioId, float durationSeconds);
        void StopScenario();
    }
}
