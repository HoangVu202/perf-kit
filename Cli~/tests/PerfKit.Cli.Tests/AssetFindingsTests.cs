using PerfKit.Cli.AssetConfig;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public sealed class AssetFindingsTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "perfkit-assets-" + Guid.NewGuid().ToString("N"));

        public AssetFindingsTests() => Directory.CreateDirectory(_root);
        public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

        static string Entry(string target, int format, int compression, int overridden) =>
            "  - serializedVersion: 3\r\n" +
            $"    buildTarget: {target}\r\n" +
            "    maxTextureSize: 2048\r\n" +
            "    resizeAlgorithm: 0\r\n" +
            $"    textureFormat: {format}\r\n" +
            $"    textureCompression: {compression}\r\n" +
            "    compressionQuality: 50\r\n" +
            "    crunchedCompression: 0\r\n" +
            $"    overridden: {overridden}\r\n" +
            "    ignorePlatformSupport: 0\r\n";

        static string TextureMeta(int readable = 0, int mip = 0, int type = 0, int defComp = 1, string? android = null) =>
            "fileFormatVersion: 2\r\nguid: abc\r\nTextureImporter:\r\n  serializedVersion: 13\r\n  mipmaps:\r\n" +
            $"    mipMapMode: 0\r\n    enableMipMap: {mip}\r\n    sRGBTexture: 1\r\n" +
            $"  isReadable: {readable}\r\n  textureFormat: 4\r\n  maxTextureSize: 2048\r\n  spriteMode: 0\r\n" +
            $"  textureType: {type}\r\n  textureShape: 1\r\n  platformSettings:\r\n" +
            Entry("DefaultTexturePlatform", -1, defComp, 0) + Entry("Standalone", -1, 1, 0) + Entry("iPhone", -1, 1, 0) +
            (android ?? Entry("Android", -1, 1, 0)) +
            "  spriteSheet:\r\n    serializedVersion: 2\r\n  userData: \r\n";

        static string AudioMeta(int def, int? android = null) =>
            "fileFormatVersion: 2\nguid: abc\nAudioImporter:\n  serializedVersion: 8\n  defaultSettings:\n    serializedVersion: 2\n" +
            $"    loadType: {def}\n    sampleRateSetting: 0\n    compressionFormat: 1\n" +
            (android == null
                ? "  platformSettingOverrides: {}\n"
                : "  platformSettingOverrides:\n    iPhone:\n      serializedVersion: 2\n      loadType: 0\n" +
                  $"    Android:\n      serializedVersion: 2\n      loadType: {android}\n") +
            "  forceToMono: 0\n";

        static string FontAsset(int w, int h) =>
            "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\nMonoBehaviour:\n  m_Name: Font\n  m_GlyphTable: []\n" +
            $"  m_AtlasWidth: {w}\n  m_AtlasHeight: {h}\n";

        string Put(string rel, string content, bool meta = true)
        {
            var p = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, content);
            if (meta) File.WriteAllText(p + ".meta", "fileFormatVersion: 2\n");
            return p;
        }

        string PutMeta(string rel, string metaYaml)
        {
            var p = Put(rel, "bin", false);
            File.WriteAllText(p + ".meta", metaYaml);
            return p;
        }

        static NativeObjectEntry Obj(string type, string name, long bytes, int id = 0) =>
            new() { type = type, name = name, bytes = bytes, instanceId = id };

        static IReadOnlyList<AssetFinding> Run(AssetIndex? index, params NativeObjectEntry[] objs)
        {
            var e = new MemorySnapshotExport { totals = new MemoryTotals { nativeBytes = 1 }, nativeObjects = objs.ToList() };
            return AssetFindings.Build(e, MemoryAnalysis.Summarize(e), index);
        }

        IReadOnlyList<AssetFinding> RunTexture(string metaYaml, string name = "icon", string dir = "Assets/_Game/UI")
        {
            PutMeta($"{dir}/{name}.png", metaYaml);
            return Run(AssetIndex.Build(_root), Obj("Texture2D", name, 4096));
        }

        [Fact]
        public void ReadWrite_Flagged()
        {
            var f = Assert.Single(RunTexture(TextureMeta(readable: 1)));
            Assert.Equal(FindingKind.ReadWriteEnabled, f.Kind);
            Assert.True(f.Certain);
            Assert.False(f.ThirdParty);
            Assert.Equal("Assets/_Game/UI/icon.png", Assert.Single(f.Paths));
        }

        [Fact]
        public void LegacyTopLevelFormat_AndAutomatic_AreNotUncompressed() =>
            Assert.Empty(RunTexture(TextureMeta()));

        [Fact]
        public void DefaultCompressionZero_IsUncompressed() =>
            Assert.Equal(FindingKind.Uncompressed, Assert.Single(RunTexture(TextureMeta(defComp: 0))).Kind);

        [Fact]
        public void AndroidOverrideRawFormat_IsUncompressed() =>
            Assert.Equal(FindingKind.Uncompressed,
                Assert.Single(RunTexture(TextureMeta(android: Entry("Android", 4, 1, 1)))).Kind);

        [Fact]
        public void AndroidOverride_WinsOverDefault()
        {
            // Default is uncompressed but Android is overridden to a compressed format -> no finding.
            Assert.Empty(RunTexture(TextureMeta(defComp: 0, android: Entry("Android", 50, 1, 1))));
        }

        [Fact]
        public void NonOverriddenAndroidRawFormat_Ignored() =>
            Assert.Empty(RunTexture(TextureMeta(android: Entry("Android", 4, 1, 0))));

        [Fact]
        public void MipmapsOnSprite_Flagged() =>
            Assert.Equal(FindingKind.MipmapsOnUi, Assert.Single(RunTexture(TextureMeta(mip: 1, type: 8))).Kind);

        [Fact]
        public void MipmapsOnGui_Flagged() =>
            Assert.Equal(FindingKind.MipmapsOnUi, Assert.Single(RunTexture(TextureMeta(mip: 1, type: 2))).Kind);

        [Fact]
        public void MipmapsOnDefaultTexture_NotFlagged() =>
            Assert.Empty(RunTexture(TextureMeta(mip: 1, type: 0)));

        [Fact]
        public void AudioDecompressOnLoad_Flagged()
        {
            PutMeta("Assets/_Game/Sounds/boom.wav", AudioMeta(0));
            var f = Assert.Single(Run(AssetIndex.Build(_root), Obj("AudioClip", "boom", 9000)));
            Assert.Equal(FindingKind.AudioDecompressOnLoad, f.Kind);
        }

        [Fact]
        public void AudioCompressedInMemory_NotFlagged()
        {
            PutMeta("Assets/_Game/Sounds/boom.wav", AudioMeta(1));
            Assert.Empty(Run(AssetIndex.Build(_root), Obj("AudioClip", "boom", 9000)));
        }

        [Fact]
        public void AudioAndroidOverride_WinsOverDefault()
        {
            PutMeta("Assets/_Game/Sounds/a.wav", AudioMeta(0, android: 1));
            PutMeta("Assets/_Game/Sounds/b.wav", AudioMeta(1, android: 0));
            var f = Assert.Single(Run(AssetIndex.Build(_root), Obj("AudioClip", "a", 10), Obj("AudioClip", "b", 20)));
            Assert.Equal("b", f.ObjectName);
        }

        [Fact]
        public void LargeFontAtlas_Flagged()
        {
            Put("Assets/_Game/Fonts/Big SDF.asset", FontAsset(4096, 2048));
            Put("Assets/_Game/Fonts/Small SDF.asset", FontAsset(1024, 1024));
            Put("Assets/_Game/Fonts/NotFont.asset", "%YAML 1.1\nMonoBehaviour:\n  m_Name: x\n");
            var index = AssetIndex.Build(_root);
            var f = Assert.Single(Run(index, Obj("ScriptableObject", "Big SDF", 100), Obj("ScriptableObject", "Small SDF", 100),
                Obj("ScriptableObject", "NotFont", 100), Obj("ScriptableObject", "NoSuchAsset", 100)));
            Assert.Equal(FindingKind.LargeFontAtlas, f.Kind);
            Assert.Equal("Big SDF", f.ObjectName);
        }

        [Fact]
        public void NameMatchesTwoFiles_NotCertain()
        {
            PutMeta("Assets/_Game/A/icon.png", TextureMeta(readable: 1));
            PutMeta("Assets/_Game/B/Icon.png", TextureMeta(readable: 1));
            var f = Assert.Single(Run(AssetIndex.Build(_root), Obj("Texture2D", "icon", 100)));
            Assert.False(f.Certain);
            Assert.Equal(2, f.Paths.Count);
        }

        [Fact]
        public void PluginPath_IsThirdParty()
        {
            var f = Assert.Single(RunTexture(TextureMeta(readable: 1), "gfx", "Assets/Plugins/Foo"));
            Assert.True(f.ThirdParty);
        }

        [Fact]
        public void FirstParty_SortsBeforeThirdParty_ThenBytesDesc()
        {
            PutMeta("Assets/Plugins/big.png", TextureMeta(readable: 1));
            PutMeta("Assets/_KIT/small.png", TextureMeta(readable: 1));
            PutMeta("Assets/_Game/mid.png", TextureMeta(readable: 1));
            var r = Run(AssetIndex.Build(_root), Obj("Texture2D", "big", 9000), Obj("Texture2D", "small", 10), Obj("Texture2D", "mid", 500));
            Assert.Equal(new[] { "mid", "small", "big" }, r.Select(x => x.ObjectName));
        }

        [Fact]
        public void TildeAndDotFolders_Skipped()
        {
            PutMeta("Assets/Cli~/bin/hidden.png", TextureMeta());
            PutMeta("Assets/.cache/hidden2.png", TextureMeta());
            var i = AssetIndex.Build(_root);
            Assert.Empty(i.Find("hidden", "Texture2D"));
            Assert.Empty(i.Find("hidden2", "Texture2D"));
        }

        [Fact]
        public void FileWithoutMeta_NotIndexed()
        {
            Put("Assets/_Game/nometa.png", "x", meta: false);
            Assert.Empty(AssetIndex.Build(_root).Find("nometa", "Texture2D"));
        }

        [Fact]
        public void NoIndex_OnlyDuplicateAndOversized()
        {
            const long MB = 1024 * 1024;
            var r = Run(null,
                Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 1000),
                Obj("Texture2D", "small", 10), Obj("Texture2D", "small2", 10), Obj("Texture2D", "small3", 10),
                Obj("Texture2D", "huge", 40 * MB));
            Assert.Contains(r, f => f.Kind == FindingKind.Duplicate && f.ObjectName == "bg" && f.Detail.StartsWith("×3"));
            Assert.Contains(r, f => f.Kind == FindingKind.Oversized && f.ObjectName == "huge");
            Assert.All(r, f => Assert.True(f.Kind is FindingKind.Duplicate or FindingKind.Oversized));
            Assert.All(r, f => Assert.False(f.Certain));
        }

        [Fact]
        public void Duplicate_GetsPathsFromIndex()
        {
            PutMeta("Assets/_Game/UI/bg.png", TextureMeta());
            var r = Run(AssetIndex.Build(_root), Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 1000));
            var f = Assert.Single(r);
            Assert.Equal(FindingKind.Duplicate, f.Kind);
            Assert.True(f.Certain);
            Assert.Equal(1000, f.Bytes);
        }
    }
}
