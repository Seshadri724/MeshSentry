using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// Builds pipeline-correct materials (URP / HDRP / Built-in) from the native PBR description,
    /// imports extracted PNGs with the right sRGB/normal/mip settings, packs mask maps, and can
    /// consolidate visually identical materials to cut material slots and draw calls.
    /// </summary>
    public static class MeshSentryMaterialFactory
    {
        public sealed class BuildResult
        {
            public readonly List<Material> Materials = new List<Material>();
            public int DuplicateMaterialCount;
            public int TextureCount;
            public int MaxTextureDimension;
            public long EstimatedVramBytes;
            public int NonPowerOfTwoTextures;
            public int SourceOversizeTextures;
            public string ShaderName = "Standard";
        }

        public static BuildResult Build(
            ManagedProcessedAsset asset,
            string readyDir,
            string sourceDirFull,
            string baseName,
            int textureCap,
            bool consolidateMaterials)
        {
            var result = new BuildResult();
            var rp = GraphicsSettings.currentRenderPipeline;
            string rpName = rp != null ? rp.GetType().Name : "";
            bool isHdrp = rpName.IndexOf("HDRender", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          rpName.IndexOf("HighDefinition", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isUrp = rpName.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         rpName.IndexOf("URP", StringComparison.OrdinalIgnoreCase) >= 0;

            string shaderName = isHdrp ? "HDRP/Lit" : (isUrp ? "Universal Render Pipeline/Lit" : "Standard");
            Shader shader = Shader.Find(shaderName) ?? Shader.Find("Standard");
            result.ShaderName = shader != null ? shader.name : "Standard";

            string texDir = $"{readyDir}/Textures";
            string matDir = $"{readyDir}/Materials";
            Directory.CreateDirectory(Path.GetFullPath(texDir));
            Directory.CreateDirectory(Path.GetFullPath(matDir));

            var normalTexIndices = new HashSet<int>();
            var usedTexIndices = new HashSet<int>();
            foreach (var md in asset.Materials)
            {
                if (md.NormalTex >= 0) normalTexIndices.Add(md.NormalTex);
                if (md.BaseColorTex >= 0) usedTexIndices.Add(md.BaseColorTex);
                if (md.NormalTex >= 0) usedTexIndices.Add(md.NormalTex);
                if (md.MetallicRoughnessTex >= 0) usedTexIndices.Add(md.MetallicRoughnessTex);
                if (md.MetallicTex >= 0) usedTexIndices.Add(md.MetallicTex);
                if (md.RoughnessTex >= 0) usedTexIndices.Add(md.RoughnessTex);
                if (md.OcclusionTex >= 0) usedTexIndices.Add(md.OcclusionTex);
                if (md.EmissiveTex >= 0) usedTexIndices.Add(md.EmissiveTex);
            }

            int cap = Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(32, textureCap)), 32, 8192);
            var importedTextures = new Texture2D[asset.Textures.Count];
            var countedTextureIds = new HashSet<int>();
            var countedTextureAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < asset.Textures.Count; i++)
            {
                var td = asset.Textures[i];
                if (usedTexIndices.Count > 0 && !usedTexIndices.Contains(i)) continue;

                if (td.PngBytes != null && td.PngBytes.Length > 0)
                {
                    string safeName = Sanitize(string.IsNullOrEmpty(td.Name) ? $"Tex_{i}" : td.Name);
                    string texAssetPath = $"{texDir}/{baseName}_{i}_{safeName}.png";
                    importedTextures[i] = WriteAndImportTexture(texAssetPath, td.PngBytes, td.IsSrgb, normalTexIndices.Contains(i), cap);
                    CountTexture(importedTextures[i], cap, result, countedTextureIds, countedTextureAssetPaths, assetPath: texAssetPath);
                }
                else if (!string.IsNullOrEmpty(td.SourcePath))
                {
                    string rel = NormalizeSourcePath(td.SourcePath);
                    if (!string.IsNullOrEmpty(rel))
                    {
                        importedTextures[i] = AssetDatabase.LoadAssetAtPath<Texture2D>(rel);
                        CountTexture(importedTextures[i], cap, result, countedTextureIds, countedTextureAssetPaths, rel);
                    }
                }

                if (importedTextures[i] != null && td.Width > cap)
                    result.SourceOversizeTextures++;
            }

            Texture2D GetTex(int idx) => (idx >= 0 && idx < importedTextures.Length) ? importedTextures[idx] : null;

            // Loose-texture fallback for OBJ/FBX assets that ship textures next to the model.
            // Copies are pulled into Ready/.../Textures so the shipping prefab is self-contained.
            Dictionary<string, Texture2D> looseMaps = null;
            if (usedTexIndices.Count == 0 && asset.Materials.Count > 0)
            {
                looseMaps = new Dictionary<string, Texture2D>();
                looseMaps["albedo"] = ImportLooseTexture(sourceDirFull, texDir, baseName, "Albedo",
                    new[] { "albedo", "basecolor", "base_color", "diffuse" }, new[] { "_d", "_col" }, false, cap);
                looseMaps["normal"] = ImportLooseTexture(sourceDirFull, texDir, baseName, "Normal",
                    new[] { "normal", "norm" }, new[] { "_n", "_nrm" }, true, cap);
                looseMaps["metallic"] = ImportLooseTexture(sourceDirFull, texDir, baseName, "Metallic",
                    new[] { "metallic", "metalness" }, new[] { "_m", "_met" }, false, cap);
                looseMaps["roughness"] = ImportLooseTexture(sourceDirFull, texDir, baseName, "Roughness",
                    new[] { "roughness" }, new[] { "_r", "_rough" }, false, cap);
                looseMaps["ao"] = ImportLooseTexture(sourceDirFull, texDir, baseName, "AO",
                    new[] { "occlusion", "ambient" }, new[] { "_ao" }, false, cap);

                foreach (var tex in looseMaps.Values)
                    CountTexture(tex, cap, result, countedTextureIds, countedTextureAssetPaths, AssetDatabase.GetAssetPath(tex));
            }

            var matCache = new Dictionary<string, Material>(StringComparer.Ordinal);
            for (int m = 0; m < asset.Materials.Count; m++)
            {
                var md = asset.Materials[m];
                string key = BuildConsolidationKey(md);
                if (consolidateMaterials && matCache.TryGetValue(key, out Material existing) && existing != null)
                {
                    result.Materials.Add(existing);
                    result.DuplicateMaterialCount++;
                    continue;
                }

                string matName = string.IsNullOrEmpty(md.Name) ? $"Mat_{m}" : md.Name;
                matName = Sanitize(matName);
                string matAssetPath = $"{matDir}/{baseName}_Mat_{m}_{matName}.mat";
                var mat = new Material(shader) { name = Path.GetFileNameWithoutExtension(matAssetPath) };

                Texture2D albedo = GetTex(md.BaseColorTex);
                Texture2D normal = GetTex(md.NormalTex);
                Texture2D mrPacked = GetTex(md.MetallicRoughnessTex);
                Texture2D metallic = GetTex(md.MetallicTex);
                Texture2D roughness = GetTex(md.RoughnessTex);
                Texture2D ao = GetTex(md.OcclusionTex);
                Texture2D emissive = GetTex(md.EmissiveTex);

                if (albedo == null && normal == null && mrPacked == null && metallic == null &&
                    roughness == null && emissive == null && looseMaps != null)
                {
                    looseMaps.TryGetValue("albedo", out albedo);
                    looseMaps.TryGetValue("normal", out normal);
                    looseMaps.TryGetValue("metallic", out metallic);
                    looseMaps.TryGetValue("roughness", out roughness);
                    looseMaps.TryGetValue("ao", out ao);
                }

                ConfigureMaterial(mat, md, isUrp, isHdrp, albedo, normal, mrPacked, metallic, roughness, ao, emissive,
                    texDir, cap);

                ReplaceAsset(mat, matAssetPath);
                result.Materials.Add(mat);
                matCache[key] = mat;
            }

            if (result.Materials.Count == 0)
            {
                var fallback = new Material(shader) { name = $"{baseName}_Mat" };
                ReplaceAsset(fallback, $"{matDir}/{baseName}_Mat.mat");
                result.Materials.Add(fallback);
            }

            return result;
        }

        private static void ConfigureMaterial(
            Material mat,
            ManagedMaterialData md,
            bool isUrp,
            bool isHdrp,
            Texture2D albedo,
            Texture2D normal,
            Texture2D mrPacked,
            Texture2D metallic,
            Texture2D roughness,
            Texture2D ao,
            Texture2D emissive,
            string texDir,
            int cap)
        {
            // Base color factor + map
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", md.BaseColor);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", md.BaseColor);
            if (albedo != null)
            {
                if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", albedo);
                if (mat.HasProperty("_BaseColorMap")) mat.SetTexture("_BaseColorMap", albedo);
                if (!mat.HasProperty("_BaseMap") && !mat.HasProperty("_BaseColorMap")) mat.mainTexture = albedo;
            }

            // Normal map: URP/Built-in use _BumpMap, HDRP uses _NormalMap
            if (normal != null)
            {
                if (mat.HasProperty("_BumpMap"))
                {
                    mat.SetTexture("_BumpMap", normal);
                    mat.EnableKeyword("_NORMALMAP");
                }
                if (mat.HasProperty("_NormalMap"))
                {
                    mat.SetTexture("_NormalMap", normal);
                    mat.EnableKeyword("_NORMALMAP");
                }
            }

            if (ao != null && mat.HasProperty("_OcclusionMap"))
                mat.SetTexture("_OcclusionMap", ao);

            if (emissive != null || md.EmissiveColor.maxColorComponent > 0.001f)
            {
                if (mat.HasProperty("_EmissionColor")) mat.SetColor("_EmissionColor", md.EmissiveColor);
                if (mat.HasProperty("_EmissiveColor"))
                {
                    mat.SetColor("_EmissiveColor", md.EmissiveColor);
                    mat.SetColor("_EmissiveColorLDR", md.EmissiveColor);
                    if (emissive != null) mat.SetTexture("_EmissiveColorMap", emissive);
                }
                if (emissive != null && mat.HasProperty("_EmissionMap")) mat.SetTexture("_EmissionMap", emissive);
                mat.EnableKeyword("_EMISSION");
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }

            bool hasPbrMap = mrPacked != null || metallic != null || roughness != null;

            if (hasPbrMap)
            {
                int targetRes = cap;
                Texture2D refTex = mrPacked ?? metallic ?? roughness ?? ao;
                if (refTex != null)
                    targetRes = Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(refTex.width, refTex.height)), 64, cap);

                string texDirPath = $"{texDir}";
                if (isHdrp)
                {
                    string maskPath = $"{texDirPath}/{mat.name}_MaskMap.png";
                    MeshSentryTextureUtility.PackPbrTexture(
                        maskPath, PbrPackMode.HdrpMaskMap, targetRes,
                        metallic, ao, roughness, !md.RoughnessIsGlossiness,
                        mrPacked, md.MetallicFactor, md.RoughnessFactor);
                    var maskTex = AssetDatabase.LoadAssetAtPath<Texture2D>(maskPath);
                    if (maskTex != null && mat.HasProperty("_MaskMap")) mat.SetTexture("_MaskMap", maskTex);
                }
                else
                {
                    string metPath = $"{texDirPath}/{mat.name}_MetallicSmoothness.png";
                    MeshSentryTextureUtility.PackPbrTexture(
                        metPath, PbrPackMode.UrpMetallicSmoothness, targetRes,
                        metallic, ao, roughness, !md.RoughnessIsGlossiness,
                        mrPacked, md.MetallicFactor, md.RoughnessFactor);
                    var metTex = AssetDatabase.LoadAssetAtPath<Texture2D>(metPath);
                    if (metTex != null && mat.HasProperty("_MetallicGlossMap"))
                    {
                        mat.SetTexture("_MetallicGlossMap", metTex);
                        mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                    }
                }

                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 1f);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 1f);
            }
            else
            {
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", Mathf.Clamp01(md.MetallicFactor));
                float smoothness = Mathf.Clamp01(1f - md.RoughnessFactor);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
            }

            if (md.DoubleSided)
            {
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", 0f);
                if (mat.HasProperty("_DoubleSidedEnable")) mat.SetFloat("_DoubleSidedEnable", 1f);
                mat.doubleSidedGI = true;
            }

            switch (md.AlphaMode)
            {
                case 1: // MASK / cutout
                    if (isHdrp)
                    {
                        if (mat.HasProperty("_AlphaCutoffEnable")) mat.SetFloat("_AlphaCutoffEnable", 1f);
                        if (mat.HasProperty("_AlphaCutoff")) mat.SetFloat("_AlphaCutoff", md.AlphaCutoff > 0f ? md.AlphaCutoff : 0.5f);
                    }
                    else
                    {
                        if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 1f);
                        if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", md.AlphaCutoff > 0f ? md.AlphaCutoff : 0.5f);
                        if (mat.HasProperty("_Mode")) mat.SetFloat("_Mode", 1f);
                        mat.EnableKeyword("_ALPHATEST_ON");
                        mat.renderQueue = 2450;
                    }
                    break;

                case 2: // BLEND
                    if (isHdrp)
                    {
                        if (mat.HasProperty("_SurfaceType")) mat.SetFloat("_SurfaceType", 1f);
                        if (mat.HasProperty("_TransparentZWrite")) mat.SetFloat("_TransparentZWrite", 0f);
                        if (mat.HasProperty("_AlphaCutoffEnable")) mat.SetFloat("_AlphaCutoffEnable", 0f);
                    }
                    else if (isUrp)
                    {
                        if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                        if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
                        if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                        if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                        if (mat.HasProperty("_AlphaClip")) mat.SetFloat("_AlphaClip", 0f);
                        mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                        mat.DisableKeyword("_ALPHATEST_ON");
                    }
                    else
                    {
                        if (mat.HasProperty("_Mode")) mat.SetFloat("_Mode", 3f);
                        if (mat.HasProperty("_SrcBlend")) mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                        if (mat.HasProperty("_DstBlend")) mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                        if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                        mat.EnableKeyword("_ALPHABLEND_ON");
                        mat.DisableKeyword("_ALPHATEST_ON");
                    }
                    mat.renderQueue = (int)RenderQueue.Transparent;
                    mat.SetOverrideTag("RenderType", "Transparent");
                    break;
            }
        }

        private static Texture2D ImportLooseTexture(
            string sourceDirFull,
            string texDir,
            string baseName,
            string role,
            string[] keys,
            string[] exactEndings,
            bool isNormal,
            int cap)
        {
            string assetPath = FindLooseSiblingPath(sourceDirFull, keys, exactEndings);
            if (string.IsNullOrEmpty(assetPath)) return null;

            string sourceFull = Path.GetFullPath(assetPath);
            if (!File.Exists(sourceFull)) return null;

            string ext = Path.GetExtension(sourceFull).ToLowerInvariant();
            if (ext == ".jpeg") ext = ".jpg";
            string destAssetPath = $"{texDir}/{baseName}_{role}{ext}";
            string destFull = Path.GetFullPath(destAssetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(destFull));
            File.Copy(sourceFull, destFull, true);

            AssetDatabase.ImportAsset(destAssetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(destAssetPath) is TextureImporter imp)
            {
                imp.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                imp.sRGBTexture = !isNormal && role != "Metallic" && role != "Roughness" && role != "AO";
                imp.mipmapEnabled = true;
                imp.isReadable = false;
                imp.maxTextureSize = cap;
                imp.npotScale = TextureImporterNPOTScale.ToNearest;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(destAssetPath);
        }

        private static string FindLooseSiblingPath(string sourceDirFull, string[] keys, string[] exactEndings)
        {
            if (!Directory.Exists(sourceDirFull)) return null;
            var files = Directory.GetFiles(sourceDirFull);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files)
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".png" && ext != ".tga" && ext != ".jpg" && ext != ".jpeg" && ext != ".bmp" && ext != ".psd")
                    continue;
                string stem = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                bool match = keys.Any(k => stem.Contains(k)) || exactEndings.Any(e => stem.EndsWith(e));
                if (!match) continue;

                string rel = NormalizeSourcePath(f);
                if (!string.IsNullOrEmpty(rel)) return rel;
            }
            return null;
        }

        private static string NormalizeSourcePath(string path)
        {
            string rel = (path ?? "").Replace("\\", "/");
            int idx = rel.IndexOf("Assets/", StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? rel.Substring(idx) : "";
        }

        private static Texture2D WriteAndImportTexture(string assetPath, byte[] pngBytes, bool isSrgb, bool isNormal, int cap)
        {
            if (pngBytes == null || pngBytes.Length == 0) return null;
            string fullPath = Path.GetFullPath(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllBytes(fullPath, pngBytes);

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(assetPath) is TextureImporter imp)
            {
                imp.textureType = isNormal ? TextureImporterType.NormalMap : TextureImporterType.Default;
                imp.sRGBTexture = isSrgb && !isNormal;
                imp.mipmapEnabled = true;
                imp.isReadable = false;
                imp.maxTextureSize = cap;
                imp.npotScale = TextureImporterNPOTScale.ToNearest;
                imp.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        private static void CountTexture(
            Texture2D tex,
            int cap,
            BuildResult result,
            HashSet<int> countedIds,
            HashSet<string> countedPaths,
            string assetPath)
        {
            if (tex == null) return;
            int id = tex.GetInstanceID();
            string pathKey = string.IsNullOrEmpty(assetPath) ? "" : assetPath.Replace("\\", "/");
            if (!string.IsNullOrEmpty(pathKey))
            {
                if (!countedPaths.Add(pathKey)) return;
            }
            else if (!countedIds.Add(id))
            {
                return;
            }

            int w = Mathf.Min(tex.width, cap);
            int h = Mathf.Min(tex.height, cap);
            result.TextureCount++;
            result.MaxTextureDimension = Mathf.Max(result.MaxTextureDimension, Mathf.Max(w, h));
            result.EstimatedVramBytes += MeshSentryTextureUtility.EstimateCompressedVramForSize(w, h, 1.0, true);
            if (!Mathf.IsPowerOfTwo(w) || !Mathf.IsPowerOfTwo(h))
                result.NonPowerOfTwoTextures++;
        }

        private static string BuildConsolidationKey(ManagedMaterialData md)
        {
            return string.Join("|", new[]
            {
                md.BaseColor.r.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.BaseColor.g.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.BaseColor.b.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.BaseColor.a.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.EmissiveColor.r.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.EmissiveColor.g.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.EmissiveColor.b.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.MetallicFactor.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.RoughnessFactor.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.AlphaMode.ToString(),
                md.AlphaCutoff.ToString("F4", System.Globalization.CultureInfo.InvariantCulture),
                md.DoubleSided.ToString(),
                md.RoughnessIsGlossiness.ToString(),
                md.BaseColorTex.ToString(),
                md.NormalTex.ToString(),
                md.MetallicRoughnessTex.ToString(),
                md.MetallicTex.ToString(),
                md.RoughnessTex.ToString(),
                md.OcclusionTex.ToString(),
                md.EmissiveTex.ToString()
            });
        }

        private static void ReplaceAsset(UnityEngine.Object asset, string assetPath)
        {
            if (AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath) != null)
                AssetDatabase.DeleteAsset(assetPath);
            AssetDatabase.CreateAsset(asset, assetPath);
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "Mat";
            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            return new string(chars).Trim();
        }
    }
}
