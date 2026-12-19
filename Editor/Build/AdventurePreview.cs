using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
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
                EditorApplication.delayCall += RestoreIfInEditMode;
            }

            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.EnteredEditMode)
                    Restore();
            };
        }

        internal static ValidationReport Start(GameConfig game)
        {
            if (game && SceneAssetCommands.CanEdit && Enumerable.Range(0, SceneManager.sceneCount)
                    .Select(SceneManager.GetSceneAt).Any(scene => scene.isDirty))
            {
                if (UnityEngine.Application.isBatchMode)
                    return Failure(game, "PREVIEW_DIRTY", "Save open scenes before starting Preview in batch mode.");
                if (!EditorUtility.DisplayDialog("Adventure Preview", "Save open scenes before starting Preview?",
                        "Save and Preview", "Cancel"))
                    return Failure(game, "PREVIEW_CANCELLED", "Preview was cancelled.");

                if (!EditorSceneManager.SaveOpenScenes())
                    return Failure(game, "PREVIEW_SAVE_FAILED", "Unity could not save the open scenes.");
            }

            var report = GameCatalogCompiler.Verify(game, null, out _);
            if (report.HasErrors)
                return report;

            SessionState.SetString(PreviousKey, AssetDatabase.AssetPathToGUID(
                AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene)));
            SessionState.SetBool(RunningKey, true);
            try
            {
                EditorSceneManager.playModeStartScene = game.BootstrapScene;
                AdventureBootstrap.PreviewLoader = EditorSceneManager.LoadSceneAsyncInPlayMode;
                EditorApplication.isPlaying = true;
                EditorApplication.delayCall += RestoreIfInEditMode;
            }
            catch (Exception error)
            {
                Restore();
                return Failure(game, "PREVIEW_FAILED", error.Message);
            }
            return report;
        }

        private static ValidationReport Failure(GameConfig game, string code, string message)
        {
            var report = new ValidationReport(game.GameId);
            report.Error(code, "Game", null, AssetDatabase.GetAssetPath(game), message);
            return report;
        }

        private static void RestoreIfInEditMode()
        {
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
                Restore();
        }

        private static void Restore()
        {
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
