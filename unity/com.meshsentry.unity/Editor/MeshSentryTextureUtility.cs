using System;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace MeshSentry.Unity.Editor
{
    public enum PbrPackMode
    {
        UrpMetallicSmoothness,  // R=Metallic, A=Smoothness (1-Roughness) -> _MetallicGlossMap
        HdrpMaskMap,            // R=Metallic, G=AO, B=0, A=Smoothness -> _MaskMap
        Ue5Orm                  // R=AO, G=Roughness, B=Metallic -> RGB
    }

    public enum ColorChannel
    {
        R = 0,
        G = 1,
        B = 2,
        A = 3
    }

    /// <summary>
    /// Crash-free PBR Texture & MaskMap Utility.
    /// Reads raw bytes from disk (supports PNG/JPG + TGA/BMP/PSD via native stb_image fallback),
    /// uses area-averaged box downscaling when shrinking (preserving normal-map micro-detail),
    /// and computes platform-aware compressed GPU VRAM estimates.
    /// </summary>
    public static class MeshSentryTextureUtility
    {
        public static Texture2D LoadReadableFromAsset(Texture2D sourceAsset)
        {
            if (sourceAsset == null) return null;
            string assetPath = AssetDatabase.GetAssetPath(sourceAsset);
            if (string.IsNullOrEmpty(assetPath)) return null;
            string fullPath = Path.GetFullPath(assetPath);
            if (!File.Exists(fullPath)) return null;

            byte[] bytes = File.ReadAllBytes(fullPath);
            string ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg")
            {
                var temp = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                if (ImageConversion.LoadImage(temp, bytes, markNonReadable: false))
                    return temp;
                UnityEngine.Object.DestroyImmediate(temp);
            }

            // Fallback to native stb_image for TGA, BMP, PSD, GIF, etc.
            byte[] rgba = MeshSentryNativeBridge.DecodeImageRgbaViaNative(bytes, out int w, out int h);
            if (rgba == null || w <= 0 || h <= 0) return null;

            var nativeTex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
            nativeTex.LoadRawTextureData(rgba);
            nativeTex.Apply(false, false);
            return nativeTex;
        }

        public static byte[] SampleChannelResampled(
            Texture2D readableTex,
            int targetW,
            int targetH,
            byte defaultVal,
            ColorChannel channel = ColorChannel.R,
            bool invert = false,
            float scalarMultiplier = 1f)
        {
            var result = new byte[targetW * targetH];
            if (readableTex == null)
            {
                byte scaled = (byte)Mathf.Clamp(Mathf.RoundToInt(defaultVal * scalarMultiplier), 0, 255);
                byte fill = invert ? (byte)(255 - scaled) : scaled;
                Array.Fill(result, fill);
                return result;
            }

            int srcW = readableTex.width;
            int srcH = readableTex.height;
            Color32[] src = readableTex.GetPixels32();

            static float ReadCh(Color32 c, ColorChannel ch) => ch switch
            {
                ColorChannel.G => c.g,
                ColorChannel.B => c.b,
                ColorChannel.A => c.a,
                _ => c.r
            };

            bool downscale = (targetW < srcW || targetH < srcH);
            for (int y = 0; y < targetH; y++)
            {
                for (int x = 0; x < targetW; x++)
                {
                    float val;
                    if (downscale)
                    {
                        int xStart = Mathf.FloorToInt((float)x * srcW / targetW);
                        int xEnd = Mathf.Max(xStart + 1, Mathf.CeilToInt((float)(x + 1) * srcW / targetW));
                        int yStart = Mathf.FloorToInt((float)y * srcH / targetH);
                        int yEnd = Mathf.Max(yStart + 1, Mathf.CeilToInt((float)(y + 1) * srcH / targetH));
                        xEnd = Mathf.Min(xEnd, srcW);
                        yEnd = Mathf.Min(yEnd, srcH);

                        float sum = 0f;
                        int cnt = 0;
                        for (int sy = yStart; sy < yEnd; sy++)
                        {
                            for (int sx = xStart; sx < xEnd; sx++)
                            {
                                sum += ReadCh(src[sy * srcW + sx], channel);
                                cnt++;
                            }
                        }
                        val = cnt > 0 ? sum / cnt : 0f;
                    }
                    else
                    {
                        float u = (targetW > 1) ? (float)x / (targetW - 1) * (srcW - 1) : 0f;
                        float v = (targetH > 1) ? (float)y / (targetH - 1) * (srcH - 1) : 0f;
                        int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, srcW - 1);
                        int x1 = Mathf.Clamp(x0 + 1, 0, srcW - 1);
                        int y0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, srcH - 1);
                        int y1 = Mathf.Clamp(y0 + 1, 0, srcH - 1);
                        float fx = u - x0;
                        float fy = v - y0;

                        float c00 = ReadCh(src[y0 * srcW + x0], channel);
                        float c10 = ReadCh(src[y0 * srcW + x1], channel);
                        float c01 = ReadCh(src[y1 * srcW + x0], channel);
                        float c11 = ReadCh(src[y1 * srcW + x1], channel);
                        val = Mathf.Lerp(Mathf.Lerp(c00, c10, fx), Mathf.Lerp(c01, c11, fx), fy);
                    }

                    byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(val * scalarMultiplier), 0, 255);
                    result[y * targetW + x] = invert ? (byte)(255 - b) : b;
                }
            }
            return result;
        }

        public static string PackPbrTexture(
            string outputAssetPath,
            PbrPackMode mode,
            int targetResolution,
            Texture2D metallicAsset,
            Texture2D aoAsset,
            Texture2D roughnessAsset,
            bool invertRoughnessToSmoothness = true,
            Texture2D gltfMetallicRoughnessAsset = null,
            float metallicFactor = 1f,
            float roughnessFactor = 1f)
        {
            Texture2D rMr = LoadReadableFromAsset(gltfMetallicRoughnessAsset);
            Texture2D rMet = rMr == null ? LoadReadableFromAsset(metallicAsset) : null;
            Texture2D rAo = LoadReadableFromAsset(aoAsset);
            Texture2D rRough = rMr == null ? LoadReadableFromAsset(roughnessAsset) : null;

            try
            {
                int w = targetResolution;
                int h = targetResolution;

                byte[] met = rMr != null
                    ? SampleChannelResampled(rMr, w, h, 255, ColorChannel.B, false, metallicFactor)
                    : SampleChannelResampled(rMet, w, h, (byte)Mathf.Clamp(Mathf.RoundToInt(metallicFactor * 255f), 0, 255), ColorChannel.R, false, rMet != null ? metallicFactor : 1f);

                byte[] ao = SampleChannelResampled(rAo, w, h, 255, ColorChannel.R, false, 1f);

                bool doInvert = invertRoughnessToSmoothness && mode != PbrPackMode.Ue5Orm;
                byte[] roughOrSmooth = rMr != null
                    ? SampleChannelResampled(rMr, w, h, 255, ColorChannel.G, doInvert, roughnessFactor)
                    : SampleChannelResampled(rRough, w, h, (byte)Mathf.Clamp(Mathf.RoundToInt(roughnessFactor * 255f), 0, 255), ColorChannel.R, doInvert, rRough != null ? roughnessFactor : 1f);

                var outTex = new Texture2D(w, h, mode == PbrPackMode.Ue5Orm ? TextureFormat.RGB24 : TextureFormat.RGBA32, true, true);
                var px = new Color32[w * h];
                for (int i = 0; i < px.Length; i++)
                {
                    if (mode == PbrPackMode.HdrpMaskMap)
                        px[i] = new Color32(met[i], ao[i], 0, roughOrSmooth[i]);
                    else if (mode == PbrPackMode.UrpMetallicSmoothness)
                        px[i] = new Color32(met[i], met[i], met[i], roughOrSmooth[i]);
                    else
                        px[i] = new Color32(ao[i], roughOrSmooth[i], met[i], 255);
                }
                outTex.SetPixels32(px);
                outTex.Apply();

                string fullOut = Path.GetFullPath(outputAssetPath);
                Directory.CreateDirectory(Path.GetDirectoryName(fullOut));
                File.WriteAllBytes(fullOut, outTex.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(outTex);

                AssetDatabase.ImportAsset(outputAssetPath, ImportAssetOptions.ForceUpdate);
                if (AssetImporter.GetAtPath(outputAssetPath) is TextureImporter imp)
                {
                    imp.sRGBTexture = false;
                    imp.mipmapEnabled = true;
                    imp.npotScale = TextureImporterNPOTScale.ToNearest;
                    imp.maxTextureSize = targetResolution;
                    imp.SaveAndReimport();
                }
                return outputAssetPath;
            }
            finally
            {
                if (rMr != null) UnityEngine.Object.DestroyImmediate(rMr);
                if (rMet != null) UnityEngine.Object.DestroyImmediate(rMet);
                if (rAo != null) UnityEngine.Object.DestroyImmediate(rAo);
                if (rRough != null) UnityEngine.Object.DestroyImmediate(rRough);
            }
        }

        public static void DownscaleNormalMapUnitSafe(Texture2D normalAsset, string outputAssetPath, int targetRes)
        {
            Texture2D src = LoadReadableFromAsset(normalAsset);
            if (src == null) return;
            try
            {
                int srcW = src.width, srcH = src.height;
                Color32[] sPx = src.GetPixels32();
                var dst = new Texture2D(targetRes, targetRes, TextureFormat.RGB24, true, true);
                var dPx = new Color32[targetRes * targetRes];

                static Vector3 Decode(Color32 c) => new Vector3(c.r / 255f * 2f - 1f, c.g / 255f * 2f - 1f, c.b / 255f * 2f - 1f);
                bool downscale = (targetRes < srcW || targetRes < srcH);

                for (int y = 0; y < targetRes; y++)
                {
                    for (int x = 0; x < targetRes; x++)
                    {
                        Vector3 n;
                        if (downscale)
                        {
                            int xStart = Mathf.FloorToInt((float)x * srcW / targetRes);
                            int xEnd = Mathf.Max(xStart + 1, Mathf.CeilToInt((float)(x + 1) * srcW / targetRes));
                            int yStart = Mathf.FloorToInt((float)y * srcH / targetRes);
                            int yEnd = Mathf.Max(yStart + 1, Mathf.CeilToInt((float)(y + 1) * srcH / targetRes));
                            xEnd = Mathf.Min(xEnd, srcW);
                            yEnd = Mathf.Min(yEnd, srcH);

                            Vector3 sum = Vector3.zero;
                            for (int sy = yStart; sy < yEnd; sy++)
                                for (int sx = xStart; sx < xEnd; sx++)
                                    sum += Decode(sPx[sy * srcW + sx]);
                            n = sum;
                        }
                        else
                        {
                            float u = (targetRes > 1) ? (float)x / (targetRes - 1) * (srcW - 1) : 0f;
                            float v = (targetRes > 1) ? (float)y / (targetRes - 1) * (srcH - 1) : 0f;
                            int x0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, srcW - 1);
                            int x1 = Mathf.Clamp(x0 + 1, 0, srcW - 1);
                            int y0 = Mathf.Clamp(Mathf.FloorToInt(v), 0, srcH - 1);
                            int y1 = Mathf.Clamp(y0 + 1, 0, srcH - 1);
                            float fx = u - x0;
                            float fy = v - y0;
                            n = Vector3.Lerp(
                                Vector3.Lerp(Decode(sPx[y0 * srcW + x0]), Decode(sPx[y0 * srcW + x1]), fx),
                                Vector3.Lerp(Decode(sPx[y1 * srcW + x0]), Decode(sPx[y1 * srcW + x1]), fx),
                                fy);
                        }

                        if (n.sqrMagnitude < 1e-6f) n = Vector3.forward;
                        n.z = Mathf.Max(n.z, 0.01f);
                        n.Normalize();

                        dPx[y * targetRes + x] = new Color32(
                            (byte)Mathf.Clamp(Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255f), 0, 255),
                            (byte)Mathf.Clamp(Mathf.RoundToInt((n.z * 0.5f + 0.5f) * 255f), 0, 255),
                            255);
                    }
                }
                dst.SetPixels32(dPx);
                dst.Apply();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputAssetPath)));
                File.WriteAllBytes(Path.GetFullPath(outputAssetPath), dst.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(dst);

                AssetDatabase.ImportAsset(outputAssetPath, ImportAssetOptions.ForceUpdate);
                if (AssetImporter.GetAtPath(outputAssetPath) is TextureImporter imp)
                {
                    imp.textureType = TextureImporterType.NormalMap;
                    imp.sRGBTexture = false;
                    imp.SaveAndReimport();
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(src);
            }
        }

        private static string GetBuildTargetPlatformName(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.Android: return "Android";
                case BuildTarget.iOS: return "iPhone";
                case BuildTarget.WebGL: return "WebGL";
                case BuildTarget.StandaloneOSX:
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                case BuildTarget.StandaloneLinux64:
                    return "Standalone";
                default: return "DefaultTexturePlatform";
            }
        }

        private static double GetBytesPerPixelForFormat(TextureImporterFormat fmt, bool hasAlpha, bool isNormal, BuildTarget target)
        {
            switch (fmt)
            {
                case TextureImporterFormat.DXT1:
                case TextureImporterFormat.DXT1Crunched:
                case TextureImporterFormat.BC4:
                case TextureImporterFormat.ETC_RGB4:
                case TextureImporterFormat.ETC2_RGB4:
                    return 0.5;
                case TextureImporterFormat.DXT5:
                case TextureImporterFormat.DXT5Crunched:
                case TextureImporterFormat.BC5:
                case TextureImporterFormat.BC7:
                case TextureImporterFormat.ETC2_RGBA8:
                case TextureImporterFormat.ASTC_4x4:
                    return 1.0;
                case TextureImporterFormat.ASTC_5x5:
                    return 0.64;
                case TextureImporterFormat.ASTC_6x6:
                    return 0.444;
                case TextureImporterFormat.ASTC_8x8:
                    return 0.25;
                case TextureImporterFormat.ASTC_10x10:
                    return 0.16;
                case TextureImporterFormat.ASTC_12x12:
                    return 0.111;
                case TextureImporterFormat.RGB24:
                    return 3.0;
                case TextureImporterFormat.RGBA32:
                case TextureImporterFormat.ARGB32:
                    return 4.0;
                case TextureImporterFormat.RGBAHalf:
                    return 8.0;
                default:
                    if (target == BuildTarget.Android || target == BuildTarget.iOS)
                        return 0.444; // ASTC_6x6 typical mobile default
                    return (!hasAlpha && !isNormal) ? 0.5 : 1.0; // BC1 vs BC5/BC7
            }
        }

        /// <summary>Platform-aware compressed GPU VRAM estimate respecting active BuildTarget & TextureImporter overrides.</summary>
        public static long EstimateCompressedVramBytes(Texture2D tex, TextureImporter imp)
        {
            if (tex == null) return 0;
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;

            int maxTexSize = tex.width;
            bool mips = true;
            bool hasAlpha = false;
            bool isNormal = false;
            TextureImporterFormat fmt = TextureImporterFormat.Automatic;
            bool uncompressed = false;

            if (imp != null)
            {
                mips = imp.mipmapEnabled;
                hasAlpha = imp.DoesSourceTextureHaveAlpha();
                isNormal = imp.textureType == TextureImporterType.NormalMap;
                maxTexSize = imp.maxTextureSize;

                string platName = GetBuildTargetPlatformName(target);
                var platSettings = imp.GetPlatformTextureSettings(platName);
                if (platSettings.overridden)
                {
                    maxTexSize = platSettings.maxTextureSize;
                    fmt = platSettings.format;
                    uncompressed = platSettings.textureCompression == TextureImporterCompression.Uncompressed;
                }
                else
                {
                    uncompressed = imp.textureCompression == TextureImporterCompression.Uncompressed;
                }
            }

            int w = Mathf.Min(tex.width, maxTexSize);
            int h = Mathf.Min(tex.height, maxTexSize);
            double bpp = uncompressed ? (hasAlpha ? 4.0 : 3.0) : GetBytesPerPixelForFormat(fmt, hasAlpha, isNormal, target);

            int alignedW = (w + 3) / 4 * 4;
            int alignedH = (h + 3) / 4 * 4;
            long baseBytes = (long)Math.Ceiling(alignedW * alignedH * bpp);
            return mips ? (long)Math.Round(baseBytes * 1.333333) : baseBytes;
        }

        /// <summary>
        /// Fast size-only estimate used before textures exist as Unity assets (prep-time health score).
        /// Defaults to one byte per pixel, which matches BC7/BC5-class block compression.
        /// </summary>
        public static long EstimateCompressedVramForSize(int width, int height, double bytesPerPixel = 1.0, bool mips = true)
        {
            if (width <= 0 || height <= 0) return 0;
            int alignedW = (width + 3) / 4 * 4;
            int alignedH = (height + 3) / 4 * 4;
            long baseBytes = (long)Math.Ceiling(alignedW * alignedH * Math.Max(0.1, bytesPerPixel));
            return mips ? (long)Math.Round(baseBytes * 1.333333) : baseBytes;
        }
    }
}
