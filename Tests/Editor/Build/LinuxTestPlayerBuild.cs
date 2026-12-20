using System;
using System.Collections.Generic;
using System.Linq;
using DA2.AdventureFramework.Runtime.Tests;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.TestTools;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestRunner;

[assembly: TestPlayerBuildModifier(typeof(DA2.AdventureFramework.Editor.Tests.LinuxTestPlayerBuild))]

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class LinuxTestPlayerBuild : ITestPlayerBuildModifier
    {
        public BuildPlayerOptions ModifyOptions(BuildPlayerOptions options)
        {
            if (!LinuxTestPlayerStartup.Enabled)
                return options;

            if (!Application.isBatchMode || options.target != BuildTarget.StandaloneLinux64 ||
                (options.options & BuildOptions.IncludeTestAssemblies) == 0)
                throw Invalid("Use the opt-in with the batch StandaloneLinux64 UTF test player.");

            var framework = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ITestPlayerBuildModifier).Assembly);
            if (framework?.version != "1.6.0")
                throw Invalid("This runner scene layout requires Unity Test Framework 1.6.0.");

            var game = FindGame(Environment.GetEnvironmentVariable(LinuxTestPlayerStartup.GameConfigPath));
            string bootstrap = AssetDatabase.GetAssetPath(game.BootstrapScene);
            var runners = (options.scenes ?? Array.Empty<string>()).Where(LinuxTestPlayerStartup.IsUtfRunnerScene).ToArray();
            if (runners.Length != 1 || !HasUtfController(runners[0]))
                throw Invalid("Expected one generated UTF scene containing the loaded PlaymodeTestsController.");

            options.scenes = OrderScenes(options.scenes, EditorBuildSettings.scenes, bootstrap, runners[0]);
            Debug.Log($"[DA2_TEST_PLAYER_BUILD_SCENES] {string.Join(" | ", options.scenes)}");
            return options;
        }

        public BuildPlayerWithProfileOptions ModifyOptions(BuildPlayerWithProfileOptions options)
        {
            if (LinuxTestPlayerStartup.Enabled && options.buildProfile)
                throw Invalid("Use the legacy UTF BuildPlayerOptions route with the fixture's effective Scene List.");
            return options;
        }

        internal static string[] OrderScenes(IReadOnlyList<string> supplied, IReadOnlyList<EditorBuildSettingsScene> configured,
            string bootstrap, string runner)
        {
            var gameplay = supplied.Where(path => path != runner).ToArray();
            var configuredPaths = configured.Select(scene => scene.path);
            var effective = configured.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
            if (string.IsNullOrEmpty(bootstrap) ||
                effective.Length == 0 || effective[0] != bootstrap)
                throw Invalid($"Place the fixture's Bootstrap first in the enabled Scene List. Expected '{bootstrap}'.");
            if ((!gameplay.SequenceEqual(configuredPaths) && !gameplay.SequenceEqual(effective)) ||
                gameplay.Any(string.IsNullOrWhiteSpace) ||
                gameplay.Distinct(StringComparer.OrdinalIgnoreCase).Count() != gameplay.Length)
                throw Invalid("The UTF gameplay scenes must match the configured Scene List without duplicates.");

            // UTF 1.6.0 also passes disabled entries. Build exactly the enabled scenes, in their original order.
            return effective.Append(runner).ToArray();
        }

        private static GameConfig FindGame(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal))
                throw Invalid($"Set {LinuxTestPlayerStartup.GameConfigPath} to the Game Config asset path under Assets.");

            var candidates = AssetDatabase.LoadAllAssetsAtPath(path).OfType<GameConfig>().ToArray();
            if (candidates.Length != 1 || AssetDatabase.GetAssetPath(candidates[0]) != path)
                throw Invalid($"Expected one Game Config at '{path}'. Found {candidates.Length}.");
            var game = candidates[0];
            if (!game.BootstrapScene)
                throw Invalid($"Assign a Bootstrap scene to '{path}'.");

            var sharingBootstrap = AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath).Distinct()
                .SelectMany(AssetDatabase.LoadAllAssetsAtPath).OfType<GameConfig>()
                .FirstOrDefault(candidate => candidate != game && candidate.BootstrapScene == game.BootstrapScene);
            if (sharingBootstrap)
                throw Invalid($"'{path}' and '{AssetDatabase.GetAssetPath(sharingBootstrap)}' share the same Bootstrap.");
            return game;
        }

        private static bool HasUtfController(string path)
        {
            var scene = SceneManager.GetSceneByPath(path);
            return scene.IsValid() && scene.isLoaded &&
                scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MonoBehaviour>(true))
                    .Count(component => component &&
                        component.GetType().FullName == "UnityEngine.TestTools.TestRunner.PlaymodeTestsController" &&
                        component.GetType().Assembly == typeof(ITestRunCallback).Assembly) == 1;
        }

        private static BuildFailedException Invalid(string message) => new($"[DA2_TEST_PLAYER_CONFIGURATION] {message}");
    }
}
