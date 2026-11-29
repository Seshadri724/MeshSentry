// MeshSentry Pro v1.2 — Cross-Platform Native C++17 Verification Test Suite
#include "../include/meshsentry_capi.h"

#include <cassert>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>
#include <vector>

namespace fs = std::filesystem;

static std::string tmp_path(const std::string& name) {
    return (fs::temp_directory_path() / name).string();
}

static void write_unindexed_ai_soup_obj(const std::string& path, int lat, int lon) {
    std::ofstream out(path);
    out << "usemtl Mat_AI_Prop\n";
    int v_idx = 1;
    auto pt = [&](int i, int j, double& x, double& y, double& z, double& u, double& v) {
        double th = 3.14159265358979 * i / lat;
        double ph = 2.0 * 3.14159265358979 * j / lon;
        x = 1.5 + 0.04 * std::sin(th) * std::cos(ph);
        y = 4.2 + 0.04 * std::cos(th);
        z = -1.2 + 0.04 * std::sin(th) * std::sin(ph);
        u = static_cast<double>(j) / lon;
        v = static_cast<double>(i) / lat;
    };
    auto emit_tri = [&](int i0, int j0, int i1, int j1, int i2, int j2) {
        int is[3] = {i0, i1, i2}, js[3] = {j0, j1, j2};
        for (int k = 0; k < 3; ++k) {
            double x, y, z, u, v;
            pt(is[k], js[k], x, y, z, u, v);
            out << "v " << x << " " << y << " " << z << "\n";
            out << "vt " << u << " " << v << "\n";
        }
        out << "f " << v_idx << "/" << v_idx << " " << (v_idx+1) << "/" << (v_idx+1) << " " << (v_idx+2) << "/" << (v_idx+2) << "\n";
        v_idx += 3;
    };
    for (int i = 0; i < lat; ++i) {
        for (int j = 0; j < lon; ++j) {
            int nj = (j + 1) % lon;
            emit_tri(i, j, i+1, j, i+1, nj);
            emit_tri(i, j, i+1, nj, i, nj);
        }
    }
}

static void write_hard_edge_cube_obj(const std::string& path) {
    std::ofstream out(path);
    out << "v -1 -1 -1\nv 1 -1 -1\nv 1 1 -1\nv -1 1 -1\n";
    out << "v -1 -1  1\nv 1 -1  1\nv 1 1  1\nv -1 1  1\n";
    // Right-handed outward faces (CCW from outside)
    out << "f 1 4 3 2\nf 5 6 7 8\nf 1 2 6 5\nf 3 4 8 7\nf 1 5 8 4\nf 2 3 7 6\n";
}

// Valid 1x1 red PNG (67 bytes)
static const uint8_t kTinyPng[] = {
    0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A,0x00,0x00,0x00,0x0D,0x49,0x48,0x44,0x52,
    0x00,0x00,0x00,0x01,0x00,0x00,0x00,0x01,0x08,0x02,0x00,0x00,0x00,0x90,0x77,0x53,
    0xDE,0x00,0x00,0x00,0x0C,0x49,0x44,0x41,0x54,0x08,0xD7,0x63,0xF8,0xCF,0xC0,0x00,
    0x00,0x03,0x01,0x01,0x00,0x18,0xDD,0x8D,0xB0,0x00,0x00,0x00,0x00,0x49,0x45,0x4E,
    0x44,0xAE,0x42,0x60,0x82
};

static void append_f32(std::vector<uint8_t>& buf, float v) {
    uint8_t b[4];
    std::memcpy(b, &v, 4);
    buf.insert(buf.end(), b, b + 4);
}
static void append_u16(std::vector<uint8_t>& buf, uint16_t v) {
    buf.push_back(static_cast<uint8_t>(v & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
}
static void append_u32(std::vector<uint8_t>& buf, uint32_t v) {
    buf.push_back(static_cast<uint8_t>(v & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 8) & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 16) & 0xFF));
    buf.push_back(static_cast<uint8_t>((v >> 24) & 0xFF));
}

static void write_real_glb_two_mats(const std::string& path) {
    std::vector<uint8_t> bin;
    // 4 vertices of two triangles (forming a quad), pos(3*f32) + uv(2*f32)
    const float pos[4][3] = {{0,0,0}, {2,0,0}, {2,2,0}, {0,2,0}};
    const float uv[4][2]  = {{0,0}, {1,0}, {1,1}, {0,1}};
    uint32_t pos_off = 0;
    for (int i = 0; i < 4; ++i) { append_f32(bin, pos[i][0]); append_f32(bin, pos[i][1]); append_f32(bin, pos[i][2]); }
    uint32_t uv_off = static_cast<uint32_t>(bin.size());
    for (int i = 0; i < 4; ++i) { append_f32(bin, uv[i][0]); append_f32(bin, uv[i][1]); }
    uint32_t idx0_off = static_cast<uint32_t>(bin.size());
    append_u16(bin, 0); append_u16(bin, 1); append_u16(bin, 2);
    uint32_t idx1_off = static_cast<uint32_t>(bin.size());
    append_u16(bin, 0); append_u16(bin, 2); append_u16(bin, 3);
    while (bin.size() % 4 != 0) bin.push_back(0);
    uint32_t img_off = static_cast<uint32_t>(bin.size());
    bin.insert(bin.end(), kTinyPng, kTinyPng + sizeof(kTinyPng));
    while (bin.size() % 4 != 0) bin.push_back(0);

    std::string json =
        "{\"asset\":{\"version\":\"2.0\"},"
        "\"scenes\":[{\"nodes\":[0]}],\"scene\":0,"
        "\"nodes\":[{\"mesh\":0}],"
        "\"meshes\":[{\"primitives\":["
            "{\"attributes\":{\"POSITION\":0,\"TEXCOORD_0\":1},\"indices\":2,\"material\":0},"
            "{\"attributes\":{\"POSITION\":0,\"TEXCOORD_0\":1},\"indices\":3,\"material\":1}"
        "]}],"
        "\"materials\":["
            "{\"name\":\"Painted_Steel\",\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.8,0.2,0.1,1],\"metallicFactor\":0.9,\"roughnessFactor\":0.25,\"baseColorTexture\":{\"index\":0}}},"
            "{\"name\":\"Matte_Plastic\",\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.1,0.5,0.9,1],\"metallicFactor\":0.0,\"roughnessFactor\":0.8}}"
        "],"
        "\"textures\":[{\"source\":0}],"
        "\"images\":[{\"name\":\"AlbedoTex\",\"bufferView\":4,\"mimeType\":\"image/png\"}],"
        "\"buffers\":[{\"byteLength\":" + std::to_string(bin.size()) + "}],"
        "\"bufferViews\":["
            "{\"buffer\":0,\"byteOffset\":" + std::to_string(pos_off) + ",\"byteLength\":48},"
            "{\"buffer\":0,\"byteOffset\":" + std::to_string(uv_off) + ",\"byteLength\":32},"
            "{\"buffer\":0,\"byteOffset\":" + std::to_string(idx0_off) + ",\"byteLength\":6},"
            "{\"buffer\":0,\"byteOffset\":" + std::to_string(idx1_off) + ",\"byteLength\":6},"
            "{\"buffer\":0,\"byteOffset\":" + std::to_string(img_off) + ",\"byteLength\":" + std::to_string(sizeof(kTinyPng)) + "}"
        "],"
        "\"accessors\":["
            "{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\",\"min\":[0,0,0],\"max\":[2,2,0]},"
            "{\"bufferView\":1,\"componentType\":5126,\"count\":4,\"type\":\"VEC2\"},"
            "{\"bufferView\":2,\"componentType\":5123,\"count\":3,\"type\":\"SCALAR\"},"
            "{\"bufferView\":3,\"componentType\":5123,\"count\":3,\"type\":\"SCALAR\"}"
        "]}";
    while (json.size() % 4 != 0) json.push_back(' ');

    std::vector<uint8_t> glb;
    append_u32(glb, 0x46546C67u); // "glTF"
    append_u32(glb, 2u);
    append_u32(glb, static_cast<uint32_t>(12 + 8 + json.size() + 8 + bin.size()));
    append_u32(glb, static_cast<uint32_t>(json.size()));
    append_u32(glb, 0x4E4F534Au); // "JSON"
    glb.insert(glb.end(), json.begin(), json.end());
    append_u32(glb, static_cast<uint32_t>(bin.size()));
    append_u32(glb, 0x004E4942u); // "BIN\0"
    glb.insert(glb.end(), bin.begin(), bin.end());

    std::ofstream out(path, std::ios::binary);
    out.write(reinterpret_cast<const char*>(glb.data()), glb.size());
}

// Concave L-bracket in ASCII FBX 7.4 (centimeters -> meters, 1 material)
static void write_concave_l_fbx(const std::string& path, bool with_skin = false) {
    // Two joined boxes forming an L shape: vertical pillar [0..50, 0..200, 0..50] + horizontal base [50..200, 0..50, 0..50]
    // Simple concave union of 2 boxes (12 vertices)
    std::ofstream out(path);
    out << "; FBX 7.4.0 project file\n"
        << "FBXHeaderExtension:  {\n\tFBXHeaderVersion: 1003\n\tFBXVersion: 7400\n}\n"
        << "GlobalSettings:  {\n\tVersion: 1000\n\tProperties70:  {\n"
        << "\t\tP: \"UnitScaleFactor\", \"double\", \"Number\", \"\",1\n"
        << "\t}\n}\n"
        << "Objects:  {\n"
        << "\tGeometry: 100, \"Geometry::LBracket\", \"Mesh\" {\n"
        << "\t\tVertices: *36 {\n\t\t\ta: "
        << "0,0,0, 200,0,0, 200,50,0, 50,50,0, 50,200,0, 0,200,0, "
        << "0,0,50, 200,0,50, 200,50,50, 50,50,50, 50,200,50, 0,200,50\n\t\t}\n"
        << "\t\tPolygonVertexIndex: *48 {\n\t\t\ta: "
        // Front (+Z=0->back), Back, Bottom, Top steps, Left, Right ends (quads using ~last)
        << "0,3,2,-2, 0,5,4,-4, "
        << "6,7,8,-10, 6,9,10,-12, "
        << "0,1,7,-7, 0,6,11,-6, "
        << "1,2,8,-8, 2,3,9,-9, "
        << "3,4,10,-10, 4,5,11,-11\n\t\t}\n"
        << "\t\tGeometryVersion: 124\n"
        << "\t\tLayerElementMaterial: 0 {\n\t\t\tVersion: 101\n\t\t\tMappingInformationType: \"AllSame\"\n\t\t\tReferenceInformationType: \"IndexToDirect\"\n\t\t\tMaterials: *1 { a: 0 }\n\t\t}\n"
        << "\t}\n"
        << "\tModel: 200, \"Model::LBracket\", \"Mesh\" {\n\t\tVersion: 232\n\t\tShading: T\n\t\tCulling: \"CullingOff\"\n\t}\n"
        << "\tMaterial: 300, \"Material::BrushedMetal\", \"\" {\n"
        << "\t\tVersion: 102\n\t\tShadingModel: \"phong\"\n"
        << "\t\tProperties70:  {\n"
        << "\t\t\tP: \"DiffuseColor\", \"Color\", \"\", \"A\",0.6,0.65,0.7\n"
        << "\t\t}\n\t}\n";
    if (with_skin) {
        out << "\tDeformer: 400, \"Deformer::Skin\", \"Skin\" {\n\t\tVersion: 101\n\t}\n";
    }
    out << "}\n"
        << "Connections:  {\n"
        << "\tC: \"OO\",200,0\n"
        << "\tC: \"OO\",100,200\n"
        << "\tC: \"OO\",300,200\n";
    if (with_skin) {
        out << "\tC: \"OO\",400,100\n";
    }
    out << "}\n";
}

int main() {
    std::cout << "[Test] Native Core Version: " << ms_core_version() << "\n";

    MsProcessOptions opts{};
    opts.target_max_meters = 1.8;
    opts.lod1_ratio = 0.50;
    opts.lod2_ratio = 0.25;
    opts.crease_angle_deg = 40.0;
    opts.normal_weight = 0.5;
    opts.uv_weight = 0.5;
    opts.pivot_mode = MS_PIVOT_BOTTOM_CENTER;
    opts.collider_mode = MS_COLLIDER_VHACD;
    opts.max_convex_hulls = 8;
    opts.vhacd_resolution = 80000;
    opts.allow_sloppy_fallback = 1;

    // 1. Unindexed AI Triangle Soup OBJ -> meshoptimizer Weld -> LOD1/LOD2 -> V-HACD
    const std::string soup_path = tmp_path("ms_test_ai_soup.obj");
    write_unindexed_ai_soup_obj(soup_path, 24, 32);
    MsProcessedAsset* asset = ms_process_asset_binary(soup_path.c_str(), &opts);
    assert(asset != nullptr && asset->success == 1 && asset->is_skinned_blocked == 0);
    std::cout << "[Test 1 OBJ Soup] Telemetry: " << asset->telemetry_json << "\n";

    uint32_t lod0_tris = asset->lod0.index_count / 3;
    uint32_t lod1_tris = asset->lod1.index_count / 3;
    uint32_t lod2_tris = asset->lod2.index_count / 3;
    assert(lod0_tris > 1000);
    assert(lod1_tris <= static_cast<uint32_t>(lod0_tris * 0.60));
    assert(lod2_tris <= static_cast<uint32_t>(lod0_tris * 0.35));
    assert(asset->collider_hull_count >= 1);
    for (uint32_t h = 0; h < asset->collider_hull_count; ++h) {
        assert((asset->collider_hulls[h].index_count / 3) <= 255);
    }
    assert(std::fabs(asset->bounds_min[1]) < 1e-3f);
    assert(std::fabs((asset->bounds_max[1] - asset->bounds_min[1]) - 1.8f) < 0.05f);
    ms_free_processed_asset(asset);

    // 2. Hard-Edge Cube -> Crease-Angle Preservation (90-degree edges stay crisp -> 24 verts, NOT 8!)
    const std::string cube_path = tmp_path("ms_test_hard_cube.obj");
    write_hard_edge_cube_obj(cube_path);
    MsProcessedAsset* cube = ms_process_asset_binary(cube_path.c_str(), &opts);
    assert(cube != nullptr && cube->success == 1);
    std::cout << "[Test 2 Hard Cube] Verts=" << cube->lod0.vertex_count
              << " Tris=" << (cube->lod0.index_count / 3)
              << " Hint=" << cube->collider_hint << "\n";
    assert(cube->lod0.vertex_count == 24);
    assert(cube->lod0.index_count / 3 == 12);
    assert(cube->collider_hint == MS_HINT_BOX);
    ms_free_processed_asset(cube);

    // 3. Real Binary .GLB (2 materials, embedded PNG texture, UV V-flip, -X RH->LH)
    const std::string glb_path = tmp_path("ms_test_real.glb");
    write_real_glb_two_mats(glb_path);
    MsProcessedAsset* glb = ms_process_asset_binary(glb_path.c_str(), &opts);
    assert(glb != nullptr && glb->success == 1);
    std::cout << "[Test 3 Real GLB] Telemetry: " << glb->telemetry_json << "\n";
    assert(glb->lod0.submesh_count == 2);
    assert(glb->material_count == 2);
    assert(glb->texture_count == 1);
    assert(glb->textures[0].width == 1 && glb->textures[0].height == 1 && glb->textures[0].png_size == sizeof(kTinyPng));
    assert(std::strcmp(glb->materials[0].name, "Painted_Steel") == 0);
    assert(glb->materials[0].base_color_tex == 0);
    assert(std::fabs(glb->materials[0].metallic_factor - 0.9f) < 1e-3f);
    assert(std::strcmp(glb->materials[1].name, "Matte_Plastic") == 0);
    assert(glb->materials[1].base_color_tex == -1);
    ms_free_processed_asset(glb);

    // 4. Real ASCII .FBX (concave L-bracket -> ufbx cm->m + V-HACD multi-hull decomposition)
    const std::string fbx_path = tmp_path("ms_test_concave.fbx");
    write_concave_l_fbx(fbx_path, false);
    MsProcessedAsset* fbx = ms_process_asset_binary(fbx_path.c_str(), &opts);
    assert(fbx != nullptr && fbx->success == 1);
    std::cout << "[Test 4 Real FBX + VHACD] Telemetry: " << fbx->telemetry_json << "\n";
    assert(fbx->material_count >= 1);
    assert(fbx->collider_hull_count >= 2);
    for (uint32_t h = 0; h < fbx->collider_hull_count; ++h) {
        uint32_t htris = fbx->collider_hulls[h].index_count / 3;
        assert(htris >= 4 && htris <= 255);
    }
    ms_free_processed_asset(fbx);

    // 5. Skinned Mesh Guards (real cgltf skins & real ufbx Skin deformer)
    const std::string rigged_glb = tmp_path("ms_test_rigged.glb");
    {
        std::ofstream out(rigged_glb, std::ios::binary);
        const char json_str[] = "{\"asset\":{\"version\":\"2.0\"},\"skins\":[{\"joints\":[0]}]}   ";
        std::vector<uint8_t> rglb;
        uint32_t jlen = static_cast<uint32_t>(std::strlen(json_str));
        append_u32(rglb, 0x46546C67u);
        append_u32(rglb, 2u);
        append_u32(rglb, 12u + 8u + jlen);
        append_u32(rglb, jlen);
        append_u32(rglb, 0x4E4F534Au);
        rglb.insert(rglb.end(), json_str, json_str + jlen);
        out.write(reinterpret_cast<const char*>(rglb.data()), rglb.size());
    }
    MsProcessedAsset* r1 = ms_process_asset_binary(rigged_glb.c_str(), &opts);
    assert(r1 != nullptr && r1->success == 0 && r1->is_skinned_blocked == 1);
    ms_free_processed_asset(r1);

    const std::string rigged_fbx = tmp_path("ms_test_rigged.fbx");
    write_concave_l_fbx(rigged_fbx, true);
    MsProcessedAsset* r2 = ms_process_asset_binary(rigged_fbx.c_str(), &opts);
    assert(r2 != nullptr && r2->success == 0 && r2->is_skinned_blocked == 1);
    ms_free_processed_asset(r2);

    // 6. stb_image TGA decoder test via ms_decode_image_rgba
    const uint8_t tga_2x2[18 + 16] = {
        0,0,2, 0,0,0,0,0, 0,0,0,0, 2,0, 2,0, 32,0, // 2x2 uncompressed 32-bit RGBA TGA
        0,0,255,255, 0,255,0,255, 255,0,0,255, 255,255,255,255
    };
    int32_t dw = 0, dh = 0, dlen = 0;
    uint8_t* rgba = ms_decode_image_rgba(tga_2x2, sizeof(tga_2x2), &dw, &dh, &dlen);
    assert(rgba != nullptr && dw == 2 && dh == 2 && dlen == 16);
    ms_free_bytes(rgba);

    // 7. Geometry QA telemetry: duplicate-face removal + manifold/boundary/UV statistics
    const std::string qa_path = tmp_path("ms_test_qa.obj");
    {
        std::ofstream out(qa_path);
        out << "v 0 0 0\nv 1 0 0\nv 0 1 0\nv 1 1 0\n";
        out << "f 1 2 3\nf 1 2 3\nf 2 4 3\n"; // one exact duplicate + one adjacent triangle
    }
    MsProcessedAsset* qa = ms_process_asset_binary(qa_path.c_str(), &opts);
    assert(qa != nullptr && qa->success == 1);
    std::cout << "[Test 7 QA Telemetry] " << qa->telemetry_json << "\n";
    assert(std::strstr(qa->telemetry_json, "\"duplicate_faces_removed\":1") != nullptr);
    assert(std::strstr(qa->telemetry_json, "\"non_manifold_edges\":0") != nullptr);
    assert(std::strstr(qa->telemetry_json, "\"boundary_edges\":") != nullptr);
    assert(std::strstr(qa->telemetry_json, "\"loose_vertices\":0") != nullptr);
    ms_free_processed_asset(qa);

    // 8. Opposite-winding double-sided card must survive duplicate removal
    const std::string card_path = tmp_path("ms_test_double_sided.obj");
    {
        std::ofstream out(card_path);
        out << "v 0 0 0\nv 1 0 0\nv 0 1 0\n";
        out << "f 1 2 3\nf 3 2 1\n"; // same surface, reversed winding = intentional back face
    }
    MsProcessedAsset* card = ms_process_asset_binary(card_path.c_str(), &opts);
    assert(card != nullptr && card->success == 1);
    std::cout << "[Test 8 Double-Sided Card] " << card->telemetry_json << "\n";
    assert(std::strstr(card->telemetry_json, "\"duplicate_faces_removed\":0") != nullptr);
    assert(card->lod0.index_count / 3 == 2);
    ms_free_processed_asset(card);

    std::cout << "ALL NATIVE C++17 TESTS PASSED (OBJ, HARD-CUBE, GLB, FBX, VHACD, SKIN-GUARD, TGA, GEOMETRY-QA, DOUBLE-SIDED)\n";
    return 0;
}
