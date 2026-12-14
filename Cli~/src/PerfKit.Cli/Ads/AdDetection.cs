using System.Text.RegularExpressions;

namespace PerfKit.Cli.Ads
{
    public enum ForegroundKind
    {
        /// <summary>Nothing readable (screen off, dumpsys failed).</summary>
        Unknown,
        /// <summary>The game's own activity (Unity player or any non-SDK activity of the package).</summary>
        App,
        /// <summary>A full-screen ad activity of a known ad SDK, inside the app's task.</summary>
        Ad,
        /// <summary>A non-ad SDK screen inside the app (billing, sign-in, permission): never touched.</summary>
        AppSdk,
        /// <summary>Another app is in front (Play Store or a browser opened by an ad, the launcher…).</summary>
        OtherApp,
    }

    /// <summary>Game-independent: an ad is an activity of an ad SDK, recognised by its class name.</summary>
    public static class AdClassifier
    {
        /// <summary>Activity class prefixes of ad SDKs (mediation networks and their adapters).</summary>
        public static readonly string[] AdActivityPrefixes =
        {
            "com.applovin.", "com.google.android.gms.ads.", "com.unity3d.services.ads.", "com.unity3d.ads.",
            "com.ironsource.", "com.ironsrc.", "com.vungle.", "com.liftoff.", "com.mbridge.", "com.mintegral.",
            "com.bytedance.sdk.", "com.pangle.", "com.facebook.ads.", "com.inmobi.", "com.fyber.", "com.inneractive.",
            "com.chartboost.", "com.moloco.", "sg.bigo.ads.", "com.bigossp.", "com.yandex.mobile.ads.",
            "com.amazon.device.ads.", "com.amazon.aps.", "com.smaato.", "net.pubnative.", "com.verve.", "com.mobilefuse.",
            "com.digitalturbine.", "com.adcolony.", "com.tapjoy.", "io.bidmachine.", "com.my.target.", "com.startapp.",
            "com.hyprmx.", "com.ogury.", "com.five_corp.", "com.kidoz.", "io.odeeo.", "com.mobvista.",
        };

        /// <summary>SDK screens that belong to a user flow and must not be closed.</summary>
        public static readonly string[] AppSdkPrefixes =
        {
            "com.android.billingclient.", "com.google.android.gms.auth.", "com.google.android.gms.signin.",
            "com.google.android.gms.common.api.", "com.google.android.play.core.", "com.facebook.FacebookActivity",
            "com.facebook.CustomTab", "com.google.firebase.auth.", "com.android.permissioncontroller.",
        };

        public static ForegroundKind Classify(TopActivity? top, string appPackage)
        {
            if (top == null)
                return ForegroundKind.Unknown;
            if (StartsWithAny(top.ClassName, AdActivityPrefixes))
                return top.Package == appPackage ? ForegroundKind.Ad : ForegroundKind.OtherApp;
            if (top.Package != appPackage)
                return ForegroundKind.OtherApp;
            return StartsWithAny(top.ClassName, AppSdkPrefixes) ? ForegroundKind.AppSdk : ForegroundKind.App;
        }

        static bool StartsWithAny(string value, string[] prefixes)
        {
            foreach (var p in prefixes)
            {
                if (value.StartsWith(p, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }

    public sealed record CloseCandidate(UiNode Node, int Score, string Reason)
    {
        public int X => Node.Bounds.CenterX;
        public int Y => Node.Bounds.CenterY;
    }

    /// <summary>Finds the view a person would press to close an ad: an "X"/close/skip control, preferably small and in a top corner.</summary>
    public static class CloseButtonFinder
    {
        static readonly Regex IdWords = new(@"(^|[/_.\-])(close|closed|skip|dismiss|exit|cancel|x)([_.\-]|btn|button|view|icon|image|$)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex LabelWords = new(
            @"\b(close|skip|dismiss|no thanks)\b|đóng|bỏ qua|关闭|跳过|閉じる|닫기|cerrar|fermer|schließen|fechar|chiudi|tutup|ปิด|закрыть|пропустить",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly HashSet<string> CrossGlyphs = new(StringComparer.OrdinalIgnoreCase) { "x", "×", "✕", "✖", "╳", "⨯", "ⓧ" };
        static readonly Regex Negative = new(
            @"install|download|open|learn|visit|get it|play now|shop|buy|more info|privacy|adchoices|ad choices|\binfo\b|cài|tải|mute|sound|volume|replay|cta" +
            // browser chrome (an ad click can open an in-app browser or a custom tab): tab switcher, menu
            @"|switch|\btabs?\b|chuyển|thẻ|menu|more options|tùy chọn",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public const int KeywordScore = 10;
        public const int CornerGuessScore = 4;

        /// <param name="screen">Width/height in the orientation of the dump (largest node bounds when unknown).</param>
        /// <param name="allowCornerGuess">Also accept small unlabelled tappable views in a top corner.</param>
        /// <param name="exclude">Centres already tapped for this ad (tapping them again did nothing).</param>
        public static CloseCandidate? Find(IReadOnlyList<UiNode> nodes, int screenWidth, int screenHeight, bool allowCornerGuess,
            ISet<(int, int)>? exclude = null)
        {
            if (nodes.Count == 0)
                return null;
            if (screenWidth <= 0 || screenHeight <= 0)
            {
                foreach (var n in nodes)
                {
                    screenWidth = Math.Max(screenWidth, n.Bounds.Right);
                    screenHeight = Math.Max(screenHeight, n.Bounds.Bottom);
                }
            }
            var shortSide = Math.Min(screenWidth, screenHeight);

            CloseCandidate? best = null;
            foreach (var node in nodes)
            {
                var b = node.Bounds;
                if (!node.Visible || !node.Enabled || b.IsEmpty || b.Width < 8 || b.Height < 8)
                    continue;
                if (b.CenterX < 0 || b.CenterY < 0 || b.CenterX > screenWidth || b.CenterY > screenHeight)
                    continue;
                if (exclude != null && exclude.Contains((b.CenterX, b.CenterY)))
                    continue;

                var id = node.ResourceId;
                var idName = id.Contains('/') ? id[(id.LastIndexOf('/') + 1)..] : id;
                var label = (node.Text + " " + node.Description).Trim();
                if (Negative.IsMatch(label) || Negative.IsMatch(idName))
                    continue;

                var small = b.Width <= shortSide * 0.22 && b.Height <= shortSide * 0.22;
                var top = b.CenterY < screenHeight * 0.2;
                var right = b.CenterX > screenWidth * 0.75;
                var corner = top && (b.CenterX < screenWidth * 0.25 || right);
                // Inside a playable/HTML ad the top-left holds logos and HUD that open the store; HTML end cards put their
                // unlabelled X top-right, as a square.
                var guessable = node.InWebView ? corner && right && b.Width * 10 >= b.Height * 6 && b.Height * 10 >= b.Width * 6 : corner;

                var score = 0;
                string reason;
                if (CrossGlyphs.Contains(node.Text.Trim()) || CrossGlyphs.Contains(node.Description.Trim()))
                {
                    score = KeywordScore + 2;
                    reason = "glyph '" + (node.Text.Trim().Length > 0 ? node.Text.Trim() : node.Description.Trim()) + "'";
                }
                else if (label.Length > 0 && LabelWords.IsMatch(label))
                {
                    score = KeywordScore;
                    reason = "label '" + Truncate(label) + "'";
                }
                else if (idName.Length > 0 && IdWords.IsMatch(idName))
                {
                    score = KeywordScore;
                    reason = "id " + idName;
                }
                else if (allowCornerGuess && guessable && small && label.Length <= 1)
                {
                    score = CornerGuessScore;
                    reason = "corner " + ShortClass(node.ClassName);
                }
                else
                {
                    continue;
                }

                if (small) score += 2;
                else if (b.Width > screenWidth * 0.6) score -= 4;
                if (corner) score += 3;
                else if (top) score += 1;
                if (node.Clickable) score += 1;

                if (best == null || score > best.Score
                    || (score == best.Score && b.Width * b.Height < best.Node.Bounds.Width * best.Node.Bounds.Height))
                    best = new CloseCandidate(node, score, reason);
            }
            return best != null && best.Score >= CornerGuessScore ? best : null;
        }

        internal static string Truncate(string s) => s.Length <= 30 ? s : s[..30] + "…";
        static string ShortClass(string cls) => cls.Contains('.') ? cls[(cls.LastIndexOf('.') + 1)..] : cls;
    }

    /// <summary>
    /// Some playable ads (AppLovin) only show their X after a click-through: the store opens, the user comes back, the end
    /// card has a close button. This finds what a person would press to get there: the call-to-action, else the middle of
    /// the playable (playables open the store after a few taps).
    /// </summary>
    public static class CtaFinder
    {
        static readonly Regex Words = new(
            @"\b(install|get|download|play now|play|open|try now|continue)\b|cài đặt|tải|chơi ngay|mở",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex NotCta = new(@"privacy|adchoices|ad choices|interested|close|skip", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static (int X, int Y, string Reason) Find(IReadOnlyList<UiNode> nodes, int screenWidth, int screenHeight)
        {
            UiNode? best = null;
            foreach (var node in nodes)
            {
                var b = node.Bounds;
                var label = (node.Text + " " + node.Description).Trim();
                if (!node.Visible || !node.Enabled || b.IsEmpty || label.Length == 0 || label.Length > 30)
                    continue;
                if (b.Width > screenWidth * 0.9 || b.CenterY > screenHeight || b.CenterX > screenWidth || NotCta.IsMatch(label) || !Words.IsMatch(label))
                    continue;
                if (best == null || (node.Clickable && !best.Clickable))
                    best = node;
            }
            if (best != null)
                return (best.Bounds.CenterX, best.Bounds.CenterY, "cta '" + CloseButtonFinder.Truncate((best.Text + " " + best.Description).Trim()) + "'");
            return (screenWidth / 2, screenHeight * 6 / 10, "playable centre");
        }
    }
}
