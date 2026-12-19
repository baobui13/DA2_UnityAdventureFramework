using System;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class SavedSceneScanner
    {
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
