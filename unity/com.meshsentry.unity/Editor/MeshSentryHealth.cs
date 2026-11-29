using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace MeshSentry.Unity.Editor
{
    public enum HealthSeverity
    {
        Info = 0,
        Warning = 1,
        Critical = 2
    }

    public sealed class HealthIssue
    {
        public string Category;
        public string Title;
        public string Detail;
        public string Fix;
        public HealthSeverity Severity;
        public int Penalty;
    }

    /// <summary>Plain, serializable description of everything the health rubric needs.</summary>
    public sealed class AssetHealthInput
    {
        public string Format = "OBJ";

        public int Lod0Triangles;
        public int Lod1Triangles;
        public int Lod2Triangles;
        public int Lod0Vertices;
        public int SourceTriangles;

        public int TextureCount;
        public int MaterialCount;
        public int SubmeshCount;
        public int DuplicateMaterialCount;
        public int MaxTextureDimension;
        public int NonPowerOfTwoTextures;
        public long EstimatedTextureVramBytes;

        public int ColliderHullCount;
        public int ColliderTriangleCount;
        public bool ColliderPrimitiveFitted;
        public double ColliderVolumeRatio;

        public bool HasUv0;
        public bool SloppyLod1;
        public bool SloppyLod2;

        public int DegenerateRemoved;
        public int DuplicateFacesRemoved;
        public int NonManifoldEdges;
        public int LooseVertices;
        public int UvOutOfRangeVertices;

        public PipelineBudget Budget = new PipelineBudget();
    }

    /// <summary>Studio budgets used by both the Asset Health Score and the Scene Profiler.</summary>
    [Serializable]
    public sealed class PipelineBudget
    {
        public int MaxTriangles = 35000;
        public int MaxMaterials = 6;
        public int MaxTextureDimension = 2048;
        public long MaxTextureVramBytes = 24L * 1024L * 1024L;
        public float TargetLod1Ratio = 0.50f;
        public float TargetLod2Ratio = 0.25f;

        public PipelineBudget Clone()
        {
            return new PipelineBudget
            {
                MaxTriangles = MaxTriangles,
                MaxMaterials = MaxMaterials,
                MaxTextureDimension = MaxTextureDimension,
                MaxTextureVramBytes = MaxTextureVramBytes,
                TargetLod1Ratio = TargetLod1Ratio,
                TargetLod2Ratio = TargetLod2Ratio
            };
        }
    }

    public sealed class HealthReport
    {
        public int Score;
        public string Grade = "F";
        public string Headline = "Not evaluated";
        public string Format = "OBJ";

        public int GeometryScore;
        public int LodScore;
        public int TextureScore;
        public int MaterialScore;
        public int ColliderScore;
        public int HygieneScore;

        public readonly List<HealthIssue> Issues = new List<HealthIssue>();
        public readonly List<string> Metrics = new List<string>();

        public bool IsShippingReady => Score >= 80 && Issues.All(i => i.Severity != HealthSeverity.Critical);

        public IEnumerable<HealthIssue> TopIssues
            => Issues.OrderByDescending(i => (int)i.Severity)
                     .ThenByDescending(i => i.Penalty)
                     .Take(4);

        public IEnumerable<HealthIssue> CriticalIssues => Issues.Where(i => i.Severity == HealthSeverity.Critical);

        public string ScoreLine => $"{Score}/100  {Grade}";

        public string OneLine => $"{Grade}  {Score}/100  {Headline}";

        public override string ToString()
            => $"{Format} {ScoreLine}: {Headline} ({GeometryScore}/{LodScore}/{TextureScore}/{MaterialScore}/{ColliderScore}/{HygieneScore})";
    }

    /// <summary>
    /// Deterministic, explainable shipping-readiness rubric. Every point lost is backed by an
    /// actionable issue so artists can fix the asset instead of guessing at a mystery number.
    /// </summary>
    public static class MeshSentryAssetHealth
    {
        public static readonly int[] Weights = { 30, 20, 25, 10, 10, 5 }; // geo, lod, tex, mat, col, hygiene

        public static HealthReport Evaluate(AssetHealthInput input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));

            var budget = input.Budget ?? new PipelineBudget();
            var report = new HealthReport { Format = input.Format ?? "OBJ" };
            CollectMetrics(input, budget, report);

            if (input.Lod0Triangles <= 0)
            {
                report.Score = 0;
                report.Grade = "F";
                report.Headline = "Empty mesh";
                report.Issues.Add(new HealthIssue
                {
                    Category = "Geometry",
                    Title = "No renderable triangles",
                    Detail = "The native core produced an empty LOD0. The source may be point/curve-only or fully degenerate.",
                    Fix = "Re-export the mesh with faces, then prep again.",
                    Severity = HealthSeverity.Critical,
                    Penalty = 100
                });
                return report;
            }

            report.GeometryScore = ScoreGeometry(input, budget, report);
            report.LodScore = ScoreLods(input, budget, report);
            report.TextureScore = ScoreTextures(input, budget, report);
            report.MaterialScore = ScoreMaterials(input, budget, report);
            report.ColliderScore = ScoreColliders(input, report);
            report.HygieneScore = ScoreHygiene(input, report);

            double weighted =
                report.GeometryScore * (Weights[0] / 100.0) +
                report.LodScore * (Weights[1] / 100.0) +
                report.TextureScore * (Weights[2] / 100.0) +
                report.MaterialScore * (Weights[3] / 100.0) +
                report.ColliderScore * (Weights[4] / 100.0) +
                report.HygieneScore * (Weights[5] / 100.0);

            report.Score = ClampScore(weighted);
            report.Grade = GradeFromScore(report.Score);
            report.Headline = HeadlineFor(report);

            if (report.Issues.Count == 0)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Summary",
                    Title = "No shipping blockers found",
                    Detail = "Geometry, LOD chain, texture budget, materials, collider and topology are all within budget.",
                    Fix = "Ship it.",
                    Severity = HealthSeverity.Info,
                    Penalty = 0
                });
            }

            return report;
        }

        public static string GradeFromScore(int score)
        {
            if (score >= 95) return "A+";
            if (score >= 90) return "A";
            if (score >= 85) return "A-";
            if (score >= 80) return "B+";
            if (score >= 75) return "B";
            if (score >= 70) return "B-";
            if (score >= 60) return "C+";
            if (score >= 50) return "C";
            if (score >= 40) return "D";
            return "F";
        }

        private static string HeadlineFor(HealthReport report)
        {
            if (report.CriticalIssues.Any()) return "Blocking issues - fix before shipping";
            if (report.Score >= 92) return "Shipping ready";
            if (report.Score >= 82) return "Ready with minor notes";
            if (report.Score >= 68) return "Needs a quick cleanup pass";
            if (report.Score >= 55) return "Heavy optimization recommended";
            return "Rebuild or re-export from source";
        }

        private static int ScoreGeometry(AssetHealthInput input, PipelineBudget budget, HealthReport report)
        {
            double triRatio = input.Lod0Triangles / (double)Math.Max(1, budget.MaxTriangles);
            double triScore = 100.0 * Clamp01(1.0 - (triRatio - 0.75) / 2.25);

            double vertsPerTri = input.Lod0Vertices / (double)Math.Max(1, input.Lod0Triangles);
            double vertScore = 100.0 * Clamp01(1.0 - Math.Max(0.0, vertsPerTri - 1.5) / 2.5);

            double geometry = triScore * 0.75 + vertScore * 0.25;

            if (!input.HasUv0 && input.TextureCount > 0)
            {
                geometry *= 0.55;
                report.Issues.Add(new HealthIssue
                {
                    Category = "Geometry",
                    Title = "Missing UV0 on a textured asset",
                    Detail = $"{input.TextureCount} texture(s) are assigned, but the mesh has no UV0 channel. Materials will sample a single texel.",
                    Fix = "Re-export with UVs, or run the Texture Lab and author UVs before prep.",
                    Severity = HealthSeverity.Critical,
                    Penalty = 20
                });
            }

            if (triRatio > 1.15)
            {
                int over = (int)Math.Round((triRatio - 1.0) * 100.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Geometry",
                    Title = $"Over triangle budget by {over}%",
                    Detail = $"{input.Lod0Triangles:N0} tris vs a {budget.MaxTriangles:N0} budget.",
                    Fix = "Lower the target LOD triangles, split the asset, or raise the budget if this is a hero asset.",
                    Severity = triRatio > 2.0 ? HealthSeverity.Critical : HealthSeverity.Warning,
                    Penalty = (int)Math.Min(25.0, (triRatio - 1.0) * 12.0)
                });
            }

            if (vertsPerTri > 2.5)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Geometry",
                    Title = "Vertex-split triangle soup",
                    Detail = $"{vertsPerTri:F2} vertices per triangle. This usually means unindexed AI soup or fully split hard-edge wedges.",
                    Fix = "Keep crease-aware welding enabled and inspect the source for unmerged duplicate seams.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 6
                });
            }

            return ClampScore(geometry);
        }

        private static int ScoreLods(AssetHealthInput input, PipelineBudget budget, HealthReport report)
        {
            if (input.Lod0Triangles < 250)
                return 90; // LODs are irrelevant noise at this density; do not punish tiny props.

            int lod1 = Math.Max(0, input.Lod1Triangles);
            int lod2 = Math.Max(0, input.Lod2Triangles);
            double r1 = lod1 / (double)input.Lod0Triangles;
            double r2 = lod2 / (double)input.Lod0Triangles;

            double target1 = Math.Max(0.05, budget.TargetLod1Ratio);
            double target2 = Math.Max(0.03, budget.TargetLod2Ratio);

            double s1 = 100.0 * Clamp01(1.0 - Math.Abs(r1 - target1) / (target1 * 1.6));
            double s2 = 100.0 * Clamp01(1.0 - Math.Abs(r2 - target2) / (target2 * 1.6));

            if (r1 >= 0.98)
            {
                s1 = 0;
                report.Issues.Add(new HealthIssue
                {
                    Category = "LOD",
                    Title = "LOD1 did not reduce",
                    Detail = $"LOD1 has {lod1:N0} tris vs LOD0's {input.Lod0Triangles:N0}. The simplification pass likely collapsed to the source.",
                    Fix = "Allow sloppy fallback, lower the LOD1 ratio, or check for non-manifold geometry blocking collapses.",
                    Severity = HealthSeverity.Critical,
                    Penalty = 20
                });
            }
            else if (r1 > target1 * 1.30)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "LOD",
                    Title = "LOD1 is heavier than requested",
                    Detail = $"LOD1 is {r1:P0} of LOD0; the preset targets {target1:P0}.",
                    Fix = "Enable sloppy fallback or reduce the LOD1 ratio slider.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 12
                });
            }

            if (r2 > r1 * 1.02)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "LOD",
                    Title = "LOD2 is not lighter than LOD1",
                    Detail = $"LOD2 ({lod2:N0}) should be below LOD1 ({lod1:N0}).",
                    Fix = "Lower the LOD2 ratio. The native core regenerates both from LOD0.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 8
                });
            }
            else if (r2 > target2 * 1.45)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "LOD",
                    Title = "LOD2 is heavier than requested",
                    Detail = $"LOD2 is {r2:P0} of LOD0; the preset targets {target2:P0}.",
                    Fix = "Enable sloppy fallback or reduce the LOD2 ratio slider.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 8
                });
            }

            if (input.SloppyLod1 || input.SloppyLod2)
            {
                string which = input.SloppyLod1 && input.SloppyLod2 ? "LOD1 + LOD2" : (input.SloppyLod1 ? "LOD1" : "LOD2");
                report.Issues.Add(new HealthIssue
                {
                    Category = "LOD",
                    Title = "Sloppy simplification fallback used",
                    Detail = $"{which} needed meshopt_simplifySloppy, which can distort silhouettes.",
                    Fix = "Accept for a background prop, or raise the ratio / repair non-manifold geometry for hero assets.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 6
                });
            }

            double score = s1 * 0.55 + s2 * 0.45;
            if (input.SloppyLod1) score -= 8;
            if (input.SloppyLod2) score -= 8;
            return ClampScore(score);
        }

        private static int ScoreTextures(AssetHealthInput input, PipelineBudget budget, HealthReport report)
        {
            if (input.TextureCount <= 0) return 100;

            int cap = Math.Max(64, budget.MaxTextureDimension);
            double dimScore = input.MaxTextureDimension <= cap
                ? 100.0
                : 100.0 * Clamp01(1.0 - (input.MaxTextureDimension / (double)cap - 1.0) / 3.0);

            double vramScore = input.EstimatedTextureVramBytes <= budget.MaxTextureVramBytes
                ? 100.0
                : 100.0 * Clamp01(1.0 - (input.EstimatedTextureVramBytes / (double)Math.Max(1, budget.MaxTextureVramBytes) - 1.0) / 3.0);

            double npotPenalty = Math.Min(30.0, input.NonPowerOfTwoTextures * 6.0);
            double score = dimScore * 0.45 + vramScore * 0.55 - npotPenalty;

            if (input.MaxTextureDimension > cap)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Textures",
                    Title = "Texture exceeds resolution cap",
                    Detail = $"A {input.MaxTextureDimension}px map is above the {cap}px budget.",
                    Fix = $"Set the texture cap to {cap}px (or lower) in the prep settings.",
                    Severity = input.MaxTextureDimension > cap * 2 ? HealthSeverity.Warning : HealthSeverity.Info,
                    Penalty = 12
                });
            }

            if (input.EstimatedTextureVramBytes > budget.MaxTextureVramBytes)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Textures",
                    Title = "Texture VRAM over budget",
                    Detail = $"{MeshSentryFormat.BytesToMb(input.EstimatedTextureVramBytes)} MB estimated vs a {MeshSentryFormat.BytesToMb(budget.MaxTextureVramBytes)} MB budget.",
                    Fix = "Cap resolution, enable crunch/compression, or share an atlas between materials.",
                    Severity = HealthSeverity.Warning,
                    Penalty = 15
                });
            }

            if (input.NonPowerOfTwoTextures > 0)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Textures",
                    Title = $"{input.NonPowerOfTwoTextures} non-power-of-two texture(s)",
                    Detail = "NPOT maps are rescaled at import, which costs memory and can blur detail.",
                    Fix = "Author POT textures or let the Texture Lab rescale on write.",
                    Severity = HealthSeverity.Info,
                    Penalty = 4
                });
            }

            return ClampScore(score);
        }

        private static int ScoreMaterials(AssetHealthInput input, PipelineBudget budget, HealthReport report)
        {
            if (input.MaterialCount <= 0) return 100;

            double score = 100.0;
            if (input.MaterialCount > budget.MaxMaterials)
            {
                int over = input.MaterialCount - budget.MaxMaterials;
                score -= Math.Min(50.0, over * 15.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Materials",
                    Title = "Too many material slots",
                    Detail = $"{input.MaterialCount} materials for {input.SubmeshCount} submesh(es); the budget is {budget.MaxMaterials}.",
                    Fix = "Enable material consolidation or atlas the base-color maps.",
                    Severity = input.MaterialCount > budget.MaxMaterials * 2 ? HealthSeverity.Critical : HealthSeverity.Warning,
                    Penalty = Math.Min(20, over * 6)
                });
            }

            if (input.DuplicateMaterialCount > 0)
            {
                score -= Math.Min(30.0, input.DuplicateMaterialCount * 12.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Materials",
                    Title = $"{input.DuplicateMaterialCount} duplicate material(s)",
                    Detail = "Identical parameter/texture combinations were created more than once.",
                    Fix = "Turn on 'Consolidate identical materials' in the prep settings.",
                    Severity = HealthSeverity.Info,
                    Penalty = Math.Min(12, input.DuplicateMaterialCount * 4)
                });
            }

            return ClampScore(score);
        }

        private static int ScoreColliders(AssetHealthInput input, HealthReport report)
        {
            if (input.ColliderHullCount <= 0)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Collider",
                    Title = "No collider generated",
                    Detail = "The prefab has no physics representation.",
                    Fix = "Enable V-HACD convex hulls or primitive auto-fit before prep.",
                    Severity = HealthSeverity.Critical,
                    Penalty = 25
                });
                return 0;
            }

            double score = 100.0;
            if (input.ColliderHullCount > 8)
            {
                int extra = input.ColliderHullCount - 8;
                score -= Math.Min(35.0, extra * 5.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Collider",
                    Title = "Many convex hulls",
                    Detail = $"{input.ColliderHullCount} hulls add PhysX cooking time and broadphase cost.",
                    Fix = "Lower 'V-HACD Max Convex Hulls' or enable primitive auto-fit for simple shapes.",
                    Severity = HealthSeverity.Info,
                    Penalty = Math.Min(10, extra * 2)
                });
            }

            double colliderTriShare = input.ColliderTriangleCount / (double)Math.Max(1, input.Lod0Triangles);
            if (colliderTriShare > 0.85 && input.ColliderHullCount > 1)
            {
                score -= 12;
                report.Issues.Add(new HealthIssue
                {
                    Category = "Collider",
                    Title = "Collider nearly as dense as the render mesh",
                    Detail = $"{input.ColliderTriangleCount:N0} collider tris vs {input.Lod0Triangles:N0} render tris.",
                    Fix = "Use a lower V-HACD resolution or fewer hulls.",
                    Severity = HealthSeverity.Info,
                    Penalty = 5
                });
            }

            if (input.ColliderPrimitiveFitted)
                score = Math.Max(score, 96.0);

            return ClampScore(score);
        }

        private static int ScoreHygiene(AssetHealthInput input, HealthReport report)
        {
            double score = 100.0;

            if (input.NonManifoldEdges > 0)
            {
                double edgeShare = input.NonManifoldEdges / (double)Math.Max(1, input.Lod0Triangles * 3.0);
                score -= Math.Min(55.0, edgeShare * 1100.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Topology",
                    Title = $"{input.NonManifoldEdges:N0} non-manifold edge(s)",
                    Detail = "Edges shared by more than two faces break lightmap baking, collider cooking and simplification.",
                    Fix = "Run a mesh cleanup pass (delete interior faces, merge coincident geometry) before prep.",
                    Severity = edgeShare > 0.02 ? HealthSeverity.Critical : HealthSeverity.Warning,
                    Penalty = edgeShare > 0.02 ? 12 : 6
                });
            }

            if (input.UvOutOfRangeVertices > 0)
            {
                double share = input.UvOutOfRangeVertices / (double)Math.Max(1, input.Lod0Vertices);
                score -= Math.Min(20.0, share * 100.0);
                report.Issues.Add(new HealthIssue
                {
                    Category = "Topology",
                    Title = $"{input.UvOutOfRangeVertices:N0} UV0 vertices outside 0-1",
                    Detail = "Out-of-range UVs tile, which may be intentional for trim sheets and floors.",
                    Fix = "Verify the texture wrap mode, or rescale UVs into 0-1.",
                    Severity = HealthSeverity.Info,
                    Penalty = 4
                });
            }

            if (input.LooseVertices > 0)
            {
                double share = input.LooseVertices / (double)Math.Max(1, input.Lod0Vertices + input.LooseVertices);
                score -= Math.Min(5.0, share * 20.0);
            }

            if (input.DuplicateFacesRemoved > 0)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Topology",
                    Title = $"{input.DuplicateFacesRemoved:N0} duplicate face(s) auto-removed",
                    Detail = "Winding-insensitive duplicate triangles were stripped during welding.",
                    Fix = "No action needed - MeshSentry cleaned these automatically.",
                    Severity = HealthSeverity.Info,
                    Penalty = 0
                });
            }

            if (input.DegenerateRemoved > 0)
            {
                report.Issues.Add(new HealthIssue
                {
                    Category = "Topology",
                    Title = $"{input.DegenerateRemoved:N0} degenerate triangle(s) auto-removed",
                    Detail = "Zero-area or collapsed triangles were stripped during welding.",
                    Fix = "No action needed - MeshSentry cleaned these automatically.",
                    Severity = HealthSeverity.Info,
                    Penalty = 0
                });
            }

            return ClampScore(score);
        }

        private static void CollectMetrics(AssetHealthInput input, PipelineBudget budget, HealthReport report)
        {
            report.Metrics.Add($"{input.Lod0Triangles:N0} tris / {budget.MaxTriangles:N0} budget");
            report.Metrics.Add($"{input.Lod0Vertices:N0} verts");
            if (input.Lod0Triangles >= 250)
            {
                double r1 = input.Lod1Triangles / (double)Math.Max(1, input.Lod0Triangles);
                double r2 = input.Lod2Triangles / (double)Math.Max(1, input.Lod0Triangles);
                report.Metrics.Add($"LOD1 {r1:P0} · LOD2 {r2:P0}");
            }
            if (input.TextureCount > 0)
            {
                report.Metrics.Add($"{input.TextureCount} tex · {input.MaxTextureDimension}px · {MeshSentryFormat.BytesToMb(input.EstimatedTextureVramBytes)} MB");
            }
            else
            {
                report.Metrics.Add("No textures");
            }
            report.Metrics.Add($"{input.MaterialCount} mat / {budget.MaxMaterials}");
            report.Metrics.Add($"{input.ColliderHullCount} hull(s) · {input.ColliderTriangleCount:N0} col tris");
            if (input.NonManifoldEdges > 0 || input.UvOutOfRangeVertices > 0)
                report.Metrics.Add($"{input.NonManifoldEdges} non-manifold · {input.UvOutOfRangeVertices} bad UVs");
        }

        private static int ClampScore(double value)
        {
            if (double.IsNaN(value)) return 0;
            return (int)Math.Round(Math.Max(0.0, Math.Min(100.0, value)));
        }

        private static double Clamp01(double value) => value < 0.0 ? 0.0 : (value > 1.0 ? 1.0 : value);
    }

    public static class MeshSentryFormat
    {
        public static string BytesToMb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);

        public static string Triangles(int tris)
        {
            if (tris >= 1000000) return (tris / 1000000.0).ToString("0.00", CultureInfo.InvariantCulture) + "M";
            if (tris >= 1000) return (tris / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k";
            return tris.ToString(CultureInfo.InvariantCulture);
        }
    }
}
