using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PerfKit.Cli.Ads
{
    /// <summary>What the watcher needs from a device. <see cref="AdbAdDevice"/> in production, a fake in tests.</summary>
    public interface IAdDevice
    {
        TopActivity? TopActivity();
        /// <summary>uiautomator dump, or the dumpsys view hierarchy when uiautomator cannot get an idle state (video).</summary>
        IReadOnlyList<UiNode> DumpUi(out string source);
        (int Width, int Height) ScreenSize();
        void Tap(int x, int y);
        void Back();
        /// <summary>Brings the app's task back to the front (after an ad opened the store or a browser).</summary>
        void BringAppToFront();
        bool AppRunning();
    }

    public sealed class AdWatcherOptions
    {
        /// <summary>Seconds after the ad appears before the first close attempt (close buttons usually appear later anyway).</summary>
        public double MinWait = 3;
        /// <summary>Seconds after which small unlabelled views in a top corner are tried too.</summary>
        public double CornerGuessAfter = 20;
        /// <summary>Seconds after which BACK is sent (only while the ad is still on top). Rewarded ads: usually ignored before the video ends.</summary>
        public double BackAfter = 40;
        /// <summary>Seconds after which the ad's call-to-action is pressed to open the store and come back: some playables
        /// (AppLovin) only show their X after a click-through. Up to <see cref="MaxStoreVisits"/> times, 40 s apart.</summary>
        public double VisitStoreAfter = 65;
        public int MaxStoreVisits = 2;
        /// <summary>Allows <see cref="VisitStoreAfter"/>: pressing an ad's call-to-action is a click. Only on test ads (MAX test mode),
        /// never on live ads (invalid traffic).</summary>
        public bool AllowAdClicks;
        /// <summary>Seconds after which the top corners are tapped blindly.</summary>
        public double BlindTapAfter = 70;
        /// <summary>Seconds after which the ad is reported stuck (attempts continue, less often).</summary>
        public double GiveUpAfter = 150;
        /// <summary>Seconds another app (store, browser) may stay in front after an ad before the app is brought back.</summary>
        public double ReturnAfter = 5;
        /// <summary>Seconds between attempts on the same ad.</summary>
        public double RetryInterval = 2.5;
        /// <summary>Seconds the app must stay in front before the ad counts as closed (bringing the app back from the store
        /// can let the same ad activity resume a moment later).</summary>
        public double ClosedAfter = 2;
        /// <summary>Only detect and log, never touch the device.</summary>
        public bool DryRun;
        /// <summary>End the watch when the app has been gone for 10 s (launch --close-ads); otherwise wait for it to come back.</summary>
        public bool StopWhenAppExits;
    }

    /// <summary>
    /// Watches the foreground activity and closes full-screen ads like a tester would: the X/close/skip control first, then
    /// BACK, then blind taps in the top corners. Every step is logged; nothing here knows about the game.
    /// </summary>
    public sealed class AdWatcher
    {
        sealed class AdSession
        {
            public double Start;
            public string Activity = "";
            public double NextAttempt;
            public int Taps;
            public int Backs;
            public int BlindTaps;
            public int StoreVisits;
            public string LastMethod = "none";
            public bool ReportedStuck;
            public double LeftAppSince = -1;
            public double AppBackSince = -1;
            /// <summary>Tap position → time. A position is skipped for a while after a tap (a "Skip in 5" label only works later).</summary>
            public readonly Dictionary<(int, int), double> Tried = new();
            public HashSet<(int, int)> RecentlyTried(double now)
            {
                var set = new HashSet<(int, int)>();
                foreach (var kv in Tried)
                {
                    if (now - kv.Value < RetrySamePositionAfter)
                        set.Add(kv.Key);
                }
                return set;
            }
        }

        const double RetrySamePositionAfter = 8;

        readonly IAdDevice device;
        readonly string appPackage;
        readonly AdWatcherOptions options;
        readonly Func<double> clock;
        readonly Action<string, IReadOnlyDictionary<string, object?>> log;
        AdSession? ad;
        double appGoneSince = -1;
        bool appSeen;

        public int AdsSeen { get; private set; }
        public int AdsClosed { get; private set; }
        public int AdsStuck { get; private set; }
        /// <summary>Called when an ad has gone and the app is back (method, seconds), e.g. to send a mark to the session.</summary>
        public Action<string, string, double>? OnAdClosed;

        public AdWatcher(IAdDevice device, string appPackage, AdWatcherOptions options, Func<double> clock,
            Action<string, IReadOnlyDictionary<string, object?>> log)
        {
            this.device = device;
            this.appPackage = appPackage;
            this.options = options;
            this.clock = clock;
            this.log = log;
        }

        /// <summary>True while the app is (or may still be) running; false once it has been gone for 10 s.</summary>
        public bool Tick()
        {
            var now = clock();
            var top = device.TopActivity();
            var kind = AdClassifier.Classify(top, appPackage);

            switch (kind)
            {
                case ForegroundKind.App:
                case ForegroundKind.AppSdk:
                    appSeen = true;
                    appGoneSince = -1;
                    if (ad != null)
                    {
                        if (ad.AppBackSince < 0)
                            ad.AppBackSince = now;
                        ad.LeftAppSince = -1;
                        if (now - ad.AppBackSince >= options.ClosedAfter)
                            FinishAd(ad.AppBackSince);
                    }
                    return true;

                case ForegroundKind.Ad:
                    appSeen = true;
                    appGoneSince = -1;
                    HandleAd(now, top!);
                    return true;

                case ForegroundKind.OtherApp:
                    if (ad != null)
                    {
                        if (ad.LeftAppSince < 0)
                        {
                            ad.LeftAppSince = now;
                            Emit("ad.left_app", ("activity", top!.ToString()));
                        }
                        else if (now - ad.LeftAppSince >= options.ReturnAfter)
                        {
                            Emit("ad.return_to_app", ("from", top!.ToString()));
                            if (!options.DryRun)
                                device.BringAppToFront();
                            ad.LastMethod = "return_to_app";
                            ad.LeftAppSince = now; // retry after another ReturnAfter
                        }
                    }
                    return CheckAppAlive(now);

                default:
                    return CheckAppAlive(now);
            }
        }

        bool CheckAppAlive(double now)
        {
            if (!appSeen || !options.StopWhenAppExits)
                return true;
            if (device.AppRunning())
            {
                appGoneSince = -1;
                return true;
            }
            if (appGoneSince < 0)
                appGoneSince = now;
            return now - appGoneSince < 10;
        }

        void HandleAd(double now, TopActivity top)
        {
            if (ad == null || ad.Activity != top.ClassName)
            {
                if (ad != null)
                    FinishAd(ad.AppBackSince >= 0 ? ad.AppBackSince : now); // a different ad follows
                ad = new AdSession { Start = now, Activity = top.ClassName, NextAttempt = now + options.MinWait };
                AdsSeen++;
                Emit("ad.shown", ("activity", top.ToString()));
            }
            ad.LeftAppSince = -1;
            ad.AppBackSince = -1; // same ad again: it was not closed

            var elapsed = now - ad.Start;
            if (!ad.ReportedStuck && elapsed >= options.GiveUpAfter)
            {
                ad.ReportedStuck = true;
                AdsStuck++;
                Emit("ad.stuck", ("activity", ad.Activity), ("seconds", Round(elapsed)), ("taps", ad.Taps), ("backs", ad.Backs));
            }
            if (now < ad.NextAttempt)
                return;
            ad.NextAttempt = now + options.RetryInterval * (ad.ReportedStuck ? 4 : 1);

            // 1. A real close control.
            var nodes = device.DumpUi(out var source);
            var (width, height) = ScreenFor(nodes);
            var candidate = CloseButtonFinder.Find(nodes, width, height, elapsed >= options.CornerGuessAfter, ad.RecentlyTried(now));
            if (candidate != null)
            {
                ad.Tried[(candidate.X, candidate.Y)] = now;
                ad.Taps++;
                ad.LastMethod = candidate.Score >= CloseButtonFinder.KeywordScore ? "tap_close" : "tap_corner_view";
                Emit("ad.tap", ("x", candidate.X), ("y", candidate.Y), ("reason", candidate.Reason), ("score", candidate.Score),
                    ("ui", source), ("seconds", Round(elapsed)));
                if (!options.DryRun)
                    device.Tap(candidate.X, candidate.Y);
                return;
            }

            // 2. BACK, a few times, spaced out.
            if (elapsed >= options.BackAfter && ad.Backs < 3 && elapsed >= options.BackAfter + ad.Backs * 10)
            {
                ad.Backs++;
                ad.LastMethod = "back";
                Emit("ad.back", ("seconds", Round(elapsed)), ("ui", source), ("nodes", nodes.Count));
                if (!options.DryRun)
                    device.Back();
                return;
            }

            // 3. Click through to the store and come back (handled by the OtherApp branch): unlocks the X of some playables.
            if (options.AllowAdClicks && elapsed >= options.VisitStoreAfter && ad.StoreVisits < options.MaxStoreVisits
                && elapsed >= options.VisitStoreAfter + ad.StoreVisits * 40)
            {
                ad.StoreVisits++;
                ad.LastMethod = "visit_store";
                var (cx, cy, why) = CtaFinder.Find(nodes, width, height);
                Emit("ad.visit_store", ("x", cx), ("y", cy), ("reason", why), ("ui", source), ("seconds", Round(elapsed)));
                if (!options.DryRun)
                    device.Tap(cx, cy);
                return;
            }

            // 4. Blind taps in the top corners (where almost every close button lives), below the status bar.
            if (elapsed >= options.BlindTapAfter)
            {
                var inset = Math.Max(24, Math.Min(width, height) / 18);
                var contentTop = ContentTop(nodes, width);
                var points = new[] { (width - inset, contentTop + inset), (inset, contentTop + inset), (width - inset, contentTop + inset * 2), (inset, contentTop + inset * 2) };
                var (x, y) = points[ad.BlindTaps % points.Length];
                ad.BlindTaps++;
                ad.LastMethod = "blind_corner";
                Emit("ad.blind_tap", ("x", x), ("y", y), ("seconds", Round(elapsed)));
                if (!options.DryRun)
                    device.Tap(x, y);
            }
        }

        /// <summary>Top of the ad's full-width root view (below the status bar / cutout); 0 when unknown.</summary>
        static int ContentTop(IReadOnlyList<UiNode> nodes, int width)
        {
            var top = int.MaxValue;
            foreach (var n in nodes)
            {
                if (n.Bounds.Width >= width * 0.9 && n.Bounds.Top >= 0)
                    top = Math.Min(top, n.Bounds.Top);
            }
            return top == int.MaxValue ? 0 : top;
        }

        (int Width, int Height) ScreenFor(IReadOnlyList<UiNode> nodes)
        {
            var w = 0;
            var h = 0;
            foreach (var n in nodes)
            {
                w = Math.Max(w, n.Bounds.Right);
                h = Math.Max(h, n.Bounds.Bottom);
            }
            if (w > 0 && h > 0)
                return (w, h);
            return device.ScreenSize();
        }

        void FinishAd(double now)
        {
            var a = ad!;
            ad = null;
            var seconds = now - a.Start;
            AdsClosed++;
            Emit("ad.closed", ("activity", a.Activity), ("method", a.LastMethod), ("seconds", Round(seconds)), ("taps", a.Taps),
                ("backs", a.Backs), ("blind_taps", a.BlindTaps));
            OnAdClosed?.Invoke(a.Activity, a.LastMethod, seconds);
        }

        void Emit(string id, params (string Key, object? Value)[] fields)
        {
            var data = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (k, v) in fields)
                data[k] = v;
            log(id, data);
        }

        static double Round(double v) => Math.Round(v, 1);

        /// <summary>One JSON line: {"time":..., "id":"ad.shown", ...fields}.</summary>
        public static string ToJsonLine(DateTimeOffset time, string id, IReadOnlyDictionary<string, object?> fields)
        {
            var obj = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["time"] = time.ToString("O", CultureInfo.InvariantCulture),
                ["id"] = id,
            };
            foreach (var kv in fields)
                obj[kv.Key] = kv.Value;
            return JsonSerializer.Serialize(obj);
        }

        /// <summary>Human line for the console.</summary>
        public static string Describe(string id, IReadOnlyDictionary<string, object?> fields)
        {
            var sb = new StringBuilder(id);
            foreach (var kv in fields)
                sb.Append(' ').Append(kv.Key).Append('=').Append(Convert.ToString(kv.Value, CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
