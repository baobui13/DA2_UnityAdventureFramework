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
        internal static event Action<Scene> Changed;

        public static IReadOnlyList<AdventureObjectIdentity> List(Scene scene)
        {
            var objects = new List<AdventureObjectIdentity>();
            if (SceneCatalog.IsLoadedScene(scene))
            {
                foreach (GameObject root in scene.GetRootGameObjects())
                    objects.AddRange(root.GetComponentsInChildren<AdventureObjectIdentity>(true));
            }

            return objects;
        }

        public static IReadOnlyList<GameObject> ListSceneObjects(Scene scene)
        {
            var objects = new List<GameObject>();
            if (!SceneCatalog.IsLoadedScene(scene))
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

        public static IReadOnlyList<GameObject> ReadGameplayObjects(Scene scene, GameConfig game)
        {
            if (!SceneCatalog.IsLoadedScene(scene))
                return Array.Empty<GameObject>();

            Transform root;
            try { root = ResolveGameplayRoot(scene, game); }
            catch (InvalidOperationException) { return Array.Empty<GameObject>(); }
            return ReadCandidates(scene, root);
        }

        internal static IReadOnlyList<GameObject> ReadCandidates(Scene scene, Transform root)
        {
            var objects = new List<GameObject>();
            if (root)
            {
                foreach (Transform child in root)
                    AppendCandidates(child, false, objects);
            }
            else
            {
                foreach (var item in scene.GetRootGameObjects())
                    AppendCandidates(item.transform, false, objects);
            }
            return objects;
        }

        private static void AppendCandidates(Transform transform, bool insideManaged, List<GameObject> objects)
        {
            GameObject item = transform.gameObject;
            if ((item.hideFlags & (HideFlags.HideInHierarchy | HideFlags.DontSaveInEditor)) != 0)
                return;

            bool managed = item.GetComponent<AdventureObjectIdentity>();
            if (managed || (!insideManaged && !item.GetComponent<AdventureSceneEntry>()))
                objects.Add(item);

            foreach (Transform child in transform)
                AppendCandidates(child, insideManaged || managed, objects);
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
            EnsureSceneEditable(scene);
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
            EnsureSceneEditable(scene);
            return PlaceInstance(prefab, scene, name, GetGameplayRoot(scene, default));
        }

        internal static Transform GetGameplayRoot(Scene scene, SceneId expectedId)
        {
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
                AssignNewId(identity, resetRules: false);
                Undo.FlushUndoRecordObjects();
                MarkChanged(scene);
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

        public static AdventureObjectIdentity Register(GameObject target, Scene scene, GameConfig game = null,
            Action<AdventureObjectIdentity> onRegistered = null)
        {
            EnsureSceneEditable(scene);
            if (!target || target.scene != scene || EditorUtility.IsPersistent(target))
                throw new InvalidOperationException("Select a GameObject in the destination scene.");

            ValidateObject(target, game);
            var existing = target.GetComponent<AdventureObjectIdentity>();
            if (existing)
                return existing;

            return RunUndo("Register Adventure Object", () =>
            {
                var identity = Undo.AddComponent<AdventureObjectIdentity>(target);
                AssignNewId(identity, resetRules: false);
                onRegistered?.Invoke(identity);
                MarkChanged(scene);
                return identity;
            });
        }

        internal static bool HasRulesInSubtree(GameObject source) =>
            source && source.GetComponentsInChildren<ObjectBinding>(true).Any(binding => binding.RuleSet);

        public static AdventureObjectIdentity Duplicate(AdventureObjectIdentity source, GameConfig game = null) =>
            Duplicate(RequireIdentity(source), game).GetComponent<AdventureObjectIdentity>();

        public static GameObject Duplicate(GameObject source, GameConfig game = null)
        {
            ValidateObject(source, game);
            if (!source.GetComponent<AdventureObjectIdentity>())
                throw new InvalidOperationException("Register the object before duplicating it.");
            EnsureEditableSubtree(source, "duplicate");

            return RunUndo("Duplicate Adventure Object", () =>
            {
                GameObject copy = GameObjectUtility.DuplicateGameObject(source);
                if (!copy || copy.scene != source.scene || copy.transform.parent != source.transform.parent)
                    throw new InvalidOperationException("Unity could not duplicate the object under its original parent.");

                RekeyCopy(copy);

                MarkChanged(copy.scene);
                return copy;
            });
        }

        public static void Rename(AdventureObjectIdentity identity, string name) => Rename(RequireIdentity(identity), name);

        public static void Rename(GameObject target, string name)
        {
            ValidateObject(target, null);
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("Enter a name for the object.");

            RenameObject(target, name.Trim(), "Rename Adventure Object");
        }

        public static void Delete(AdventureObjectIdentity identity, GameConfig game = null) =>
            Delete(RequireIdentity(identity), game);

        public static void Delete(GameObject target, GameConfig game = null)
        {
            ValidateObject(target, game);
            EnsureEditableSubtree(target, "remove");
            Scene scene = target.scene;
            RunUndo("Remove Adventure Object", () =>
            {
                Undo.DestroyObjectImmediate(target);
                MarkChanged(scene);
                return true;
            });
        }

        internal static void SetDefaultState(AdventureObjectIdentity identity, GameConfig game, string value)
        {
            var target = RequireIdentity(identity);
            ValidateObject(target, game);
            string state = value?.Trim();
            if (string.IsNullOrEmpty(state)) throw new InvalidOperationException("Enter a default state.");
            if (state == identity.AuthoredDefaults.State.ToString()) return;
            using var data = new SerializedObject(identity);
            data.FindProperty("authoredDefaults.state.value").stringValue = state;
            if (data.ApplyModifiedProperties()) MarkChanged(target.scene);
        }

        public static void Move(AdventureObjectIdentity identity, GameConfig game, string destinationGuid)
        {
            if (!game)
                throw new InvalidOperationException("Choose a game with registered scenes before moving objects.");

            GameObject target = RequireIdentity(identity);
            ValidateObject(target, game);
            EnsureEditableSubtree(target, "move");

            Scene source = target.scene;
            var registration = new SceneRegistrationMap(game.Scenes).Find(destinationGuid)
                ?? throw new InvalidOperationException("Register the destination scene with this game first.");
            Scene destination = SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(registration.UnityGuid));
            EnsureSceneEditable(destination);
            Transform root = GetGameplayRoot(destination, registration.SceneId);
            if (destination == source)
                throw new InvalidOperationException("Choose a different destination scene.");
            if (PrefabUtility.IsPartOfPrefabInstance(root))
                throw new InvalidOperationException("The destination Gameplay root must be outside a prefab instance.");
            ValidateMoveBindings(target, game);

            const string operation = "Move Adventure Object to Scene";
            RunUndo(operation, () =>
            {
                Undo.SetTransformParent(target.transform, null, operation);
                if (target.transform.parent || target.scene != source)
                    throw new InvalidOperationException("Unity could not detach the object from its current parent.");
                Undo.MoveGameObjectToScene(target, destination, operation);
                Undo.SetTransformParent(target.transform, root, operation);
                if (target.scene != destination || target.transform.parent != root)
                    throw new InvalidOperationException("Unity could not attach the object to the destination Gameplay root.");
                MarkChanged(source);
                MarkChanged(destination);
                return true;
            });
        }

        private static void ValidateMoveBindings(GameObject target, GameConfig game)
        {
            bool CrossesBoundary(Component owner, Component reference) =>
                reference && owner.transform.IsChildOf(target.transform) != reference.transform.IsChildOf(target.transform);

            var identities = List(target.scene, game).ToLookup(item => item.InstanceId, StringComparer.OrdinalIgnoreCase);
            foreach (var root in target.scene.GetRootGameObjects())
            {
                foreach (var binding in root.GetComponentsInChildren<ObjectBinding>(true))
                    if (CrossesBoundary(binding, binding.VisualBinding) ||
                        identities[binding.TargetId].Any(item => CrossesBoundary(binding, item)))
                        throw new InvalidOperationException($"Move would separate {binding.name} from its target or visual binding.");
                foreach (var binding in root.GetComponentsInChildren<ObjectStateBinding>(true))
                    if (identities[binding.TargetId].Any(item => CrossesBoundary(binding, item)) ||
                        binding.Renderers.Any(item => CrossesBoundary(binding, item)) ||
                        binding.Colliders.Any(item => CrossesBoundary(binding, item)) ||
                        binding.Colliders2D.Any(item => CrossesBoundary(binding, item)))
                        throw new InvalidOperationException($"Move would separate {binding.name} from its target or presentation components.");
            }
        }

        public static bool IsValidId(string id) => Guid.TryParseExact(id, "N", out var parsed) && parsed != Guid.Empty;

        public static bool SameId(string first, string second) =>
            string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        public static IReadOnlyList<AdventureObjectIdentity> FindIdConflicts(
            AdventureObjectIdentity identity, GameConfig game)
        {
            if (!identity || !IsValidId(identity.InstanceId))
                return Array.Empty<AdventureObjectIdentity>();

            return ListLoadedIdentities(game, identity.gameObject.scene)
                .Where(other => other != identity && SameId(other.InstanceId, identity.InstanceId)).ToArray();
        }

        internal static IEnumerable<AdventureObjectIdentity> ListLoadedIdentities(GameConfig game, Scene fallback = default)
        {
            if (!game)
                return List(fallback, null);

            return game.Scenes.Where(item => item != null)
                .Select(item => SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(item.UnityGuid)))
                .Distinct().SelectMany(scene => List(scene, game));
        }

        public static void RepairId(AdventureObjectIdentity identity, GameConfig game = null,
            AdventureObjectIdentity canonical = null)
        {
            GameObject target = RequireIdentity(identity);
            ValidateObject(target, game);
            if (IsValidId(identity.InstanceId) && !FindIdConflicts(identity, game).Contains(canonical))
                throw new InvalidOperationException("Choose the other instance whose ID and inbound references should be kept.");

            RunUndo("Repair Adventure Object ID", () =>
            {
                AssignNewId(identity);
                MarkChanged(target.scene);
                return true;
            });
        }

        private static GameObject RequireIdentity(AdventureObjectIdentity identity) => identity
            ? identity.gameObject
            : throw new InvalidOperationException("Select an existing registered object.");

        private static void ValidateObject(GameObject target, GameConfig game)
        {
            if (!target || EditorUtility.IsPersistent(target))
                throw new InvalidOperationException("Select a GameObject in a loaded scene.");
            EnsureSceneEditable(target.scene);
            var root = ResolveGameplayRoot(target.scene, game);
            if (target.GetComponent<AdventureSceneEntry>() || (root &&
                (target.transform == root || !target.transform.IsChildOf(root))))
                throw new InvalidOperationException("Choose an object under the scene's Gameplay root.");
        }

        internal static Transform ResolveGameplayRoot(Scene scene, GameConfig game)
        {
            var registration = game
                ? new SceneRegistrationMap(game.Scenes).Find(AssetDatabase.AssetPathToGUID(scene.path))
                : null;
            if (game && registration == null)
                throw new InvalidOperationException("Register this scene with the game first.");
            return GetGameplayRoot(scene, registration?.SceneId ?? default);
        }

        public static IReadOnlyList<AdventureObjectIdentity> List(Scene scene, GameConfig game)
        {
            if (!SceneCatalog.IsLoadedScene(scene))
                return Array.Empty<AdventureObjectIdentity>();
            try
            {
                var root = ResolveGameplayRoot(scene, game);
                return root ? root.GetComponentsInChildren<AdventureObjectIdentity>(true)
                    .Where(identity => identity.transform != root).ToArray() : List(scene);
            }
            catch (InvalidOperationException)
            {
                return Array.Empty<AdventureObjectIdentity>();
            }
        }

        private static void EnsureEditableSubtree(GameObject target, string action)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(target)
                && !PrefabUtility.IsOutermostPrefabInstanceRoot(target)
                && !PrefabUtility.IsAddedGameObjectOverride(target))
                throw new InvalidOperationException($"Open the prefab to {action} an inherited child.");
        }

        private static T RunUndo<T>(string operation, Func<T> edit)
        {
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(operation);
            try
            {
                T result = edit();
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                return result;
            }
            catch
            {
                Undo.FlushUndoRecordObjects();
                Undo.RevertAllDownToGroup(group);
                throw;
            }
            finally
            {
                Undo.IncrementCurrentGroup();
            }
        }

        private static void RenameObject(GameObject instance, string name, string operation)
        {
            if (instance.name == name)
                return;

            Undo.RecordObject(instance, operation);
            instance.name = name;
            PrefabUtility.RecordPrefabInstancePropertyModifications(instance);
            MarkChanged(instance.scene);
        }

        private static void RekeyCopy(GameObject copy)
        {
            var identities = copy.GetComponentsInChildren<AdventureObjectIdentity>(true);
            var oldIds = identities.ToLookup(item => item.InstanceId, StringComparer.OrdinalIgnoreCase);
            // Resolve bindings before changing any ID. A binding can be on a sibling of its target.
            AdventureObjectIdentity Resolve(Component binding, string id)
            {
                var nearest = binding.GetComponentInParent<AdventureObjectIdentity>(true);
                if (nearest && (string.IsNullOrEmpty(id) || SameId(nearest.InstanceId, id)))
                    return nearest;
                var matches = oldIds[id].Take(2).ToArray();
                if (matches.Length == 1)
                    return matches[0];
                throw new InvalidOperationException($"The copied binding on {binding.name} needs a unique target inside the copied subtree.");
            }

            var rules = copy.GetComponentsInChildren<ObjectBinding>(true)
                .Select(binding => (binding, target: Resolve(binding, binding.TargetId))).ToArray();
            var states = copy.GetComponentsInChildren<ObjectStateBinding>(true)
                .Select(binding => (binding, target: Resolve(binding, binding.TargetId))).ToArray();
            foreach (var identity in identities)
                WriteNewId(identity);
            foreach (var (binding, target) in rules)
                Rebind(binding, target.InstanceId, clearRules: true);
            foreach (var (binding, target) in states)
                Rebind(binding, target.InstanceId, clearRules: false);
        }

        private static void AssignNewId(AdventureObjectIdentity identity, bool resetRules = true)
        {
            string previous = identity.InstanceId;
            WriteNewId(identity);
            string next = identity.InstanceId;

            foreach (var binding in identity.GetComponentsInChildren<ObjectBinding>(true))
                if (binding.GetComponentInParent<AdventureObjectIdentity>(true) == identity &&
                    (string.IsNullOrEmpty(binding.TargetId) || SameId(binding.TargetId, previous)))
                    Rebind(binding, next, clearRules: resetRules);
            foreach (var binding in identity.GetComponentsInChildren<ObjectStateBinding>(true))
                if (binding.GetComponentInParent<AdventureObjectIdentity>(true) == identity &&
                    (string.IsNullOrEmpty(binding.TargetId) || SameId(binding.TargetId, previous)))
                    Rebind(binding, next, clearRules: false);
        }

        private static void WriteNewId(AdventureObjectIdentity identity)
        {
            using var serialized = new SerializedObject(identity);
            serialized.FindProperty("instanceId").stringValue = Guid.NewGuid().ToString("N");
            serialized.ApplyModifiedProperties();
        }

        private static void Rebind(Component binding, string id, bool clearRules)
        {
            using var serialized = new SerializedObject(binding);
            serialized.FindProperty("targetId").stringValue = id;
            if (clearRules)
                serialized.FindProperty("ruleSet").objectReferenceValue = null;
            serialized.ApplyModifiedProperties();
        }

        private static void MarkChanged(Scene scene)
        {
            EditorSceneManager.MarkSceneDirty(scene);
            Changed?.Invoke(scene);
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
