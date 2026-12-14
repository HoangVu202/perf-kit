using System.Diagnostics;

namespace PerfKit.Cli.Device
{
    public interface IAdbRunner
    {
        Adb.Result Run(IReadOnlyList<string> args);
        Adb.Result RunToFile(IReadOnlyList<string> args, string file);
        string? Serial { get; }
    }

    public sealed class Adb : IAdbRunner
    {
        public string? Serial => serial;

        /// <summary>Optional per-call limit: the adb process is killed and a <see cref="CliException"/> thrown when exceeded. Null (default, used by the CLI) = wait forever.</summary>
        public TimeSpan? Timeout { get; init; }

        /// <summary>Optional cancellation: cancelling kills the running adb process and the call throws <see cref="OperationCanceledException"/>. Default (CLI) = none.</summary>
        public CancellationToken CancelToken { get; init; }

        sealed class TimeoutGuard : IDisposable
        {
            readonly Timer? timer;
            readonly CancellationTokenRegistration reg;
            readonly TimeSpan? limit;
            readonly CancellationToken token;
            volatile bool timedOut;

            public TimeoutGuard(Process p, TimeSpan? limit, CancellationToken token)
            {
                this.limit = limit;
                this.token = token;
                if (limit != null)
                    timer = new Timer(_ =>
                    {
                        timedOut = true;
                        Kill(p);
                    }, null, limit.Value, System.Threading.Timeout.InfiniteTimeSpan);
                if (token.CanBeCanceled)
                    reg = token.Register(() => Kill(p));
            }

            static void Kill(Process p)
            {
                try { p.Kill(entireProcessTree: true); } catch (Exception) { /* already exited */ }
            }

            public void ThrowIfTimedOut()
            {
                token.ThrowIfCancellationRequested();
                if (timedOut) throw new CliException($"adb không phản hồi sau {limit!.Value.TotalSeconds:0} giây.");
            }

            public void Dispose()
            {
                timer?.Dispose();
                reg.Dispose();
            }
        }

        public Result Run(IReadOnlyList<string> args)
        {
            using var p = Start(null, args);
            using var guard = new TimeoutGuard(p, Timeout, CancelToken);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            guard.ThrowIfTimedOut();
            return new Result(p.ExitCode, stdout.Result, stderr.Result);
        }

        public Result RunToFile(IReadOnlyList<string> args, string file)
        {
            using var p = Start(null, args);
            using var guard = new TimeoutGuard(p, Timeout, CancelToken);
            var stderr = p.StandardError.ReadToEndAsync();
            using (var output = File.Create(file))
                p.StandardOutput.BaseStream.CopyTo(output);
            p.WaitForExit();
            guard.ThrowIfTimedOut();
            return new Result(p.ExitCode, "", stderr.Result);
        }

        readonly string path;
        readonly string? serial;

        public Adb(string? explicitPath, string? serial)
        {
            this.serial = serial;
            path = explicitPath ?? Locate() ?? throw new CliException(
                "adb not found. Pass --adb <path>, set ANDROID_HOME, or add platform-tools to PATH.");
        }

        public sealed record Result(int ExitCode, string Output, string Error);

        public Result Run(string arguments)
        {
            using var p = Start(arguments, null);
            using var guard = new TimeoutGuard(p, Timeout, CancelToken);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            p.WaitForExit();
            guard.ThrowIfTimedOut();
            return new Result(p.ExitCode, stdout.Result, stderr.Result);
        }

        /// <summary>Runs adb and streams binary stdout to <paramref name="file"/>.</summary>
        public Result RunToFile(string arguments, string file)
        {
            using var p = Start(arguments, null);
            using var guard = new TimeoutGuard(p, Timeout, CancelToken);
            var stderr = p.StandardError.ReadToEndAsync();
            using (var output = File.Create(file))
                p.StandardOutput.BaseStream.CopyTo(output);
            p.WaitForExit();
            guard.ThrowIfTimedOut();
            return new Result(p.ExitCode, "", stderr.Result);
        }

        Process Start(string? arguments, IReadOnlyList<string>? argList)
        {
            var info = new ProcessStartInfo(path)
            {
                RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            if (argList != null)
            {
                foreach (var a in BuildArgumentList(serial, argList))
                    info.ArgumentList.Add(a);
            }
            else
                info.Arguments = (serial != null ? $"-s {serial} " : "") + arguments;
            return Process.Start(info) ?? throw new CliException("Failed to start " + path);
        }

        /// <summary>Final adb argument list: "-s serial" first when a serial is set, then the call arguments.</summary>
        internal static List<string> BuildArgumentList(string? serial, IReadOnlyList<string> args)
        {
            var list = new List<string>();
            if (serial != null)
            {
                list.Add("-s");
                list.Add(serial);
            }
            list.AddRange(args);
            return list;
        }

        public static string? Locate()
        {
            var exe = OperatingSystem.IsWindows() ? "adb.exe" : "adb";
            var candidates = new List<string>();
            foreach (var env in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" })
            {
                var root = Environment.GetEnvironmentVariable(env);
                if (!string.IsNullOrEmpty(root))
                    candidates.Add(Path.Combine(root, "platform-tools", exe));
            }

            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (!string.IsNullOrWhiteSpace(dir))
                    candidates.Add(Path.Combine(dir.Trim(), exe));
            }

            // SDK bundled with Unity Hub installs.
            foreach (var hub in new[]
                     {
                         Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor"),
                         "/Applications/Unity/Hub/Editor",
                     })
            {
                if (!Directory.Exists(hub))
                    continue;
                foreach (var editor in Directory.EnumerateDirectories(hub).OrderByDescending(d => d, StringComparer.Ordinal))
                {
                    candidates.Add(Path.Combine(editor, "Editor", "Data", "PlaybackEngines", "AndroidPlayer", "SDK", "platform-tools", exe));
                    candidates.Add(Path.Combine(editor, "PlaybackEngines", "AndroidPlayer", "SDK", "platform-tools", exe));
                }
            }

            return candidates.FirstOrDefault(File.Exists);
        }
    }
}
