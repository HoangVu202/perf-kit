using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;

namespace PerfKit.Cli.Output
{
    public static class AnalysisFiles
    {
        public static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        static readonly UTF8Encoding Utf8NoBom = new(false);

        /// <summary>Writes analysis.json and digest.md, and marks meta.json as analyzed (local copy only).</summary>
        public static void Write(AnalysisResult r)
        {
            var dir = r.Session.Directory;
            File.WriteAllText(Path.Combine(dir, ArtifactSchema.AnalysisFile), JsonSerializer.Serialize(r, Json), Utf8NoBom);
            File.WriteAllText(Path.Combine(dir, ArtifactSchema.DigestFile), DigestWriter.Build(r), Utf8NoBom);
            MarkAnalyzed(dir, r);
        }

        public static AnalysisResult? TryRead(string sessionDir)
        {
            var path = Path.Combine(sessionDir, ArtifactSchema.AnalysisFile);
            if (!File.Exists(path))
                return null;
            try
            {
                return JsonSerializer.Deserialize<AnalysisResult>(File.ReadAllText(path), Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        static void MarkAnalyzed(string dir, AnalysisResult r)
        {
            var path = Path.Combine(dir, ArtifactSchema.MetaFile);
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject meta)
                return;
            meta["analyzed"] = true;
            meta["analyzedAtUtc"] = r.AnalyzedAtUtc.ToString("o");
            meta["analyzerVersion"] = r.AnalyzerVersion;
            meta["verdict"] = r.Verdict;
            File.WriteAllText(path, meta.ToJsonString(Json), Utf8NoBom);
        }
    }
}
