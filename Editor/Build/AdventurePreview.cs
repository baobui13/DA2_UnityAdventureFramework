using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    [InitializeOnLoad]
    internal static class AdventurePreview
    {
        private const string RunningKey = "DA2.AdventurePreview.Running";
        private const string PreviousKey = "DA2.AdventurePreview.PreviousStartScene";

        static AdventurePreview()
        {
            if (SessionState.GetBool(RunningKey, false))
            {
                AdventureBootstrap.PreviewLoader = EditorSceneManager.LoadSceneAsyncInPlayMode;
                EditorApplication.update += CheckTransition;
            }

            EditorApplication.quitting += Restore;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode)
                    Restore();
            };
        }

        internal static ValidationReport Start(GameConfig game)
        {
            string gamePath = game ? AssetDatabase.GetAssetPath(game) : null;
            if (!game || !SceneAssetCommands.CanEdit)
                return GameCatalogCompiler.Verify(game, null, out _);
            if (SessionState.GetBool(RunningKey, false))
                return Failure(game, "PREVIEW_BUSY", gamePath, "Wait for the pending Preview transition to finish.");

            var dirty = DirtyScenes();
            bool configDirty = EditorUtility.IsDirty(game);
            if (dirty.Length > 0 || configDirty)
            {
                if (Application.isBatchMode)
                    return Unsaved(game, dirty);
                if (!EditorUtility.DisplayDialog("Adventure Preview", "Save the open scenes and Game Config before starting Preview?",
                        "Save and Preview", "Cancel"))
                    return Failure(game, "PREVIEW_CANCELLED", gamePath, "Preview was cancelled.", AdventureSeverity.Info);

                try
                {
                    if (dirty.Length > 0 && !EditorSceneManager.SaveOpenScenes())
                        return Failure(game, "PREVIEW_SAVE_FAILED", SceneLocator(dirty[0], gamePath),
                            "Unity could not save the open scenes.");
                    if (configDirty)
                        AssetDatabase.SaveAssetIfDirty(game);
                }
                catch (Exception error)
                {
                    return Failure(game, "PREVIEW_SAVE_FAILED", gamePath, error.Message);
                }

                dirty = DirtyScenes();
                if (dirty.Length > 0 || EditorUtility.IsDirty(game))
                    return Unsaved(game, dirty);
            }

            var report = GameCatalogCompiler.Verify(game, null, out string fingerprint);
            if (report.HasErrors)
                return report;

            SessionState.SetString(PreviousKey, AssetDatabase.AssetPathToGUID(
                AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene)));
            SessionState.SetBool(RunningKey, true);
            try
            {
                EditorSceneManager.playModeStartScene = game.BootstrapScene;
                AdventureBootstrap.PreviewLoader = EditorSceneManager.LoadSceneAsyncInPlayMode;
                EditorApplication.EnterPlaymode();
                EditorApplication.update += CheckTransition;
                report.Add(new AdventureDiagnostic("PREVIEW_REQUESTED", AdventureSeverity.Info,
                    $"Starting from Bootstrap with Game Catalog {fingerprint}.", game.GameId, "Scene",
                    null, AssetDatabase.GetAssetPath(game.BootstrapScene)));
            }
            catch (Exception error)
            {
                Restore();
                report.Error("PREVIEW_FAILED", "Game", null, gamePath, error.Message);
            }
            return report;
        }

        private static Scene[] DirtyScenes() => Enumerable.Range(0, SceneManager.sceneCount)
            .Select(SceneManager.GetSceneAt).Where(scene => scene.isDirty).ToArray();

        private static string SceneLocator(Scene scene, string gamePath) =>
            string.IsNullOrEmpty(scene.path) ? gamePath : scene.path;

        private static ValidationReport Unsaved(GameConfig game, Scene[] scenes)
        {
            var report = new ValidationReport(game.GameId);
            string gamePath = AssetDatabase.GetAssetPath(game);
            foreach (var scene in scenes)
                report.Error("PREVIEW_DIRTY", "Scene", null, SceneLocator(scene, gamePath),
                    "Save the open scene before starting Preview.");
            if (EditorUtility.IsDirty(game))
                report.Error("SOURCE_ASSET_DIRTY", "Game", null, gamePath,
                    "Save the Game Config before starting Preview.");
            return report;
        }

        private static ValidationReport Failure(GameConfig game, string code, string locator, string message,
            AdventureSeverity severity = AdventureSeverity.Error)
        {
            var report = new ValidationReport(game.GameId);
            report.Add(new AdventureDiagnostic(code, severity, message, game.GameId, "Game", null, locator));
            return report;
        }

        private static void CheckTransition()
        {
            if (EditorApplication.isPlaying)
                EditorApplication.update -= CheckTransition;
            else if (!EditorApplication.isPlayingOrWillChangePlaymode)
                Restore();
        }

        private static void Restore()
        {
            EditorApplication.update -= CheckTransition;
            if (!SessionState.GetBool(RunningKey, false))
                return;
            var path = AssetDatabase.GUIDToAssetPath(SessionState.GetString(PreviousKey, ""));
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(path)
                ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(path);
            AdventureBootstrap.PreviewLoader = null;
            SessionState.EraseBool(RunningKey);
            SessionState.EraseString(PreviousKey);
        }
    }
}
