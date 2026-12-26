using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal enum DirtySceneChoice { Save, Cancel, DontSave }

    internal static class SceneAssetCommands
    {
        private static readonly char[] PortableInvalidCharacters = "<>:\\|?*\"".ToCharArray();
        private static int revision;

        public static string CreateNumbered(string folder) => RequireSuccess(CreateNumberedScene(folder));

        public static CommandResult<string> CreateNumberedScene(string folder)
        {
            if (!CanEdit || !SceneCatalog.IsValidFolder(folder))
                return Rejected(null, "Create", "Choose a folder under Assets in Edit Mode.");

            var filenames = new HashSet<string>(Directory.EnumerateFileSystemEntries(folder)
                .Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            for (int index = 1; ; index++)
            {
                string name = FormattableString.Invariant($"scene{index}");
                if (!filenames.Contains(name + ".unity") && !filenames.Contains(name + ".unity.meta"))
                    return CreateScene(folder, name);
            }
        }

        public static string Create(string folder, string name) => RequireSuccess(CreateScene(folder, name));
        public static void Rename(SceneInfo info, string name) => RequireSuccess(Rename(info.UnityGuid, name));
        public static void Open(SceneInfo info) => RequireSuccess(OpenAdditive(info.UnityGuid));
        public static bool MoveToTrash(SceneInfo info)
        {
            var result = Trash(info.UnityGuid, ConfirmTrash);
            return result.Status != CommandStatus.Cancelled && RequireSuccess(result) != null;
        }

        public static CommandResult<string> CreateScene(string folder, string name)
        {
            if (!CanEdit || !SceneCatalog.IsValidFolder(folder) || !TryGetName(name, out name))
                return Rejected(null, "Create", "Choose a valid scene name and a folder under Assets in Edit Mode.");

            string path = $"{folder}/{name}.unity";
            if (HasCollision(path))
                return Rejected(null, "Create", $"An asset already exists at {path}.");

            string guid = null;
            try
            {
                const string template = "Packages/com.da2.adventure-framework/Editor/Scenes/EmptyScene.unity";
                if (!AssetDatabase.CopyAsset(template, path))
                    throw new InvalidOperationException($"Unity could not create {path} from the empty scene template.");

                guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (string.IsNullOrEmpty(guid))
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                }

                if (SceneCatalog.Resolve(guid, folder).ScopeStatus != SceneStatus.Available)
                    throw new InvalidOperationException($"Unity could not resolve the saved scene at {path}.");

                return Success(guid, path);
            }
            catch (Exception ex)
            {
                guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                return Failure(guid, "Create", ex.Message, File.Exists(path) ? path : null);
            }
        }

        public static CommandResult<string> OpenAdditive(string guid, bool makeActive = false)
        {
            if (!TryResolve(guid, out var info))
                return Rejected(guid, "Open Additive", "Choose an existing scene under Assets in Edit Mode.");

            var scene = SceneManager.GetSceneByPath(info.Path);
            bool loaded = SceneCatalog.IsLoadedScene(scene);
            try
            {
                if (!loaded)
                    scene = EditorSceneManager.OpenScene(info.Path, OpenSceneMode.Additive);
                if (!SceneCatalog.IsLoadedScene(scene))
                    throw new InvalidOperationException($"Unity could not open {info.Path}.");
                if (makeActive && SceneManager.GetActiveScene() != scene && !SceneManager.SetActiveScene(scene))
                    throw new InvalidOperationException($"Unity could not activate {info.Path}.");

                return loaded && !makeActive ? new(CommandStatus.Success, info.UnityGuid, revision)
                    : Success(info.UnityGuid, info.Path);
            }
            catch (Exception ex)
            {
                return Failure(info.UnityGuid, "Open Additive", ex.Message,
                    !loaded && SceneCatalog.IsLoadedScene(scene) ? info.Path : null);
            }
        }

        public static CommandResult<string> Rename(string guid, string name,
            Func<Scene, DirtySceneChoice> chooseDirty = null, Func<Scene, bool> save = null)
        {
            if (!TryResolve(guid, out var info) || !TryGetName(name, out name))
                return Rejected(guid, "Rename", "Choose an existing scene and a valid name in Edit Mode.");

            return Relocate(info, $"{Path.GetDirectoryName(info.Path)}/{name}.unity".Replace('\\', '/'),
                "Rename", chooseDirty, save);
        }

        public static CommandResult<string> Move(string guid, string folder,
            Func<Scene, DirtySceneChoice> chooseDirty = null, Func<Scene, bool> save = null)
        {
            if (!TryResolve(guid, out var info) || !SceneCatalog.IsValidFolder(folder))
                return Rejected(guid, "Move", "Choose an existing scene and a destination folder under Assets in Edit Mode.");

            return Relocate(info, $"{folder}/{Path.GetFileName(info.Path)}", "Move", chooseDirty, save);
        }

        private static CommandResult<string> Relocate(SceneInfo info, string destination, string step,
            Func<Scene, DirtySceneChoice> chooseDirty, Func<Scene, bool> save)
        {
            string guid = info.UnityGuid;
            if (string.Equals(destination, info.Path, StringComparison.Ordinal))
                return new(CommandStatus.Success, guid, revision);
            if (HasCollision(destination, info.Path))
                return Rejected(guid, step, $"An asset already exists at {destination}.");

            try
            {
                var pending = ResolveDirty(info, step, false, chooseDirty, save);
                if (pending != null)
                    return pending;
                if (!TryResolve(guid, out var current) || current.Path != info.Path || HasCollision(destination, info.Path))
                    return Rejected(guid, step, "The source or destination changed. Refresh and try again.");

                string error = AssetDatabase.MoveAsset(info.Path, destination);
                if (!string.IsNullOrEmpty(error))
                    throw new InvalidOperationException(error);
                if (SceneCatalog.Resolve(guid, "Assets").Path != destination)
                    return Failure(guid, step, "Unity moved the scene but the updated path could not be verified.", destination);

                return Success(guid, destination);
            }
            catch (Exception ex)
            {
                string updated = SceneCatalog.Resolve(guid, "Assets").Path;
                return Failure(guid, step, ex.Message, updated == destination ? destination : null);
            }
        }

        public static CommandResult<string> Trash(string guid, Func<SceneInfo, bool> confirm,
            Func<Scene, DirtySceneChoice> chooseDirty = null, Func<Scene, bool> save = null,
            Action afterTrash = null, Action beforeTrash = null, Func<string, bool> moveToTrash = null)
        {
            const string step = "Trash";
            if (!TryResolve(guid, out var info))
                return Rejected(guid, step, "Choose an existing scene under Assets in Edit Mode.");

            bool closed = false;
            bool wasActive = false;
            bool trashed = false;
            try
            {
                if (!confirm(info))
                    return new(CommandStatus.Cancelled, info.UnityGuid, revision, step);
                if (!TryResolve(guid, out var current) || current.Path != info.Path)
                    return Rejected(guid, step, "The scene changed. Refresh and try again.");

                var scene = SceneManager.GetSceneByPath(info.Path);
                if (SceneCatalog.IsLoadedScene(scene) && SceneManager.loadedSceneCount <= 1)
                    return Rejected(guid, step, "Open another scene before deleting the last loaded scene.");

                var pending = ResolveDirty(info, step, beforeTrash == null, chooseDirty, save);
                if (pending != null)
                    return pending;
                if (!TryResolve(guid, out current) || current.Path != info.Path)
                    return Rejected(guid, step, "The scene changed. Refresh and try again.");

                scene = SceneManager.GetSceneByPath(info.Path);
                if (SceneCatalog.IsLoadedScene(scene))
                {
                    wasActive = SceneManager.GetActiveScene() == scene;
                    closed = EditorSceneManager.CloseScene(scene, true);
                    if (!closed)
                        throw new InvalidOperationException("Unity could not close the scene.");
                }

                // Scene close callbacks can move the asset or put another scene at its old path.
                if (!TryResolve(guid, out current) || current.Path != info.Path)
                    throw new InvalidOperationException("The scene changed while closing. Refresh and try again.");

                beforeTrash?.Invoke();
                if (!TryResolve(guid, out current) || current.Path != info.Path ||
                    SceneCatalog.IsLoadedScene(SceneManager.GetSceneByPath(info.Path)))
                    throw new InvalidOperationException("The scene was reopened or moved. Scan again.");
                trashed = moveToTrash == null ? AssetDatabase.MoveAssetToTrash(current.Path) : moveToTrash(current.Path);
                if (!trashed)
                    throw new InvalidOperationException($"Unity could not move {info.Path} to the trash.");

                afterTrash?.Invoke();
                if (SceneCatalog.Resolve(guid, "Assets").ScopeStatus != SceneStatus.Missing)
                    throw new InvalidOperationException("Unity moved the scene to trash but the catalog still resolves it.");
                return Success(info.UnityGuid, info.Path);
            }
            catch (Exception ex)
            {
                if (trashed)
                    return Failure(info.UnityGuid, "Refresh after Trash", ex.Message + (beforeTrash == null ? "" :
                        " Refresh the Canvas or restore the scene and its original .meta."), info.Path);
                if (closed && OpenAdditive(guid, wasActive).Status != CommandStatus.Success)
                    return Failure(info.UnityGuid, "Restore scene after Trash failure", ex.Message, info.Path);
                return Failure(info.UnityGuid, step, ex.Message);
            }
        }

        private static CommandResult<string> ResolveDirty(SceneInfo info, string step, bool canDiscard,
            Func<Scene, DirtySceneChoice> choose, Func<Scene, bool> save)
        {
            var scene = SceneManager.GetSceneByPath(info.Path);
            if (!SceneCatalog.IsLoadedScene(scene) || !scene.isDirty)
                return null;

            var choice = (choose ?? ChooseDirty)(scene);
            if (choice == DirtySceneChoice.Cancel)
                return new(CommandStatus.Cancelled, info.UnityGuid, revision, step);
            if (choice == DirtySceneChoice.DontSave)
                return canDiscard ? null : Rejected(info.UnityGuid, step, "Save scene changes before continuing.");

            bool saved = save != null ? save(scene) : EditorSceneManager.SaveScene(scene);
            if (!saved)
                return Failure(info.UnityGuid, "Save", $"Unity could not save {info.Path}.");
            if (!scene.IsValid() || scene.isDirty)
                return Rejected(info.UnityGuid, "Save", "The scene is still dirty after Save.");
            return null;
        }

        private static DirtySceneChoice ChooseDirty(Scene scene) =>
            (DirtySceneChoice)EditorUtility.DisplayDialogComplex("Unsaved Scene",
                $"Save the changes to {scene.path}?", "Save", "Cancel", "Don't Save");

        public static bool ConfirmTrash(SceneInfo scene) =>
            EditorUtility.DisplayDialog("Move Scene to Trash", $"Move this scene to the trash?\n\n{scene.Path}",
                "Move to Trash", "Cancel");

        internal static bool CanEdit => !EditorApplication.isPlayingOrWillChangePlaymode
            && PrefabStageUtility.GetCurrentPrefabStage() == null;

        private static bool TryResolve(string guid, out SceneInfo info)
        {
            info = SceneCatalog.Resolve(guid, "Assets");
            return CanEdit && info.ScopeStatus == SceneStatus.Available;
        }

        private static bool HasCollision(string path, string source = null)
        {
            var folder = Path.GetDirectoryName(path);
            string name = Path.GetFileName(path);
            return Directory.EnumerateFileSystemEntries(folder).Any(entry =>
            {
                string normalized = entry.Replace('\\', '/');
                return normalized != source && normalized != source + ".meta" &&
                    (string.Equals(Path.GetFileName(entry), name, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(Path.GetFileName(entry), name + ".meta", StringComparison.OrdinalIgnoreCase));
            });
        }

        private static bool TryGetName(string input, out string name)
        {
            name = input?.Trim() ?? string.Empty;
            if (name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                name = name[..^6].TrimEnd();
            return name.Length > 0 && name[0] != '.' && name[^1] != '.' &&
                name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                name.IndexOfAny(PortableInvalidCharacters) < 0 && !name.Any(char.IsControl);
        }

        internal static string RequireSuccess(CommandResult<string> result)
        {
            if (result.Status != CommandStatus.Success)
                throw new InvalidOperationException(result.Diagnostic?.Message ?? $"Scene command {result.Status}.");
            return result.Value;
        }

        private static CommandResult<string> Success(string guid, string path) =>
            new(CommandStatus.Success, guid, ++revision, changes: new[] { path });

        private static CommandResult<string> Rejected(string guid, string step, string message) =>
            new(CommandStatus.Rejected, guid, revision, step,
                Diagnostic("SCENE_COMMAND_REJECTED", guid, guid, message));

        private static CommandResult<string> Failure(string guid, string step, string message, string changedPath = null) =>
            new(changedPath == null ? CommandStatus.Failed : CommandStatus.PartialSuccess, guid,
                changedPath == null ? revision : ++revision, step,
                Diagnostic(changedPath == null ? "SCENE_COMMAND_FAILED" : "SCENE_COMMAND_PARTIAL",
                    guid, changedPath ?? guid, message, changedPath == null ? null : "Refresh"),
                changedPath == null ? null : new[] { changedPath });

        private static AdventureDiagnostic Diagnostic(string code, string guid, string locator, string message,
            string fix = null) =>
            new(code, AdventureSeverity.Error, message, default, "Scene", guid, locator, fix);
    }
}
