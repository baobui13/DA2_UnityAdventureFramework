using System;
using System.Collections.Generic;

namespace DA2.AdventureFramework
{
    internal sealed class SaveEnvelope
    {
        public const int CurrentSchema = 1;

        public int SchemaVersion => CurrentSchema;
        public GameId GameId { get; }
        public int ContentVersion { get; set; }
        public DateTimeOffset SavedAtUtc { get; }
        public SceneId SceneId { get; set; }
        public Dictionary<string, int> Inventory { get; }
        public Dictionary<string, StateValue> Flags { get; }
        public Dictionary<string, ObjectStateKey> ObjectStates { get; }

        public SaveEnvelope(GameId gameId, int contentVersion, DateTimeOffset savedAtUtc, SceneId sceneId,
            Dictionary<string, int> inventory, Dictionary<string, StateValue> flags,
            Dictionary<string, ObjectStateKey> objects)
        {
            GameId = gameId;
            ContentVersion = contentVersion;
            SavedAtUtc = savedAtUtc.ToUniversalTime();
            SceneId = sceneId;
            Inventory = inventory;
            Flags = flags;
            ObjectStates = objects;
        }

        public SaveMetadata Metadata => new(SchemaVersion, GameId, ContentVersion, SavedAtUtc, SceneId);

        public static SaveEnvelope Capture(GameId gameId, int version, DateTimeOffset savedAtUtc, SessionSnapshot snapshot) =>
            new(gameId, version, savedAtUtc, snapshot.SceneId, new(snapshot.Inventory, StringComparer.Ordinal),
                new(snapshot.Flags, StringComparer.Ordinal), new(snapshot.Objects, StringComparer.OrdinalIgnoreCase));
    }

    public readonly struct SaveMetadata
    {
        public int SchemaVersion { get; }
        public GameId GameId { get; }
        public int ContentVersion { get; }
        public DateTimeOffset SavedAtUtc { get; }
        public SceneId SceneId { get; }

        public SaveMetadata(int schemaVersion, GameId gameId, int contentVersion, DateTimeOffset savedAtUtc, SceneId sceneId)
        {
            SchemaVersion = schemaVersion;
            GameId = gameId;
            ContentVersion = contentVersion;
            SavedAtUtc = savedAtUtc;
            SceneId = sceneId;
        }
    }

    public readonly struct SaveSlot
    {
        public int SlotId { get; }
        public SaveMetadata? Metadata { get; }
        public string Path { get; }

        public SaveSlot(int slotId, SaveMetadata? metadata, string path)
        {
            SlotId = slotId;
            Metadata = metadata;
            Path = path;
        }
    }

    public enum SaveStatus
    {
        StorageUnavailable, Saved, Loaded, LoadedBackup, SlotEmpty, Corrupt, WrongGame, UnsupportedVersion,
        MissingContent, RecoveryRequired, Busy, InvalidSlot, WriteFailed,
        Accepted, SceneLoadFailed, OverwriteRequired, SlotChanged
    }
}
