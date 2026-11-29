using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace MeshSentry.Unity.Editor
{
    [CustomEditor(typeof(MeshSentryRuleset))]
    public class MeshSentryRulesetEditor : Editor
    {
        private const string AccentHex = "#4AC7F2";
        private string _testPath = "Assets/Incoming_AI/Props/Crate_01.glb";

        public override void OnInspectorGUI()
        {
            var ruleset = (MeshSentryRuleset)target;
            DrawHeader(ruleset);

            serializedObject.Update();

            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("Import Guard", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Only assets under these folders are touched. Everything else imports exactly as before.", MessageType.None);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("watchedStagingFolders"), new GUIContent("Watched Folders"), true);

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Scene Budgets", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("sceneTriangleBudget"), new GUIContent("Unique Triangle Budget", "Used by the Scene VRAM Profiler budget bar."));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("sceneVramBudgetMB"), new GUIContent("Texture VRAM Budget (MB)"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("sceneDrawCallBudget"), new GUIContent("Material Slot Budget"));

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Default Profile", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("defaultProfile"), true);

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Path Overrides (longest prefix wins)", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("pathOverrides"), true);

            serializedObject.ApplyModifiedProperties();

            EditorGUILayout.Space(12);
            DrawResolutionTester(ruleset);
            DrawValidation(ruleset);
            DrawActions(ruleset);
        }

        private static void DrawHeader(MeshSentryRuleset ruleset)
        {
            var rect = EditorGUILayout.GetControlRect(false, 58);
            EditorGUI.DrawRect(rect, new Color(0.10f, 0.12f, 0.15f, 1f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), ColorFromHex(AccentHex));

            var title = new GUIStyle(EditorStyles.boldLabel) { fontSize = 15, normal = { textColor = Color.white } };
            var sub = new GUIStyle(EditorStyles.miniLabel) { normal = { textColor = new Color(0.65f, 0.70f, 0.75f) } };
            GUI.Label(new Rect(rect.x + 14, rect.y + 9, rect.width - 28, 22), "STUDIO RULESET", title);
            GUI.Label(new Rect(rect.x + 14, rect.y + 31, rect.width - 28, 18),
                $"{(ruleset.pathOverrides != null ? ruleset.pathOverrides.Count : 0)} path overrides · {(ruleset.watchedStagingFolders != null ? ruleset.watchedStagingFolders.Count : 0)} watched folders",
                sub);
        }

        private void DrawResolutionTester(MeshSentryRuleset ruleset)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Resolve a Path", EditorStyles.boldLabel);
                _testPath = EditorGUILayout.TextField("Asset Path", _testPath);
                var profile = ruleset.ResolveProfile(_testPath);
                bool watched = ruleset.IsWatchedStagingPath(_testPath);
                EditorGUILayout.LabelField("Effective Profile", profile != null ? profile.name : "(none)", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Import Guard", watched ? "Active - texture/model import will be tuned" : "Inactive - untouched import");
                if (profile != null)
                {
                    EditorGUILayout.LabelField("Budgets",
                        $"{profile.maxTrianglesError:N0} tris · {profile.maxTextureResolution}px · {profile.maxMaterialSlots} mats · {profile.maxTextureVramMB} MB");
                }
            }
        }

        private void DrawValidation(MeshSentryRuleset ruleset)
        {
            var problems = ruleset.Validate();
            if (problems.Count == 0)
            {
                EditorGUILayout.HelpBox("Ruleset is valid. Longest-prefix resolution is unambiguous.", MessageType.Info);
                return;
            }

            var text = string.Join("\n", problems);
            EditorGUILayout.HelpBox("Ruleset warnings:\n" + text, MessageType.Warning);
        }

        private void DrawActions(MeshSentryRuleset ruleset)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Normalize Folder Prefixes"))
                {
                    Undo.RecordObject(ruleset, "Normalize MeshSentry prefixes");
                    foreach (var profile in ruleset.pathOverrides)
                    {
                        if (profile == null || string.IsNullOrEmpty(profile.folderPrefix)) continue;
                        profile.folderPrefix = profile.NormalizedPrefix;
                    }
                    if (ruleset.defaultProfile != null)
                        ruleset.defaultProfile.folderPrefix = ruleset.defaultProfile.NormalizedPrefix;
                    EditorUtility.SetDirty(ruleset);
                    AssetDatabase.SaveAssets();
                }

                if (GUILayout.Button("Sort Longest Prefix First"))
                {
                    Undo.RecordObject(ruleset, "Sort MeshSentry overrides");
                    ruleset.SortBySpecificity();
                    EditorUtility.SetDirty(ruleset);
                    AssetDatabase.SaveAssets();
                }

                if (GUILayout.Button("Show Asset"))
                {
                    Selection.activeObject = ruleset;
                    EditorGUIUtility.PingObject(ruleset);
                }
            }
        }

        private static Color ColorFromHex(string hex)
        {
            return ColorUtility.TryParseHtmlString(hex, out Color color) ? color : Color.cyan;
        }

        [MenuItem("Tools/MeshSentry Pro/Studio Ruleset")]
        public static void OpenRuleset()
        {
            var ruleset = MeshSentryRuleset.FindOrCreateRulesetAsset();
            if (ruleset == null) return;
            Selection.activeObject = ruleset;
            EditorGUIUtility.PingObject(ruleset);
        }
    }
}
