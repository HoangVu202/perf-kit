using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class RemoteCleanupTests : IDisposable
    {
        const string Pkg = "p";
        const string Folder = "PerfKit";
        const string ExternalRoot = "/sdcard/Android/data/p/files/PerfKit";
        const string RunAsRoot = "files/PerfKit";
        const string A = "Game/1.0_a/20261015_101500";
        const string B = "Game/1.0_a/20261015_111500";

        readonly string device = Temp("dev");
        readonly string local = Temp("pc");

        static string Temp(string tag) => Path.Combine(Path.GetTempPath(), $"perfkit-rm-{tag}-" + Guid.NewGuid().ToString("N")[..8]);

        public void Dispose()
        {
            foreach (var d in new[] { device, local })
                if (Directory.Exists(d)) Directory.Delete(d, true);
        }

        /// <summary>A device file system in a temp folder, reachable through the external path or through run-as.</summary>
        sealed class FakeAdb : IAdbRunner
        {
            readonly string root;
            public bool ExternalReadable = true;
            public readonly List<string> Commands = new();

            public FakeAdb(string root) => this.root = root;
            public string? Serial => "R58N";

            string? Map(string remote)
            {
                foreach (var prefix in ExternalReadable ? new[] { ExternalRoot, RunAsRoot } : new[] { RunAsRoot })
                    if (remote == prefix || remote.StartsWith(prefix + "/", StringComparison.Ordinal))
                        return Path.Combine(root, remote[prefix.Length..].TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                return null;
            }

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                Commands.Add(string.Join(' ', args));
                var a = args.ToList();
                if (a[0] == "exec-out" && a.Count > 2 && a[1] == "run-as" && a[2] == Pkg) a = a.Skip(3).ToList();
                else if (a[0] == "shell") a = a.Skip(1).ToList();
                else return new Adb.Result(1, "", "unsupported");

                switch (a[0])
                {
                    case "find":
                    {
                        // find <dir> -type f -exec stat -c %s:%n {} +
                        var dir = Map(a[1]);
                        if (dir == null || !Directory.Exists(dir)) return new Adb.Result(1, "", "No such file or directory");
                        var lines = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f =>
                            new FileInfo(f).Length + ":" + a[1] + "/" + Path.GetRelativePath(dir, f).Replace('\\', '/'));
                        return new Adb.Result(0, string.Join('\n', lines) + "\n", "");
                    }
                    case "rm":
                    {
                        var dir = Map(a[2]);
                        if (dir == null) return new Adb.Result(1, "", "Permission denied");
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        return new Adb.Result(0, "", "");
                    }
                    case "rmdir":
                    {
                        var dir = Map(a[1]);
                        if (dir == null || !Directory.Exists(dir) || Directory.EnumerateFileSystemEntries(dir).Any())
                            return new Adb.Result(1, "", "Directory not empty");
                        Directory.Delete(dir);
                        return new Adb.Result(0, "", "");
                    }
                    default:
                        return new Adb.Result(1, "", "unsupported");
                }
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => new(1, "", "unsupported");
        }

        static void Write(string root, string rel, string file, string content)
        {
            var path = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar), file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
        }

        void DeviceSession(string rel)
        {
            Write(device, rel, "meta.json", "{\"a\":1}");
            Write(device, rel, "frames.csv", "frame,t\n1,0.1\n");
            Write(device, rel, "screenshots/freeze_t5.0.jpg", "jpg");
        }

        void PulledCopy(string rel)
        {
            Write(local, rel, "meta.json", "{\"a\":1,\"analyzed\":true}"); // the CLI rewrites meta.json after pull
            Write(local, rel, "frames.csv", "frame,t\n1,0.1\n");
            Write(local, rel, "screenshots/freeze_t5.0.jpg", "jpg");
            Write(local, rel, "report.html", "<html>"); // created on the PC only
        }

        bool OnDevice(string rel) => Directory.Exists(Path.Combine(device, rel.Replace('/', Path.DirectorySeparatorChar)));

        RemoteDeleteResult Delete(FakeAdb adb, params string[] sessions) =>
            RemoteCleanup.DeletePulled(adb, Pkg, Folder, local, sessions, null, CancellationToken.None);

        [Fact]
        public void DeletesSessionFullyCopiedToPc_AndKeepsTheOthers()
        {
            DeviceSession(A);
            DeviceSession(B);
            PulledCopy(A);
            var adb = new FakeAdb(device);

            var result = Delete(adb, A);

            Assert.Equal(new[] { A }, result.Deleted);
            Assert.Empty(result.Refused);
            Assert.False(OnDevice(A));
            Assert.True(OnDevice(B));
            Assert.True(Directory.Exists(Path.Combine(local, "Game", "1.0_a", "20261015_101500")), "the PC copy is never touched");
        }

        [Fact]
        public void RemovesEmptyVersionAndGameFolders_ButNeverTheRoot()
        {
            DeviceSession(A);
            PulledCopy(A);

            var result = Delete(new FakeAdb(device), A);

            Assert.Single(result.Deleted);
            Assert.False(Directory.Exists(Path.Combine(device, "Game")));
            Assert.True(Directory.Exists(device));
        }

        [Fact]
        public void RefusesSessionNotOnPc()
        {
            DeviceSession(A);
            var adb = new FakeAdb(device);

            var result = Delete(adb, A);

            Assert.Empty(result.Deleted);
            Assert.Contains("chưa có trên PC", Assert.Single(result.Refused).Reason);
            Assert.True(OnDevice(A));
            Assert.DoesNotContain(adb.Commands, c => c.Contains(" rm "));
        }

        [Fact]
        public void RefusesWhenAFileIsMissingOrDifferentOnPc()
        {
            DeviceSession(A);
            PulledCopy(A);
            Write(device, A, "frames.csv", "frame,t\n1,0.1\n2,0.2\n"); // still recording on the device
            DeviceSession(B);
            PulledCopy(B);
            File.Delete(Path.Combine(local, B.Replace('/', Path.DirectorySeparatorChar), "screenshots", "freeze_t5.0.jpg"));
            var adb = new FakeAdb(device);

            var result = Delete(adb, A, B);

            Assert.Empty(result.Deleted);
            Assert.Contains("frames.csv", result.Refused.Single(r => r.Session == A).Reason);
            Assert.Contains("freeze_t5.0.jpg", result.Refused.Single(r => r.Session == B).Reason);
            Assert.True(OnDevice(A));
            Assert.True(OnDevice(B));
        }

        [Theory]
        [InlineData("../x/y")]
        [InlineData("/sdcard/a/b")]
        [InlineData("Game/1.0_a")]
        [InlineData("Game/1.0_a/2026;rm -rf x")]
        [InlineData("Game/1.0 a/20261015_101500")]
        [InlineData("Game/1.0_a/20261015_101500/extra")]
        public void RefusesUnsafePaths_WithoutRunningAnyCommand(string session)
        {
            var adb = new FakeAdb(device);

            var result = Delete(adb, session);

            Assert.Empty(result.Deleted);
            Assert.Single(result.Refused);
            Assert.Empty(adb.Commands);
        }

        [Fact]
        public void UsesRunAs_WhenExternalStorageIsNotReadable()
        {
            DeviceSession(A);
            PulledCopy(A);
            var adb = new FakeAdb(device) { ExternalReadable = false };

            var result = Delete(adb, A);

            Assert.Equal(new[] { A }, result.Deleted);
            Assert.False(OnDevice(A));
            Assert.Contains(adb.Commands, c => c.StartsWith("exec-out run-as p rm -rf files/PerfKit/" + A, StringComparison.Ordinal));
        }

        [Fact]
        public void RefusesWhenDeviceListsNoFiles()
        {
            PulledCopy(A);

            var result = Delete(new FakeAdb(device), A);

            Assert.Empty(result.Deleted);
            Assert.Single(result.Refused);
        }
    }
}
