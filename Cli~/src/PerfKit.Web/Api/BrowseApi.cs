namespace PerfKit.Web;

/// <summary>
/// Folder browser for the path pickers. Lists names only and never reads file contents. GET, side-effect free.
/// </summary>
public static class BrowseApi
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/browse", (string? path, string? files) =>
        {
            try
            {
                return Results.Json(string.IsNullOrEmpty(path) ? Roots() : List(path, files));
            }
            catch (BrowseRejectedException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException
                                           or ArgumentException or NotSupportedException)
            {
                return Results.Json(new { error = "Không đọc được thư mục: " + ex.Message }, statusCode: StatusCodes.Status400BadRequest);
            }
        });
    }

    /// <summary>The starting point: the user's home plus the drive roots. Entries here are full paths so they can be opened.</summary>
    private static object Roots()
    {
        var dirs = new List<string>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home)) dirs.Add(home);
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.IsReady) dirs.Add(d.Name); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return new { path = "", parent = (string?)null, dirs, files = Array.Empty<string>() };
    }

    private const string NotLocalMessage = "Chỉ hỗ trợ đường dẫn cục bộ tuyệt đối (không hỗ trợ đường dẫn mạng).";

    private sealed class BrowseRejectedException(string message) : Exception(message);

    private static bool IsSep(char c) => c is '\\' or '/';

    /// <summary>
    /// Pure string check (no IO). Windows: only a drive letter plus a separator ("C:\" or "C:/"), so UNC, \\?\, \??\,
    /// "C:foo" and "\foo" are refused whichever separators are mixed. Elsewhere: a leading "/" not followed by a separator.
    /// </summary>
    internal static bool IsLocalAbsolute(string path)
    {
        if (path.Contains('\0')) return false;
        if (OperatingSystem.IsWindows())
            return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && IsSep(path[2]);
        return path.Length >= 1 && path[0] == '/' && !(path.Length >= 2 && IsSep(path[1]));
    }

    /// <param name="files">null = folders only; "snap" = also *.snap and meta.json; "all" = also every file.</param>
    private static object List(string path, string? files)
    {
        // Checked before any IO: UNC/device/NT paths would touch the network, relative ones depend on cwd/drive state.
        if (!IsLocalAbsolute(path)) throw new BrowseRejectedException(NotLocalMessage);
        var full = Path.GetFullPath(path);
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Thư mục không tồn tại: " + full);
        var dirs = Directory.EnumerateDirectories(full).Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).Cast<string>()
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var names = new List<string>();
        if (files is "snap" or "all")
            names = Directory.EnumerateFiles(full).Select(Path.GetFileName).Cast<string>()
                .Where(n => files == "all"
                            || n.Equals("meta.json", StringComparison.OrdinalIgnoreCase)
                            || n.EndsWith(".snap", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        // A drive root's parent is the roots listing (empty path).
        var parent = Directory.GetParent(full)?.FullName ?? "";
        return new { path = full, parent, dirs, files = names };
    }
}
