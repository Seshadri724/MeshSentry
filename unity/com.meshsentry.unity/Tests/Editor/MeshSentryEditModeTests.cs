using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace MeshSentry.Unity.Editor.Tests
{
    public class MeshSentryEditModeTests
    {
        [Test]
        public void NativeLibraryLoadsAndReturnsVersion()
        {
            string ver = MeshSentryNativeBridge.GetCoreVersion();
            Assert.IsFalse(string.IsNullOrEmpty(ver));
            Assert.IsTrue(ver.Contains("meshopt-vhacd"));
        }

        [Test]
        public void NativeProcessesObjIntoLodsAndConvexHulls()
        {
            string tmpObj = Path.Combine(Path.GetTempPath(), $"ms_unity_test_{Guid.NewGuid():N}.obj");
            try
            {
                File.WriteAllText(tmpObj,
                    "v -1 -1 -1\nv 1 -1 -1\nv 1 1 -1\nv -1 1 -1\n" +
                    "v -1 -1  1\nv 1 -1  1\nv 1 1  1\nv -1 1  1\n" +
                    "f 1 4 3 2\nf 5 6 7 8\nf 1 2 6 5\nf 3 4 8 7\nf 1 5 8 4\nf 2 3 7 6\n");

                var opts = new MsProcessOptions
                {
                    targetMaxMeters = 2.0,
                    lod1Ratio = 0.5,
                    lod2Ratio = 0.25,
                    creaseAngleDeg = 40.0,
                    normalWeight = 0.5,
                    uvWeight = 0.5,
                    pivotMode = (int)MsPivotMode.BottomCenter,
                    colliderMode = (int)MsColliderMode.VhacdConvexHulls,
                    maxConvexHulls = 8,
                    vhacdResolution = 50000,
                    allowSloppyFallback = 1
                };

                var res = MeshSentryNativeBridge.ProcessAssetToUnityMeshes(tmpObj, "CubeTest", opts);
                Assert.IsTrue(res.Success, res.ErrorMessage);
                Assert.AreEqual(24, res.Lod0.Mesh.vertexCount);
                Assert.AreEqual(36, res.Lod0.Mesh.GetIndexCount(0));
                Assert.GreaterOrEqual(res.ColliderHulls.Count, 1);
                Assert.AreEqual(MsColliderHint.Box, res.ColliderHint);
            }
            finally
            {
                if (File.Exists(tmpObj)) File.Delete(tmpObj);
            }
        }

        [Test]
        public void RulesetResolvesUiAndFoliageProfilesCorrectly()
        {
            var rules = ScriptableObject.CreateInstance<MeshSentryRuleset>();
            var uiProf = rules.ResolveProfile("Assets/UI/HUD_Banner.png");
            Assert.IsFalse(uiProf.requirePowerOfTwo);
            Assert.IsTrue(uiProf.allowAlpha);

            var foliageProf = rules.ResolveProfile("Assets/Incoming_AI/Foliage/Fern.png");
            Assert.IsTrue(foliageProf.allowAlpha);
            Assert.IsTrue(rules.IsWatchedStagingPath("Assets/Incoming_AI/chair.glb"));
            Assert.IsFalse(rules.IsWatchedStagingPath("Assets/Characters/Hero.fbx"));
            UnityEngine.Object.DestroyImmediate(rules);
        }

        [Test]
        public void CompressedVramMathMatchesDesktopBudgets()
        {
            var tex = new Texture2D(1024, 1024, TextureFormat.RGB24, true);
            long bytes = MeshSentryTextureUtility.EstimateCompressedVramBytes(tex, null);
            Assert.Greater(bytes, 550000);
            Assert.Less(bytes, 1500000);
            UnityEngine.Object.DestroyImmediate(tex);
        }

        [Test]
        public void TelemetryParserReadsNativeFieldsAndBooleans()
        {
            const string json = "{\"format\":\"GLB\",\"raw_vertices\":6,\"lod0_tris\":2,\"uv0_present\":true," +
                                "\"collider_hint\":\"box\",\"scale_applied\":0.9000,\"note\":\"a \\\"quoted\\\" value\"}";
            var telemetry = MeshSentryTelemetry.Parse(json);
            Assert.AreEqual("GLB", telemetry.GetString("format"));
            Assert.AreEqual(6, telemetry.GetInt("raw_vertices"));
            Assert.AreEqual(2, telemetry.GetInt("lod0_tris"));
            Assert.IsTrue(telemetry.GetBool("uv0_present"));
            Assert.AreEqual("box", telemetry.GetString("collider_hint"));
            Assert.AreEqual(0.9, telemetry.GetDouble("scale_applied"), 1e-6);
            Assert.AreEqual("a \"quoted\" value", telemetry.GetString("note"));
            Assert.IsFalse(telemetry.Has("missing"));
            Assert.AreEqual(-1, telemetry.GetInt("missing", -1));
        }

        [Test]
        public void HealthRubricRewardsCleanAssetAndFailsBloatedAsset()
        {
            var clean = new AssetHealthInput
            {
                Format = "GLB",
                Lod0Triangles = 12000,
                Lod1Triangles = 6000,
                Lod2Triangles = 3000,
                Lod0Vertices = 9000,
                SourceTriangles = 12000,
                TextureCount = 2,
                MaterialCount = 2,
                SubmeshCount = 2,
                MaxTextureDimension = 2048,
                EstimatedTextureVramBytes = 10L * 1024L * 1024L,
                ColliderHullCount = 3,
                ColliderTriangleCount = 400,
                HasUv0 = true,
                Budget = new PipelineBudget { MaxTriangles = 20000, MaxMaterials = 4, MaxTextureDimension = 2048, MaxTextureVramBytes = 24L * 1024L * 1024L }
            };

            var cleanReport = MeshSentryAssetHealth.Evaluate(clean);
            Assert.GreaterOrEqual(cleanReport.Score, 95, cleanReport.ToString());
            Assert.AreEqual("A+", cleanReport.Grade);
            Assert.IsTrue(cleanReport.IsShippingReady);

            var bloated = new AssetHealthInput
            {
                Format = "FBX",
                Lod0Triangles = 120000,
                Lod1Triangles = 120000,
                Lod2Triangles = 120000,
                Lod0Vertices = 360000,
                SourceTriangles = 150000,
                TextureCount = 8,
                MaterialCount = 12,
                SubmeshCount = 12,
                DuplicateMaterialCount = 4,
                MaxTextureDimension = 4096,
                NonPowerOfTwoTextures = 2,
                EstimatedTextureVramBytes = 100L * 1024L * 1024L,
                ColliderHullCount = 0,
                HasUv0 = false,
                NonManifoldEdges = 5000,
                UvOutOfRangeVertices = 1000,
                DegenerateRemoved = 40,
                DuplicateFacesRemoved = 120,
                Budget = new PipelineBudget { MaxTriangles = 20000, MaxMaterials = 4, MaxTextureDimension = 2048, MaxTextureVramBytes = 24L * 1024L * 1024L }
            };

            var badReport = MeshSentryAssetHealth.Evaluate(bloated);
            Assert.LessOrEqual(badReport.Score, 45, badReport.ToString());
            Assert.IsFalse(badReport.IsShippingReady);
            Assert.IsTrue(badReport.CriticalIssues.Any());
            Assert.LessOrEqual(badReport.TopIssues.Count(), 4);
            Assert.IsTrue(badReport.Issues.Any(i => i.Category == "Collider"));
            Assert.IsTrue(badReport.Issues.Any(i => i.Category == "LOD"));
        }

        [Test]
        public void HealthGradesFollowDocumentedThresholds()
        {
            Assert.AreEqual("A+", MeshSentryAssetHealth.GradeFromScore(97));
            Assert.AreEqual("A", MeshSentryAssetHealth.GradeFromScore(90));
            Assert.AreEqual("B+", MeshSentryAssetHealth.GradeFromScore(80));
            Assert.AreEqual("C", MeshSentryAssetHealth.GradeFromScore(50));
            Assert.AreEqual("F", MeshSentryAssetHealth.GradeFromScore(10));
        }

        [Test]
        public void BatchReportExportsEscapedCsvJsonAndMarkdown()
        {
            var report = new MeshSentryBatchReport
            {
                Input = "Assets/Incoming_AI",
                Preset = "prop",
                NativeCore = "1.2.0-test",
                RenderPipeline = "URP"
            };
            report.Entries.Add(new AssetReportEntry
            {
                Name = "Crate, Large",
                SourcePath = "Assets/Incoming_AI/Crate, Large.glb",
                PrefabPath = "Assets/Incoming_AI/Ready/Crate, Large/Crate, Large_Shipping.prefab",
                Format = "GLB",
                Status = "OK",
                Score = 93,
                Grade = "A",
                Lod0Triangles = 1200,
                Lod1Triangles = 600,
                Lod2Triangles = 300,
                MaterialCount = 1,
                TextureCount = 2,
                ColliderHullCount = 2,
                TextureVramBytes = 4L * 1024L * 1024L,
                HealthLine = "A 93/100 Shipping ready",
                TopIssues = new List<string> { "Heavy \"detail\" on trim" }
            });
            report.Entries.Add(new AssetReportEntry
            {
                Name = "Rigged",
                Status = "SKIPPED",
                Message = "Skinned mesh protected"
            });

            string csv = report.ToCsv();
            Assert.IsTrue(csv.Contains("\"Crate, Large\""), csv);
            Assert.IsTrue(csv.Contains("SKIPPED"));

            string json = report.ToJson();
            Assert.IsTrue(json.Contains("Crate, Large"));
            Assert.IsTrue(json.Contains("\\\"detail\\\""));
            Assert.IsTrue(json.Contains("\"averageGrade\":\"A\""));

            string markdown = report.ToMarkdown();
            Assert.IsTrue(markdown.Contains("Batch Asset Report"));
            Assert.IsTrue(markdown.Contains("Crate, Large"));
            Assert.IsTrue(markdown.Contains("Rigged"));
        }

        [Test]
        public void RulesetResolvesLongestPrefixRegardlessOfListOrder()
        {
            var rules = ScriptableObject.CreateInstance<MeshSentryRuleset>();
            rules.pathOverrides = new List<PathRuleProfile>
            {
                new PathRuleProfile { name = "Broad Incoming", folderPrefix = "Assets/Incoming_AI/" },
                new PathRuleProfile { name = "Specific Hero", folderPrefix = "Assets/Incoming_AI/Heroes/" },
                new PathRuleProfile { name = "Defaults", folderPrefix = "Assets/" }
            };

            var resolved = rules.ResolveProfile("Assets/Incoming_AI/Heroes/Knight.fbx");
            Assert.AreEqual("Specific Hero", resolved.name);
            Assert.IsTrue(rules.IsWatchedStagingPath("Assets/Incoming_AI/Heroes/Knight.fbx"));
            Assert.IsFalse(rules.IsWatchedStagingPath("Assets/Characters/Knight.fbx"));

            rules.SortBySpecificity();
            Assert.AreEqual("Assets/Incoming_AI/Heroes/", rules.pathOverrides[0].folderPrefix);
            Assert.IsEmpty(rules.Validate());
            UnityEngine.Object.DestroyImmediate(rules);
        }

        [Test]
        public void PipelinePresetsAreCoherent()
        {
            Assert.GreaterOrEqual(PipelinePreset.All.Length, 4);
            foreach (var preset in PipelinePreset.All)
            {
                Assert.IsNotEmpty(preset.Id);
                Assert.IsNotEmpty(preset.DisplayName);
                Assert.Greater(preset.Lod1Ratio, preset.Lod2Ratio, preset.Id);
                Assert.Greater(preset.TargetMeters, 0f, preset.Id);
                Assert.Greater(preset.Budget.MaxTriangles, 0, preset.Id);
                Assert.Greater(preset.Budget.MaxTextureVramBytes, 0, preset.Id);
                Assert.AreEqual(preset.TextureCap, preset.Budget.MaxTextureDimension, preset.Id);
                Assert.GreaterOrEqual(preset.TextureCap, 512);
            }

            Assert.AreEqual("prop", PipelinePreset.Find("PROP").Id);
            Assert.AreEqual("prop", PipelinePreset.Find("does-not-exist").Id);
        }
    }
}
