using System;
using System.Collections.Generic;
using System.Linq;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// Opinionated starting points that encode what "shipping" means for each asset class.
    /// Every preset is a complete settings bundle: scale, crease, LOD chain, collider and budgets.
    /// </summary>
    public sealed class PipelinePreset
    {
        public string Id;
        public string DisplayName;
        public string Tagline;
        public string Description;

        public float TargetMeters = 1.5f;
        public float Lod1Ratio = 0.50f;
        public float Lod2Ratio = 0.25f;
        public float CreaseAngleDeg = 40f;
        public MsColliderMode ColliderMode = MsColliderMode.VhacdConvexHulls;
        public int MaxConvexHulls = 8;
        public bool UsePrimitiveFit = true;
        public bool GenerateLightmapUvs = true;
        public bool ConsolidateMaterials = true;
        public int TextureCap = 2048;

        public PipelineBudget Budget = new PipelineBudget();

        public static readonly PipelinePreset Prop = new PipelinePreset
        {
            Id = "prop",
            DisplayName = "Prop",
            Tagline = "Crates, tools, pickups",
            Description = "1.5 m, crisp 40 degree creases, 50/25 LOD chain, V-HACD, 2K cap.",
            TargetMeters = 1.5f,
            Lod1Ratio = 0.50f,
            Lod2Ratio = 0.25f,
            CreaseAngleDeg = 40f,
            ColliderMode = MsColliderMode.VhacdConvexHulls,
            MaxConvexHulls = 8,
            TextureCap = 2048,
            Budget = new PipelineBudget
            {
                MaxTriangles = 20000,
                MaxMaterials = 4,
                MaxTextureDimension = 2048,
                MaxTextureVramBytes = 24L * 1024L * 1024L,
                TargetLod1Ratio = 0.50f,
                TargetLod2Ratio = 0.25f
            }
        };

        public static readonly PipelinePreset Hero = new PipelinePreset
        {
            Id = "hero",
            DisplayName = "Hero",
            Tagline = "Weapons, hero props, characters-as-props",
            Description = "2 m, 35 degree creases, 65/35 LOD chain, 12 hulls, 4K cap, 48 MB.",
            TargetMeters = 2.0f,
            Lod1Ratio = 0.65f,
            Lod2Ratio = 0.35f,
            CreaseAngleDeg = 35f,
            ColliderMode = MsColliderMode.VhacdConvexHulls,
            MaxConvexHulls = 12,
            TextureCap = 4096,
            Budget = new PipelineBudget
            {
                MaxTriangles = 80000,
                MaxMaterials = 8,
                MaxTextureDimension = 4096,
                MaxTextureVramBytes = 48L * 1024L * 1024L,
                TargetLod1Ratio = 0.65f,
                TargetLod2Ratio = 0.35f
            }
        };

        public static readonly PipelinePreset Environment = new PipelinePreset
        {
            Id = "environment",
            DisplayName = "Environment",
            Tagline = "Modular walls, floors, set dressing",
            Description = "3 m module, 45 degree creases, 50/18 LOD chain, tiling-friendly 2K, 32 MB.",
            TargetMeters = 3.0f,
            Lod1Ratio = 0.50f,
            Lod2Ratio = 0.18f,
            CreaseAngleDeg = 45f,
            ColliderMode = MsColliderMode.VhacdConvexHulls,
            MaxConvexHulls = 8,
            TextureCap = 2048,
            Budget = new PipelineBudget
            {
                MaxTriangles = 35000,
                MaxMaterials = 6,
                MaxTextureDimension = 2048,
                MaxTextureVramBytes = 32L * 1024L * 1024L,
                TargetLod1Ratio = 0.50f,
                TargetLod2Ratio = 0.18f
            }
        };

        public static readonly PipelinePreset Foliage = new PipelinePreset
        {
            Id = "foliage",
            DisplayName = "Foliage",
            Tagline = "Cutout leaves, bushes, grass clumps",
            Description = "2.5 m, 55 degree creases, aggressive 45/15 LOD chain, box-first collider, 2K.",
            TargetMeters = 2.5f,
            Lod1Ratio = 0.45f,
            Lod2Ratio = 0.15f,
            CreaseAngleDeg = 55f,
            ColliderMode = MsColliderMode.VhacdConvexHulls,
            MaxConvexHulls = 4,
            UsePrimitiveFit = true,
            TextureCap = 2048,
            Budget = new PipelineBudget
            {
                MaxTriangles = 12000,
                MaxMaterials = 3,
                MaxTextureDimension = 2048,
                MaxTextureVramBytes = 24L * 1024L * 1024L,
                TargetLod1Ratio = 0.45f,
                TargetLod2Ratio = 0.15f
            }
        };

        public static readonly PipelinePreset Mobile = new PipelinePreset
        {
            Id = "mobile",
            DisplayName = "VR / Mobile",
            Tagline = "Quest, mobile, lightweight XR",
            Description = "1.2 m, 45 degree creases, 45/18 LOD chain, 6 hulls, 1K cap, 12 MB.",
            TargetMeters = 1.2f,
            Lod1Ratio = 0.45f,
            Lod2Ratio = 0.18f,
            CreaseAngleDeg = 45f,
            ColliderMode = MsColliderMode.VhacdConvexHulls,
            MaxConvexHulls = 6,
            TextureCap = 1024,
            Budget = new PipelineBudget
            {
                MaxTriangles = 8000,
                MaxMaterials = 3,
                MaxTextureDimension = 1024,
                MaxTextureVramBytes = 12L * 1024L * 1024L,
                TargetLod1Ratio = 0.45f,
                TargetLod2Ratio = 0.18f
            }
        };

        public static readonly PipelinePreset[] All = { Prop, Hero, Environment, Foliage, Mobile };

        public static PipelinePreset Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return Prop;
            return All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Prop;
        }

        public static IEnumerable<string> AllIds => All.Select(p => p.Id);

        public override string ToString() => DisplayName;
    }
}
