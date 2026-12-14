using PerfKit.Cli.Snapshot;
using PerfKit.Shared;

namespace PerfKit.Cli.AssetConfig
{
    public enum FindingKind { ReadWriteEnabled, Uncompressed, MipmapsOnUi, AudioDecompressOnLoad, LargeFontAtlas, Duplicate, Oversized }

    public sealed record AssetFinding(FindingKind Kind, string Type, string ObjectName, long Bytes,
        IReadOnlyList<string> Paths, bool Certain, bool ThirdParty, string Detail);

    public static class AssetFindings
    {
        static string Mb(long b) => (b / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";

        static bool IsThirdParty(IReadOnlyList<string> paths) =>
            paths.Count > 0 && !paths.All(p => p.StartsWith("Assets/_Game/", StringComparison.OrdinalIgnoreCase)
                                            || p.StartsWith("Assets/_KIT/", StringComparison.OrdinalIgnoreCase));

        static string Read(string path)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        public static IReadOnlyList<AssetFinding> Build(MemorySnapshotExport e, MemorySummary s, AssetIndex? index)
        {
            var list = new List<AssetFinding>();

            foreach (var d in s.Duplicates)
            {
                var paths = index?.Find(d.Name, d.Type) ?? Array.Empty<string>();
                list.Add(new AssetFinding(FindingKind.Duplicate, d.Type, d.Name, d.WastedBytes, paths, paths.Count == 1,
                    IsThirdParty(paths), $"×{d.Count}, lãng phí {Mb(d.WastedBytes)}"));
            }
            foreach (var o in s.Oversized)
            {
                var paths = index?.Find(o.name ?? "", o.type ?? "") ?? Array.Empty<string>();
                list.Add(new AssetFinding(FindingKind.Oversized, o.type ?? "", o.name ?? "", o.bytes, paths, paths.Count == 1,
                    IsThirdParty(paths), $"Quá lớn so với cùng loại: {Mb(o.bytes)}"));
            }

            if (index != null && e.nativeObjects != null)
            {
                var seen = new HashSet<(string, string)>();
                foreach (var o in e.nativeObjects.Where(o => o != null).OrderByDescending(o => o.bytes))
                {
                    var kind = AssetIndex.KindOf(o.type);
                    if (kind == null || string.IsNullOrEmpty(o.name) || !seen.Add((o.type, o.name))) continue;
                    var all = index.Find(o.name, o.type);
                    if (all.Count == 0) continue;
                    var hits = new Dictionary<FindingKind, (List<string> Paths, string Detail)>();
                    foreach (var p in all)
                    {
                        var abs = Path.Combine(index.RepoRoot, p);
                        var yaml = Read(kind == AssetKind.Font ? abs : abs + ".meta");
                        var found = kind switch
                        {
                            AssetKind.Texture => MetaInspector.InspectTexture(yaml),
                            AssetKind.Audio => MetaInspector.InspectAudio(yaml),
                            _ => MetaInspector.InspectFont(yaml),
                        };
                        foreach (var (k, detail) in found)
                        {
                            if (!hits.TryGetValue(k, out var h)) hits[k] = h = (new List<string>(), detail);
                            h.Paths.Add(p);
                        }
                    }
                    foreach (var (k, h) in hits)
                        list.Add(new AssetFinding(k, o.type, o.name, o.bytes, h.Paths, all.Count == 1, IsThirdParty(h.Paths), h.Detail));
                }
            }

            return list.OrderBy(f => f.ThirdParty).ThenByDescending(f => f.Bytes)
                .ThenBy(f => f.Kind).ThenBy(f => f.ObjectName, StringComparer.Ordinal).ToList();
        }
    }
}
