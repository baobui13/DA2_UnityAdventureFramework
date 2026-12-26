using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal static class SaveCompatibilityValidator
    {
        internal static string CheckRename(GameConfig game, ReferenceKey before, ReferenceKey after,
            int version, IReadOnlyList<string> progress)
        {
            if (before.Kind == ReferenceKind.AudioCue) return null;
            string Issue(string reason) => $"Version {version} → {game.ContentVersion}, {before.Kind} {before.Id}: {reason}";
            if (version < 1 || version >= game.ContentVersion)
                return Issue("Specify an earlier released version or confirm unpublished content.");
            if (before.Kind == ReferenceKind.Dialogue && progress == null)
                return Issue("Supply the released progress IDs or confirm an empty history.");
            var chain = new List<ContentMigration>();
            for (int current = version; current < game.ContentVersion;)
            {
                var matches = game.MigrationRefs.Where(r => r?.FromVersion == current).ToArray();
                if (matches.Length != 1 || matches[0].ToVersion <= current || matches[0].ToVersion > game.ContentVersion ||
                    matches[0].Migration is not ContentMigration migration || !migration || !migration.IsValid())
                    return Issue("Missing or invalid migration at " + current);
                chain.Add(migration);
                current = matches[0].ToVersion;
            }

            string control = Guid.NewGuid().ToString("N");
            var flag = game.ContentConfig && game.ContentConfig.StateDefinitions
                ? game.ContentConfig.StateDefinitions.Flags.FirstOrDefault(f => f.FlagId == before.Id) : null;
            var value = flag?.ValueType switch
            {
                StateValueType.Int32 => new StateValue(42), StateValueType.String => new StateValue("probe"),
                _ => new StateValue(true)
            };
            var state = new ObjectStateKey("probe");
            var samples = before.Kind == ReferenceKind.Dialogue ? progress : new string[] { null };
            foreach (var pair in samples)
            {
                var save = new SaveEnvelope(game.GameId, version, DateTimeOffset.UnixEpoch, game.EntrySceneId,
                    new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.OrdinalIgnoreCase));
                save.Inventory.Add(control, 1);
                switch (before.Kind)
                {
                    case ReferenceKind.Scene:
                        if (!SceneId.TryParse(before.Id, out var id)) return Issue("Invalid scene ID.");
                        save.SceneId = id;
                        break;
                    case ReferenceKind.Item: save.Inventory.Add(before.Id, 2); break;
                    case ReferenceKind.Flag: save.Flags.Add(before.Id, value); break;
                    case ReferenceKind.Object: save.ObjectStates.Add(before.Id, state); break;
                    case ReferenceKind.Dialogue: save.DialogueProgress.Add(before.Id, pair); break;
                }
                foreach (var migration in chain)
                    if (!migration.TryApply(save, out var diagnostic)) return Issue(diagnostic);
                bool valid = before.Kind switch
                {
                    ReferenceKind.Scene => save.SceneId.ToString() == after.Id,
                    ReferenceKind.Item => save.Inventory.TryGetValue(after.Id, out int amount) && amount == 2,
                    ReferenceKind.Flag => save.Flags.TryGetValue(after.Id, out var result) && result.Equals(value),
                    ReferenceKind.Object => save.ObjectStates.TryGetValue(after.Id, out var result) && result.Equals(state),
                    ReferenceKind.Dialogue => save.DialogueProgress.TryGetValue(after.Id, out var result) && result == pair,
                    _ => false
                };
                if (!valid || !save.Inventory.TryGetValue(control, out int count) || count != 1)
                    return Issue($"Missing or conflicting mapping to {after.Id} {pair}");
            }
            if (before.Kind is ReferenceKind.Flag or ReferenceKind.Object)
            {
                var sparse = new SaveEnvelope(game.GameId, version, DateTimeOffset.UnixEpoch, game.EntrySceneId,
                    new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.OrdinalIgnoreCase));
                foreach (var migration in chain)
                    if (!migration.TryApply(sparse, out var diagnostic)) return Issue(diagnostic);
                if (before.Kind == ReferenceKind.Flag && (!sparse.Flags.TryGetValue(after.Id, out var item) ||
                    flag != null && item.Type != flag.ValueType) ||
                    before.Kind == ReferenceKind.Object && !sparse.ObjectStates.ContainsKey(after.Id))
                    return Issue("Missing or invalid previous default for " + after.Id);
            }
            return null;
        }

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
