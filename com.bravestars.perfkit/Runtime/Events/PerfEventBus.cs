using System;
using System.Collections.Concurrent;

namespace Bravestars.Perf
{
    /// <summary>
    /// Receives events from any thread, queues them, and writes them to events.jsonl on the main thread
    /// (<see cref="Drain"/>), then notifies subscribers. Events raised while not measuring are dropped.
    /// </summary>
    internal sealed class PerfEventBus
    {
        struct Pending
        {
            public double Time;
            public string Type;
            public string Id;
            public (string key, object value)[] Payload;
        }

        readonly ConcurrentQueue<Pending> queue = new ConcurrentQueue<Pending>();
        volatile bool accepting;
        Func<double> clock;
        PerfWriter writer;

        /// <summary>Main thread, after the line was written: (type, id).</summary>
        public event Action<string, string> Raised;

        public int WrittenCount { get; private set; }

        public void Attach(PerfWriter target, Func<double> sessionClock)
        {
            writer = target;
            clock = sessionClock;
            WrittenCount = 0;
            accepting = true;
        }

        /// <summary>Stops accepting, writes what is queued, and releases the writer.</summary>
        public void Detach(int frame)
        {
            accepting = false;
            Drain(frame);
            writer = null;
            clock = null;
        }

        public void Emit(string type, string id, (string key, object value)[] payload)
        {
            if (!accepting || string.IsNullOrEmpty(id))
                return;
            var c = clock;
            queue.Enqueue(new Pending { Time = c != null ? c() : 0, Type = type, Id = id, Payload = payload });
        }

        public void EmitBuiltin(string id, params (string key, object value)[] payload) => Emit(PerfEventTypes.Builtin, id, payload);

        public void EmitTool(string id, params (string key, object value)[] payload) => Emit(PerfEventTypes.Tool, id, payload);

        /// <summary>Main thread only. <paramref name="frame"/> is stamped on every drained event.</summary>
        public void Drain(int frame)
        {
            while (queue.TryDequeue(out var e))
            {
                if (writer == null)
                    continue;

                writer.WriteEventLine(Format(frame, e));
                WrittenCount++;
                Raised?.Invoke(e.Type, e.Id);
            }
        }

        static string Format(int frame, in Pending e)
        {
            var w = new PerfJsonWriter();
            w.BeginObject()
                .Prop("t", Math.Round(e.Time, 4))
                .Prop("frame", frame)
                .Prop("type", e.Type)
                .Prop("id", e.Id);

            if (e.Payload != null)
            {
                foreach (var (key, value) in e.Payload)
                {
                    if (string.IsNullOrEmpty(key))
                        continue;
                    var safeKey = key == "t" || key == "frame" || key == "type" || key == "id" ? "p_" + key : key;
                    w.PropObject(safeKey, value);
                }
            }

            w.EndObject();
            return w.ToString();
        }
    }
}
