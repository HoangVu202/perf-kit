namespace PerfKit.App.ViewModels;

/// <summary>Shared hand-off from the Sessions page to the Compare page (Task 19 consumes it).</summary>
public sealed class ComparePair
{
    public string? BaselineDir { get; private set; }
    public string? CurrentDir { get; private set; }
    public bool HasPair => BaselineDir != null && CurrentDir != null;
    public event Action? Changed;

    public void Set(string baselineDir, string currentDir)
    {
        BaselineDir = baselineDir;
        CurrentDir = currentDir;
        Changed?.Invoke();
    }
}
