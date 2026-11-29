using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// Non-intrusive staging import guard. Only assets under the ruleset's watched folders are
    /// touched: normal maps become linear NormalMaps, masks stay linear, models get sane mesh
    /// compression, and budget overruns raise one actionable warning per import.
    /// </summary>
    public class MeshSentryPostprocessor : AssetPostprocessor
    {
        private void OnPreprocessTexture()
        {
            var ruleset = MeshSentryRuleset.LoadOrGetDefault();
            if (!ruleset.IsWatchedStagingPath(assetPath)) return;

            var profile = ruleset.ResolveProfile(assetPath);
            if (!(assetImporter is TextureImporter importer)) return;

            string lower = assetPath.ToLowerInvariant();
            bool isNormal = lower.Contains("normal") || lower.Contains("_nrm") ||
                            lower.EndsWith("_n.png") || lower.EndsWith("_n.tga") || lower.EndsWith("_n.jpg");
            bool isLinearMask = lower.Contains("maskmap") || lower.Contains("metallic") || lower.Contains("roughness") ||
                                lower.Contains("_ao") || lower.Contains("occlusion") || lower.Contains("_orm") ||
                                lower.Contains("specular");

            if (isNormal)
            {
                importer.textureType = TextureImporterType.NormalMap;
                importer.sRGBTexture = false;
            }
            else if (isLinearMask)
            {
                importer.sRGBTexture = false;
                if (importer.textureType == TextureImporterType.Default)
                    importer.textureType = TextureImporterType.Default;
            }
            else if (profile.spriteImport)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spritePixelsPerUnit = 100f;
            }

            bool isAlbedo = lower.Contains("albedo") || lower.Contains("basecolor") || lower.Contains("base_color") ||
                            lower.Contains("diffuse") || lower.Contains("_d.");
            if (profile.allowAlpha && isAlbedo)
                importer.alphaIsTransparency = true;

            importer.npotScale = profile.requirePowerOfTwo ? TextureImporterNPOTScale.ToNearest : TextureImporterNPOTScale.None;

            if (importer.maxTextureSize > profile.maxTextureResolution)
                importer.maxTextureSize = profile.maxTextureResolution;

            importer.mipmapEnabled = profile.requireMipmaps;
            if (!profile.requireMipmaps && importer.textureType == TextureImporterType.Sprite)
                importer.mipmapEnabled = false;
        }

        private void OnPreprocessModel()
        {
            var ruleset = MeshSentryRuleset.LoadOrGetDefault();
            if (!ruleset.IsWatchedStagingPath(assetPath)) return;

            var profile = ruleset.ResolveProfile(assetPath);
            if (!(assetImporter is ModelImporter importer)) return;

            importer.importCameras = false;
            importer.importLights = false;
            importer.importVisibility = false;
            importer.importBlendShapes = true;
            importer.isReadable = false;
            importer.meshOptimizationFlags = MeshOptimizationFlags.Everything;
            if (importer.meshCompression == ModelImporterMeshCompression.Off)
                importer.meshCompression = ModelImporterMeshCompression.Medium;

            if (profile.generateLightmapUvs)
                importer.generateSecondaryUV = true;
        }

        private void OnPostprocessModel(GameObject root)
        {
            if (root == null) return;
            var ruleset = MeshSentryRuleset.LoadOrGetDefault();
            if (!ruleset.IsWatchedStagingPath(assetPath)) return;

            var profile = ruleset.ResolveProfile(assetPath);
            int totalTris = 0;
            int materialSlots = 0;
            bool isSkinned = false;
            var uniqueMaterials = new HashSet<Material>();

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                CountMesh(mf.sharedMesh, ref totalTris);
                var renderer = mf.GetComponent<MeshRenderer>();
                if (renderer != null) CountMaterials(renderer.sharedMaterials, uniqueMaterials, ref materialSlots);
            }

            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                isSkinned = true;
                if (smr.sharedMesh != null) CountMesh(smr.sharedMesh, ref totalTris);
                CountMaterials(smr.sharedMaterials, uniqueMaterials, ref materialSlots);
            }

            if (profile.maxTrianglesError > 0 && totalTris > profile.maxTrianglesError)
            {
                Debug.LogWarning($"[MeshSentry Pro] Staged asset '{assetPath}' has {totalTris:N0} tris (budget: {profile.maxTrianglesError:N0}). Run Tools -> MeshSentry Pro -> Asset-Prep Engine to generate LODs & V-HACD colliders.");
            }

            if (profile.maxMaterialSlots > 0 && uniqueMaterials.Count > profile.maxMaterialSlots)
            {
                Debug.LogWarning($"[MeshSentry Pro] Staged asset '{assetPath}' uses {uniqueMaterials.Count} unique materials (budget: {profile.maxMaterialSlots}). Enable material consolidation during prep or atlas the maps.");
            }

            if (isSkinned)
            {
                Debug.Log($"[MeshSentry Pro] '{assetPath}' is rigged. MeshSentry prep will refuse destructive static baking so skin weights stay intact.");
            }
        }

        private static void CountMesh(Mesh mesh, ref int triTotal)
        {
            for (int s = 0; s < mesh.subMeshCount; s++)
                triTotal += (int)(mesh.GetIndexCount(s) / 3);
        }

        private static void CountMaterials(Material[] materials, HashSet<Material> unique, ref int slots)
        {
            if (materials == null) return;
            slots += materials.Length;
            foreach (var mat in materials)
                if (mat != null) unique.Add(mat);
        }
    }
}
