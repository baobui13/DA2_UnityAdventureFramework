using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;

namespace DA2.AdventureFramework.Editor
{
    public sealed class ObjectIdentityBuildCheck : BuildPlayerProcessor
    {
        public override void PrepareForBuild(BuildPlayerContext context)
        {
            var errors = Validate(context.BuildPlayerOptions.scenes, verifyCatalog: true);
            if (errors.Count > 0)
                throw new BuildFailedException(string.Join("\n",
                    errors.Select(error => $"[{error.Code}] {error.SourceLocator} — {error.Message} {error.FixAction}".TrimEnd())));
        }

        internal static IReadOnlyList<AdventureDiagnostic> Validate(IReadOnlyList<string> scenePaths,
            bool verifyCatalog = false)
        {
            var included = new HashSet<string>(scenePaths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var errors = new List<AdventureDiagnostic>();
            if (included.Count == 0)
                return errors;

            var gamesByBootstrap = AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" })
                .OrderBy(id => id, StringComparer.Ordinal)
                .Select(id => AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GUIDToAssetPath(id)))
                .Where(game => game)
                .GroupBy(game => AssetDatabase.GetAssetPath(game.BootstrapScene), StringComparer.OrdinalIgnoreCase);
            foreach (var games in gamesByBootstrap)
            {
                bool hasBootstrap = included.Contains(games.Key);
                if (verifyCatalog && hasBootstrap)
                {
                    errors.AddRange(VerifyBootstrap(games, scenePaths));
                    continue;
                }

                foreach (var game in games)
                    if (hasBootstrap || ObjectIdentityValidator.RegisteredScenes(game).Any(scene => included.Contains(scene.Path)))
                        errors.AddRange(ObjectIdentityValidator.Validate(game, useSavedScenes: true));
            }
            return errors;
        }

        private static IReadOnlyList<AdventureDiagnostic> VerifyBootstrap(IEnumerable<GameConfig> games,
            IReadOnlyList<string> scenePaths)
        {
            // The player loads the catalog bound to Bootstrap. Draft configs may point at the same scene.
            var errors = new List<AdventureDiagnostic>();
            foreach (var game in games)
            {
                var report = GameCatalogCompiler.Verify(game, scenePaths, out _);
                if (!report.HasErrors)
                    return Array.Empty<AdventureDiagnostic>();
                errors.AddRange(report.Diagnostics.Where(item => item.Severity == AdventureSeverity.Error));
            }
            return errors;
        }
    }
}
