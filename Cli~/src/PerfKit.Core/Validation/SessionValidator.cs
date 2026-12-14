using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;

namespace PerfKit.Cli.Validation
{
    public enum Severity { Error, Warning }

    public sealed record ValidationIssue(Severity Severity, string Code, string Message, string? File);

    public sealed record ValidationReport(string? SessionDir, IReadOnlyList<ValidationIssue> Issues)
    {
        public bool IsValid => Issues.All(i => i.Severity != Severity.Error);
    }

    /// <summary>Checks that a session folder is usable by the analyzer. Never throws for bad content: every problem is an issue.</summary>
    public static class SessionValidator
    {
        /// <summary>Walks up from a file or folder until a directory holding meta.json; null when none.</summary>
        public static string? FindSessionDir(string path)
        {
            var full = Path.GetFullPath(path);
            string? dir = File.Exists(full) ? Path.GetDirectoryName(full) : full;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, ArtifactSchema.MetaFile)))
                    return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        public static ValidationReport Validate(string anyPathInsideSession)
        {
            var issues = new List<ValidationIssue>();
            var dir = FindSessionDir(anyPathInsideSession);
            if (dir == null)
            {
                issues.Add(new(Severity.Error, "no_session", $"Không tìm thấy session (thư mục có {ArtifactSchema.MetaFile}) từ '{anyPathInsideSession}'.", null));
                return new ValidationReport(null, issues);
            }

            var meta = ReadMeta(dir, issues);
            if (meta != null)
                CheckMeta(meta, issues);
            CheckFrames(dir, issues);
            foreach (var name in new[] { ArtifactSchema.EventsFile, ArtifactSchema.ErrorsFile, ArtifactSchema.WatchdogFile })
                CheckJsonLines(dir, name, issues);

            if (meta != null && meta["scenarioId"] is JsonValue && !File.Exists(Path.Combine(dir, ArtifactSchema.StepsFile)))
                issues.Add(new(Severity.Warning, "steps_missing", $"Session chạy kịch bản nhưng thiếu {ArtifactSchema.StepsFile}.", ArtifactSchema.StepsFile));
            if (File.Exists(Path.Combine(dir, ArtifactSchema.AliveFlagFile)))
                issues.Add(new(Severity.Warning, "alive_flag", "Còn alive.flag: app có thể đã bị tắt/crash khi đang đo.", ArtifactSchema.AliveFlagFile));
            CheckSnapshots(dir, issues);
            return new ValidationReport(dir, issues);
        }

        static JsonObject? ReadMeta(string dir, List<ValidationIssue> issues)
        {
            try
            {
                var node = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, ArtifactSchema.MetaFile)));
                if (node is JsonObject o)
                    return o;
                issues.Add(new(Severity.Error, "meta_unreadable", "meta.json không phải đối tượng JSON.", ArtifactSchema.MetaFile));
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            {
                issues.Add(new(Severity.Error, "meta_unreadable", "Không đọc được meta.json: " + e.Message, ArtifactSchema.MetaFile));
            }
            return null;
        }

        static void CheckMeta(JsonObject meta, List<ValidationIssue> issues)
        {
            if (meta["schemaVersion"] is JsonValue sv && sv.TryGetValue<int>(out var schema) && schema > ArtifactSchema.SchemaVersion)
                issues.Add(new(Severity.Error, "schema_unsupported", $"Schema {schema} mới hơn bản hỗ trợ ({ArtifactSchema.SchemaVersion}); cập nhật perfkit.", ArtifactSchema.MetaFile));
            if (Bool(meta, "isEditor") == true)
                issues.Add(new(Severity.Warning, "editor_session", "Session đo trong Editor, số liệu không đại diện cho máy thật.", ArtifactSchema.MetaFile));
            if (Bool(meta, "isDevelopmentBuild") == false)
                issues.Add(new(Severity.Warning, "release_build", "Bản release (không phải development build): thiếu nhiều số liệu CPU/GPU.", ArtifactSchema.MetaFile));
            if (meta["scenarioResult"] is JsonValue r && r.TryGetValue<string>(out var res) && res == "aborted")
                issues.Add(new(Severity.Warning, "scenario_aborted", "Kịch bản bị dừng giữa chừng.", ArtifactSchema.MetaFile));
        }

        static bool? Bool(JsonObject o, string name) =>
            o[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

        static void CheckFrames(string dir, List<ValidationIssue> issues)
        {
            const string file = ArtifactSchema.FramesFile;
            var path = Path.Combine(dir, file);
            if (!File.Exists(path))
            {
                issues.Add(new(Severity.Error, "frames_missing", "Thiếu frames.csv.", file));
                return;
            }

            // original columns up to and including "flags"; later columns are optional
            var baseCount = Array.IndexOf(ArtifactSchema.FrameColumns, "flags") + 1;
            var endsWithNewline = EndsWithNewline(path);
            using var reader = new StreamReader(path);
            var header = reader.ReadLine()?.Split(',');
            if (header == null || header.Length < baseCount || !header.Take(baseCount).SequenceEqual(ArtifactSchema.FrameColumns.Take(baseCount)))
            {
                issues.Add(new(Severity.Error, "frames_header", "Header frames.csv không khớp các cột chuẩn.", file));
                return;
            }

            var rowNo = 1;
            var badRowReported = false;
            var timeReported = false;
            var prevT = double.NegativeInfinity;
            var line = reader.ReadLine();
            while (line != null)
            {
                rowNo++;
                var next = reader.ReadLine();
                if (!TryParseRow(line, header.Length, out var t))
                {
                    if (next == null && !endsWithNewline)
                        issues.Add(new(Severity.Warning, "frames_truncated_tail", "Dòng cuối frames.csv bị cắt dở (app dừng đột ngột).", file));
                    else if (!badRowReported)
                    {
                        badRowReported = true;
                        issues.Add(new(Severity.Error, "frames_row", $"Dòng {rowNo} của frames.csv sai số cột hoặc frame/t không đọc được.", file));
                    }
                }
                else
                {
                    if (t < prevT && !timeReported)
                    {
                        timeReported = true;
                        issues.Add(new(Severity.Error, "time_not_increasing", $"Cột t giảm tại dòng {rowNo} của frames.csv.", file));
                    }
                    prevT = t;
                }
                line = next;
            }
        }

        static bool TryParseRow(string line, int columns, out double t)
        {
            t = 0;
            var f = line.Split(',');
            return f.Length == columns
                   && long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                   && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t);
        }

        static void CheckJsonLines(string dir, string name, List<ValidationIssue> issues)
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path))
                return;
            var text = File.ReadAllText(path);
            if (text.Length == 0 || text[^1] == '\n')
                return;
            var last = text[(text.LastIndexOf('\n') + 1)..];
            if (string.IsNullOrWhiteSpace(last))
                return;
            try
            {
                using var doc = JsonDocument.Parse(last);
            }
            catch (JsonException)
            {
                issues.Add(new(Severity.Warning, "jsonl_truncated_tail", $"Dòng cuối {name} bị cắt dở.", name));
            }
        }

        static bool EndsWithNewline(string path)
        {
            using var fs = File.OpenRead(path);
            if (fs.Length == 0)
                return true;
            fs.Seek(-1, SeekOrigin.End);
            return fs.ReadByte() == '\n';
        }

        static void CheckSnapshots(string dir, List<ValidationIssue> issues)
        {
            var snaps = Path.Combine(dir, ArtifactSchema.SnapshotsDir);
            if (!Directory.Exists(snaps))
                return;
            foreach (var snap in Directory.EnumerateFiles(snaps, "*.snap"))
                if (!HasValidSnapHeader(snap))
                    issues.Add(new(Severity.Warning, "snap_bad_header", $"{Path.GetFileName(snap)} rỗng hoặc hỏng.", ArtifactSchema.SnapshotsDir + "/" + Path.GetFileName(snap)));
        }

        /// <summary>Single place for the .snap header check: the first 4 bytes must be the Memory Profiler signature CD CD AB AE.</summary>
        public static bool HasValidSnapHeader(string path)
        {
            try
            {
                using var fs = File.OpenRead(path);
                Span<byte> head = stackalloc byte[4];
                return fs.Read(head) == 4 && head.SequenceEqual(new byte[] { 0xCD, 0xCD, 0xAB, 0xAE });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
