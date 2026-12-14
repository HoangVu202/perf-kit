using System.Diagnostics;

namespace PerfKit.App.Services;

/// <summary>Opens a file or folder with the OS default handler.</summary>
public static class ShellOpen
{
    public static ProcessStartInfo BuildStartInfo(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            var psi = new ProcessStartInfo("open") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            return psi;
        }
        if (OperatingSystem.IsWindows())
            return new ProcessStartInfo(path) { UseShellExecute = true };
        var linux = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
        linux.ArgumentList.Add(path);
        return linux;
    }

    public static void Open(string path)
    {
        using var _ = Process.Start(BuildStartInfo(path));
    }
}
