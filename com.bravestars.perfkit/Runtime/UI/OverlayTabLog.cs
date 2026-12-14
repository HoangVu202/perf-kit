using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Tab "Log": distinct errors of the session, the previous exit, and the tool's own messages.</summary>
    internal sealed class OverlayTabLog : IPerfOverlayTab
    {
        const int ErrorsShown = 15;
        const int LinesShown = 40;

        readonly PerfKitServices services;

        public OverlayTabLog(PerfKitServices services)
        {
            this.services = services;
        }

        public string Title => "Log";

        public void Draw(OverlayStyle style)
        {
            var errors = services.Errors;
            GUILayout.Label("Lỗi: " + errors.Distinct + " loại, " + errors.Total + " lần" + (errors.Enabled ? "" : " (module tắt)"), style.Label);
            foreach (var e in errors.Snapshot(ErrorsShown))
            {
                var firstLine = e.Message;
                var newline = firstLine.IndexOf('\n');
                if (newline >= 0)
                    firstLine = firstLine.Substring(0, newline);
                GUILayout.Label("×" + e.Count + " " + e.Type + ": " + firstLine, style.Reason);
            }

            var exit = services.PreviousExit;
            if (exit != null)
            {
                GUILayout.Space(8);
                GUILayout.Label("Lần chạy trước", style.Label);
                GUILayout.Label(exit.Summary, exit.Abnormal ? style.Reason : style.Small);
                if (!string.IsNullOrEmpty(exit.SessionDirectory))
                    GUILayout.Label("Ghi vào " + exit.SessionDirectory, style.Small);
            }

            var remote = services.Remote;
            if (remote != null)
            {
                GUILayout.Space(8);
                GUILayout.Label(remote.Running ? "Remote: 127.0.0.1:" + remote.Port : "Remote lỗi: " + remote.Error,
                    remote.Running ? style.Small : style.Reason);
            }

            GUILayout.Space(8);
            GUILayout.Label("PerfKit", style.Label);
            foreach (var line in services.Log.Recent(LinesShown))
                GUILayout.Label(line, style.Small);
        }
    }
}
