namespace PerfKit.Web;

/// <summary>The page the browser should be showing; shared by the "app" projection and the nav endpoints.</summary>
public sealed class NavState
{
    private volatile string current = "devices";
    public string Current { get => current; set => current = value; }
}
