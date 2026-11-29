// MeshSentry Pro v1.2 — Production Native C++17 Geometry, PBR & V-HACD Core
// Real loaders: cgltf (.glb/.gltf), ufbx (.fbx), OBJ+MTL (.obj)
// Real simplification: meshoptimizer (quantized weld + attribute-aware QEM + sloppy fallback + cache opt)
// Real colliders: V-HACD v4.1 multi-hull convex decomposition (PhysX <=255 tris/hull safe)
// Real textures: stb_image / stb_image_write (embedded GLB/FBX texture extraction & PNG normalization)

#include "../include/meshsentry_capi.h"

#define CGLTF_IMPLEMENTATION
#include "cgltf.h"

#include "ufbx.h"
#include "meshoptimizer.h"

#define STB_IMAGE_IMPLEMENTATION
#include "stb_image.h"

#define STB_IMAGE_WRITE_IMPLEMENTATION
#include "stb_image_write.h"

#define ENABLE_VHACD_IMPLEMENTATION 1
#include "VHACD.h"

#include <algorithm>
#include <array>
#include <cctype>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <fstream>
#include <iomanip>
#include <limits>
#include <map>
#include <sstream>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

namespace {

constexpr const char* kCoreVersion = "1.2.0-pro-cpp17-meshopt-vhacd";

struct Vec3 {
    double x = 0.0, y = 0.0, z = 0.0;
    Vec3 operator+(const Vec3& o) const { return {x + o.x, y + o.y, z + o.z}; }
    Vec3 operator-(const Vec3& o) const { return {x - o.x, y - o.y, z - o.z}; }
    Vec3 operator*(double s) const { return {x * s, y * s, z * s}; }
};

struct Vec2 {
    double u = 0.0, v = 0.0;
};

inline Vec3 cross(const Vec3& a, const Vec3& b) {
    return {a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x};
}
inline double dot(const Vec3& a, const Vec3& b) { return a.x * b.x + a.y * b.y + a.z * b.z; }
inline double length(const Vec3& v) { return std::sqrt(dot(v, v)); }
inline Vec3 normalize(const Vec3& v) {
    double l = length(v);
    return (l < 1e-12) ? Vec3{0.0, 1.0, 0.0} : Vec3{v.x / l, v.y / l, v.z / l};
}

struct Vertex {
    Vec3 pos;
    Vec3 norm;
    Vec2 uv;
    bool has_norm = false;
};

struct Tri {
    uint32_t i[3];
    int32_t mat_id = 0;
    bool deleted = false;
};

struct TextureEntry {
    std::string name;
    std::string source_path;
    std::vector<uint8_t> png_bytes;
    int32_t width = 0;
    int32_t height = 0;
    bool is_srgb = true;
};

struct MaterialEntry {
    std::string name = "Default_Mat";
    float base_color[4] = {1.0f, 1.0f, 1.0f, 1.0f};
    float emissive_color[3] = {0.0f, 0.0f, 0.0f};
    float metallic_factor = 0.0f;
    float roughness_factor = 0.5f;
    float alpha_cutoff = 0.5f;
    int32_t alpha_mode = 0;
    int32_t double_sided = 0;
    int32_t roughness_is_glossiness = 0;
    int32_t base_color_tex = -1;
    int32_t normal_tex = -1;
    int32_t metallic_roughness_tex = -1;
    int32_t metallic_tex = -1;
    int32_t roughness_tex = -1;
    int32_t occlusion_tex = -1;
    int32_t emissive_tex = -1;
};

struct WorkingMesh {
    std::vector<Vertex> verts;
    std::vector<Tri> tris;
    std::vector<MaterialEntry> materials;
    std::vector<TextureEntry> textures;
    bool has_uv0 = false;
    bool is_skinned = false;
    int degenerate_removed = 0;
    int duplicate_faces_removed = 0;
    int non_manifold_edges = 0;
    int boundary_edges = 0;
    int loose_vertices = 0;
    int uv0_out_of_range_vertices = 0;
    uint32_t raw_vertex_count = 0;
    uint32_t welded_vertex_count = 0;
    uint32_t source_triangle_count = 0;
    std::string source_format;
};

char* alloc_cstr(const std::string& s) {
    char* p = new char[s.size() + 1];
    std::memcpy(p, s.c_str(), s.size() + 1);
    return p;
}

std::string lower_ext(const std::string& p) {
    auto dot_pos = p.find_last_of('.');
    if (dot_pos == std::string::npos) return "";
    std::string e = p.substr(dot_pos);
    std::transform(e.begin(), e.end(), e.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return e;
}

std::string dir_of(const std::string& path) {
    size_t pos = path.find_last_of("/\\");
    return (pos == std::string::npos) ? "" : path.substr(0, pos + 1);
}

std::string filename_stem(const std::string& path) {
    size_t slash = path.find_last_of("/\\");
    std::string base = (slash == std::string::npos) ? path : path.substr(slash + 1);
    size_t dot = base.find_last_of('.');
    return (dot == std::string::npos) ? base : base.substr(0, dot);
}

std::string sanitize_name(const std::string& s, const std::string& fallback) {
    std::string out;
    out.reserve(s.size());
    for (unsigned char c : s) {
        if (std::isalnum(c) || c == '_' || c == '-') out.push_back(static_cast<char>(c));
        else if (c == ' ' || c == '.') out.push_back('_');
    }
    return out.empty() ? fallback : out;
}

bool read_file_bytes(const std::string& path, std::vector<uint8_t>& out) {
    std::ifstream in(path, std::ios::binary | std::ios::ate);
    if (!in.is_open()) return false;
    std::streamsize sz = in.tellg();
    if (sz <= 0) return false;
    in.seekg(0, std::ios::beg);
    out.resize(static_cast<size_t>(sz));
    return static_cast<bool>(in.read(reinterpret_cast<char*>(out.data()), sz));
}

void stbi_vec_write(void* ctx, void* data, int size) {
    auto* buf = static_cast<std::vector<uint8_t>*>(ctx);
    const auto* bytes = static_cast<const uint8_t*>(data);
    buf->insert(buf->end(), bytes, bytes + size);
}

bool is_png_or_jpeg(const uint8_t* data, size_t size) {
    if (size >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        return true;
    if (size >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        return true;
    return false;
}

int32_t add_texture_from_bytes(WorkingMesh& mesh, const std::string& name, const std::string& src_path,
                               const uint8_t* raw, size_t raw_size, bool is_srgb,
                               std::unordered_map<std::string, int32_t>& cache, const std::string& cache_key) {
    if (!cache_key.empty()) {
        auto it = cache.find(cache_key);
        if (it != cache.end()) {
            if (!is_srgb) mesh.textures[it->second].is_srgb = false;
            return it->second;
        }
    }
    if (!raw || raw_size == 0) return -1;

    int w = 0, h = 0, comp = 0;
    if (!stbi_info_from_memory(raw, static_cast<int>(raw_size), &w, &h, &comp) || w <= 0 || h <= 0)
        return -1;

    TextureEntry tex;
    tex.name = sanitize_name(name, "Tex_" + std::to_string(mesh.textures.size()));
    tex.source_path = src_path;
    tex.width = w;
    tex.height = h;
    tex.is_srgb = is_srgb;

    if (is_png_or_jpeg(raw, raw_size)) {
        tex.png_bytes.assign(raw, raw + raw_size);
    } else {
        stbi_set_flip_vertically_on_load_thread(0);
        uint8_t* rgba = stbi_load_from_memory(raw, static_cast<int>(raw_size), &w, &h, &comp, 4);
        if (!rgba) return -1;
        stbi_write_png_to_func(stbi_vec_write, &tex.png_bytes, w, h, 4, rgba, w * 4);
        stbi_image_free(rgba);
        if (tex.png_bytes.empty()) return -1;
    }

    int32_t idx = static_cast<int32_t>(mesh.textures.size());
    mesh.textures.push_back(std::move(tex));
    if (!cache_key.empty()) cache[cache_key] = idx;
    return idx;
}

int32_t add_texture_from_disk(WorkingMesh& mesh, const std::string& base_dir, const std::string& rel_or_abs,
                              const std::string& hint_name, bool is_srgb,
                              std::unordered_map<std::string, int32_t>& cache) {
    if (rel_or_abs.empty()) return -1;
    std::string candidate = rel_or_abs;
    std::vector<uint8_t> bytes;
    if (!read_file_bytes(candidate, bytes)) {
        candidate = base_dir + rel_or_abs;
        if (!read_file_bytes(candidate, bytes)) {
            // Also try basename inside base_dir (common in FBX exported from artists' desktops!)
            size_t slash = rel_or_abs.find_last_of("/\\");
            std::string bname = (slash == std::string::npos) ? rel_or_abs : rel_or_abs.substr(slash + 1);
            candidate = base_dir + bname;
            if (!read_file_bytes(candidate, bytes)) return -1;
        }
    }
    return add_texture_from_bytes(mesh, hint_name.empty() ? filename_stem(candidate) : hint_name,
                                  candidate, bytes.data(), bytes.size(), is_srgb, cache, "disk:" + candidate);
}

void free_mesh_buffer(MsMeshBuffer& b) {
    delete[] b.positions; b.positions = nullptr;
    delete[] b.normals;   b.normals = nullptr;
    delete[] b.uv0;       b.uv0 = nullptr;
    delete[] b.indices;   b.indices = nullptr;
    delete[] b.submeshes; b.submeshes = nullptr;
    b.vertex_count = b.index_count = b.submesh_count = 0;
}

void compute_bounds(const std::vector<Vertex>& verts, Vec3& bmin, Vec3& bmax, double& max_dim) {
    if (verts.empty()) { bmin = bmax = {0,0,0}; max_dim = 0.0; return; }
    bmin = {std::numeric_limits<double>::infinity(), std::numeric_limits<double>::infinity(), std::numeric_limits<double>::infinity()};
    bmax = {-std::numeric_limits<double>::infinity(), -std::numeric_limits<double>::infinity(), -std::numeric_limits<double>::infinity()};
    for (const auto& v : verts) {
        bmin.x = std::min(bmin.x, v.pos.x); bmin.y = std::min(bmin.y, v.pos.y); bmin.z = std::min(bmin.z, v.pos.z);
        bmax.x = std::max(bmax.x, v.pos.x); bmax.y = std::max(bmax.y, v.pos.y); bmax.z = std::max(bmax.z, v.pos.z);
    }
    max_dim = std::max({bmax.x - bmin.x, bmax.y - bmin.y, bmax.z - bmin.z});
}

// Compute crease-angle-aware normals ONLY for corners missing normals (or if forced)
void compute_crease_normals_for_missing(WorkingMesh& mesh, double crease_angle_deg) {
    bool any_missing = false;
    for (const auto& t : mesh.tris) {
        if (t.deleted) continue;
        for (int k = 0; k < 3; ++k) {
            if (!mesh.verts[t.i[k]].has_norm || length(mesh.verts[t.i[k]].norm) < 1e-6) {
                any_missing = true;
                break;
            }
        }
        if (any_missing) break;
    }
    if (!any_missing) return;

    Vec3 bmin, bmax; double max_dim = 0.0;
    compute_bounds(mesh.verts, bmin, bmax, max_dim);
    double eps = std::max(1e-6, max_dim * 1e-5);
    double cos_thresh = std::cos(std::clamp(crease_angle_deg, 0.0, 180.0) * 3.14159265358979323846 / 180.0);

    struct PosKey {
        int64_t x, y, z;
        bool operator==(const PosKey& o) const { return x == o.x && y == o.y && z == o.z; }
    };
    struct PosHash {
        size_t operator()(const PosKey& k) const {
            size_t h = 1469598103934665603ULL;
            auto mix = [&](int64_t v) { h ^= static_cast<size_t>(v); h *= 1099511628211ULL; };
            mix(k.x); mix(k.y); mix(k.z);
            return h;
        }
    };

    std::vector<Vec3> face_norms(mesh.tris.size(), {0, 1, 0});
    std::vector<double> face_areas(mesh.tris.size(), 0.0);
    std::unordered_map<PosKey, std::vector<uint32_t>, PosHash> pos_tris;

    for (uint32_t ti = 0; ti < mesh.tris.size(); ++ti) {
        const auto& t = mesh.tris[ti];
        if (t.deleted) continue;
        Vec3 p0 = mesh.verts[t.i[0]].pos;
        Vec3 p1 = mesh.verts[t.i[1]].pos;
        Vec3 p2 = mesh.verts[t.i[2]].pos;
        Vec3 cr = cross(p1 - p0, p2 - p0);
        double area = length(cr);
        face_areas[ti] = area;
        face_norms[ti] = (area > 1e-12) ? (cr * (1.0 / area)) : Vec3{0, 1, 0};
        for (int k = 0; k < 3; ++k) {
            const Vec3& p = mesh.verts[t.i[k]].pos;
            PosKey key{
                static_cast<int64_t>(std::llround(p.x / eps)),
                static_cast<int64_t>(std::llround(p.y / eps)),
                static_cast<int64_t>(std::llround(p.z / eps))
            };
            pos_tris[key].push_back(ti);
        }
    }

    // Split shared vertices per corner if needed so hard edges never average across sharp creases
    std::vector<Vertex> expanded_verts;
    expanded_verts.reserve(mesh.tris.size() * 3);
    for (uint32_t ti = 0; ti < mesh.tris.size(); ++ti) {
        auto& t = mesh.tris[ti];
        if (t.deleted) continue;
        const Vec3& fn = face_norms[ti];
        for (int k = 0; k < 3; ++k) {
            Vertex v = mesh.verts[t.i[k]];
            if (!v.has_norm || length(v.norm) < 1e-6) {
                PosKey key{
                    static_cast<int64_t>(std::llround(v.pos.x / eps)),
                    static_cast<int64_t>(std::llround(v.pos.y / eps)),
                    static_cast<int64_t>(std::llround(v.pos.z / eps))
                };
                Vec3 acc = fn * std::max(face_areas[ti], 1e-9);
                for (uint32_t nti : pos_tris[key]) {
                    if (nti == ti) continue;
                    if (dot(fn, face_norms[nti]) >= cos_thresh) {
                        acc = acc + face_norms[nti] * std::max(face_areas[nti], 1e-9);
                    }
                }
                v.norm = normalize(acc);
                v.has_norm = true;
            }
            t.i[k] = static_cast<uint32_t>(expanded_verts.size());
            expanded_verts.push_back(v);
        }
    }
    mesh.verts = std::move(expanded_verts);
}

// Quantize spatial positions onto a fine epsilon grid so meshoptimizer's exact-float position remap
// shares topology across split UV/hard-edge wedges, while keeping hard normals & UV seams distinct!
void weld_vertices_meshopt(WorkingMesh& mesh) {
    mesh.raw_vertex_count = static_cast<uint32_t>(mesh.verts.size());
    mesh.source_triangle_count = static_cast<uint32_t>(mesh.tris.size());
    if (mesh.verts.empty() || mesh.tris.empty()) return;

    Vec3 bmin, bmax; double max_dim = 0.0;
    compute_bounds(mesh.verts, bmin, bmax, max_dim);
    double pos_eps = std::max(1e-6, max_dim * 1e-5);
    double norm_eps = 1e-3;
    double uv_eps = 1e-4;

    struct QuantVert {
        float px, py, pz;
        int32_t nx, ny, nz;
        int32_t u, v;
    };

    std::vector<uint32_t> live_indices;
    live_indices.reserve(mesh.tris.size() * 3);
    std::vector<int32_t> tri_mats;
    tri_mats.reserve(mesh.tris.size());

    for (const auto& t : mesh.tris) {
        if (t.deleted) continue;
        live_indices.push_back(t.i[0]);
        live_indices.push_back(t.i[1]);
        live_indices.push_back(t.i[2]);
        tri_mats.push_back(t.mat_id);
    }
    if (live_indices.empty()) {
        mesh.tris.clear();
        mesh.verts.clear();
        mesh.welded_vertex_count = 0;
        return;
    }

    // Snap positions to pos_eps so co-located UV/normal seam wedges share exact float coordinates
    std::vector<QuantVert> qverts(mesh.verts.size());
    for (size_t i = 0; i < mesh.verts.size(); ++i) {
        auto& v = mesh.verts[i];
        v.pos.x = std::llround(v.pos.x / pos_eps) * pos_eps;
        v.pos.y = std::llround(v.pos.y / pos_eps) * pos_eps;
        v.pos.z = std::llround(v.pos.z / pos_eps) * pos_eps;
        v.norm = normalize(v.norm);

        qverts[i] = {
            static_cast<float>(v.pos.x),
            static_cast<float>(v.pos.y),
            static_cast<float>(v.pos.z),
            static_cast<int32_t>(std::llround(v.norm.x / norm_eps)),
            static_cast<int32_t>(std::llround(v.norm.y / norm_eps)),
            static_cast<int32_t>(std::llround(v.norm.z / norm_eps)),
            static_cast<int32_t>(std::llround(v.uv.u / uv_eps)),
            static_cast<int32_t>(std::llround(v.uv.v / uv_eps))
        };
    }

    std::vector<unsigned int> remap(mesh.verts.size());
    size_t unique_verts = meshopt_generateVertexRemap(
        remap.data(), live_indices.data(), live_indices.size(),
        qverts.data(), qverts.size(), sizeof(QuantVert));

    std::vector<Vertex> welded_verts(unique_verts);
    meshopt_remapVertexBuffer(welded_verts.data(), mesh.verts.data(), mesh.verts.size(), sizeof(Vertex), remap.data());

    std::vector<unsigned int> welded_indices(live_indices.size());
    meshopt_remapIndexBuffer(welded_indices.data(), live_indices.data(), live_indices.size(), remap.data());

    mesh.verts = std::move(welded_verts);
    mesh.welded_vertex_count = static_cast<uint32_t>(mesh.verts.size());

    mesh.tris.clear();
    mesh.tris.reserve(tri_mats.size());
    for (size_t t = 0; t < tri_mats.size(); ++t) {
        uint32_t a = welded_indices[t * 3 + 0];
        uint32_t b = welded_indices[t * 3 + 1];
        uint32_t c = welded_indices[t * 3 + 2];
        if (a == b || b == c || a == c) {
            mesh.degenerate_removed++;
            continue;
        }
        Vec3 cr = cross(mesh.verts[b].pos - mesh.verts[a].pos, mesh.verts[c].pos - mesh.verts[a].pos);
        if (dot(cr, cr) < 1e-18) {
            mesh.degenerate_removed++;
            continue;
        }
        mesh.tris.push_back({{a, b, c}, tri_mats[t], false});
    }
}

// AI-generated assets frequently contain the exact same triangle twice (shelled duplicates,
// mirrored copies, or exporter bugs). Duplicates are matched with a cyclic-rotation canonical
// key, which removes same-winding copies while preserving intentional back-to-back double-sided
// cards that use opposite winding.
void remove_duplicate_faces(WorkingMesh& mesh) {
    struct FaceKey {
        uint32_t a, b, c;
        bool operator==(const FaceKey& o) const { return a == o.a && b == o.b && c == o.c; }
    };
    struct FaceHash {
        size_t operator()(const FaceKey& k) const {
            size_t h = 1469598103934665603ULL;
            auto mix = [&](uint32_t v) { h ^= static_cast<size_t>(v); h *= 1099511628211ULL; };
            mix(k.a); mix(k.b); mix(k.c);
            return h;
        }
    };

    std::unordered_map<FaceKey, uint8_t, FaceHash> seen;
    seen.reserve(mesh.tris.size() * 2 + 1);
    mesh.duplicate_faces_removed = 0;
    for (auto& t : mesh.tris) {
        if (t.deleted) continue;

        // Rotate the triangle so the smallest index is first, preserving winding order.
        uint32_t v[3] = {t.i[0], t.i[1], t.i[2]};
        int min_index = 0;
        if (v[1] < v[min_index]) min_index = 1;
        if (v[2] < v[min_index]) min_index = 2;
        uint32_t a = v[min_index];
        uint32_t b = v[(min_index + 1) % 3];
        uint32_t c = v[(min_index + 2) % 3];

        FaceKey key{a, b, c};
        if (!seen.emplace(key, 1).second) {
            t.deleted = true;
            mesh.duplicate_faces_removed++;
        }
    }
}

// Topology hygiene used by the Unity-side Asset Health Score: boundary/manifold edge counts,
// unreferenced vertices, and UVs outside the [0,1] unit square (tiling textures are exempt).
void compute_qa_stats(WorkingMesh& mesh) {
    std::vector<uint8_t> used(mesh.verts.size(), 0);
    std::unordered_map<uint64_t, uint32_t> edge_counts;
    edge_counts.reserve(mesh.tris.size() * 3 + 1);

    for (const auto& t : mesh.tris) {
        if (t.deleted) continue;
        for (int k = 0; k < 3; ++k) {
            uint32_t a = t.i[k];
            uint32_t b = t.i[(k + 1) % 3];
            if (a < mesh.verts.size()) used[a] = 1;
            uint32_t lo = std::min(a, b);
            uint32_t hi = std::max(a, b);
            uint64_t key = (static_cast<uint64_t>(lo) << 32) | hi;
            edge_counts[key]++;
        }
    }

    mesh.non_manifold_edges = 0;
    mesh.boundary_edges = 0;
    for (const auto& kv : edge_counts) {
        if (kv.second == 1) mesh.boundary_edges++;
        else if (kv.second > 2) mesh.non_manifold_edges++;
    }

    mesh.loose_vertices = 0;
    for (uint8_t u : used)
        if (!u) mesh.loose_vertices++;

    mesh.uv0_out_of_range_vertices = 0;
    if (mesh.has_uv0) {
        const double lo = -1e-4, hi = 1.0 + 1e-4;
        for (size_t i = 0; i < mesh.verts.size(); ++i) {
            if (!used[i]) continue;
            const Vec2& uv = mesh.verts[i].uv;
            if (uv.u < lo || uv.u > hi || uv.v < lo || uv.v > hi)
                mesh.uv0_out_of_range_vertices++;
        }
    }
}

// ============================================================================
// Loaders: OBJ+MTL, glTF/GLB (cgltf), FBX (ufbx) — all output Unity Left-Handed Y-Up
// ============================================================================

void load_mtl_file(const std::string& mtl_path, WorkingMesh& out,
                   std::unordered_map<std::string, int32_t>& mat_map,
                   std::unordered_map<std::string, int32_t>& tex_cache) {
    std::ifstream in(mtl_path);
    if (!in.is_open()) return;
    std::string base_dir = dir_of(mtl_path);
    int32_t cur = -1;
    std::string line;
    while (std::getline(in, line)) {
        if (line.empty() || line[0] == '#') continue;
        std::istringstream iss(line);
        std::string cmd;
        iss >> cmd;
        if (cmd == "newmtl") {
            std::string name; iss >> name;
            if (!name.empty()) {
                auto it = mat_map.find(name);
                if (it == mat_map.end()) {
                    cur = static_cast<int32_t>(out.materials.size());
                    mat_map[name] = cur;
                    MaterialEntry m; m.name = name;
                    out.materials.push_back(std::move(m));
                } else cur = it->second;
            }
        } else if (cur >= 0) {
            auto& mat = out.materials[cur];
            auto read_rest = [&]() {
                std::string rest;
                std::getline(iss >> std::ws, rest);
                while (!rest.empty() && (rest.back() == '\r' || rest.back() == ' ')) rest.pop_back();
                return rest;
            };
            if (cmd == "Kd") {
                iss >> mat.base_color[0] >> mat.base_color[1] >> mat.base_color[2];
            } else if (cmd == "Ke") {
                iss >> mat.emissive_color[0] >> mat.emissive_color[1] >> mat.emissive_color[2];
            } else if (cmd == "d") {
                float d = 1.0f; iss >> d;
                mat.base_color[3] = d;
                if (d < 0.99f) mat.alpha_mode = 2;
            } else if (cmd == "Pm") {
                iss >> mat.metallic_factor;
            } else if (cmd == "Pr") {
                iss >> mat.roughness_factor;
            } else if (cmd == "map_Kd") {
                mat.base_color_tex = add_texture_from_disk(out, base_dir, read_rest(), mat.name + "_Albedo", true, tex_cache);
            } else if (cmd == "map_Bump" || cmd == "bump" || cmd == "norm") {
                mat.normal_tex = add_texture_from_disk(out, base_dir, read_rest(), mat.name + "_Normal", false, tex_cache);
            } else if (cmd == "map_Pm") {
                mat.metallic_tex = add_texture_from_disk(out, base_dir, read_rest(), mat.name + "_Metallic", false, tex_cache);
            } else if (cmd == "map_Pr") {
                mat.roughness_tex = add_texture_from_disk(out, base_dir, read_rest(), mat.name + "_Roughness", false, tex_cache);
            } else if (cmd == "map_Ke") {
                mat.emissive_tex = add_texture_from_disk(out, base_dir, read_rest(), mat.name + "_Emissive", true, tex_cache);
            }
        }
    }
}

bool load_obj_to_working(const std::string& path, WorkingMesh& out, std::string& err) {
    std::ifstream in(path);
    if (!in.is_open()) { err = "Failed to open OBJ file."; return false; }
    out.source_format = "OBJ";

    std::string base_dir = dir_of(path);
    std::vector<Vec3> raw_pos;
    std::vector<Vec2> raw_uv;
    std::vector<Vec3> raw_norm;
    std::unordered_map<std::string, int32_t> mat_map;
    std::unordered_map<std::string, int32_t> tex_cache;
    int32_t cur_mat = 0;

    std::string line;
    while (std::getline(in, line)) {
        if (line.empty() || line[0] == '#') continue;
        std::istringstream iss(line);
        std::string cmd;
        iss >> cmd;
        if (cmd == "mtllib") {
            std::string mtl; std::getline(iss >> std::ws, mtl);
            while (!mtl.empty() && (mtl.back() == '\r' || mtl.back() == ' ')) mtl.pop_back();
            if (!mtl.empty()) load_mtl_file(base_dir + mtl, out, mat_map, tex_cache);
        } else if (cmd == "v") {
            Vec3 p; if (iss >> p.x >> p.y >> p.z) raw_pos.push_back({-p.x, p.y, p.z}); // RH -> Unity LH
        } else if (cmd == "vt") {
            Vec2 uv; if (iss >> uv.u >> uv.v) raw_uv.push_back(uv);
        } else if (cmd == "vn") {
            Vec3 n; if (iss >> n.x >> n.y >> n.z) raw_norm.push_back(normalize({-n.x, n.y, n.z}));
        } else if (cmd == "usemtl") {
            std::string m; if (iss >> m) {
                auto it = mat_map.find(m);
                if (it == mat_map.end()) {
                    cur_mat = static_cast<int32_t>(out.materials.size());
                    mat_map[m] = cur_mat;
                    MaterialEntry me; me.name = m;
                    out.materials.push_back(std::move(me));
                } else cur_mat = it->second;
            }
        } else if (cmd == "f") {
            if (out.materials.empty()) out.materials.push_back(MaterialEntry{});
            std::vector<uint32_t> face_verts;
            std::string tok;
            while (iss >> tok) {
                int vi = -1, ti = -1, ni = -1;
                size_t s1 = tok.find('/');
                if (s1 == std::string::npos) {
                    vi = std::stoi(tok);
                } else {
                    vi = std::stoi(tok.substr(0, s1));
                    size_t s2 = tok.find('/', s1 + 1);
                    std::string tstr = (s2 == std::string::npos) ? tok.substr(s1 + 1) : tok.substr(s1 + 1, s2 - s1 - 1);
                    if (!tstr.empty()) ti = std::stoi(tstr);
                    if (s2 != std::string::npos && s2 + 1 < tok.size()) ni = std::stoi(tok.substr(s2 + 1));
                }
                vi = (vi < 0) ? static_cast<int>(raw_pos.size()) + vi : vi - 1;
                if (vi < 0 || vi >= static_cast<int>(raw_pos.size())) continue;
                Vertex v;
                v.pos = raw_pos[vi];
                if (ti != -1) {
                    ti = (ti < 0) ? static_cast<int>(raw_uv.size()) + ti : ti - 1;
                    if (ti >= 0 && ti < static_cast<int>(raw_uv.size())) { v.uv = raw_uv[ti]; out.has_uv0 = true; }
                }
                if (ni != -1) {
                    ni = (ni < 0) ? static_cast<int>(raw_norm.size()) + ni : ni - 1;
                    if (ni >= 0 && ni < static_cast<int>(raw_norm.size())) { v.norm = raw_norm[ni]; v.has_norm = true; }
                }
                face_verts.push_back(static_cast<uint32_t>(out.verts.size()));
                out.verts.push_back(v);
            }
            // Flip winding (0, k+1, k) to match -X RH->LH handedness conversion
            for (size_t k = 1; k + 1 < face_verts.size(); ++k) {
                out.tris.push_back({{face_verts[0], face_verts[k + 1], face_verts[k]}, cur_mat, false});
            }
        }
    }
    if (out.materials.empty()) out.materials.push_back(MaterialEntry{});
    if (out.tris.empty()) { err = "OBJ contains no valid triangles."; return false; }
    return true;
}

int32_t extract_cgltf_texture(WorkingMesh& out, const cgltf_data* data, const cgltf_texture* tex,
                              const std::string& base_dir, const std::string& role_name, bool is_srgb,
                              std::unordered_map<std::string, int32_t>& cache) {
    if (!tex || !tex->image) return -1;
    const cgltf_image* img = tex->image;
    std::string name = (img->name && img->name[0]) ? img->name :
                       ((tex->name && tex->name[0]) ? tex->name : role_name);

    if (img->buffer_view) {
        const uint8_t* ptr = cgltf_buffer_view_data(img->buffer_view);
        size_t sz = img->buffer_view->size;
        std::string key = "bv:" + std::to_string(cgltf_image_index(data, img));
        return add_texture_from_bytes(out, name, "", ptr, sz, is_srgb, cache, key);
    }
    if (img->uri) {
        std::string uri(img->uri);
        if (uri.rfind("data:", 0) == 0) {
            auto comma = uri.find(',');
            if (comma != std::string::npos) {
                std::string b64 = uri.substr(comma + 1);
                size_t raw_len = (b64.size() * 3) / 4;
                void* decoded = nullptr;
                cgltf_options opts{};
                if (cgltf_load_buffer_base64(&opts, raw_len, b64.c_str(), &decoded) == cgltf_result_success && decoded) {
                    std::string key = "b64:" + std::to_string(cgltf_image_index(data, img));
                    int32_t idx = add_texture_from_bytes(out, name, "", static_cast<const uint8_t*>(decoded), raw_len, is_srgb, cache, key);
                    std::free(decoded);
                    return idx;
                }
            }
            return -1;
        }
        std::vector<char> dec(uri.begin(), uri.end());
        dec.push_back('\0');
        cgltf_decode_uri(dec.data());
        return add_texture_from_disk(out, base_dir, std::string(dec.data()), name, is_srgb, cache);
    }
    return -1;
}

bool load_gltf_to_working(const std::string& path, WorkingMesh& out, std::string& err, bool inspect_only) {
    out.source_format = (lower_ext(path) == ".glb") ? "GLB" : "GLTF";
    cgltf_options opts{};
    cgltf_data* data = nullptr;
    cgltf_result res = cgltf_parse_file(&opts, path.c_str(), &data);
    if (res != cgltf_result_success || !data) {
        err = "cgltf failed to parse glTF/GLB file.";
        return false;
    }

    auto guard_cleanup = [&]() { cgltf_free(data); };

    if (data->skins_count > 0) {
        out.is_skinned = true;
        guard_cleanup();
        return true;
    }
    for (cgltf_size mi = 0; mi < data->meshes_count; ++mi) {
        const auto& m = data->meshes[mi];
        for (cgltf_size pi = 0; pi < m.primitives_count; ++pi) {
            for (cgltf_size ai = 0; ai < m.primitives[pi].attributes_count; ++ai) {
                if (m.primitives[pi].attributes[ai].type == cgltf_attribute_type_joints) {
                    out.is_skinned = true;
                    guard_cleanup();
                    return true;
                }
            }
        }
    }

    res = cgltf_load_buffers(&opts, data, path.c_str());
    if (res != cgltf_result_success) {
        err = "cgltf failed to load external/embedded glTF buffers.";
        guard_cleanup();
        return false;
    }

    std::string base_dir = dir_of(path);
    std::unordered_map<std::string, int32_t> tex_cache;

    if (!inspect_only) {
        out.materials.reserve(std::max<size_t>(1, data->materials_count));
        for (cgltf_size i = 0; i < data->materials_count; ++i) {
            const cgltf_material& cm = data->materials[i];
            MaterialEntry me;
            me.name = (cm.name && cm.name[0]) ? sanitize_name(cm.name, "Mat_" + std::to_string(i)) : ("Mat_" + std::to_string(i));
            me.double_sided = cm.double_sided ? 1 : 0;
            me.alpha_mode = static_cast<int32_t>(cm.alpha_mode);
            me.alpha_cutoff = cm.alpha_cutoff;
            me.emissive_color[0] = cm.emissive_factor[0];
            me.emissive_color[1] = cm.emissive_factor[1];
            me.emissive_color[2] = cm.emissive_factor[2];

            if (cm.has_pbr_metallic_roughness) {
                const auto& pbr = cm.pbr_metallic_roughness;
                for (int c = 0; c < 4; ++c) me.base_color[c] = pbr.base_color_factor[c];
                me.metallic_factor = pbr.metallic_factor;
                me.roughness_factor = pbr.roughness_factor;
                me.base_color_tex = extract_cgltf_texture(out, data, pbr.base_color_texture.texture, base_dir, me.name + "_Albedo", true, tex_cache);
                me.metallic_roughness_tex = extract_cgltf_texture(out, data, pbr.metallic_roughness_texture.texture, base_dir, me.name + "_MetallicRoughness", false, tex_cache);
            }
            me.normal_tex = extract_cgltf_texture(out, data, cm.normal_texture.texture, base_dir, me.name + "_Normal", false, tex_cache);
            me.occlusion_tex = extract_cgltf_texture(out, data, cm.occlusion_texture.texture, base_dir, me.name + "_Occlusion", false, tex_cache);
            me.emissive_tex = extract_cgltf_texture(out, data, cm.emissive_texture.texture, base_dir, me.name + "_Emissive", true, tex_cache);
            out.materials.push_back(std::move(me));
        }
    }
    if (out.materials.empty()) out.materials.push_back(MaterialEntry{});

    auto emit_mesh_node = [&](const cgltf_mesh* cm, const cgltf_float* m16) {
        // Compute cofactor 3x3 for normal transformation (handles non-uniform scale & negative determinant)
        double a = m16[0], b = m16[4], c = m16[8];
        double d = m16[1], e = m16[5], f = m16[9];
        double g = m16[2], h = m16[6], k = m16[10];
        double cof[9] = {
            e*k - f*h, -(d*k - f*g), d*h - e*g,
            -(b*k - c*h), a*k - c*g, -(a*h - b*g),
            b*f - c*e, -(a*f - c*d), a*e - b*d
        };
        double det = a * cof[0] + b * cof[1] + c * cof[2];
        bool neg_det = (det < 0.0);

        for (cgltf_size pi = 0; pi < cm->primitives_count; ++pi) {
            const cgltf_primitive& prim = cm->primitives[pi];
            if (prim.type != cgltf_primitive_type_triangles) continue;

            const cgltf_accessor* pos_acc = nullptr;
            const cgltf_accessor* norm_acc = nullptr;
            const cgltf_accessor* uv_acc = nullptr;
            for (cgltf_size ai = 0; ai < prim.attributes_count; ++ai) {
                const auto& attr = prim.attributes[ai];
                if (attr.type == cgltf_attribute_type_position) pos_acc = attr.data;
                else if (attr.type == cgltf_attribute_type_normal) norm_acc = attr.data;
                else if (attr.type == cgltf_attribute_type_texcoord && attr.index == 0) uv_acc = attr.data;
            }
            if (!pos_acc || pos_acc->count == 0) continue;

            int32_t mat_id = 0;
            if (prim.material && !inspect_only) {
                mat_id = static_cast<int32_t>(cgltf_material_index(data, prim.material));
                if (mat_id < 0 || mat_id >= static_cast<int32_t>(out.materials.size())) mat_id = 0;
            }

            uint32_t base_v = static_cast<uint32_t>(out.verts.size());
            out.verts.resize(base_v + pos_acc->count);

            for (cgltf_size vi = 0; vi < pos_acc->count; ++vi) {
                cgltf_float p[3] = {0, 0, 0};
                cgltf_accessor_read_float(pos_acc, vi, p, 3);
                double wx = m16[0]*p[0] + m16[4]*p[1] + m16[8]*p[2] + m16[12];
                double wy = m16[1]*p[0] + m16[5]*p[1] + m16[9]*p[2] + m16[13];
                double wz = m16[2]*p[0] + m16[6]*p[1] + m16[10]*p[2] + m16[14];

                Vertex& v = out.verts[base_v + vi];
                v.pos = {-wx, wy, wz}; // glTF RH -> Unity LH

                if (norm_acc && vi < norm_acc->count) {
                    cgltf_float n[3] = {0, 1, 0};
                    cgltf_accessor_read_float(norm_acc, vi, n, 3);
                    double wnx = cof[0]*n[0] + cof[3]*n[1] + cof[6]*n[2];
                    double wny = cof[1]*n[0] + cof[4]*n[1] + cof[7]*n[2];
                    double wnz = cof[2]*n[0] + cof[5]*n[1] + cof[8]*n[2];
                    v.norm = normalize({-wnx, wny, wnz});
                    v.has_norm = true;
                }
                if (uv_acc && vi < uv_acc->count) {
                    cgltf_float uv[2] = {0, 0};
                    cgltf_accessor_read_float(uv_acc, vi, uv, 2);
                    v.uv = {uv[0], 1.0 - uv[1]}; // glTF top-left -> Unity bottom-left
                    out.has_uv0 = true;
                }
            }

            size_t idx_count = prim.indices ? prim.indices->count : pos_acc->count;
            for (size_t ii = 0; ii + 2 < idx_count; ii += 3) {
                uint32_t i0 = base_v + static_cast<uint32_t>(prim.indices ? cgltf_accessor_read_index(prim.indices, ii + 0) : (ii + 0));
                uint32_t i1 = base_v + static_cast<uint32_t>(prim.indices ? cgltf_accessor_read_index(prim.indices, ii + 1) : (ii + 1));
                uint32_t i2 = base_v + static_cast<uint32_t>(prim.indices ? cgltf_accessor_read_index(prim.indices, ii + 2) : (ii + 2));
                if (i0 >= out.verts.size() || i1 >= out.verts.size() || i2 >= out.verts.size()) continue;
                // Mirror -X flips winding once; negative node scale flips again
                if (neg_det) out.tris.push_back({{i0, i1, i2}, mat_id, false});
                else         out.tris.push_back({{i0, i2, i1}, mat_id, false});
            }
        }
    };

    bool any_node_mesh = false;
    for (cgltf_size ni = 0; ni < data->nodes_count; ++ni) {
        const cgltf_node* node = &data->nodes[ni];
        if (!node->mesh) continue;
        any_node_mesh = true;
        cgltf_float world[16];
        cgltf_node_transform_world(node, world);
        emit_mesh_node(node->mesh, world);
    }
    if (!any_node_mesh) {
        cgltf_float ident[16] = {1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1};
        for (cgltf_size mi = 0; mi < data->meshes_count; ++mi) {
            emit_mesh_node(&data->meshes[mi], ident);
        }
    }

    guard_cleanup();
    if (out.tris.empty()) { err = "glTF/GLB contains no valid triangles."; return false; }
    return true;
}

int32_t extract_ufbx_texture(WorkingMesh& out, const ufbx_texture* tex, const std::string& base_dir,
                             const std::string& role_name, bool is_srgb,
                             std::unordered_map<std::string, int32_t>& cache) {
    if (!tex) return -1;
    const ufbx_texture* file_tex = tex;
    if (file_tex->type != UFBX_TEXTURE_FILE && file_tex->file_textures.count > 0)
        file_tex = file_tex->file_textures.data[0];
    if (!file_tex) return -1;

    std::string tname = (file_tex->name.length > 0)
        ? std::string(file_tex->name.data, file_tex->name.length)
        : role_name;

    if (file_tex->content.size > 0 && file_tex->content.data) {
        std::string key = "ufbx_blob:" + std::to_string(file_tex->element_id);
        return add_texture_from_bytes(out, tname, "",
                                      static_cast<const uint8_t*>(file_tex->content.data),
                                      file_tex->content.size, is_srgb, cache, key);
    }
    if (file_tex->relative_filename.length > 0) {
        std::string rel(file_tex->relative_filename.data, file_tex->relative_filename.length);
        int32_t idx = add_texture_from_disk(out, base_dir, rel, tname, is_srgb, cache);
        if (idx >= 0) return idx;
    }
    if (file_tex->filename.length > 0) {
        std::string fn(file_tex->filename.data, file_tex->filename.length);
        int32_t idx = add_texture_from_disk(out, base_dir, fn, tname, is_srgb, cache);
        if (idx >= 0) return idx;
    }
    return -1;
}

bool load_fbx_to_working(const std::string& path, WorkingMesh& out, std::string& err, bool inspect_only) {
    out.source_format = "FBX";
    ufbx_load_opts opts{};
    opts.target_axes = ufbx_axes_left_handed_y_up;
    opts.space_conversion = UFBX_SPACE_CONVERSION_MODIFY_GEOMETRY;
    opts.handedness_conversion_axis = UFBX_MIRROR_AXIS_X;
    opts.target_unit_meters = 1.0;
    opts.generate_missing_normals = true;
    opts.use_blender_pbr_material = true;
    opts.load_external_files = false;
    opts.ignore_embedded = inspect_only;
    opts.ignore_animation = true;

    ufbx_error uerr{};
    ufbx_scene* scene = ufbx_load_file(path.c_str(), &opts, &uerr);
    if (!scene) {
        char buf[512];
        ufbx_format_error(buf, sizeof(buf), &uerr);
        err = std::string("ufbx failed to load FBX: ") + buf;
        return false;
    }
    auto cleanup = [&]() { ufbx_free_scene(scene); };

    for (size_t i = 0; i < scene->meshes.count; ++i) {
        if (scene->meshes.data[i]->skin_deformers.count > 0) {
            out.is_skinned = true;
            cleanup();
            return true;
        }
    }

    std::string base_dir = dir_of(path);
    std::unordered_map<std::string, int32_t> tex_cache;
    std::unordered_map<const ufbx_material*, int32_t> mat_ptr_to_idx;

    auto ensure_material = [&](const ufbx_material* um) -> int32_t {
        if (!um) return 0;
        auto it = mat_ptr_to_idx.find(um);
        if (it != mat_ptr_to_idx.end()) return it->second;

        int32_t idx = static_cast<int32_t>(out.materials.size());
        mat_ptr_to_idx[um] = idx;
        MaterialEntry me;
        me.name = (um->name.length > 0) ? sanitize_name(std::string(um->name.data, um->name.length), "FBX_Mat_" + std::to_string(idx))
                                        : ("FBX_Mat_" + std::to_string(idx));

        if (!inspect_only) {
            const auto& pbr = um->pbr;
            const auto& fbx = um->fbx;
            if (pbr.base_color.has_value) {
                me.base_color[0] = static_cast<float>(pbr.base_color.value_vec4.x);
                me.base_color[1] = static_cast<float>(pbr.base_color.value_vec4.y);
                me.base_color[2] = static_cast<float>(pbr.base_color.value_vec4.z);
                me.base_color[3] = static_cast<float>(pbr.base_color.value_vec4.w > 0.0 ? pbr.base_color.value_vec4.w : 1.0);
            } else if (fbx.diffuse_color.has_value) {
                me.base_color[0] = static_cast<float>(fbx.diffuse_color.value_vec3.x);
                me.base_color[1] = static_cast<float>(fbx.diffuse_color.value_vec3.y);
                me.base_color[2] = static_cast<float>(fbx.diffuse_color.value_vec3.z);
            }
            if (pbr.metalness.has_value) me.metallic_factor = static_cast<float>(pbr.metalness.value_real);
            if (pbr.roughness.has_value) me.roughness_factor = static_cast<float>(pbr.roughness.value_real);
            else if (pbr.glossiness.has_value) {
                me.roughness_factor = static_cast<float>(1.0 - pbr.glossiness.value_real);
            }
            if (pbr.emission_color.has_value) {
                me.emissive_color[0] = static_cast<float>(pbr.emission_color.value_vec3.x);
                me.emissive_color[1] = static_cast<float>(pbr.emission_color.value_vec3.y);
                me.emissive_color[2] = static_cast<float>(pbr.emission_color.value_vec3.z);
            }
            me.double_sided = um->features.double_sided.enabled ? 1 : 0;

            const ufbx_texture* t_albedo = pbr.base_color.texture ? pbr.base_color.texture : fbx.diffuse_color.texture;
            const ufbx_texture* t_norm = pbr.normal_map.texture ? pbr.normal_map.texture : (fbx.normal_map.texture ? fbx.normal_map.texture : fbx.bump.texture);
            const ufbx_texture* t_metal = pbr.metalness.texture;
            const ufbx_texture* t_rough = pbr.roughness.texture ? pbr.roughness.texture : pbr.glossiness.texture;
            me.roughness_is_glossiness = (!pbr.roughness.texture && pbr.glossiness.texture) ? 1 : 0;
            const ufbx_texture* t_ao = pbr.ambient_occlusion.texture;
            const ufbx_texture* t_emis = pbr.emission_color.texture ? pbr.emission_color.texture : fbx.emission_color.texture;

            me.base_color_tex = extract_ufbx_texture(out, t_albedo, base_dir, me.name + "_Albedo", true, tex_cache);
            me.normal_tex = extract_ufbx_texture(out, t_norm, base_dir, me.name + "_Normal", false, tex_cache);
            me.metallic_tex = extract_ufbx_texture(out, t_metal, base_dir, me.name + "_Metallic", false, tex_cache);
            me.roughness_tex = extract_ufbx_texture(out, t_rough, base_dir, me.name + "_Roughness", false, tex_cache);
            me.occlusion_tex = extract_ufbx_texture(out, t_ao, base_dir, me.name + "_Occlusion", false, tex_cache);
            me.emissive_tex = extract_ufbx_texture(out, t_emis, base_dir, me.name + "_Emissive", true, tex_cache);
        }

        out.materials.push_back(std::move(me));
        return idx;
    };

    for (size_t ni = 0; ni < scene->nodes.count; ++ni) {
        const ufbx_node* node = scene->nodes.data[ni];
        if (!node->mesh) continue;
        const ufbx_mesh* um = node->mesh;
        if (um->num_faces == 0 || !um->vertex_position.exists) continue;

        ufbx_matrix mat_pos = node->geometry_to_world;
        ufbx_matrix mat_nrm = ufbx_matrix_for_normals(&mat_pos);
        bool flip_det = (ufbx_matrix_determinant(&mat_pos) < 0.0);

        std::vector<uint32_t> tri_buf(std::max<size_t>(3, um->max_face_triangles * 3));

        // Ensure at least one default material if mesh has none
        if (um->materials.count == 0 && node->materials.count == 0 && out.materials.empty()) {
            out.materials.push_back(MaterialEntry{});
        }

        for (size_t fi = 0; fi < um->faces.count; ++fi) {
            ufbx_face face = um->faces.data[fi];
            if (face.num_indices < 3) continue;
            if (um->face_hole.count > fi && um->face_hole.data[fi]) continue;

            uint32_t num_tris = ufbx_triangulate_face(tri_buf.data(), tri_buf.size(), um, face);
            int32_t mat_id = 0;
            uint32_t raw_mat_slot = (um->face_material.count > fi) ? um->face_material.data[fi] : 0;
            const ufbx_material* u_mat = nullptr;
            if (raw_mat_slot < node->materials.count) u_mat = node->materials.data[raw_mat_slot];
            else if (raw_mat_slot < um->materials.count) u_mat = um->materials.data[raw_mat_slot];
            if (u_mat) mat_id = ensure_material(u_mat);

            for (uint32_t t = 0; t < num_tris; ++t) {
                uint32_t corner_base = static_cast<uint32_t>(out.verts.size());
                for (int k = 0; k < 3; ++k) {
                    uint32_t idx = tri_buf[t * 3 + k];
                    ufbx_vec3 wp = ufbx_transform_position(&mat_pos, ufbx_get_vertex_vec3(&um->vertex_position, idx));
                    Vertex v;
                    v.pos = {wp.x, wp.y, wp.z};
                    if (um->vertex_normal.exists) {
                        ufbx_vec3 wn = ufbx_transform_direction(&mat_nrm, ufbx_get_vertex_vec3(&um->vertex_normal, idx));
                        v.norm = normalize({wn.x, wn.y, wn.z});
                        v.has_norm = true;
                    }
                    if (um->vertex_uv.exists) {
                        ufbx_vec2 uv = ufbx_get_vertex_vec2(&um->vertex_uv, idx);
                        v.uv = {uv.x, uv.y};
                        out.has_uv0 = true;
                    }
                    out.verts.push_back(v);
                }
                if (flip_det) out.tris.push_back({{corner_base, corner_base + 2, corner_base + 1}, mat_id, false});
                else          out.tris.push_back({{corner_base, corner_base + 1, corner_base + 2}, mat_id, false});
            }
        }
    }

    if (out.materials.empty()) out.materials.push_back(MaterialEntry{});
    cleanup();
    if (out.tris.empty()) { err = "FBX contains no valid triangles."; return false; }
    return true;
}

bool load_any_asset(const std::string& path, WorkingMesh& out, std::string& err, bool inspect_only) {
    std::string ext = lower_ext(path);
    if (ext == ".obj") return load_obj_to_working(path, out, err);
    if (ext == ".glb" || ext == ".gltf") return load_gltf_to_working(path, out, err, inspect_only);
    if (ext == ".fbx") return load_fbx_to_working(path, out, err, inspect_only);
    err = "Unsupported format '" + ext + "'. Supported: .glb, .gltf, .fbx, .obj.";
    return false;
}

// ============================================================================
// meshoptimizer Simplification (Attribute-Aware per-submesh + Sloppy fallback + GPU opt)
// ============================================================================

WorkingMesh simplify_with_meshopt(const WorkingMesh& src, double target_ratio, double normal_weight, double uv_weight,
                                  bool allow_sloppy, bool& used_sloppy) {
    used_sloppy = false;
    WorkingMesh dst;
    dst.materials = src.materials;
    dst.textures = src.textures;
    dst.has_uv0 = src.has_uv0;
    dst.source_format = src.source_format;

    if (src.verts.empty() || src.tris.empty()) return dst;

    double clamped_ratio = std::clamp(target_ratio, 0.03, 0.99);

    // Prepare float buffers for meshoptimizer
    const size_t vcount = src.verts.size();
    std::vector<float> pos_buf(vcount * 3);
    std::vector<float> attr_buf(vcount * 5); // nx, ny, nz, u, v
    for (size_t i = 0; i < vcount; ++i) {
        const auto& v = src.verts[i];
        pos_buf[i * 3 + 0] = static_cast<float>(v.pos.x);
        pos_buf[i * 3 + 1] = static_cast<float>(v.pos.y);
        pos_buf[i * 3 + 2] = static_cast<float>(v.pos.z);

        attr_buf[i * 5 + 0] = static_cast<float>(v.norm.x * 0.5 + 0.5);
        attr_buf[i * 5 + 1] = static_cast<float>(v.norm.y * 0.5 + 0.5);
        attr_buf[i * 5 + 2] = static_cast<float>(v.norm.z * 0.5 + 0.5);
        attr_buf[i * 5 + 3] = static_cast<float>(v.uv.u);
        attr_buf[i * 5 + 4] = static_cast<float>(v.uv.v);
    }

    float nw = static_cast<float>(std::clamp(normal_weight, 0.0, 2.0) * 0.1);
    float uw = static_cast<float>(std::clamp(uv_weight, 0.0, 2.0) * 0.1);
    float attr_weights[5] = {nw, nw, nw, uw, uw};

    // Group triangles by material so submesh boundaries never bleed across materials
    std::map<int32_t, std::vector<uint32_t>> by_mat;
    for (const auto& t : src.tris) {
        if (t.deleted) continue;
        auto& vec = by_mat[t.mat_id];
        vec.push_back(t.i[0]);
        vec.push_back(t.i[1]);
        vec.push_back(t.i[2]);
    }

    dst.verts = src.verts;
    for (const auto& kv : by_mat) {
        const std::vector<uint32_t>& sub_idx = kv.second;
        if (sub_idx.size() < 12) {
            for (size_t i = 0; i + 2 < sub_idx.size(); i += 3)
                dst.tris.push_back({{sub_idx[i], sub_idx[i + 1], sub_idx[i + 2]}, kv.first, false});
            continue;
        }

        size_t sub_tris = sub_idx.size() / 3;
        size_t target_tris = std::max<size_t>(4, static_cast<size_t>(std::llround(sub_tris * clamped_ratio)));
        size_t target_idx_count = target_tris * 3;
        if (sub_idx.size() <= target_idx_count) {
            for (size_t i = 0; i + 2 < sub_idx.size(); i += 3)
                dst.tris.push_back({{sub_idx[i], sub_idx[i + 1], sub_idx[i + 2]}, kv.first, false});
            continue;
        }

        std::vector<unsigned int> simplified(sub_idx.size());
        float res_err = 0.0f;
        // Lock borders only when multiple materials share the mesh so submesh seams stay watertight
        unsigned int simp_opts = (by_mat.size() > 1) ? meshopt_SimplifyLockBorder : 0;

        size_t out_count = meshopt_simplifyWithAttributes(
            simplified.data(), sub_idx.data(), sub_idx.size(),
            pos_buf.data(), vcount, sizeof(float) * 3,
            attr_buf.data(), sizeof(float) * 5, attr_weights, 5,
            nullptr, target_idx_count, 0.12f, simp_opts, &res_err);

        // Retry without border lock if multi-material border lock prevented reaching target
        if (out_count > static_cast<size_t>(target_idx_count * 1.25) && simp_opts != 0) {
            out_count = meshopt_simplifyWithAttributes(
                simplified.data(), sub_idx.data(), sub_idx.size(),
                pos_buf.data(), vcount, sizeof(float) * 3,
                attr_buf.data(), sizeof(float) * 5, attr_weights, 5,
                nullptr, target_idx_count, 0.18f, 0, &res_err);
        }

        if (allow_sloppy && (out_count == 0 || out_count > static_cast<size_t>(target_idx_count * 1.25))) {
            size_t sloppy_count = meshopt_simplifySloppy(
                simplified.data(), sub_idx.data(), sub_idx.size(),
                pos_buf.data(), vcount, sizeof(float) * 3,
                target_idx_count, 0.35f, &res_err);
            if (sloppy_count >= 12 && (out_count == 0 || sloppy_count < out_count)) {
                out_count = sloppy_count;
                used_sloppy = true;
            }
        }

        if (out_count < 3) {
            for (size_t i = 0; i + 2 < sub_idx.size(); i += 3)
                dst.tris.push_back({{sub_idx[i], sub_idx[i + 1], sub_idx[i + 2]}, kv.first, false});
        } else {
            for (size_t i = 0; i + 2 < out_count; i += 3)
                dst.tris.push_back({{simplified[i], simplified[i + 1], simplified[i + 2]}, kv.first, false});
        }
    }
    return dst;
}

void pack_to_c_buffer(const WorkingMesh& mesh, MsMeshBuffer& out, bool used_sloppy) {
    std::memset(&out, 0, sizeof(MsMeshBuffer));
    out.used_sloppy_fallback = used_sloppy ? 1 : 0;

    std::map<int32_t, std::vector<Tri>> by_mat;
    for (const auto& t : mesh.tris) {
        if (!t.deleted) by_mat[t.mat_id].push_back(t);
    }

    std::vector<int32_t> v_remap(mesh.verts.size(), -1);
    std::vector<Vertex> packed_v;
    std::vector<uint32_t> packed_idx;
    std::vector<MsSubmeshDesc> submeshes;

    for (const auto& kv : by_mat) {
        MsSubmeshDesc sm{};
        sm.index_start = static_cast<uint32_t>(packed_idx.size());
        sm.material_index = kv.first;
        for (const auto& t : kv.second) {
            for (int k = 0; k < 3; ++k) {
                uint32_t oi = t.i[k];
                if (v_remap[oi] == -1) {
                    v_remap[oi] = static_cast<int32_t>(packed_v.size());
                    packed_v.push_back(mesh.verts[oi]);
                }
                packed_idx.push_back(static_cast<uint32_t>(v_remap[oi]));
            }
        }
        sm.index_count = static_cast<uint32_t>(packed_idx.size()) - sm.index_start;
        if (sm.index_count > 0) submeshes.push_back(sm);
    }

    // Optimize vertex cache per submesh
    for (const auto& sm : submeshes) {
        if (sm.index_count >= 3 && !packed_v.empty()) {
            meshopt_optimizeVertexCache(
                packed_idx.data() + sm.index_start,
                packed_idx.data() + sm.index_start,
                sm.index_count, packed_v.size());
        }
    }

    // Optimize vertex fetch order across the packed vertex buffer
    if (!packed_v.empty() && !packed_idx.empty()) {
        std::vector<unsigned int> fetch_remap(packed_v.size());
        size_t used_v = meshopt_optimizeVertexFetchRemap(fetch_remap.data(), packed_idx.data(), packed_idx.size(), packed_v.size());
        std::vector<Vertex> opt_v(used_v);
        meshopt_remapVertexBuffer(opt_v.data(), packed_v.data(), packed_v.size(), sizeof(Vertex), fetch_remap.data());
        meshopt_remapIndexBuffer(packed_idx.data(), packed_idx.data(), packed_idx.size(), fetch_remap.data());
        packed_v = std::move(opt_v);
    }

    out.vertex_count = static_cast<uint32_t>(packed_v.size());
    out.index_count = static_cast<uint32_t>(packed_idx.size());
    out.submesh_count = static_cast<uint32_t>(submeshes.size());

    if (out.vertex_count > 0) {
        out.positions = new float[out.vertex_count * 3];
        out.normals   = new float[out.vertex_count * 3];
        out.uv0       = new float[out.vertex_count * 2];
        for (uint32_t i = 0; i < out.vertex_count; ++i) {
            out.positions[i*3+0] = static_cast<float>(packed_v[i].pos.x);
            out.positions[i*3+1] = static_cast<float>(packed_v[i].pos.y);
            out.positions[i*3+2] = static_cast<float>(packed_v[i].pos.z);
            Vec3 n = normalize(packed_v[i].norm);
            out.normals[i*3+0]   = static_cast<float>(n.x);
            out.normals[i*3+1]   = static_cast<float>(n.y);
            out.normals[i*3+2]   = static_cast<float>(n.z);
            out.uv0[i*2+0]       = static_cast<float>(packed_v[i].uv.u);
            out.uv0[i*2+1]       = static_cast<float>(packed_v[i].uv.v);
        }
    }
    if (out.index_count > 0) {
        out.indices = new uint32_t[out.index_count];
        std::memcpy(out.indices, packed_idx.data(), out.index_count * sizeof(uint32_t));
    }
    if (out.submesh_count > 0) {
        out.submeshes = new MsSubmeshDesc[out.submesh_count];
        std::memcpy(out.submeshes, submeshes.data(), out.submesh_count * sizeof(MsSubmeshDesc));
    }
}

// ============================================================================
// V-HACD Multi-Hull Convex Decomposition + Box/Sphere Primitive Hint
// ============================================================================

void build_box_hull(const Vec3& bmin, const Vec3& bmax, MsMeshBuffer& out) {
    WorkingMesh box;
    Vec3 c[8] = {
        {bmin.x, bmin.y, bmin.z}, {bmax.x, bmin.y, bmin.z},
        {bmax.x, bmax.y, bmin.z}, {bmin.x, bmax.y, bmin.z},
        {bmin.x, bmin.y, bmax.z}, {bmax.x, bmin.y, bmax.z},
        {bmax.x, bmax.y, bmax.z}, {bmin.x, bmax.y, bmax.z}
    };
    for (int i = 0; i < 8; ++i) box.verts.push_back({c[i], {0, 1, 0}, {0, 0}, true});
    const uint32_t idx[12][3] = {
        {0,2,1},{0,3,2}, {4,5,6},{4,6,7},
        {0,1,5},{0,5,4}, {2,3,7},{2,7,6},
        {0,4,7},{0,7,3}, {1,2,6},{1,6,5}
    };
    for (auto& t : idx) box.tris.push_back({{t[0], t[1], t[2]}, 0, false});
    pack_to_c_buffer(box, out, false);
}

void build_vhacd_colliders(const WorkingMesh& mesh, const MsProcessOptions* options, MsProcessedAsset* res,
                           const Vec3& bmin, const Vec3& bmax, double& total_hull_vol) {
    total_hull_vol = 0.0;
    std::vector<double> pts;
    pts.reserve(mesh.verts.size() * 3);
    for (const auto& v : mesh.verts) {
        pts.push_back(v.pos.x);
        pts.push_back(v.pos.y);
        pts.push_back(v.pos.z);
    }
    std::vector<uint32_t> tris;
    tris.reserve(mesh.tris.size() * 3);
    for (const auto& t : mesh.tris) {
        if (t.deleted) continue;
        tris.push_back(t.i[0]);
        tris.push_back(t.i[1]);
        tris.push_back(t.i[2]);
    }

    int max_hulls = (options->collider_mode == MS_COLLIDER_SINGLE_SLOPPY)
        ? 1
        : std::clamp(options->max_convex_hulls > 0 ? options->max_convex_hulls : 8, 1, 32);
    uint32_t resolution = static_cast<uint32_t>(std::clamp(options->vhacd_resolution > 0 ? options->vhacd_resolution : 100000, 10000, 500000));

    std::vector<WorkingMesh> hull_meshes;
    if (pts.size() >= 12 && tris.size() >= 12) {
        VHACD::IVHACD* iface = VHACD::CreateVHACD();
        VHACD::IVHACD::Parameters params;
        params.m_maxConvexHulls = static_cast<uint32_t>(max_hulls);
        params.m_resolution = resolution;
        params.m_minimumVolumePercentErrorAllowed = 1.5;
        params.m_maxRecursionDepth = 10;
        params.m_shrinkWrap = true;
        params.m_fillMode = VHACD::FillMode::FLOOD_FILL;
        params.m_maxNumVerticesPerCH = 32; // <= 60 triangles/hull (well under PhysX 255-tri convex limit!)
        params.m_asyncACD = false;

        if (iface->Compute(pts.data(), static_cast<uint32_t>(mesh.verts.size()),
                           tris.data(), static_cast<uint32_t>(tris.size() / 3), params)) {
            uint32_t nh = iface->GetNConvexHulls();
            for (uint32_t hi = 0; hi < nh; ++hi) {
                VHACD::IVHACD::ConvexHull ch;
                if (!iface->GetConvexHull(hi, ch) || ch.m_points.empty() || ch.m_triangles.empty()) continue;

                WorkingMesh hm;
                hm.verts.resize(ch.m_points.size());
                for (size_t vi = 0; vi < ch.m_points.size(); ++vi) {
                    hm.verts[vi].pos = {ch.m_points[vi].mX, ch.m_points[vi].mY, ch.m_points[vi].mZ};
                    hm.verts[vi].norm = {0, 0, 0};
                    hm.verts[vi].has_norm = true;
                }
                for (const auto& ct : ch.m_triangles) {
                    if (ct.mI0 >= hm.verts.size() || ct.mI1 >= hm.verts.size() || ct.mI2 >= hm.verts.size()) continue;
                    // Verify outward winding relative to hull centroid
                    Vec3 p0 = hm.verts[ct.mI0].pos, p1 = hm.verts[ct.mI1].pos, p2 = hm.verts[ct.mI2].pos;
                    Vec3 center{ch.m_center.GetX(), ch.m_center.GetY(), ch.m_center.GetZ()};
                    Vec3 fn = cross(p1 - p0, p2 - p0);
                    uint32_t a = ct.mI0, b = ct.mI1, c = ct.mI2;
                    if (dot(fn, p0 - center) < 0.0) {
                        std::swap(b, c);
                        fn = fn * -1.0;
                    }
                    hm.tris.push_back({{a, b, c}, 0, false});
                    hm.verts[a].norm = hm.verts[a].norm + fn;
                    hm.verts[b].norm = hm.verts[b].norm + fn;
                    hm.verts[c].norm = hm.verts[c].norm + fn;
                }
                for (auto& v : hm.verts) v.norm = normalize(v.norm);
                if (!hm.tris.empty()) {
                    total_hull_vol += std::max(0.0, ch.m_volume);
                    hull_meshes.push_back(std::move(hm));
                }
            }
        }
        iface->Clean();
        iface->Release();
    }

    if (hull_meshes.empty()) {
        res->collider_hull_count = 1;
        res->collider_hulls = new MsMeshBuffer[1];
        Vec3 pad_min = bmin, pad_max = bmax;
        if (pad_max.x - pad_min.x < 1e-4) { pad_min.x -= 0.005; pad_max.x += 0.005; }
        if (pad_max.y - pad_min.y < 1e-4) { pad_min.y -= 0.005; pad_max.y += 0.005; }
        if (pad_max.z - pad_min.z < 1e-4) { pad_min.z -= 0.005; pad_max.z += 0.005; }
        build_box_hull(pad_min, pad_max, res->collider_hulls[0]);
        total_hull_vol = (pad_max.x - pad_min.x) * (pad_max.y - pad_min.y) * (pad_max.z - pad_min.z);
        res->collider_hint = MS_HINT_BOX;
        return;
    }

    res->collider_hull_count = static_cast<uint32_t>(hull_meshes.size());
    res->collider_hulls = new MsMeshBuffer[res->collider_hull_count];
    for (uint32_t i = 0; i < res->collider_hull_count; ++i) {
        pack_to_c_buffer(hull_meshes[i], res->collider_hulls[i], false);
    }

    // Primitive auto-fit hint
    res->collider_hint = MS_HINT_VHACD_HULLS;
    if (res->collider_hull_count == 1) {
        Vec3 ext = bmax - bmin;
        double aabb_vol = std::max(1e-9, ext.x * ext.y * ext.z);
        double max_ext = std::max({ext.x, ext.y, ext.z});
        double min_ext = std::min({ext.x, ext.y, ext.z});
        double r = 0.5 * max_ext;
        double sphere_vol = (4.0 / 3.0) * 3.14159265358979323846 * r * r * r;
        if (total_hull_vol / aabb_vol > 0.94) {
            res->collider_hint = MS_HINT_BOX;
        } else if (min_ext > 0.85 * max_ext && total_hull_vol / sphere_vol > 0.85) {
            res->collider_hint = MS_HINT_SPHERE;
        }
    }
}

} // namespace

extern "C" {

MS_API const char* ms_core_version(void) { return kCoreVersion; }
MS_API void ms_free_string(char* ptr) { delete[] ptr; }
MS_API void ms_free_bytes(uint8_t* ptr) { delete[] ptr; }

MS_API uint8_t* ms_decode_image_rgba(const uint8_t* file_bytes, uint32_t byte_len, int32_t* out_w, int32_t* out_h, int32_t* out_len) {
    if (!file_bytes || byte_len == 0) return nullptr;
    int w = 0, h = 0, comp = 0;
    stbi_set_flip_vertically_on_load_thread(1); // Unity LoadRawTextureData expects bottom-up rows
    uint8_t* rgba = stbi_load_from_memory(file_bytes, static_cast<int>(byte_len), &w, &h, &comp, 4);
    if (!rgba || w <= 0 || h <= 0) {
        if (rgba) stbi_image_free(rgba);
        return nullptr;
    }
    int32_t total = w * h * 4;
    uint8_t* out = new uint8_t[total];
    std::memcpy(out, rgba, static_cast<size_t>(total));
    stbi_image_free(rgba);
    if (out_w) *out_w = w;
    if (out_h) *out_h = h;
    if (out_len) *out_len = total;
    return out;
}

MS_API void ms_free_processed_asset(MsProcessedAsset* asset) {
    if (!asset) return;
    delete[] asset->error_message;
    delete[] asset->telemetry_json;
    free_mesh_buffer(asset->lod0);
    free_mesh_buffer(asset->lod1);
    free_mesh_buffer(asset->lod2);
    if (asset->collider_hulls) {
        for (uint32_t i = 0; i < asset->collider_hull_count; ++i)
            free_mesh_buffer(asset->collider_hulls[i]);
        delete[] asset->collider_hulls;
    }
    if (asset->textures) {
        for (uint32_t i = 0; i < asset->texture_count; ++i) {
            delete[] asset->textures[i].name;
            delete[] asset->textures[i].source_path;
            delete[] asset->textures[i].png_bytes;
        }
        delete[] asset->textures;
    }
    if (asset->materials) {
        for (uint32_t i = 0; i < asset->material_count; ++i)
            delete[] asset->materials[i].name;
        delete[] asset->materials;
    }
    delete asset;
}

MS_API char* ms_inspect_mesh_json(const char* filepath) {
    if (!filepath) return alloc_cstr("{\"error\":\"null filepath\"}");
    WorkingMesh m;
    std::string err;
    if (!load_any_asset(filepath, m, err, true)) {
        std::ostringstream oss;
        oss << "{\"error\":\"" << err << "\",\"native_core\":\"" << kCoreVersion << "\"}";
        return alloc_cstr(oss.str());
    }
    if (m.is_skinned) {
        std::ostringstream oss;
        oss << "{\"format\":\"" << m.source_format << "\",\"native_core\":\"" << kCoreVersion
            << "\",\"is_skinned\":true}";
        return alloc_cstr(oss.str());
    }

    weld_vertices_meshopt(m);
    remove_duplicate_faces(m);
    compute_qa_stats(m);
    Vec3 bmin, bmax; double max_dim = 0.0;
    compute_bounds(m.verts, bmin, bmax, max_dim);
    Vec3 pivot_off = {(bmin.x + bmax.x) * 0.5, bmin.y, (bmin.z + bmax.z) * 0.5};

    std::ostringstream oss;
    oss << std::fixed << std::setprecision(5)
        << "{\"format\":\"" << m.source_format << "\",\"native_core\":\"" << kCoreVersion << "\","
        << "\"raw_vertex_count\":" << m.raw_vertex_count << ","
        << "\"welded_vertex_count\":" << m.welded_vertex_count << ","
        << "\"triangle_count\":" << m.tris.size() << ","
        << "\"degenerate_removed\":" << m.degenerate_removed << ","
        << "\"duplicate_faces_removed\":" << m.duplicate_faces_removed << ","
        << "\"non_manifold_edges\":" << m.non_manifold_edges << ","
        << "\"boundary_edges\":" << m.boundary_edges << ","
        << "\"loose_vertices\":" << m.loose_vertices << ","
        << "\"uv0_out_of_range\":" << m.uv0_out_of_range_vertices << ","
        << "\"uv0_present\":" << (m.has_uv0 ? "true" : "false") << ","
        << "\"is_skinned\":false,"
        << "\"pivot_offset_distance\":" << length(pivot_off) << ","
        << "\"max_dimension\":" << max_dim << "}";
    return alloc_cstr(oss.str());
}

MS_API MsProcessedAsset* ms_process_asset_binary(const char* filepath, const MsProcessOptions* options) {
    auto* res = new MsProcessedAsset();
    std::memset(res, 0, sizeof(MsProcessedAsset));

    if (!filepath || !options) {
        res->error_message = alloc_cstr("Null filepath or options");
        return res;
    }

    WorkingMesh lod0;
    std::string err;
    if (!load_any_asset(filepath, lod0, err, false)) {
        res->error_message = alloc_cstr(err);
        return res;
    }

    if (lod0.is_skinned) {
        res->success = 0;
        res->is_skinned_blocked = 1;
        res->error_message = alloc_cstr("Skinned mesh / skeleton detected. Destructive static baking and unweighted decimation blocked to protect rig weights.");
        return res;
    }

    // 1. Compute crease-aware normals where missing, then quantized-weld via meshoptimizer
    double crease_deg = (options->crease_angle_deg > 0.0) ? options->crease_angle_deg : 40.0;
    compute_crease_normals_for_missing(lod0, crease_deg);
    weld_vertices_meshopt(lod0);
    remove_duplicate_faces(lod0);
    compute_qa_stats(lod0);
    if (lod0.tris.empty() || lod0.verts.empty()) {
        res->error_message = alloc_cstr("All triangles were degenerate or duplicated after vertex welding.");
        return res;
    }

    // 2. Pivot & Real-World Meter Scale Normalization
    Vec3 bmin, bmax; double old_max_dim = 0.0;
    compute_bounds(lod0.verts, bmin, bmax, old_max_dim);
    Vec3 pivot_shift = {0.0, 0.0, 0.0};
    if (options->pivot_mode == MS_PIVOT_BOTTOM_CENTER) {
        pivot_shift = {(bmin.x + bmax.x) * 0.5, bmin.y, (bmin.z + bmax.z) * 0.5};
    } else if (options->pivot_mode == MS_PIVOT_GEOMETRIC_CENTER) {
        pivot_shift = {(bmin.x + bmax.x) * 0.5, (bmin.y + bmax.y) * 0.5, (bmin.z + bmax.z) * 0.5};
    }
    double scale = (options->target_max_meters > 0.0 && old_max_dim > 1e-9)
        ? (options->target_max_meters / old_max_dim) : 1.0;
    for (auto& v : lod0.verts) {
        v.pos = (v.pos - pivot_shift) * scale;
    }

    Vec3 new_min, new_max; double new_max_dim = 0.0;
    compute_bounds(lod0.verts, new_min, new_max, new_max_dim);
    res->bounds_min[0] = static_cast<float>(new_min.x);
    res->bounds_min[1] = static_cast<float>(new_min.y);
    res->bounds_min[2] = static_cast<float>(new_min.z);
    res->bounds_max[0] = static_cast<float>(new_max.x);
    res->bounds_max[1] = static_cast<float>(new_max.y);
    res->bounds_max[2] = static_cast<float>(new_max.z);

    // 3. Attribute-Aware meshoptimizer Simplification (LOD1 & LOD2) + Sloppy Fallback
    bool sloppy1 = false, sloppy2 = false;
    double nw = (options->normal_weight >= 0.0) ? options->normal_weight : 0.5;
    double uw = (options->uv_weight >= 0.0) ? options->uv_weight : 0.5;
    WorkingMesh lod1 = simplify_with_meshopt(lod0, options->lod1_ratio > 0 ? options->lod1_ratio : 0.50,
                                             nw, uw, options->allow_sloppy_fallback != 0, sloppy1);
    WorkingMesh lod2 = simplify_with_meshopt(lod0, options->lod2_ratio > 0 ? options->lod2_ratio : 0.25,
                                             nw, uw, options->allow_sloppy_fallback != 0, sloppy2);

    // 4. V-HACD Multi-Hull Convex Decomposition
    double hull_vol = 0.0;
    build_vhacd_colliders(lod0, options, res, new_min, new_max, hull_vol);

    double ext_x = static_cast<double>(new_max.x - new_min.x);
    double ext_y = static_cast<double>(new_max.y - new_min.y);
    double ext_z = static_cast<double>(new_max.z - new_min.z);
    double aabb_vol = ext_x * ext_y * ext_z;
    bool has_volume = (ext_x > 1e-4 && ext_y > 1e-4 && ext_z > 1e-4 && aabb_vol > 1e-9);
    double hull_volume_ratio = (has_volume && res->collider_hull_count > 0) ? (hull_vol / aabb_vol) : 0.0;

    // 5. Pack Geometry Buffers
    pack_to_c_buffer(lod0, res->lod0, false);
    pack_to_c_buffer(lod1, res->lod1, sloppy1);
    pack_to_c_buffer(lod2, res->lod2, sloppy2);

    // 6. Pack Embedded/Resolved Textures & Per-Submesh Materials
    res->texture_count = static_cast<uint32_t>(lod0.textures.size());
    if (res->texture_count > 0) {
        res->textures = new MsTextureDesc[res->texture_count];
        std::memset(res->textures, 0, sizeof(MsTextureDesc) * res->texture_count);
        for (uint32_t i = 0; i < res->texture_count; ++i) {
            const auto& src_t = lod0.textures[i];
            auto& dst_t = res->textures[i];
            dst_t.name = alloc_cstr(src_t.name);
            dst_t.source_path = alloc_cstr(src_t.source_path);
            dst_t.width = src_t.width;
            dst_t.height = src_t.height;
            dst_t.is_srgb = src_t.is_srgb ? 1 : 0;
            dst_t.png_size = static_cast<uint32_t>(src_t.png_bytes.size());
            if (dst_t.png_size > 0) {
                dst_t.png_bytes = new uint8_t[dst_t.png_size];
                std::memcpy(dst_t.png_bytes, src_t.png_bytes.data(), dst_t.png_size);
            }
        }
    }

    res->material_count = static_cast<uint32_t>(lod0.materials.size());
    if (res->material_count > 0) {
        res->materials = new MsMaterialDesc[res->material_count];
        std::memset(res->materials, 0, sizeof(MsMaterialDesc) * res->material_count);
        for (uint32_t i = 0; i < res->material_count; ++i) {
            const auto& sm = lod0.materials[i];
            auto& dm = res->materials[i];
            dm.name = alloc_cstr(sm.name);
            std::memcpy(dm.base_color, sm.base_color, sizeof(dm.base_color));
            std::memcpy(dm.emissive_color, sm.emissive_color, sizeof(dm.emissive_color));
            dm.metallic_factor = sm.metallic_factor;
            dm.roughness_factor = sm.roughness_factor;
            dm.alpha_cutoff = sm.alpha_cutoff;
            dm.alpha_mode = sm.alpha_mode;
            dm.double_sided = sm.double_sided;
            dm.roughness_is_glossiness = sm.roughness_is_glossiness;
            dm.base_color_tex = sm.base_color_tex;
            dm.normal_tex = sm.normal_tex;
            dm.metallic_roughness_tex = sm.metallic_roughness_tex;
            dm.metallic_tex = sm.metallic_tex;
            dm.roughness_tex = sm.roughness_tex;
            dm.occlusion_tex = sm.occlusion_tex;
            dm.emissive_tex = sm.emissive_tex;
        }
    }

    uint32_t total_col_tris = 0;
    for (uint32_t i = 0; i < res->collider_hull_count; ++i)
        total_col_tris += res->collider_hulls[i].index_count / 3;

    const char* hint_str = (res->collider_hint == MS_HINT_BOX) ? "box"
                         : ((res->collider_hint == MS_HINT_SPHERE) ? "sphere" : "vhacd");

    std::ostringstream oss;
    oss << std::fixed << std::setprecision(4)
        << "{\"format\":\"" << lod0.source_format << "\""
        << ",\"raw_vertices\":" << lod0.raw_vertex_count
        << ",\"welded_vertices\":" << lod0.welded_vertex_count
        << ",\"source_triangles\":" << lod0.source_triangle_count
        << ",\"lod0_vertices\":" << res->lod0.vertex_count
        << ",\"lod1_vertices\":" << res->lod1.vertex_count
        << ",\"lod2_vertices\":" << res->lod2.vertex_count
        << ",\"lod0_tris\":" << (res->lod0.index_count / 3)
        << ",\"lod1_tris\":" << (res->lod1.index_count / 3)
        << ",\"lod2_tris\":" << (res->lod2.index_count / 3)
        << ",\"degenerate_removed\":" << lod0.degenerate_removed
        << ",\"duplicate_faces_removed\":" << lod0.duplicate_faces_removed
        << ",\"non_manifold_edges\":" << lod0.non_manifold_edges
        << ",\"boundary_edges\":" << lod0.boundary_edges
        << ",\"loose_vertices\":" << lod0.loose_vertices
        << ",\"uv0_out_of_range\":" << lod0.uv0_out_of_range_vertices
        << ",\"uv0_present\":" << (lod0.has_uv0 ? "true" : "false")
        << ",\"collider_hulls\":" << res->collider_hull_count
        << ",\"collider_tris\":" << total_col_tris
        << ",\"collider_hint\":\"" << hint_str << "\""
        << ",\"collider_volume_ratio\":" << hull_volume_ratio
        << ",\"materials\":" << res->material_count
        << ",\"submeshes\":" << res->lod0.submesh_count
        << ",\"textures\":" << res->texture_count
        << ",\"lod1_sloppy_fallback\":" << (sloppy1 ? "true" : "false")
        << ",\"lod2_sloppy_fallback\":" << (sloppy2 ? "true" : "false")
        << ",\"old_pivot_offset\":" << length(pivot_shift)
        << ",\"scale_applied\":" << scale
        << "}";

    res->telemetry_json = alloc_cstr(oss.str());
    res->success = 1;
    return res;
}

} // extern "C"
