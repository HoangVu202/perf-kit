using System;
using System.IO;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Tab "Memory": live memory counters, manual snapshot, memory at the end of each scenario loop.</summary>
    internal sealed class OverlayTabMemory : IPerfOverlayTab
    {
        const int LoopsShown = 12;

        readonly PerfKitServices services;
        string status;

        public OverlayTabMemory(PerfKitServices services)
        {
            this.services = services;
        }

        public string Title => "Memory";

        public void Draw(OverlayStyle style)
        {
            var catalog = services.Catalog;
            var measuring = services.IsMeasuring;

            GUILayout.Label("Hiện tại", style.Label);
            Row(style, "Managed heap", GC.GetTotalMemory(false));
            if (measuring)
            {
                Row(style, "System used", catalog.GetLong(Metric.SystemUsedMemory));
                Row(style, "Total reserved", catalog.GetLong(Metric.TotalReservedMemory));
                Row(style, "GC reserved", catalog.GetLong(Metric.GcReservedMemory));
                Row(style, "GFX used", catalog.GetLong(Metric.GfxUsedMemory));
            }
            else
            {
                GUILayout.Label("Counter native/GFX chỉ đọc khi đang đo.", style.Small);
            }

            GUILayout.Space(10);
            var snapshots = services.Snapshots;
            GUILayout.Label("Snapshot: " + snapshots.Count + (snapshots.Busy ? " · đang chụp" : "") +
                            (snapshots.PendingCount > 0 ? " · chờ cuối step " + snapshots.PendingCount : ""), style.Label);
            GUI.enabled = measuring && SnapshotService.Supported && !snapshots.Busy;
            if (GUILayout.Button("Chụp snapshot ngay", style.Button))
                status = snapshots.TryRequest("manual", SnapshotTiming.Immediate, CaptureDepth.Full, null, out var error) ? null : error;
            GUI.enabled = true;
            if (!SnapshotService.Supported)
                GUILayout.Label("Cần development build.", style.Reason);
            else if (!measuring)
                GUILayout.Label("Bắt đầu đo để chụp (file nằm trong thư mục session).", style.Small);
            if (SnapshotService.Supported && Application.isEditor)
                GUILayout.Label("Trong Editor, snapshot chứa cả bộ nhớ của Editor: vài GB mỗi file và không đại diện cho máy thật.", style.Reason);
            if (!string.IsNullOrEmpty(snapshots.LastPath))
                GUILayout.Label(Path.GetFileName(snapshots.LastPath), style.Small);
            var message = status ?? snapshots.LastError;
            if (!string.IsNullOrEmpty(message))
                GUILayout.Label(message, style.Reason);

            var session = services.CurrentSession;
            if (session == null || session.Loops.Count == 0)
                return;

            GUILayout.Space(10);
            GUILayout.Label("Cuối mỗi vòng (system used / managed)", style.Label);
            var loops = session.Loops;
            for (var i = Math.Max(0, loops.Count - LoopsShown); i < loops.Count; i++)
            {
                var loop = loops[i];
                GUILayout.Label("vòng " + loop.Index + ": " + Mb(loop.SystemUsedBytes) + " / " + Mb(loop.ManagedHeapBytes) + (loop.Failed ? " · lỗi" : ""),
                    loop.Failed ? style.Reason : style.Small);
            }
        }

        static void Row(OverlayStyle style, string name, long bytes)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(name, style.Small, GUILayout.Width(180));
            GUILayout.Label(Mb(bytes), style.Label);
            GUILayout.EndHorizontal();
        }

        static string Mb(long bytes) => bytes < 0 ? "n/a" : (bytes / (1024.0 * 1024.0)).ToString("0.0") + " MB";
    }
}
