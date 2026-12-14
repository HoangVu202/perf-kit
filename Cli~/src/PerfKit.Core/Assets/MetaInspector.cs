using System.Globalization;

namespace PerfKit.Cli.AssetConfig
{
    /// <summary>Tolerant line/indent-based reader of Unity importer .meta (and TMP font .asset) YAML.</summary>
    public static class MetaInspector
    {
        public const int LargeAtlas = 2048;

        static int Indent(string l) { int i = 0; while (i < l.Length && l[i] == ' ') i++; return i; }

        static string[] Lines(string text) => text.Replace("\r\n", "\n").Split('\n');

        // "key: value" -> value (trimmed), or null when the line isn't that key.
        static string? Val(string line, string key)
        {
            var t = line.TrimStart();
            if (t.StartsWith("- ")) t = t.Substring(2).TrimStart();
            if (!t.StartsWith(key + ":", StringComparison.Ordinal)) return null;
            return t.Substring(key.Length + 1).Trim();
        }

        static bool Int(string? v, out int n) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n);

        static readonly IReadOnlyList<(FindingKind, string)> None = Array.Empty<(FindingKind, string)>();

        public static IReadOnlyList<(FindingKind Kind, string Detail)> InspectTexture(string yaml)
        {
            var res = new List<(FindingKind, string)>();
            var lines = Lines(yaml);
            int readable = 0, mip = 0, texType = -1, psStart = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                if (l.StartsWith("  platformSettings:", StringComparison.Ordinal)) { psStart = i; break; }
                int ind = Indent(l);
                if (ind == 4 && Val(l, "enableMipMap") is { } m && Int(m, out var mv)) mip = mv;
                if (ind == 2)
                {
                    if (Val(l, "isReadable") is { } r && Int(r, out var rv)) readable = rv;
                    if (Val(l, "textureType") is { } t && Int(t, out var tv)) texType = tv;
                }
            }

            var entries = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
            if (psStart >= 0)
            {
                Dictionary<string, string>? cur = null;
                for (int i = psStart + 1; i < lines.Length; i++)
                {
                    var l = lines[i];
                    if (l.Trim().Length == 0) continue;
                    bool isItem = l.TrimStart().StartsWith("- ");
                    if (Indent(l) < 2 || (Indent(l) == 2 && !isItem)) break;
                    if (isItem && Indent(l) == 2) cur = new Dictionary<string, string>();
                    if (cur == null) continue;
                    var t = l.TrimStart();
                    if (isItem) t = t.Substring(2);
                    int c = t.IndexOf(':');
                    if (c > 0) cur[t.Substring(0, c).Trim()] = t.Substring(c + 1).Trim();
                    if (cur.TryGetValue("buildTarget", out var bt) && !entries.ContainsKey(bt)) entries[bt] = cur;
                }
            }

            entries.TryGetValue("Android", out var android);
            bool overridden = android != null && android.GetValueOrDefault("overridden") == "1";
            entries.TryGetValue("DefaultTexturePlatform", out var def);
            var eff = overridden ? android : def;

            if (readable == 1) res.Add((FindingKind.ReadWriteEnabled, "Read/Write bật: giữ thêm 1 bản copy trên CPU, nên tắt nếu không đọc pixel"));
            if (eff != null)
            {
                bool comp0 = Int(eff.GetValueOrDefault("textureCompression"), out var tc) && tc == 0;
                bool rawFmt = overridden && Int(eff.GetValueOrDefault("textureFormat"), out var tf) && tf is 3 or 4 or 5;
                if (comp0 || rawFmt)
                    res.Add((FindingKind.Uncompressed, "Texture không nén (" + (overridden ? "Android override" : "mặc định") + "): nên dùng ASTC/ETC2"));
            }
            if (mip == 1 && (texType == 8 || texType == 2))
                res.Add((FindingKind.MipmapsOnUi, "Mipmaps bật trên sprite/UI: tốn thêm ~33% bộ nhớ, nên tắt"));
            return res;
        }

        public static IReadOnlyList<(FindingKind Kind, string Detail)> InspectAudio(string yaml)
        {
            int? def = null, android = null;
            string section = "", overrideKey = "";
            foreach (var l in Lines(yaml))
            {
                var t = l.Trim();
                if (t.Length == 0) continue;
                int ind = Indent(l);
                if (ind == 2) { section = t.Contains(':') ? t.Substring(0, t.IndexOf(':')) : t; overrideKey = ""; }
                else if (ind == 4 && section == "platformSettingOverrides" && t.EndsWith(":")) overrideKey = t.TrimEnd(':');
                if (Val(l, "loadType") is { } v && Int(v, out var n))
                {
                    if (section == "defaultSettings" && ind == 4) def = n;
                    else if (section == "platformSettingOverrides" && overrideKey == "Android" && ind == 6) android = n;
                }
            }
            if ((android ?? def) != 0) return None;
            return new[] { (FindingKind.AudioDecompressOnLoad,
                "Audio Decompress On Load" + (android == 0 ? " (Android override)" : "") + ": giải nén cả clip vào RAM, nên dùng Compressed In Memory/Streaming với clip dài") };
        }

        public static bool TryReadAtlas(string yaml, out int width, out int height)
        {
            width = height = 0;
            bool found = false;
            foreach (var l in Lines(yaml))
            {
                if (Val(l, "m_AtlasWidth") is { } w && Int(w, out var wv)) { width = wv; found = true; }
                else if (Val(l, "m_AtlasHeight") is { } h && Int(h, out var hv)) height = hv;
            }
            return found;
        }

        public static IReadOnlyList<(FindingKind Kind, string Detail)> InspectFont(string yaml)
        {
            if (TryReadAtlas(yaml, out var w, out var h) && (w > LargeAtlas || h > LargeAtlas))
                return new[] { (FindingKind.LargeFontAtlas, $"Atlas font {w}x{h} lớn hơn {LargeAtlas}: giảm kích thước atlas hoặc tách font") };
            return None;
        }

        /// <summary>Cheap streaming check: YAML file containing m_AtlasWidth (stops at first hit).</summary>
        public static bool IsFontAsset(string path)
        {
            try
            {
                using var sr = new StreamReader(path);
                var first = sr.ReadLine();
                if (first == null || !first.StartsWith("%YAML", StringComparison.Ordinal)) return false;
                string? l;
                while ((l = sr.ReadLine()) != null)
                    if (l.StartsWith("  m_AtlasWidth:", StringComparison.Ordinal)) return true;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }
    }
}
