using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class SceneCatalog
    {
        public static ISceneCatalog Reader { get; } = new CatalogReader();

        private sealed class CatalogReader : ISceneCatalog
        {
            private int revision;

            public SceneInfo Resolve(string unityGuid, string scope) => SceneCatalog.Resolve(unityGuid, scope);

            public SceneCatalogSnapshot Read(string scope, IEnumerable<string> includeGuids)
            {
                var search = IsValidFolder(scope) ? AssetDatabase.FindAssets("t:Scene", new[] { scope }) : Array.Empty<string>();
                var scenes = search.Concat(includeGuids ?? Enumerable.Empty<string>())
                    .Where(guid => !string.IsNullOrEmpty(guid))
                    .Distinct(StringComparer.Ordinal)
                    .Select(guid => Resolve(guid, scope))
                    .OrderBy(scene => scene.Path, StringComparer.Ordinal)
                    .ThenBy(scene => scene.UnityGuid, StringComparer.Ordinal)
                    .ToArray();
                return new SceneCatalogSnapshot(++revision, Array.AsReadOnly(scenes));
            }
        }

        public static bool IsValidFolder(string folder)
        {
            return !string.IsNullOrEmpty(folder)
                && (folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal))
                && AssetDatabase.IsValidFolder(folder);
        }

        public static IReadOnlyList<SceneInfo> List(string folder)
        {
            return Reader.Read(folder, null).Scenes.Where(scene => scene.ScopeStatus == SceneStatus.Available).ToArray();
        }

        public static SceneInfo Resolve(string guid, string folder)
        {
            string path = string.IsNullOrEmpty(guid) ? string.Empty : AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(Path.GetExtension(path), ".unity", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets), guid, StringComparison.Ordinal)
                || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
            {
                return new SceneInfo(guid, string.Empty, SceneStatus.Missing, SceneOpenStatus.Unloaded);
            }

            SceneStatus status = !string.IsNullOrEmpty(folder) && path.StartsWith(folder + "/", StringComparison.Ordinal)
                ? SceneStatus.Available
                : SceneStatus.OutsideScope;
            Scene scene = SceneManager.GetSceneByPath(path);
            var open = scene.IsValid() && scene.isLoaded && !EditorSceneManager.IsPreviewScene(scene)
                && PrefabStageUtility.GetCurrentPrefabStage()?.scene != scene;
            return new SceneInfo(guid, path, status, open ? SceneOpenStatus.Loaded : SceneOpenStatus.Unloaded);
        }
    }

    internal sealed class SceneAssetChanges : AssetPostprocessor
    {
        internal static event Action Changed;
        private static bool queued;

        private static void OnPostprocessAllAssets(
            string[] imported, string[] deleted, string[] moved, string[] movedFrom, bool didDomainReload)
        {
            if (queued || !(didDomainReload || imported.Any(IsSceneOrFolder) || deleted.Any(IsSceneOrFolder)
                    || moved.Any(IsSceneOrFolder) || movedFrom.Any(IsSceneOrFolder)))
            {
                return;
            }

            queued = true;
            EditorApplication.delayCall += Notify;
        }

        private static bool IsSceneOrFolder(string path)
        {
            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                return false;

            return path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                || AssetDatabase.IsValidFolder(path)
                || !File.Exists(path);
        }

        private static void Notify()
        {
            queued = false;
            Changed?.Invoke();
        }
    }
}
