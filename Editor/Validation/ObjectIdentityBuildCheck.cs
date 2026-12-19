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
            var errors = Validate(context.BuildPlayerOptions.scenes);
            if (errors.Count > 0)
                throw new BuildFailedException(string.Join("\n",
                    errors.Select(error => $"[{error.Code}] {error.SourceLocator} — {error.Message} {error.FixAction}".TrimEnd())));
        }

        internal static IReadOnlyList<AdventureDiagnostic> Validate(IEnumerable<string> scenePaths)
        {
            var included = new HashSet<string>(scenePaths ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var errors = new List<AdventureDiagnostic>();
            if (included.Count == 0)
                return errors;

            foreach (string guid in AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" }).OrderBy(id => id, StringComparer.Ordinal))
            {
                var game = AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GUIDToAssetPath(guid));
                if (game && (included.Contains(AssetDatabase.GetAssetPath(game.BootstrapScene)) ||
                    ObjectIdentityValidator.RegisteredScenes(game).Any(scene => included.Contains(scene.Path))))
                    errors.AddRange(ObjectIdentityValidator.Validate(game, useSavedScenes: true));
            }
            return errors;
        }
    }
}
