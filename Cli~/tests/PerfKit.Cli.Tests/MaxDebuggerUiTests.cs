using PerfKit.Cli.Ads;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class MaxDebuggerUiTests
    {
        // Shaped like the debugger's native list; texts as MAX labels them. Not a captured dump yet.
        const string Main = """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node text="" class="android.widget.ListView" clickable="false" enabled="true" bounds="[0,200][1080,2400]">
              <node text="Mediation Debugger" class="android.widget.TextView" clickable="false" enabled="true" bounds="[40,220][700,300]" />
              <node text="" class="android.widget.LinearLayout" clickable="true" enabled="true" bounds="[0,900][1080,1040]">
                <node text="Test Mode" class="android.widget.TextView" clickable="false" enabled="true" bounds="[40,930][400,1000]" />
                <node text="Disabled" class="android.widget.TextView" clickable="false" enabled="true" bounds="[800,930][1040,1000]" />
              </node>
            </node></hierarchy>
            """;

        const string TestModeScreen = """
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node text="" class="android.widget.FrameLayout" clickable="false" enabled="true" bounds="[0,0][1080,2400]">
              <node text="Enable Test Mode" class="android.widget.TextView" clickable="false" enabled="true" bounds="[40,400][700,470]" />
              <node text="" class="android.widget.Switch" checkable="true" checked="false" clickable="true" enabled="true" bounds="[900,395][1040,475]" />
              <node text="Show Ads" class="android.widget.TextView" clickable="false" enabled="true" bounds="[40,700][700,770]" />
              <node text="" class="android.widget.Switch" checkable="true" checked="true" clickable="true" enabled="true" bounds="[900,695][1040,775]" />
            </node></hierarchy>
            """;

        // MAX 13.6.4 (Android), ADS section of the debugger: texts and bounds from a real uiautomator dump.
        static string Max13(bool testMode) => $"""
            <?xml version='1.0' encoding='UTF-8' standalone='yes' ?><hierarchy rotation="0">
            <node text="" class="android.widget.ListView" clickable="false" enabled="true" bounds="[0,256][1080,2256]">
              <node text="ADS" class="android.widget.TextView" clickable="false" enabled="true" bounds="[0,1155][1080,1305]" />
              <node text="View Ad Units (20)" class="android.widget.TextView" clickable="false" enabled="true" bounds="[48,1349][417,1410]" />
              <node text="Select Live Network" class="android.widget.TextView" clickable="false" enabled="true" bounds="[48,1494][445,1555]" />
              {(testMode ? "<node text=\"Enable\" class=\"android.widget.TextView\" clickable=\"false\" enabled=\"true\" bounds=\"[445,1494][1032,1559]\" />" : "")}
              <node text="Select Test Mode Network" class="android.widget.TextView" clickable="false" enabled="true" bounds="[48,1643][576,1704]" />
              {(testMode ? "" : "<node text=\"Enable\" class=\"android.widget.TextView\" clickable=\"false\" enabled=\"true\" bounds=\"[576,1643][1032,1708]\" />")}
              <node text="Selective Init Ad Units (12)" class="android.widget.TextView" clickable="false" enabled="true" bounds="[48,1790][575,1851]" />
              <node text="Test Mode Enabled" class="android.widget.TextView" clickable="false" enabled="true" bounds="[48,1935][431,1996]" />
              <node text="{(testMode ? "true" : "false")}" class="android.widget.TextView" clickable="false" enabled="true" bounds="[431,1935][1032,2000]" />
            </node></hierarchy>
            """;

        [Fact]
        public void Max13ReadsTheStatusAndTheEnableActionForEachDirection()
        {
            var off = AndroidUi.ParseUiAutomator(Max13(false));
            Assert.False(MaxDebuggerUi.FindTestModeStatus(off));
            Assert.Equal(1675, MaxDebuggerUi.FindNetworkAction(off, toTestMode: true)!.Bounds.CenterY);
            Assert.Null(MaxDebuggerUi.FindNetworkAction(off, toTestMode: false));
            Assert.Null(MaxDebuggerUi.FindTestModeSwitch(off));
            Assert.Null(MaxDebuggerUi.FindTestModeEntry(off));

            var on = AndroidUi.ParseUiAutomator(Max13(true));
            Assert.True(MaxDebuggerUi.FindTestModeStatus(on));
            Assert.Equal(1526, MaxDebuggerUi.FindNetworkAction(on, toTestMode: false)!.Bounds.CenterY);
            Assert.Null(MaxDebuggerUi.FindNetworkAction(on, toTestMode: true));
        }

        [Fact]
        public void Max13StatusIsNullWhenTheRowIsNotOnScreen() =>
            Assert.Null(MaxDebuggerUi.FindTestModeStatus(AndroidUi.ParseUiAutomator(Main)));

        [Fact]
        public void FindsTheEntryOnTheMainScreenAndNoSwitch()
        {
            var nodes = AndroidUi.ParseUiAutomator(Main);
            Assert.Null(MaxDebuggerUi.FindTestModeSwitch(nodes));
            Assert.Equal("Test Mode", MaxDebuggerUi.FindTestModeEntry(nodes)!.Text);
        }

        [Fact]
        public void PicksTheSwitchOnTheTestModeRowWithItsState()
        {
            var nodes = AndroidUi.ParseUiAutomator(TestModeScreen);
            var sw = MaxDebuggerUi.FindTestModeSwitch(nodes);
            Assert.NotNull(sw);
            Assert.Equal(435, sw!.Bounds.CenterY);
            Assert.False(sw.Checked);
            Assert.True(nodes.Single(n => n.Bounds.Top == 695).Checked);
        }

        [Fact]
        public void RecognisesDebuggerActivitiesAndConfirmButtons()
        {
            Assert.True(MaxDebuggerUi.IsDebuggerActivity(new TopActivity("p", "com.applovin.mediation.MaxDebuggerActivity")));
            Assert.False(MaxDebuggerUi.IsDebuggerActivity(new TopActivity("p", "com.unity3d.player.UnityPlayerActivity")));
            var dialog = new[] { new UiNode("android.widget.Button", "Restart", "", "", true, true, true, new UiRect(600, 1300, 900, 1400)) };
            Assert.NotNull(MaxDebuggerUi.FindConfirm(dialog));
        }
    }
}
