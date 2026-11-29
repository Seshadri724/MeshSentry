# MeshSentry Pro v1.2 — User Guide

This guide covers the Unity Editor workflow. For headless builds see [CI_AUTOMATION.md](CI_AUTOMATION.md); for the scoring math see [HEALTH_SCORE.md](HEALTH_SCORE.md).

## Opening the tool

- **Tools → MeshSentry Pro → Asset-Prep Engine** (`Ctrl/Cmd + Shift + M`)
- **Tools → MeshSentry Pro → Prep Selected Model(s)**
- **Tools → MeshSentry Pro → Profile Active Scene**
- **Tools → MeshSentry Pro → Studio Ruleset**

The window has four tabs: **Prep & Ship**, **Texture Lab**, **Scene Profiler**, and **Reports**.

---

## 1. Prep & Ship

### Choose an asset

Drag a `.glb`, `.gltf`, `.fbx`, `.obj`, or any folder onto the drop zone, or use the **Selection** object field. A folder is scanned recursively; anything under a `Ready/` folder is skipped, so re-running never re-imports its own output.

### Pick a preset

Presets are complete settings bundles, not just LOD percentages:

| Preset | Best for | Notable choices |
|---|---|---|
| **Prop** | Crates, tools, pickups | 1.5 m, 40° crease, 50/25 LODs, 8 hulls, 2K |
| **Hero** | Weapons, hero props, character-scale props | 2 m, 35° crease, 65/35 LODs, 12 hulls, 4K |
| **Environment** | Modular walls, floors, set dressing | 3 m, 45° crease, 50/18 LODs, tiling-friendly 2K |
| **Foliage** | Cutout leaves, bushes, grass | 2.5 m, 55° crease, aggressive 45/15 LODs, 4 hulls |
| **VR / Mobile** | Quest, mobile, lightweight XR | 1.2 m, 45°, 45/18 LODs, 6 hulls, 1K, 12 MB |

Selecting a preset overwrites the numeric settings with that preset's values. You can then edit anything; the health score grades against the preset budget, not against hidden defaults.

### Settings

| Setting | What it does |
|---|---|
| **Target Max Dimension (m)** | Rescales the asset so its largest bounding-box axis equals this value. Real-world scale makes physics, lighting, and level layout predictable. |
| **Pivot** | `Preserve`, `BottomCenter` (feet on the ground), or `GeometricCenter`. The pivot is applied to vertices, not the transform, so the prefab is clean at identity. |
| **Hard-Edge Crease** | Crease angle used when the source has no normals. Normals are averaged only across faces within the angle, preserving 90° box edges. |
| **Collider** | `V-HACD Convex Hulls` or `Single Convex Hull`. |
| **V-HACD Hulls** | Requested maximum hull count (clamped 1–32). The native core caps each hull at 32 vertices, well under PhysX's 255-triangle convex limit. |
| **LOD1 / LOD2 Ratio** | Target triangle ratios relative to LOD0. The native core simplifies each material group independently and can fall back to `meshopt_simplifySloppy`. |
| **Texture Cap** | Importer max size for extracted and copied textures (512–4096). Also caps generated mask maps. |
| **Lightmap UV2** | Runs `Unwrapping.GenerateSecondaryUVSet` on LOD0 before saving the mesh asset. |
| **Consolidate Materials** | Reuses one material asset for identical parameter/texture combinations. Reduces unique material slots and draw calls. |
| **Primitive Fit** | When the collider fits a box or sphere tightly, emits `BoxCollider` / `SphereCollider` instead of a convex mesh. |
| **Sloppy Fallback** | Allows `meshopt_simplifySloppy` when strict simplification cannot reach the target. Faster, but can distort silhouettes. |

### Run

Click **AUTO-PREP → SHIPPING PREFAB**. A cancelable progress bar tracks each asset. Every result produces:

- a **grade card** with score, category bars, and the top three fixes;
- a prefab path (**Ping**);
- a sidecar report (**Report**);
- a line in the **Run Log**.

The batch also writes `Logs/MeshSentry/batch_<timestamp>.json/.csv/.md` and fills the **Reports** tab.

### What is written

```text
<source folder>/Ready/<Asset>/
  <Asset>_LOD0.asset
  <Asset>_LOD1.asset
  <Asset>_LOD2.asset
  <Asset>_Shipping.prefab
  <Asset>_Report.json
  Materials/
    <Asset>_Mat_0_<Name>.mat
  Textures/
    <Asset>_0_<Name>.png
    <Asset>_Mat_0_<Name>_MetallicSmoothness.png
  Colliders/                  # only when V-HACD returns multiple hulls
    <Asset>_Hull_0.asset
```

The prefab root has a `LODGroup` (cross-fade enabled) and colliders. Renderers are children named `<Asset>_LOD0..2` with shared materials per submesh.

### Re-running

Prep is idempotent:

- Mesh, material, collider, and prefab paths are deterministic.
- Existing assets at those paths are replaced.
- Texture PNGs are overwritten and re-imported.
- The sidecar report is refreshed.

Delete the `Ready/<Asset>` folder if you want a completely clean regeneration (for example after changing material names).

### Preflight

**Inspect** loads the asset through `ms_inspect_mesh_json` without processing:

```text
Preflight: GLB · 12,480 tris · 9,120 welded verts · 64 degenerate removed · UV0 yes · max 1.84 m
```

Skinned assets are called out explicitly. Prep will skip them rather than bake away rig data.

---

## 2. Texture Lab

Use this tab independently of prep, or to fix maps before a second pass.

### Pack a PBR map

1. Set **Asset Base Name** (used in the output file name).
2. Choose **Channel Layout**.
3. Choose **Output Resolution** (512–4096).
4. Toggle **Invert Roughness → Smoothness** if your source roughness map should become smoothness.
5. Assign Metallic, AO, and/or Roughness textures.
6. Click **Pack PBR Map**.

Layouts:

| Layout | R | G | B | A |
|---|---|---|---|---|
| **URP Metallic/Smoothness** | Metallic | — | — | Smoothness |
| **HDRP MaskMap** | Metallic | AO | — | Smoothness |
| **UE5 ORM** | AO | Roughness | Metallic | 255 |

Output is written to `Assets/Ready/<Name>_<Suffix>.png`, imported with sRGB off, mips on, and max size set to the chosen resolution.

### Downscale a normal map

1. Assign **Source Normal Map**.
2. Choose a lower output resolution.
3. Click **Box-Downscale + Re-Normalize**.

Each source texel is decoded to a vector, averaged over the destination footprint, re-normalized to unit length, and clamped to `z > 0`. This avoids the classic "washed out / inverted" normal maps produced by naive image resizing.

### Supported inputs

Unity decodes PNG/JPG directly. TGA, BMP, PSD, GIF, and HDR are decoded by native `stb_image` through `MeshSentryNativeBridge.DecodeImageRgbaViaNative`.

---

## 3. Scene Profiler

### What it counts

- **Unique triangles** per mesh instance ID (instanced meshes count once).
- **Unique textures** per instance ID.
- **Unique materials** across all renderers.
- **Compressed VRAM** using the active build target, importer platform overrides, alpha presence, normal-map detection, and mip chain overhead.
- **LOD0 only**: renderers at LOD1..LODN inside a `LODGroup` are skipped, so a prefab is not counted three times.

### Workflow

1. Open your scene (or select objects and enable **Selection only**).
2. Click **Profile Active Scene**.
3. Read the three budget cards and bars against the Studio Ruleset.
4. Sort by Triangles, VRAM, or Name.
5. Fix offenders with **Cap 1K**, **Cap All > 2K**, or the **Fix ▾** menu.

### Fix menu

| Action | Effect |
|---|---|
| Cap textures to 1024 / 2048 | Sets `TextureImporter.maxTextureSize` and reimports. |
| Make masks linear (sRGB off) | Disables sRGB on all textures used by the renderer. Useful for metallic/roughness/AO/mask maps. |
| Disable Read/Write | Sets `TextureImporter.isReadable = false` and reimports. |
| Force POT import scaling | Sets `npotScale = ToNearest`. |
| Select textures in Project | Multi-selects every texture used by the row. |

**Export CSV** writes `Logs/MeshSentry/scene_profile.csv` with object name, type, triangles, slots, unique materials, texture count, and VRAM.

> The profiler estimates compressed memory before a build. Final numbers can differ when a platform overrides format or crunches textures; the estimate follows the same importer settings Unity uses.

---

## 4. Reports

The Reports tab shows the most recent batch in this session:

- **Summary** — asset counts, average score and grade, unique triangles, texture VRAM, time.
- **Grade distribution** — colored pills for A+ through F.
- **Per-asset rows** — status, score, triangles, VRAM, prefab ping.
- **Export JSON / CSV / MD** — writes three sibling files at the chosen path.

A per-asset sidecar is also written next to every prefab. It contains the score, category scores, settings, issues, and the raw native telemetry JSON, which makes it suitable for build notes or asset audits.

---

## 5. Studio Ruleset

Create it once per project: **Tools → MeshSentry Pro → Studio Ruleset**.

### Watched staging folders

The import guard only touches assets under these prefixes. Typical setup:

```text
Assets/Incoming_AI/
Assets/Outsourced/
```

Everything else imports exactly as before.

### Path overrides

Each override has a folder prefix and a budget profile. Resolution uses the **longest matching prefix**:

| Prefix | Profile |
|---|---|
| `Assets/` | Default |
| `Assets/Incoming_AI/` | Props |
| `Assets/Incoming_AI/Heroes/` | Hero Characters |
| `Assets/UI/` | UI & Sprites |

`Assets/Incoming_AI/Heroes/Knight.fbx` → **Hero Characters**, regardless of list order.

### Import guard behavior

For watched textures:

- normal maps become `TextureImporterType.NormalMap`, sRGB off;
- mask/roughness/metallic/AO/specular maps become linear;
- sprite profiles set `TextureImporterType.Sprite` and 100 pixels per unit;
- NPOT policy follows `requirePowerOfTwo`;
- mipmaps follow `requireMipmaps`;
- max size is clamped to the profile resolution;
- albedo maps get `alphaIsTransparency` when the profile allows alpha.

For watched models:

- cameras, lights, and visibility off;
- Read/Write off;
- mesh optimization on;
- medium mesh compression when the importer had compression off;
- optional secondary UV generation;
- one warning if the triangle budget or material-slot budget is exceeded;
- a notice if the asset is rigged.

### Validation

The inspector checks for empty/invalid prefixes, duplicate prefixes, LOD ratio ordering, and non-positive scene budgets. Use **Normalize Folder Prefixes** to add missing trailing slashes and **Sort Longest Prefix First** for readability.

---

## 6. Troubleshooting

### The DLL will not load

```text
DllNotFoundException: meshsentry_core
```

- Confirm `Plugins/Windows/x86_64/meshsentry_core.dll` exists.
- Confirm the DLL is the Release build from this repository.
- Close and reopen Unity after replacing the DLL.
- macOS/Linux need a separately built plugin (`cmake --build`), because only the Windows binary is checked in.

### Asset skipped as skinned

Working as intended. MeshSentry will not statically bake or unweighted-decimate rigged meshes. Use Unity's own import pipeline for rigged characters, or prepare a static pose export.

### LOD1 did not reduce

Common causes:

- Non-manifold edges or interior faces block collapses.
- Very small submeshes (fewer than 12 indices) are passed through unchanged.
- The asset is under 250 triangles, where LODs are intentionally not graded.

Fix the topology, raise the LOD1 ratio, or enable sloppy fallback.

### Texture cap did not change the asset

The cap applies to textures generated by prep and to loose sibling textures copied into `Ready/`. Existing project textures referenced directly through `SourcePath` are not modified. Use the Scene Profiler's **Cap** actions for those.

### Materials are magenta

The active render pipeline's shader was not found. Confirm URP/HDRP is installed and active, then re-prep. The sidecar report records the shader name that was resolved.

### Re-prep left orphan assets

Prep replaces deterministic paths but does not delete unknown files. Delete `Ready/<Asset>` and prep again if you removed materials or changed the asset name.

### CLI exits with code 2

The input path is missing or is outside `Assets/`. Move the folder into the project, or pass a project-relative path such as `Assets/Incoming_AI`.

### CLI exits with code 3

The quality gate (`-meshsentryMinScore`) was not met. The log lists the lowest-scoring assets; open their sidecar reports for the prioritized fixes.

---

## 7. Recommended production flow

1. Drop raw assets into `Assets/Incoming_AI/<Category>/`.
2. Let the import guard normalize texture settings on staging.
3. Prep the folder with the matching preset.
4. Review grade cards; fix anything below B+ or with critical issues.
5. Run the Scene Profiler after assembling a test scene; cap textures and disable Read/Write where possible.
6. Gate the build with the CLI and a minimum score.
7. Archive the batch JSON/CSV/Markdown with the build for traceability.
