using System;
using System.Collections.Generic;
using System.IO;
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
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!SceneCatalog.IsValidFolder(folder) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Choose a .prefab path under Assets.");

            if (File.Exists(path) || AssetDatabase.LoadMainAssetAtPath(path))
                throw new InvalidOperationException("An asset already exists at that path.");

            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GameObject root = ObjectFactory.CreateGameObject(
                    preview, HideFlags.None, Path.GetFileNameWithoutExtension(path));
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

        public static void ValidatePrefabAsset(GameObject prefab)
        {
            string path = AssetDatabase.GetAssetPath(prefab);
            if (!prefab || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)
                || AssetDatabase.LoadMainAssetAtPath(path) != prefab)
            {
                throw new InvalidOperationException("Choose a prefab asset from the Project window.");
            }
        }

        public static AdventureObjectIdentity Place(GameObject prefab, Scene scene, string name)
        {
            EnsureSceneEditable(scene);
            ValidatePrefabAsset(prefab);
            if (prefab.GetComponentInChildren<AdventureObjectIdentity>(true))
                throw new InvalidOperationException("Remove Adventure Object Identity from the prefab in Prefab Mode.");

            GameObject instance = PrefabUtility.InstantiatePrefab(prefab, scene) as GameObject;
            if (!instance)
                throw new InvalidOperationException("Unity could not place the prefab.");

            const string operation = "Place Adventure Object";
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            Undo.RegisterCreatedObjectUndo(instance, operation);
            try
            {
                if (!string.IsNullOrWhiteSpace(name))
                    RenameObject(instance, name.Trim(), operation);

                var identity = Undo.AddComponent<AdventureObjectIdentity>(instance);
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
            if (!scene.IsValid() || !scene.isLoaded || EditorSceneManager.IsPreviewScene(scene))
                throw new InvalidOperationException("Open the destination scene before editing its objects.");
        }

        private static void EnsureEditMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Object authoring is available in Edit Mode.");
        }
    }
}
