using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class SavedSceneScanner
    {
        // Copy only stable values before the preview closes.
        internal static Dictionary<string, string> Points(AdventureSceneEntry entry, Action<string> report = null)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var cameras = entry.GameplayRoot ? entry.GameplayRoot.GetComponentsInChildren<Camera>(true)
                .Where(c => c.enabled).ToArray() : Array.Empty<Camera>();
            var view = cameras.Length == 1 ? cameras[0].transform : null;
            string playerError = entry.PlayerError(view);
            if (playerError != null) report?.Invoke(playerError);
            for (int i = 0; i < entry.Points.Count; i++)
            {
                var point = entry.Points[i];
                if (entry.PointError(i, view) is string error)
                    report?.Invoke($"points[{i}] ({point?.Id}) · {error}");
                else if (playerError == null)
                    result.Add(point.Id, point.Label);
            }
            return result;
        }

        internal static void Inspect(string path, bool requireSavedScene, Action<Scene> inspect)
        {
            var open = SceneManager.GetSceneByPath(path);
            if (SceneCatalog.IsLoadedScene(open) && (!requireSavedScene || !open.isDirty))
            {
                inspect(open);
                return;
            }

            var preview = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                if (!preview.IsValid() || !preview.isLoaded)
                    throw new InvalidOperationException($"Could not load the saved scene at {path}.");
                inspect(preview);
            }
            finally
            {
                if (preview.IsValid() && !EditorSceneManager.ClosePreviewScene(preview))
                    throw new InvalidOperationException($"Could not close the preview scene at {path}.");
            }
        }
    }
}
