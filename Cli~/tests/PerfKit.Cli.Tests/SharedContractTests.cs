using System.Text.Json;
using Bravestars.Perf;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class CsvNumberFormatTests
    {
        static string Fixed3(double v)
        {
            var buf = new char[64];
            var p = 0;
            CsvNumberFormat.AppendFixed3(buf, ref p, v);
            return new string(buf, 0, p);
        }

        static string Long(long v)
        {
            var buf = new char[64];
            var p = 0;
            CsvNumberFormat.AppendLong(buf, ref p, v);
            return new string(buf, 0, p);
        }

        [Theory]
        [InlineData(0, "0.000")]
        [InlineData(16.6666, "16.667")]
        [InlineData(1.0005, "1.001")]
        [InlineData(-2.5, "-2.500")]
        [InlineData(1234567.8, "1234567.800")]
        public void Fixed3_UsesInvariantDotAndThreeDecimals(double value, string expected) => Assert.Equal(expected, Fixed3(value));

        [Theory]
        [InlineData(0, "0")]
        [InlineData(42, "42")]
        [InlineData(-7, "-7")]
        [InlineData(long.MaxValue, "9223372036854775807")]
        [InlineData(long.MinValue, "-9223372036854775808")]
        public void Long_FormatsAllRanges(long value, string expected) => Assert.Equal(expected, Long(value));

        [Fact]
        public void Optional_WritesNothingForNegativeSentinel()
        {
            var buf = new char[16];
            var p = 0;
            CsvNumberFormat.AppendOptional(buf, ref p, -1);
            CsvNumberFormat.AppendOptionalFixed3(buf, ref p, -1);
            Assert.Equal(0, p);
        }
    }

    public class PerfJsonWriterTests
    {
        [Fact]
        public void WritesValidJsonWithNestingEscapesAndNulls()
        {
            var w = new PerfJsonWriter();
            w.BeginObject()
                .Prop("s", "a\"b\\c\n")
                .Prop("n", 1.5)
                .Prop("nan", double.NaN)
                .PropOptional("missing", -1L)
                .Name("arr").BeginArray().Value(1L).Value("x").BeginObject().EndObject().EndArray()
                .PropObject("obj", 3.25f)
                .EndObject();

            using var doc = JsonDocument.Parse(w.ToString());
            var root = doc.RootElement;
            Assert.Equal("a\"b\\c\n", root.GetProperty("s").GetString());
            Assert.Equal(1.5, root.GetProperty("n").GetDouble());
            Assert.Equal(JsonValueKind.Null, root.GetProperty("nan").ValueKind);
            Assert.Equal(JsonValueKind.Null, root.GetProperty("missing").ValueKind);
            Assert.Equal(3, root.GetProperty("arr").GetArrayLength());
            Assert.Equal(3.25, root.GetProperty("obj").GetDouble());
        }

        [Fact]
        public void IndentedOutputParses()
        {
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject().Name("a").BeginArray().Value(1L).Value(2L).EndArray().Name("b").BeginObject().Prop("c", true).EndObject().EndObject();
            using var doc = JsonDocument.Parse(w.ToString());
            Assert.True(doc.RootElement.GetProperty("b").GetProperty("c").GetBoolean());
        }
    }

    public class PerfEventIdRulesTests
    {
        [Theory]
        [InlineData("ShopOpenedEvent", "shop.opened")]
        [InlineData("UIOpenedEvent", "ui.opened")]
        [InlineData("Level3ClearedEvent", "level3.cleared")]
        [InlineData("BossSpawned", "boss.spawned")]
        [InlineData("Event", "event")]
        [InlineData("Card_PackOpenedEvent", "card.pack.opened")]
        public void DerivesDottedLowerCaseIds(string typeName, string expected) =>
            Assert.Equal(expected, PerfEventIdRules.FromTypeName(typeName));
    }

    public class ArtifactSchemaTests
    {
        [Fact]
        public void FrameSampleLineHasOneFieldPerColumn()
        {
            var sample = new FrameSample
            {
                Frame = 10, Time = 1.5, DeltaMs = 16.7f, MainThreadMs = -1, RenderThreadMs = -1, GcAllocBytes = 128,
                GcAllocCount = -1, GcCount = 3, ManagedHeapBytes = 1000, TotalReservedBytes = -1, SystemUsedBytes = -1,
                GcReservedBytes = -1, GfxUsedBytes = -1, DrawCalls = 12, SetPassCalls = -1, Batches = -1, Triangles = -1,
                Vertices = -1, Flags = FrameFlagBits.Hitch, GpuMs = 9.5f,
            };
            sample.ClearCpu();
            sample.CpuScriptsMs = 4.25f;
            sample.ClearRender();
            sample.SetRender(Array.FindIndex(RenderBreakdown.All, i => i.Id == "opaque"), 2f);
            var buf = new char[FrameSample.MaxCsvLineLength];
            var line = new string(buf, 0, sample.FormatCsvLine(buf));

            Assert.EndsWith("\n", line);
            var fields = line.TrimEnd('\n').Split(',');
            Assert.Equal(ArtifactSchema.FrameColumns.Length, fields.Length);
            Assert.Equal("16.700", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "dt_ms")]);
            Assert.Equal("", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "main_ms")]);
            Assert.Equal("1", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "flags")]);
            Assert.Equal("4.250", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "cpu_scripts_ms")]);
            Assert.Equal("", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "cpu_wait_ms")]);
            // columns are only appended: the original 19 keep their positions
            Assert.Equal("flags", ArtifactSchema.FrameColumns[18]);
            var gpu = Array.IndexOf(ArtifactSchema.FrameColumns, "gpu_ms");
            Assert.Equal("cpu_editor_ms", ArtifactSchema.FrameColumns[gpu - 1]);
            Assert.Equal("9.500", fields[gpu]);
            // render breakdown columns follow gpu_ms, in RenderBreakdown order; unset = empty
            Assert.Equal(gpu + 1 + RenderBreakdown.Count, ArtifactSchema.FrameColumns.Length);
            Assert.Equal("rb_cull_ms", ArtifactSchema.FrameColumns[gpu + 1]);
            Assert.Equal("2.000", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "rb_opaque_ms")]);
            Assert.Equal("", fields[Array.IndexOf(ArtifactSchema.FrameColumns, "rb_rt_gpu_ms")]);
        }

        [Theory]
        [InlineData("Thread Screw!", "Thread_Screw_")]
        [InlineData("", "unknown")]
        [InlineData("1.2.3_ab", "1.2.3_ab")]
        public void SanitizesFolderNames(string input, string expected) => Assert.Equal(expected, ArtifactSchema.SanitizeFolderName(input));
    }

    public class SamplingTests
    {
        [Fact]
        public void HitchDetector_FlagsFramesFarAboveMedian_At60Fps()
        {
            var d = new HitchDetector(63, 50f, 2f, 15);
            for (var i = 0; i < 60; i++)
                Assert.False(d.Push(16.7f));
            Assert.False(d.Push(45f));   // below the 50 ms absolute floor
            Assert.True(d.Push(80f));
        }

        [Fact]
        public void HitchDetector_UsesMedianRatio_At30Fps()
        {
            var d = new HitchDetector(63, 50f, 2f, 15);
            for (var i = 0; i < 60; i++)
                d.Push(33.3f);
            Assert.False(d.Push(60f));   // < 2 × 33.3
            Assert.True(d.Push(70f));
        }

        [Fact]
        public void HitchDetector_NeverReportsWhileWindowFills()
        {
            var d = new HitchDetector(63, 50f, 2f, 15);
            Assert.False(d.Push(500f));
        }

        [Fact]
        public void Histogram_PercentilesWithinOneBucket()
        {
            var h = new FrameTimeHistogram();
            for (var i = 1; i <= 100; i++)
                h.Add(i);
            Assert.InRange(h.Percentile(0.5), 49.9f, 50.1f);
            Assert.InRange(h.Percentile(0.95), 94.9f, 95.1f);
            Assert.Equal(100f, h.MaxMs);
            Assert.Equal(1f, h.MinMs);
            h.Add(5000f);
            Assert.Equal(5000f, h.Percentile(1.0));
        }

        [Fact]
        public void Segment_ExcludesFlaggedFramesFromTimingButCountsThem()
        {
            var seg = new SegmentAccumulator();
            seg.Open("step", 2, 0);
            seg.Add(new FrameSample { DeltaMs = 500, Flags = FrameFlagBits.First, GcCount = 1, ManagedHeapBytes = 10, SystemUsedBytes = -1, GcAllocBytes = 100 });
            seg.Add(new FrameSample { DeltaMs = 20, GcCount = 1, ManagedHeapBytes = 12, SystemUsedBytes = -1, GcAllocBytes = 50 });
            seg.Add(new FrameSample { DeltaMs = 90, Flags = FrameFlagBits.Hitch, GcCount = 3, ManagedHeapBytes = 15, SystemUsedBytes = -1, GcAllocBytes = 0, Time = 1 });
            var r = seg.Close(1.2);

            Assert.Equal(3, r.Frames);
            Assert.Equal(1, r.ExcludedFrames);
            Assert.Equal(1, r.Hitches);
            Assert.Equal(90f, r.MaxMs, 3);
            Assert.Equal(2, r.GcCollections);
            Assert.Equal(150, r.GcAllocTotalBytes);
            Assert.Equal(10, r.ManagedHeapStartBytes);
            Assert.Equal(15, r.ManagedHeapEndBytes);
            Assert.Equal(-1, r.SystemUsedStartBytes);
            Assert.Equal(2, r.LoopIndex);
        }
    }
}
