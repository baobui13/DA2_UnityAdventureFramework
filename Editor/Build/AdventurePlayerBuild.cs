using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    public static class AdventurePlayerBuild
    {
        /// <summary>
        /// Validates and builds the saved game using the caller's explicit scene list and target.
        /// The validation and build result are written beside the player output.
        /// </summary>
        public static bool BuildFromOptions(string gameConfigPath, BuildPlayerOptions options)
        {
            var game = string.IsNullOrWhiteSpace(gameConfigPath) ? null : AssetDatabase.LoadAssetAtPath<GameConfig>(gameConfigPath);
            return !Build(game, options).HasErrors;
        }

        internal static ValidationReport Build(GameConfig game, BuildPlayerOptions options)
        {
            // Unity can normalize scene paths in place. Validate a separate array before passing it to the pipeline.
            options.scenes = options.scenes?.Select(path => path?.Replace('\\', '/')).ToArray() ?? Array.Empty<string>();
            return Run(game, options.scenes, options.locationPathName,
                options.target.ToString(), null, () => BuildPipeline.BuildPlayer(options));
        }

        internal static ValidationReport Build(GameConfig game, BuildProfile profile, string output)
        {
            var scenes = GameValidator.EffectiveScenes(profile);
            if (!profile)
                return Build(game, new BuildPlayerOptions
                {
                    scenes = scenes,
                    locationPathName = output,
                    target = BuildTarget.StandaloneLinux64,
                    targetGroup = BuildTargetGroup.Standalone
                });

            return Run(game, scenes, output, null, AssetDatabase.GetAssetPath(profile), () =>
            {
                var previous = BuildProfile.GetActiveBuildProfile();
                string previousGuid = previous ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(previous)) : null;
                try
                {
                    return BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
                    {
                        buildProfile = profile,
                        locationPathName = output
                    });
                }
                finally
                {
                    string path = string.IsNullOrEmpty(previousGuid) ? null : AssetDatabase.GUIDToAssetPath(previousGuid);
                    var restore = string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<BuildProfile>(path);
                    if (BuildProfile.GetActiveBuildProfile() != restore)
                        BuildProfile.SetActiveBuildProfile(restore);
                }
            });
        }

        // Unity -batchmode -projectPath … -executeMethod DA2.AdventureFramework.Editor.AdventurePlayerBuild.BuildFromCommandLine
        public static void BuildFromCommandLine()
        {
            int code = 1;
            try
            {
                string gamePath = Argument("-adventureGame", required: true);
                string output = Argument("-adventureOutput", required: true);
                string profilePath = Argument("-adventureProfile");
                var game = AssetDatabase.LoadAssetAtPath<GameConfig>(gamePath);
                if (!game)
                    throw new ArgumentException($"Game Config was not found at {gamePath}.");

                var profile = string.IsNullOrEmpty(profilePath) ? null : AssetDatabase.LoadAssetAtPath<BuildProfile>(profilePath);
                if (!string.IsNullOrEmpty(profilePath) && !profile)
                    throw new ArgumentException($"Build Profile was not found at {profilePath}.");

                var report = Build(game, profile, output);
                foreach (var item in report.Diagnostics)
                {
                    string message = $"[{item.Code}] {item.SourceLocator} {item.Message}".TrimEnd();
                    if (item.Severity == AdventureSeverity.Error)
                        Debug.LogError(message);
                    else if (item.Severity == AdventureSeverity.Warning)
                        Debug.LogWarning(message);
                    else
                        Debug.Log(message);
                }
                code = report.HasErrors ? 1 : 0;
            }
            catch (Exception error)
            {
                Debug.LogError(error.Message);
            }
            EditorApplication.Exit(code);
        }

        public static void GenerateFromCommandLine()
        {
            string path = Argument("-adventureGame", required: true);
            var report = GameCatalogCompiler.Generate(AssetDatabase.LoadAssetAtPath<GameConfig>(path));
            foreach (var item in report.Diagnostics)
                Debug.Log($"[{item.Code}] {item.SourceLocator} {item.Message}");
            EditorApplication.Exit(report.HasErrors ? 1 : 0);
        }

        private static string Argument(string name, bool required = false)
        {
            string[] arguments = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(arguments, name);
            if (index >= 0 && index + 1 < arguments.Length && !arguments[index + 1].StartsWith("-", StringComparison.Ordinal))
                return arguments[index + 1];
            if (required || index >= 0)
                throw new ArgumentException($"Provide a value for {name}.");
            return null;
        }

        private static ValidationReport Run(GameConfig game, string[] scenes, string output, string target,
            string profile, Func<BuildReport> build)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                var missingOutput = new ValidationReport(game ? game.GameId : default);
                missingOutput.Error("BUILD_OUTPUT_REQUIRED", "Build", null,
                    game ? AssetDatabase.GetAssetPath(game) : null, "Choose a player output path.");
                return missingOutput;
            }

            var validation = GameCatalogCompiler.Verify(game, scenes, out string fingerprint);
            var evidence = new BuildEvidence
            {
                target = target, profile = profile, scenes = scenes, fingerprint = fingerprint,
                result = "ValidationFailed"
            };
            if (!validation.HasErrors)
            {
                try
                {
                    var summary = build().summary;
                    evidence.target = summary.platform.ToString();
                    evidence.result = summary.result.ToString();
                    evidence.errors = summary.totalErrors;
                    evidence.warnings = summary.totalWarnings;
                    if (summary.result != BuildResult.Succeeded)
                        validation.Error("PLAYER_BUILD_FAILED", "Build", null, output, $"Unity build result: {summary.result}.");
                    else
                        validation.Add(new AdventureDiagnostic("PLAYER_BUILD_SUCCEEDED", AdventureSeverity.Info,
                            $"Built {summary.platform} with Game Catalog {fingerprint}.", validation.GameId, "Build", null, output));
                }
                catch (Exception error)
                {
                    evidence.result = "Failed";
                    validation.Error("PLAYER_BUILD_FAILED", "Build", null, output, error.Message);
                }
            }

            try
            {
                evidence.diagnostics = validation.Diagnostics.Select(item =>
                    $"[{item.Code}] {item.SourceLocator} {item.Message}".TrimEnd()).ToArray();
                evidence.issues = validation.Diagnostics.Select(item => new BuildIssue
                {
                    code = item.Code, severity = item.Severity.ToString(), message = item.Message,
                    locator = item.SourceLocator, fix = item.FixAction
                }).ToArray();
                string reportPath = Path.GetFullPath(output + ".adventure-build.json");
                Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
                File.WriteAllText(reportPath, JsonUtility.ToJson(evidence, true));
            }
            catch (Exception error)
            {
                validation.Error("BUILD_REPORT_FAILED", "Build", null, output, error.Message);
            }
            return validation;
        }

        [Serializable]
        private sealed class BuildEvidence
        {
            public string target;
            public string profile;
            public string[] scenes;
            public string fingerprint;
            public string result;
            public int errors;
            public int warnings;
            public string[] diagnostics;
            public BuildIssue[] issues;
        }

        [Serializable]
        private sealed class BuildIssue
        {
            public string code;
            public string severity;
            public string message;
            public string locator;
            public string fix;
        }
    }
}
