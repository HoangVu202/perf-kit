using PerfKit.Cli.Agent;
using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ClaudeDesktopAndReconnectTests
    {
        static ClaudePlan Plan(string dir, string? system) =>
            new(AnalysisKind.Session, dir, null, @"C:\repo game", true, "Phân tích session này", "claude.md", Array.Empty<string>(), system);

        [Fact]
        public void BuildUrl_UsesDocumentedRouteAndEncodesBothValues()
        {
            var url = ClaudeDesktop.BuildUrl(@"C:\repo game", "Đọc file a&b");
            Assert.StartsWith("claude://code/new?q=", url);
            Assert.Contains("&folder=C%3A%5Crepo%20game", url);
            Assert.DoesNotContain("a&b", url); // the & inside the prompt is escaped, never a new parameter
            Assert.Equal("Đọc file a&b", Uri.UnescapeDataString(url["claude://code/new?q=".Length..url.IndexOf("&folder=", StringComparison.Ordinal)]));
        }

        [Fact]
        public void Prepare_WritesSkillThenPromptToTheSessionFolder_AndKeepsTheLinkShort()
        {
            var dir = Directory.CreateTempSubdirectory("perfkit-desktop").FullName;
            try
            {
                var longSkill = new string('x', 40_000);
                var url = ClaudeDesktop.Prepare(Plan(dir, longSkill));
                var text = File.ReadAllText(Path.Combine(dir, ClaudeDesktop.PromptFile));
                Assert.True(text.IndexOf(longSkill, StringComparison.Ordinal) < text.IndexOf("Phân tích session này", StringComparison.Ordinal));
                Assert.True(url.Length < 2000, "the link carries only a pointer to the prompt file");
                Assert.Contains(Uri.EscapeDataString(ClaudeDesktop.PromptFile), url);

                Assert.Equal("Phân tích session này\n", ClaudeDesktop.PromptFileText(Plan(dir, null)));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Theory]
        [InlineData("192.168.1.5:5555", WifiFailure.Refused, "khởi động lại")]
        [InlineData("192.168.1.5:37123", WifiFailure.Refused, "Gỡ lỗi không dây đã tắt")]
        [InlineData("192.168.1.5:5555", WifiFailure.Unreachable, "đổi IP")]
        [InlineData("192.168.1.5:5555", WifiFailure.Unauthorized, "Cho phép")]
        public void ReconnectHint_SaysWhatToDoNext(string endpoint, WifiFailure failure, string expected) =>
            Assert.Contains(expected, AdbWifi.ReconnectHint(endpoint, failure));
    }
}
