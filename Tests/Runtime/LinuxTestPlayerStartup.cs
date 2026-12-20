using System;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.SceneManagement;

[assembly: InternalsVisibleTo("DA2.AdventureFramework.Editor.Tests")]

namespace DA2.AdventureFramework.Runtime.Tests
{
    internal static class LinuxTestPlayerStartup
    {
        internal const string OptIn = "DA2_LINUX_TEST_PLAYER";
        internal const string GameConfigPath = "DA2_TEST_GAME_CONFIG";
        private const string RunnerPrefix = "Assets/InitTestScene";
        private const string SceneExtension = ".unity";

        private static string runnerPath;

        internal static bool Enabled => Environment.GetEnvironmentVariable(OptIn) == "1";

        internal static bool IsUtfRunnerScene(string path) =>
            path != null && path.StartsWith(RunnerPrefix, StringComparison.Ordinal) &&
            path.EndsWith(SceneExtension, StringComparison.Ordinal) &&
            path.Length == RunnerPrefix.Length + 36 + SceneExtension.Length &&
            Guid.TryParseExact(path.Substring(RunnerPrefix.Length, 36), "D", out _);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnterRunner()
        {
            if (Application.platform != RuntimePlatform.LinuxPlayer || !Enabled || runnerPath != null)
                return;

            var bootstrapScene = SceneManager.GetActiveScene();
            var bootstrap = AdventureBootstrap.Current;
            if (bootstrapScene.buildIndex != 0 || !bootstrap || bootstrap.gameObject.scene != bootstrapScene)
            {
                Fail("The first build scene must contain the active Adventure Bootstrap.");
                return;
            }

            var runners = Enumerable.Range(0, SceneManager.sceneCountInBuildSettings)
                .Select(SceneUtility.GetScenePathByBuildIndex).Where(IsUtfRunnerScene).ToArray();
            if (runners.Length != 1)
            {
                Fail($"Expected one generated UTF runner scene in the player. Found {runners.Length}.");
                return;
            }

            runnerPath = runners[0];
            SceneManager.sceneLoaded += RunnerLoaded;
            Debug.Log($"[DA2_TEST_PLAYER_ROUTE] {bootstrapScene.path} => {runnerPath}");
            SceneManager.LoadScene(SceneUtility.GetBuildIndexByScenePath(runnerPath), LoadSceneMode.Single);
        }

        private static void RunnerLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.path != runnerPath)
                return;

            SceneManager.sceneLoaded -= RunnerLoaded;
            if (mode != LoadSceneMode.Single || AdventureBootstrap.Current)
            {
                Fail("The startup Bootstrap must unload before the UTF runner starts.");
                return;
            }
            Debug.Log($"[DA2_TEST_PLAYER_READY] {scene.path}");
        }

        private static void Fail(string message)
        {
            Debug.LogError($"[DA2_TEST_PLAYER_STARTUP] {message}");
            Application.Quit(4);
        }
    }
}
