using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class ObjectAuthoring
    {
        public static IReadOnlyList<AdventureObjectIdentity> List(Scene scene)
        {
            var objects = new List<AdventureObjectIdentity>();
            if (scene.IsValid() && scene.isLoaded)
            {
                foreach (GameObject root in scene.GetRootGameObjects())
                    objects.AddRange(root.GetComponentsInChildren<AdventureObjectIdentity>(true));
            }

            return objects;
        }

        public static IReadOnlyList<GameObject> ListSceneObjects(Scene scene)
        {
            var objects = new List<GameObject>();
            if (!scene.IsValid() || !scene.isLoaded || EditorSceneManager.IsPreviewScene(scene))
                return objects;

            foreach (GameObject root in scene.GetRootGameObjects())
                AppendVisibleObjects(root.transform, objects);
            return objects;
        }

        private static void AppendVisibleObjects(Transform transform, List<GameObject> objects)
        {
            GameObject item = transform.gameObject;
            if ((item.hideFlags & (HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor)) != 0)
                return;

            objects.Add(item);
            foreach (Transform child in transform)
                AppendVisibleObjects(child, objects);
        }

        public static GameObject CreatePrefab(string path)
        {
            EnsureEditMode();
            path = path?.Replace('\\', '/');
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string fileName = Path.GetFileName(path);
            string name = Path.GetFileNameWithoutExtension(path);
            if (!SceneCatalog.IsValidFolder(folder) || folder.Split('/').Any(segment => segment is "." or "..") ||
                !string.Equals(Path.GetExtension(path), ".prefab", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(name) || name[0] == '.' || name[^1] is '.' or ' ' ||
                name.IndexOfAny("<>:\\|?*\"".ToCharArray()) >= 0 || name.Any(char.IsControl))
            {
                throw new InvalidOperationException("Choose a valid .prefab name and folder under Assets.");
            }

            if (Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Any(entry =>
                string.Equals(entry, fileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(entry, fileName + ".meta", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("An asset already exists at that path.");
            }

            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = ObjectFactory.CreateGameObject(
                    preview, HideFlags.None, name);
                GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, path, out bool success);
                if (!success || !prefab)
                    throw new InvalidOperationException("Unity could not save the prefab.");
                return prefab;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        public static void EditPrefab(PrefabRef reference)
        {
            EnsureEditMode();
            var prefab = PrefabCatalog.Resolve(reference);
            string path = AssetDatabase.GetAssetPath(prefab);
            if (!prefab || !path.StartsWith("Assets/", StringComparison.Ordinal) || !AssetDatabase.IsOpenForEdit(prefab))
                throw new InvalidOperationException("Choose an editable prefab under Assets.");
            if (PrefabStageUtility.OpenPrefab(path) == null)
                throw new InvalidOperationException("Unity could not open the prefab in Prefab Mode.");
        }

        public static AdventureObjectIdentity Place(PrefabRef reference, GameConfig game, string sceneGuid, string name)
        {
            var info = SceneCatalog.Resolve(sceneGuid, "Assets");
            if (!game || info.ScopeStatus != SceneStatus.Available || info.OpenStatus != SceneOpenStatus.Loaded)
                throw new InvalidOperationException("Open a registered gameplay scene additively before placing objects.");

            var registration = new SceneRegistrationMap(game.Scenes).Find(info.UnityGuid);
            if (registration == null)
                throw new InvalidOperationException("Register the destination scene with this game first.");

            var scene = SceneManager.GetSceneByPath(info.Path);
            var root = GetGameplayRoot(scene, registration.SceneId);
            var prefab = PrefabCatalog.Resolve(reference);
            if (!prefab)
                throw new InvalidOperationException("The selected prefab asset is unavailable.");

            return PlaceInstance(prefab, scene, name, root);
        }

        // Older workspaces can place objects into ordinary scenes before adding a GameConfig.
        public static AdventureObjectIdentity Place(GameObject prefab, Scene scene, string name)
        {
            PrefabCatalog.GetReference(prefab);
            return PlaceInstance(prefab, scene, name, GetGameplayRoot(scene, default));
        }

        private static Transform GetGameplayRoot(Scene scene, SceneId expectedId)
        {
            EnsureSceneEditable(scene);
            var entries = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();
            if (entries.Length == 0 && !expectedId.IsValid)
                return null;

            var entry = entries.Length == 1 ? entries[0] : null;
            var root = entry ? entry.GameplayRoot : null;
            if (!entry || !entry.SceneId.IsValid || (expectedId.IsValid && entry.SceneId != expectedId) ||
                !root || root.scene != scene || root.transform.parent || entry.transform.IsChildOf(root.transform))
            {
                throw new InvalidOperationException("Run Setup Gameplay Scene to configure the destination's Gameplay root.");
            }

            return root.transform;
        }

        private static AdventureObjectIdentity PlaceInstance(GameObject prefab, Scene scene, string name, Transform root)
        {
            if (prefab.GetComponentInChildren<AdventureObjectIdentity>(true))
                throw new InvalidOperationException("Remove Adventure Object Identity from the prefab in Prefab Mode.");

            bool requiresParent = root;
            const string operation = "Place Adventure Object";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            try
            {
                GameObject instance = PrefabUtility.InstantiatePrefab(prefab, scene) as GameObject;
                if (!instance)
                    throw new InvalidOperationException("Unity could not place the prefab.");
                Undo.RegisterCreatedObjectUndo(instance, operation);
                if (requiresParent && root)
                    Undo.SetTransformParent(instance.transform, root, operation);
                if (instance.scene != scene || (requiresParent && (!root || instance.transform.parent != root)))
                    throw new InvalidOperationException("Unity could not attach the prefab to the destination gameplay root.");

                if (!string.IsNullOrWhiteSpace(name))
                    RenameObject(instance, name.Trim(), operation);

                var identity = Undo.AddComponent<AdventureObjectIdentity>(instance);
                AssignNewId(identity);
                Undo.FlushUndoRecordObjects();
                EditorSceneManager.MarkSceneDirty(scene);
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
                return identity;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        public static AdventureObjectIdentity Register(GameObject target, Scene scene)
        {
            EnsureSceneEditable(scene);
            if (!target || target.scene != scene || EditorUtility.IsPersistent(target))
                throw new InvalidOperationException("Select a GameObject in the destination scene.");

            var existing = target.GetComponent<AdventureObjectIdentity>();
            if (existing)
                return existing;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Register Adventure Object");
            try
            {
                var identity = Undo.AddComponent<AdventureObjectIdentity>(target);
                AssignNewId(identity);
                EditorSceneManager.MarkSceneDirty(scene);
                Undo.CollapseUndoOperations(group);
                return identity;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        public static AdventureObjectIdentity Duplicate(AdventureObjectIdentity source) =>
            Duplicate(source.gameObject).GetComponent<AdventureObjectIdentity>();

        public static GameObject Duplicate(GameObject source)
        {
            EnsureSceneEditable(source.scene);
            const string operation = "Duplicate Adventure Object";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            try
            {
                GameObject copy = GameObjectUtility.DuplicateGameObject(source);
                if (!copy)
                    throw new InvalidOperationException("Unity could not duplicate the object.");

                foreach (var identity in copy.GetComponentsInChildren<AdventureObjectIdentity>(true))
                    AssignNewId(identity);

                EditorSceneManager.MarkSceneDirty(copy.scene);
                Undo.CollapseUndoOperations(group);
                return copy;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        public static void Rename(AdventureObjectIdentity identity, string name) => Rename(identity.gameObject, name);

        public static void Rename(GameObject target, string name)
        {
            EnsureSceneEditable(target.scene);
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("Enter a name for the object.");

            RenameObject(target, name.Trim(), "Rename Adventure Object");
        }

        public static void Delete(AdventureObjectIdentity identity) => Delete(identity.gameObject);

        public static void Delete(GameObject target)
        {
            Scene scene = target.scene;
            EnsureSceneEditable(scene);
            if (PrefabUtility.IsPartOfPrefabInstance(target)
                && !PrefabUtility.IsOutermostPrefabInstanceRoot(target)
                && !PrefabUtility.IsAddedGameObjectOverride(target))
            {
                throw new InvalidOperationException("Edit the prefab to remove one of its inherited children.");
            }

            Undo.DestroyObjectImmediate(target);
            EditorSceneManager.MarkSceneDirty(scene);
        }

        public static void RepairId(AdventureObjectIdentity identity)
        {
            EnsureSceneEditable(identity.gameObject.scene);
            Undo.SetCurrentGroupName("Repair Adventure Object ID");
            AssignNewId(identity);
            EditorSceneManager.MarkSceneDirty(identity.gameObject.scene);
        }

        private static void RenameObject(GameObject instance, string name, string operation)
        {
            if (instance.name == name)
                return;

            Undo.RecordObject(instance, operation);
            instance.name = name;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
            EditorSceneManager.MarkSceneDirty(instance.scene);
        }

        private static void AssignNewId(AdventureObjectIdentity identity)
        {
            using var serialized = new SerializedObject(identity);
            serialized.FindProperty("instanceId").stringValue = Guid.NewGuid().ToString("N");
            serialized.ApplyModifiedProperties();
        }

        private static void EnsureSceneEditable(Scene scene)
        {
            EnsureEditMode();
            if (!SceneCatalog.IsLoadedScene(scene) || PrefabStageUtility.GetCurrentPrefabStage() != null)
                throw new InvalidOperationException("Open the destination scene and exit Prefab Mode before editing its objects.");
        }

        private static void EnsureEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Object authoring is available in Edit Mode.");
        }
    }
}
