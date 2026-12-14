namespace PerfKit.Cli.Device
{
    /// <summary>
    /// Guards device-supplied relative paths (from <c>find</c> output or a pull selection) before they are used to
    /// create, copy into or delete local folders: no rooted paths, no "..", and the result must stay under the root.
    /// </summary>
    public static class PathGuard
    {
        public static bool IsSafeRelative(string? relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return false;
            if (relative.IndexOf('\0') >= 0) return false;
            if (relative.StartsWith('/') || relative.StartsWith('\\') || Path.IsPathRooted(relative)) return false;
            return !relative.Split('/', '\\').Contains("..");
        }

        /// <summary>Full local path of <paramref name="relative"/> under <paramref name="root"/>, or null when unsafe or outside it.</summary>
        public static string? ResolveUnder(string root, string relative)
        {
            if (!IsSafeRelative(relative)) return null;
            string rootFull, full;
            try
            {
                rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
                full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return null;
            }
            return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
    }
}
