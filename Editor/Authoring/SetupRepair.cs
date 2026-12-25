using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class SetupRepair
    {
        private readonly List<(string path, Action<Scene> edit)> edits = new();
        internal string Summary => string.Join("\n", edits.Select(edit => edit.path));

        internal static T[] Components<T>(Scene scene) where T : Component =>
            scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<T>(true)).ToArray();

        internal static void Inspect(string path, Action<Scene> inspect)
        {
            if (string.IsNullOrEmpty(path) || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                throw new InvalidOperationException("Relink the missing scene.");
            if (SceneManager.GetSceneByPath(path).isDirty)
                throw new InvalidOperationException($"Save changes in {path} first.");
            SavedSceneScanner.Inspect(path, true, inspect);
        }

        internal static SetupRepair Plan(GameConfig game, bool devices, bool menu, PanelSettings panel)
        {
            var plan = new SetupRepair();
            if (devices && game.EntrySceneId.IsValid)
                plan.Add(game, GameSetup.ResolveEntry(game), scene => RepairDevices(scene, game.EntrySceneId));
            if (menu && game.BootstrapScene)
                plan.Add(game, AssetDatabase.GetAssetPath(game.BootstrapScene), scene => RepairMenu(scene, panel));
            return plan;
        }

        private void Add(GameConfig game, string path, Func<Scene, bool> repair)
        {
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                throw new InvalidOperationException("Relink the missing scene.");
            bool needed;
            // Inspect additions in an isolated copy, including when the asset is already open.
            if (SceneManager.GetSceneByPath(path).isDirty)
                throw new InvalidOperationException("Resolve missing or dirty scenes before repair.");
            var preview = EditorSceneManager.OpenPreviewScene(path);
            try
            {
                needed = repair(preview);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
            if (!needed)
                return;
            if (!GameCatalogCompiler.IsRuntimeAssetPath(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !AssetDatabase.IsOpenForEdit(path) || new System.IO.FileInfo(path).IsReadOnly)
                throw new InvalidOperationException($"Make {path} writable.");
            string guid = AssetDatabase.AssetPathToGUID(path);
            foreach (string id in AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" }))
            {
                var other = AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GUIDToAssetPath(id));
                if (other && other != game && (AssetDatabase.GetAssetPath(other.BootstrapScene) == path ||
                    other.Scenes.Any(item => item != null && item.UnityGuid == guid)))
                    throw new InvalidOperationException($"{path} is shared with {AssetDatabase.GetAssetPath(other)}.");
            }
            edits.Add((path, scene => repair(scene)));
        }

        internal void Apply(List<string> changes)
        {
            if (edits.Count == 0)
                return;
            const string operation = "Repair Adventure Setup";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            var selection = Selection.objects;
            var active = SceneManager.GetActiveScene();
            try
            {
                foreach (var (path, edit) in edits)
                {
                    var scene = SceneManager.GetSceneByPath(path);
                    bool opened = !scene.isLoaded;
                    if (opened)
                        scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                    try
                    {
                        if (scene.isDirty)
                            throw new InvalidOperationException($"Save {path} first.");
                        edit(scene);
                        if (!EditorSceneManager.SaveScene(scene))
                            throw new InvalidOperationException($"Cannot save {path}.");
                        changes.Add(path);
                    }
                    finally
                    {
                        if (opened && !EditorSceneManager.CloseScene(scene, true))
                            throw new InvalidOperationException($"Cannot close {path}.");
                    }
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
                if (active.isLoaded && SceneManager.GetActiveScene() != active)
                    SceneManager.SetActiveScene(active);
                Selection.objects = selection;
            }
        }

        internal static AdventureSceneEntry Entry(Scene scene, SceneId expected)
        {
            var entry = Components<AdventureSceneEntry>(scene).Single();
            var root = entry.GameplayRoot;
            if (entry.SceneId != expected || !root || root.activeSelf || root.scene != scene || root.transform.parent ||
                entry.Bindings.Any(binding => !binding || !binding.transform.IsChildOf(root.transform)))
                throw new InvalidOperationException("Check Entry identity, inactive Gameplay root and bindings.");
            return entry;
        }

        internal static T Device<T>(Scene scene, Transform root) where T : Behaviour
        {
            var devices = Components<T>(scene);
            if (devices.Length > 1)
                throw new InvalidOperationException($"SETUP_DEVICE_MULTIPLE: {typeof(T).Name}");
            if (devices.Length == 0)
                return null;
            var device = devices[0];
            if (!device.transform.IsChildOf(root))
                throw new InvalidOperationException($"SETUP_DEVICE_OUTSIDE: {device.name}");
            for (var current = device.transform; current != root; current = current.parent)
                if (!current.gameObject.activeSelf)
                    throw new InvalidOperationException($"SETUP_DEVICE_INACTIVE: {current.name}");
            if (!device.enabled)
                throw new InvalidOperationException($"SETUP_DEVICE_INACTIVE: {typeof(T).Name}");
            return device;
        }

        private static bool RepairDevices(Scene scene, SceneId expected)
        {
            var entry = Entry(scene, expected);
            var root = entry.GameplayRoot.transform;
            var camera = Device<Camera>(scene, root);
            var listener = Device<AudioListener>(scene, root);
            bool undo = !EditorSceneManager.IsPreviewScene(scene);
            var additions = new List<Component>();
            if (!camera)
            {
                var device = new GameObject("Main Camera");
                SceneManager.MoveGameObjectToScene(device, scene);
                device.transform.SetParent(root, false);
                device.transform.localPosition = Vector3.back * 10;
                camera = device.AddComponent<Camera>();
                camera.orthographic = true;
                if (undo)
                    Undo.RegisterCreatedObjectUndo(device, "Create gameplay camera");
                additions.Add(camera);
            }
            if (!listener)
            {
                if (PrefabUtility.IsPartOfPrefabInstance(camera))
                    throw new InvalidOperationException("Add the listener to the prefab manually.");
                additions.Add(undo ? Undo.AddComponent<AudioListener>(camera.gameObject)
                    : camera.gameObject.AddComponent<AudioListener>());
            }
            if (additions.Count > 0)
            {
                using var serialized = new SerializedObject(entry);
                var bindings = serialized.FindProperty("bindings");
                foreach (var component in additions)
                {
                    int index = bindings.arraySize++;
                    bindings.GetArrayElementAtIndex(index).objectReferenceValue = component;
                }
                if (undo)
                    serialized.ApplyModifiedProperties();
                else
                    serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AdventureSceneContent.GetStagedCamera(entry);
            return additions.Count > 0;
        }

        internal static void CheckPanel(PanelSettings panel)
        {
            if (!panel || !panel.themeStyleSheet || !AssetDatabase.Contains(panel) ||
                !GameCatalogCompiler.IsRuntimeAssetPath(AssetDatabase.GetAssetPath(panel.themeStyleSheet)) || !GameCatalogCompiler.IsRuntimeAssetPath(AssetDatabase.GetAssetPath(panel)) ||
                EditorUtility.IsDirty(panel))
                throw new InvalidOperationException("Choose a saved runtime panel with a theme and check Bootstrap.");
        }

        private static bool RepairMenu(Scene scene, PanelSettings panel)
        {
            var bootstrap = Components<AdventureBootstrap>(scene).Single();
            var document = Components<UIDocument>(scene).SingleOrDefault();
            if (!bootstrap.isActiveAndEnabled || (document && (document.gameObject != bootstrap.gameObject || !document.enabled)))
                throw new InvalidOperationException("SETUP_UI_INVALID: Check the Bootstrap document.");
            if (document && document.panelSettings)
            {
                if (!document.panelSettings.themeStyleSheet)
                    throw new InvalidOperationException("SETUP_THEME_MISSING: Restore the panel theme.");
                return false;
            }
            CheckPanel(panel);
            if (PrefabUtility.IsPartOfPrefabInstance(bootstrap))
                throw new InvalidOperationException("Repair the Bootstrap prefab manually.");
            bool undo = !EditorSceneManager.IsPreviewScene(scene);
            if (!document)
                document = undo ? Undo.AddComponent<UIDocument>(bootstrap.gameObject)
                    : bootstrap.gameObject.AddComponent<UIDocument>();
            if (undo)
                Undo.RecordObject(document, "Assign menu panel");
            document.panelSettings = panel;
            return true;
        }
    }
}
