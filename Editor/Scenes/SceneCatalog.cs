using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal enum SceneStatus
    {
        Available,
        OutsideScope,
        Missing
    }

    internal readonly struct SceneInfo
    {
        public string Guid { get; }
        public string Path { get; }
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public SceneStatus Status { get; }

        public SceneInfo(string guid, string path, SceneStatus status)
        {
            Guid = guid;
            Path = path;
            Status = status;
        }
    }

    internal static class SceneCatalog
    {
        public static bool IsValidFolder(string folder)
        {
            return !string.IsNullOrEmpty(folder)
                && (folder == "Assets" || folder.StartsWith("Assets/", StringComparison.Ordinal))
                && AssetDatabase.IsValidFolder(folder);
        }

        public static IReadOnlyList<SceneInfo> List(string folder)
        {
            return AssetDatabase.FindAssets("t:Scene", new[] { folder })
                .Distinct()
                .Select(guid => Resolve(guid, folder))
                .Where(scene => scene.Status == SceneStatus.Available)
                .OrderBy(scene => scene.Path, StringComparer.Ordinal)
                .ToArray();
        }

        public static SceneInfo Resolve(string guid, string folder)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.Equals(Path.GetExtension(path), ".unity", StringComparison.OrdinalIgnoreCase)
                || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
            {
                return new SceneInfo(guid, string.Empty, SceneStatus.Missing);
            }

            SceneStatus status = path.StartsWith(folder + "/", StringComparison.Ordinal)
                ? SceneStatus.Available
                : SceneStatus.OutsideScope;
            return new SceneInfo(guid, path, status);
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
