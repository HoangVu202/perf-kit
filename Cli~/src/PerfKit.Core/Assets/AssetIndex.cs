namespace PerfKit.Cli.AssetConfig
{
    public enum AssetKind { Texture, Audio, Font }

    /// <summary>Index of Assets/** files (that have a .meta) keyed by file name without extension and kind.</summary>
    public sealed class AssetIndex
    {
        static readonly HashSet<string> TextureExt = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".psd", ".tga", ".exr", ".tif" };
        static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".mp3", ".ogg", ".aif" };

        readonly Dictionary<(string, AssetKind), List<string>> _map = new();

        public string RepoRoot { get; }

        AssetIndex(string root) { RepoRoot = root; }

        /// <summary>Maps a Unity native type name to an index kind (null = not config-inspectable).</summary>
        public static AssetKind? KindOf(string? type) => type switch
        {
            "Texture2D" => AssetKind.Texture,
            "AudioClip" => AssetKind.Audio,
            "ScriptableObject" or "TMP_FontAsset" or "Font" => AssetKind.Font,
            _ => null,
        };

        public static AssetIndex Build(string repoRoot)
        {
            var idx = new AssetIndex(repoRoot);
            var assets = Path.Combine(repoRoot, "Assets");
            if (!Directory.Exists(assets)) return idx;

            var files = new List<string>();
            var metas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(assets);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        var n = Path.GetFileName(sub);
                        if (n.StartsWith('.') || n.EndsWith('~')) continue; // Unity ignores these
                        stack.Push(sub);
                    }
                    foreach (var f in Directory.EnumerateFiles(dir))
                    {
                        if (f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) metas.Add(f.Substring(0, f.Length - 5));
                        else files.Add(f);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            foreach (var f in files)
            {
                if (!metas.Contains(f)) continue;
                var ext = Path.GetExtension(f);
                AssetKind kind;
                if (TextureExt.Contains(ext)) kind = AssetKind.Texture;
                else if (AudioExt.Contains(ext)) kind = AssetKind.Audio;
                else if (ext.Equals(".asset", StringComparison.OrdinalIgnoreCase) && MetaInspector.IsFontAsset(f)) kind = AssetKind.Font;
                else continue;
                var rel = Path.GetRelativePath(repoRoot, f).Replace('\\', '/');
                var key = (Path.GetFileNameWithoutExtension(f).ToLowerInvariant(), kind);
                if (!idx._map.TryGetValue(key, out var list)) idx._map[key] = list = new List<string>();
                list.Add(rel);
            }
            foreach (var l in idx._map.Values) l.Sort(StringComparer.Ordinal);
            return idx;
        }

        public IReadOnlyList<string> Find(string objectName, string objectType)
        {
            var kind = KindOf(objectType);
            if (kind == null || string.IsNullOrEmpty(objectName)) return Array.Empty<string>();
            return _map.TryGetValue((objectName.ToLowerInvariant(), kind.Value), out var l) ? l : Array.Empty<string>();
        }
    }
}
