using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace MeshSentry.Unity.Editor
{
    /// <summary>Everything the prep pipeline needs, independent of any window state.</summary>
    public sealed class MeshSentryPrepSettings
    {
        public string PresetId = PipelinePreset.Prop.Id;
        public float TargetMeters = 1.5f;
        public MsPivotMode PivotMode = MsPivotMode.BottomCenter;
        public MsColliderMode ColliderMode = MsColliderMode.VhacdConvexHulls;
        public int MaxConvexHulls = 8;
        public float CreaseAngleDeg = 40f;
        public float Lod1Ratio = 0.50f;
        public float Lod2Ratio = 0.25f;
        public bool GenerateLightmapUvs = true;
        public bool ConsolidateMaterials = true;
        public bool UsePrimitiveFit = true;
        public bool AllowSloppyFallback = true;
        public int TextureCap = 2048;

        public static MeshSentryPrepSettings FromPreset(PipelinePreset preset)
        {
            if (preset == null) preset = PipelinePreset.Prop;
            return new MeshSentryPrepSettings
            {
                PresetId = preset.Id,
                TargetMeters = preset.TargetMeters,
                PivotMode = MsPivotMode.BottomCenter,
                ColliderMode = preset.ColliderMode,
                MaxConvexHulls = preset.MaxConvexHulls,
                CreaseAngleDeg = preset.CreaseAngleDeg,
                Lod1Ratio = preset.Lod1Ratio,
                Lod2Ratio = preset.Lod2Ratio,
                GenerateLightmapUvs = preset.GenerateLightmapUvs,
                ConsolidateMaterials = preset.ConsolidateMaterials,
                UsePrimitiveFit = preset.UsePrimitiveFit,
                AllowSloppyFallback = true,
                TextureCap = preset.TextureCap
            };
        }

        public PipelinePreset ResolvePreset() => PipelinePreset.Find(PresetId);

        public MsProcessOptions ToNativeOptions()
        {
            return new MsProcessOptions
            {
                targetMaxMeters = TargetMeters,
                lod1Ratio = Lod1Ratio,
                lod2Ratio = Lod2Ratio,
                creaseAngleDeg = CreaseAngleDeg,
                normalWeight = 0.5,
                uvWeight = 0.5,
                pivotMode = (int)PivotMode,
                colliderMode = (int)ColliderMode,
                maxConvexHulls = MaxConvexHulls,
                vhacdResolution = 100000,
                allowSloppyFallback = AllowSloppyFallback ? 1 : 0,
                reserved = 0
            };
        }
    }

    public sealed class MeshSentryPrepOutcome
    {
        public AssetReportEntry Entry;
        public HealthReport Health;
        public ManagedProcessedAsset Asset;
        public MeshSentryMaterialFactory.BuildResult Materials;
        public string ReadyDir = "";
        public string PrefabPath = "";
    }

    /// <summary>
    /// The one true prep pipeline. The window and the headless CLI both call this, so a click and
    /// a CI build produce byte-for-byte equivalent assets, budgets, reports and health scores.
    /// </summary>
    public static class MeshSentryPrepService
    {
        public static readonly string[] SupportedModelExtensions = { ".glb", ".gltf", ".fbx", ".obj" };

        public static bool IsSupportedModel(string path)
            => SupportedModelExtensions.Contains(Path.GetExtension(path ?? "").ToLowerInvariant());

        public static string ToAssetPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            string norm = path.Replace("\\", "/");
            if (norm.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return norm;
            int idx = norm.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? norm.Substring(idx) : "";
        }

        public static string ToFullPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return "";
            if (Path.IsPathRooted(assetPath)) return assetPath;
            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));
        }

        public static List<string> DiscoverModels(string folderOrFileAssetPath)
        {
            var results = new List<string>();
            string assetPath = ToAssetPath(folderOrFileAssetPath);
            if (string.IsNullOrEmpty(assetPath)) return results;

            if (AssetDatabase.IsValidFolder(assetPath))
            {
                string full = ToFullPath(assetPath);
                if (!Directory.Exists(full)) return results;
                foreach (var file in Directory.GetFiles(full, "*", SearchOption.AllDirectories))
                {
                    string norm = file.Replace("\\", "/");
                    if (norm.IndexOf("/Ready/", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (!IsSupportedModel(norm)) continue;
                    string rel = ToAssetPath(norm);
                    if (!string.IsNullOrEmpty(rel)) results.Add(rel);
                }
            }
            else if (IsSupportedModel(assetPath))
            {
                results.Add(assetPath);
            }

            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        public static MeshSentryPrepOutcome Prep(string assetPath, MeshSentryPrepSettings settings, bool writeSidecar = true)
        {
            if (settings == null) settings = MeshSentryPrepSettings.FromPreset(PipelinePreset.Prop);
            string relPath = ToAssetPath(assetPath);
            if (string.IsNullOrEmpty(relPath))
                throw new ArgumentException("MeshSentry can only write into the project's Assets folder. Move the source model under Assets/ first.", nameof(assetPath));

            string fullPath = ToFullPath(relPath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("Model not found: " + fullPath, fullPath);

            string baseName = Path.GetFileNameWithoutExtension(relPath);
            string srcDir = Path.GetDirectoryName(relPath).Replace("\\", "/");
            string readyDir = $"{srcDir}/Ready/{baseName}";
            Directory.CreateDirectory(ToFullPath(readyDir));

            var outcome = new MeshSentryPrepOutcome
            {
                ReadyDir = readyDir,
                PrefabPath = $"{readyDir}/{baseName}_Shipping.prefab",
                Entry = new AssetReportEntry
                {
                    Name = baseName,
                    SourcePath = relPath,
                    Format = Path.GetExtension(relPath).TrimStart('.').ToUpperInvariant()
                }
            };

            var stopwatch = Stopwatch.StartNew();
            var result = MeshSentryNativeBridge.ProcessAssetToUnityMeshes(fullPath, baseName, settings.ToNativeOptions());
            if (!result.Success)
            {
                stopwatch.Stop();
                outcome.Entry.Status = result.IsSkinnedBlocked ? "SKIPPED" : "FAILED";
                outcome.Entry.Message = result.ErrorMessage;
                outcome.Entry.Seconds = stopwatch.Elapsed.TotalSeconds;
                outcome.Entry.PrefabPath = "";
                outcome.Asset = result;
                return outcome;
            }

            var telemetry = MeshSentryTelemetry.Parse(result.TelemetryJson);
            outcome.Asset = result;

            // Optional lightmap UV2 on LOD0 (LOD1/LOD2 are never lightmapped).
            if (settings.GenerateLightmapUvs && result.Lod0.Mesh != null)
            {
                try
                {
                    Unwrapping.GenerateSecondaryUVSet(result.Lod0.Mesh);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[MeshSentry Pro] Lightmap UV generation skipped for {baseName}: {ex.Message}");
                }
            }

            ReplaceAsset(result.Lod0.Mesh, $"{readyDir}/{baseName}_LOD0.asset");
            ReplaceAsset(result.Lod1.Mesh, $"{readyDir}/{baseName}_LOD1.asset");
            ReplaceAsset(result.Lod2.Mesh, $"{readyDir}/{baseName}_LOD2.asset");

            var materials = MeshSentryMaterialFactory.Build(
                result, readyDir, ToFullPath(srcDir), baseName, settings.TextureCap, settings.ConsolidateMaterials);
            outcome.Materials = materials;

            var root = new GameObject(baseName);
            try
            {
                var lodGroup = root.AddComponent<LODGroup>();
                lodGroup.fadeMode = LODFadeMode.CrossFade;
                lodGroup.animateCrossFading = true;

                BuildColliders(root, result, settings, readyDir, baseName);
                var r0 = MakeLodRenderer(root, $"{baseName}_LOD0", result.Lod0, materials.Materials);
                var r1 = MakeLodRenderer(root, $"{baseName}_LOD1", result.Lod1, materials.Materials);
                var r2 = MakeLodRenderer(root, $"{baseName}_LOD2", result.Lod2, materials.Materials);

                lodGroup.SetLODs(new[]
                {
                    new LOD(0.55f, new[] { r0 }),
                    new LOD(0.22f, new[] { r1 }),
                    new LOD(0.05f, new[] { r2 })
                });
                lodGroup.RecalculateBounds();

                PrefabUtility.SaveAsPrefabAsset(root, outcome.PrefabPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }

            int submeshes = result.Lod0.SubmeshMaterialIndices != null ? result.Lod0.SubmeshMaterialIndices.Length : 0;
            int colliderTris = result.ColliderHulls.Sum(h => h != null && h.subMeshCount > 0 ? (int)h.GetIndexCount(0) : 0);
            bool primitiveFitted = settings.UsePrimitiveFit &&
                (result.ColliderHint == MsColliderHint.Box || result.ColliderHint == MsColliderHint.Sphere) &&
                result.ColliderHulls.Count <= 1;

            var healthInput = new AssetHealthInput
            {
                Format = telemetry.GetString("format", outcome.Entry.Format),
                Lod0Triangles = telemetry.GetInt("lod0_tris", (int)(result.Lod0.Mesh.GetIndexCount(0) / 3)),
                Lod1Triangles = telemetry.GetInt("lod1_tris", 0),
                Lod2Triangles = telemetry.GetInt("lod2_tris", 0),
                Lod0Vertices = telemetry.GetInt("lod0_vertices", result.Lod0.Mesh.vertexCount),
                SourceTriangles = telemetry.GetInt("source_triangles", 0),
                TextureCount = materials.TextureCount,
                MaterialCount = materials.Materials.Distinct().Count(),
                SubmeshCount = Math.Max(submeshes, telemetry.GetInt("submeshes", submeshes)),
                DuplicateMaterialCount = materials.DuplicateMaterialCount,
                MaxTextureDimension = materials.MaxTextureDimension,
                NonPowerOfTwoTextures = materials.NonPowerOfTwoTextures,
                EstimatedTextureVramBytes = materials.EstimatedVramBytes,
                ColliderHullCount = result.ColliderHulls.Count,
                ColliderTriangleCount = colliderTris,
                ColliderPrimitiveFitted = primitiveFitted,
                ColliderVolumeRatio = telemetry.GetDouble("collider_volume_ratio", 0),
                HasUv0 = telemetry.GetBool("uv0_present", false),
                SloppyLod1 = telemetry.GetBool("lod1_sloppy_fallback", false),
                SloppyLod2 = telemetry.GetBool("lod2_sloppy_fallback", false),
                DegenerateRemoved = telemetry.GetInt("degenerate_removed", 0),
                DuplicateFacesRemoved = telemetry.GetInt("duplicate_faces_removed", 0),
                NonManifoldEdges = telemetry.GetInt("non_manifold_edges", 0),
                LooseVertices = telemetry.GetInt("loose_vertices", 0),
                UvOutOfRangeVertices = telemetry.GetInt("uv0_out_of_range", 0),
                Budget = BuildBudget(settings)
            };

            var health = MeshSentryAssetHealth.Evaluate(healthInput);
            outcome.Health = health;

            stopwatch.Stop();
            outcome.Entry.Status = "OK";
            outcome.Entry.PrefabPath = outcome.PrefabPath;
            outcome.Entry.Score = health.Score;
            outcome.Entry.Grade = health.Grade;
            outcome.Entry.HealthLine = health.OneLine;
            outcome.Entry.Lod0Triangles = healthInput.Lod0Triangles;
            outcome.Entry.Lod1Triangles = healthInput.Lod1Triangles;
            outcome.Entry.Lod2Triangles = healthInput.Lod2Triangles;
            outcome.Entry.Lod0Vertices = healthInput.Lod0Vertices;
            outcome.Entry.MaterialCount = healthInput.MaterialCount;
            outcome.Entry.TextureCount = healthInput.TextureCount;
            outcome.Entry.ColliderHullCount = healthInput.ColliderHullCount;
            outcome.Entry.TextureVramBytes = healthInput.EstimatedTextureVramBytes;
            outcome.Entry.DuplicateFacesRemoved = healthInput.DuplicateFacesRemoved;
            outcome.Entry.NonManifoldEdges = healthInput.NonManifoldEdges;
            outcome.Entry.DegenerateRemoved = healthInput.DegenerateRemoved;
            outcome.Entry.Seconds = stopwatch.Elapsed.TotalSeconds;
            outcome.Entry.TelemetryJson = result.TelemetryJson;
            outcome.Entry.TopIssues = health.Issues
                .Where(i => i.Severity != HealthSeverity.Info)
                .OrderByDescending(i => (int)i.Severity)
                .ThenByDescending(i => i.Penalty)
                .Select(i => $"{i.Title}: {i.Fix}")
                .Take(4)
                .ToList();

            if (writeSidecar) WriteSidecar(outcome, settings, telemetry);
            return outcome;
        }

        private static PipelineBudget BuildBudget(MeshSentryPrepSettings settings)
        {
            var budget = settings.ResolvePreset().Budget.Clone();
            budget.MaxTextureDimension = settings.TextureCap;
            budget.TargetLod1Ratio = settings.Lod1Ratio;
            budget.TargetLod2Ratio = settings.Lod2Ratio;
            return budget;
        }

        private static void BuildColliders(GameObject root, ManagedProcessedAsset result, MeshSentryPrepSettings settings,
            string readyDir, string baseName)
        {
            if (settings.UsePrimitiveFit && result.ColliderHint == MsColliderHint.Box)
            {
                var box = root.AddComponent<BoxCollider>();
                box.center = (result.BoundsMin + result.BoundsMax) * 0.5f;
                box.size = result.BoundsMax - result.BoundsMin;
                return;
            }

            if (settings.UsePrimitiveFit && result.ColliderHint == MsColliderHint.Sphere)
            {
                var sphere = root.AddComponent<SphereCollider>();
                sphere.center = (result.BoundsMin + result.BoundsMax) * 0.5f;
                Vector3 size = result.BoundsMax - result.BoundsMin;
                sphere.radius = Mathf.Max(size.x, Mathf.Max(size.y, size.z)) * 0.5f;
                return;
            }

            if (result.ColliderHulls.Count == 1)
            {
                ReplaceAsset(result.ColliderHulls[0], $"{readyDir}/{baseName}_Collider.asset");
                var mc = root.AddComponent<MeshCollider>();
                mc.sharedMesh = result.ColliderHulls[0];
                mc.convex = true;
                mc.cookingOptions = FastCooking;
                return;
            }

            if (result.ColliderHulls.Count > 1)
            {
                string colDir = $"{readyDir}/Colliders";
                Directory.CreateDirectory(ToFullPath(colDir));
                for (int h = 0; h < result.ColliderHulls.Count; h++)
                {
                    Mesh hull = result.ColliderHulls[h];
                    ReplaceAsset(hull, $"{colDir}/{baseName}_Hull_{h}.asset");
                    var hullGo = new GameObject($"Collider_Hull_{h}");
                    hullGo.transform.SetParent(root.transform, false);
                    var mc = hullGo.AddComponent<MeshCollider>();
                    mc.sharedMesh = hull;
                    mc.convex = true;
                    mc.cookingOptions = FastCooking;
                }
            }
        }

        private static Renderer MakeLodRenderer(GameObject root, string name, ManagedMeshResult meshResult, List<Material> materials)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = meshResult.Mesh;
            var renderer = child.AddComponent<MeshRenderer>();
            var indices = meshResult.SubmeshMaterialIndices ?? Array.Empty<int>();
            var mats = new Material[Math.Max(1, indices.Length)];
            for (int s = 0; s < mats.Length; s++)
            {
                int mi = s < indices.Length ? indices[s] : 0;
                mats[s] = materials[Mathf.Clamp(mi, 0, materials.Count - 1)];
            }
            renderer.sharedMaterials = mats;
            return renderer;
        }

        private const MeshColliderCookingOptions FastCooking =
            MeshColliderCookingOptions.CookForFasterSimulation |
            MeshColliderCookingOptions.EnableMeshCleaning |
            MeshColliderCookingOptions.WeldColocatedVertices;

        private static void ReplaceAsset(UnityEngine.Object asset, string assetPath)
        {
            if (asset == null) return;
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) != null)
                AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(asset, assetPath);
        }

        private static void WriteSidecar(MeshSentryPrepOutcome outcome, MeshSentryPrepSettings settings, MeshSentryTelemetry telemetry)
        {
            var sb = new StringBuilder(2048);
            sb.Append("{\n");
            sb.Append("  \"tool\": \"MeshSentry Pro\",\n");
            sb.Append("  \"version\": \"").Append(MeshSentryBatchReport.ToolVersion).Append("\",\n");
            sb.Append("  \"generatedUtc\": \"").Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")).Append("\",\n");
            sb.Append("  \"asset\": \"").Append(MeshSentryBatchReport.EscapeJson(outcome.Entry.Name)).Append("\",\n");
            sb.Append("  \"prefab\": \"").Append(MeshSentryBatchReport.EscapeJson(outcome.PrefabPath)).Append("\",\n");
            sb.Append("  \"score\": ").Append(outcome.Health.Score).Append(",\n");
            sb.Append("  \"grade\": \"").Append(outcome.Health.Grade).Append("\",\n");
            sb.Append("  \"headline\": \"").Append(MeshSentryBatchReport.EscapeJson(outcome.Health.Headline)).Append("\",\n");
            sb.Append("  \"preset\": \"").Append(settings.PresetId).Append("\",\n");
            sb.Append("  \"settings\": {\"targetMeters\": ").Append(settings.TargetMeters.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
              .Append(", \"lod1Ratio\": ").Append(settings.Lod1Ratio.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
              .Append(", \"lod2Ratio\": ").Append(settings.Lod2Ratio.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
              .Append(", \"creaseAngleDeg\": ").Append(settings.CreaseAngleDeg.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture))
              .Append(", \"textureCap\": ").Append(settings.TextureCap)
              .Append(", \"lightmapUvs\": ").Append(settings.GenerateLightmapUvs ? "true" : "false")
              .Append(", \"consolidateMaterials\": ").Append(settings.ConsolidateMaterials ? "true" : "false").Append("},\n");
            sb.Append("  \"scores\": {\"geometry\": ").Append(outcome.Health.GeometryScore)
              .Append(", \"lod\": ").Append(outcome.Health.LodScore)
              .Append(", \"textures\": ").Append(outcome.Health.TextureScore)
              .Append(", \"materials\": ").Append(outcome.Health.MaterialScore)
              .Append(", \"collider\": ").Append(outcome.Health.ColliderScore)
              .Append(", \"hygiene\": ").Append(outcome.Health.HygieneScore).Append("},\n");
            sb.Append("  \"issues\": [");
            for (int i = 0; i < outcome.Health.Issues.Count; i++)
            {
                var issue = outcome.Health.Issues[i];
                if (i > 0) sb.Append(',');
                sb.Append("\n    {\"severity\": \"").Append(issue.Severity).Append("\", \"category\": \"")
                  .Append(MeshSentryBatchReport.EscapeJson(issue.Category)).Append("\", \"title\": \"")
                  .Append(MeshSentryBatchReport.EscapeJson(issue.Title)).Append("\", \"fix\": \"")
                  .Append(MeshSentryBatchReport.EscapeJson(issue.Fix)).Append("\"}");
            }
            sb.Append("\n  ],\n");
            sb.Append("  \"telemetry\": ").Append(string.IsNullOrEmpty(telemetry.RawJson) ? "null" : telemetry.RawJson).Append("\n");
            sb.Append("}\n");

            string sidecarPath = $"{outcome.ReadyDir}/{outcome.Entry.Name}_Report.json";
            string full = ToFullPath(sidecarPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, sb.ToString(), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(sidecarPath, ImportAssetOptions.ForceUpdate);
        }
    }
}
