using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace PerfKit.Cli.Ads
{
    /// <summary>The resumed (foreground) activity: <c>com.app/com.applovin.adview.AppLovinFullscreenActivity</c>.</summary>
    public sealed record TopActivity(string Package, string ClassName)
    {
        public override string ToString() => Package + "/" + ClassName;
    }

    public readonly record struct UiRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public int CenterX => (Left + Right) / 2;
        public int CenterY => (Top + Bottom) / 2;
        public bool IsEmpty => Width <= 0 || Height <= 0;
    }

    /// <summary>One native view. Text/description are only known from uiautomator; the dumpsys fallback has ids only.</summary>
    /// <param name="InWebView">Part of the page inside a WebView (playable ads, HTML end cards), not a native view.</param>
    /// <param name="Checked">Switch / check box state (uiautomator only).</param>
    public sealed record UiNode(string ClassName, string Text, string Description, string ResourceId, bool Clickable, bool Enabled,
        bool Visible, UiRect Bounds, bool InWebView = false, bool Checked = false);

    /// <summary>Parsers for adb output. Pure functions, unit tested with captured output.</summary>
    public static class AndroidUi
    {
        // API 28-: "mResumedActivity: ActivityRecord{a046501 u0 com.x/.Main t2}"; API 29+: "topResumedActivity=ActivityRecord{... u0 com.x/.Main t5}".
        static readonly Regex ResumedLine = new(@"(?:topResumedActivity|mResumedActivity|ResumedActivity)\s*[:=]\s*ActivityRecord\{\S+\s+u\d+\s+([\w.]+)/([\w.$]+)",
            RegexOptions.Compiled);

        public static TopActivity? ParseResumedActivity(string dumpsys)
        {
            var match = ResumedLine.Match(dumpsys);
            if (!match.Success)
                return null;
            var package = match.Groups[1].Value;
            var cls = match.Groups[2].Value;
            if (cls.StartsWith('.'))
                cls = package + cls;
            return new TopActivity(package, cls);
        }

        /// <summary>"Physical size: 1080x1920" / "Override size: ..." (override wins). Natural orientation.</summary>
        public static (int Width, int Height)? ParseWmSize(string output)
        {
            (int, int)? physical = null, overridden = null;
            foreach (var line in output.Split('\n'))
            {
                var m = Regex.Match(line, @"(Physical|Override) size:\s*(\d+)x(\d+)");
                if (!m.Success)
                    continue;
                var size = (int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
                if (m.Groups[1].Value == "Override")
                    overridden = size;
                else
                    physical = size;
            }
            return overridden ?? physical;
        }

        /// <summary>Nodes of a <c>uiautomator dump</c> XML. Returns an empty list for anything unparsable.</summary>
        public static List<UiNode> ParseUiAutomator(string xml)
        {
            var nodes = new List<UiNode>();
            var start = xml.IndexOf("<?xml", StringComparison.Ordinal);
            if (start < 0)
                start = xml.IndexOf("<hierarchy", StringComparison.Ordinal);
            if (start < 0)
                return nodes;
            var end = xml.LastIndexOf("</hierarchy>", StringComparison.Ordinal);
            var text = end > start ? xml[start..(end + "</hierarchy>".Length)] : xml[start..];

            var doc = new XmlDocument();
            try
            {
                doc.LoadXml(text);
            }
            catch (XmlException)
            {
                return nodes;
            }

            foreach (XmlElement e in doc.GetElementsByTagName("node"))
            {
                var bounds = ParseBounds(e.GetAttribute("bounds"));
                if (bounds == null)
                    continue;
                nodes.Add(new UiNode(
                    e.GetAttribute("class"),
                    e.GetAttribute("text"),
                    e.GetAttribute("content-desc"),
                    e.GetAttribute("resource-id"),
                    e.GetAttribute("clickable") == "true",
                    e.GetAttribute("enabled") != "false",
                    true,
                    bounds.Value,
                    HasWebViewAncestor(e),
                    e.GetAttribute("checked") == "true"));
            }
            return nodes;
        }

        static bool HasWebViewAncestor(XmlElement e)
        {
            for (var p = e.ParentNode as XmlElement; p != null; p = p.ParentNode as XmlElement)
            {
                if (p.GetAttribute("class") == "android.webkit.WebView")
                    return true;
            }
            return false;
        }

        static UiRect? ParseBounds(string value)
        {
            var m = Regex.Match(value, @"\[(-?\d+),(-?\d+)\]\[(-?\d+),(-?\d+)\]");
            if (!m.Success)
                return null;
            int I(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            return new UiRect(I(1), I(2), I(3), I(4));
        }

        // "  android.widget.ImageButton{a1b2 VFED..C.. ........ 960,40-1040,120 #7f0a0123 app:id/close_button}"
        static readonly Regex HierarchyLine = new(
            @"^(?<indent>\s*)(?<cls>[\w.$]+)\{\S+\s+(?<flags>\S{9})\s+\S+\s+(?<l>-?\d+),(?<t>-?\d+)-(?<r>-?\d+),(?<b>-?\d+)(?:\s+#\w+)?(?:\s+(?<id>[\w.]+:id/\w+))?",
            RegexOptions.Compiled);

        /// <summary>
        /// Fallback for <c>dumpsys activity top</c> ("View Hierarchy"): works while a video plays, when uiautomator cannot
        /// get an idle state. Positions are relative to the parent, so they are summed along the indentation; scrolling and
        /// translations are ignored. Only the first window (the resumed activity) is read.
        /// </summary>
        public static List<UiNode> ParseViewHierarchy(string dumpsys)
        {
            var nodes = new List<UiNode>();
            var lines = dumpsys.Split('\n');
            var i = Array.FindIndex(lines, l => l.Contains("View Hierarchy:", StringComparison.Ordinal));
            if (i < 0)
                return nodes;

            var stack = new List<(int Indent, int X, int Y, bool Visible)>();
            var baseIndent = -1;
            for (i++; i < lines.Length; i++)
            {
                var line = lines[i].TrimEnd('\r');
                if (line.Trim().Length == 0)
                    continue;
                var indent = line.Length - line.TrimStart().Length;
                if (baseIndent < 0)
                {
                    baseIndent = indent; // "DecorView@f0d4d00[Activity]"
                    continue;
                }
                if (indent <= baseIndent)
                    break; // next section or next window

                var m = HierarchyLine.Match(line);
                if (!m.Success)
                    continue;
                while (stack.Count > 0 && stack[^1].Indent >= indent)
                    stack.RemoveAt(stack.Count - 1);
                var parentX = stack.Count > 0 ? stack[^1].X : 0;
                var parentY = stack.Count > 0 ? stack[^1].Y : 0;
                var parentVisible = stack.Count == 0 || stack[^1].Visible;

                int G(string g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
                var flags = m.Groups["flags"].Value;
                var visible = parentVisible && flags[0] == 'V';
                var rect = new UiRect(parentX + G("l"), parentY + G("t"), parentX + G("r"), parentY + G("b"));
                stack.Add((indent, rect.Left, rect.Top, visible));

                var id = m.Groups["id"].Success ? m.Groups["id"].Value : "";
                nodes.Add(new UiNode(m.Groups["cls"].Value, "", "", id, flags.Length > 6 && flags[6] == 'C', flags.Length > 2 && flags[2] == 'E',
                    visible, rect));
            }
            return nodes;
        }
    }
}
