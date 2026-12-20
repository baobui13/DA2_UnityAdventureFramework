using System;
using System.Collections.Generic;

namespace DA2.AdventureFramework
{
    internal sealed class SavePreflight
    {
        private readonly int contentVersion;
        private readonly StateCatalog state;
        private readonly IReadOnlyDictionary<string, DialogueGraph> dialogues;
        private readonly Dictionary<int, ContentMigrationStep> migrations;

        public GameId GameId { get; }

        public SavePreflight(GameCatalog catalog, StateCatalog state,
            IReadOnlyDictionary<string, DialogueGraph> dialogueIndex = null)
        {
            if (!GameId.TryParse(catalog.GameId.ToString(), out var gameId) || catalog.ContentVersion < 1)
                throw new ArgumentException("Invalid game ID or content version in Game Catalog.", nameof(catalog));
            GameId = gameId;
            contentVersion = catalog.ContentVersion;
            this.state = state;
            dialogues = dialogueIndex ?? DialogueGraph.Index(catalog.Dialogues);
            migrations = new();
            foreach (var step in catalog.Migrations)
            {
                if (step.FromVersion < 1 || step.ToVersion <= step.FromVersion || step.ToVersion > contentVersion ||
                    !step.Migration || !migrations.TryAdd(step.FromVersion, step))
                    throw new ArgumentException("Invalid or ambiguous content migration in Game Catalog.", nameof(catalog));
            }
        }

        public SaveStatus Read(byte[] bytes, out SaveMetadata? metadata, out SessionSnapshot snapshot, out string diagnostic)
        {
            metadata = null;
            snapshot = null;
            var status = SaveEnvelopeCodec.Read(bytes, GameId, contentVersion, out var envelope, out diagnostic);
            if (status != SaveStatus.Loaded)
                return status;

            // Preserve the timestamp and versions from the file. The scene in the slot UI is the resolved destination.
            var original = envelope.Metadata;
            while (envelope.ContentVersion < contentVersion)
            {
                if (!migrations.TryGetValue(envelope.ContentVersion, out var step))
                {
                    diagnostic = "SAVE_MIGRATION_MISSING";
                    return SaveStatus.MissingContent;
                }
                if (!step.Migration.TryApply(envelope, out diagnostic))
                    return SaveStatus.MissingContent;
                envelope.ContentVersion = step.ToVersion;
            }

            status = Resolve(envelope, migrated: original.ContentVersion != envelope.ContentVersion, out snapshot, out diagnostic);
            if (status == SaveStatus.Loaded)
                metadata = new SaveMetadata(original.SchemaVersion, original.GameId, original.ContentVersion,
                    original.SavedAtUtc, snapshot.SceneId);
            return status;
        }

        public SaveStatus Write(SessionSnapshot snapshot, DateTimeOffset savedAtUtc, out byte[] bytes, out string diagnostic)
        {
            if (snapshot == null || !snapshot.BelongsTo(state) || !state.ContainsScene(snapshot.SceneId))
            {
                bytes = null;
                diagnostic = "SAVE_INVALID_SNAPSHOT";
                return SaveStatus.WriteFailed;
            }
            var envelope = SaveEnvelope.Capture(GameId, contentVersion, savedAtUtc, snapshot);
            return SaveEnvelopeCodec.Write(envelope, out bytes, out diagnostic);
        }

        private SaveStatus Resolve(SaveEnvelope envelope, bool migrated, out SessionSnapshot snapshot, out string diagnostic)
        {
            snapshot = null;
            diagnostic = "SAVE_SCENE_MISSING";
            if (!state.ContainsScene(envelope.SceneId))
                return SaveStatus.MissingContent;

            foreach (var entry in envelope.Inventory)
            {
                diagnostic = "SAVE_ITEM_INVALID: " + entry.Key;
                if (!state.TryGetItem(entry.Key, out var item))
                    return SaveStatus.MissingContent;
                if (entry.Value > item.MaxStack)
                    return migrated ? SaveStatus.MissingContent : SaveStatus.Corrupt;
            }
            foreach (var entry in envelope.Flags)
            {
                diagnostic = "SAVE_FLAG_INVALID: " + entry.Key;
                if (!state.TryGetFlag(entry.Key, out var flag) || entry.Value.Type != flag.ValueType)
                    return SaveStatus.MissingContent;
            }
            foreach (var entry in envelope.ObjectStates)
            {
                diagnostic = "SAVE_OBJECT_STATE_INVALID: " + entry.Key;
                if (!state.TryGetObject(entry.Key, out var obj) || !obj.Allows(entry.Value))
                    return SaveStatus.MissingContent;
            }

            foreach (var entry in envelope.DialogueProgress)
            {
                if (!dialogues.TryGetValue(entry.Key, out var graph) || !graph.HasProgress(entry.Value))
                {
                    diagnostic = "SAVE_DIALOGUE_PROGRESS_INVALID: " + entry.Key;
                    return SaveStatus.MissingContent;
                }
            }

            snapshot = new SessionSnapshot(state, envelope.SceneId, 0, envelope.Inventory, envelope.Flags,
                envelope.ObjectStates, envelope.DialogueProgress);
            diagnostic = null;
            return SaveStatus.Loaded;
        }
    }
}
