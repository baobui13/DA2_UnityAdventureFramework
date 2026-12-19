using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework
{
    // Owns the specific sceneLoaded handle even when the caller has already abandoned the operation.
    internal sealed class AdventureSceneLoad
    {
        private readonly string path;
        private readonly AsyncOperation operation;
        private bool abandoned;

        internal Scene Scene { get; private set; }
        internal bool IsDone => operation.isDone;

        internal AdventureSceneLoad(string path, Func<string, LoadSceneParameters, AsyncOperation> load)
        {
            this.path = path;
            SceneManager.sceneLoaded += OnSceneLoaded;
            try
            {
                operation = load(path, new LoadSceneParameters(LoadSceneMode.Additive)) ??
                    throw new InvalidOperationException($"Unity could not start loading {path}.");
                operation.completed += Completed;
            }
            catch
            {
                SceneManager.sceneLoaded -= OnSceneLoaded;
                throw;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Additive || !string.Equals(scene.path, path, StringComparison.OrdinalIgnoreCase))
                return;

            Scene = scene;
            SceneManager.sceneLoaded -= OnSceneLoaded;
        }

        private void Completed(AsyncOperation _)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (abandoned)
                UnloadAbandonedScene();
        }

        internal void Abandon()
        {
            abandoned = true;
            if (IsDone)
                UnloadAbandonedScene();
        }

        private void UnloadAbandonedScene()
        {
            var scene = Scene;
            Scene = default;
            if (!scene.IsValid() || !scene.isLoaded)
                return;

            foreach (var root in scene.GetRootGameObjects())
                root.SetActive(false);
            if (SceneManager.UnloadSceneAsync(scene) == null)
                Debug.LogError($"[SCENE_LATE_CLEANUP_FAILED] {scene.path}");
        }
    }
}
