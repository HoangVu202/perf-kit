using System;
using System.Collections.Generic;

namespace Bravestars.Perf
{
    /// <summary>Recent tool messages (scenario progress, command failures) shown on the Log tab. Thread-safe.</summary>
    internal sealed class PerfLogBuffer
    {
        readonly object gate = new object();
        readonly string[] lines;
        int next;
        int count;

        public PerfLogBuffer(int capacity = 200)
        {
            lines = new string[Math.Max(10, capacity)];
        }

        public void Add(string message)
        {
            var line = DateTime.Now.ToString("HH:mm:ss") + "  " + message;
            lock (gate)
            {
                lines[next] = line;
                next = (next + 1) % lines.Length;
                if (count < lines.Length)
                    count++;
            }
        }

        /// <summary>Newest first.</summary>
        public List<string> Recent(int max)
        {
            var result = new List<string>();
            lock (gate)
            {
                for (var i = 0; i < count && i < max; i++)
                    result.Add(lines[(next - 1 - i + lines.Length) % lines.Length]);
            }
            return result;
        }
    }
}
