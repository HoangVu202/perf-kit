using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PerfKit.Web;

/// <summary>What the native picker selects. <see cref="Filter"/>: null = any file, "snap" = *.snap / meta.json, "exe" = programs.</summary>
public sealed record PickRequest(string Kind, string? Title, string? Start, string? Filter);

/// <summary>
/// Opens the operating system's own folder / file dialog on this machine (the server and the browser run on the same
/// machine: the server only listens on loopback). Windows: the shell's IFileOpenDialog on an STA thread, owned by the
/// foreground window (the browser) so it opens on top. macOS: osascript "choose folder / choose file". Other systems:
/// not supported, and the page falls back to its own folder browser.
/// </summary>
public static class NativePicker
{
    /// <summary>Thrown when the native dialog cannot be shown; the caller answers 501 so the page uses its own picker.</summary>
    public sealed class UnsupportedException(string message) : Exception(message);

    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>
    /// POST /api/pick {kind: "folder"|"file", title?, start?, filter?: "snap"|"exe"} →
    /// 200 {path} (path null = cancelled) · 409 a dialog is already open · 501 no native dialog (use the page's picker).
    /// The request stays open until the user closes the dialog.
    /// </summary>
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/pick", async (PickRequest? req, CancellationToken ct) =>
        {
            if (req is null || req.Kind is not ("folder" or "file"))
                return Results.Json(new { error = "kind phải là \"folder\" hoặc \"file\"." }, statusCode: StatusCodes.Status400BadRequest);
            if (!IsSupported)
                return Results.Json(new { error = "Hệ điều hành này không có hộp chọn tích hợp." }, statusCode: StatusCodes.Status501NotImplemented);
            if (!await OneAtATime.WaitAsync(0, ct))
                return Results.Json(new { error = "Hộp chọn đang mở — chọn xong hoặc đóng nó trước." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                return Results.Json(new { path = await PickAsync(req, ct) });
            }
            catch (UnsupportedException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status501NotImplemented);
            }
            finally
            {
                OneAtATime.Release();
            }
        });
    }

    /// <summary>Shows the dialog and waits for the user. Returns the chosen full path, or null when cancelled.</summary>
    public static Task<string?> PickAsync(PickRequest req, CancellationToken ct)
    {
        var folder = req.Kind == "folder";
        var title = string.IsNullOrWhiteSpace(req.Title) ? (folder ? "Chọn thư mục" : "Chọn file") : req.Title.Trim();
        var start = ExistingFolder(req.Start);
        if (OperatingSystem.IsWindows()) return Windows.PickAsync(folder, title, start, req.Filter);
        if (OperatingSystem.IsMacOS()) return Mac.PickAsync(folder, title, start, req.Filter, ct);
        throw new UnsupportedException("Hệ điều hành này không có hộp chọn tích hợp.");
    }

    /// <summary>The folder to open first: the start path itself, or the folder of a start file. Null when neither exists.</summary>
    internal static string? ExistingFolder(string? start)
    {
        if (string.IsNullOrWhiteSpace(start)) return null;
        try
        {
            var full = Path.GetFullPath(start.Trim());
            if (Directory.Exists(full)) return full;
            var dir = Path.GetDirectoryName(full);
            return dir != null && Directory.Exists(dir) ? dir : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                       or System.Security.SecurityException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static class Windows
    {
        private const uint FosNoChangeDir = 0x8, FosPickFolders = 0x20, FosForceFileSystem = 0x40,
            FosPathMustExist = 0x800, FosFileMustExist = 0x1000;
        private const uint SigdnFileSysPath = 0x80058000;
        private const int ErrorCancelled = unchecked((int)0x800704C7);

        public static Task<string?> PickAsync(bool folder, string title, string? start, string? filter)
        {
            var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner = GetForegroundWindow();
            var thread = new Thread(() =>
            {
                try { tcs.TrySetResult(Show(folder, title, start, filter, owner)); }
                catch (Exception ex) { tcs.TrySetException(new UnsupportedException("Không mở được hộp chọn của Windows: " + ex.Message)); }
            }) { IsBackground = true, Name = "PerfKit native picker" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }

        private static string? Show(bool folder, string title, string? start, string? filter, IntPtr owner)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialogCom();
            try
            {
                dialog.GetOptions(out var options);
                options |= FosForceFileSystem | FosPathMustExist | FosNoChangeDir;
                options |= folder ? FosPickFolders : FosFileMustExist;
                dialog.SetOptions(options);
                dialog.SetTitle(title);
                if (!folder)
                {
                    var specs = filter switch
                    {
                        "snap" => new[] { new FilterSpec("Session PerfKit (meta.json, *.snap)", "meta.json;*.snap"), new FilterSpec("Tất cả", "*.*") },
                        "exe" => new[] { new FilterSpec("Chương trình (*.exe, *.cmd, *.bat)", "*.exe;*.cmd;*.bat"), new FilterSpec("Tất cả", "*.*") },
                        _ => new[] { new FilterSpec("Tất cả", "*.*") },
                    };
                    dialog.SetFileTypes((uint)specs.Length, specs);
                }
                if (start != null)
                {
                    var iid = typeof(IShellItem).GUID;
                    if (SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out var item) == 0 && item != null)
                    {
                        dialog.SetFolder(item);
                        Marshal.ReleaseComObject(item);
                    }
                }

                var hr = dialog.Show(owner);
                if (hr == ErrorCancelled) return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out var result);
                try
                {
                    result.GetDisplayName(SigdnFileSysPath, out var path);
                    return path;
                }
                finally { Marshal.ReleaseComObject(result); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr bindCtx, ref Guid riid, out IShellItem? item);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private readonly struct FilterSpec(string name, string spec)
        {
            [MarshalAs(UnmanagedType.LPWStr)] private readonly string pszName = name;
            [MarshalAs(UnmanagedType.LPWStr)] private readonly string pszSpec = spec;
        }

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogCom;

        // Vtable order of IModalWindow + IFileDialog; only the methods up to GetResult are declared (and used).
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] specs);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr bindCtx, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        }
    }

    [SupportedOSPlatform("macos")]
    private static class Mac
    {
        public static async Task<string?> PickAsync(bool folder, string title, string? start, string? filter, CancellationToken ct)
        {
            // Title / start / kind travel as argv, so nothing user-provided is spliced into the AppleScript source.
            var lines = new[]
            {
                "on run argv",
                "set t to item 1 of argv",
                "set s to item 2 of argv",
                "set k to item 3 of argv",
                "activate",
                "if k is \"folder\" then",
                "  if s is \"\" then",
                "    set r to choose folder with prompt t",
                "  else",
                "    set r to choose folder with prompt t default location (POSIX file s)",
                "  end if",
                "else if k is \"snap\" then",
                "  if s is \"\" then",
                "    set r to choose file with prompt t of type {\"snap\", \"json\"}",
                "  else",
                "    set r to choose file with prompt t of type {\"snap\", \"json\"} default location (POSIX file s)",
                "  end if",
                "else",
                "  if s is \"\" then",
                "    set r to choose file with prompt t",
                "  else",
                "    set r to choose file with prompt t default location (POSIX file s)",
                "  end if",
                "end if",
                "return POSIX path of r",
                "end run",
            };
            var psi = new ProcessStartInfo("/usr/bin/osascript")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var line in lines) { psi.ArgumentList.Add("-e"); psi.ArgumentList.Add(line); }
            psi.ArgumentList.Add(title);
            psi.ArgumentList.Add(start ?? "");
            psi.ArgumentList.Add(folder ? "folder" : filter == "snap" ? "snap" : "file");

            Process proc;
            try { proc = Process.Start(psi) ?? throw new UnsupportedException("Không chạy được osascript."); }
            catch (System.ComponentModel.Win32Exception ex) { throw new UnsupportedException("Không chạy được osascript: " + ex.Message); }
            using (proc)
            {
                var stdout = proc.StandardOutput.ReadToEndAsync(ct);
                var stderr = proc.StandardError.ReadToEndAsync(ct);
                try { await proc.WaitForExitAsync(ct); }
                catch (OperationCanceledException) { try { proc.Kill(); } catch (InvalidOperationException) { } throw; }
                var output = (await stdout).Trim();
                var error = await stderr;
                if (proc.ExitCode == 0 && output.Length > 0)
                    return folder ? output.TrimEnd('/') is { Length: > 0 } p ? p : "/" : output;
                if (error.Contains("-128")) return null; // User canceled.
                throw new UnsupportedException("osascript lỗi: " + error.Trim());
            }
        }
    }
}
