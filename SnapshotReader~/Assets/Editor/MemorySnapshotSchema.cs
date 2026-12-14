// generated copy — edit Cli~/shared
#nullable disable
using System.Collections.Generic;

namespace PerfKit.Shared
{
    // JSON contract for *.memory.json, written by the Unity snapshot exporter and read by the .NET loader.
    // Plain C# 9, public fields only, so the same file compiles in Unity 6 and .NET 10.
    //
    // Version history:
    //   1 - totals = Allocated (virtual) memory only.
    //   2 - adds Resident (on-device) memory: totals.residentBytes and per-group *ResidentBytes.
    //       A v1 file is treated as stale so the app offers a re-export.
    public sealed class MemorySnapshotExport
    {
        public const int CurrentSchemaVersion = 2;

        public int schemaVersion;
        public string unityVersion;
        public string memoryProfilerVersion;
        public string captureFlags;
        public string snapshotFile;
        public string capturedAtUtc;
        public MemoryTotals totals;
        public List<TypeTotal> nativeTypes;
        public List<NativeObjectEntry> nativeObjects;
        public List<TypeTotal> managedTypes;
        public List<string> warnings;
    }

    // -1 means unknown.
    public sealed class MemoryTotals
    {
        // Allocated memory by group (Memory Profiler "Allocated Memory Distribution").
        public long nativeBytes, managedBytes, graphicsBytes, untrackedBytes;

        // Allocated (virtual) total: sum of the process's system regions, including virtual reservations such as
        // the Android Runtime (dalvik) heap and mapped executables/files. Much larger than the real footprint.
        public long totalCommittedBytes;

        // Resident (on-device) total: the Memory Profiler window's "Memory Usage On Device". -1 when the snapshot
        // has no resident page info (or the file is schema v1).
        public long residentBytes = -1;

        // Resident part of each group, -1 when unknown (graphics/untracked are estimates without resident info).
        public long nativeResidentBytes = -1, managedResidentBytes = -1, graphicsResidentBytes = -1, untrackedResidentBytes = -1;
    }

    public sealed class TypeTotal
    {
        public string type;
        public int count;
        public long bytes;
    }

    public sealed class NativeObjectEntry
    {
        public string type, name;
        public long bytes;
        public int instanceId;
        public bool persistent, dontDestroyOnLoad;
    }
}
