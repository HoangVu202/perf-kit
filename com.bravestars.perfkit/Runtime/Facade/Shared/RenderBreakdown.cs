// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
namespace Bravestars.Perf
{
    /// <summary>
    /// Where rendering time goes, per frame, from profiler markers (development builds only). Two stacks: the main
    /// thread preparing the frame (culling, render queue, opaque and transparent passes) and the render thread executing
    /// it (draw commands, UI overlay, waiting for the GPU to present, waiting for the main thread). SetPass and batch
    /// submission run inside the main-thread passes, so they are reported apart and never stacked.
    /// </summary>
    public static class RenderBreakdown
    {
        public enum Thread
        {
            /// <summary>Samples of the main thread only.</summary>
            Main,
            /// <summary>Samples of every thread minus those of the main thread: the render thread (graphics jobs aside).</summary>
            Render,
        }

        public sealed class Item
        {
            public readonly string Id;
            /// <summary>frames.csv column.</summary>
            public readonly string Column;
            public readonly string Label;
            public readonly Thread Source;
            /// <summary>Runs inside another item of the same thread: shown apart, never stacked.</summary>
            public readonly bool Nested;
            /// <summary>Markers summed (every one the build has).</summary>
            public readonly string[] Markers;

            public Item(string id, string label, Thread source, bool nested, params string[] markers)
            {
                Id = id;
                Column = "rb_" + id + "_ms";
                Label = label;
                Source = source;
                Nested = nested;
                Markers = markers;
            }
        }

        // Appended only: frames.csv columns follow this order.
        public static readonly Item[] All =
        {
            new Item("cull", "Culling", Thread.Main, false, "Culling"),
            new Item("queue", "Dựng hàng đợi render", Thread.Main, false, "CullResults.CreateSharedRendererScene"),
            new Item("opaque", "Lượt vẽ vật đặc (sắp xếp + SetPass + draw call)", Thread.Main, false, "Render.OpaqueGeometry"),
            new Item("transparent", "Lượt vẽ vật trong suốt (sắp xếp + SetPass + draw call)", Thread.Main, false, "Render.TransparentGeometry"),
            new Item("setpass", "SetPass (đổi shader / material)", Thread.Main, true, "Material.SetPassFast", "Material.SetPassUncached"),
            new Item("batch", "Ghi lệnh draw call (CPU)", Thread.Main, true, "Batch.DrawInstanced", "Batch.DrawStatic", "Batch.DrawDynamic"),
            new Item("rt_draw", "Driver thực thi draw call", Thread.Render, false, "Camera.Render"),
            new Item("rt_ui", "UI overlay", Thread.Render, false, "UI.RenderOverlays"),
            new Item("rt_gpu", "Chờ GPU vẽ xong (present)", Thread.Render, false, "Gfx.PresentFrame"),
            new Item("rt_idle", "Chờ main thread gửi lệnh", Thread.Render, false, "Gfx.WaitForGfxCommandsFromMainThread"),
        };

        public static int Count => All.Length;
    }
}
