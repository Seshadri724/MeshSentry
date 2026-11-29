# MeshSentry Pro v1.2 — AI 3D Asset Sanitizer for Unity

**Drop a raw AI or marketplace 3D asset (`.glb`, `.gltf`, `.fbx`, `.obj`) into Unity → click once → get a scored, shipping-ready Prefab.**

MeshSentry Pro is a zero-dependency Unity Editor pipeline built on a compiled **C++17 native core** (`meshsentry_core`) that integrates **cgltf**, **ufbx**, **meshoptimizer**, **stb_image**, and **V-HACD v4.1**. It loads, welds, decimates, UV-corrects, scales, pivots, textures, colliders, and grades AI-generated geometry in one pass — then tells you exactly what still needs fixing.

Built for **Unity 2022.3 LTS and Unity 6** on **URP, HDRP, or Built-in**, with MSVC `/MT` static CRT on Windows so users never chase missing VCRedist DLLs.

---

## What's new in v1.2 "Studio"

| Upgrade | Why it matters |
|---|---|
| **Asset Health Score (0–100, A+ → F)** | Every prefab gets a deterministic, explainable grade across geometry, LODs, textures, materials, colliders, and topology — with prioritized fixes instead of a mystery number. |
| **Studio pipeline presets** | Prop, Hero, Environment, Foliage, and VR/Mobile presets encode sensible scale, crease, LOD, collider, and VRAM budgets. |
| **Headless CI pipeline** | `MeshSentryCLI.RunBatch` preps whole folders in `-batchmode`, writes JSON/CSV/Markdown reports, and fails builds on a minimum score. |
| **Material consolidation** | Visually identical materials are merged, cutting material slots and draw calls on AI assets that ship one material per primitive. |
| **Lightmap UV2 generation** | Optional `Unwrapping.GenerateSecondaryUVSet` on LOD0 before the prefab is saved. |
| **LOD cross-fade groups** | Modern `LODFadeMode.CrossFade` + `animateCrossFading` instead of hard popping. |
| **Real URP/HDRP material mapping** | Correct HDRP `_BaseColorMap` / `_NormalMap` / `_MaskMap` / `_EmissiveColorMap` and URP transparent blend state — not just Built-in property names. |
| **Self-contained Ready folders** | Loose sibling textures are copied into `Ready/<Asset>/Textures` and importer-capped, so prefabs ship without outside dependencies. |
| **Geometry QA telemetry** | Native core removes duplicate faces, reports non-manifold edges, boundary edges, loose vertices, degenerate triangles, and UV violations. |
| **Scene profiler fixes** | Per-row texture capping, linear-mask fix, Read/Write off, POT scaling, CSV export, and scene budget bars. |
| **Longest-prefix rulesets** | Deep path overrides can never be shadowed by a broad `Assets/` rule, with an inspector that validates and tests paths. |

---

## Feature matrix

### Native core (`native/`)
- **Real loaders** — `cgltf` for `.glb`/`.gltf` (embedded buffers, base64, external images), `ufbx` for `.fbx` (cm→m scaling, Unity left-handed axis conversion), and `OBJ + MTL`.
- **Unity space correctness** — right-handed → left-handed winding conversion, top-left glTF UV origin → Unity bottom-left, normals preserved.
- **Crease-aware welding** — quantized spatial welding for unindexed AI triangle soup, with hard-edge crease preservation and per-wedge normals.
- **`meshoptimizer` LOD chain** — per-submesh `meshopt_simplifyWithAttributes`, sloppy fallback, GPU vertex-cache and vertex-fetch optimization.
- **V-HACD v4.1** — PhysX-safe convex hulls (`≤ 255` tris/hull), plus automatic tight `BoxCollider` / `SphereCollider` detection.
- **Skinned-mesh guard** — detects cgltf `skins` / `JOINTS_0` and ufbx skin deformers and refuses destructive static baking.
- **Geometry cleanup** — duplicate-face removal and full topology telemetry, with no ABI break for existing callers.
- **Cross-platform build** — Windows `x86_64` DLL prebuilt in `Plugins/Windows/x86_64/`; macOS Universal and Linux targets defined in `ci/build-native-plugins.yml`.

### Unity Editor suite (`unity/com.meshsentry.unity/`)
- **Prep & Ship tab** — drag-and-drop a model or folder, pick a preset, prep every asset recursively, and review per-asset health cards.
- **Texture Lab tab** — PBR mask packing (URP Metallic/Smoothness, HDRP MaskMap, UE5 ORM) with box-filter downscaling, normal-map unit re-normalization, and preview.
- **Scene Profiler tab** — LOD0-aware, deduplicated scene tri/VRAM/material accounting with platform-aware compression estimates and one-click fixes.
- **Reports tab** — batch summary, grade distribution, and JSON/CSV/Markdown export.
- **Studio Ruleset** — watched staging folders, per-folder budgets, import guard, and longest-prefix resolution.
- **Headless CLI** — deterministic batch prep for build farms with exit codes and quality gates.

---

## Install

1. Copy `unity/com.meshsentry.unity` into either:
   - `Packages/com.meshsentry.unity` (recommended, read-only package workflow), or
   - `Assets/Packages/com.meshsentry.unity`.
2. Unity imports the Editor assembly and native plugin automatically.
3. Open **Tools → MeshSentry Pro → Asset-Prep Engine** (`Ctrl/Cmd + Shift + M`).

Requirements:
- Unity **2022.3 LTS** or **Unity 6**.
- Editor-only package (no runtime scripts, no player build impact).
- Windows x86_64 plugin is prebuilt. For macOS/Linux, run the CI workflow or build the native core locally (see below).

---

## 60-second quick start

1. Put raw assets in `Assets/Incoming_AI/` (or any folder).
2. Open **Tools → MeshSentry Pro → Asset-Prep Engine**.
3. Drag the model or folder onto the drop zone.
4. Pick **Prop**, **Hero**, **Environment**, **Foliage**, or **VR / Mobile**.
5. Click **AUTO-PREP → SHIPPING PREFAB**.
6. Review the grade card. Click **Ping** to select the prefab, **Report** to open its sidecar JSON.

Output:

```text
Assets/Incoming_AI/Ready/Crate_01/
  Crate_01_LOD0.asset
  Crate_01_LOD1.asset
  Crate_01_LOD2.asset
  Crate_01_Shipping.prefab      ← LODGroup + colliders + materials
  Crate_01_Report.json          ← score, issues, settings, native telemetry
  Materials/
  Textures/
  Colliders/                    ← when V-HACD returns multiple hulls
```

The prefab root contains a `LODGroup` with cross-fade enabled, three LOD renderers, and either a primitive collider, a single convex `MeshCollider`, or child convex hull colliders.

---

## Presets

| Preset | Scale | LOD1 / LOD2 | Crease | Hulls | Texture cap | Tri budget | VRAM budget |
|---|---:|---:|---:|---:|---:|---:|---:|
| **Prop** | 1.5 m | 50 / 25 % | 40° | 8 | 2048 | 20k | 24 MB |
| **Hero** | 2.0 m | 65 / 35 % | 35° | 12 | 4096 | 80k | 48 MB |
| **Environment** | 3.0 m | 50 / 18 % | 45° | 8 | 2048 | 35k | 32 MB |
| **Foliage** | 2.5 m | 45 / 15 % | 55° | 4 | 2048 | 12k | 24 MB |
| **VR / Mobile** | 1.2 m | 45 / 18 % | 45° | 6 | 1024 | 8k | 12 MB |

Presets are starting points; every value remains editable, and the health score grades against the preset budget you actually used.

---

## Asset Health Score

Each asset is graded on six weighted categories:

| Category | Weight | What it checks |
|---|---:|---|
| Geometry | 30% | Triangle budget, vertex-per-triangle bloat, UV0 presence |
| LOD | 20% | LOD1/LOD2 reduction vs target, monotonicity, sloppy fallback |
| Textures | 25% | Effective resolution cap, compressed VRAM budget, NPOT |
| Materials | 10% | Material slot budget, duplicate material combinations |
| Collider | 10% | Hull presence, hull count, collider density, primitive fit |
| Topology | 5% | Non-manifold edges, out-of-range UVs, loose vertices, auto-cleanup |

Grades: **A+ ≥ 95 · A ≥ 90 · A- ≥ 85 · B+ ≥ 80 · B ≥ 75 · B- ≥ 70 · C+ ≥ 60 · C ≥ 50 · D ≥ 40 · F < 40**.

Full rubric: [`docs/HEALTH_SCORE.md`](docs/HEALTH_SCORE.md).

---

## Headless CI

```bash
Unity -batchmode -quit -projectPath . \
  -executeMethod MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch \
  -meshsentryInput Assets/Incoming_AI \
  -meshsentryPreset prop \
  -meshsentryReport Logs/MeshSentry/ai_batch.json \
  -meshsentryMinScore 80
```

Exit codes: `0` success · `1` asset failures · `2` usage/input error · `3` quality gate failed.

Each run writes `.json`, `.csv`, and `.md` siblings. Full argument reference and a GitHub Actions example: [`docs/CI_AUTOMATION.md`](docs/CI_AUTOMATION.md).

---

## Texture Lab

- Reads PNG/JPG natively through Unity and TGA/BMP/PSD/GIF through native `stb_image`.
- Area-averaged box downscale preserves normal-map detail better than bilinear.
- Normal-map downscale decodes each texel to a vector, averages, re-normalizes, and clamps `z > 0`.
- Packs:
  - **URP** `_MetallicGlossMap`: `R = Metallic`, `A = Smoothness`
  - **HDRP** `_MaskMap`: `R = Metallic`, `G = AO`, `A = Smoothness`
  - **UE5 ORM**: `R = AO`, `G = Roughness`, `B = Metallic`

---

## Scene Profiler

- Deduplicates meshes, materials, and textures by instance ID.
- Excludes LOD1..LODN renderers inside `LODGroup`s so prefabs are not double-counted.
- Estimates compressed VRAM using the active build target, per-platform `TextureImporter` overrides, alpha/normal detection, and mip chains.
- Budget bars come from the Studio Ruleset.
- Per-row fixes: cap 1K/2K, force linear masks, disable Read/Write, POT import scaling, select textures.
- Export a `scene_profile.csv` for producers.

---

## Studio Ruleset

Create via **Tools → MeshSentry Pro → Studio Ruleset**.

- Watched staging folders gate the import guard; all other assets import untouched.
- Path overrides use **longest-prefix matching**, so `Assets/Incoming_AI/Heroes/` always beats `Assets/Incoming_AI/`.
- The inspector validates prefixes, duplicate rules, ratio ordering, and shows the effective profile for any test path.
- Scene budgets feed the profiler's triangle, VRAM, and material-slot bars.

---

## Native core build

```bash
cmake -S native -B native/build -DCMAKE_BUILD_TYPE=Release
cmake --build native/build --config Release
ctest --test-dir native/build -C Release --output-on-failure
```

Windows build uses MSVC `/MT` static CRT. CI builds Windows/macOS/Linux and an ASan+UBSan gate.

## Verification status

- Native C++17 suite passes: OBJ soup, hard-edge cube, real GLB (2 materials + embedded PNG), real FBX + V-HACD, skinned guards, TGA decode, and geometry QA telemetry.
- Windows plugin DLL in `Plugins/Windows/x86_64/` is the matching Release build.
- Unity EditMode tests cover native loading, OBJ processing, rulesets, VRAM math, telemetry parsing, health rubric, report escaping, and preset coherence.

## Project layout

```text
native/
  include/meshsentry_capi.h      C ABI
  src/meshsentry_core.cpp        loaders, welding, LODs, V-HACD, telemetry
  tests/native_tests.cpp         native verification suite
  third_party/                   cgltf, ufbx, meshoptimizer, stb, V-HACD
unity/com.meshsentry.unity/
  Editor/                        prep service, materials, health, reports, CLI, window
  Plugins/Windows/x86_64/        meshsentry_core.dll
  Tests/Editor/                  Unity EditMode tests
docs/                            user guide, CI, health rubric
ci/                              native plugin build workflow
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| `DllNotFoundException: meshsentry_core` | Confirm the DLL is under `Plugins/Windows/x86_64/` and matches the Editor platform. |
| Skinned asset skipped | Intentional. MeshSentry refuses destructive static baking on rigged meshes. |
| LOD1 equals LOD0 | Check non-manifold geometry, raise the LOD1 ratio, or keep sloppy fallback enabled. |
| Purple materials | The pipeline shader was not found; open the Report sidecar to see `ShaderName`, or install URP/HDRP. |
| Prefab references textures outside `Ready/` | Delete the old `Ready/` folder and re-prep; v1.2 copies loose textures inward. |
| CLI writes nothing | The input must live under `Assets/`; external absolute paths are rejected by design. |

## Third-party

`cgltf` (MIT), `ufbx` (MIT), `meshoptimizer` (MIT), `stb_image` / `stb_image_write` (public domain), `V-HACD` (BSD-3-Clause). See [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).

---

**MeshSentry Pro v1.2** — stop importing. start shipping.
