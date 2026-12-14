namespace Bravestars.Perf
{
    /// <summary>
    /// Memory recorded at the end of a scenario loop, always in the same game state. One entry of steps.json "loops":
    /// the CLI fits a line through these points to estimate a leak per loop.
    /// </summary>
    internal sealed class LoopResult
    {
        public int Index;
        public double Time;
        public bool Failed;
        public long ManagedHeapBytes = -1;
        public long SystemUsedBytes = -1;
        public long TotalReservedBytes = -1;
        public long GcReservedBytes = -1;
        public long GfxUsedBytes = -1;

        public void WriteJson(PerfJsonWriter w)
        {
            w.BeginObject()
                .Prop("loop", Index)
                .Prop("t", Time)
                .Prop("failed", Failed)
                .PropOptional("managedHeapBytes", ManagedHeapBytes)
                .PropOptional("systemUsedBytes", SystemUsedBytes)
                .PropOptional("totalReservedBytes", TotalReservedBytes)
                .PropOptional("gcReservedBytes", GcReservedBytes)
                .PropOptional("gfxUsedBytes", GfxUsedBytes)
                .EndObject();
        }
    }
}
