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
    internal static class GameSetup
    {
        private static readonly char[] InvalidNameCharacters = "<>:\\|?*\"/".ToCharArray();
        private static int revision;

        internal static CommandResult<GameConfig> Create(string parent, string name, Action beforeBootstrap = null) =>
            CreateChecked(parent, name, true, beforeBootstrap: beforeBootstrap);

        internal static CommandResult<GameConfig> CreateBlank(string parent, string name, Setup2DMode devices, SetupUIMode ui)
        {
            if (devices == Setup2DMode.Legacy || ui == SetupUIMode.Legacy)
                return Reject(null, parent, "INVALID_GAME_SETUP", "Choose the 2D and UI options for the new game.");
            return CreateChecked(parent, name, true, devices: devices, ui: ui);
        }

        internal static CommandResult<GameConfig> CreateChecked(string parent, string name, bool confirmed,
            Action<string> beforeWrite = null, Action beforeBootstrap = null,
            Setup2DMode devices = Setup2DMode.Legacy, SetupUIMode ui = SetupUIMode.Legacy,
            Action<string> afterSceneSave = null, GameTemplate template = GameTemplate.Blank)
        {
            if (!confirmed)
                return new(CommandStatus.Cancelled, revision: revision);

            if (!Enum.IsDefined(typeof(GameTemplate), template) ||
                (template != GameTemplate.Blank && (devices != Setup2DMode.Minimal || ui != SetupUIMode.Default)))
                return Reject(null, parent, "INVALID_GAME_SETUP", "Interactive templates require Minimal 2D and Default UI.");

            bool legacy = devices == Setup2DMode.Legacy && ui == SetupUIMode.Legacy;
            if (!legacy && (devices is not (Setup2DMode.Minimal or Setup2DMode.Manual) ||
                ui is not (SetupUIMode.Default or SetupUIMode.SelfManaged)))
                return Reject(null, parent, "INVALID_GAME_SETUP", "Choose valid 2D and UI options.");

            name = name?.Trim();
            if (string.IsNullOrEmpty(name) || name.StartsWith(".") || name.EndsWith(".") ||
                name.IndexOfAny(InvalidNameCharacters) >= 0 || name.Any(char.IsControl))
                return Reject(null, parent, "INVALID_GAME_NAME", "Enter a valid game folder name.");

            if (string.IsNullOrWhiteSpace(parent))
                parent = "Assets";
            string folder = $"{parent}/{name}";
            var changes = new List<string>();
            GameConfig config = null;
            string step = "Check game folder";
            try
            {
                var blocked = CheckEditMode(null, folder);
                if (blocked != null)
                    return blocked;
                if (!IsRuntimeFolder(folder) || !IsWritableFolder(parent))
                    return Reject(null, parent, "INVALID_GAME_FOLDER",
                        "Choose a writable folder under Assets outside Editor and StreamingAssets.");
                if (Exists(folder))
                    return Reject(null, folder, "GAME_PATH_IN_USE", "The game folder already exists. Choose another name or open its GameConfig.");

                foreach (string file in GameTemplates.Files(template, ui == SetupUIMode.Default))
                    EnsureAvailable($"{folder}/{file}");

                step = "Create game folder";
                beforeWrite?.Invoke(step);
                CreateFolder(parent, name, changes);
                step = "Create GameConfig";
                beforeWrite?.Invoke(step);
                config = ScriptableObject.CreateInstance<GameConfig>();
                config.Initialize(name, devices, ui);
                CreateAsset(config, $"{folder}/GameConfig.asset", changes);
                return Complete(config, folder, changes, beforeBootstrap, afterSceneSave: afterSceneSave, template: template, beforeWrite: beforeWrite);
            }
            catch (Exception ex)
            {
                if (config && !AssetDatabase.Contains(config))
                {
                    UnityEngine.Object.DestroyImmediate(config);
                    config = null;
                }
                return Failure(config, folder, step, ex, changes);
            }
        }

        internal static CommandResult<CanvasWorkspace> Open(GameConfig game)
        {
            string path = AssetDatabase.GetAssetPath(game);
            if (!IsGameAsset(game, path))
                return new(CommandStatus.Rejected, diagnostic: Diagnostic(game, path, "INVALID_GAME_CONFIG", "Select a saved GameConfig."));

            var workspace = FindWorkspace(game);
            if (!IsComplete(game, workspace, out _))
                return new(CommandStatus.Rejected, diagnostic: Diagnostic(game, path, "GAME_SETUP_INCOMPLETE",
                    "Game setup is incomplete. Run Repair Setup.", "Repair Setup"));

            return new(CommandStatus.Success, workspace, revision);
        }

        internal static CommandResult<GameConfig> Repair(GameConfig game) =>
            Repair(game, game && game.Setup2D == Setup2DMode.Minimal, game && game.SetupUI == SetupUIMode.Default);

        internal static CommandResult<GameConfig> Repair(GameConfig game, bool devices, bool menu,
            UnityEngine.UIElements.PanelSettings panel = null)
        {
            string path = AssetDatabase.GetAssetPath(game);
            if (!IsGameAsset(game, path))
                return Reject(game, path, "INVALID_GAME_CONFIG", "Select a saved GameConfig with a valid game ID.");
            var blocked = CheckEditMode(game, path);
            if (blocked != null)
                return blocked;
            string folder = Path.GetDirectoryName(path).Replace('\\', '/');
            if (!Enum.IsDefined(typeof(Setup2DMode), game.Setup2D) || !Enum.IsDefined(typeof(SetupUIMode), game.SetupUI))
                return Reject(game, path, "INVALID_GAME_SETUP", "Unknown setup mode. Check the GameConfig version.");
            var changes = new List<string>();
            try
            {
                if (!IsRuntimeFolder(folder) || !IsWritableFolder(folder))
                    return Reject(game, path, "INVALID_GAME_FOLDER",
                        "Use a writable GameConfig folder outside Editor and StreamingAssets before repair.");
                if (!CanSave(game))
                    return Reject(game, path, "GAME_CONFIG_LOCKED", "Save GameConfig and make it writable before repair.");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return Failure(game, path, "Check game folder", ex, changes);
            }
            try
            {
                var plan = SetupRepair.Plan(game, devices, menu, panel);
                string panelPath = null;
                if (!game.BootstrapScene && menu && panel)
                {
                    SetupRepair.CheckPanel(panel);
                    panelPath = AssetDatabase.GetAssetPath(panel);
                }
                return Complete(game, folder, changes, null, plan, selectedPanel: panelPath);
            }
            catch (Exception error)
            {
                return Reject(game, path, "GAME_SETUP_CONFLICT", error.Message);
            }
        }

        private static CommandResult<GameConfig> Complete(GameConfig game, string folder, List<string> changes,
            Action beforeBootstrap, SetupRepair plan = null, Action<string> afterSceneSave = null,
            string selectedPanel = null, GameTemplate template = GameTemplate.Blank, Action<string> beforeWrite = null)
        {
            string step = "Check game setup";
            string configGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(game));
            GameConfig ReloadConfig() => AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GUIDToAssetPath(configGuid));
            try
            {
                var workspace = FindWorkspace(game);
                string entryPath = ResolveEntry(game);
                string scenesFolder = $"{folder}/Scenes";
                string editorFolder = $"{folder}/Editor";
                bool needsPanel = !game.BootstrapScene && selectedPanel == null && game.SetupUI == SetupUIMode.Default;
                string uiFolder = $"{folder}/UI";
                string bootstrapPath = $"{folder}/Bootstrap.unity";
                string templatePath = $"{scenesFolder}/Entry.unity";
                string contentPath = $"{folder}/ContentConfig.asset";
                string workspacePath = $"{editorFolder}/AdventureWorkspace.asset";

                // Repair must reject conflicts before writing. Create may already own a folder and config.
                CommandResult<GameConfig> Blocked(string path, string message) =>
                    changes.Count == 0
                        ? Reject(game, path, "GAME_SETUP_CONFLICT", message)
                        : Failure(game, path, step, new InvalidOperationException(message), changes);

                if (game.ContentVersion < 1 || (game.EntrySceneId.IsValid && string.IsNullOrEmpty(entryPath)) ||
                    (!game.EntrySceneId.IsValid && game.Scenes.Count != 0))
                    return Blocked(AssetDatabase.GetAssetPath(game),
                        "The game has invalid content version or a broken entry registration.");

                if (workspace && !SceneCatalog.IsValidFolder(workspace.Folder) && !CanSave(workspace))
                    return Blocked(AssetDatabase.GetAssetPath(workspace), "Save the workspace and make it writable before repair.");

                if (!game.EntrySceneId.IsValid && !CanUseFolder(scenesFolder))
                    return Blocked(scenesFolder, $"Choose a writable folder or resolve the conflict at {scenesFolder}.");
                if (!workspace && !CanUseFolder(editorFolder))
                    return Blocked(editorFolder, $"Choose a writable folder or resolve the conflict at {editorFolder}.");

                if (needsPanel && !CanUseFolder(uiFolder))
                    return Blocked(uiFolder, $"Choose a writable folder or resolve the conflict at {uiFolder}.");

                foreach (var path in new[]
                {
                    game.BootstrapScene ? null : bootstrapPath,
                    needsPanel ? BootstrapSetup.ThemePath(uiFolder) : null,
                    needsPanel ? BootstrapSetup.PanelPath(uiFolder) : null,
                    game.ContentConfig ? null : contentPath,
                    workspace ? null : workspacePath,
                    game.EntrySceneId.IsValid ? null : templatePath
                })
                {
                    if (path != null && Exists(path))
                        return Blocked(path, $"An unlinked asset already exists at {path}.");
                }

                step = "Repair existing scenes";
                plan?.Apply(changes);
                if (!game.BootstrapScene)
                {
                    string panelPath = selectedPanel;
                    if (needsPanel)
                    {
                        step = "Create default UI";
                        EnsureFolder(folder, "UI", changes);
                        panelPath = BootstrapSetup.CreatePanel(uiFolder, changes);
                    }
                    step = "Create bootstrap scene";
                    beforeBootstrap?.Invoke();
                    SaveScene(bootstrapPath, () => BootstrapSetup.Populate(panelPath), changes);
                    afterSceneSave?.Invoke(bootstrapPath);
                    game = ReloadConfig();
                    game.AssignBootstrap(AssetDatabase.LoadAssetAtPath<SceneAsset>(bootstrapPath));
                    Save(game);
                }

                step = "Create gameplay template";
                if (!game.EntrySceneId.IsValid)
                {
                    EnsureFolder(folder, "Scenes", changes);
                    var id = SceneId.New();
                    var devices = game.Setup2D;
                    SaveScene(templatePath, () => EntrySetup.Populate(id, devices), changes);
                    afterSceneSave?.Invoke(templatePath);
                    string guid = AssetDatabase.AssetPathToGUID(templatePath, AssetPathToGUIDOptions.OnlyExistingAssets);
                    if (string.IsNullOrEmpty(guid))
                        throw new InvalidOperationException($"Unity did not assign a GUID for {templatePath}.");
                    game = ReloadConfig();
                    game.AssignInitialEntry(new SceneRegistration(id, guid, "Entry"));
                    Save(game);
                    entryPath = templatePath;
                }

                step = "Create content config";
                if (!game.ContentConfig)
                {
                    var content = ScriptableObject.CreateInstance<ContentConfig>();
                    CreateAsset(content, contentPath, changes);
                    game.AssignContent(content);
                    Save(game);
                }

                step = "Create workspace";
                workspace = FindWorkspace(game);
                if (!workspace)
                {
                    EnsureFolder(folder, "Editor", changes);
                    workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
                    workspace.Initialize(game, Path.GetDirectoryName(entryPath).Replace('\\', '/'));
                    CreateAsset(workspace, workspacePath, changes);
                }

                if (!SceneCatalog.IsValidFolder(workspace.Folder))
                {
                    workspace.SetFolder(Path.GetDirectoryName(entryPath).Replace('\\', '/'));
                    workspace.Save();
                    changes.Add(AssetDatabase.GetAssetPath(workspace));
                }
                if (template != GameTemplate.Blank)
                {
                    step = $"Finish {template} in {entryPath}";
                    GameTemplates.Apply(template, game, folder, entryPath, changes, path =>
                    {
                        step = $"Incomplete {template}: {path} · Game {game.GameId} · Entry {game.EntrySceneId} · " +
                            $"Objects pending save in {entryPath}";
                        beforeWrite?.Invoke(path);
                    });
                }
                return new(CommandStatus.Success, ReloadConfig(), changes.Count > 0 ? ++revision : revision, changes: changes);
            }
            catch (Exception ex)
            {
                return Failure(game ? game : ReloadConfig(), folder, step, ex, changes);
            }
        }

        internal static bool IsComplete(GameConfig game, CanvasWorkspace workspace, out string entryPath)
        {
            entryPath = ResolveEntry(game);
            return game.GameId.IsValid && game.BootstrapScene && game.ContentConfig && game.ContentVersion > 0 &&
                !string.IsNullOrEmpty(entryPath) && workspace && SceneCatalog.IsValidFolder(workspace.Folder);
        }

        internal static string ResolveEntry(GameConfig game)
        {
            if (!game.EntrySceneId.IsValid || game.Scenes.Any(scene => scene == null || !scene.SceneId.IsValid ||
                string.IsNullOrEmpty(scene.UnityGuid)) ||
                game.Scenes.Select(scene => scene.SceneId).Distinct().Count() != game.Scenes.Count ||
                game.Scenes.Select(scene => scene.UnityGuid).Distinct(StringComparer.Ordinal).Count() != game.Scenes.Count)
                return null;

            var entry = game.Scenes.FirstOrDefault(scene => scene.SceneId == game.EntrySceneId);
            if (entry == null)
                return null;
            var info = SceneCatalog.Resolve(entry.UnityGuid, "Assets");
            return info.ScopeStatus == SceneStatus.Available ? info.Path : null;
        }

        private static CanvasWorkspace FindWorkspace(GameConfig game) =>
            ProjectGames.Workspaces().FirstOrDefault(workspace => workspace.Game == game);

        private static bool IsGameAsset(GameConfig game, string path) =>
            game && game.GameId.IsValid && path.StartsWith("Assets/", StringComparison.Ordinal);

        internal static bool IsRuntimeFolder(string folder) => !folder.Split('/')
            .Any(segment => string.Equals(segment, "Editor", StringComparison.OrdinalIgnoreCase)
                || string.Equals(segment, "StreamingAssets", StringComparison.OrdinalIgnoreCase));

        private static bool Exists(string path)
        {
            string parent = Path.GetDirectoryName(path);
            return Directory.Exists(parent) && Directory.EnumerateFileSystemEntries(parent)
                .Any(entry => string.Equals(Path.GetFileName(entry), Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(entry), Path.GetFileName(path) + ".meta", StringComparison.OrdinalIgnoreCase));
        }

        internal static bool CanSave(UnityEngine.Object asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            return File.Exists(path) && !EditorUtility.IsDirty(asset) && AssetDatabase.IsOpenForEdit(asset) &&
                (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == 0;
        }

        private static bool CanUseFolder(string path) => !Exists(path) || IsWritableFolder(path);

        internal static void EnsureAvailable(string path)
        {
            if (Exists(path))
                throw new InvalidOperationException($"An unlinked asset already exists at {path}.");
        }

        private static void EnsureFolder(string parent, string name, List<string> changes)
        {
            if (!AssetDatabase.IsValidFolder($"{parent}/{name}"))
                CreateFolder(parent, name, changes);
        }

        private static void CreateFolder(string parent, string name, List<string> changes)
        {
            string path = $"{parent}/{name}";
            if (Exists(path))
                throw new InvalidOperationException($"A file or folder already exists at {path}.");
            string guid = AssetDatabase.CreateFolder(parent, name);
            string actual = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.IsNullOrEmpty(actual))
                changes.Add(actual);
            if (!string.Equals(actual, path, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unity could not create {path}.");
        }

        internal static void CreateAsset(UnityEngine.Object asset, string path, List<string> changes)
        {
            EnsureAvailable(path);
            AssetDatabase.CreateAsset(asset, path);
            if (!AssetDatabase.Contains(asset))
                throw new InvalidOperationException($"Unity could not create {path}.");
            changes.Add(path);
            AssetDatabase.SaveAssetIfDirty(asset);
        }

        private static void SaveScene(string path, Action populate, List<string> changes)
        {
            EnsureAvailable(path);
            Scene previous = SceneManager.GetActiveScene();
            bool replaceUntitled = SceneManager.sceneCount == 1 && string.IsNullOrEmpty(previous.path) && !previous.isDirty;
            var previousSetup = previous.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            if (!replaceUntitled && Enumerable.Range(0, SceneManager.sceneCount)
                .Any(index => string.IsNullOrEmpty(SceneManager.GetSceneAt(index).path)))
                throw new InvalidOperationException("Save the open Untitled scene before continuing.");

            var selection = Selection.objects;
            Scene created = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                replaceUntitled ? NewSceneMode.Single : NewSceneMode.Additive);
            try
            {
                if (SceneManager.GetActiveScene() != created && !SceneManager.SetActiveScene(created))
                    throw new InvalidOperationException($"Unity could not activate {path}.");
                populate();
                bool saved = EditorSceneManager.SaveScene(created, path);
                if (saved || File.Exists(path))
                    changes.Add(path);
                if (!saved)
                    throw new InvalidOperationException($"Unity could not save {path}.");

                var asset = AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
                if (!asset)
                    throw new InvalidOperationException($"Unity could not import {path}.");
            }
            finally
            {
                if (replaceUntitled)
                    EditorSceneManager.NewScene(previousSetup, NewSceneMode.Single);
                else
                {
                    if (previous.IsValid() && previous.isLoaded)
                        SceneManager.SetActiveScene(previous);
                    EditorSceneManager.CloseScene(created, true);
                }
                if (!selection.SequenceEqual(Selection.objects))
                    Selection.objects = selection;
            }
        }

        private static void Save(GameConfig game)
        {
            EditorUtility.SetDirty(game);
            AssetDatabase.SaveAssetIfDirty(game);
        }

        internal static bool IsWritableFolder(string folder)
        {
            // Check every segment before asking Unity to resolve a potentially aliased path.
            var parts = folder.Split('/');
            if (parts[0] != "Assets" || parts.Any(part => string.IsNullOrEmpty(part) ||
                part == "." || part == ".." || part.IndexOfAny(InvalidNameCharacters) >= 0))
                return false;

            string current = "";
            foreach (string part in parts)
            {
                current = Path.Combine(current, part);
                if (!Directory.Exists(current) || File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    return false;
            }
            return !File.GetAttributes(folder).HasFlag(FileAttributes.ReadOnly) &&
                SceneCatalog.IsValidFolder(folder) && (folder == "Assets" ||
                AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(folder)) == folder &&
                AssetDatabase.IsOpenForEdit(folder));
        }

        internal static CommandResult<GameConfig> CheckEditMode(GameConfig game, string path)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || PrefabStageUtility.GetCurrentPrefabStage() != null)
                return Reject(game, path, "GAME_SETUP_UNAVAILABLE",
                    "Wait for import and compilation to finish and run setup in Edit Mode outside Prefab Mode.");

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                Scene scene = SceneManager.GetSceneAt(i);
                if (string.IsNullOrEmpty(scene.path) && (scene.isDirty || SceneManager.sceneCount != 1))
                    return Reject(game, path, "GAME_SETUP_UNSAVED_SCENE", "Save the open Untitled scene before continuing.");
            }
            return null;
        }

        private static CommandResult<GameConfig> Reject(GameConfig game, string path, string code, string message) =>
            new(CommandStatus.Rejected, game, revision, diagnostic: Diagnostic(game, path, code, message));

        private static CommandResult<GameConfig> Failure(GameConfig game, string path, string step, Exception error,
            List<string> changes)
        {
            bool wrote = changes.Count > 0;
            string fix = !wrote ? "Check the destination and retry." :
                game && AssetDatabase.Contains(game) ? "Repair Setup" : "Inspect the game folder before retrying.";
            return new(wrote ? CommandStatus.PartialSuccess : CommandStatus.Failed, game,
                wrote ? ++revision : revision, step, Diagnostic(game, path, "GAME_SETUP_FAILED", error.Message, fix), changes);
        }

        private static AdventureDiagnostic Diagnostic(GameConfig game, string path, string code, string message, string fix = null) =>
            new(code, AdventureSeverity.Error, message, game ? game.GameId : default,
                "GameConfig", game ? game.GameId.ToString() : null, path, fix);
    }
}
