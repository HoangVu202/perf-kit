using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Tab "Chung": module toggles, Start/Stop, live status, and export of the last session.</summary>
    internal sealed class OverlayTabGeneral : IPerfOverlayTab
    {
        readonly PerfKitServices services;
        volatile string exportStatus;
        volatile string lastZip;
        volatile bool exporting;

        public OverlayTabGeneral(PerfKitServices services)
        {
            this.services = services;
        }

        public string Title => "Chung";

        public void Draw(OverlayStyle style)
        {
            var sampler = services.Sampler;
            var catalog = services.Catalog;
            var measuring = services.IsMeasuring;

            GUILayout.Label("PerfKit " + PerfKitInfo.PackageVersion, style.Title);
            GUILayout.Label((Debug.isDebugBuild ? "Development build" : "Release build") + " · " + Application.version, style.Small);
            GUILayout.Space(8);

            // ---- module toggles -----------------------------------------------------------------------------------
            var before = SwitchState();
            var config = services.Config;
            config.autoStartMeasuring = ModuleRow(style, "Tự bắt đầu đo khi mở app", "Mở app là đo ngay, không cần bấm Bắt đầu đo",
                config.autoStartMeasuring, true, null, locked: false,
                note: "Có tác dụng từ lần mở app sau");

            ModuleRow(style, "Frame time và FPS", "Thời gian mỗi frame, FPS, p95/p99", true, true, null, locked: true);

            var markers = catalog.BoundMarkerCount;
            sampler.HitchDetection = ModuleRow(style, "Hitch detection", "Frame chậm bất thường so với median gần nhất",
                sampler.HitchDetection, true,
                markers > 0 ? null : "Không quy trách nhiệm được cho marker (cần development build)",
                locked: measuring, note: markers > 0 ? "Quy trách nhiệm theo " + markers + " marker" : null);

            sampler.GcAndManagedMemory = ModuleRow(style, "GC và managed memory", "Số lần GC, managed heap, alloc mỗi frame",
                sampler.GcAndManagedMemory, true,
                catalog.IsAvailable(Metric.GcAllocPerFrame) ? null : "Alloc mỗi frame cần development build",
                locked: measuring);

            var countersAvailable = catalog.IsAvailable(Metric.DrawCalls) || catalog.IsAvailable(Metric.SystemUsedMemory);
            sampler.DetailedCounters = ModuleRow(style, "Counter chi tiết", "Draw call, batch, tris, memory native/GFX, CPU theo hạng mục",
                sampler.DetailedCounters && countersAvailable, countersAvailable,
                countersAvailable ? null : (Debug.isDebugBuild ? "Counter không có trên bản Unity này" : "Cần development build"),
                locked: measuring);

            var snapshots = services.Snapshots;
            snapshots.Enabled = ModuleRow(style, "Memory snapshot tự động", "Chụp .snap theo rule trong config (event, mỗi N vòng, định kỳ, ngưỡng memory). Chụp tay ở tab Memory không cần bật",
                snapshots.Enabled, SnapshotService.Supported,
                SnapshotService.Supported ? null : "Cần development build", locked: false,
                note: SnapshotRulesNote());

            var watchdog = services.Watchdog;
            watchdog.Enabled = ModuleRow(style, "ANR watchdog", "Main thread đứng quá " + services.Config.freezeThresholdSeconds + " s",
                watchdog.Enabled, true, null, locked: measuring);

            var errors = services.Errors;
            errors.Enabled = ModuleRow(style, "Log lỗi", "Exception/Error gộp theo stack vào errors.jsonl",
                errors.Enabled, true, null, locked: measuring);

            var thermal = services.Thermal;
            thermal.Enabled = ModuleRow(style, "Nhiệt độ máy", "Nhiệt độ pin, trạng thái nhiệt, headroom mỗi " + services.Config.thermalIntervalSeconds + " s",
                thermal.Enabled && ThermalMonitor.Supported, ThermalMonitor.Supported,
                ThermalMonitor.Supported ? null : "Chỉ có trên Android", locked: measuring,
                note: float.IsNaN(thermal.LastBatteryC) ? null
                    : "Gần nhất: pin " + thermal.LastBatteryC.ToString("0.0") + " °C, " + ThermalMonitor.Name(thermal.LastStatus)
                      + (float.IsNaN(thermal.LastHeadroom) ? "" : ", headroom " + thermal.LastHeadroom.ToString("0.00")));

            var sys = services.DeviceStats;
            sys.Enabled = ModuleRow(style, "CPU % / PSS / điện năng", "App CPU %, xung CPU, PSS, RAM máy, dòng điện pin mỗi " + services.Config.systemIntervalSeconds + " s (luồng nền)",
                sys.Enabled && SystemMonitor.Supported, SystemMonitor.Supported,
                SystemMonitor.Supported ? null : "Chỉ có trên Android", locked: measuring,
                note: float.IsNaN(sys.LastAppCpuPct) ? null
                    : "Gần nhất: App CPU " + sys.LastAppCpuPct.ToString("0.0") + " %"
                      + (float.IsNaN(sys.LastPssMB) ? "" : ", PSS " + sys.LastPssMB.ToString("0") + " MB")
                      + (float.IsNaN(sys.LastPowerMW) ? "" : ", " + sys.LastPowerMW.ToString("0") + " mW"));

            var screenshots = services.Screenshots;
            screenshots.Enabled = ModuleRow(style, "Ảnh chụp màn hình", "Ảnh lúc lỗi" + (screenshots.RingEnabled ? ", ảnh gần nhất lúc freeze" : ""),
                screenshots.Enabled, true, null, locked: measuring);

            var profiler = services.Profiler;
            profiler.Enabled = ModuleRow(style, "Profiler sau hitch", "Ghi .raw " + services.Config.profileSeconds + " s sau hitch",
                profiler.Enabled, ProfilerCapture.Supported,
                ProfilerCapture.Supported ? null : (Application.isEditor ? "Không dùng trong Editor" : "Cần development build"),
                locked: measuring);

            // Not locked while measuring: it only opens or closes the control port.
            var remote = services.Remote;
            var remoteOn = remote != null && remote.Running;
            var wantRemote = ModuleRow(style, "Remote control", "Máy tính điều khiển qua USB: perfkit remote status",
                remoteOn, true, remote != null && !remote.Running ? "Không mở được cổng: " + remote.Error : null, locked: false,
                note: remoteOn ? "Đang nghe 127.0.0.1:" + remote.Port : null);
            if (wantRemote != remoteOn)
            {
                config.remoteControl = wantRemote;
                services.SetRemote(wantRemote);
            }

            if (SwitchState() != before)
                services.SaveUserSettings();
            DrawSettingsFooter(style, measuring);

            if (services.PreviousExit != null)
                GUILayout.Label("Lần chạy trước: " + services.PreviousExit.Summary,
                    services.PreviousExit.Abnormal ? style.Reason : style.Small);

            GUILayout.Space(10);

            // ---- start / stop ---------------------------------------------------------------------------------------
            if (!measuring)
            {
                if (GUILayout.Button("Bắt đầu đo", style.BigButton))
                    services.StartMeasuring("manual");
            }
            else
            {
                DrawStatus(style);
                if (GUILayout.Button("Kết thúc đo", style.BigButton))
                    services.StopMeasuring();
            }

            if (!string.IsNullOrEmpty(services.LastError))
                GUILayout.Label("Lỗi: " + services.LastError, style.Reason);

            // ---- last session -------------------------------------------------------------------------------------
            var last = services.LastSessionDirectory;
            if (!measuring && !string.IsNullOrEmpty(last))
            {
                GUILayout.Space(10);
                GUILayout.Label("Phiên vừa đo", style.Label);
                GUILayout.Label(last, style.Small);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Copy đường dẫn", style.Button))
                    GUIUtility.systemCopyBuffer = last;
                GUI.enabled = !exporting;
                if (GUILayout.Button(exporting ? "Đang nén..." : "Export .zip", style.Button))
                    Export(last);
                GUI.enabled = !exporting && lastZip != null && File.Exists(lastZip);
                if (AndroidShare.Supported && GUILayout.Button("Share", style.Button))
                {
                    try { exportStatus = AndroidShare.SaveToDownloadsAndShare(lastZip); }
                    catch (Exception e) { exportStatus = "Share lỗi: " + e.Message; }
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
                if (!string.IsNullOrEmpty(exportStatus))
                    GUILayout.Label(exportStatus, style.Small);
            }
        }

        void DrawStatus(OverlayStyle style)
        {
            var session = services.CurrentSession;
            var sampler = services.Sampler;
            var elapsed = TimeSpan.FromSeconds(session != null ? session.Now : 0);
            GUILayout.Label(
                $"Đang đo {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00} · {sampler.TotalFrames} frame · " +
                $"{sampler.RecentAverageFps():0.0} fps · {sampler.TotalHitches} hitch · {services.Snapshots.Count} snapshot · " +
                $"{services.Errors.Distinct} lỗi · {services.Watchdog.FreezeCount} freeze",
                style.Status);
        }

        string SnapshotRulesNote()
        {
            var rules = services.Config.snapshotRules;
            if (rules == null || rules.Length == 0)
                return "Không có rule, chỉ chụp thủ công";
            var parts = new System.Collections.Generic.List<string>();
            foreach (var rule in rules)
            {
                if (rule != null && rule.enabled)
                    parts.Add(rule.Describe());
            }
            return parts.Count == 0 ? "Mọi rule đang tắt" : "Rule: " + string.Join(", ", parts);
        }

        /// <summary>The persisted switches as bits (no allocation: the overlay draws while measuring).</summary>
        int SwitchState()
        {
            var s = services;
            var bits = 0;
            void Bit(bool on, int i) { if (on) bits |= 1 << i; }
            Bit(s.Config.autoStartMeasuring, 0);
            Bit(s.Sampler.HitchDetection, 1);
            Bit(s.Sampler.GcAndManagedMemory, 2);
            Bit(s.Sampler.DetailedCounters, 3);
            Bit(s.Snapshots.Enabled, 4);
            Bit(s.Watchdog.Enabled, 5);
            Bit(s.Errors.Enabled, 6);
            Bit(s.Screenshots.Enabled, 7);
            Bit(s.Profiler.Enabled, 8);
            Bit(s.Config.remoteControl, 9);
            Bit(s.Thermal.Enabled, 10);
            Bit(s.DeviceStats.Enabled, 11);
            return bits;
        }

        void DrawSettingsFooter(OverlayStyle style, bool measuring)
        {
            if (!string.IsNullOrEmpty(services.SettingsError))
                GUILayout.Label("Không lưu được cài đặt: " + services.SettingsError, style.Reason);
            else
                GUILayout.Label(services.UsingSavedSettings
                    ? "Cài đặt đang lưu trên máy (settings.json), giữ cho lần mở app sau"
                    : "Đang dùng cài đặt của config. Đổi công tắc nào sẽ được lưu lại cho lần sau", style.Small);
            if (services.UsingSavedSettings)
            {
                GUI.enabled = !measuring;
                if (GUILayout.Button("Về mặc định của config", style.Button))
                    services.ResetUserSettings();
                GUI.enabled = true;
            }
        }

        /// <returns>The new toggle value.</returns>
        static bool ModuleRow(OverlayStyle style, string title, string description, bool value, bool available,
            string reason, bool locked, string note = null)
        {
            GUI.enabled = available && !locked;
            // The default skin draws checked and unchecked boxes almost alike at this size, so the state is also written.
            var on = value && available;
            var result = GUILayout.Toggle(on, " " + title + (on ? "  · BẬT" : "  · tắt"), style.Toggle);
            GUI.enabled = true;
            GUILayout.Label(description, style.Small);
            if (!string.IsNullOrEmpty(reason))
                GUILayout.Label(reason, style.Reason);
            else if (!string.IsNullOrEmpty(note))
                GUILayout.Label(note, style.Small);
            GUILayout.Space(4);
            return available ? result : value;
        }

        void Export(string sessionDirectory)
        {
            exporting = true;
            exportStatus = null;
            Task.Run(() =>
            {
                try
                {
                    var zip = sessionDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + ".zip";
                    if (File.Exists(zip))
                        File.Delete(zip);
                    ZipFile.CreateFromDirectory(sessionDirectory, zip, System.IO.Compression.CompressionLevel.Optimal, includeBaseDirectory: true);
                    lastZip = zip;
                    exportStatus = "Đã tạo " + zip;
                }
                catch (Exception e)
                {
                    exportStatus = "Export lỗi: " + e.Message;
                }
                finally
                {
                    exporting = false;
                }
            });
        }
    }
}
