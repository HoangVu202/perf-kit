using PerfKit.Cli.Ads;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class AdCloserTests
    {
        const string App = "puzzle.yarn.fever.unravel.puzzle";

        // ---- parsing ------------------------------------------------------------------------------------------------

        [Fact]
        public void ParsesResumedActivityOnOldAndNewAndroid()
        {
            var api28 = "    mResumedActivity: ActivityRecord{a046501 u0 com.ldmnq.launcher3/com.android.launcher3.Launcher t2}";
            Assert.Equal(new TopActivity("com.ldmnq.launcher3", "com.android.launcher3.Launcher"), AndroidUi.ParseResumedActivity(api28));

            var api33 = "  topResumedActivity=ActivityRecord{7d1 u0 " + App + "/com.applovin.adview.AppLovinFullscreenActivity t41}";
            Assert.Equal("com.applovin.adview.AppLovinFullscreenActivity", AndroidUi.ParseResumedActivity(api33)!.ClassName);

            var relative = "mResumedActivity: ActivityRecord{1 u0 com.x.game/.MainActivity t3}";
            Assert.Equal("com.x.game.MainActivity", AndroidUi.ParseResumedActivity(relative)!.ClassName);

            Assert.Null(AndroidUi.ParseResumedActivity("nothing here"));
        }

        [Fact]
        public void OverrideScreenSizeWins()
        {
            Assert.Equal((720, 1280), AndroidUi.ParseWmSize("Physical size: 1080x1920\nOverride size: 720x1280\n"));
            Assert.Equal((1080, 1920), AndroidUi.ParseWmSize("Physical size: 1080x1920\r\n"));
        }

        const string AdDump = """
            UI hierchary dumped to: /sdcard/perfkit_ui.xml
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node index="0" text="" resource-id="" class="android.widget.FrameLayout" package="p" content-desc="" clickable="false" enabled="true" bounds="[0,0][1080,1920]">
              <node index="0" text="" resource-id="p:id/applovin_ad_view" class="android.webkit.WebView" content-desc="" clickable="true" enabled="true" bounds="[0,0][1080,1920]" />
              <node index="1" text="" resource-id="" class="android.widget.ImageView" content-desc="AdChoices" clickable="true" enabled="true" bounds="[1000,20][1060,80]" />
              <node index="2" text="Install" resource-id="p:id/cta" class="android.widget.Button" content-desc="" clickable="true" enabled="true" bounds="[200,1700][880,1820]" />
              <node index="3" text="" resource-id="" class="android.widget.ImageButton" content-desc="Close ad" clickable="true" enabled="true" bounds="[20,20][110,110]" />
            </node></hierarchy>
            """;

        [Fact]
        public void PicksTheCloseControlNotTheInstallOrAdChoices()
        {
            var nodes = AndroidUi.ParseUiAutomator(AdDump);
            Assert.Equal(5, nodes.Count);
            var c = CloseButtonFinder.Find(nodes, 1080, 1920, allowCornerGuess: true);
            Assert.NotNull(c);
            Assert.Equal((65, 65), (c!.X, c.Y));
            Assert.Contains("Close ad", c.Reason);
        }

        [Fact]
        public void GlyphAndIdsCount_UnlabelledCornerOnlyWhenAllowed()
        {
            var glyph = new UiNode("android.widget.TextView", "×", "", "", true, true, true, new UiRect(980, 30, 1050, 100));
            Assert.NotNull(CloseButtonFinder.Find(new[] { glyph }, 1080, 1920, false));

            var byId = new UiNode("android.widget.ImageView", "", "", "com.x:id/iv_close_btn", false, true, true, new UiRect(500, 900, 560, 960));
            Assert.Equal("id iv_close_btn", CloseButtonFinder.Find(new[] { byId }, 1080, 1920, false)!.Reason);

            var corner = new UiNode("android.widget.ImageView", "", "", "", true, true, true, new UiRect(990, 30, 1060, 100));
            Assert.Null(CloseButtonFinder.Find(new[] { corner }, 1080, 1920, false));
            Assert.Equal(CloseButtonFinder.CornerGuessScore + 2 + 3 + 1, CloseButtonFinder.Find(new[] { corner }, 1080, 1920, true)!.Score);

            // Recently tapped positions are skipped.
            Assert.Null(CloseButtonFinder.Find(new[] { glyph }, 1080, 1920, false, new HashSet<(int, int)> { (1015, 65) }));
        }

        [Fact]
        public void ViewHierarchyPositionsAreMadeAbsolute()
        {
            const string top = """
                TASK puzzle.yarn.fever.unravel.puzzle id=41
                  ACTIVITY puzzle.yarn.fever.unravel.puzzle/com.mbridge.msdk.reward.player.MBRewardVideoActivity 1 pid=123
                    View Hierarchy:
                      DecorView@f0d4d00[MBRewardVideoActivity]
                        android.widget.LinearLayout{70748da V.E...... ........ 0,0-1080,1920}
                          android.widget.FrameLayout{2bd3bfc V.E...... ........ 0,100-1080,1920 #1020002 android:id/content}
                            android.view.TextureView{1 V.ED..... ........ 0,0-1080,1820}
                            android.widget.ImageView{2 VFED..C.. ........ 960,40-1040,120 #7f0a0123 app:id/mbridge_iv_close}
                            android.widget.ImageView{3 G.ED..C.. ........ 20,40-100,120 #7f0a0124 app:id/mbridge_iv_skip}
                    Looper (main, tid 1) {1}
                """;
            var nodes = AndroidUi.ParseViewHierarchy(top);
            Assert.Equal(5, nodes.Count);
            var close = nodes.Single(n => n.ResourceId.EndsWith("mbridge_iv_close"));
            Assert.Equal(new UiRect(960, 140, 1040, 220), close.Bounds);
            Assert.True(close.Clickable);
            Assert.False(nodes.Single(n => n.ResourceId.EndsWith("mbridge_iv_skip")).Visible);

            var c = CloseButtonFinder.Find(nodes, 1080, 1920, false);
            Assert.Equal((1000, 180), (c!.X, c.Y));
        }

        [Fact]
        public void ClassifiesActivities()
        {
            Assert.Equal(ForegroundKind.App, AdClassifier.Classify(new TopActivity(App, "com.unity3d.player.UnityPlayerActivity"), App));
            Assert.Equal(ForegroundKind.Ad, AdClassifier.Classify(new TopActivity(App, "com.google.android.gms.ads.AdActivity"), App));
            Assert.Equal(ForegroundKind.Ad, AdClassifier.Classify(new TopActivity(App, "com.unity3d.services.ads.adunit.AdUnitActivity"), App));
            Assert.Equal(ForegroundKind.AppSdk, AdClassifier.Classify(new TopActivity(App, "com.android.billingclient.api.ProxyBillingActivity"), App));
            Assert.Equal(ForegroundKind.OtherApp, AdClassifier.Classify(new TopActivity("com.android.vending", "com.google.android.finsky.activities.MainActivity"), App));
            Assert.Equal(ForegroundKind.Unknown, AdClassifier.Classify(null, App));
        }

        // ---- watcher --------------------------------------------------------------------------------------------------

        sealed class FakeDevice : IAdDevice
        {
            public TopActivity? Top;
            public List<UiNode> Ui = new();
            public readonly List<string> Actions = new();
            public Action<FakeDevice, int, int>? OnTap;
            public Action<FakeDevice>? OnBack;

            public TopActivity? TopActivity() => Top;
            public IReadOnlyList<UiNode> DumpUi(out string source) { source = "fake"; return Ui; }
            public (int Width, int Height) ScreenSize() => (1080, 1920);
            public void Tap(int x, int y) { Actions.Add($"tap {x},{y}"); OnTap?.Invoke(this, x, y); }
            public void Back() { Actions.Add("back"); OnBack?.Invoke(this); }
            public void BringAppToFront() { Actions.Add("front"); Top = new TopActivity(App, "com.unity3d.player.UnityPlayerActivity"); }
            public bool AppRunning() => true;
        }

        static (AdWatcher Watcher, List<string> Log, Func<double, double> Advance) Create(FakeDevice device, AdWatcherOptions? options = null)
        {
            var now = 0.0;
            var log = new List<string>();
            var watcher = new AdWatcher(device, App, options ?? new AdWatcherOptions(), () => now,
                (id, fields) => log.Add(id + (fields.TryGetValue("method", out var m) ? ":" + m : "")));
            return (watcher, log, seconds => now += seconds);
        }

        static readonly TopActivity Game = new(App, "com.unity3d.player.UnityPlayerActivity");
        static readonly TopActivity AppLovin = new(App, "com.applovin.adview.AppLovinFullscreenActivity");

        [Fact]
        public void TapsTheCloseButtonAfterTheMinimumWait()
        {
            var device = new FakeDevice { Top = Game };
            device.OnTap = (d, _, _) => d.Top = Game; // the X works
            var (watcher, log, advance) = Create(device);

            watcher.Tick();
            device.Top = AppLovin;
            device.Ui = AndroidUi.ParseUiAutomator(AdDump);
            watcher.Tick();
            advance(1);
            watcher.Tick();
            Assert.Empty(device.Actions); // still inside MinWait

            advance(3);
            watcher.Tick();
            Assert.Equal(new[] { "tap 65,65" }, device.Actions);
            watcher.Tick();
            Assert.DoesNotContain("ad.closed:tap_close", log); // waits ClosedAfter first
            advance(2);
            watcher.Tick();
            Assert.Equal(new[] { "ad.shown", "ad.tap", "ad.closed:tap_close" }, log);
            Assert.Equal((1, 1, 0), (watcher.AdsSeen, watcher.AdsClosed, watcher.AdsStuck));
        }

        [Fact]
        public void FallsBackToBackThenBlindCornerTaps()
        {
            var device = new FakeDevice { Top = AppLovin };
            var (watcher, log, advance) = Create(device, new AdWatcherOptions { RetryInterval = 1 });
            for (var t = 0; t < 90; t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.Equal(3, device.Actions.Count(a => a == "back"));
            Assert.Contains(device.Actions, a => a.StartsWith("tap ", StringComparison.Ordinal));
            Assert.Equal("back", device.Actions[0]);
            Assert.Contains("ad.blind_tap", log);
        }

        [Fact]
        public void BringsTheAppBackWhenAnAdOpenedTheStore()
        {
            var device = new FakeDevice { Top = AppLovin };
            var (watcher, log, advance) = Create(device);
            watcher.Tick();
            device.Top = new TopActivity("com.android.vending", "com.google.android.finsky.activities.MainActivity");
            watcher.Tick();
            advance(2);
            watcher.Tick();
            Assert.DoesNotContain("front", device.Actions);
            advance(4);
            watcher.Tick();
            Assert.Equal(new[] { "front" }, device.Actions);
            watcher.Tick();
            advance(2);
            watcher.Tick();
            Assert.Equal(new[] { "ad.shown", "ad.left_app", "ad.return_to_app", "ad.closed:return_to_app" }, log);
        }

        [Fact]
        public void AnAdThatComesBackIsNotCountedAsClosed()
        {
            var device = new FakeDevice { Top = AppLovin };
            var (watcher, log, advance) = Create(device);
            watcher.Tick();
            device.Top = Game; // brought back from the store...
            advance(1);
            watcher.Tick();
            device.Top = AppLovin; // ...but the ad activity resumes again
            advance(1);
            watcher.Tick();
            device.Top = Game;
            advance(1);
            watcher.Tick();
            advance(2);
            watcher.Tick();
            Assert.Equal(new[] { "ad.shown", "ad.closed:none" }, log);
            Assert.Equal((1, 1), (watcher.AdsSeen, watcher.AdsClosed));
        }

        // Captured from an AppLovin playable end card (realme, 1080x2400): the X is an unlabelled web element top-right, the
        // playable's logo and HUD top-left open the store.
        const string PlayableEndCard = """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node text="" resource-id="" class="android.widget.FrameLayout" clickable="false" enabled="true" bounds="[0,100][1080,2400]">
              <node text="" resource-id="" class="android.webkit.WebView" clickable="false" enabled="true" bounds="[0,100][1080,2400]">
                <node text="" resource-id="game/dom/world/hud/logo" class="android.view.View" clickable="false" enabled="true" bounds="[40,140][200,300]" />
                <node text="" resource-id="game/dom/world/hud/level" class="android.widget.TextView" clickable="false" enabled="true" bounds="[120,200][222,276]" />
                <node text="GET" resource-id="" class="android.widget.Button" clickable="true" enabled="true" bounds="[396,1474][684,1627]" />
                <node text="" resource-id="endcard" class="android.view.View" clickable="false" enabled="true" bounds="[0,100][1080,2400]">
                  <node text="" resource-id="" class="android.view.View" clickable="false" enabled="true" bounds="[942,136][1032,226]">
                    <node text="" resource-id="" class="android.widget.Image" clickable="false" enabled="true" bounds="[972,166][1002,196]" />
                  </node>
                  <node text="" resource-id="" class="android.view.View" clickable="false" enabled="true" bounds="[606,170][838,250]" />
                </node>
              </node>
            </node></hierarchy>
            """;

        [Fact]
        public void InsideAWebViewOnlyTheSquareTopRightViewIsGuessed()
        {
            var nodes = AndroidUi.ParseUiAutomator(PlayableEndCard);
            Assert.False(nodes[0].InWebView);
            Assert.False(nodes[1].InWebView); // the WebView itself
            Assert.True(nodes[2].InWebView);

            var c = CloseButtonFinder.Find(nodes, 1080, 2400, allowCornerGuess: true);
            Assert.NotNull(c);
            Assert.Equal((987, 181), (c!.X, c.Y));

            // Before the X exists, nothing on the left is tapped.
            var withoutX = nodes.Where(n => n.Bounds.Left < 900).ToList();
            Assert.Null(CloseButtonFinder.Find(withoutX, 1080, 2400, allowCornerGuess: true));
        }

        [Fact]
        public void PressesTheCtaToVisitTheStoreWhenThePlayableHasNoClose()
        {
            var playing = AndroidUi.ParseUiAutomator(PlayableEndCard).Where(n => n.Bounds.Left < 900).ToList(); // GET, no X
            var device = new FakeDevice { Top = AppLovin, Ui = playing };
            device.OnTap = (d, x, y) =>
            {
                if ((x, y) == (540, 1550))
                    d.Top = new TopActivity("com.android.vending", "com.android.vending.AssetBrowserActivity");
            };
            device.OnBack = d => { };
            var (watcher, log, advance) = Create(device, new AdWatcherOptions { RetryInterval = 1, AllowAdClicks = true });
            for (var t = 0; t <= 66; t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.Contains("ad.visit_store", log);
            Assert.DoesNotContain("ad.visit_store", RunWithoutClicks(playing));
            Assert.Contains("tap 540,1550", device.Actions); // the GET button
            Assert.DoesNotContain("ad.blind_tap", log);

            // Store → back to the ad, whose end card now has its X.
            for (var t = 0; t < 8 && !device.Actions.Contains("front"); t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.Contains("front", device.Actions);
            device.Top = AppLovin;
            device.Ui = AndroidUi.ParseUiAutomator(PlayableEndCard);
            device.OnTap = (d, x, y) => d.Top = Game;
            for (var t = 0; t < 6; t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.Contains("tap 987,181", device.Actions);
            Assert.Equal("ad.closed:tap_corner_view", log[^1]);
        }

        static List<string> RunWithoutClicks(List<UiNode> ui)
        {
            var device = new FakeDevice { Top = AppLovin, Ui = ui };
            var (watcher, log, advance) = Create(device, new AdWatcherOptions { RetryInterval = 1 });
            for (var t = 0; t <= 120; t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.DoesNotContain("tap 540,1550", device.Actions);
            return log;
        }

        [Fact]
        public void DryRunTouchesNothing()
        {
            var device = new FakeDevice { Top = AppLovin, Ui = AndroidUi.ParseUiAutomator(AdDump) };
            var (watcher, log, advance) = Create(device, new AdWatcherOptions { DryRun = true });
            for (var t = 0; t < 80; t++)
            {
                watcher.Tick();
                advance(1);
            }
            Assert.Empty(device.Actions);
            Assert.Contains("ad.tap", log);
        }
    }
}
