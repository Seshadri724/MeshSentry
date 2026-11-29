using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace MeshSentry.Unity.Editor
{
    [Serializable]
    public class PathRuleProfile
    {
        [Tooltip("Human-readable profile name shown in the inspector and reports.")]
        public string name = "Props";

        [Tooltip("Every asset path starting with this folder (case-insensitive) is governed by this profile.")]
        public string folderPrefix = "Assets/";

        [Header("Geometry Budget")]
        public int maxTrianglesError = 35000;
        public float targetMaxMeters = 1.5f;
        public float lod1Ratio = 0.50f;
        public float lod2Ratio = 0.25f;
        public bool allowSloppyFallback = true;
        public bool generateLightmapUvs = false;

        [Header("Texture Budget")]
        public int maxTextureResolution = 2048;
        public int maxTextureVramMB = 24;
        public bool requirePowerOfTwo = true;
        public bool requireMipmaps = true;
        public bool allowAlpha = false;
        public bool spriteImport = false;

        [Header("Material Budget")]
        public int maxMaterialSlots = 6;
        public bool consolidateMaterials = true;

        public string NormalizedPrefix
        {
            get
            {
                string prefix = (folderPrefix ?? "Assets/").Replace('\\', '/');
                if (!prefix.EndsWith("/", StringComparison.Ordinal)) prefix += "/";
                return prefix;
            }
        }
    }

    /// <summary>
    /// Studio ruleset: watched staging folders + per-folder budgets used by the import guard,
    /// the prep pipeline defaults and the scene profiler. One asset, no code changes per project.
    /// </summary>
    [CreateAssetMenu(fileName = "MeshSentryRuleset", menuName = "MeshSentry Pro/Studio Ruleset")]
    public class MeshSentryRuleset : ScriptableObject
    {
        [Header("Watched Staging Folders (Non-Intrusive Import Guard)")]
        public List<string> watchedStagingFolders = new List<string>
        {
            "Assets/Incoming_AI/",
            "Assets/Outsourced/"
        };

        public PathRuleProfile defaultProfile = new PathRuleProfile { name = "Default", folderPrefix = "Assets/" };

        public List<PathRuleProfile> pathOverrides = new List<PathRuleProfile>
        {
            new PathRuleProfile { name = "Props", folderPrefix = "Assets/Incoming_AI/Props/", maxTrianglesError = 35000, maxTextureResolution = 2048 },
            new PathRuleProfile { name = "Hero Characters", folderPrefix = "Assets/Incoming_AI/Characters/", maxTrianglesError = 85000, maxTextureResolution = 4096, maxMaterialSlots = 10 },
            new PathRuleProfile { name = "Cutout Foliage", folderPrefix = "Assets/Incoming_AI/Foliage/", allowAlpha = true, maxTrianglesError = 25000, maxMaterialSlots = 3 },
            new PathRuleProfile { name = "UI & Sprites", folderPrefix = "Assets/UI/", requirePowerOfTwo = false, requireMipmaps = false, allowAlpha = true, spriteImport = true, maxTrianglesError = 0 }
        };

        [Header("Scene Budgets (Profiler)")]
        [Tooltip("Total unique LOD0 triangles allowed in a scene before the budget bar turns red.")]
        public int sceneTriangleBudget = 2000000;
        [Tooltip("Total deduplicated compressed texture VRAM allowed for the active build target.")]
        public int sceneVramBudgetMB = 1024;
        [Tooltip("Total unique material slots allowed in a scene.")]
        public int sceneDrawCallBudget = 2000;

        private static MeshSentryRuleset _cachedFallback;
        private static MeshSentryRuleset _cachedProject;

        static MeshSentryRuleset()
        {
            EditorApplication.projectChanged += InvalidateCache;
        }

        public static void InvalidateCache()
        {
            _cachedProject = null;
        }

        public bool IsWatchedStagingPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return false;
            string norm = assetPath.Replace("\\", "/");
            foreach (var folder in watchedStagingFolders)
            {
                if (string.IsNullOrEmpty(folder)) continue;
                string prefix = folder.Replace("\\", "/");
                if (!prefix.EndsWith("/", StringComparison.Ordinal)) prefix += "/";
                if (norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Longest matching prefix wins, so a deep override can never be shadowed by a broad one.</summary>
        public PathRuleProfile ResolveProfile(string assetPath)
        {
            string norm = (assetPath ?? "").Replace("\\", "/");
            PathRuleProfile best = null;
            int bestLength = -1;

            foreach (var profile in pathOverrides)
            {
                if (profile == null || string.IsNullOrEmpty(profile.folderPrefix)) continue;
                string prefix = profile.NormalizedPrefix;
                if (!norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (prefix.Length > bestLength)
                {
                    best = profile;
                    bestLength = prefix.Length;
                }
            }

            return best ?? defaultProfile;
        }

        public void SortBySpecificity()
        {
            pathOverrides = pathOverrides
                .Where(p => p != null)
                .OrderByDescending(p => p.NormalizedPrefix.Length)
                .ToList();
        }

        public List<string> Validate()
        {
            var problems = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (watchedStagingFolders == null || watchedStagingFolders.Count == 0)
                problems.Add("No watched staging folders: the import guard is effectively disabled.");

            foreach (var folder in watchedStagingFolders ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(folder) || !folder.Replace("\\", "/").StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"Watched folder '{folder}' must start with 'Assets/'.");
            }

            foreach (var profile in pathOverrides ?? Enumerable.Empty<PathRuleProfile>())
            {
                if (profile == null) continue;
                if (string.IsNullOrWhiteSpace(profile.folderPrefix))
                    problems.Add($"Profile '{profile.name}' has an empty folder prefix.");
                else if (!profile.folderPrefix.Replace("\\", "/").StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                    problems.Add($"Profile '{profile.name}' prefix must start with 'Assets/'.");
                else if (!seen.Add(profile.NormalizedPrefix))
                    problems.Add($"Duplicate profile prefix '{profile.folderPrefix}'.");

                if (profile.lod1Ratio <= profile.lod2Ratio)
                    problems.Add($"Profile '{profile.name}': LOD1 ratio must be larger than LOD2.");
                if (profile.maxTrianglesError < 0)
                    problems.Add($"Profile '{profile.name}': triangle budget cannot be negative.");
            }

            if (sceneVramBudgetMB <= 0) problems.Add("Scene VRAM budget must be positive.");
            if (sceneTriangleBudget <= 0) problems.Add("Scene triangle budget must be positive.");
            return problems;
        }

        public static MeshSentryRuleset LoadOrGetDefault()
        {
            if (_cachedProject != null) return _cachedProject;

            var guids = AssetDatabase.FindAssets("t:MeshSentryRuleset");
            if (guids.Length > 0)
            {
                var found = AssetDatabase.LoadAssetAtPath<MeshSentryRuleset>(AssetDatabase.GUIDToAssetPath(guids[0]));
                if (found != null)
                {
                    _cachedProject = found;
                    return found;
                }
            }

            if (_cachedFallback == null)
            {
                _cachedFallback = CreateInstance<MeshSentryRuleset>();
                _cachedFallback.hideFlags = HideFlags.HideAndDontSave;
            }
            return _cachedFallback;
        }

        public static string FindRulesetAssetPath()
        {
            var guids = AssetDatabase.FindAssets("t:MeshSentryRuleset");
            return guids.Length > 0 ? AssetDatabase.GUIDToAssetPath(guids[0]) : "";
        }

        public static MeshSentryRuleset FindOrCreateRulesetAsset()
        {
            string existingPath = FindRulesetAssetPath();
            if (!string.IsNullOrEmpty(existingPath))
                return AssetDatabase.LoadAssetAtPath<MeshSentryRuleset>(existingPath);

            const string folder = "Assets/MeshSentry";
            const string path = folder + "/MeshSentryRuleset.asset";
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets", "MeshSentry");

            var instance = CreateInstance<MeshSentryRuleset>();
            AssetDatabase.CreateAsset(instance, path);
            AssetDatabase.SaveAssets();
            InvalidateCache();
            return instance;
        }
    }
}
