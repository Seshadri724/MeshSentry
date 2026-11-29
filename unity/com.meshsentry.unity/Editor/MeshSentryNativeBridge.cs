using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace MeshSentry.Unity.Editor
{
    public enum MsPivotMode : int
    {
        Preserve = 0,
        BottomCenter = 1,
        GeometricCenter = 2
    }

    public enum MsColliderMode : int
    {
        VhacdConvexHulls = 0,
        SingleConvexHull = 1
    }

    public enum MsColliderHint : int
    {
        VhacdHulls = 0,
        Box = 1,
        Sphere = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsProcessOptions
    {
        public double targetMaxMeters;
        public double lod1Ratio;
        public double lod2Ratio;
        public double creaseAngleDeg;
        public double normalWeight;
        public double uvWeight;
        public int pivotMode;
        public int colliderMode;
        public int maxConvexHulls;
        public int vhacdResolution;
        public int allowSloppyFallback;
        public int reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsSubmeshDesc
    {
        public uint indexStart;
        public uint indexCount;
        public int materialIndex;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsMeshBuffer
    {
        public uint vertexCount;
        public uint indexCount;
        public uint submeshCount;
        public int usedSloppyFallback;
        public IntPtr positions;
        public IntPtr normals;
        public IntPtr uv0;
        public IntPtr indices;
        public IntPtr submeshes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsTextureDesc
    {
        public IntPtr name;
        public IntPtr sourcePath;
        public IntPtr pngBytes;
        public uint pngSize;
        public int width;
        public int height;
        public int isSrgb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsMaterialDesc
    {
        public IntPtr name;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public float[] baseColor;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public float[] emissiveColor;
        public float metallicFactor;
        public float roughnessFactor;
        public float alphaCutoff;
        public int alphaMode;
        public int doubleSided;
        public int roughnessIsGlossiness;
        public int baseColorTex;
        public int normalTex;
        public int metallicRoughnessTex;
        public int metallicTex;
        public int roughnessTex;
        public int occlusionTex;
        public int emissiveTex;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MsProcessedAsset
    {
        public int success;
        public int isSkinnedBlocked;
        public IntPtr errorMessage;
        public IntPtr telemetryJson;
        public MsMeshBuffer lod0;
        public MsMeshBuffer lod1;
        public MsMeshBuffer lod2;
        public IntPtr colliderHulls;
        public uint colliderHullCount;
        public int colliderHint;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public float[] boundsMin;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)]
        public float[] boundsMax;
        public IntPtr textures;
        public uint textureCount;
        public uint materialCount;
        public IntPtr materials;
    }

    public sealed class ManagedTextureData
    {
        public string Name;
        public string SourcePath;
        public byte[] PngBytes;
        public int Width;
        public int Height;
        public bool IsSrgb;
    }

    public sealed class ManagedMaterialData
    {
        public string Name;
        public Color BaseColor;
        public Color EmissiveColor;
        public float MetallicFactor;
        public float RoughnessFactor;
        public float AlphaCutoff;
        public int AlphaMode;
        public bool DoubleSided;
        public bool RoughnessIsGlossiness;
        public int BaseColorTex;
        public int NormalTex;
        public int MetallicRoughnessTex;
        public int MetallicTex;
        public int RoughnessTex;
        public int OcclusionTex;
        public int EmissiveTex;
    }

    public sealed class ManagedMeshResult
    {
        public Mesh Mesh;
        public int[] SubmeshMaterialIndices;
    }

    public sealed class ManagedProcessedAsset
    {
        public bool Success;
        public bool IsSkinnedBlocked;
        public string ErrorMessage;
        public string TelemetryJson;
        public ManagedMeshResult Lod0;
        public ManagedMeshResult Lod1;
        public ManagedMeshResult Lod2;
        public List<Mesh> ColliderHulls = new List<Mesh>();
        public MsColliderHint ColliderHint;
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public List<ManagedTextureData> Textures = new List<ManagedTextureData>();
        public List<ManagedMaterialData> Materials = new List<ManagedMaterialData>();
    }

    /// <summary>
    /// Binary C-ABI P/Invoke bridge into libmeshsentry_core (.dll / .dylib / .so).
    /// Transfers meshes, PBR materials, PNG-normalized textures, and V-HACD convex hulls directly in memory.
    /// </summary>
    public static class MeshSentryNativeBridge
    {
        private const string NativeLib = "meshsentry_core";

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ms_core_version();

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ms_process_asset_binary(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string filepath,
            ref MsProcessOptions options);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern void ms_free_processed_asset(IntPtr assetPtr);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ms_decode_image_rgba(
            byte[] fileBytes,
            uint byteLen,
            out int outW,
            out int outH,
            out int outLen);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern void ms_free_bytes(IntPtr ptr);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ms_inspect_mesh_json([MarshalAs(UnmanagedType.LPUTF8Str)] string filepath);

        [DllImport(NativeLib, CallingConvention = CallingConvention.Cdecl)]
        private static extern void ms_free_string(IntPtr ptr);

        public static string GetCoreVersion() => Marshal.PtrToStringUTF8(ms_core_version()) ?? "unknown";

        /// <summary>Never throws: returns a human-readable status if the native plugin cannot be loaded.</summary>
        public static string GetCoreVersionSafe()
        {
            try
            {
                return GetCoreVersion();
            }
            catch (Exception ex)
            {
                return "unavailable (" + ex.GetType().Name + ")";
            }
        }

        public static bool TryInspectAsset(string fullFilePath, out MeshSentryTelemetry telemetry, out string error)
        {
            telemetry = null;
            error = "";
            if (string.IsNullOrEmpty(fullFilePath))
            {
                error = "No file path.";
                return false;
            }

            IntPtr ptr = IntPtr.Zero;
            try
            {
                ptr = ms_inspect_mesh_json(fullFilePath);
                if (ptr == IntPtr.Zero)
                {
                    error = "Native inspect returned null.";
                    return false;
                }
                string json = Marshal.PtrToStringUTF8(ptr) ?? "";
                telemetry = MeshSentryTelemetry.Parse(json);
                if (telemetry.Has("error"))
                {
                    error = telemetry.GetString("error");
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                if (ptr != IntPtr.Zero) ms_free_string(ptr);
            }
        }

        public static byte[] DecodeImageRgbaViaNative(byte[] fileBytes, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (fileBytes == null || fileBytes.Length == 0) return null;

            IntPtr ptr = ms_decode_image_rgba(fileBytes, (uint)fileBytes.Length, out width, out height, out int byteLen);
            if (ptr == IntPtr.Zero || byteLen <= 0) return null;

            try
            {
                byte[] rgba = new byte[byteLen];
                Marshal.Copy(ptr, rgba, 0, byteLen);
                return rgba;
            }
            finally
            {
                ms_free_bytes(ptr);
            }
        }

        public static ManagedProcessedAsset ProcessAssetToUnityMeshes(string fullFilePath, string baseName, MsProcessOptions options)
        {
            IntPtr ptr = ms_process_asset_binary(fullFilePath, ref options);
            if (ptr == IntPtr.Zero)
            {
                return new ManagedProcessedAsset { Success = false, ErrorMessage = "Native core returned null." };
            }

            try
            {
                var native = Marshal.PtrToStructure<MsProcessedAsset>(ptr);
                var managed = new ManagedProcessedAsset
                {
                    Success = native.success != 0,
                    IsSkinnedBlocked = native.isSkinnedBlocked != 0,
                    ErrorMessage = native.errorMessage != IntPtr.Zero ? Marshal.PtrToStringUTF8(native.errorMessage) : "",
                    TelemetryJson = native.telemetryJson != IntPtr.Zero ? Marshal.PtrToStringUTF8(native.telemetryJson) : "",
                    ColliderHint = (MsColliderHint)native.colliderHint,
                    BoundsMin = native.boundsMin != null && native.boundsMin.Length == 3
                        ? new Vector3(native.boundsMin[0], native.boundsMin[1], native.boundsMin[2])
                        : Vector3.zero,
                    BoundsMax = native.boundsMax != null && native.boundsMax.Length == 3
                        ? new Vector3(native.boundsMax[0], native.boundsMax[1], native.boundsMax[2])
                        : Vector3.zero
                };

                if (!managed.Success) return managed;

                managed.Lod0 = BuildUnityMesh(native.lod0, $"{baseName}_LOD0");
                managed.Lod1 = BuildUnityMesh(native.lod1, $"{baseName}_LOD1");
                managed.Lod2 = BuildUnityMesh(native.lod2, $"{baseName}_LOD2");

                int hullStride = Marshal.SizeOf<MsMeshBuffer>();
                for (int h = 0; h < (int)native.colliderHullCount; h++)
                {
                    var hullBuf = Marshal.PtrToStructure<MsMeshBuffer>(IntPtr.Add(native.colliderHulls, h * hullStride));
                    var hullRes = BuildUnityMesh(hullBuf, $"{baseName}_ColHull_{h}", isCollider: true);
                    if (hullRes.Mesh != null && hullRes.Mesh.vertexCount >= 4)
                        managed.ColliderHulls.Add(hullRes.Mesh);
                }

                int texStride = Marshal.SizeOf<MsTextureDesc>();
                for (int t = 0; t < (int)native.textureCount; t++)
                {
                    var td = Marshal.PtrToStructure<MsTextureDesc>(IntPtr.Add(native.textures, t * texStride));
                    byte[] png = td.pngBytes != IntPtr.Zero && td.pngSize > 0 ? new byte[td.pngSize] : Array.Empty<byte>();
                    if (png.Length > 0) Marshal.Copy(td.pngBytes, png, 0, png.Length);

                    managed.Textures.Add(new ManagedTextureData
                    {
                        Name = td.name != IntPtr.Zero ? Marshal.PtrToStringUTF8(td.name) : $"Tex_{t}",
                        SourcePath = td.sourcePath != IntPtr.Zero ? Marshal.PtrToStringUTF8(td.sourcePath) : "",
                        PngBytes = png,
                        Width = td.width,
                        Height = td.height,
                        IsSrgb = td.isSrgb != 0
                    });
                }

                int matStride = Marshal.SizeOf<MsMaterialDesc>();
                for (int m = 0; m < (int)native.materialCount; m++)
                {
                    var md = Marshal.PtrToStructure<MsMaterialDesc>(IntPtr.Add(native.materials, m * matStride));
                    managed.Materials.Add(new ManagedMaterialData
                    {
                        Name = md.name != IntPtr.Zero ? Marshal.PtrToStringUTF8(md.name) : $"Mat_{m}",
                        BaseColor = md.baseColor != null && md.baseColor.Length == 4
                            ? new Color(md.baseColor[0], md.baseColor[1], md.baseColor[2], md.baseColor[3])
                            : Color.white,
                        EmissiveColor = md.emissiveColor != null && md.emissiveColor.Length == 3
                            ? new Color(md.emissiveColor[0], md.emissiveColor[1], md.emissiveColor[2], 1f)
                            : Color.black,
                        MetallicFactor = md.metallicFactor,
                        RoughnessFactor = md.roughnessFactor,
                        AlphaCutoff = md.alphaCutoff,
                        AlphaMode = md.alphaMode,
                        DoubleSided = md.doubleSided != 0,
                        RoughnessIsGlossiness = md.roughnessIsGlossiness != 0,
                        BaseColorTex = md.baseColorTex,
                        NormalTex = md.normalTex,
                        MetallicRoughnessTex = md.metallicRoughnessTex,
                        MetallicTex = md.metallicTex,
                        RoughnessTex = md.roughnessTex,
                        OcclusionTex = md.occlusionTex,
                        EmissiveTex = md.emissiveTex
                    });
                }

                return managed;
            }
            finally
            {
                ms_free_processed_asset(ptr);
            }
        }

        private static ManagedMeshResult BuildUnityMesh(MsMeshBuffer buf, string meshName, bool isCollider = false)
        {
            var mesh = new Mesh { name = meshName };
            int vCount = (int)buf.vertexCount;
            int iCount = (int)buf.indexCount;
            if (vCount <= 0 || iCount <= 0)
            {
                return new ManagedMeshResult { Mesh = mesh, SubmeshMaterialIndices = Array.Empty<int>() };
            }

            if (vCount > 65535)
                mesh.indexFormat = IndexFormat.UInt32;

            float[] rawPos = new float[vCount * 3];
            float[] rawNorm = new float[vCount * 3];
            float[] rawUv = new float[vCount * 2];
            int[] rawIdx = new int[iCount];

            Marshal.Copy(buf.positions, rawPos, 0, rawPos.Length);
            Marshal.Copy(buf.normals, rawNorm, 0, rawNorm.Length);
            Marshal.Copy(buf.uv0, rawUv, 0, rawUv.Length);
            Marshal.Copy(buf.indices, rawIdx, 0, rawIdx.Length);

            var verts = new Vector3[vCount];
            var norms = new Vector3[vCount];
            var uvs = new Vector2[vCount];
            for (int i = 0; i < vCount; i++)
            {
                verts[i] = new Vector3(rawPos[i * 3], rawPos[i * 3 + 1], rawPos[i * 3 + 2]);
                norms[i] = new Vector3(rawNorm[i * 3], rawNorm[i * 3 + 1], rawNorm[i * 3 + 2]);
                uvs[i] = new Vector2(rawUv[i * 2], rawUv[i * 2 + 1]);
            }

            mesh.vertices = verts;
            mesh.normals = norms;
            if (!isCollider) mesh.uv = uvs;

            int smCount = Math.Max(1, (int)buf.submeshCount);
            mesh.subMeshCount = smCount;
            var matIndices = new int[smCount];
            int smStride = Marshal.SizeOf<MsSubmeshDesc>();
            for (int s = 0; s < smCount; s++)
            {
                if (buf.submeshes != IntPtr.Zero && s < (int)buf.submeshCount)
                {
                    var desc = Marshal.PtrToStructure<MsSubmeshDesc>(IntPtr.Add(buf.submeshes, s * smStride));
                    int[] subIndices = new int[desc.indexCount];
                    Array.Copy(rawIdx, (int)desc.indexStart, subIndices, 0, (int)desc.indexCount);
                    mesh.SetIndices(subIndices, MeshTopology.Triangles, s, false);
                    matIndices[s] = desc.materialIndex;
                }
                else
                {
                    mesh.SetIndices(rawIdx, MeshTopology.Triangles, 0, false);
                    matIndices[s] = 0;
                }
            }

            mesh.RecalculateBounds();
            if (!isCollider) mesh.RecalculateTangents();
            mesh.Optimize();
            return new ManagedMeshResult { Mesh = mesh, SubmeshMaterialIndices = matIndices };
        }
    }
}
