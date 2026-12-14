using System.Text.RegularExpressions;

namespace PerfKit.Cli.Ads
{
    /// <summary>
    /// Reads AppLovin MAX's Mediation Debugger screens (native views, so uiautomator sees their text). Matching is by words,
    /// not positions, because the layout changes between MAX versions.
    /// </summary>
    public static class MaxDebuggerUi
    {
        static readonly Regex TestModeLabel = new(@"\btest\s*mode\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // MAX 13+ has no switch: the ADS section shows "Test Mode Enabled | true/false" and an "Enable" action on the row
        // "Select Test Mode Network" (turns it on) or "Select Live Network" (turns it off); the action asks for a restart.
        static readonly Regex StatusLabel = new(@"^\s*test\s*mode\s*enabled\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex ToTestRow = new(@"^\s*select\s+test\s*mode\s+network\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex ToLiveRow = new(@"^\s*select\s+live\s+network\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex ConfirmLabel = new(@"^\s*(ok|okay|restart|restart app|enable|disable|yes|continue|confirm|got it)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>True when the activity belongs to MAX's debugger (or any AppLovin screen opened by it).</summary>
        public static bool IsDebuggerActivity(TopActivity? top) =>
            top != null && top.ClassName.StartsWith("com.applovin.", StringComparison.Ordinal);

        static string Label(UiNode n) => (n.Text + " " + n.Description).Trim();

        static bool IsSwitch(UiNode n) =>
            n.ClassName.Contains("Switch", StringComparison.Ordinal) || n.ClassName.Contains("CheckBox", StringComparison.Ordinal)
                                                                    || n.ClassName.Contains("ToggleButton", StringComparison.Ordinal);

        /// <summary>The switch on the row labelled "Test Mode" ("Enable Test Mode"...), with its state; null when not on screen.</summary>
        public static UiNode? FindTestModeSwitch(IReadOnlyList<UiNode> nodes)
        {
            UiNode? best = null;
            var bestDistance = int.MaxValue;
            foreach (var label in nodes)
            {
                if (!TestModeLabel.IsMatch(Label(label)) || IsSwitch(label))
                    continue;
                foreach (var sw in nodes)
                {
                    if (!IsSwitch(sw) || !sw.Visible || sw.Bounds.IsEmpty)
                        continue;
                    var distance = Math.Abs(sw.Bounds.CenterY - label.Bounds.CenterY);
                    if (distance <= Math.Max(label.Bounds.Height, sw.Bounds.Height) * 2 && distance < bestDistance)
                    {
                        best = sw;
                        bestDistance = distance;
                    }
                }
            }
            return best;
        }

        /// <summary>MAX 13+: the value of the "Test Mode Enabled" row; null when the row is not on screen.</summary>
        public static bool? FindTestModeStatus(IReadOnlyList<UiNode> nodes)
        {
            var label = nodes.FirstOrDefault(n => n.Visible && !n.Bounds.IsEmpty && StatusLabel.IsMatch(Label(n)));
            var value = label == null ? null : SameRow(nodes, label, n => bool.TryParse(n.Text.Trim(), out _));
            return value != null ? bool.Parse(value.Text.Trim()) : null;
        }

        /// <summary>
        /// MAX 13+: the "Enable" action that switches to test mode (<paramref name="toTestMode"/>) or back to live networks;
        /// null when that row or its action is not on screen.
        /// </summary>
        public static UiNode? FindNetworkAction(IReadOnlyList<UiNode> nodes, bool toTestMode)
        {
            var row = toTestMode ? ToTestRow : ToLiveRow;
            var label = nodes.FirstOrDefault(n => n.Visible && !n.Bounds.IsEmpty && row.IsMatch(Label(n)));
            return label == null ? null : SameRow(nodes, label, n => Label(n).Equals("enable", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The node on the same row as <paramref name="label"/>, to its right, that matches.</summary>
        static UiNode? SameRow(IReadOnlyList<UiNode> nodes, UiNode label, Func<UiNode, bool> match)
        {
            UiNode? best = null;
            var bestDistance = int.MaxValue;
            foreach (var n in nodes)
            {
                if (ReferenceEquals(n, label) || !n.Visible || n.Bounds.IsEmpty || n.Bounds.Left < label.Bounds.Left || !match(n))
                    continue;
                var distance = Math.Abs(n.Bounds.CenterY - label.Bounds.CenterY);
                if (distance <= Math.Max(label.Bounds.Height, n.Bounds.Height) / 2 && distance < bestDistance)
                {
                    best = n;
                    bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>The entry that leads to the test mode screen (a row whose text mentions test mode, not a switch).</summary>
        public static UiNode? FindTestModeEntry(IReadOnlyList<UiNode> nodes)
        {
            UiNode? best = null;
            foreach (var n in nodes)
            {
                if (!n.Visible || n.Bounds.IsEmpty || IsSwitch(n) || !TestModeLabel.IsMatch(Label(n))
                    || StatusLabel.IsMatch(Label(n)) || ToTestRow.IsMatch(Label(n)))
                    continue;
                if (best == null || (n.Clickable && !best.Clickable))
                    best = n;
            }
            return best;
        }

        /// <summary>A confirmation button of a dialog shown after the switch is flipped ("Restart", "OK").</summary>
        public static UiNode? FindConfirm(IReadOnlyList<UiNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.Visible && !n.Bounds.IsEmpty && ConfirmLabel.IsMatch(Label(n)))
                    return n;
            }
            return null;
        }
    }
}
