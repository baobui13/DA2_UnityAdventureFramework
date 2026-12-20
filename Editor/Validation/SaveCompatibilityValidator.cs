using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal static class SaveCompatibilityValidator
    {
        internal static ContentMigrationStep[] Check(GameConfig game, StateCatalog catalog, ValidationReport report,
            IReadOnlyDictionary<string, DialogueDefinition> dialogues)
        {
            string gamePath = AssetDatabase.GetAssetPath(game);
            var steps = new Dictionary<int, ContentMigrationStep>();
            foreach (var row in game.MigrationRefs)
            {
                if (row == null || row.FromVersion < 1 || row.ToVersion <= row.FromVersion ||
                    row.ToVersion > game.ContentVersion || steps.ContainsKey(row.FromVersion) ||
                    row.Migration is not ContentMigration migration || !migration)
                {
                    report.Error("CONTENT_MIGRATION_INVALID", "GameConfig", null, gamePath,
                        "Assign one migration asset per source version, with an increasing destination version.",
                        "Edit Content Version and Migration Refs.");
                    continue;
                }

                if (!migration.IsValid())
                {
                    report.Error("CONTENT_MIGRATION_INVALID", "Save", row.FromVersion.ToString(),
                        AssetDatabase.GetAssetPath(migration), "The migration has invalid or duplicate IDs or defaults.",
                        "Edit the migration's ID mappings and sparse defaults.");
                    continue;
                }

                steps.Add(row.FromVersion, new ContentMigrationStep(row.FromVersion, row.ToVersion, migration));
            }

            foreach (var start in steps.Values.OrderBy(step => step.FromVersion))
            {
                var chain = new List<ContentMigration>();
                int version = start.FromVersion;
                while (steps.TryGetValue(version, out var step))
                {
                    chain.Add(step.Migration);
                    version = step.ToVersion;
                }
                if (version != game.ContentVersion)
                {
                    report.Error("CONTENT_MIGRATION_GAP", "GameConfig", start.FromVersion.ToString(), gamePath,
                        $"Migration from {start.FromVersion} stops at {version} before the current version.",
                        $"Add the missing step from version {version}.");
                    continue;
                }

                string path = AssetDatabase.GetAssetPath(start.Migration);
                void Invalid(string code, string message) => report.Error(code, "Save", start.FromVersion.ToString(), path,
                    $"From version {start.FromVersion}: {message}", "Check the migration chain and current content definitions.");

                SaveEnvelope Sample(SceneId scene) => new(game.GameId, start.FromVersion, DateTimeOffset.UnixEpoch, scene,
                    new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.OrdinalIgnoreCase));

                bool Apply(SaveEnvelope sample)
                {
                    foreach (var migration in chain)
                        if (!migration.TryApply(sample, out var diagnostic))
                        {
                            Invalid("CONTENT_MIGRATION_INCOMPATIBLE", diagnostic);
                            return false;
                        }
                    return true;
                }

                // Sparse saves exercise the actual runtime default and rename order across the whole chain.
                var sparse = Sample(game.EntrySceneId);
                if (Apply(sparse))
                {
                    foreach (var pair in sparse.Flags)
                        if (!catalog.TryGetFlag(pair.Key, out var flag) || flag.ValueType != pair.Value.Type)
                            Invalid("CONTENT_MIGRATION_DEFAULT", $"Flag default '{pair.Key}' needs a matching current flag and type.");
                    foreach (var pair in sparse.ObjectStates)
                        if (!catalog.TryGetObject(pair.Key, out var obj) || !obj.Allows(pair.Value))
                            Invalid("CONTENT_MIGRATION_DEFAULT", $"Object default '{pair.Key}' must resolve to an allowed current state.");
                }

                // Probe declared rename inputs. Historical quantities and state values come from released save fixtures.
                using var source = new SerializedObject(start.Migration);
                var populated = Sample(game.EntrySceneId);
                foreach (string id in SourceIds(source, "items"))
                    populated.Inventory.Add(id, 1);
                foreach (string id in SourceIds(source, "flags"))
                    populated.Flags.Add(id, default);
                foreach (string id in SourceIds(source, "objects"))
                    populated.ObjectStates.Add(id, default);
                if (Apply(populated))
                {
                    foreach (string id in populated.Inventory.Keys)
                        if (!catalog.TryGetItem(id, out _))
                            Invalid("CONTENT_MIGRATION_TARGET", $"Item '{id}' is missing from the current content.");
                    foreach (string id in populated.Flags.Keys.Except(sparse.Flags.Keys, StringComparer.Ordinal))
                        if (!catalog.TryGetFlag(id, out _))
                            Invalid("CONTENT_MIGRATION_TARGET", $"Flag '{id}' is missing from the current content.");
                    foreach (string id in populated.ObjectStates.Keys.Except(sparse.ObjectStates.Keys, StringComparer.OrdinalIgnoreCase))
                        if (!catalog.TryGetObject(id, out _))
                            Invalid("CONTENT_MIGRATION_TARGET", $"Object '{id}' is missing from the current content.");
                }

                var progress = source.FindProperty("dialogueProgress");
                for (int index = 0; index < progress.arraySize; index++)
                {
                    var row = progress.GetArrayElementAtIndex(index);
                    var sample = Sample(game.EntrySceneId);
                    sample.DialogueProgress.Add(row.FindPropertyRelative("fromDialogueId").stringValue,
                        row.FindPropertyRelative("fromProgressId").stringValue);
                    if (Apply(sample))
                        foreach (var pair in sample.DialogueProgress)
                            if (!dialogues.TryGetValue(pair.Key, out var definition) ||
                                !definition.Nodes.Any(node => node.Choices.Any(choice => choice.ProgressId == pair.Value)))
                                Invalid("CONTENT_MIGRATION_TARGET", $"Dialogue progress '{pair.Key}/{pair.Value}' is missing.");
                }

                foreach (string id in SourceIds(source, "scenes"))
                {
                    SceneId.TryParse(id, out var scene);
                    var sample = Sample(scene);
                    if (Apply(sample) && !catalog.ContainsScene(sample.SceneId))
                        Invalid("CONTENT_MIGRATION_TARGET", $"Scene '{id}' resolves to missing scene '{sample.SceneId}'.");
                }
            }
            return steps.Values.OrderBy(step => step.FromVersion).ToArray();
        }

        private static IEnumerable<string> SourceIds(SerializedObject asset, string field)
        {
            var rows = asset.FindProperty(field);
            for (int index = 0; index < rows.arraySize; index++)
                yield return rows.GetArrayElementAtIndex(index).FindPropertyRelative("fromId").stringValue;
        }
    }
}
