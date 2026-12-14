# SnapshotReader~

Tiny standalone Unity project that converts a Memory Profiler `.snap` into PerfKit's `*.memory.json`
(schema: `Assets/PerfToolKit/Cli~/shared/MemorySnapshotSchema.cs`). The `~` suffix keeps the game project's
Unity from importing it. Nothing here compiles into the game.

## Run

```
Unity.exe -batchmode -nographics -projectPath <repo>/Assets/PerfToolKit/SnapshotReader~ \
  -executeMethod PerfKit.SnapshotExporter.Run \
  -perfkitSnap <file.snap> -perfkitOut <file.memory.json> -logFile <log> -quit
```

- Editor: **6000.0.66f2** (pinned in `ProjectSettings/ProjectVersion.txt`).
- Success = the JSON file exists. The exporter deletes any existing output first and writes via `<out>.tmp` + move,
  so a failed run never leaves a stale/partial JSON. Exit code is 0/1 but must not be trusted alone.
- Log lines are prefixed `[PerfKit]` (open, load/post-process timings, written totals, or the failure reason).
- First open of a fresh checkout resolves packages and compiles (~35 s here); later runs reuse `Library/`.

## Package

`com.unity.memoryprofiler` **1.1.12** (pinned in `Packages/manifest.json`; `packages-lock.json` committed).
Do not bump it without re-running the export on a real snapshot and re-checking this file.

## API path (spike result)

The package has **no public snapshot-reading API** — every type below is `internal` to
`Unity.MemoryProfiler.Editor`. Reflection was not used because the data lives in `DynamicArray<T>` structs whose
indexer returns `ref T` over a raw pointer, so reflection would mean reading private fields (`m_Data`, `m_Count`)
and unsafe pointer arithmetic against internal struct layouts; instead the exporter assembly is
named after one of the package's `InternalsVisibleTo` friends
(`Unity.MemoryProfiler.Editor.PerformanceTests`, see `Editor/AssemblyInfo.cs` in the package), so the internal API is
compile-time checked. The asmdef file is still `PerfKit.SnapshotExporter.asmdef`; the entry point is
`PerfKit.SnapshotExporter.Run`.

1. `new FileReader()` → `Open(path)` returns `ReadError.Success` (else e.g. `InvalidHeaderSignature`).
2. `new CachedSnapshot(reader)` then drain `cs.PostProcess(crawlManaged: true)` — same as the window's
   `SnapshotDataService.LoadSnapshot` (managed crawl + memory map + root/impact processing).
3. Totals: `new AllMemorySummaryModelBuilder(cs, null).Build()` — the window's Summary → "Memory Usage" table.
4. Native objects: `cs.NativeObjects` (`ObjectName`, `Size`, `NativeTypeArrayIndex`, `InstanceId`, `Flags`) +
   `cs.NativeTypes.TypeName`.
5. Managed types: `cs.CrawledData.ManagedObjects[i].ITypeDescription/Size` + `cs.TypeDescriptions.TypeDescriptionName`.
6. Metadata: `cs.MetaData.UnityVersion/CaptureFlags/IsEditorCapture`, `cs.TimeStamp` (ticks are UTC, no Kind).

## Totals mapping

| JSON field | Summary row (`StyleId`) |
|---|---|
| `residentBytes` (schema 2) | "Memory Usage On Device": `ResidentMemorySummaryModelBuilder` row `resident`, `BaseSize.Resident` (its `TotalA` is committed, not resident). -1 without resident pages |
| `totalCommittedBytes` | "Allocated Memory Distribution" total (`AllMemorySummaryModelBuilder` `TotalA`): **allocated/virtual**, includes Android Runtime reservations and mapped files |
| `nativeBytes` / `nativeResidentBytes` | Native (`native`), `BaseSize.Committed` / `.Resident` |
| `managedBytes` / `managedResidentBytes` | Managed (`managed`) |
| `graphicsBytes` / `graphicsResidentBytes` | Graphics (estimated) (`gfx`); resident always -1 (`ResidentSizeUnavailable`) |
| `untrackedBytes` / `untrackedResidentBytes` | Untracked (estimated) (`other`); resident always -1 (`ResidentSizeUnavailable`) |

Real Android check (realme C67, 2026-11-11, schema 2): resident 1,252,794,368 B (1194.8 MB) vs allocated
7,225,401,344 B (6890.7 MB; Android Runtime 3.9 GB + Executables & Mapped 1.7 GB of virtual reservations).
A schema-1 JSON is treated as stale by the .NET side, so the app/CLI re-exports it.

The total also contains rows with no schema field — "Executables & Mapped" (`executables`) and on Android
"Android Runtime" (`dalvik`); each non-zero one is reported in `warnings` with its byte count, so
native + managed + graphics + untracked + those = total. Snapshots without `NativeAllocations` in `captureFlags`
get `graphicsBytes`/`untrackedBytes` = -1 plus a warning. `nativeObjects`/`nativeTypes` bytes are the per-object
native sizes (sum of objects ≠ `nativeBytes`, which also counts non-object allocations).

## .snap file magic

First 16 bytes of the reference snapshot: `CD CD AB AE E0 41 B7 C2 26 01 00 00 00 02 00 00`.
Bytes 0–3 are the header signature `0xAEABCDCD` (uint32 LE, `FileReader.FormatSignature.HeaderSignature`); the last
4 bytes of the file are the footer `AE CD CD AB` (`0xABCDCDAE`). A file not starting with `CD CD AB AE` is rejected
by `FileReader.Open` with `InvalidHeaderSignature`.

## Reference export (2026-11-11)

Input: `threadscrew/MemoryCaptures/Yarn Fever!_2026-08-04_09-00-38.snap` (1,361,698,954 bytes, format
`SystemMemoryResidentPagesVersion` (17), Unity 6000.0.66f2, **Editor capture** — not a device capture),
captureFlags `ManagedObjects, NativeObjects, NativeAllocations`, capturedAtUtc `2026-08-04T02:00:38Z`.

| Field | Bytes | ≈ |
|---|---:|---:|
| totalCommittedBytes | 5,375,467,520 | 5.01 GB |
| nativeBytes | 1,702,821,352 | 1.59 GB |
| managedBytes | 1,285,828,232 | 1.20 GB |
| graphicsBytes | 285,492,289 | 272.3 MB |
| untrackedBytes | 1,180,340,047 | 1.10 GB |
| (Executables & Mapped, warning) | 920,985,600 | 878.3 MB |

nativeObjects 36,578 · nativeTypes 87 · managedTypes 9,528. Run time ≈ 26 s wall (load 4.2 s, post-process 12.3 s).

**Pending (human):** open the same `.snap` in Window → Analysis → Memory Profiler → Summary and confirm these
numbers are within ±5 %. Not yet done.

## Schema copy

`Assets/Editor/MemorySnapshotSchema.cs` is generated — edit `Cli~/shared/MemorySnapshotSchema.cs` and run
`Cli~/tools/sync-shared.ps1` (or `.sh`).
