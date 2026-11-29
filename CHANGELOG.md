# Changelog

All notable changes to MeshSentry Pro are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses semantic versioning.

## [1.2.0] — 2026-11-29 — "Studio"

### Added
- **Asset Health Score**: deterministic 0–100 rubric across geometry (30%), LODs (20%), textures (25%), materials (10%), colliders (10%), and topology (5%), with letter grades A+ through F, per-category sub-scores, prioritized issues, and "fix" guidance.
- **Pipeline presets**: Prop, Hero, Environment, Foliage, and VR/Mobile, each with scale, crease, LOD ratios, collider settings, texture cap, triangle budget, and VRAM budget.
- **Headless CLI**: `MeshSentryCLI.RunBatch` for `-batchmode` prep with input/preset/report arguments, per-asset logging, JSON/CSV/Markdown output, exit codes, and a `-meshsentryMinScore` quality gate.
- **Batch reports**: reusable `MeshSentryBatchReport` with totals, grade distribution, escaping-safe JSON/CSV, Markdown summary, and sibling file export.
- **Per-asset sidecar reports**: `Ready/<Asset>/<Asset>_Report.json` containing score, category scores, issues, settings, and raw native telemetry.
- **Material consolidation**: merges visually identical material parameter/texture combinations and reports duplicate count.
- **Lightmap UV2 generation**: optional `Unwrapping.GenerateSecondaryUVSet` on LOD0 before asset creation.
- **LOD cross-fade**: `LODFadeMode.CrossFade` + `animateCrossFading` on generated `LODGroup`s.
- **Self-contained Ready folders**: loose sibling textures are copied, capped, and imported inside `Ready/<Asset>/Textures`.
- **Texture importer policy**: extracted PNGs are imported non-readable, mip-mapped, POT-aligned, normal-map typed, and capped in one place.
- **URP/HDRP-correct material setup**: HDRP `_BaseColorMap`, `_NormalMap`, `_MaskMap`, `_EmissiveColorMap`, `_SurfaceType`, `_AlphaCutoffEnable`; URP transparent blend keywords and render queue; Built-in `_Mode` / `_ALPHABLEND_ON` handling.
- **Profiler upgrades**: scene budget cards and bars, unique-material tracking, sort modes, selection-only mode, CSV export, per-row texture fixes (cap 1K/2K, linear masks, Read/Write off, POT scaling), and "Cap All > 2K".
- **Reports tab**: session batch summary, grade distribution, prefab ping, and JSON/CSV/MD export.
- **Ruleset upgrades**: scene triangle/VRAM/material budgets, per-profile material/VRAM/LOD/lightmap settings, sprite import mode, validation, longest-prefix resolution, prefix normalization, and a path-resolution tester.
- **Preflight inspection**: native `ms_inspect_mesh_json` exposed through the bridge, including skinned-mesh warning.
- **Geometry QA telemetry**: duplicate-face removal, non-manifold edge count, boundary edge count, loose vertices, UV out-of-range vertices, source triangle count, per-LOD vertex counts, collider volume ratio.
- **Native test**: duplicate-face QA telemetry coverage.
- Documentation: user guide, CI automation guide, health-score rubric, third-party notices, changelog, and `.gitignore`.

### Changed
- Native core version is now `1.2.0-pro-cpp17-meshopt-vhacd`; CMake project version is `1.2.0`.
- The Unity package version is now `1.2.0`.
- Materials are written to deterministic paths (`<Base>_Mat_<Index>_<Name>.mat`) so re-prepping replaces instead of accumulating assets.
- Generated meshes, materials, colliders, and sidecars replace their previous versions idempotently.
- The prep pipeline is centralized in `MeshSentryPrepService`; both the window and the CLI call the same code path.
- `MeshSentryRuleset.ResolveProfile` now resolves by longest matching prefix instead of first match.
- `ModelImporter` staging guard now also sets readable-off, secondary UV (opt-in), material-slot warnings, and skinned-mesh notices.
- `TextureImporter` staging guard now handles sprite profiles, alpha transparency, and explicit NPOT policy.
- README rewritten for v1.2 and now documents the CLI, presets, health score, and troubleshooting.

### Fixed
- HDRP materials previously used Built-in property names for normal and emission maps, producing wrong or missing textures.
- URP transparent materials now configure blend state and keywords instead of only setting the render queue.
- Loose texture fallback previously referenced source assets outside the Ready folder; those textures are now copied and capped inward.
- Collider volume ratio no longer reports absurd values for flat/zero-volume assets.
- Re-running prep no longer creates a new uniquely named material asset every time.
- Duplicate triangles in AI exports are removed instead of being baked into LOD0.
- Ruleset path overrides can no longer be shadowed by shorter prefixes.

## [1.1.0] — 2026-11-28

### Added
- Real `cgltf`, `ufbx`, and OBJ+MTL loaders with Unity coordinate/UV conversion.
- Crease-aware welding and `meshoptimizer` attribute-aware LOD generation with sloppy fallback.
- V-HACD v4.1 multi-hull convex decomposition and primitive auto-fit hints.
- Skinned-mesh guard for cgltf and ufbx.
- Embedded texture extraction, PBR material descriptions, and PNG normalization.
- Unity Editor suite: 1-click/batch prep, PBR texture and mask-map utility, LOD0-aware scene VRAM profiler.
- Studio import guard ruleset with watched staging folders.

## [1.0.0] — 2026-11-28

- Initial production skeleton: native C ABI, Windows plugin, Unity Editor package, CI build workflow.
