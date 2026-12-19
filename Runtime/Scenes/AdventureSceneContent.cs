using System;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework
{
    internal sealed class AdventureSceneContent
    {
        internal Scene Scene { get; }
        internal GameObject Root { get; }
        internal Camera Camera { get; }
        internal SceneObjectRegistry Registry { get; }
        private readonly AdventureSceneEntry entry;

        internal AdventureSceneContent(Scene scene, SceneId expected)
        {
            if (!scene.IsValid() || !scene.isLoaded)
                throw new InvalidOperationException("Unity did not return a loaded destination scene.");

            var roots = scene.GetRootGameObjects();
            var entries = roots.SelectMany(root => root.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();
            if (entries.Length != 1 || entries[0].SceneId != expected)
                throw new InvalidOperationException("The destination Scene Entry does not match the requested Scene ID.");
            entry = entries[0];
            if (!SceneObjectRegistry.TryCreate(entry, out var registry, out var diagnostic))
                throw new InvalidOperationException(diagnostic.Message);

            Camera = GetStagedCamera(entry);
            Scene = scene;
            Root = entry.GameplayRoot;
            Registry = registry;
        }

        // The Editor validates the same camera, listener and adapter layout before building.
        internal static Camera GetStagedCamera(AdventureSceneEntry entry)
        {
            var gameplayRoot = entry.GameplayRoot;
            if (!gameplayRoot || gameplayRoot.activeSelf)
                throw new InvalidOperationException("The gameplay root must be stored inactive.");

            foreach (var root in entry.gameObject.scene.GetRootGameObjects())
            {
                if (root == gameplayRoot)
                    continue;
                foreach (var component in root.GetComponentsInChildren<Component>(true))
                    if (component is not Transform && component != entry)
                        throw new InvalidOperationException("Only Scene Entry metadata may live outside the gameplay root.");
            }

            if (gameplayRoot.GetComponentInChildren<AdventureBootstrap>(true))
                throw new InvalidOperationException("A gameplay scene cannot own a Bootstrap.");
            if (entry.Bindings.Any(binding => !binding || !binding.transform.IsChildOf(gameplayRoot.transform)))
                throw new InvalidOperationException("Scene Entry bindings must resolve inside the gameplay root.");

            var cameras = gameplayRoot.GetComponentsInChildren<Camera>(true).Where(camera => camera.enabled).ToArray();
            var listeners = gameplayRoot.GetComponentsInChildren<AudioListener>(true).Count(listener => listener.enabled);
            if (cameras.Length != 1 || listeners != 1)
                throw new InvalidOperationException("A gameplay root needs one enabled Camera and one enabled AudioListener.");

            return cameras[0];
        }

        internal bool IsReady => Scene.IsValid() && Scene.isLoaded && SceneManager.GetActiveScene() == Scene &&
            Root && Root.activeInHierarchy && Camera && Camera.isActiveAndEnabled &&
            Root.GetComponentsInChildren<AudioListener>().Count(listener => listener.isActiveAndEnabled) == 1 &&
            entry && entry.Bindings.All(binding => binding && binding.gameObject.activeInHierarchy &&
                (binding is not Behaviour behaviour || behaviour.isActiveAndEnabled));
    }
}
