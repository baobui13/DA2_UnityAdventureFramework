using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class GameplaySceneCommands
    {
        private static int revision;

        public static CommandResult<SceneRegistration> Register(GameConfig game, string guid)
        {
            const string step = "Register Scene";
            if (!TryReadMap(game, out var map, out var error))
                return Reject(game, step, guid, error);

            var info = SceneCatalog.Resolve(guid, "Assets");
            if (!CanRegister(game, info))
                return Reject(game, step, guid, "Choose a gameplay scene under Assets that is separate from the bootstrap.");
            var registration = map.Find(info.UnityGuid);
            if (registration != null)
                return new(CommandStatus.Success, registration, revision);
            if (!InspectReplacement(info, default, out var existingId, out error))
                return Reject(game, step, guid, error);

            if (existingId.IsValid && map.Find(existingId) != null)
                return Reject(game, step, guid, "This Scene Entry ID already belongs to another registered scene.");

            registration = new SceneRegistration(existingId.IsValid ? existingId : SceneId.New(), info.UnityGuid, info.Name);
            return SaveRegistration(game, registration, step, () => game.AddScene(registration));
        }

        public static CommandResult<SceneRegistration> SetEntry(GameConfig game, string guid, Action<GameConfig> save = null)
        {
            const string step = "Set as Entry";
            if (!TryReadMap(game, out var map, out var error))
                return Reject(game, step, guid, error);

            var target = map.Find(guid);
            var info = SceneCatalog.Resolve(guid, "Assets");
            if (target == null || !CanRegister(game, info) || map.Find(target.SceneId) != target)
                return Reject(game, step, guid, "Choose a registered gameplay scene.");

            if (!AssetDatabase.IsOpenForEdit(game) || new FileInfo(AssetDatabase.GetAssetPath(game)).IsReadOnly)
                return Reject(game, step, guid, "Check out GameConfig before changing Entry.");
            var loaded = SceneManager.GetSceneByPath(info.Path);
            if (SceneCatalog.IsLoadedScene(loaded) && loaded.isDirty)
                return Reject(game, step, guid, "Save the target scene first.");

            Scene preview = default;
            try
            {
                preview = EditorSceneManager.OpenPreviewScene(info.Path);
                var entries = Entries(preview);
                if (entries.Length != 1 || entries[0].SceneId != target.SceneId || !ValidEntry(entries[0]))
                    return Reject(game, step, guid, "Repair the target Scene Entry and gameplay bindings.");
                ObjectAuthoring.GetGameplayRoot(preview, target.SceneId);
                AdventureSceneContent.GetStagedCamera(entries[0]);
            }
            catch (Exception ex)
            {
                return Reject(game, step, guid, ex.Message);
            }
            finally
            {
                if (preview.IsValid())
                    EditorSceneManager.ClosePreviewScene(preview);
            }

            if (game.EntrySceneId == target.SceneId)
                return new(CommandStatus.Success, target, revision);
            if (AssetDatabase.GUIDToAssetPath(guid) != info.Path || !TryReadMap(game, out var current, out error) ||
                current.Find(guid)?.SceneId != target.SceneId)
                return Reject(game, step, guid, "The registration changed. Refresh and try again.");
            return SaveRegistration(game, target, step, () => game.SetEntry(target.SceneId), save);
        }

        public static CommandResult<SceneRegistration> Unregister(GameConfig game, SceneId id)
        {
            const string step = "Unregister Scene";
            if (!TryReadMap(game, out var map, out var error))
                return Reject(game, step, id.ToString(), error);
            var registration = map.Find(id);
            if (registration == null || id == game.EntrySceneId)
                return Reject(game, step, id.ToString(), "Choose a registered scene that is separate from the game's entry scene.");

            if (SceneCatalog.Resolve(registration.UnityGuid, "Assets").Status == SceneStatus.Missing &&
                !SceneImpact.IsMissing(registration.UnityGuid))
                return Reject(game, step, registration.UnityGuid, "Resolve the conflicting asset before unregistering.");
            if (SceneImpact.IsMissing(registration.UnityGuid))
            {
                try
                {
                    var impact = SceneImpact.MissingRegistration(game, registration.UnityGuid);
                    if (impact.Blockers.Length != 0 || impact.DirtySources.Length != 0)
                        return Reject(game, step, registration.UnityGuid, "Resolve references or save dirty sources first. " +
                            string.Join("\n", impact.Blockers));
                }
                catch (Exception ex)
                {
                    return Reject(game, step, registration.UnityGuid, ex.Message);
                }
            }
            return SaveRegistration(game, registration, step, () => game.RemoveScene(registration));
        }

        internal static CommandResult<SceneRegistration> Clean(CanvasWorkspace canvas, SceneImpact preview,
            Func<SceneImpact, bool> confirm, Action<UnityEngine.Object> save = null)
        {
            const string step = "Clean Missing Record";
            var game = canvas ? canvas.Game : null;
            string guid = preview?.Guid;
            var affected = new List<UnityEngine.Object>();
            int undoGroup = -1;
            try
            {
                if (!canvas || preview == null || !preview.Missing || !SceneImpact.IsMissing(guid) ||
                    canvas.Find(guid) == null || canvas.Find(guid).Status != SceneStatus.Missing ||
                    canvas.SchemaVersion != CanvasWorkspace.CurrentSchemaVersion || !SceneAssetCommands.CanEdit)
                    return Reject(game, step, guid, "Refresh and choose a verified missing scene in the current workspace schema.");
                if (preview.Blockers.Length != 0)
                    return Reject(game, step, guid, string.Join("\n", preview.Blockers));
                if (!confirm(preview))
                    return new(CommandStatus.Cancelled, revision: revision, step: step);
                preview.Verify(canvas);
                if (preview.Registration != null) affected.Add(game);
                affected.Add(canvas);
                foreach (var asset in affected)
                {
                    var path = AssetDatabase.GetAssetPath(asset);
                    if (!path.StartsWith("Assets/", StringComparison.Ordinal) || !File.Exists(path) ||
                        new FileInfo(path).IsReadOnly || !AssetDatabase.IsOpenForEdit(asset))
                        return Reject(game, step, guid, "Check out the asset and try again: " + path);
                }

                BeginUndo(step, out undoGroup);
                Undo.RegisterCompleteObjectUndo(affected.ToArray(), step);
                if (preview.Registration != null)
                {
                    var registration = new SceneRegistrationMap(game.Scenes).Find(guid);
                    if (registration?.SceneId != preview.Registration.SceneId || registration.SceneId == game.EntrySceneId)
                        throw new InvalidOperationException("Scene registration changed. Refresh.");
                    game.RemoveScene(registration);
                }
                canvas.RemoveMissing(guid);
                var warnings = game ? GameValidator.Validate(game).Diagnostics
                    .Where(d => d.Code.StartsWith("CONTENT_MIGRATION", StringComparison.Ordinal))
                    .Select(d => d.Message).ToArray() : Array.Empty<string>();
                foreach (var asset in affected)
                {
                    if (!SceneImpact.IsMissing(guid)) throw new InvalidOperationException("Scene restored during Clean.");
                    EditorUtility.SetDirty(asset);
                    if (save == null) AssetDatabase.SaveAssetIfDirty(asset);
                    else save(asset);
                    if (EditorUtility.IsDirty(asset))
                        throw new IOException("Could not save " + AssetDatabase.GetAssetPath(asset));
                }
                if (!SceneImpact.IsMissing(guid) || canvas.Find(guid) != null ||
                    game && game.Scenes.Any(scene => scene.UnityGuid == guid))
                    throw new InvalidOperationException("Refresh the workspace and registrations.");
                Undo.CollapseUndoOperations(undoGroup);
                return new(CommandStatus.Success, preview.Registration, ++revision, step,
                    changes: affected.Select(AssetDatabase.GetAssetPath).Concat(warnings));
            }
            catch (Exception ex)
            {
                if (undoGroup < 0) return Reject(game, step, guid, ex.Message);
                var failed = new List<string>();
                try { Undo.RevertAllDownToGroup(undoGroup); }
                catch (Exception rollback)
                {
                    return Error(game, CommandStatus.PartialSuccess, step, guid, ex.Message + " Restore " +
                        string.Join(", ", affected.Select(AssetDatabase.GetAssetPath)) + ": " + rollback.Message);
                }
                foreach (var asset in affected)
                {
                    try
                    {
                        EditorUtility.SetDirty(asset);
                        AssetDatabase.SaveAssetIfDirty(asset);
                        if (!EditorUtility.IsDirty(asset)) continue;
                    }
                    catch (Exception recovery) { failed.Add(recovery.Message); }
                    failed.Add(AssetDatabase.GetAssetPath(asset));
                }
                return failed.Count == 0 ? Error(game, CommandStatus.Failed, step, guid, ex.Message + " Changes reverted.")
                    : Error(game, CommandStatus.PartialSuccess, step, guid, ex.Message + " Restore and refresh " + string.Join(", ", failed));
            }
        }

        public static CommandResult<SceneRegistration> Relink(GameConfig game, SceneId id, string replacementGuid,
            Func<SceneRegistration, SceneInfo, bool> confirm)
        {
            const string step = "Relink Scene";
            if (!TryReadMap(game, out var map, out var error))
                return Reject(game, step, id.ToString(), error);
            var registration = map.Find(id);
            var replacement = SceneCatalog.Resolve(replacementGuid, "Assets");
            if (registration == null || SceneCatalog.Resolve(registration.UnityGuid, "Assets").ScopeStatus != SceneStatus.Missing)
                return Reject(game, step, id.ToString(), "Choose a missing scene registration to relink.");
            if (!CanRegister(game, replacement) || map.Find(replacement.UnityGuid) != null)
                return Reject(game, step, replacementGuid, "Choose an unregistered gameplay scene under Assets.");
            if (!confirm(registration, replacement))
                return new(CommandStatus.Cancelled, registration, revision, step);
            if (!TryReadMap(game, out map, out error))
                return Reject(game, step, id.ToString(), error);
            var current = map.Find(id);
            var target = SceneCatalog.Resolve(replacement.UnityGuid, "Assets");
            if (current == null || current.UnityGuid != registration.UnityGuid ||
                SceneCatalog.Resolve(current.UnityGuid, "Assets").ScopeStatus != SceneStatus.Missing ||
                target.Path != replacement.Path || !CanRegister(game, target) || map.Find(target.UnityGuid) != null)
            {
                return Reject(game, step, replacementGuid, "The scene or registration changed. Refresh and try again.");
            }

            if (!InspectReplacement(target, id, out _, out error))
                return Reject(game, step, replacementGuid, error);

            var updated = new SceneRegistration(id, target.UnityGuid, current.DisplayName);
            return SaveRegistration(game, updated, step, () => game.ReplaceScene(current, updated));
        }

        public static CommandResult<SceneRegistration> Setup(GameConfig game, string guid, GameObject selectedRoot = null)
        {
            const string step = "Setup Gameplay Scene";
            if (!TryGetScene(game, guid, out var registration, out var scene, out var entry, out var error))
                return Reject(game, step, guid, error);

            var existingRoot = entry ? entry.GameplayRoot : null;
            var root = selectedRoot ? selectedRoot : existingRoot;
            if (root && (root.scene != scene || root.transform.parent || (entry &&
                    (entry.gameObject == root || entry.transform.IsChildOf(root.transform)))))
            {
                return Reject(game, step, guid, "Choose a top-level GameObject in the scene, separate from the Scene Entry.");
            }

            var roots = scene.GetRootGameObjects();
            var gameplayRoots = roots.Where(candidate => candidate != root &&
                (candidate == existingRoot ||
                    candidate.GetComponentsInChildren<Component>(true).Any(IsSceneBinding))).ToArray();
            if (entry && gameplayRoots.Any(candidate => entry.transform.IsChildOf(candidate.transform)))
                return Reject(game, step, guid, "Move the Scene Entry to a separate hierarchy before setup.");

            return EditScene(game, registration, scene, step, () =>
            {
                if (!root)
                    root = CreateRoot(scene, "Gameplay", step);
                if (!entry)
                    entry = Undo.AddComponent<AdventureSceneEntry>(CreateRoot(scene, "Adventure Scene Entry", step));
                SetActive(root, false, step);
                foreach (var candidate in gameplayRoots)
                {
                    Undo.SetTransformParent(candidate.transform, root.transform, step);
                    // The previous root now inherits the active state from its new parent.
                    if (candidate == existingRoot)
                        SetActive(candidate, true, step);
                }

                var bindings = root.GetComponentsInChildren<Component>(true).Where(IsSceneBinding).ToArray();
                using var serialized = new SerializedObject(entry);
                // Write the existing SceneId schema, including when reusing a template entry.
                serialized.FindProperty("sceneId").FindPropertyRelative("value").stringValue = registration.SceneId.ToString();
                serialized.FindProperty("gameplayRoot").objectReferenceValue = root;
                var fields = serialized.FindProperty("bindings");
                fields.arraySize = bindings.Length;
                for (int index = 0; index < bindings.Length; index++)
                    fields.GetArrayElementAtIndex(index).objectReferenceValue = bindings[index];
                serialized.ApplyModifiedProperties();
            });
        }

        public static CommandResult<SceneRegistration> SetArtMode(GameConfig game, string guid, bool editArt)
        {
            string step = editArt ? "Edit Scene Art" : "Prepare for Play";
            if (!TryGetScene(game, guid, out var registration, out var scene, out var entry, out var error))
                return Reject(game, step, guid, error);
            if (!entry || !ValidEntry(entry))
                return Reject(game, step, guid, "Run Setup Gameplay Scene to configure the Scene Entry and its bindings.");
            if (entry.GameplayRoot.activeSelf == editArt)
                return new(CommandStatus.Success, registration, revision);

            return EditScene(game, registration, scene, step, () => SetActive(entry.GameplayRoot, editArt, step));
        }

        private static bool TryGetScene(GameConfig game, string guid, out SceneRegistration registration,
            out Scene scene, out AdventureSceneEntry entry, out string error)
        {
            registration = null;
            scene = default;
            entry = null;
            if (!TryReadMap(game, out var map, out error))
                return false;
            var info = SceneCatalog.Resolve(guid, "Assets");
            registration = map.Find(info.UnityGuid);
            if (registration == null || !CanRegister(game, info) || info.OpenStatus != SceneOpenStatus.Loaded)
            {
                error = "Register and open the gameplay scene additively first.";
                return false;
            }

            scene = SceneManager.GetSceneByPath(info.Path);
            var entries = Entries(scene);
            if (entries.Length > 1 || (entries.Length == 1 && entries[0].SceneId.IsValid &&
                    entries[0].SceneId != registration.SceneId))
            {
                error = "Resolve conflicting Scene Entries before editing this scene.";
                return false;
            }

            entry = entries.SingleOrDefault();
            return true;
        }

        private static bool TryReadMap(GameConfig game, out SceneRegistrationMap map, out string error)
        {
            map = null;
            if (!SceneAssetCommands.CanEdit || !game || !game.GameId.IsValid ||
                !AssetDatabase.GetAssetPath(game).StartsWith("Assets/", StringComparison.Ordinal))
            {
                error = "Choose a saved GameConfig and work in Edit Mode outside Prefab Mode.";
                return false;
            }
            try
            {
                map = new SceneRegistrationMap(game.Scenes);
                error = null;
                return true;
            }
            catch (InvalidOperationException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool CanRegister(GameConfig game, SceneInfo info) =>
            info.ScopeStatus == SceneStatus.Available && info.Path != AssetDatabase.GetAssetPath(game.BootstrapScene)
            && !info.Path.Split('/').Any(segment => segment.Equals("Editor", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase));

        private static bool InspectReplacement(SceneInfo info, SceneId id, out SceneId existingId, out string error)
        {
            existingId = default;
            Scene preview = default;
            try
            {
                var scene = SceneManager.GetSceneByPath(info.Path);
                if (!SceneCatalog.IsLoadedScene(scene))
                    scene = preview = EditorSceneManager.OpenPreviewScene(info.Path);
                var entries = Entries(scene);
                if (entries.Length > 1 || (entries.Length == 1 && entries[0].SceneId.IsValid &&
                    (!ValidEntry(entries[0]) || (id.IsValid && entries[0].SceneId != id))))
                {
                    error = "Resolve the target scene's conflicting entry or invalid gameplay bindings first.";
                    return false;
                }

                existingId = entries.SingleOrDefault()?.SceneId ?? default;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = $"Unity could not inspect {info.Path}. {ex.Message}";
                return false;
            }
            finally
            {
                if (preview.IsValid())
                    EditorSceneManager.ClosePreviewScene(preview);
            }
        }

        private static AdventureSceneEntry[] Entries(Scene scene) => scene.GetRootGameObjects()
            .SelectMany(root => root.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();

        private static bool ValidEntry(AdventureSceneEntry entry)
        {
            var root = entry.GameplayRoot;
            return entry.SceneId.IsValid && root && root.scene == entry.gameObject.scene && !root.transform.parent &&
                entry.gameObject != root && !entry.transform.IsChildOf(root.transform)
                && entry.Bindings.All(binding => binding && binding.gameObject.scene == root.scene
                    && binding.transform.IsChildOf(root.transform));
        }

        private static bool IsSceneBinding(Component component) =>
            component is Camera or AudioListener or AudioSource or Collider or Collider2D or PlayerInput or AdventureObjectIdentity;

        private static GameObject CreateRoot(Scene scene, string name, string step)
        {
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, name);
            Undo.RegisterCreatedObjectUndo(root, step);
            return root;
        }

        private static void SetActive(GameObject root, bool value, string step)
        {
            Undo.RecordObject(root, step);
            root.SetActive(value);
            PrefabUtility.RecordPrefabInstancePropertyModifications(root);
        }

        private static CommandResult<SceneRegistration> SaveRegistration(GameConfig game, SceneRegistration registration,
            string step, Action change, Action<GameConfig> save = null)
        {
            BeginUndo(step, out int group);
            try
            {
                Undo.RegisterCompleteObjectUndo(game, step);
                change();
                EditorUtility.SetDirty(game);
                if (save == null) AssetDatabase.SaveAssetIfDirty(game);
                else save(game);
                if (EditorUtility.IsDirty(game) || step == "Set as Entry" && game.EntrySceneId != registration.SceneId)
                    throw new InvalidOperationException("Unity did not save GameConfig.");
                Undo.CollapseUndoOperations(group);
                return new(CommandStatus.Success, registration, ++revision,
                    changes: new[] { AssetDatabase.GetAssetPath(game) });
            }
            catch (Exception ex)
            {
                Undo.RevertAllDownToGroup(group);
                return Error(game, CommandStatus.Failed, step, registration.UnityGuid, ex.Message);
            }
        }

        private static CommandResult<SceneRegistration> EditScene(GameConfig game, SceneRegistration registration,
            Scene scene, string step, Action change)
        {
            BeginUndo(step, out int group);
            try
            {
                change();
                EditorSceneManager.MarkSceneDirty(scene);
                Undo.CollapseUndoOperations(group);
                return new(CommandStatus.Success, registration, ++revision, changes: new[] { scene.path });
            }
            catch (Exception ex)
            {
                Undo.RevertAllDownToGroup(group);
                return Error(game, CommandStatus.Failed, step, registration.UnityGuid, ex.Message);
            }
        }

        private static void BeginUndo(string step, out int group)
        {
            Undo.IncrementCurrentGroup();
            group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(step);
        }

        private static CommandResult<SceneRegistration> Reject(GameConfig game, string step, string guid, string message) =>
            Error(game, CommandStatus.Rejected, step, guid, message);

        private static CommandResult<SceneRegistration> Error(GameConfig game, CommandStatus status, string step,
            string guid, string message) =>
            new(status, revision: revision, step: step,
                diagnostic: new AdventureDiagnostic("GAMEPLAY_SCENE_" + status.ToString().ToUpperInvariant(),
                    AdventureSeverity.Error, message, game ? game.GameId : default, "Scene", guid, guid));
    }
}
