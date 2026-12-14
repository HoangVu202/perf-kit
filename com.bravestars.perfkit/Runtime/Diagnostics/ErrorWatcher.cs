using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Captures errors, exceptions and asserts from any thread into errors.jsonl, deduplicated by a hash of the
    /// shortened stack (line numbers removed). First occurrence: one "error" line + error.logged event + screenshot
    /// request. At the end of the session: one "count" line per distinct error.
    /// </summary>
    internal sealed class ErrorWatcher : IDisposable
    {
        const int MaxDistinct = 500;
        const int StackLinesForHash = 6;
        const int MaxStackChars = 4000;

        public sealed class Entry
        {
            public string Hash;
            public string Type;
            public string Message;
            public int Count;
            public double FirstTime;
            public double LastTime;
        }

        readonly PerfKitConfig config;
        readonly PerfEventBus events;
        readonly ScreenshotService screenshots;
        readonly object gate = new object();
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        readonly List<Entry> order = new List<Entry>();
        StreamWriter file;
        PerfSession session;

        public ErrorWatcher(PerfKitConfig config, PerfEventBus events, ScreenshotService screenshots)
        {
            this.config = config;
            this.events = events;
            this.screenshots = screenshots;
            Enabled = config.errorWatcher;
        }

        public bool Enabled { get; set; }
        public int Total { get; private set; }

        public int Distinct
        {
            get { lock (gate) return order.Count; }
        }

        /// <summary>Copy, newest first, for the overlay.</summary>
        public List<Entry> Snapshot(int max)
        {
            var result = new List<Entry>();
            lock (gate)
            {
                for (var i = order.Count - 1; i >= 0 && result.Count < max; i--)
                {
                    var e = order[i];
                    result.Add(new Entry { Hash = e.Hash, Type = e.Type, Message = e.Message, Count = e.Count, FirstTime = e.FirstTime, LastTime = e.LastTime });
                }
            }
            return result;
        }

        public void Begin(PerfSession newSession)
        {
            lock (gate)
            {
                entries.Clear();
                order.Clear();
                Total = 0;
                if (!Enabled)
                    return;
                try
                {
                    var stream = new FileStream(Path.Combine(newSession.Directory, ArtifactSchema.ErrorsFile), FileMode.Create, FileAccess.Write, FileShare.Read);
                    file = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                    session = newSession;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PerfKit] errors.jsonl unavailable: " + e.Message);
                    return;
                }
            }
            Application.logMessageReceivedThreaded += OnLog;
        }

        public void End()
        {
            Application.logMessageReceivedThreaded -= OnLog;
            lock (gate)
            {
                if (file != null)
                {
                    foreach (var e in order)
                    {
                        var w = new PerfJsonWriter();
                        w.BeginObject()
                            .Prop("kind", "count")
                            .Prop("hash", e.Hash)
                            .Prop("count", e.Count)
                            .Prop("firstT", Math.Round(e.FirstTime, 4))
                            .Prop("lastT", Math.Round(e.LastTime, 4))
                            .EndObject();
                        TryWrite(w.ToString());
                    }
                    file.Dispose();
                }
                file = null;
                session = null;
            }
        }

        public void Dispose() => End();

        void OnLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert)
                return;
            if (condition != null && condition.StartsWith("[PerfKit]", StringComparison.Ordinal))
                return;

            bool first;
            Entry entry;
            double now;
            lock (gate)
            {
                var s = session;
                if (s == null || file == null)
                    return;

                now = s.Now;
                Total++;
                var hash = Hash(type, condition, stackTrace);
                if (entries.TryGetValue(hash, out entry))
                {
                    entry.Count++;
                    entry.LastTime = now;
                    return;
                }
                if (entries.Count >= MaxDistinct)
                    return;

                entry = new Entry { Hash = hash, Type = type.ToString(), Message = condition ?? "", Count = 1, FirstTime = now, LastTime = now };
                entries.Add(hash, entry);
                order.Add(entry);
                first = true;

                var w = new PerfJsonWriter();
                w.BeginObject()
                    .Prop("kind", "error")
                    .Prop("t", Math.Round(now, 4))
                    .Prop("hash", hash)
                    .Prop("type", entry.Type)
                    .Prop("message", Truncate(condition, 2000))
                    .Prop("stack", Truncate(stackTrace, MaxStackChars))
                    .EndObject();
                TryWrite(w.ToString());
            }

            if (first)
            {
                events.EmitBuiltin(BuiltinEventIds.ErrorLogged,
                    ("hash", entry.Hash), ("error_type", entry.Type), ("message", Truncate(entry.Message, 200)));
                if (config.screenshotOnError)
                    screenshots?.RequestFromAnyThread("error_" + entry.Hash);
            }
        }

        void TryWrite(string line)
        {
            try
            {
                file?.WriteLine(line);
            }
            catch (Exception)
            {
                // logging from here would recurse into OnLog
            }
        }

        /// <summary>FNV-1a over type + the first stack lines without line numbers (or the message when there is no stack).</summary>
        internal static string Hash(LogType type, string message, string stack)
        {
            var key = new StringBuilder(type.ToString()).Append('|');
            if (!string.IsNullOrEmpty(stack))
            {
                var lines = stack.Split('\n');
                var taken = 0;
                foreach (var raw in lines)
                {
                    var line = raw.Trim();
                    if (line.Length == 0)
                        continue;
                    var at = line.IndexOf(" (at ", StringComparison.Ordinal);
                    key.Append(at >= 0 ? line.Substring(0, at) : line).Append('|');
                    if (++taken >= StackLinesForHash)
                        break;
                }
                // Exceptions: the type of exception is in the first line of the message.
                var firstLine = message ?? "";
                var newline = firstLine.IndexOf('\n');
                if (newline >= 0) firstLine = firstLine.Substring(0, newline);
                var colon = firstLine.IndexOf(':');
                key.Append(colon > 0 ? firstLine.Substring(0, colon) : "");
            }
            else
            {
                // No stack: group by message with every number (any length) replaced by one '#'.
                var inNumber = false;
                foreach (var c in message ?? "")
                {
                    var digit = char.IsDigit(c);
                    if (!digit)
                        key.Append(c);
                    else if (!inNumber)
                        key.Append('#');
                    inNumber = digit;
                }
            }

            uint hash = 2166136261;
            for (var i = 0; i < key.Length; i++)
            {
                hash ^= key[i];
                hash *= 16777619;
            }
            return hash.ToString("x8");
        }

        static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
                return value ?? "";
            return value.Substring(0, max) + "…";
        }
    }
}
