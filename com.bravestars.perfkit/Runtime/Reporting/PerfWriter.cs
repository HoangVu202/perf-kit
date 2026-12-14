using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Bravestars.Perf
{
    /// <summary>
    /// Owns the open artifact streams of one session. Frames are buffered as structs and formatted without
    /// allocation on flush. Main thread only (the event bus marshals other threads).
    /// </summary>
    internal sealed class PerfWriter : IDisposable
    {
        static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        readonly string directory;
        readonly FrameSample[] pending;
        readonly char[] line = new char[FrameSample.MaxCsvLineLength];
        StreamWriter frames;
        StreamWriter events;
        int pendingCount;

        public PerfWriter(string sessionDirectory, bool writeFrames, int frameBufferCapacity)
        {
            directory = sessionDirectory;
            System.IO.Directory.CreateDirectory(directory);
            pending = new FrameSample[Math.Max(64, frameBufferCapacity)];

            if (writeFrames)
            {
                frames = Open(ArtifactSchema.FramesFile);
                frames.Write(ArtifactSchema.FramesHeader);
                frames.Write('\n');
            }

            events = Open(ArtifactSchema.EventsFile);
        }

        public string SessionDirectory => directory;
        public bool FramesEnabled => frames != null;
        public long FramesWritten { get; private set; }

        /// <summary>Duration of the last <see cref="Flush"/> in ms.</summary>
        public double LastFlushMs { get; private set; }

        public void AppendFrame(in FrameSample sample)
        {
            if (frames == null)
                return;
            if (pendingCount == pending.Length)
                FlushFrames();
            pending[pendingCount++] = sample;
        }

        public void WriteEventLine(string json)
        {
            if (events == null)
                return;
            events.Write(json);
            events.Write('\n');
        }

        /// <summary>Stops frames.csv for the rest of the session (low disk space). Buffered frames are written first.</summary>
        public void StopFrames()
        {
            if (frames == null)
                return;
            FlushFrames();
            frames.Dispose();
            frames = null;
        }

        public void Flush()
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                FlushFrames();
                frames?.Flush();
                events?.Flush();
            }
            finally
            {
                LastFlushMs = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency;
            }
        }

        public void WriteAllText(string fileName, string content)
        {
            var path = Path.Combine(directory, fileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content, Utf8NoBom);
            if (File.Exists(path))
                File.Delete(path);
            File.Move(tmp, path);
        }

        public void Dispose()
        {
            try
            {
                FlushFrames();
            }
            finally
            {
                frames?.Dispose();
                events?.Dispose();
                frames = null;
                events = null;
            }
        }

        void FlushFrames()
        {
            if (frames == null)
            {
                pendingCount = 0;
                return;
            }

            for (var i = 0; i < pendingCount; i++)
            {
                var length = pending[i].FormatCsvLine(line);
                frames.Write(line, 0, length);
            }

            FramesWritten += pendingCount;
            pendingCount = 0;
        }

        StreamWriter Open(string fileName)
        {
            var stream = new FileStream(Path.Combine(directory, fileName), FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
            return new StreamWriter(stream, Utf8NoBom, 64 * 1024) { NewLine = "\n", AutoFlush = false };
        }
    }
}
