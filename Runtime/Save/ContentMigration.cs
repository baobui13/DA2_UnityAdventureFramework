using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [CreateAssetMenu(fileName = "Content Migration", menuName = "Adventure Framework/Content Migration")]
    public sealed class ContentMigration : ScriptableObject
    {
        [SerializeField] private IdRename[] scenes = Array.Empty<IdRename>();
        [SerializeField] private IdRename[] items = Array.Empty<IdRename>();
        [SerializeField] private IdRename[] flags = Array.Empty<IdRename>();
        [SerializeField] private IdRename[] objects = Array.Empty<IdRename>();
        [SerializeField] private DialogueProgressRename[] dialogueProgress = Array.Empty<DialogueProgressRename>();
        [SerializeField] private FlagDefault[] previousFlagDefaults = Array.Empty<FlagDefault>();
        [SerializeField] private ObjectDefault[] previousObjectDefaults = Array.Empty<ObjectDefault>();

        internal bool TryApply(SaveEnvelope envelope, out string diagnostic)
        {
            diagnostic = null;
            if (!TryMapScenes(out var sceneIds) ||
                !TryMapIds(items, StringComparer.Ordinal, out var itemIds) ||
                !TryMapIds(flags, StringComparer.Ordinal, out var flagIds) ||
                !TryMapIds(objects, StringComparer.OrdinalIgnoreCase, out var objectIds) ||
                !TryDialogueProgressMap(out var progressIds) || !TryFlagDefaults(out var flagDefaults) || !TryObjectDefaults(out var objectDefaults))
            {
                diagnostic = "SAVE_INVALID_MIGRATION";
                return false;
            }

            // Sparse values omitted in the source save still have their source version's defaults.
            foreach (var entry in flagDefaults)
                envelope.Flags.TryAdd(entry.Key, entry.Value);
            foreach (var entry in objectDefaults)
                envelope.ObjectStates.TryAdd(entry.Key, entry.Value);

            if (sceneIds.TryGetValue(envelope.SceneId, out var scene))
                envelope.SceneId = scene;
            if (Rename(envelope.Inventory, itemIds) && Rename(envelope.Flags, flagIds) &&
                Rename(envelope.ObjectStates, objectIds) && RenameDialogueProgress(envelope.DialogueProgress, progressIds))
                return true;

            diagnostic = "SAVE_MIGRATION_COLLISION";
            return false;
        }

        internal bool IsValid() =>
            TryMapScenes(out _) && TryMapIds(items, StringComparer.Ordinal, out _) &&
            TryMapIds(flags, StringComparer.Ordinal, out _) && TryMapIds(objects, StringComparer.OrdinalIgnoreCase, out _) &&
            TryDialogueProgressMap(out _) && TryFlagDefaults(out _) && TryObjectDefaults(out _);

        private bool TryMapScenes(out Dictionary<SceneId, SceneId> map)
        {
            map = new();
            var destinations = new HashSet<SceneId>();
            foreach (var row in scenes)
                if (!SceneId.TryParse(row.fromId, out var from) || !SceneId.TryParse(row.toId, out var to) ||
                    !map.TryAdd(from, to) || !destinations.Add(to))
                    return false;
            return true;
        }

        private static bool TryMapIds(IdRename[] rows, StringComparer comparer, out Dictionary<string, string> map)
        {
            map = new(comparer);
            var destinations = new HashSet<string>(comparer);
            foreach (var row in rows)
                if (string.IsNullOrWhiteSpace(row.fromId) || string.IsNullOrWhiteSpace(row.toId) ||
                    !map.TryAdd(row.fromId, row.toId) || !destinations.Add(row.toId))
                    return false;
            return true;
        }

        private bool TryDialogueProgressMap(out Dictionary<(string, string), (string, string)> map)
        {
            map = new();
            var destinationOwners = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in dialogueProgress)
            {
                if (string.IsNullOrWhiteSpace(row.fromDialogueId) || string.IsNullOrWhiteSpace(row.fromProgressId) ||
                    string.IsNullOrWhiteSpace(row.toDialogueId) || string.IsNullOrWhiteSpace(row.toProgressId) ||
                    !map.TryAdd((row.fromDialogueId, row.fromProgressId), (row.toDialogueId, row.toProgressId)))
                    return false;

                // Several values for one source dialogue are mutually exclusive in a slot.
                if (destinationOwners.TryGetValue(row.toDialogueId, out var owner) && owner != row.fromDialogueId)
                    return false;
                destinationOwners[row.toDialogueId] = row.fromDialogueId;
            }
            return true;
        }

        private static bool RenameDialogueProgress(Dictionary<string, string> data,
            Dictionary<(string, string), (string, string)> map)
        {
            if (data.Count == 0 || map.Count == 0)
                return true;
            var renamed = new Dictionary<string, string>(data.Count, data.Comparer);
            foreach (var entry in data)
            {
                var source = (entry.Key, entry.Value);
                var (dialogueId, progressId) = map.GetValueOrDefault(source, source);
                if (!renamed.TryAdd(dialogueId, progressId))
                    return false;
            }
            data.Clear();
            foreach (var entry in renamed)
                data.Add(entry.Key, entry.Value);
            return true;
        }

        private bool TryFlagDefaults(out Dictionary<string, StateValue> defaults)
        {
            defaults = new(StringComparer.Ordinal);
            foreach (var row in previousFlagDefaults)
                if (string.IsNullOrWhiteSpace(row.id) || !Enum.IsDefined(typeof(StateValueType), row.value.Type) ||
                    !defaults.TryAdd(row.id, row.value))
                    return false;
            return true;
        }

        private bool TryObjectDefaults(out Dictionary<string, ObjectStateKey> defaults)
        {
            defaults = new(StringComparer.OrdinalIgnoreCase);
            foreach (var row in previousObjectDefaults)
                if (string.IsNullOrWhiteSpace(row.id) || !row.state.IsValid || !defaults.TryAdd(row.id, row.state))
                    return false;
            return true;
        }

        private static bool Rename<T>(Dictionary<string, T> data, Dictionary<string, string> ids)
        {
            if (ids.Count == 0)
                return true;
            var renamed = new Dictionary<string, T>(data.Count, data.Comparer);
            foreach (var entry in data)
            {
                string id = ids.TryGetValue(entry.Key, out string replacement) ? replacement : entry.Key;
                if (!renamed.TryAdd(id, entry.Value))
                    return false;
            }
            data.Clear();
            foreach (var entry in renamed)
                data.Add(entry.Key, entry.Value);
            return true;
        }

        [Serializable]
        private struct IdRename
        {
            public string fromId;
            public string toId;
        }

        [Serializable]
        private struct DialogueProgressRename
        {
            public string fromDialogueId;
            public string fromProgressId;
            public string toDialogueId;
            public string toProgressId;
        }

        [Serializable]
        private struct FlagDefault
        {
            public string id;
            public StateValue value;
        }

        [Serializable]
        private struct ObjectDefault
        {
            public string id;
            public ObjectStateKey state;
        }
    }

    [Serializable]
    internal struct ContentMigrationStep
    {
        [SerializeField] private int fromVersion;
        [SerializeField] private int toVersion;
        [SerializeField] private ContentMigration migration;

        public int FromVersion => fromVersion;
        public int ToVersion => toVersion;
        public ContentMigration Migration => migration;

        public ContentMigrationStep(int fromVersion, int toVersion, ContentMigration migration)
        {
            this.fromVersion = fromVersion;
            this.toVersion = toVersion;
            this.migration = migration;
        }
    }
}
