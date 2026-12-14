using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SessionPullerTests
    {
        const string Pkg = "p";
        const string Folder = "PerfKit";
        const string A = "ThreadScrew/1.0.1_a/20261015_101500";
        const string B = "ThreadScrew/1.0.1_a/20261015_111500";

        /// <summary>Fake device: "adb pull remote dest" creates dest/basename(remote) like real adb does.</summary>
        sealed class FakeAdb : IAdbRunner
        {
            public string? Serial => "R58N";
            public List<string> Calls = new();

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                Calls.Add(string.Join(" ", args));
                if (args[0] != "pull")
                    return new Adb.Result(1, "", "unsupported");

                var remote = args[1].TrimEnd('/');
                var name = remote[(remote.LastIndexOf('/') + 1)..];
                if (name == Folder)
                {
                    foreach (var s in new[] { A, B })
                        WriteSession(Path.Combine(args[2], Folder, s.Replace('/', Path.DirectorySeparatorChar)));
                }
                else
                {
                    var rel = remote[(remote.IndexOf("/" + Folder + "/", StringComparison.Ordinal) + Folder.Length + 2)..];
                    if (rel != A && rel != B)
                        return new Adb.Result(1, "", "does not exist");
                    WriteSession(Path.Combine(args[2], name));
                }
                return new Adb.Result(0, "", "");
            }

            static void WriteSession(string dir)
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "meta.json"), "{}");
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file)
            {
                Calls.Add(string.Join(" ", args));
                return new Adb.Result(1, "", "no run-as");
            }
        }

        static string Temp() => Path.Combine(Path.GetTempPath(), "perfkit-test-" + Guid.NewGuid().ToString("N")[..8]);

        [Fact]
        public void ParseMetaList_ReturnsRelativeSessionDirs()
        {
            var list = SessionPuller.ParseMetaList(
                "/sdcard/Android/data/p/files/PerfKit/ThreadScrew/1.0.1_a/20261015_101500/meta.json\r\n\r\n",
                "/sdcard/Android/data/p/files/PerfKit");
            Assert.Equal(new[] { new RemoteSession(A) }, list);
        }

        [Fact]
        public void ParseMetaList_MaliciousFindLines_AreDropped()
        {
            const string root = "/sdcard/Android/data/p/files/PerfKit";
            var list = SessionPuller.ParseMetaList(
                $"{root}/../../../../evil/meta.json\n" +
                $"{root}/ThreadScrew/../../x/meta.json\n" +
                "/etc/evil/meta.json\n" +
                @"C:\Windows\evil\meta.json" + "\n" +
                $"{root}/{A}/meta.json\n", root);
            Assert.Equal(new[] { new RemoteSession(A) }, list);
        }

        [Fact]
        public void Pull_UnsafeSelection_NeverWritesOutsideOutDir()
        {
            var fake = new FakeAdb();
            var parent = Temp();
            var outDir = Path.Combine(parent, "out");
            try
            {
                var log = new List<string>();
                var r = SessionPuller.Pull(fake, Pkg, Folder, outDir, false,
                    new[] { "../../escape/x", "/abs/x", "a/../../b", A }, new Progress<string>(log.Add), CancellationToken.None);
                Assert.Equal(new[] { "pull /sdcard/Android/data/p/files/PerfKit/" + A }, fake.Calls.Select(c => c.Split(' ')[0] + " " + c.Split(' ')[1]));
                Assert.Single(r.Added);
                Assert.False(Directory.Exists(Path.Combine(parent, "escape")));
                Assert.False(Directory.Exists(Path.Combine(parent, "b")));
                Assert.Equal(new[] { Path.Combine(parent, "out") }, Directory.GetDirectories(parent));
            }
            finally
            {
                if (Directory.Exists(parent)) Directory.Delete(parent, true);
            }
        }

        [Fact]
        public void Pull_OnlyUnsafeSelection_PullsNothing()
        {
            var fake = new FakeAdb();
            var outDir = Temp();
            var r = SessionPuller.Pull(fake, Pkg, Folder, outDir, false, new[] { "../x" }, null, CancellationToken.None);
            Assert.Empty(r.Added);
            Assert.Empty(fake.Calls);
            Assert.False(Directory.Exists(outDir));
        }

        [Fact]
        public void PathGuard_ResolveUnder_RejectsEscapes()
        {
            var root = Path.Combine(Path.GetTempPath(), "perfkit-guard");
            Assert.Equal(Path.Combine(root, "g", "v", "id"), PathGuard.ResolveUnder(root, "g/v/id"));
            Assert.Null(PathGuard.ResolveUnder(root, "../x"));
            Assert.Null(PathGuard.ResolveUnder(root, "g/../../x"));
            Assert.Null(PathGuard.ResolveUnder(root, "/x"));
            Assert.Null(PathGuard.ResolveUnder(root, @"\x"));
            Assert.Null(PathGuard.ResolveUnder(root, Path.GetTempPath()));
            Assert.Null(PathGuard.ResolveUnder(root, ""));
        }

        [Fact]
        public void Puller_PassesSerial_AndCopiesOnlySelected()
        {
            var fake = new FakeAdb();
            var outDir = Temp();
            try
            {
                var r = SessionPuller.Pull(fake, Pkg, Folder, outDir, false, new[] { A }, null, CancellationToken.None);
                Assert.Equal("R58N", fake.Serial);
                Assert.Equal(new[] { "-s", "R58N", "pull", "x" }, Adb.BuildArgumentList(fake.Serial, new[] { "pull", "x" }));
                Assert.Equal(new[] { "pull", "x" }, Adb.BuildArgumentList(null, new[] { "pull", "x" }));
                Assert.Single(fake.Calls);
                Assert.All(fake.Calls, c => Assert.StartsWith("pull ", c));
                Assert.Single(r.Added);
                Assert.True(File.Exists(Path.Combine(outDir, "ThreadScrew", "1.0.1_a", "20261015_101500", "meta.json")));
                Assert.False(Directory.Exists(Path.Combine(outDir, "ThreadScrew", "1.0.1_a", "20261015_111500")));
                Assert.Equal(SessionPuller.External, r.Source);
            }
            finally { Directory.Delete(outDir, true); }
        }

        [Fact]
        public void Pull_ExistingSession_SkippedUnlessForce()
        {
            var outDir = Temp();
            try
            {
                var first = SessionPuller.Pull(new FakeAdb(), Pkg, Folder, outDir, false, null, null, CancellationToken.None);
                Assert.Equal(2, first.Added.Count);
                var again = SessionPuller.Pull(new FakeAdb(), Pkg, Folder, outDir, false, null, null, CancellationToken.None);
                Assert.Empty(again.Added);
                Assert.Equal(2, again.Skipped.Count);
                var forced = SessionPuller.Pull(new FakeAdb(), Pkg, Folder, outDir, true, null, null, CancellationToken.None);
                Assert.Equal(2, forced.Added.Count);
            }
            finally { Directory.Delete(outDir, true); }
        }

        sealed class ScriptedAdb : IAdbRunner
        {
            public string? Serial => null;
            public List<string> Calls = new();
            public Func<IReadOnlyList<string>, Adb.Result> OnRun = _ => new Adb.Result(1, "", "");
            public Func<IReadOnlyList<string>, string, Adb.Result> OnRunToFile = (_, _) => new Adb.Result(1, "", "");

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                Calls.Add(string.Join(" ", args));
                return OnRun(args);
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file)
            {
                Calls.Add(string.Join(" ", args));
                return OnRunToFile(args, file);
            }
        }

        [Fact]
        public void ListRemote_External_ParsesFindOutput()
        {
            var root = "/sdcard/Android/data/p/files/PerfKit";
            var adb = new ScriptedAdb
            {
                OnRun = _ => new Adb.Result(0, $"{root}/{A}/meta.json\n{root}/{B}/meta.json\n", ""),
            };
            var list = SessionPuller.ListRemote(adb, Pkg, Folder);
            Assert.Equal(new[] { A, B }, list.Select(s => s.RelativePath));
            Assert.Equal(new[] { $"shell find {root} -name meta.json" }, adb.Calls);
        }

        [Fact]
        public void ListRemote_ExternalPartialDenied_StillUsesOutput()
        {
            var root = "/sdcard/Android/data/p/files/PerfKit";
            var adb = new ScriptedAdb { OnRun = _ => new Adb.Result(1, $"{root}/{A}/meta.json\n", "Permission denied") };
            var list = SessionPuller.ListRemote(adb, Pkg, Folder);
            Assert.Equal(new[] { A }, list.Select(s => s.RelativePath));
            Assert.Single(adb.Calls);
        }

        [Fact]
        public void ListRemote_FallsBackToRunAs()
        {
            var adb = new ScriptedAdb
            {
                OnRun = a => a[0] == "shell"
                    ? new Adb.Result(1, "", "denied")
                    : new Adb.Result(0, $"files/{Folder}/{A}/meta.json\n", ""),
            };
            var list = SessionPuller.ListRemote(adb, Pkg, Folder);
            Assert.Equal(new[] { A }, list.Select(s => s.RelativePath));
            Assert.Equal($"exec-out run-as {Pkg} find files/{Folder} -name meta.json", adb.Calls[1]);
        }

        [Fact]
        public void ListRemote_NeitherReadable_Throws()
        {
            Assert.Throws<CliException>(() => SessionPuller.ListRemote(new ScriptedAdb(), Pkg, Folder));
        }

        [Fact]
        public void Pull_RunAsSelective_TarsAndCopiesOnlySelected()
        {
            var outDir = Temp();
            var adb = new ScriptedAdb
            {
                // external pull fails; run-as tar contains only the requested session folders
                OnRunToFile = (args, file) =>
                {
                    var wanted = args.Skip(args.ToList().IndexOf("files") + 1).ToList();
                    using (var fs = File.Create(file))
                    using (var tar = new System.Formats.Tar.TarWriter(fs))
                    {
                        foreach (var path in wanted)
                        {
                            var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, path + "/meta.json")
                            {
                                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{}")),
                            };
                            tar.WriteEntry(entry);
                        }
                    }
                    return new Adb.Result(0, "", "");
                },
            };
            try
            {
                var r = SessionPuller.Pull(adb, Pkg, Folder, outDir, false, new[] { B }, null, CancellationToken.None);
                Assert.Equal(SessionPuller.RunAs, r.Source);
                var tarCall = adb.Calls.Single(c => c.Contains("tar -cf -"));
                Assert.EndsWith($"tar -cf - -C files {Folder}/{B}", tarCall);
                Assert.DoesNotContain(A, tarCall);
                Assert.Single(r.Added);
                Assert.True(File.Exists(Path.Combine(outDir, "ThreadScrew", "1.0.1_a", "20261015_111500", "meta.json")));
                Assert.False(Directory.Exists(Path.Combine(outDir, "ThreadScrew", "1.0.1_a", "20261015_101500")));
            }
            finally { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); }
        }

        [Fact]
        public void Pull_RunAsSelective_MultipleSessionsAllInTarArgs()
        {
            var adb = new ScriptedAdb();
            string? captured = null;
            adb.OnRunToFile = (args, _) => { captured = string.Join(" ", args); return new Adb.Result(1, "", ""); };
            Assert.Throws<CliException>(() =>
                SessionPuller.Pull(adb, Pkg, Folder, Temp(), false, new[] { A, B }, null, CancellationToken.None));
            Assert.Contains($"{Folder}/{A} {Folder}/{B}", captured);
        }
    }
}
