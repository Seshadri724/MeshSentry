using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// MeshSentry Pro studio window: one-click prep, texture lab, LOD0-aware scene profiler and
    /// batch reports - all driven by the same pipeline the headless CLI uses.
    /// </summary>
    public class MeshSentryWindow : EditorWindow
    {
        private const string WindowTitle = "MeshSentry Pro";
        private static readonly string[] Tabs = { "Prep & Ship", "Texture Lab", "Scene Profiler", "Reports" };

        private static readonly Color Accent = new Color(0.29f, 0.78f, 0.95f);
        private static readonly Color Good = new Color(0.36f, 0.85f, 0.55f);
        private static readonly Color Warn = new Color(0.98f, 0.75f, 0.30f);
        private static readonly Color Bad = new Color(0.95f, 0.36f, 0.36f);
        private static readonly Color Panel = new Color(0.14f, 0.16f, 0.20f);
        private static readonly Color Subtle = new Color(0.62f, 0.68f, 0.74f);
        private static readonly Color Line = new Color(1f, 1f, 1f, 0.10f);

        private int _tab;

        // ---------- Prep tab ----------
        private UnityEngine.Object _targetObject;
        private MeshSentryPrepSettings _settings;
        private PipelinePreset _preset;
        private string _prepLog = "";
        private string _preflight = "";
        private Vector2 _logScroll;
        private Vector2 _resultsScroll;
        private bool _showLog;
        private bool _showAdvanced = true;
        private bool _busy;
        private readonly List<MeshSentryPrepOutcome> _results = new List<MeshSentryPrepOutcome>();
        private MeshSentryBatchReport _lastReport;

        // ---------- Texture lab ----------
        private Texture2D _metallicTex;
        private Texture2D _aoTex;
        private Texture2D _roughnessTex;
        private Texture2D _normalTex;
        private PbrPackMode _packMode = PbrPackMode.UrpMetallicSmoothness;
        private int _packRes = 1024;
        private bool _invertRoughness = true;
        private string _assetBaseName = "Prop";
        private string _lastPackedPath = "";
        private string _lastNormalPath = "";
        private Vector2 _textureScroll;

        // ---------- Profiler ----------
        private struct SceneRow
        {
            public GameObject Go;
            public int Triangles;
            public int MaterialSlots;
            public int UniqueMaterials;
            public int TextureCount;
            public float UniqueVramMb;
            public bool IsSkinned;
            public List<Texture2D> Textures;
        }

        private readonly List<SceneRow> _rows = new List<SceneRow>();
        private float _totalSceneVramMb;
        private int _totalSceneTris;
        private int _totalUniqueMaterials;
        private int _skippedSecondaryLodCount;
        private int _profilerSort;              // 0 tris, 1 vram, 2 name
        private bool _profilerSelectionOnly;
        private Vector2 _profilerScroll;
        private string _profilerStatus = "";

        // ---------- Reports ----------
        private Vector2 _reportScroll;

        // ---------- Styles ----------
        private static GUIStyle _titleStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _cardTitleStyle;
        private static GUIStyle _metricStyle;
        private static GUIStyle _ctaStyle;
        private static GUIStyle _dropTitleStyle;
        private static bool _stylesReady;

        [MenuItem("Tools/MeshSentry Pro/Asset-Prep Engine %#m")]
        public static void Open()
        {
            var window = GetWindow<MeshSentryWindow>(WindowTitle);
            window.minSize = new Vector2(820, 620);
            window.Show();
        }

        [MenuItem("Tools/MeshSentry Pro/Prep Selected Model(s)")]
        public static void PrepSelection()
        {
            var window = GetWindow<MeshSentryWindow>(WindowTitle);
            window.minSize = new Vector2(820, 620);
            foreach (var obj in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(obj);
                if (MeshSentryPrepService.IsSupportedModel(path) || AssetDatabase.IsValidFolder(path))
                {
                    window._targetObject = obj;
                    break;
                }
            }
            window._tab = 0;
            window.Repaint();
        }

        [MenuItem("Tools/MeshSentry Pro/Profile Active Scene")]
        public static void OpenProfiler()
        {
            var window = GetWindow<MeshSentryWindow>(WindowTitle);
            window.minSize = new Vector2(820, 620);
            window._tab = 2;
            window.ProfileScene(false);
            window.Repaint();
        }

        private void OnEnable()
        {
            if (_settings == null)
            {
                _preset = PipelinePreset.Prop;
                _settings = MeshSentryPrepSettings.FromPreset(_preset);
            }
            _preset = PipelinePreset.Find(_settings.PresetId);
        }

        private void OnGUI()
        {
            EnsureStyles();
            DrawHeader();
            EditorGUILayout.Space(6);
            _tab = GUILayout.Toolbar(_tab, Tabs, GUILayout.Height(28));
            EditorGUILayout.Space(8);

            switch (_tab)
            {
                case 0: DrawPrepTab(); break;
                case 1: DrawTextureTab(); break;
                case 2: DrawProfilerTab(); break;
                default: DrawReportsTab(); break;
            }
        }

        // =====================================================================
        // Header
        // =====================================================================

        private void DrawHeader()
        {
            Rect rect = EditorGUILayout.GetControlRect(false, 74);
            EditorGUI.DrawRect(rect, new Color(0.09f, 0.11f, 0.14f, 1f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 3), Accent);

            GUI.Label(new Rect(rect.x + 16, rect.y + 9, 400, 26), "MESHSENTRY PRO", _titleStyle);
            GUI.Label(new Rect(rect.x + 16, rect.y + 38, 420, 20), "v1.2 Studio  ·  AI 3D asset sanitizer for Unity", _subStyle);

            string core = MeshSentryNativeBridge.GetCoreVersionSafe();

            float x = rect.xMax - 12;
            string rp = DetectRenderPipeline();
            x = DrawBadge(x, rect.y + 12, rp, rp.StartsWith("Built-in") ? Subtle : Accent);
            string coreShort = core.StartsWith("1.2.0", StringComparison.Ordinal) ? "CORE 1.2.0" : "CORE " + core;
            x = DrawBadge(x, rect.y + 12, coreShort, core.Contains("unavailable") ? Bad : Good);
            DrawBadge(x, rect.y + 12, "UNITY " + Application.unityVersion, Subtle);
        }

        private static string DetectRenderPipeline()
        {
            var rp = GraphicsSettings.currentRenderPipeline;
            if (rp == null) return "BUILT-IN";
            string name = rp.GetType().Name;
            if (name.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0) return "URP";
            if (name.IndexOf("HDRender", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("HighDefinition", StringComparison.OrdinalIgnoreCase) >= 0) return "HDRP";
            return name.ToUpperInvariant();
        }

        private static float DrawBadge(float right, float y, string text, Color color)
        {
            var content = new GUIContent(text);
            Vector2 size = EditorStyles.miniLabel.CalcSize(content);
            float width = size.x + 16;
            Rect rect = new Rect(right - width, y, width, 20);
            EditorGUI.DrawRect(rect, new Color(color.r, color.g, color.b, 0.16f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 2, rect.height), color);
            var style = new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = color }
            };
            GUI.Label(rect, text, style);
            return rect.x - 6;
        }

        // =====================================================================
        // Prep & Ship
        // =====================================================================

        private void DrawPrepTab()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                DrawDropZone();
                EditorGUILayout.Space(4);
                _targetObject = EditorGUILayout.ObjectField("Selection", _targetObject, typeof(UnityEngine.Object), false);

                if (!string.IsNullOrEmpty(_preflight))
                    EditorGUILayout.HelpBox(_preflight, MessageType.None);
            }

            EditorGUILayout.Space(6);
            DrawPresetRow();

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                _showAdvanced = EditorGUILayout.Foldout(_showAdvanced, "Prep Settings", true);
                if (_showAdvanced)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUILayout.VerticalScope())
                        {
                            _settings.TargetMeters = EditorGUILayout.FloatField("Target Max Dimension (m)", _settings.TargetMeters);
                            _settings.PivotMode = (MsPivotMode)EditorGUILayout.EnumPopup("Pivot", _settings.PivotMode);
                            _settings.CreaseAngleDeg = EditorGUILayout.Slider("Hard-Edge Crease", _settings.CreaseAngleDeg, 15f, 85f);
                            _settings.ColliderMode = (MsColliderMode)EditorGUILayout.EnumPopup("Collider", _settings.ColliderMode);
                        }
                        using (new EditorGUILayout.VerticalScope())
                        {
                            _settings.Lod1Ratio = EditorGUILayout.Slider("LOD1 Ratio", _settings.Lod1Ratio, 0.20f, 0.85f);
                            _settings.Lod2Ratio = EditorGUILayout.Slider("LOD2 Ratio", _settings.Lod2Ratio, 0.05f, 0.55f);
                            _settings.TextureCap = EditorGUILayout.IntPopup("Texture Cap", _settings.TextureCap,
                                new[] { "512", "1024", "2048", "4096" }, new[] { 512, 1024, 2048, 4096 });
                            if (_settings.ColliderMode == MsColliderMode.VhacdConvexHulls)
                                _settings.MaxConvexHulls = EditorGUILayout.IntSlider("V-HACD Hulls", _settings.MaxConvexHulls, 1, 16);
                        }
                    }

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        _settings.GenerateLightmapUvs = EditorGUILayout.ToggleLeft("Lightmap UV2", _settings.GenerateLightmapUvs, GUILayout.Width(120));
                        _settings.ConsolidateMaterials = EditorGUILayout.ToggleLeft("Consolidate Materials", _settings.ConsolidateMaterials, GUILayout.Width(160));
                        _settings.UsePrimitiveFit = EditorGUILayout.ToggleLeft("Primitive Fit", _settings.UsePrimitiveFit, GUILayout.Width(120));
                        _settings.AllowSloppyFallback = EditorGUILayout.ToggleLeft("Sloppy Fallback", _settings.AllowSloppyFallback, GUILayout.Width(130));
                    }
                }
            }

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                var previous = GUI.backgroundColor;
                GUI.backgroundColor = Good;
                GUI.enabled = !_busy && _targetObject != null;
                if (GUILayout.Button("AUTO-PREP  →  SHIPPING PREFAB", _ctaStyle, GUILayout.Height(40)))
                    RunPrep();
                GUI.enabled = !_busy && _targetObject != null;
                if (GUILayout.Button("Inspect", GUILayout.Width(82), GUILayout.Height(40)))
                    InspectTarget();
                GUI.enabled = true;
                GUI.backgroundColor = previous;
            }

            if (_targetObject == null)
                EditorGUILayout.HelpBox("Pick a model file or a folder, then prep. Folders are processed recursively; Ready/ output is skipped.", MessageType.None);

            DrawResults();
        }

        private void DrawDropZone()
        {
            Rect rect = EditorGUILayout.GetControlRect(false, 84);
            bool hover = rect.Contains(Event.current.mousePosition);
            EditorGUI.DrawRect(rect, hover ? new Color(0.17f, 0.23f, 0.29f) : Panel);
            DrawBorder(rect, hover ? Accent : Line);

            string target = _targetObject != null ? AssetDatabase.GetAssetPath(_targetObject) : "Drop a .glb / .gltf / .fbx / .obj — or a whole folder";
            GUI.Label(new Rect(rect.x + 16, rect.y + 17, rect.width - 32, 24), target, _dropTitleStyle);
            GUI.Label(new Rect(rect.x + 16, rect.y + 45, rect.width - 32, 18),
                _preset.DisplayName + " preset · " + _preset.Tagline, _subStyle);

            HandleDragAndDrop(rect);
        }

        private void HandleDragAndDrop(Rect rect)
        {
            Event evt = Event.current;
            if (!rect.Contains(evt.mousePosition)) return;

            if (evt.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                evt.Use();
            }
            else if (evt.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                foreach (string path in DragAndDrop.paths)
                {
                    string assetPath = MeshSentryPrepService.ToAssetPath(path);
                    if (string.IsNullOrEmpty(assetPath)) continue;
                    var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(assetPath);
                    if (obj == null) continue;
                    if (!MeshSentryPrepService.IsSupportedModel(assetPath) && !AssetDatabase.IsValidFolder(assetPath)) continue;
                    _targetObject = obj;
                    _preflight = "";
                    GUI.changed = true;
                    break;
                }
                evt.Use();
            }
        }

        private void DrawPresetRow()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var previous = GUI.backgroundColor;
                foreach (var preset in PipelinePreset.All)
                {
                    GUI.backgroundColor = _settings.PresetId == preset.Id ? Accent : Color.white;
                    if (GUILayout.Button(new GUIContent(preset.DisplayName, preset.Description), GUILayout.Height(30)))
                        ApplyPreset(preset);
                }
                GUI.backgroundColor = previous;
            }
            EditorGUILayout.LabelField(_preset.Description, _subStyle);
        }

        private void ApplyPreset(PipelinePreset preset)
        {
            _preset = preset;
            int textureCap = _settings.TextureCap;
            _settings = MeshSentryPrepSettings.FromPreset(preset);
            _settings.TextureCap = preset.TextureCap > 0 ? preset.TextureCap : textureCap;
            Repaint();
        }

        private void RunPrep()
        {
            string assetPath = AssetDatabase.GetAssetPath(_targetObject);
            if (string.IsNullOrEmpty(assetPath)) return;

            var models = MeshSentryPrepService.DiscoverModels(assetPath);
            if (models.Count == 0)
            {
                _prepLog = "No supported .glb/.gltf/.fbx/.obj model found in the selection.";
                _showLog = true;
                return;
            }

            _busy = true;
            _results.Clear();
            var report = new MeshSentryBatchReport
            {
                Input = assetPath,
                Preset = _settings.PresetId,
                NativeCore = MeshSentryNativeBridge.GetCoreVersionSafe(),
                UnityVersion = Application.unityVersion,
                RenderPipeline = DetectRenderPipeline()
            };

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var log = new List<string>();
            try
            {
                for (int i = 0; i < models.Count; i++)
                {
                    string model = models[i];
                    if (EditorUtility.DisplayCancelableProgressBar("MeshSentry Pro", $"{Path.GetFileName(model)} ({i + 1}/{models.Count})", (float)i / models.Count))
                        break;

                    try
                    {
                        var outcome = MeshSentryPrepService.Prep(model, _settings);
                        _results.Add(outcome);
                        report.Entries.Add(outcome.Entry);
                        log.Add(outcome.Entry.Status == "OK"
                            ? $"[OK]   {outcome.Entry.Name} -> {outcome.Entry.Score}/100 {outcome.Entry.Grade}  ({outcome.Entry.Lod0Triangles:N0} tris, {outcome.Entry.VramMb:F1} MB)"
                            : $"[{outcome.Entry.Status}] {outcome.Entry.Name}: {outcome.Entry.Message}");
                    }
                    catch (Exception ex)
                    {
                        var entry = new AssetReportEntry
                        {
                            Name = Path.GetFileNameWithoutExtension(model),
                            SourcePath = model,
                            Format = Path.GetExtension(model).TrimStart('.').ToUpperInvariant(),
                            Status = "FAILED",
                            Message = ex.Message,
                            TopIssues = new List<string> { ex.Message }
                        };
                        report.Entries.Add(entry);
                        log.Add($"[FAIL] {entry.Name}: {ex.Message}");
                    }
                }
            }
            finally
            {
                watch.Stop();
                report.Seconds = watch.Elapsed.TotalSeconds;
                _busy = false;
                EditorUtility.ClearProgressBar();
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            _lastReport = report;
            try
            {
                var written = report.Save(MeshSentryBatchReport.DefaultReportPath());
                log.Add("Reports: " + string.Join(", ", written.Select(Path.GetFileName)));
            }
            catch (Exception ex)
            {
                log.Add("Report write failed: " + ex.Message);
            }

            _prepLog = string.Join("\n", log);
            _showLog = true;
            Repaint();
        }

        private void InspectTarget()
        {
            string assetPath = AssetDatabase.GetAssetPath(_targetObject);
            if (string.IsNullOrEmpty(assetPath) || AssetDatabase.IsValidFolder(assetPath))
            {
                _preflight = "Select a single model file to run preflight inspection.";
                return;
            }

            string full = MeshSentryPrepService.ToFullPath(assetPath);
            if (!MeshSentryNativeBridge.TryInspectAsset(full, out MeshSentryTelemetry telemetry, out string error))
            {
                _preflight = "Preflight failed: " + error;
                return;
            }

            if (telemetry.GetBool("is_skinned"))
            {
                _preflight = "Preflight: skinned / rigged asset detected — static baking will be blocked to protect skin weights.";
                return;
            }

            _preflight = string.Format(
                "Preflight: {0} · {1:N0} tris · {2:N0} welded verts · {3:N0} degenerate removed · UV0 {4} · max {5:F2} m",
                telemetry.GetString("format", "?"),
                telemetry.GetInt("triangle_count"),
                telemetry.GetInt("welded_vertex_count"),
                telemetry.GetInt("degenerate_removed"),
                telemetry.GetBool("uv0_present") ? "yes" : "no",
                telemetry.GetDouble("max_dimension"));
        }

        private void DrawResults()
        {
            if (_results.Count == 0 && string.IsNullOrEmpty(_prepLog)) return;

            EditorGUILayout.Space(8);
            if (_results.Count > 0)
            {
                EditorGUILayout.LabelField($"Last Run · {_results.Count} asset(s)", EditorStyles.boldLabel);
                _resultsScroll = EditorGUILayout.BeginScrollView(_resultsScroll, GUILayout.MaxHeight(320));
                foreach (var outcome in _results)
                    DrawHealthCard(outcome);
                EditorGUILayout.EndScrollView();
            }

            _showLog = EditorGUILayout.Foldout(_showLog, "Run Log", true);
            if (_showLog)
            {
                _logScroll = EditorGUILayout.BeginScrollView(_logScroll, GUILayout.Height(120));
                EditorGUILayout.TextArea(_prepLog, GUILayout.ExpandHeight(true));
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawHealthCard(MeshSentryPrepOutcome outcome)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (outcome.Health == null)
                {
                    EditorGUILayout.LabelField(outcome.Entry.Name + "  —  " + outcome.Entry.Status, EditorStyles.boldLabel);
                    EditorGUILayout.HelpBox(outcome.Entry.Message, outcome.Entry.Status == "SKIPPED" ? MessageType.Warning : MessageType.Error);
                    return;
                }

                var health = outcome.Health;
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawPill(health.Grade, GradeColor(health.Grade), 42, 22);
                    EditorGUILayout.LabelField(outcome.Entry.Name, _cardTitleStyle, GUILayout.Width(220));
                    EditorGUILayout.LabelField(health.Score + "/100", _cardTitleStyle, GUILayout.Width(60));
                    EditorGUILayout.LabelField(health.Headline, _subStyle);
                    GUILayout.FlexibleSpace();
                    if (!string.IsNullOrEmpty(outcome.PrefabPath) && GUILayout.Button("Ping", GUILayout.Width(48)))
                    {
                        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(outcome.PrefabPath);
                        if (prefab != null)
                        {
                            Selection.activeObject = prefab;
                            EditorGUIUtility.PingObject(prefab);
                        }
                    }
                    if (GUILayout.Button("Report", GUILayout.Width(60)))
                    {
                        var report = AssetDatabase.LoadAssetAtPath<TextAsset>($"{outcome.ReadyDir}/{outcome.Entry.Name}_Report.json");
                        if (report != null) AssetDatabase.OpenAsset(report);
                    }
                }

                Rect bar = EditorGUILayout.GetControlRect(false, 6);
                EditorGUI.DrawRect(bar, new Color(1f, 1f, 1f, 0.06f));
                EditorGUI.DrawRect(new Rect(bar.x, bar.y, bar.width * (health.Score / 100f), bar.height), GradeColor(health.Grade));

                EditorGUILayout.LabelField(string.Join("  ·  ", health.Metrics), _metricStyle);

                int shown = 0;
                foreach (var issue in health.TopIssues)
                {
                    if (issue.Severity == HealthSeverity.Info && health.Score >= 90) continue;
                    Color color = IssueColor(issue.Severity);
                    EditorGUILayout.LabelField("• " + issue.Title + "  —  " + issue.Fix, MiniStyle(color));
                    if (++shown >= 3) break;
                }
            }
        }

        // =====================================================================
        // Texture lab
        // =====================================================================

        private void DrawTextureTab()
        {
            _textureScroll = EditorGUILayout.BeginScrollView(_textureScroll);
            EditorGUILayout.LabelField("PBR Texture Lab — pack masks, downscale, stay sabre-toothed", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Reads PNG/JPG/TGA/BMP/PSD from disk (stb_image fallback), box-filter downscales (no normal-map seams), and writes linear, mip-mapped, POT-capped maps.", MessageType.None);

            _assetBaseName = EditorGUILayout.TextField("Asset Base Name", _assetBaseName);
            _packMode = (PbrPackMode)EditorGUILayout.EnumPopup("Channel Layout", _packMode);
            _packRes = EditorGUILayout.IntPopup("Output Resolution", _packRes, new[] { "512", "1024", "2048", "4096" }, new[] { 512, 1024, 2048, 4096 });
            _invertRoughness = EditorGUILayout.Toggle("Invert Roughness → Smoothness", _invertRoughness);

            EditorGUILayout.Space(4);
            _metallicTex = (Texture2D)EditorGUILayout.ObjectField("Metallic", _metallicTex, typeof(Texture2D), false);
            _aoTex = (Texture2D)EditorGUILayout.ObjectField("Ambient Occlusion", _aoTex, typeof(Texture2D), false);
            _roughnessTex = (Texture2D)EditorGUILayout.ObjectField("Roughness / Glossiness", _roughnessTex, typeof(Texture2D), false);

            EditorGUILayout.HelpBox(ChannelGuide(), MessageType.None);

            if (GUILayout.Button("Pack PBR Map  (sRGB off, mip-mapped)", GUILayout.Height(32)))
            {
                string suffix = _packMode == PbrPackMode.HdrpMaskMap ? "MaskMap" : (_packMode == PbrPackMode.UrpMetallicSmoothness ? "MetallicSmoothness" : "ORM");
                string outPath = $"Assets/Ready/{_assetBaseName}_{suffix}.png";
                MeshSentryTextureUtility.PackPbrTexture(outPath, _packMode, _packRes, _metallicTex, _aoTex, _roughnessTex, _invertRoughness);
                _lastPackedPath = outPath;
                AssetDatabase.Refresh();
                Debug.Log($"[MeshSentry Pro] Packed PBR texture -> {outPath}");
            }

            DrawTexturePreview(_lastPackedPath);

            EditorGUILayout.Space(14);
            EditorGUILayout.LabelField("Unit-Safe Normal Map Downscaler", EditorStyles.boldLabel);
            _normalTex = (Texture2D)EditorGUILayout.ObjectField("Source Normal Map", _normalTex, typeof(Texture2D), false);
            GUI.enabled = _normalTex != null;
            if (GUILayout.Button("Box-Downscale + Re-Normalize (unit length, z>0)", GUILayout.Height(30)))
            {
                string outPath = $"Assets/Ready/{_assetBaseName}_Normal_POT.png";
                MeshSentryTextureUtility.DownscaleNormalMapUnitSafe(_normalTex, outPath, _packRes);
                _lastNormalPath = outPath;
                AssetDatabase.Refresh();
                Debug.Log($"[MeshSentry Pro] Normal map -> {outPath}");
            }
            GUI.enabled = true;

            DrawTexturePreview(_lastNormalPath);
            EditorGUILayout.EndScrollView();
        }

        private static string ChannelGuide()
        {
            return "URP Metallic/Smoothness: R=Metallic, A=Smoothness\nHDRP MaskMap: R=Metallic, G=AO, A=Smoothness\nUE5 ORM: R=AO, G=Roughness, B=Metallic";
        }

        private static void DrawTexturePreview(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (tex == null) return;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Box(tex, GUILayout.Width(96), GUILayout.Height(96));
                using (new EditorGUILayout.VerticalScope())
                {
                    EditorGUILayout.LabelField(assetPath, EditorStyles.miniLabel);
                    EditorGUILayout.LabelField($"{tex.width}×{tex.height}", EditorStyles.miniBoldLabel);
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(60)))
                        EditorGUIUtility.PingObject(tex);
                }
            }
        }

        // =====================================================================
        // Scene profiler
        // =====================================================================

        private void DrawProfilerTab()
        {
            var ruleset = MeshSentryRuleset.LoadOrGetDefault();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Profile Active Scene", GUILayout.Height(30)))
                    ProfileScene(false);
                _profilerSelectionOnly = EditorGUILayout.ToggleLeft("Selection only", _profilerSelectionOnly, GUILayout.Width(100));
                GUILayout.FlexibleSpace();
                _profilerSort = EditorGUILayout.Popup(_profilerSort, new[] { "Triangles", "VRAM", "Name" }, GUILayout.Width(110));
                if (GUILayout.Button("Export CSV", GUILayout.Width(90)))
                    ExportProfilerCsv();
            }

            DrawStatCards(ruleset);
            DrawBudgetBars(ruleset);

            if (!string.IsNullOrEmpty(_profilerStatus))
                EditorGUILayout.HelpBox(_profilerStatus, MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"Top {_rows.Count} renderers", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Cap All > 2K", EditorStyles.miniButton, GUILayout.Width(100)))
                {
                    int changed = 0;
                    AssetDatabase.StartAssetEditing();
                    try
                    {
                        foreach (var row in _rows)
                            changed += CapTextures(row.Textures, 2048);
                    }
                    finally
                    {
                        AssetDatabase.StopAssetEditing();
                        AssetDatabase.Refresh();
                    }
                    ProfileScene(_profilerSelectionOnly);
                    _profilerStatus = $"Capped {changed} texture(s) to 2048px.";
                }
            }

            _profilerScroll = EditorGUILayout.BeginScrollView(_profilerScroll);
            foreach (var row in _rows)
                DrawProfilerRow(row, ruleset);
            EditorGUILayout.EndScrollView();
        }

        private void DrawStatCards(MeshSentryRuleset ruleset)
        {
            Rect rect = EditorGUILayout.GetControlRect(false, 62);
            float gap = 8f;
            float width = (rect.width - gap * 2f) / 3f;
            DrawStatCard(new Rect(rect.x, rect.y, width, rect.height), "UNIQUE TRIANGLES", _totalSceneTris.ToString("N0"),
                $"budget {ruleset.sceneTriangleBudget:N0}", _totalSceneTris > ruleset.sceneTriangleBudget ? Bad : Good);
            DrawStatCard(new Rect(rect.x + width + gap, rect.y, width, rect.height), "TEXTURE VRAM", _totalSceneVramMb.ToString("F1") + " MB",
                $"budget {ruleset.sceneVramBudgetMB} MB", _totalSceneVramMb > ruleset.sceneVramBudgetMB ? Bad : Good);
            DrawStatCard(new Rect(rect.x + (width + gap) * 2f, rect.y, width, rect.height), "UNIQUE MATERIALS", _totalUniqueMaterials.ToString("N0"),
                $"budget {ruleset.sceneDrawCallBudget:N0}", _totalUniqueMaterials > ruleset.sceneDrawCallBudget ? Bad : Good);
        }

        private static void DrawStatCard(Rect rect, string label, string value, string sub, Color accent)
        {
            EditorGUI.DrawRect(rect, Panel);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), accent);
            var labelStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Subtle } };
            var valueStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 17, normal = { textColor = Color.white } };
            GUI.Label(new Rect(rect.x + 12, rect.y + 8, rect.width - 20, 14), label, labelStyle);
            GUI.Label(new Rect(rect.x + 12, rect.y + 24, rect.width - 20, 24), value, valueStyle);
            GUI.Label(new Rect(rect.x + 12, rect.y + 46, rect.width - 20, 14), sub, labelStyle);
        }

        private void DrawBudgetBars(MeshSentryRuleset ruleset)
        {
            float triRatio = ruleset.sceneTriangleBudget <= 0 ? 0f : _totalSceneTris / (float)ruleset.sceneTriangleBudget;
            float vramRatio = ruleset.sceneVramBudgetMB <= 0 ? 0f : _totalSceneVramMb / ruleset.sceneVramBudgetMB;
            Rect row = EditorGUILayout.GetControlRect(false, 16);
            DrawBudgetBar(new Rect(row.x, row.y + 2, row.width * 0.48f, 10), triRatio, "TRIANGLES");
            DrawBudgetBar(new Rect(row.x + row.width * 0.52f, row.y + 2, row.width * 0.48f, 10), vramRatio, "VRAM");
        }

        private static void DrawBudgetBar(Rect rect, float ratio, string label)
        {
            Color color = ratio > 1f ? Bad : (ratio > 0.85f ? Warn : Good);
            EditorGUI.DrawRect(rect, new Color(1f, 1f, 1f, 0.06f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width * Mathf.Clamp01(ratio), rect.height), color);
            var style = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Subtle } };
            GUI.Label(new Rect(rect.x, rect.y - 13, rect.width, 12), label + "  " + (ratio * 100f).ToString("0") + "%", style);
        }

        private void DrawProfilerRow(SceneRow row, MeshSentryRuleset ruleset)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string kind = row.IsSkinned ? "SKINNED" : "STATIC";
                    EditorGUILayout.LabelField($"{kind}  {row.Go.name}", EditorStyles.boldLabel, GUILayout.Width(260));
                    EditorGUILayout.LabelField($"{row.Triangles:N0} tris", GUILayout.Width(90));
                    EditorGUILayout.LabelField($"{row.UniqueMaterials}/{row.MaterialSlots} mats", GUILayout.Width(95));
                    EditorGUILayout.LabelField($"{row.TextureCount} tex", GUILayout.Width(60));
                    EditorGUILayout.LabelField($"{row.UniqueVramMb:F2} MB", GUILayout.Width(80));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(45)))
                    {
                        Selection.activeGameObject = row.Go;
                        EditorGUIUtility.PingObject(row.Go);
                    }
                    if (GUILayout.Button("Cap 1K", EditorStyles.miniButton, GUILayout.Width(58)))
                    {
                        int changed = CapTextures(row.Textures, 1024);
                        ProfileScene(_profilerSelectionOnly);
                        _profilerStatus = $"Capped {changed} texture(s) on {row.Go.name} to 1024px.";
                    }
                    if (GUILayout.Button("Fix ▾", EditorStyles.miniButton, GUILayout.Width(52)))
                        ShowFixMenu(row);
                }
            }
        }

        private void ShowFixMenu(SceneRow row)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Cap textures to 1024"), false, () =>
            {
                int n = CapTextures(row.Textures, 1024);
                ProfileScene(_profilerSelectionOnly);
                _profilerStatus = $"Capped {n} texture(s) on {row.Go.name} to 1024px.";
            });
            menu.AddItem(new GUIContent("Cap textures to 2048"), false, () =>
            {
                int n = CapTextures(row.Textures, 2048);
                ProfileScene(_profilerSelectionOnly);
                _profilerStatus = $"Capped {n} texture(s) on {row.Go.name} to 2048px.";
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Make masks linear (sRGB off)"), false, () =>
            {
                int n = ForEachTexture(row.Textures, imp => imp.sRGBTexture = false);
                ProfileScene(_profilerSelectionOnly);
                _profilerStatus = $"Set sRGB off on {n} texture(s).";
            });
            menu.AddItem(new GUIContent("Disable Read/Write"), false, () =>
            {
                int n = ForEachTexture(row.Textures, imp => imp.isReadable = false);
                ProfileScene(_profilerSelectionOnly);
                _profilerStatus = $"Disabled Read/Write on {n} texture(s).";
            });
            menu.AddItem(new GUIContent("Force POT import scaling"), false, () =>
            {
                int n = ForEachTexture(row.Textures, imp => imp.npotScale = TextureImporterNPOTScale.ToNearest);
                ProfileScene(_profilerSelectionOnly);
                _profilerStatus = $"Enabled POT scaling on {n} texture(s).";
            });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("Select textures in Project"), false, () =>
            {
                Selection.objects = row.Textures.Cast<UnityEngine.Object>().ToArray();
            });
            menu.ShowAsContext();
        }

        private void ProfileScene(bool selectionOnly)
        {
            _rows.Clear();
            var selectedRenderers = new HashSet<Renderer>();
            if (selectionOnly)
            {
                foreach (var go in Selection.gameObjects)
                    foreach (var renderer in go.GetComponentsInChildren<Renderer>(true))
                        selectedRenderers.Add(renderer);
            }

            var excludedSecondaryLods = new HashSet<Renderer>();
            foreach (var lodGroup in FindObjectsByType<LODGroup>(FindObjectsSortMode.None))
            {
                var lods = lodGroup.GetLODs();
                for (int i = 1; i < lods.Length; i++)
                {
                    if (lods[i].renderers == null) continue;
                    foreach (var renderer in lods[i].renderers)
                        if (renderer != null) excludedSecondaryLods.Add(renderer);
                }
            }
            _skippedSecondaryLodCount = excludedSecondaryLods.Count;

            var seenMeshes = new HashSet<int>();
            var seenTextures = new HashSet<int>();
            var importerCache = new Dictionary<int, TextureImporter>();
            long totalVram = 0;
            int totalTris = 0;
            var materialSet = new HashSet<Material>();

            foreach (var renderer in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!renderer.enabled || excludedSecondaryLods.Contains(renderer)) continue;
                if (selectionOnly && !selectedRenderers.Contains(renderer)) continue;

                Mesh mesh = null;
                bool isSkinned = false;
                if (renderer is SkinnedMeshRenderer skinned)
                {
                    mesh = skinned.sharedMesh;
                    isSkinned = true;
                }
                else if (renderer is MeshRenderer)
                {
                    var filter = renderer.GetComponent<MeshFilter>();
                    if (filter != null) mesh = filter.sharedMesh;
                }
                if (mesh == null) continue;

                int tris = 0;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    tris += (int)(mesh.GetIndexCount(s) / 3);
                if (seenMeshes.Add(mesh.GetInstanceID())) totalTris += tris;

                var rowTextures = new List<Texture2D>();
                var rowMaterialSet = new HashSet<Material>();
                var localTextures = new HashSet<int>();
                long rowVram = 0;
                var materials = renderer.sharedMaterials;
                foreach (var material in materials)
                {
                    if (material == null) continue;
                    materialSet.Add(material);
                    rowMaterialSet.Add(material);
                    foreach (int propId in material.GetTexturePropertyNameIDs())
                    {
                        var tex = material.GetTexture(propId) as Texture2D;
                        if (tex == null) continue;
                        int tid = tex.GetInstanceID();
                        if (!importerCache.TryGetValue(tid, out var importer))
                        {
                            string path = AssetDatabase.GetAssetPath(tex);
                            importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as TextureImporter;
                            importerCache[tid] = importer;
                        }
                        long vram = MeshSentryTextureUtility.EstimateCompressedVramBytes(tex, importer);
                        if (localTextures.Add(tid))
                        {
                            rowVram += vram;
                            rowTextures.Add(tex);
                        }
                        if (seenTextures.Add(tid)) totalVram += vram;
                    }
                }

                _rows.Add(new SceneRow
                {
                    Go = renderer.gameObject,
                    Triangles = tris,
                    MaterialSlots = materials.Length,
                    UniqueMaterials = rowMaterialSet.Count,
                    TextureCount = rowTextures.Count,
                    UniqueVramMb = rowVram / (1024f * 1024f),
                    IsSkinned = isSkinned,
                    Textures = rowTextures
                });
            }

            _totalSceneTris = totalTris;
            _totalSceneVramMb = totalVram / (1024f * 1024f);
            _totalUniqueMaterials = materialSet.Count;
            _profilerStatus = $"{_rows.Count} renderer(s) · {_skippedSecondaryLodCount} secondary LOD renderer(s) skipped · {EditorUserBuildSettings.activeBuildTarget}";

            IEnumerable<SceneRow> ordered = _rows;
            switch (_profilerSort)
            {
                case 1: ordered = _rows.OrderByDescending(r => r.UniqueVramMb); break;
                case 2: ordered = _rows.OrderBy(r => r.Go.name); break;
                default: ordered = _rows.OrderByDescending(r => r.Triangles); break;
            }

            _rows.Clear();
            _rows.AddRange(ordered.Take(40));
            Repaint();
        }

        private int CapTextures(List<Texture2D> textures, int maxRes)
        {
            int changed = 0;
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (var tex in textures)
                {
                    if (tex == null) continue;
                    string path = AssetDatabase.GetAssetPath(tex);
                    if (string.IsNullOrEmpty(path)) continue;
                    if (AssetImporter.GetAtPath(path) is TextureImporter importer && importer.maxTextureSize > maxRes)
                    {
                        importer.maxTextureSize = maxRes;
                        importer.SaveAndReimport();
                        changed++;
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
                AssetDatabase.Refresh();
            }
            return changed;
        }

        private static int ForEachTexture(List<Texture2D> textures, Action<TextureImporter> action)
        {
            int changed = 0;
            foreach (var tex in textures)
            {
                if (tex == null) continue;
                string path = AssetDatabase.GetAssetPath(tex);
                if (string.IsNullOrEmpty(path)) continue;
                if (AssetImporter.GetAtPath(path) is TextureImporter importer)
                {
                    action(importer);
                    importer.SaveAndReimport();
                    changed++;
                }
            }
            return changed;
        }

        private void ExportProfilerCsv()
        {
            string path = Path.GetFullPath("Logs/MeshSentry/scene_profile.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("object,type,triangles,material_slots,unique_materials,textures,vram_mb");
            foreach (var row in _rows)
                sb.AppendLine(string.Join(",", new[]
                {
                    MeshSentryBatchReport.EscapeCsv(row.Go.name),
                    row.IsSkinned ? "skinned" : "static",
                    row.Triangles.ToString(),
                    row.MaterialSlots.ToString(),
                    row.UniqueMaterials.ToString(),
                    row.TextureCount.ToString(),
                    row.UniqueVramMb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                }));
            File.WriteAllText(path, sb.ToString());
            Debug.Log("[MeshSentry Pro] Scene profile CSV -> " + path);
        }

        // =====================================================================
        // Reports
        // =====================================================================

        private void DrawReportsTab()
        {
            if (_lastReport == null)
            {
                EditorGUILayout.HelpBox("No batch report in this session yet. Run a prep batch, or use the headless CLI and open its .json/.csv/.md output.", MessageType.Info);
                if (GUILayout.Button("Open Reports Folder"))
                    OpenReportsFolder();
                return;
            }

            EditorGUILayout.LabelField("Batch Report", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(_lastReport.SummaryLine, MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Export JSON / CSV / MD", GUILayout.Height(28)))
                    ExportReport();
                if (GUILayout.Button("Open Reports Folder", GUILayout.Height(28)))
                    OpenReportsFolder();
            }

            DrawGradeDistribution(_lastReport);

            _reportScroll = EditorGUILayout.BeginScrollView(_reportScroll);
            foreach (var entry in _lastReport.Entries)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    Color color = entry.Status == "OK" ? GradeColor(entry.Grade) : (entry.Status == "SKIPPED" ? Warn : Bad);
                    DrawPill(entry.Status == "OK" ? entry.Grade : entry.Status, color, 46, 20);
                    EditorGUILayout.LabelField(entry.Name, EditorStyles.boldLabel, GUILayout.Width(210));
                    EditorGUILayout.LabelField(entry.Score >= 0 ? entry.Score + "/100" : "—", GUILayout.Width(64));
                    EditorGUILayout.LabelField($"{entry.Lod0Triangles:N0} tris", GUILayout.Width(90));
                    EditorGUILayout.LabelField($"{entry.VramMb:F1} MB", GUILayout.Width(74));
                    GUILayout.FlexibleSpace();
                    GUI.enabled = !string.IsNullOrEmpty(entry.PrefabPath);
                    if (GUILayout.Button("Ping", EditorStyles.miniButton, GUILayout.Width(46)))
                    {
                        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(entry.PrefabPath);
                        if (prefab != null)
                        {
                            Selection.activeObject = prefab;
                            EditorGUIUtility.PingObject(prefab);
                        }
                    }
                    GUI.enabled = true;
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private static void DrawGradeDistribution(MeshSentryBatchReport report)
        {
            var scored = report.Entries.Where(e => e.Succeeded).ToList();
            if (scored.Count == 0) return;

            using (new EditorGUILayout.HorizontalScope())
            {
                foreach (var group in scored.GroupBy(e => e.Grade).OrderBy(g => g.Key))
                {
                    DrawPill($"{group.Key} {group.Count()}", GradeColor(group.Key), 48, 20);
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.LabelField($"avg {report.AverageScore:F0}/100", EditorStyles.boldLabel, GUILayout.Width(90));
            }
        }

        private void ExportReport()
        {
            string defaultName = $"meshsentry_report_{DateTime.Now:yyyyMMdd_HHmmss}";
            string path = EditorUtility.SaveFilePanel("Save MeshSentry report", Application.dataPath, defaultName, "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var written = _lastReport.Save(path);
                AssetDatabase.Refresh();
                _profilerStatus = "Exported: " + string.Join(", ", written.Select(Path.GetFileName));
                Debug.Log("[MeshSentry Pro] Exported report:\n  " + string.Join("\n  ", written));
            }
            catch (Exception ex)
            {
                Debug.LogError("[MeshSentry Pro] Report export failed: " + ex.Message);
            }
        }

        private static void OpenReportsFolder()
        {
            string path = Path.GetFullPath("Logs/MeshSentry");
            Directory.CreateDirectory(path);
            EditorUtility.RevealInFinder(path);
        }

        // =====================================================================
        // Shared UI helpers
        // =====================================================================

        private static void EnsureStyles()
        {
            if (_stylesReady) return;
            _titleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 19, normal = { textColor = Color.white } };
            _subStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = Subtle } };
            _cardTitleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 12 };
            _metricStyle = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.78f, 0.82f, 0.86f) }, wordWrap = false };
            _ctaStyle = new GUIStyle(GUI.skin.button) { fontSize = 13, fontStyle = FontStyle.Bold };
            _dropTitleStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = 13, normal = { textColor = Color.white } };
            _stylesReady = true;
        }

        private static GUIStyle MiniStyle(Color color)
        {
            return new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = color }, wordWrap = true };
        }

        private static Color GradeColor(string grade)
        {
            if (string.IsNullOrEmpty(grade)) return Subtle;
            if (grade.StartsWith("A", StringComparison.Ordinal)) return Good;
            if (grade.StartsWith("B", StringComparison.Ordinal)) return Accent;
            if (grade.StartsWith("C", StringComparison.Ordinal)) return Warn;
            return Bad;
        }

        private static Color IssueColor(HealthSeverity severity)
        {
            switch (severity)
            {
                case HealthSeverity.Critical: return Bad;
                case HealthSeverity.Warning: return Warn;
                default: return Subtle;
            }
        }

        private static void DrawPill(string text, Color color, float width, float height)
        {
            Rect rect = GUILayoutUtility.GetRect(width, height, GUILayout.Width(width), GUILayout.Height(height));
            EditorGUI.DrawRect(rect, new Color(color.r, color.g, color.b, 0.20f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 2, rect.height), color);
            var style = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, normal = { textColor = color } };
            GUI.Label(rect, text, style);
        }

        private static void DrawBorder(Rect rect, Color color)
        {
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - 1, rect.width, 1), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 1, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - 1, rect.y, 1, rect.height), color);
        }
    }
}
