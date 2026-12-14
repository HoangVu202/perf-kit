using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;

namespace Bravestars.Perf
{
    public enum Metric
    {
        MainThreadTime,
        RenderThreadTime,
        GcAllocPerFrame,
        GcAllocCountPerFrame,
        SystemUsedMemory,
        TotalReservedMemory,
        GcReservedMemory,
        GfxUsedMemory,
        DrawCalls,
        SetPassCalls,
        Batches,
        Triangles,
        Vertices,
    }

    /// <summary>
    /// The only place that knows profiler counter names. Binds each <see cref="Metric"/> to the first available
    /// candidate name, so differences between Unity versions and build types stay here. On release builds most
    /// metrics are unavailable — that is expected, not an error.
    /// </summary>
    public sealed class CounterCatalog : IDisposable
    {
        public static readonly int MetricCount = Enum.GetValues(typeof(Metric)).Length;

        // Candidate names per metric, in priority order.
        static readonly string[][] Candidates =
        {
            // "CPU ... Frame Time" counters report 0 unless Frame Timing Stats is enabled, so the root markers go first.
            new[] { "Main Thread", "CPU Main Thread Frame Time" },
            new[] { "Render Thread", "CPU Render Thread Frame Time" },
            new[] { "GC Allocated In Frame" },
            new[] { "GC Allocation In Frame Count" },
            new[] { "System Used Memory" },
            new[] { "Total Reserved Memory" },
            new[] { "GC Reserved Memory" },
            new[] { "Gfx Used Memory" },
            new[] { "Draw Calls Count" },
            new[] { "SetPass Calls Count" },
            new[] { "Batches Count" },
            new[] { "Triangles Count" },
            new[] { "Vertices Count" },
        };

        public struct Binding
        {
            public Metric Metric;
            public bool Bound;
            public string Name;
            public ProfilerMarkerDataUnit Unit;
        }

        public struct MarkerValue
        {
            public string Name;
            public float Ms;
        }

        struct Marker
        {
            public string Name;
            public ProfilerRecorderHandle Handle;
            public ProfilerRecorder Recorder;
        }

        readonly Binding[] bindings = new Binding[MetricCount];
        readonly ProfilerRecorderHandle[] handles = new ProfilerRecorderHandle[MetricCount];
        readonly ProfilerRecorder[] recorders = new ProfilerRecorder[MetricCount];
        readonly List<Marker> markers = new List<Marker>();
        // One entry per bound marker group of a CPU category (CpuCategories); Name is the bound alternative.
        readonly List<Marker>[] cpuGroups = new List<Marker>[CpuCategories.Count];

        // RenderBreakdown items: every bound marker with a main-thread-only recorder, plus an all-threads one for
        // render-thread items (render thread = all threads - main thread).
        struct RenderMarker
        {
            public string Name;
            public ProfilerRecorderHandle Handle;
            public ProfilerRecorder Main;
            public ProfilerRecorder All;
        }

        readonly List<RenderMarker>[] renderItems = new List<RenderMarker>[RenderBreakdown.Count];
        string[] wantedMarkers = Array.Empty<string>();
        bool recording;

        public CounterCatalog()
        {
            for (var i = 0; i < MetricCount; i++)
                bindings[i] = new Binding { Metric = (Metric)i };
            for (var c = 0; c < cpuGroups.Length; c++)
                cpuGroups[c] = new List<Marker>();
            for (var r = 0; r < renderItems.Length; r++)
                renderItems[r] = new List<RenderMarker>();
        }

        /// <summary>
        /// Ms of the previous frame spent in a <see cref="RenderBreakdown"/> item (on its thread). -1 when unavailable.
        /// </summary>
        public float GetRenderMs(int item)
        {
            var bound = renderItems[item];
            if (!recording || bound.Count == 0)
                return -1f;
            var renderThread = RenderBreakdown.All[item].Source == RenderBreakdown.Thread.Render;
            long sum = 0;
            for (var m = 0; m < bound.Count; m++)
            {
                var main = bound[m].Main.Valid ? bound[m].Main.LastValue : 0;
                if (!renderThread)
                    sum += main;
                else if (bound[m].All.Valid)
                    sum += Math.Max(0, bound[m].All.LastValue - main);
            }
            return sum / 1_000_000f;
        }

        /// <summary>True when at least one marker of the category is bound (development builds only).</summary>
        public bool IsCpuCategoryAvailable(int category) => cpuGroups[category].Count > 0;

        /// <summary>Main-thread ms of the previous frame spent in the category. -1 when unavailable.</summary>
        public float GetCpuMs(int category)
        {
            var groups = cpuGroups[category];
            if (!recording || groups.Count == 0)
                return -1f;
            long sum = 0;
            for (var g = 0; g < groups.Count; g++)
            {
                if (groups[g].Recorder.Valid)
                    sum += groups[g].Recorder.LastValue;
            }
            return sum / 1_000_000f;
        }

        public bool IsRecording => recording;
        public int BoundMarkerCount => markers.Count;
        public IReadOnlyList<Binding> Bindings => bindings;

        public bool IsAvailable(Metric metric) => bindings[(int)metric].Bound;
        internal bool IsRunning(Metric metric) => recording && recorders[(int)metric].Valid && recorders[(int)metric].IsRunning;

        /// <summary>
        /// Looks up available counters and markers. Already bound ones are kept, so calling it again (e.g. a few
        /// seconds after measuring starts) only adds late registrations. Allocates; never call per frame.
        /// </summary>
        public void Scan(string[] hitchMarkers)
        {
            if (hitchMarkers != null)
                wantedMarkers = hitchMarkers;

            Dictionary<string, ProfilerRecorderHandle> byName;
            try
            {
                var available = new List<ProfilerRecorderHandle>(4096);
                ProfilerRecorderHandle.GetAvailable(available);
                byName = new Dictionary<string, ProfilerRecorderHandle>(available.Count);
                foreach (var h in available)
                {
                    var name = ProfilerRecorderHandle.GetDescription(h).Name;
                    if (!string.IsNullOrEmpty(name) && !byName.ContainsKey(name))
                        byName.Add(name, h);
                }
            }
            catch (Exception)
            {
                return; // profiler API unavailable here: nothing binds, the sampler uses its fallbacks
            }

            for (var i = 0; i < MetricCount; i++)
            {
                if (bindings[i].Bound)
                    continue;

                foreach (var candidate in Candidates[i])
                {
                    if (!byName.TryGetValue(candidate, out var handle))
                        continue;

                    handles[i] = handle;
                    bindings[i].Bound = true;
                    bindings[i].Name = candidate;
                    bindings[i].Unit = ProfilerRecorderHandle.GetDescription(handle).UnitType;
                    if (recording)
                        recorders[i] = StartRecorder(handle);
                    break;
                }
            }

            foreach (var wanted in wantedMarkers)
            {
                if (string.IsNullOrEmpty(wanted) || HasMarker(wanted) || !byName.TryGetValue(wanted, out var handle))
                    continue;
                markers.Add(new Marker
                {
                    Name = wanted,
                    Handle = handle,
                    Recorder = recording ? StartRecorder(handle) : default,
                });
            }

            for (var c = 0; c < cpuGroups.Length; c++)
            {
                foreach (var group in CpuCategories.All[c].Groups)
                {
                    if (HasGroup(cpuGroups[c], group))
                        continue;
                    foreach (var candidate in group)
                    {
                        if (!byName.TryGetValue(candidate, out var handle))
                            continue;
                        // Main thread only: Camera.Render also runs on the render thread, which is not main-thread time.
                        cpuGroups[c].Add(new Marker
                        {
                            Name = candidate,
                            Handle = handle,
                            Recorder = recording ? StartRecorder(handle, mainThreadOnly: true) : default,
                        });
                        break;
                    }
                }
            }
            ScanRender(byName);
        }

        void ScanRender(Dictionary<string, ProfilerRecorderHandle> byName)
        {
            for (var r = 0; r < renderItems.Length; r++)
            {
                var item = RenderBreakdown.All[r];
                foreach (var name in item.Markers)
                {
                    if (HasRenderMarker(renderItems[r], name) || !byName.TryGetValue(name, out var handle))
                        continue;
                    var marker = new RenderMarker { Name = name, Handle = handle };
                    if (recording)
                        StartRenderMarker(ref marker, item);
                    renderItems[r].Add(marker);
                }
            }
        }

        static bool HasRenderMarker(List<RenderMarker> bound, string name)
        {
            foreach (var m in bound)
            {
                if (m.Name == name)
                    return true;
            }
            return false;
        }

        static void StartRenderMarker(ref RenderMarker marker, RenderBreakdown.Item item)
        {
            marker.Main = StartRecorder(marker.Handle, mainThreadOnly: true);
            marker.All = item.Source == RenderBreakdown.Thread.Render ? StartRecorder(marker.Handle) : default;
        }

        static void StopRenderMarker(ref RenderMarker marker)
        {
            if (marker.Main.Valid)
                marker.Main.Dispose();
            if (marker.All.Valid)
                marker.All.Dispose();
            marker.Main = default;
            marker.All = default;
        }

        static bool HasGroup(List<Marker> bound, string[] group)
        {
            foreach (var m in bound)
            {
                if (Array.IndexOf(group, m.Name) >= 0)
                    return true;
            }
            return false;
        }

        public void StartRecording()
        {
            if (recording)
                return;

            for (var i = 0; i < MetricCount; i++)
            {
                if (bindings[i].Bound)
                    recorders[i] = StartRecorder(handles[i]);
            }

            for (var m = 0; m < markers.Count; m++)
            {
                var marker = markers[m];
                marker.Recorder = StartRecorder(marker.Handle);
                markers[m] = marker;
            }

            foreach (var groups in cpuGroups)
            {
                for (var g = 0; g < groups.Count; g++)
                {
                    var marker = groups[g];
                    marker.Recorder = StartRecorder(marker.Handle, mainThreadOnly: true);
                    groups[g] = marker;
                }
            }

            for (var r = 0; r < renderItems.Length; r++)
            {
                var bound = renderItems[r];
                for (var m = 0; m < bound.Count; m++)
                {
                    var marker = bound[m];
                    StartRenderMarker(ref marker, RenderBreakdown.All[r]);
                    bound[m] = marker;
                }
            }

            recording = true;
        }

        public void StopRecording()
        {
            for (var i = 0; i < MetricCount; i++)
            {
                if (recorders[i].Valid)
                    recorders[i].Dispose();
                recorders[i] = default;
            }

            for (var m = 0; m < markers.Count; m++)
            {
                var marker = markers[m];
                if (marker.Recorder.Valid)
                    marker.Recorder.Dispose();
                marker.Recorder = default;
                markers[m] = marker;
            }

            foreach (var groups in cpuGroups)
            {
                for (var g = 0; g < groups.Count; g++)
                {
                    var marker = groups[g];
                    if (marker.Recorder.Valid)
                        marker.Recorder.Dispose();
                    marker.Recorder = default;
                    groups[g] = marker;
                }
            }

            foreach (var bound in renderItems)
            {
                for (var m = 0; m < bound.Count; m++)
                {
                    var marker = bound[m];
                    StopRenderMarker(ref marker);
                    bound[m] = marker;
                }
            }

            recording = false;
        }

        /// <summary>Value for the previous frame, converted to ms for time metrics. -1 when unavailable.</summary>
        public float GetMs(Metric metric)
        {
            var i = (int)metric;
            if (!recording || !recorders[i].Valid)
                return -1f;
            var raw = recorders[i].LastValue;
            return bindings[i].Unit == ProfilerMarkerDataUnit.TimeNanoseconds ? raw / 1_000_000f : raw;
        }

        /// <summary>Value for the previous frame (bytes or count). -1 when unavailable.</summary>
        public long GetLong(Metric metric)
        {
            var i = (int)metric;
            if (!recording || !recorders[i].Valid)
                return -1;
            return recorders[i].LastValue;
        }

        /// <summary>
        /// Fills <paramref name="top"/> with the most expensive markers of the previous frame, descending.
        /// Returns how many entries were filled. No allocation.
        /// </summary>
        public int GetTopMarkers(MarkerValue[] top)
        {
            var filled = 0;
            for (var m = 0; m < markers.Count; m++)
            {
                var recorder = markers[m].Recorder;
                if (!recorder.Valid)
                    continue;
                var ms = recorder.LastValue / 1_000_000f;
                if (ms <= 0f)
                    continue;
                if (filled == top.Length && ms <= top[filled - 1].Ms)
                    continue;

                var pos = filled < top.Length ? filled++ : top.Length - 1;
                while (pos > 0 && top[pos - 1].Ms < ms)
                {
                    top[pos] = top[pos - 1];
                    pos--;
                }
                top[pos] = new MarkerValue { Name = markers[m].Name, Ms = ms };
            }

            return filled;
        }

        public void WriteBindingsJson(PerfJsonWriter w)
        {
            w.BeginArray();
            foreach (var b in bindings)
            {
                w.BeginObject()
                    .Prop("metric", b.Metric.ToString())
                    .Prop("bound", b.Bound)
                    .Name("name").Value(b.Bound ? b.Name : null)
                    .Name("unit").Value(b.Bound ? b.Unit.ToString() : null)
                    .EndObject();
            }
            w.EndArray();
        }

        public void WriteMarkersJson(PerfJsonWriter w)
        {
            w.BeginObject();
            w.Name("bound").BeginArray();
            foreach (var m in markers)
                w.Value(m.Name);
            w.EndArray();
            w.Name("missing").BeginArray();
            foreach (var wanted in wantedMarkers)
            {
                if (!string.IsNullOrEmpty(wanted) && !HasMarker(wanted))
                    w.Value(wanted);
            }
            w.EndArray();
            w.EndObject();
        }

        /// <summary>{ "scripts": ["Update.ScriptRunBehaviourUpdate", ...], ... }: the markers each CPU category sums.</summary>
        public void WriteCpuCategoriesJson(PerfJsonWriter w)
        {
            w.BeginObject();
            for (var c = 0; c < cpuGroups.Length; c++)
            {
                w.Name(CpuCategories.All[c].Id).BeginArray();
                foreach (var m in cpuGroups[c])
                    w.Value(m.Name);
                w.EndArray();
            }
            w.EndObject();
        }

        /// <summary>{ "cull": ["Culling"], ... }: the markers each RenderBreakdown item sums (empty = not in this build).</summary>
        public void WriteRenderBreakdownJson(PerfJsonWriter w)
        {
            w.BeginObject();
            for (var r = 0; r < renderItems.Length; r++)
            {
                w.Name(RenderBreakdown.All[r].Id).BeginArray();
                foreach (var m in renderItems[r])
                    w.Value(m.Name);
                w.EndArray();
            }
            w.EndObject();
        }

        public void Dispose()
        {
            StopRecording();
            markers.Clear();
            foreach (var groups in cpuGroups)
                groups.Clear();
            foreach (var bound in renderItems)
                bound.Clear();
        }

        bool HasMarker(string name)
        {
            foreach (var m in markers)
            {
                if (m.Name == name)
                    return true;
            }
            return false;
        }

        static ProfilerRecorder StartRecorder(ProfilerRecorderHandle handle, bool mainThreadOnly = false)
        {
            // Default is only SumAllSamplesInFrame | WrapAroundWhenCapacityReached: without StartImmediately the recorder
            // never runs and LastValue stays 0. Recorders are started on the main thread, so CollectOnlyOnCurrentThread
            // keeps the main thread's samples only.
            var options = ProfilerRecorderOptions.Default | ProfilerRecorderOptions.StartImmediately;
            if (mainThreadOnly)
                options |= ProfilerRecorderOptions.CollectOnlyOnCurrentThread;
            return new ProfilerRecorder(handle, 1, options);
        }
    }
}
