# Headless CI Automation

MeshSentry Pro can prep, score, and report entire folders without opening the Editor UI. This is the recommended path for build farms, nightly asset sweeps, and pull-request quality gates.

## Entry point

```text
MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch
```

It is a static method intended for Unity's `-executeMethod`. It uses the exact same `MeshSentryPrepService` pipeline as the window, so a CI asset and an artist asset are identical.

## Minimal invocation

```bash
Unity \
  -batchmode -quit \
  -projectPath /path/to/Project \
  -executeMethod MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch \
  -meshsentryInput Assets/Incoming_AI \
  -logFile Logs/meshsentry_unity.log
```

On Windows:

```powershell
& "C:\Program Files\Unity\Hub\Editor\2022.3.XXf1\Editor\Unity.exe" `
  -batchmode -quit `
  -projectPath "C:\Work\Game" `
  -executeMethod MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch `
  -meshsentryInput Assets/Incoming_AI `
  -meshsentryPreset prop `
  -meshsentryReport Logs/MeshSentry/ai_batch.json `
  -meshsentryMinScore 80 `
  -logFile Logs/meshsentry_unity.log
```

> The project must already be activated and licensed for batch mode. MeshSentry does not manage Unity licensing.

## Arguments

All arguments are optional except `-meshsentryInput`. Boolean flags take no value.

| Argument | Type | Default | Description |
|---|---|---|---|
| `-meshsentryInput` | path | — | **Required.** Project-relative model file or folder under `Assets/`. Folders are scanned recursively; `Ready/` is skipped. |
| `-meshsentryPreset` | id | `prop` | `prop`, `hero`, `environment`, `foliage`, or `mobile`. |
| `-meshsentryReport` | path | `Logs/MeshSentry/batch_<timestamp>.json` | Base path for reports. A `.json`, `.csv`, and `.md` are written with the same stem. |
| `-meshsentryMinScore` | int | `-1` (off) | Fails with exit code `3` if any successful asset scores below this value. |
| `-meshsentryMeters` | float | preset | Overrides target max dimension in meters. |
| `-meshsentryTextureCap` | int | preset | Overrides texture importer cap: 512, 1024, 2048, 4096. |
| `-meshsentryMaxHulls` | int | preset | Overrides V-HACD max hull count (1–32; the UI slider caps at 16). |
| `-meshsentryLod1` | float | preset | Overrides LOD1 ratio (0.05–0.99). |
| `-meshsentryLod2` | float | preset | Overrides LOD2 ratio (0.03–0.99). |
| `-meshsentryNoUv2` | flag | off | Disables lightmap UV2 generation. |
| `-meshsentryNoConsolidate` | flag | off | Disables material consolidation. |

Arguments can be written as `-name value` or `-name=value`.

Examples:

```bash
# Hero pass, 4K cap, no lightmap UVs, gate at B-
-meshsentryPreset hero -meshsentryTextureCap 4096 -meshsentryNoUv2 -meshsentryMinScore 80

# Mobile sweep with a 1K cap and only 4 hulls
-meshsentryPreset mobile -meshsentryTextureCap 1024 -meshsentryMaxHulls 4

# Explicit LOD chain
-meshsentryLod1 0.5 -meshsentryLod2 0.2
```

## Exit codes

| Code | Meaning |
|---:|---|
| `0` | All discovered assets succeeded and the score gate (if any) passed. |
| `1` | At least one asset failed to process. Skipped skinned assets do **not** count as failures. |
| `2` | Usage or input error: missing input, input outside `Assets/`, no supported models, or report path invalid. |
| `3` | Quality gate failed: one or more assets scored below `-meshsentryMinScore`. |

The process also writes a clear `[MeshSentry]` block to the Unity log, including the summary line and the three lowest-scoring assets.

## What is written

For a report path `Logs/MeshSentry/ai_batch.json`:

```text
Logs/MeshSentry/ai_batch.json     machine-readable report
Logs/MeshSentry/ai_batch.csv      spreadsheet row per asset
Logs/MeshSentry/ai_batch.md       human summary with totals and top fixes
```

For each asset:

```text
Assets/Incoming_AI/Ready/<Asset>/
  <Asset>_LOD0.asset
  <Asset>_LOD1.asset
  <Asset>_LOD2.asset
  <Asset>_Shipping.prefab
  <Asset>_Report.json
  Materials/
  Textures/
  Colliders/          # multi-hull only
```

Reports are written even when some assets fail, so the artifact is always available for diagnosis.

## JSON schema

The report is deliberately flat and stable:

```json
{
  "tool": "MeshSentry Pro",
  "version": "1.2.0",
  "generatedUtc": "2026-11-29T07:05:00Z",
  "unityVersion": "2022.3.62f1",
  "renderPipeline": "UniversalRenderPipelineAsset",
  "preset": "prop",
  "nativeCore": "1.2.0-pro-cpp17-meshopt-vhacd",
  "input": "Assets/Incoming_AI",
  "totals": {
    "assets": 12,
    "succeeded": 11,
    "skipped": 1,
    "failed": 0,
    "averageScore": 87.3,
    "averageGrade": "A-",
    "triangles": 184320,
    "textureVramMb": 212.4,
    "seconds": 41.2
  },
  "assets": [
    {
      "name": "Crate_01",
      "status": "OK",
      "score": 93,
      "grade": "A",
      "format": "GLB",
      "sourcePath": "Assets/Incoming_AI/Props/Crate_01.glb",
      "prefabPath": "Assets/Incoming_AI/Props/Ready/Crate_01/Crate_01_Shipping.prefab",
      "triangles": 4820,
      "lod1Triangles": 2410,
      "lod2Triangles": 1205,
      "vertices": 3610,
      "materials": 2,
      "textures": 3,
      "colliderHulls": 4,
      "textureVramMb": 18.25,
      "duplicateFacesRemoved": 0,
      "nonManifoldEdges": 0,
      "degenerateRemoved": 12,
      "seconds": 2.8,
      "health": "A 93/100 Shipping ready",
      "message": "",
      "topIssues": ["LOD2 is heavier than requested: Enable sloppy fallback or reduce the LOD2 ratio slider."],
      "telemetry": { "format": "GLB", "lod0_tris": 4820, "...": "..." }
    }
  ]
}
```

`telemetry` is the raw native object and may gain fields in future releases; treat unknown fields as optional.

## GitHub Actions example

```yaml
name: Asset quality gate

on:
  pull_request:
    paths:
      - 'Assets/Incoming_AI/**'
      - 'unity/**'
      - 'native/**'

jobs:
  meshsentry:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          lfs: true

      - name: Cache Library
        uses: actions/cache@v4
        with:
          path: Library
          key: library-${{ hashFiles('Packages/packages-lock.json', 'ProjectSettings/ProjectVersion.txt') }}

      - name: Prep and score AI assets
        uses: game-ci/unity-builder@v4
        env:
          UNITY_LICENSE: ${{ secrets.UNITY_LICENSE }}
        with:
          projectPath: .
          targetPlatform: StandaloneLinux64
          customParameters: >-
            -executeMethod MeshSentry.Unity.Editor.MeshSentryCLI.RunBatch
            -meshsentryInput Assets/Incoming_AI
            -meshsentryPreset prop
            -meshsentryReport Logs/MeshSentry/pr_batch.json
            -meshsentryMinScore 80

      - name: Upload reports
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: meshsentry-reports
          path: |
            Logs/MeshSentry/*.json
            Logs/MeshSentry/*.csv
            Logs/MeshSentry/*.md
```

Notes for `game-ci` users:

- The `customParameters` block is passed to Unity after the standard arguments, so `-batchmode -quit` is already handled by the action.
- If your action version does not expose `customParameters`, wrap the Unity call in a custom script step instead.
- The native plugin must exist for the runner platform. The repository includes Windows only; build macOS/Linux plugins with `ci/build-native-plugins.yml` and commit or cache them.

## Quality-gate strategy

Recommended thresholds by asset class:

| Class | Minimum | Rationale |
|---|---:|---|
| Props | 80 (B+) | Anything lower usually has a texture or LOD problem. |
| Hero props | 85 (A-) | Hero assets get more budget; they should still hit the chain. |
| Environment | 80 (B+) | Many modules, so one bad asset compounds. |
| Foliage | 75 (B) | Alpha and aggressive LODs make perfection unrealistic. |
| VR / Mobile | 85 (A-) | Memory and triangle budgets are unforgiving. |

Start at `75` while onboarding an asset pack, then raise to `80` once the obvious offenders are fixed. Use `status == "SKIPPED"` for rigged assets intentionally excluded from static prep.

## Common CI failures

| Symptom | Cause | Fix |
|---|---|---|
| Exit `2`, "input must live inside Assets" | Absolute path outside the Unity project | Move or copy sources under `Assets/`, or use a project-relative path. |
| Exit `2`, "no supported models" | Wrong folder, or files are `.blend`/`.usd` | Export to glTF/FBX/OBJ first. |
| `DllNotFoundException` | Native plugin missing for the runner OS | Build/copy the platform plugin before the Unity step. |
| All assets skipped | Pack contains only rigged characters | Expected: static baking is blocked. Use a static export or a different pipeline. |
| Report path empty | `-meshsentryReport` was passed with no value | Provide a path, or omit it to use the default. |
| Process hangs | Unity is waiting for license activation | Activate the runner; MeshSentry never prompts. |

## Determinism

Prep output is deterministic for the same input, preset, settings, native core, and Unity version:

- meshes are simplified by `meshoptimizer` with fixed options;
- V-HACD parameters are fixed by settings;
- asset paths are derived from the source path and name;
- material order follows submesh/material order from the loader.

The only normal variance is floating-point differences across platforms and Unity importer versions. Use the JSON report as the build record rather than binary-comparing prefabs.
