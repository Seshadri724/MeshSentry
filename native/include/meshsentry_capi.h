#pragma once

#include <stdint.h>

#ifdef _WIN32
  #define MS_API __declspec(dllexport)
#else
  #define MS_API __attribute__((visibility("default")))
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef enum MsPivotMode {
    MS_PIVOT_PRESERVE = 0,
    MS_PIVOT_BOTTOM_CENTER = 1,
    MS_PIVOT_GEOMETRIC_CENTER = 2
} MsPivotMode;

typedef enum MsColliderMode {
    MS_COLLIDER_VHACD = 0,
    MS_COLLIDER_SINGLE_SLOPPY = 1
} MsColliderMode;

typedef enum MsColliderHint {
    MS_HINT_VHACD_HULLS = 0,
    MS_HINT_BOX = 1,
    MS_HINT_SPHERE = 2
} MsColliderHint;

typedef struct MsProcessOptions {
    double target_max_meters;       // > 0 to rescale max extent to real-world meters
    double lod1_ratio;              // e.g. 0.50
    double lod2_ratio;              // e.g. 0.25
    double crease_angle_deg;        // e.g. 40.0 (preserves hard edges above this angle)
    double normal_weight;           // e.g. 0.50 (meshopt_simplifyWithAttributes normal weight)
    double uv_weight;               // e.g. 0.50 (meshopt_simplifyWithAttributes UV weight)
    int32_t pivot_mode;             // MsPivotMode
    int32_t collider_mode;          // MsColliderMode
    int32_t max_convex_hulls;       // V-HACD max hulls (e.g. 8, clamped 1..32)
    int32_t vhacd_resolution;       // V-HACD voxel resolution (e.g. 100000)
    int32_t allow_sloppy_fallback;  // 1 = fall back to meshopt_simplifySloppy if strict stops short
    int32_t _reserved;              // keep 8-byte alignment
} MsProcessOptions;

typedef struct MsSubmeshDesc {
    uint32_t index_start;
    uint32_t index_count;
    int32_t material_index;
} MsSubmeshDesc;

typedef struct MsMeshBuffer {
    uint32_t vertex_count;
    uint32_t index_count;
    uint32_t submesh_count;
    int32_t used_sloppy_fallback;
    float* positions;               // vertex_count * 3 (x,y,z in Unity left-handed space)
    float* normals;                 // vertex_count * 3 (nx,ny,nz)
    float* uv0;                     // vertex_count * 2 (u,v with Unity bottom-left origin)
    uint32_t* indices;              // index_count
    MsSubmeshDesc* submeshes;       // submesh_count
} MsMeshBuffer;

typedef struct MsTextureDesc {
    char* name;
    char* source_path;              // optional original disk path if resolved externally
    uint8_t* png_bytes;             // PNG-encoded (or original PNG/JPG) bytes for Unity ImageConversion
    uint32_t png_size;
    int32_t width;
    int32_t height;
    int32_t is_srgb;
} MsTextureDesc;

typedef struct MsMaterialDesc {
    char* name;
    float base_color[4];            // RGBA linear factor
    float emissive_color[3];        // RGB factor
    float metallic_factor;
    float roughness_factor;
    float alpha_cutoff;
    int32_t alpha_mode;             // 0 = Opaque, 1 = Mask, 2 = Blend
    int32_t double_sided;
    int32_t roughness_is_glossiness;
    int32_t base_color_tex;         // index into textures[], or -1
    int32_t normal_tex;
    int32_t metallic_roughness_tex; // glTF packed (G=roughness, B=metallic)
    int32_t metallic_tex;           // standalone metallic map (FBX / OBJ)
    int32_t roughness_tex;          // standalone roughness/glossiness map (FBX / OBJ)
    int32_t occlusion_tex;
    int32_t emissive_tex;
} MsMaterialDesc;

typedef struct MsProcessedAsset {
    int32_t success;
    int32_t is_skinned_blocked;     // 1 if skeleton/skin weights detected (guarded!)
    char* error_message;
    char* telemetry_json;
    MsMeshBuffer lod0;
    MsMeshBuffer lod1;
    MsMeshBuffer lod2;
    MsMeshBuffer* collider_hulls;   // array of convex hulls (each <= 255 tris for PhysX)
    uint32_t collider_hull_count;
    int32_t collider_hint;          // MsColliderHint
    float bounds_min[3];
    float bounds_max[3];
    MsTextureDesc* textures;
    uint32_t texture_count;
    uint32_t material_count;
    MsMaterialDesc* materials;
} MsProcessedAsset;

MS_API const char* ms_core_version(void);
MS_API char* ms_inspect_mesh_json(const char* filepath);
MS_API MsProcessedAsset* ms_process_asset_binary(const char* filepath, const MsProcessOptions* options);
MS_API void ms_free_processed_asset(MsProcessedAsset* asset);
MS_API void ms_free_string(char* ptr);

// Decodes PNG/JPG/TGA/BMP/PSD/GIF/HDR bytes via stb_image into RGBA8 (bottom-up for Unity LoadRawTextureData)
MS_API uint8_t* ms_decode_image_rgba(const uint8_t* file_bytes, uint32_t byte_len, int32_t* out_w, int32_t* out_h, int32_t* out_len);
MS_API void ms_free_bytes(uint8_t* ptr);

#ifdef __cplusplus
}
#endif
