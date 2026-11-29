# Asset Health Score — Rubric

MeshSentry Pro v1.2 grades every prepared prefab from **0 to 100** and maps the score to a letter grade. The rubric is deterministic, explainable, and based on the preset budget you actually used. Every deduction is represented by an issue with a concrete fix.

The implementation lives in `unity/com.meshsentry.unity/Editor/MeshSentryHealth.cs` (`MeshSentryAssetHealth.Evaluate`).

## Category weights

| Key | Category | Weight |
|---|---|---:|
| `GeometryScore` | Triangle budget, vertex efficiency, UV0 | 30% |
| `LodScore` | LOD1/LOD2 reduction, monotonicity, sloppy fallback | 20% |
| `TextureScore` | Effective resolution, compressed VRAM, NPOT | 25% |
| `MaterialScore` | Unique material slots, duplicate material combos | 10% |
| `ColliderScore` | Collider presence, hull count, density, primitive fit | 10% |
| `HygieneScore` | Non-manifold edges, out-of-range UVs, loose vertices | 5% |

```text
Score = 0.30·Geometry + 0.20·LOD + 0.25·Textures
      + 0.10·Materials + 0.10·Collider + 0.05·Hygiene
```

Every category is clamped to `[0, 100]`, and the final score is rounded to the nearest integer. Empty meshes score `0` immediately with a critical issue.

## Grades

| Grade | Score |
|---|---:|
| **A+** | ≥ 95 |
| **A** | ≥ 90 |
| **A-** | ≥ 85 |
| **B+** | ≥ 80 |
| **B** | ≥ 75 |
| **B-** | ≥ 70 |
| **C+** | ≥ 60 |
| **C** | ≥ 50 |
| **D** | ≥ 40 |
| **F** | < 40 |

`IsShippingReady` is true when the score is **≥ 80** and there are **no critical issues**.

## Geometry (30%)

```text
ratio     = LOD0 triangles / budget.MaxTriangles
triScore  = 100 · clamp01(1 − (ratio − 0.75) / 2.25)
vpt       = LOD0 vertices / max(1, LOD0 triangles)
vertScore = 100 · clamp01(1 − max(0, vpt − 1.5) / 2.5)
Geometry  = 0.75·triScore + 0.25·vertScore
```

- You get full triangle credit up to **75% of budget**; the score reaches zero at **3× budget**.
- Vertex efficiency is forgiving up to **1.5 vertices per triangle** (normal for welded hard-surface geometry). Extremely split triangle soup approaches zero.
- If the asset has textures but **no UV0**, geometry is multiplied by `0.55` and a critical issue is raised.

## LOD (20%)

Assets below **250 LOD0 triangles** receive a fixed `LOD = 90`; LOD chains are not meaningful at that density.

```text
r1 = LOD1 tris / LOD0 tris        r2 = LOD2 tris / LOD0 tris
s1 = 100 · clamp01(1 − |r1 − target1| / (1.6·target1))
s2 = 100 · clamp01(1 − |r2 − target2| / (1.6·target2))
LOD = 0.55·s1 + 0.45·s2 − 8·[sloppy LOD1] − 8·[sloppy LOD2]
```

- Missing the target by **1.6× the target** drives that LOD's sub-score to zero.
- `LOD1 ≥ 0.98 × LOD0` is treated as a failed reduction and raises a critical issue.
- `LOD2 > LOD1 · 1.02` raises a warning.
- Each sloppy fallback costs 8 points and raises a warning.

## Textures (25%)

```text
dimScore  = 100                                   if maxDimension ≤ cap
          = 100 · clamp01(1 − (maxDimension/cap − 1)/3)

vramScore = 100                                   if estimatedVram ≤ budget
          = 100 · clamp01(1 − (estimatedVram/budget − 1)/3)

Texture   = 0.45·dimScore + 0.55·vramScore − 6·npotCount   (npot penalty ≤ 30)
```

- The effective dimension is the imported size **after the texture cap**, not the raw source size.
- VRAM uses block-compressed estimates (1 byte/px baseline) with a 1.333 mip-chain factor.
- NPOT textures cost 6 points each, capped at 30, and are reported as informational.

If an asset has no textures, the texture category is `100` (untextured assets are valid).

## Materials (10%)

```text
Material = 100
         − min(50, 15 · max(0, uniqueMaterials − budget.MaxMaterials))
         − min(30, 12 · duplicateMaterialCount)
```

- Duplicates are detected by `MeshSentryMaterialFactory` when consolidation is enabled; the key includes base color, emissive, metallic, roughness, alpha mode, cutoff, double-sided, glossiness mode, and all seven texture slots.
- Exceeding the material budget by 2× or more raises a **critical** issue.

## Collider (10%)

- No collider → `0` and a critical issue.
- More than 8 hulls → `−5` per extra hull, capped at `−35`.
- Collider triangle count ≥ 85% of LOD0 triangles (with more than one hull) → `−12`.
- A primitive auto-fit (`BoxCollider`/`SphereCollider`) floors the score at `96`.

## Topology / Hygiene (5%)

```text
edgeShare = nonManifoldEdges / (LOD0 triangles · 3)
Hygiene   = 100
          − min(55, 1100 · edgeShare)
          − min(20, 100 · uvOutOfRangeVertices / LOD0Vertices)
          − min(5,  20 · looseVertices / (LOD0Vertices + looseVertices))
```

- Auto-removed **duplicate faces** and **degenerate triangles** are reported as informational issues. They do not reduce the score because MeshSentry already fixed them.
- Non-manifold edges above **2% of triangle edges** are critical; below that they are warnings.
- UVs outside `[0,1]` may be intentional tiling; they are informational unless very widespread.

## Issues

Each issue has:

- **Category** — Geometry, LOD, Textures, Materials, Collider, Topology, Summary.
- **Severity** — `Info`, `Warning`, `Critical`.
- **Penalty** — used only for ordering the top-fix list, not for the score.
- **Fix** — the recommended action.

The window shows the top three non-informational issues; the report sidecar and batch report include the rest.

## Worked example

A GLB prop with:

- 12,000 tris against a 20,000 budget (ratio 0.60, full credit)
- 9,000 vertices (0.75 verts/tri, full credit)
- LOD1 50%, LOD2 25% (both exactly on target)
- 2 textures at 2K, 10 MB VRAM against 24 MB
- 2 materials, no duplicates
- 3 hulls, 400 collider tris
- no topology issues

Scores `Geometry 100`, `LOD 100`, `Textures 100`, `Materials 100`, `Collider 100`, `Hygiene 100` → **100 / A+**, shipping ready.

The same asset with 120k tris, no UVs, no collider, 12 materials, and 5,000 non-manifold edges:

- Geometry ≈ 6 (triangle score 0, vertex score 40, UV multiplier)
- LOD ≈ 0 (no reduction)
- Textures ≈ 18 (4K over 2K cap, 100 MB over 24 MB, NPOT)
- Materials ≈ 20 (8 over budget, 4 duplicates)
- Collider = 0
- Hygiene ≈ 84 (non-manifold and UV penalties)
- Weighted ≈ **12 / F**, with multiple critical issues.

## Limitations

- The score is a **heuristic**, not a renderer or physics simulation. It does not evaluate silhouette quality, texture content, animation, rigs, or shader cost.
- LOD scoring is intentionally skipped below 250 triangles.
- Texture VRAM is an estimate before a build. Platform-specific format overrides can change the final number; the profiler applies importer overrides where available.
- Budgets come from the selected preset. If you raise a budget manually, the same asset can score higher; that is intentional and visible in the sidecar settings.
- Skinned assets are skipped before scoring, because MeshSentry does not bake static LODs for rigged meshes.

## Improving a score

| Symptom | Practical fix |
|---|---|
| Low geometry score | Split the asset, lower source density, or choose a preset with a larger budget. |
| Low LOD score | Reduce ratios, repair non-manifold geometry, keep sloppy fallback for background assets. |
| Low texture score | Lower the texture cap, pack masks, enable compression/crunch, share atlases. |
| Low material score | Enable consolidation, atlas base-color maps, remove unused material slots. |
| Low collider score | Use primitive fit for boxy assets, lower hull count, avoid colliding with the full render mesh. |
| Low hygiene score | Remove interior faces, merge coincident vertices, fix Boolean seams, normalize UVs. |
