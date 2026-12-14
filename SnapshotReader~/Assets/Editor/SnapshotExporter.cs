using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using PerfKit.Shared;
using Unity.MemoryProfiler.Editor;
using Unity.MemoryProfiler.Editor.Format;
using Unity.MemoryProfiler.Editor.Format.QueriedSnapshot;
using Unity.MemoryProfiler.Editor.UI;
using UnityEditor;
using Debug = UnityEngine.Debug;

namespace PerfKit
{
    // Batchmode entry point: converts one Memory Profiler .snap into *.memory.json (PerfKit.Shared schema).
    //
    //   Unity -batchmode -nographics -projectPath <SnapshotReader~> -executeMethod PerfKit.SnapshotExporter.Run
    //         -perfkitSnap <snap> -perfkitOut <json> -logFile <log> -quit
    //
    // The Memory Profiler package (pinned in Packages/manifest.json) has no public snapshot-reading API; everything
    // used here is `internal`. This assembly is named after one of the package's InternalsVisibleTo friends
    // (see PerfKit.SnapshotExporter.asmdef and README.md) so those internals are compile-time checked instead of
    // reached through reflection. A package bump must be re-verified against README.md.
    public static class SnapshotExporter
    {
        const string LogPrefix = "[PerfKit] ";

        public static void Run()
        {
            int exitCode = 1;
            try
            {
                exitCode = Export(Environment.GetCommandLineArgs());
            }
            catch (Exception e)
            {
                Debug.LogError(LogPrefix + "export failed: " + e);
                exitCode = 1;
            }
            Debug.Log(LogPrefix + "exit " + exitCode);
            EditorApplication.Exit(exitCode);
        }

        static int Export(string[] args)
        {
            string snapPath = ArgValue(args, "-perfkitSnap");
            string outPath = ArgValue(args, "-perfkitOut");
            if (string.IsNullOrEmpty(snapPath) || string.IsNullOrEmpty(outPath))
            {
                Debug.LogError(LogPrefix + "missing -perfkitSnap <snap> or -perfkitOut <json>");
                return 1;
            }
            snapPath = Path.GetFullPath(snapPath);
            outPath = Path.GetFullPath(outPath);

            // Never leave a stale JSON behind: callers judge success by the file's existence.
            if (File.Exists(outPath))
                File.Delete(outPath);

            if (!File.Exists(snapPath))
            {
                Debug.LogError(LogPrefix + "snapshot not found: " + snapPath);
                return 1;
            }

            var total = Stopwatch.StartNew();
            var export = new MemorySnapshotExport
            {
                schemaVersion = MemorySnapshotExport.CurrentSchemaVersion,
                snapshotFile = Path.GetFileName(snapPath),
                memoryProfilerVersion = PackageVersion(),
                warnings = new List<string>(),
            };

            using (var reader = new FileReader())
            {
                ReadError err = reader.Open(snapPath);
                if (err != ReadError.Success)
                {
                    Debug.LogError(LogPrefix + "FileReader.Open failed: " + err + " (" + snapPath + ")");
                    return 1;
                }
                Debug.Log(LogPrefix + "opened " + snapPath + " format=" + reader.FormatVersion + " (" + reader.FormatVersionNumeric + ")");

                CachedSnapshot cs = null;
                try
                {
                    var sw = Stopwatch.StartNew();
                    cs = new CachedSnapshot(reader);
                    Debug.Log(LogPrefix + "CachedSnapshot built in " + sw.ElapsedMilliseconds + " ms");

                    sw.Restart();
                    var processing = cs.PostProcess(crawlManaged: true);
                    while (processing.MoveNext()) { }
                    Debug.Log(LogPrefix + "PostProcess (crawl + memory map) in " + sw.ElapsedMilliseconds + " ms");

                    Fill(export, cs);
                }
                finally
                {
                    cs?.Dispose();
                }
            }

            string tmp = outPath + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            if (File.Exists(tmp))
                File.Delete(tmp);
            File.WriteAllText(tmp, Json.Write(export), new UTF8Encoding(false));
            File.Move(tmp, outPath);

            Debug.Log(LogPrefix + string.Format(CultureInfo.InvariantCulture,
                "wrote {0}: nativeObjects={1} nativeTypes={2} managedTypes={3} resident={4} allocated={5} native={6} managed={7} graphics={8} untracked={9} warnings={10} in {11} ms",
                outPath, export.nativeObjects.Count, export.nativeTypes.Count, export.managedTypes.Count,
                export.totals.residentBytes, export.totals.totalCommittedBytes, export.totals.nativeBytes, export.totals.managedBytes,
                export.totals.graphicsBytes, export.totals.untrackedBytes, export.warnings.Count, total.ElapsedMilliseconds));
            return 0;
        }

        static void Fill(MemorySnapshotExport export, CachedSnapshot cs)
        {
            var meta = cs.MetaData;
            export.unityVersion = meta.UnityVersion;
            export.captureFlags = meta.CaptureFlags.ToString();
            // Metadata_RecordDate holds UTC DateTime ticks without a Kind (verified: file name 09-00-38 local UTC+7 -> 02:00:38).
            export.capturedAtUtc = DateTime.SpecifyKind(cs.TimeStamp, DateTimeKind.Utc)
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

            bool hasNativeAllocations = export.captureFlags.Contains("NativeAllocations");
            FillTotals(export, cs, hasNativeAllocations);
            FillNative(export, cs);
            FillManaged(export, cs);

            if (meta.IsEditorCapture)
                export.warnings.Add("Snapshot chụp từ Editor (không phải thiết bị) — số liệu gồm cả bộ nhớ của Editor.");
        }

        // Mirrors the Memory Profiler window's Summary: "Allocated Memory Distribution" (AllMemorySummaryModelBuilder) for the
        // per-group allocated sizes and totalCommittedBytes, and "Memory Usage On Device" (Resident) for residentBytes.
        static void FillTotals(MemorySnapshotExport export, CachedSnapshot cs, bool hasNativeAllocations)
        {
            var totals = new MemoryTotals
            {
                nativeBytes = -1, managedBytes = -1, graphicsBytes = -1, untrackedBytes = -1, totalCommittedBytes = -1,
                residentBytes = -1, nativeResidentBytes = -1, managedResidentBytes = -1, graphicsResidentBytes = -1, untrackedResidentBytes = -1,
            };
            export.totals = totals;

            var model = new AllMemorySummaryModelBuilder(cs, null).Build();
            var rows = model.Rows.ToDictionary(r => r.StyleId, r => r);

            totals.totalCommittedBytes = (long)model.TotalA;
            totals.nativeBytes = RowBytes(rows, "native");
            totals.managedBytes = RowBytes(rows, "managed");
            totals.graphicsBytes = RowBytes(rows, "gfx");
            totals.untrackedBytes = RowBytes(rows, "other");

            // Resident (on device): the window's "Memory Usage On Device" (ResidentMemorySummaryModelBuilder). Its model
            // TotalA is the committed size; the resident figure is the single row's BaseSize.Resident.
            bool hasResident = cs.HasSystemMemoryRegionsInfo && cs.HasSystemMemoryResidentPages;
            if (hasResident)
            {
                var residentModel = new ResidentMemorySummaryModelBuilder(cs, null).Build();
                var residentRows = residentModel.Rows.Where(r => r.StyleId == "resident").ToList();
                totals.residentBytes = residentRows.Count == 1 ? (long)residentRows[0].BaseSize.Resident : -1;
                if (residentRows.Count != 1)
                    export.warnings.Add("Memory Profiler không trả về mục \"resident\" — Resident = -1.");
                totals.nativeResidentBytes = RowResident(rows, "native");
                totals.managedResidentBytes = RowResident(rows, "managed");
                totals.graphicsResidentBytes = RowResident(rows, "gfx");
                totals.untrackedResidentBytes = RowResident(rows, "other");
            }
            else
                export.warnings.Add("Snapshot không có thông tin resident pages — bộ nhớ thật trên máy (Resident) không rõ.");

            if (!hasNativeAllocations)
            {
                totals.graphicsBytes = -1;
                totals.untrackedBytes = -1;
                totals.graphicsResidentBytes = -1;
                totals.untrackedResidentBytes = -1;
                export.warnings.Add("Snapshot không có native allocations — graphics/untracked không rõ");
            }
            if (!cs.HasSystemMemoryRegionsInfo)
                export.warnings.Add("Snapshot không có system memory regions — tổng lấy từ memory stats cũ, untracked là ước lượng.");

            // Rows the schema has no field for; reported so the totals still add up for a reader.
            foreach (var row in model.Rows)
            {
                if (row.StyleId == "native" || row.StyleId == "managed" || row.StyleId == "gfx" || row.StyleId == "other")
                    continue;
                if (row.BaseSize.Committed == 0)
                    continue;
                export.warnings.Add(string.Format(CultureInfo.InvariantCulture,
                    "Tổng gồm cả mục \"{0}\" ({1}) = {2} bytes, không có trường riêng trong schema.",
                    row.Name, row.StyleId, row.BaseSize.Committed));
            }
            foreach (var key in new[] { "native", "managed", "gfx", "other" })
                if (!rows.ContainsKey(key))
                    export.warnings.Add("Memory Profiler không trả về mục \"" + key + "\" — giá trị = -1.");
        }

        static long RowBytes(Dictionary<string, MemorySummaryModel.Row> rows, string styleId)
            => rows.TryGetValue(styleId, out var row) ? (long)row.BaseSize.Committed : -1;

        // Graphics and untracked are estimates the package marks ResidentSizeUnavailable: their resident part is unknown.
        static long RowResident(Dictionary<string, MemorySummaryModel.Row> rows, string styleId)
            => rows.TryGetValue(styleId, out var row) && !row.ResidentSizeUnavailable ? (long)row.BaseSize.Resident : -1;

        static void FillNative(MemorySnapshotExport export, CachedSnapshot cs)
        {
            var objects = cs.NativeObjects;
            var typeNames = cs.NativeTypes.TypeName;
            var list = new List<NativeObjectEntry>((int)objects.Count);
            var byType = new Dictionary<string, TypeTotal>();

            for (long i = 0; i < objects.Count; i++)
            {
                int typeIndex = objects.NativeTypeArrayIndex[i];
                string type = typeIndex >= 0 && typeIndex < typeNames.Length ? typeNames[typeIndex] : "<unknown>";
                long bytes = (long)objects.Size[i];
                var flags = objects.Flags[i];

                list.Add(new NativeObjectEntry
                {
                    type = type,
                    name = objects.ObjectName[i] ?? "",
                    bytes = bytes,
                    instanceId = unchecked((int)(ulong)objects.InstanceId[i]),
                    persistent = (flags & ObjectFlags.IsPersistent) != 0,
                    dontDestroyOnLoad = (flags & ObjectFlags.IsDontDestroyOnLoad) != 0,
                });

                if (!byType.TryGetValue(type, out var t))
                    byType[type] = t = new TypeTotal { type = type };
                t.count++;
                t.bytes += bytes;
            }

            export.nativeObjects = list.OrderByDescending(o => o.bytes).ThenBy(o => o.type, StringComparer.Ordinal).ToList();
            export.nativeTypes = byType.Values.OrderByDescending(t => t.bytes).ThenBy(t => t.type, StringComparer.Ordinal).ToList();
        }

        static void FillManaged(MemorySnapshotExport export, CachedSnapshot cs)
        {
            var byType = new Dictionary<string, TypeTotal>();
            var crawled = cs.CrawledData;
            if (crawled == null)
            {
                export.managedTypes = new List<TypeTotal>();
                export.warnings.Add("Không crawl được managed heap — managedTypes rỗng.");
                return;
            }

            var typeNames = cs.TypeDescriptions.TypeDescriptionName;
            ref var objects = ref crawled.ManagedObjects;
            for (long i = 0; i < objects.Count; i++)
            {
                var info = objects[i];
                int typeIndex = info.ITypeDescription;
                string type = typeIndex >= 0 && typeIndex < typeNames.Length ? typeNames[typeIndex] : "<unknown>";
                if (!byType.TryGetValue(type, out var t))
                    byType[type] = t = new TypeTotal { type = type };
                t.count++;
                t.bytes += info.Size;
            }
            export.managedTypes = byType.Values.OrderByDescending(t => t.bytes).ThenBy(t => t.type, StringComparer.Ordinal).ToList();
            if (export.managedTypes.Count == 0)
                export.warnings.Add("Snapshot không có managed objects — managedTypes rỗng.");
        }

        static string PackageVersion()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(CachedSnapshot).Assembly);
            return info != null ? info.version : "unknown";
        }

        static string ArgValue(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.Ordinal))
                    return args[i + 1];
            return null;
        }

        // Minimal JSON writer for the PerfKit.Shared schema (no JsonUtility: it cannot write null/List<class> faithfully
        // without [Serializable], and no new package dependency).
        static class Json
        {
            public static string Write(MemorySnapshotExport e)
            {
                var sb = new StringBuilder(1 << 20);
                sb.Append("{\n");
                Prop(sb, "schemaVersion", e.schemaVersion); sb.Append(",\n");
                Prop(sb, "unityVersion", e.unityVersion); sb.Append(",\n");
                Prop(sb, "memoryProfilerVersion", e.memoryProfilerVersion); sb.Append(",\n");
                Prop(sb, "captureFlags", e.captureFlags); sb.Append(",\n");
                Prop(sb, "snapshotFile", e.snapshotFile); sb.Append(",\n");
                Prop(sb, "capturedAtUtc", e.capturedAtUtc); sb.Append(",\n");

                sb.Append("\"totals\":{");
                Prop(sb, "nativeBytes", e.totals.nativeBytes); sb.Append(',');
                Prop(sb, "managedBytes", e.totals.managedBytes); sb.Append(',');
                Prop(sb, "graphicsBytes", e.totals.graphicsBytes); sb.Append(',');
                Prop(sb, "untrackedBytes", e.totals.untrackedBytes); sb.Append(',');
                Prop(sb, "totalCommittedBytes", e.totals.totalCommittedBytes); sb.Append(',');
                Prop(sb, "residentBytes", e.totals.residentBytes); sb.Append(',');
                Prop(sb, "nativeResidentBytes", e.totals.nativeResidentBytes); sb.Append(',');
                Prop(sb, "managedResidentBytes", e.totals.managedResidentBytes); sb.Append(',');
                Prop(sb, "graphicsResidentBytes", e.totals.graphicsResidentBytes); sb.Append(',');
                Prop(sb, "untrackedResidentBytes", e.totals.untrackedResidentBytes);
                sb.Append("},\n");

                TypeList(sb, "nativeTypes", e.nativeTypes); sb.Append(",\n");

                sb.Append("\"nativeObjects\":[");
                for (int i = 0; i < e.nativeObjects.Count; i++)
                {
                    var o = e.nativeObjects[i];
                    sb.Append(i == 0 ? "\n{" : ",\n{");
                    Prop(sb, "type", o.type); sb.Append(',');
                    Prop(sb, "name", o.name); sb.Append(',');
                    Prop(sb, "bytes", o.bytes); sb.Append(',');
                    Prop(sb, "instanceId", o.instanceId); sb.Append(',');
                    Prop(sb, "persistent", o.persistent); sb.Append(',');
                    Prop(sb, "dontDestroyOnLoad", o.dontDestroyOnLoad);
                    sb.Append('}');
                }
                sb.Append("],\n");

                TypeList(sb, "managedTypes", e.managedTypes); sb.Append(",\n");

                sb.Append("\"warnings\":[");
                for (int i = 0; i < e.warnings.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    Str(sb, e.warnings[i]);
                }
                sb.Append("]\n}\n");
                return sb.ToString();
            }

            static void TypeList(StringBuilder sb, string name, List<TypeTotal> list)
            {
                Str(sb, name); sb.Append(":[");
                for (int i = 0; i < list.Count; i++)
                {
                    var t = list[i];
                    sb.Append(i == 0 ? "\n{" : ",\n{");
                    Prop(sb, "type", t.type); sb.Append(',');
                    Prop(sb, "count", t.count); sb.Append(',');
                    Prop(sb, "bytes", t.bytes);
                    sb.Append('}');
                }
                sb.Append(']');
            }

            static void Prop(StringBuilder sb, string name, string value) { Str(sb, name); sb.Append(':'); Str(sb, value); }
            static void Prop(StringBuilder sb, string name, long value) { Str(sb, name); sb.Append(':').Append(value.ToString(CultureInfo.InvariantCulture)); }
            static void Prop(StringBuilder sb, string name, bool value) { Str(sb, name); sb.Append(':').Append(value ? "true" : "false"); }

            static void Str(StringBuilder sb, string s)
            {
                if (s == null) { sb.Append("null"); return; }
                sb.Append('"');
                for (int i = 0; i < s.Length; i++)
                {
                    char c = s[i];
                    if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        sb.Append(c).Append(s[++i]); // valid pair, written as-is (UTF-8 on disk)
                        continue;
                    }
                    switch (c)
                    {
                        case '"': sb.Append("\\\""); break;
                        case '\\': sb.Append("\\\\"); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (char.IsSurrogate(c))
                                sb.Append((char)0xFFFD); // lone surrogate: not valid UTF-16, replace
                            else if (c < 0x20 || c == (char)0x2028 || c == (char)0x2029)
                                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else
                                sb.Append(c);
                            break;
                    }
                }
                sb.Append('"');
            }
        }
    }
}
