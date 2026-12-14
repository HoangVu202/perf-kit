using System;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace Bravestars.Perf.Tests
{
    /// <summary>Compiled only with PERFKIT_ENABLED (asmdef defineConstraints). Pure-logic tests live in Cli~/tests.</summary>
    public class PerfWriterTests
    {
        string dir;

        [SetUp]
        public void SetUp()
        {
            dir = Path.Combine(Path.GetTempPath(), "perfkit-unity-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }

        [Test]
        public void WritesHeaderAndOneLinePerFrame_AcrossBufferFlushes()
        {
            using (var writer = new PerfWriter(dir, writeFrames: true, frameBufferCapacity: 64))
            {
                for (var i = 0; i < 200; i++)
                    writer.AppendFrame(new FrameSample { Frame = i, Time = i / 60.0, DeltaMs = 16.7f, MainThreadMs = -1, RenderThreadMs = -1 });
                writer.Flush();
                Assert.AreEqual(200, writer.FramesWritten);
            }

            var lines = File.ReadAllLines(Path.Combine(dir, ArtifactSchema.FramesFile));
            Assert.AreEqual(ArtifactSchema.FramesHeader, lines[0]);
            Assert.AreEqual(201, lines.Length);
            Assert.IsTrue(lines.Skip(1).All(l => l.Split(',').Length == ArtifactSchema.FrameColumns.Length));
        }

        [Test]
        public void StopFrames_KeepsBufferedRowsAndStopsTheRest()
        {
            using (var writer = new PerfWriter(dir, writeFrames: true, frameBufferCapacity: 64))
            {
                writer.AppendFrame(new FrameSample { Frame = 1 });
                writer.StopFrames();
                writer.AppendFrame(new FrameSample { Frame = 2 });
                Assert.IsFalse(writer.FramesEnabled);
            }

            Assert.AreEqual(2, File.ReadAllLines(Path.Combine(dir, ArtifactSchema.FramesFile)).Length);
        }

        [Test]
        public void EventBus_AcceptsOtherThreadsAndWritesOnDrain()
        {
            using (var writer = new PerfWriter(dir, writeFrames: false, frameBufferCapacity: 64))
            {
                var bus = new PerfEventBus();
                bus.Attach(writer, () => 1.5);
                var thread = new Thread(() => bus.Emit(PerfEventTypes.Game, "shop.opened", new (string, object)[] { ("screen", "Shop"), ("id", 3) }));
                thread.Start();
                thread.Join();

                bus.Drain(42);
                bus.Detach(43);
                bus.Emit(PerfEventTypes.Game, "dropped", null);
                bus.Drain(44);
                Assert.AreEqual(1, bus.WrittenCount);
            }

            var line = File.ReadAllLines(Path.Combine(dir, ArtifactSchema.EventsFile)).Single();
            StringAssert.Contains("\"frame\":42", line);
            StringAssert.Contains("\"id\":\"shop.opened\"", line);
            StringAssert.Contains("\"screen\":\"Shop\"", line);
            StringAssert.Contains("\"p_id\":3", line); // reserved key renamed
        }
    }
}
