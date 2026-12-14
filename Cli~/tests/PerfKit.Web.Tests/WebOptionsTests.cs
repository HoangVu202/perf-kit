using Xunit;

namespace PerfKit.Web.Tests;

public class WebOptionsTests
{
    [Fact]
    public void DefaultsArePort7720AndBrowser()
    {
        var o = WebOptions.Parse([]);
        Assert.Equal(new WebOptions(7720, false, null), o);
    }

    [Fact]
    public void ParsesAllFlags()
    {
        var o = WebOptions.Parse(["--port", "8000", "--no-browser", "--perf-data", "D"]);
        Assert.Equal(new WebOptions(8000, true, "D"), o);
    }

    [Fact]
    public void RejectsUnknownFlagAndBadPort()
    {
        Assert.Throws<ArgumentException>(() => WebOptions.Parse(["--foo"]));
        Assert.Throws<ArgumentException>(() => WebOptions.Parse(["--port", "80"]));
    }
}
