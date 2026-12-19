using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class ObjectIdentityValidator
    {
        internal static IEnumerable<(SceneId Id, string Path)> RegisteredScenes(GameConfig game) =>
            game.Scenes.Where(scene => scene != null)
                .Select(scene => (scene.SceneId, AssetDatabase.GUIDToAssetPath(scene.UnityGuid)));

        internal static IReadOnlyList<AdventureDiagnostic> Validate(GameConfig game, bool useSavedScenes = false)
        {
            var diagnostics = new List<AdventureDiagnostic>();
            var owners = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var assetPaths = new List<string>();
            if (game.BootstrapScene)
                assetPaths.Add(AssetDatabase.GetAssetPath(game.BootstrapScene));
            foreach (var scene in RegisteredScenes(game).Distinct())
            {
                if (string.IsNullOrEmpty(scene.Path))
                    continue; // Scene registration diagnostics belong to the scene validator.

                ScanScene(game.GameId, scene.Id, scene.Path, useSavedScenes, owners, diagnostics);
                assetPaths.Add(scene.Path);
            }

            foreach (var group in owners.Where(group => group.Value.Count > 1).OrderBy(group => group.Key, StringComparer.Ordinal))
                foreach (string locator in group.Value)
                    diagnostics.Add(new AdventureDiagnostic("OBJECT_ID_DUPLICATE", AdventureSeverity.Error,
                        $"Instance ID {group.Key} is shared by {group.Value.Count} objects in this game.", game.GameId,
                        "Object", group.Key, locator, "Choose the canonical instance, then repair the other IDs."));

            foreach (string path in AssetDatabase.GetDependencies(assetPaths.Distinct().ToArray())
                .Where(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.Ordinal))
                ValidatePrefab(path, game.GameId, diagnostics);
            return diagnostics;
        }

        private static void ScanScene(GameId gameId, SceneId sceneId, string path, bool useSavedScenes,
            Dictionary<string, List<string>> owners, List<AdventureDiagnostic> diagnostics)
        {
            Scene preview = default;
            try
            {
                var scene = SceneManager.GetSceneByPath(path);
                if (!SceneCatalog.IsLoadedScene(scene) || (useSavedScenes && scene.isDirty))
                    scene = preview = EditorSceneManager.OpenPreviewScene(path);
                var root = ObjectAuthoring.GetGameplayRoot(scene, sceneId);
                foreach (var identity in root.GetComponentsInChildren<AdventureObjectIdentity>(true))
                {
                    string locator = Locate(path, identity.transform);
                    string id = identity.InstanceId;
                    if (!ObjectAuthoring.IsValidId(id))
                    {
                        diagnostics.Add(new AdventureDiagnostic("OBJECT_ID_INVALID", AdventureSeverity.Error,
                            "The object needs a valid instance ID.", gameId, "Object", id, locator,
                            "Repair the ID on the scene instance."));
                        continue;
                    }

                    if (!owners.TryGetValue(id, out var locations))
                        owners.Add(id, locations = new List<string>());
                    locations.Add(locator);
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add(new AdventureDiagnostic("OBJECT_SCENE_SCAN_FAILED", AdventureSeverity.Error,
                    $"Could not inspect object IDs. {ex.Message}", gameId, "Scene", sceneId.ToString(), path));
            }
            finally
            {
                if (preview.IsValid())
                    EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static void ValidatePrefab(string path, GameId gameId, List<AdventureDiagnostic> diagnostics)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!prefab)
                return;

            foreach (var identity in prefab.GetComponentsInChildren<AdventureObjectIdentity>(true))
            {
                var source = PrefabUtility.GetCorrespondingObjectFromSource(identity);
                if (source && AssetDatabase.GetAssetPath(source) != path)
                    continue; // The dependency scan also visits the asset that defines the component.

                diagnostics.Add(new AdventureDiagnostic("OBJECT_ID_ON_PREFAB", AdventureSeverity.Error,
                    "Adventure Object Identity was serialized on a prefab. IDs belong to scene instances.",
                    gameId, "Prefab", identity.InstanceId, Locate(path, identity.transform),
                    "Remove Adventure Object Identity in Prefab Mode, then check affected scene instances."));
            }
        }

        internal static string Locate(string path, Transform item)
        {
            var segments = new Stack<string>();
            for (Transform current = item; current; current = current.parent)
                segments.Push($"{current.name}[{current.GetSiblingIndex()}]");
            return $"{path} :: {string.Join("/", segments)}";
        }
    }
}
