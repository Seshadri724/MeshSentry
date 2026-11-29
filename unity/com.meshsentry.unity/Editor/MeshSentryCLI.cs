using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// Headless batch entry point for CI and build farms.
    ///
    /// Unity -batchmode -quit -projectPath . -executeMethod MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch \
    ///       -meshsentryInput Assets/Incoming_AI -meshsentryPreset prop \
    ///       -meshsentryReport Logs/MeshSentry/ai_batch.json -meshsentryMinScore 80
    ///
    /// Exit codes: 0 success, 1 one or more assets failed, 2 usage/input error, 3 quality gate failed.
    /// </summary>
    public static class MeshSentryCLI
    {
        public static void RunBatch()
        {
            string[] args = Environment.GetCommandLineArgs();
            string input = GetArg(args, "-meshsentryInput");
            if (string.IsNullOrEmpty(input))
            {
                Debug.LogError("[MeshSentry] Missing -meshsentryInput. Pass a project-relative model file or folder (for example Assets/Incoming_AI).");
                Exit(2);
                return;
            }

            string assetInput = MeshSentryPrepService.ToAssetPath(input);
            if (string.IsNullOrEmpty(assetInput))
            {
                Debug.LogError($"[MeshSentry] Input must live inside the project's Assets folder: {input}");
                Exit(2);
                return;
            }

            var preset = PipelinePreset.Find(GetArg(args, "-meshsentryPreset", PipelinePreset.Prop.Id));
            var settings = MeshSentryPrepSettings.FromPreset(preset);
            float meters = GetFloat(args, "-meshsentryMeters", 0f);
            if (meters > 0f) settings.TargetMeters = meters;
            int textureCap = GetInt(args, "-meshsentryTextureCap", 0);
            if (textureCap > 0) settings.TextureCap = textureCap;
            int maxHulls = GetInt(args, "-meshsentryMaxHulls", 0);
            if (maxHulls > 0) settings.MaxConvexHulls = maxHulls;
            float lod1 = GetFloat(args, "-meshsentryLod1", 0f);
            if (lod1 > 0f) settings.Lod1Ratio = lod1;
            float lod2 = GetFloat(args, "-meshsentryLod2", 0f);
            if (lod2 > 0f) settings.Lod2Ratio = lod2;
            if (HasFlag(args, "-meshsentryNoUv2")) settings.GenerateLightmapUvs = false;
            if (HasFlag(args, "-meshsentryNoConsolidate")) settings.ConsolidateMaterials = false;

            int minScore = GetInt(args, "-meshsentryMinScore", -1);

            var models = MeshSentryPrepService.DiscoverModels(assetInput);
            if (models.Count == 0)
            {
                Debug.LogError($"[MeshSentry] No .glb/.gltf/.fbx/.obj models found under {assetInput}.");
                Exit(2);
                return;
            }

            var report = new MeshSentryBatchReport
            {
                Input = assetInput,
                Preset = preset.Id,
                NativeCore = MeshSentryNativeBridge.GetCoreVersionSafe(),
                UnityVersion = Application.unityVersion,
                RenderPipeline = GraphicsSettings.currentRenderPipeline != null
                    ? GraphicsSettings.currentRenderPipeline.GetType().Name
                    : "Built-in"
            };

            Debug.Log($"[MeshSentry] Batch start: {models.Count} model(s) · preset '{preset.DisplayName}' · core {report.NativeCore}");
            var watch = System.Diagnostics.Stopwatch.StartNew();

            for (int i = 0; i < models.Count; i++)
            {
                string model = models[i];
                if (!Application.isBatchMode)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("MeshSentry Pro Batch", $"{Path.GetFileName(model)} ({i + 1}/{models.Count})", (float)i / models.Count))
                        break;
                }

                try
                {
                    var outcome = MeshSentryPrepService.Prep(model, settings);
                    report.Entries.Add(outcome.Entry);
                    LogEntry(outcome.Entry);
                }
                catch (Exception ex)
                {
                    var failed = BuildFailedEntry(model, ex);
                    report.Entries.Add(failed);
                    LogEntry(failed);
                }
            }

            watch.Stop();
            report.Seconds = watch.Elapsed.TotalSeconds;

            if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            string reportPath = GetArg(args, "-meshsentryReport");
            if (string.IsNullOrEmpty(reportPath)) reportPath = MeshSentryBatchReport.DefaultReportPath("batch");
            List<string> written;
            try
            {
                written = report.Save(reportPath);
                Debug.Log("[MeshSentry] Reports written:\n  " + string.Join("\n  ", written));
            }
            catch (Exception ex)
            {
                Debug.LogError("[MeshSentry] Could not write report: " + ex.Message);
                written = new List<string>();
            }

            Debug.Log($"[MeshSentry] {report.SummaryLine}");

            int exitCode = 0;
            if (report.SkippedCount > 0) Debug.LogWarning($"[MeshSentry] {report.SkippedCount} asset(s) skipped (skinned meshes are protected).");
            if (report.FailedCount > 0) exitCode = 1;

            if (minScore >= 0)
            {
                var below = report.Entries.Where(e => e.Succeeded && e.Score < minScore).ToList();
                if (below.Count > 0)
                {
                    Debug.LogError($"[MeshSentry] Quality gate failed: {below.Count} asset(s) below {minScore}. Lowest: " +
                        string.Join(", ", below.OrderBy(e => e.Score).Take(5).Select(e => $"{e.Name} ({e.Score})")));
                    exitCode = 3;
                }
            }

            var offenders = report.Entries.Where(e => e.Succeeded).OrderBy(e => e.Score).Take(3).ToList();
            if (offenders.Count > 0)
            {
                Debug.Log("[MeshSentry] Top fixes: " + string.Join(" | ",
                    offenders.Select(e => $"{e.Name} {e.Score}/100 -> {(e.TopIssues.Count > 0 ? e.TopIssues[0] : e.HealthLine)}")));
            }

            Exit(exitCode);
        }

        private static AssetReportEntry BuildFailedEntry(string model, Exception ex)
        {
            return new AssetReportEntry
            {
                Name = Path.GetFileNameWithoutExtension(model),
                SourcePath = model,
                Format = Path.GetExtension(model).TrimStart('.').ToUpperInvariant(),
                Status = "FAILED",
                Message = ex.Message,
                HealthLine = "Prep threw an exception",
                TopIssues = new List<string> { ex.Message }
            };
        }

        private static void LogEntry(AssetReportEntry entry)
        {
            if (entry.Status == "OK")
                Debug.Log($"[MeshSentry] OK    {entry.Name,-32} {entry.Score,3}/100 {entry.Grade,-2}  {entry.Lod0Triangles,9:N0} tris  {entry.VramMb,7:F1} MB  {entry.Seconds:F2}s");
            else if (entry.Status == "SKIPPED")
                Debug.LogWarning($"[MeshSentry] SKIP  {entry.Name,-32} {entry.Message}");
            else
                Debug.LogError($"[MeshSentry] FAIL  {entry.Name,-32} {entry.Message}");
        }

        private static void Exit(int code)
        {
            Debug.Log($"[MeshSentry] Exit code {code}.");
            if (Application.isBatchMode)
            {
                EditorApplication.Exit(code);
            }
        }

        public static string GetArg(string[] args, string name, string fallback = null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length ? args[i + 1] : fallback;
                if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                    return args[i].Substring(name.Length + 1);
            }
            return fallback;
        }

        public static bool HasFlag(string[] args, string name)
            => args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        public static float GetFloat(string[] args, string name, float fallback)
        {
            string raw = GetArg(args, name);
            return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : fallback;
        }

        public static int GetInt(string[] args, string name, int fallback)
        {
            string raw = GetArg(args, name);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : fallback;
        }
    }
}
