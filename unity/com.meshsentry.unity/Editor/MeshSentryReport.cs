using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MeshSentry.Unity.Editor
{
    public sealed class AssetReportEntry
    {
        public string Name = "";
        public string SourcePath = "";
        public string PrefabPath = "";
        public string Format = "";
        public string Status = "OK";       // OK / SKIPPED / FAILED
        public string Message = "";
        public string Grade = "-";
        public int Score = -1;
        public string HealthLine = "";

        public int Lod0Triangles;
        public int Lod1Triangles;
        public int Lod2Triangles;
        public int Lod0Vertices;
        public int MaterialCount;
        public int TextureCount;
        public int ColliderHullCount;
        public long TextureVramBytes;
        public int DuplicateFacesRemoved;
        public int NonManifoldEdges;
        public int DegenerateRemoved;
        public double Seconds;

        public string TelemetryJson = "";
        public List<string> TopIssues = new List<string>();

        public bool Succeeded => Status == "OK";
        public double VramMb => TextureVramBytes / (1024.0 * 1024.0);
    }

    /// <summary>
    /// Batch result container. Produces auditable JSON, spreadsheet-friendly CSV and a
    /// human-readable Markdown summary from the same in-memory data.
    /// </summary>
    public sealed class MeshSentryBatchReport
    {
        public const string ToolName = "MeshSentry Pro";
        public const string ToolVersion = "1.2.0";

        public string GeneratedUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        public string UnityVersion = "unknown";
        public string RenderPipeline = "unknown";
        public string Preset = "";
        public string NativeCore = "unknown";
        public string Input = "";
        public double Seconds;
        public readonly List<AssetReportEntry> Entries = new List<AssetReportEntry>();

        public int SucceededCount => Entries.Count(e => e.Succeeded);
        public int SkippedCount => Entries.Count(e => e.Status == "SKIPPED");
        public int FailedCount => Entries.Count(e => e.Status == "FAILED");
        public int ScoredCount => Entries.Count(e => e.Score >= 0);

        public double AverageScore
        {
            get
            {
                var scored = Entries.Where(e => e.Score >= 0).ToList();
                return scored.Count == 0 ? 0.0 : scored.Average(e => e.Score);
            }
        }

        public long TotalTriangles => Entries.Where(e => e.Succeeded).Sum(e => (long)e.Lod0Triangles);
        public long TotalVramBytes => Entries.Where(e => e.Succeeded).Sum(e => e.TextureVramBytes);

        public string AverageGrade => MeshSentryAssetHealth.GradeFromScore((int)Math.Round(AverageScore));

        public string SummaryLine
            => $"{Entries.Count} asset(s): {SucceededCount} shipped, {SkippedCount} skipped, {FailedCount} failed · avg score {AverageScore:F0} ({AverageGrade}) · {MeshSentryFormat.Triangles((int)Math.Min(int.MaxValue, TotalTriangles))} tris · {TotalVramBytes / (1024.0 * 1024.0):F1} MB";

        public static string DefaultReportPath(string suffix = "batch")
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            return $"Logs/MeshSentry/{suffix}_{stamp}.json";
        }

        public string ToJson()
        {
            var sb = new StringBuilder(4096);
            sb.Append("{\n");
            AppendJson(sb, "tool", ToolName, 1, true);
            AppendJson(sb, "version", ToolVersion, 1, true);
            AppendJson(sb, "generatedUtc", GeneratedUtc, 1, true);
            AppendJson(sb, "unityVersion", UnityVersion, 1, true);
            AppendJson(sb, "renderPipeline", RenderPipeline, 1, true);
            AppendJson(sb, "preset", Preset, 1, true);
            AppendJson(sb, "nativeCore", NativeCore, 1, true);
            AppendJson(sb, "input", Input, 1, true);
            sb.Append("  \"totals\": {");
            sb.Append("\"assets\":").Append(Entries.Count);
            sb.Append(",\"succeeded\":").Append(SucceededCount);
            sb.Append(",\"skipped\":").Append(SkippedCount);
            sb.Append(",\"failed\":").Append(FailedCount);
            sb.Append(",\"averageScore\":").Append(AverageScore.ToString("0.0", CultureInfo.InvariantCulture));
            sb.Append(",\"averageGrade\":\"").Append(EscapeJson(AverageGrade)).Append('"');
            sb.Append(",\"triangles\":").Append(TotalTriangles.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\"textureVramMb\":").Append((TotalVramBytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture));
            sb.Append(",\"seconds\":").Append(Seconds.ToString("0.000", CultureInfo.InvariantCulture));
            sb.Append("},\n");
            sb.Append("  \"assets\": [\n");
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                sb.Append("    {");
                sb.Append("\"name\":\"").Append(EscapeJson(e.Name)).Append('"');
                sb.Append(",\"status\":\"").Append(EscapeJson(e.Status)).Append('"');
                sb.Append(",\"score\":").Append(e.Score);
                sb.Append(",\"grade\":\"").Append(EscapeJson(e.Grade)).Append('"');
                sb.Append(",\"format\":\"").Append(EscapeJson(e.Format)).Append('"');
                sb.Append(",\"sourcePath\":\"").Append(EscapeJson(e.SourcePath)).Append('"');
                sb.Append(",\"prefabPath\":\"").Append(EscapeJson(e.PrefabPath)).Append('"');
                sb.Append(",\"triangles\":").Append(e.Lod0Triangles);
                sb.Append(",\"lod1Triangles\":").Append(e.Lod1Triangles);
                sb.Append(",\"lod2Triangles\":").Append(e.Lod2Triangles);
                sb.Append(",\"vertices\":").Append(e.Lod0Vertices);
                sb.Append(",\"materials\":").Append(e.MaterialCount);
                sb.Append(",\"textures\":").Append(e.TextureCount);
                sb.Append(",\"colliderHulls\":").Append(e.ColliderHullCount);
                sb.Append(",\"textureVramMb\":").Append(e.VramMb.ToString("0.00", CultureInfo.InvariantCulture));
                sb.Append(",\"duplicateFacesRemoved\":").Append(e.DuplicateFacesRemoved);
                sb.Append(",\"nonManifoldEdges\":").Append(e.NonManifoldEdges);
                sb.Append(",\"degenerateRemoved\":").Append(e.DegenerateRemoved);
                sb.Append(",\"seconds\":").Append(e.Seconds.ToString("0.000", CultureInfo.InvariantCulture));
                sb.Append(",\"health\":\"").Append(EscapeJson(e.HealthLine)).Append('"');
                sb.Append(",\"message\":\"").Append(EscapeJson(e.Message)).Append('"');
                sb.Append(",\"topIssues\":[");
                for (int j = 0; j < e.TopIssues.Count; j++)
                {
                    if (j > 0) sb.Append(',');
                    sb.Append('"').Append(EscapeJson(e.TopIssues[j])).Append('"');
                }
                sb.Append("],\"telemetry\":").Append(string.IsNullOrEmpty(e.TelemetryJson) ? "null" : JsonValueOrNull(e.TelemetryJson));
                sb.Append('}');
                if (i < Entries.Count - 1) sb.Append(',');
                sb.Append('\n');
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
        }

        public string ToCsv()
        {
            var sb = new StringBuilder(2048);
            sb.AppendLine("name,status,score,grade,format,triangles,lod1_tris,lod2_tris,vertices,materials,textures,collider_hulls,vram_mb,duplicate_faces_removed,non_manifold_edges,seconds,source_path,prefab_path,top_issue,message");
            foreach (var e in Entries)
            {
                sb.Append(EscapeCsv(e.Name)).Append(',');
                sb.Append(EscapeCsv(e.Status)).Append(',');
                sb.Append(e.Score).Append(',');
                sb.Append(EscapeCsv(e.Grade)).Append(',');
                sb.Append(EscapeCsv(e.Format)).Append(',');
                sb.Append(e.Lod0Triangles).Append(',');
                sb.Append(e.Lod1Triangles).Append(',');
                sb.Append(e.Lod2Triangles).Append(',');
                sb.Append(e.Lod0Vertices).Append(',');
                sb.Append(e.MaterialCount).Append(',');
                sb.Append(e.TextureCount).Append(',');
                sb.Append(e.ColliderHullCount).Append(',');
                sb.Append(e.VramMb.ToString("0.00", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(e.DuplicateFacesRemoved).Append(',');
                sb.Append(e.NonManifoldEdges).Append(',');
                sb.Append(e.Seconds.ToString("0.000", CultureInfo.InvariantCulture)).Append(',');
                sb.Append(EscapeCsv(e.SourcePath)).Append(',');
                sb.Append(EscapeCsv(e.PrefabPath)).Append(',');
                sb.Append(EscapeCsv(e.TopIssues.Count > 0 ? e.TopIssues[0] : "")).Append(',');
                sb.Append(EscapeCsv(e.Message));
                sb.AppendLine();
            }
            return sb.ToString();
        }

        public string ToMarkdown()
        {
            var sb = new StringBuilder(4096);
            sb.AppendLine("# MeshSentry Pro - Batch Asset Report");
            sb.AppendLine();
            sb.AppendLine($"**Generated:** {GeneratedUtc}  ");
            sb.AppendLine($"**Preset:** {Preset} · **Render pipeline:** {RenderPipeline} · **Unity:** {UnityVersion} · **Native core:** {NativeCore}  ");
            sb.AppendLine($"**Input:** `{Input}`");
            sb.AppendLine();
            sb.AppendLine("## Totals");
            sb.AppendLine();
            sb.AppendLine("| Assets | Shipped | Skipped | Failed | Avg score | Grade | Triangles | Texture VRAM | Time |");
            sb.AppendLine("|---:|---:|---:|---:|---:|:---:|---:|---:|---:|");
            sb.AppendLine($"| {Entries.Count} | {SucceededCount} | {SkippedCount} | {FailedCount} | {AverageScore:F0} | **{AverageGrade}** | {TotalTriangles:N0} | {TotalVramBytes / (1024.0 * 1024.0):F1} MB | {Seconds:F1}s |");
            sb.AppendLine();
            sb.AppendLine("## Assets");
            sb.AppendLine();
            sb.AppendLine("| Asset | Status | Score | Grade | Tris | LOD1 | LOD2 | Mats | Tex | Hulls | VRAM | Top issue |");
            sb.AppendLine("|:--|:--:|---:|:--:|---:|---:|---:|---:|---:|---:|---:|:--|");
            foreach (var e in Entries)
            {
                string status = e.Status == "OK" ? "OK" : (e.Status == "SKIPPED" ? "Skipped" : "Failed");
                string issue = e.TopIssues.Count > 0 ? e.TopIssues[0] : (string.IsNullOrEmpty(e.Message) ? "-" : e.Message);
                sb.AppendLine($"| {EscapeMd(e.Name)} | {status} | {(e.Score >= 0 ? e.Score.ToString(CultureInfo.InvariantCulture) : "-")} | {e.Grade} | {e.Lod0Triangles:N0} | {e.Lod1Triangles:N0} | {e.Lod2Triangles:N0} | {e.MaterialCount} | {e.TextureCount} | {e.ColliderHullCount} | {e.VramMb:F1} MB | {EscapeMd(issue)} |");
            }

            var worst = Entries.Where(e => e.Succeeded).OrderBy(e => e.Score).Take(5).ToList();
            if (worst.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Fix these first");
                sb.AppendLine();
                int rank = 1;
                foreach (var e in worst)
                {
                    sb.AppendLine($"{rank++}. **{e.Name}** ({e.Score}/100 {e.Grade}) - {(e.TopIssues.Count > 0 ? e.TopIssues[0] : e.HealthLine)}");
                }
            }

            return sb.ToString();
        }

        /// <summary>Writes .json plus sibling .csv/.md files. Returns the paths actually written.</summary>
        public List<string> Save(string jsonPath, bool writeCsv = true, bool writeMarkdown = true)
        {
            var written = new List<string>();
            string full = Path.GetFullPath(jsonPath);
            string dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(full, ToJson(), new UTF8Encoding(false));
            written.Add(full);

            string stem = Path.Combine(dir ?? "", Path.GetFileNameWithoutExtension(full));
            if (writeCsv)
            {
                string csv = stem + ".csv";
                File.WriteAllText(csv, ToCsv(), new UTF8Encoding(false));
                written.Add(csv);
            }
            if (writeMarkdown)
            {
                string md = stem + ".md";
                File.WriteAllText(md, ToMarkdown(), new UTF8Encoding(false));
                written.Add(md);
            }
            return written;
        }

        public static string EscapeCsv(string value)
        {
            value = value ?? "";
            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        public static string EscapeJson(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length + 8);
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string EscapeMd(string value)
            => (value ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

        private static void AppendJson(StringBuilder sb, string key, string value, int indent, bool comma)
        {
            sb.Append(new string(' ', indent * 2)).Append('"').Append(key).Append("\": \"").Append(EscapeJson(value)).Append('"');
            if (comma) sb.Append(',');
            sb.Append('\n');
        }

        private static string JsonValueOrNull(string rawJson)
        {
            string trimmed = rawJson.Trim();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) && trimmed.EndsWith("}", StringComparison.Ordinal))
                return trimmed;
            return "\"" + EscapeJson(rawJson) + "\"";
        }
    }
}
