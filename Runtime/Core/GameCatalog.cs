using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DA2.AdventureFramework
{
    public sealed class GameCatalog : ScriptableObject
    {
        internal const int CurrentSchema = 1;

        [SerializeField] private GameId gameId;
        [SerializeField] private int contentVersion;
        [SerializeField] private int artifactSchema;
        [SerializeField] private string fingerprint;
        [SerializeField] private SceneId entrySceneId;
        [SerializeField] private SceneLocation[] scenes = Array.Empty<SceneLocation>();
        [SerializeField] private RuntimeDefinitions runtimeDefinitions;
        [SerializeField] private AudioLibrary audio;
        [SerializeField] private DialogueDefinition[] dialogues = Array.Empty<DialogueDefinition>();

        [SerializeField] private ContentMigrationStep[] migrations = Array.Empty<ContentMigrationStep>();

        internal IReadOnlyList<ContentMigrationStep> Migrations => Array.AsReadOnly(migrations);
        public GameId GameId => gameId;
        public int ContentVersion => contentVersion;
        public int ArtifactSchema => artifactSchema;
        public string Fingerprint => fingerprint;
        public SceneId EntrySceneId => entrySceneId;
        public IReadOnlyList<SceneLocation> Scenes => Array.AsReadOnly(scenes);
        public RuntimeDefinitions Definitions => runtimeDefinitions;
        public AudioLibrary Audio => audio;
        public IReadOnlyList<DialogueDefinition> Dialogues => Array.AsReadOnly(dialogues);

        internal void SetSnapshot(GameId id, int version, string digest, SceneId entry,
            SceneLocation[] locations, RuntimeDefinitions definitions, AudioLibrary audio = null,
            ContentMigrationStep[] migrationSteps = null, DialogueDefinition[] dialogueDefinitions = null)
        {
            gameId = id;
            contentVersion = version;
            artifactSchema = CurrentSchema;
            fingerprint = digest;
            entrySceneId = entry;
            scenes = locations;
            runtimeDefinitions = definitions;
            this.audio = audio;
            migrations = migrationSteps ?? Array.Empty<ContentMigrationStep>();
            dialogues = dialogueDefinitions ?? Array.Empty<DialogueDefinition>();
        }

        internal StateCatalog CreateStateCatalog()
        {
            var ids = scenes.Select(scene => scene.SceneId);
            var objects = runtimeDefinitions.ObjectStates.Select(state => state.CreateDefinition());
            return new StateCatalog(runtimeDefinitions.Items, runtimeDefinitions.Flags, objects, ids);
        }

        [Serializable]
        public struct SceneLocation
        {
            [SerializeField] private SceneId sceneId;
            [SerializeField] private string path;

            public SceneId SceneId => sceneId;
            public string Path => path;

            internal SceneLocation(SceneId id, string path)
            {
                sceneId = id;
                this.path = path;
            }
        }

        [Serializable]
        public sealed class RuntimeDefinitions
        {
            [SerializeField] private ItemDefinition[] items;
            [SerializeField] private StateDefinition[] flags;
            [SerializeField] private ObjectStateRecord[] objectStates;
            [SerializeField] private ObjectRuleSet[] rules;

            public IReadOnlyList<ItemDefinition> Items => Array.AsReadOnly(items);
            public IReadOnlyList<StateDefinition> Flags => Array.AsReadOnly(flags);
            public IReadOnlyList<ObjectStateRecord> ObjectStates => Array.AsReadOnly(objectStates);
            public IReadOnlyList<ObjectRuleSet> Rules => Array.AsReadOnly(rules);

            internal RuntimeDefinitions(StateDefinitionsAsset state, ObjectStateRecord[] objects, ObjectRuleSet[] ruleSets)
            {
                items = state ? state.Items.OrderBy(item => item.ItemId, StringComparer.Ordinal)
                    .Select(item => new ItemDefinition(item.ItemId, item.DisplayName, item.MaxStack, item.Icon)).ToArray()
                    : Array.Empty<ItemDefinition>();
                flags = state ? state.Flags.OrderBy(flag => flag.FlagId, StringComparer.Ordinal)
                    .Select(flag => new StateDefinition(flag.FlagId, flag.DefaultValue)).ToArray()
                    : Array.Empty<StateDefinition>();
                objectStates = objects;
                rules = ruleSets;
            }
        }

        [Serializable]
        public sealed class ObjectStateRecord
        {
            [SerializeField] private string objectId;
            [SerializeField] private ObjectStateKey defaultState;
            [SerializeField] private ObjectStateKey[] keys;

            public string ObjectId => objectId;

            internal ObjectStateRecord(ObjectStateDefinition definition)
            {
                objectId = definition.ObjectId;
                defaultState = definition.DefaultState;
                keys = definition.Keys.OrderBy(key => key.ToString(), StringComparer.Ordinal).ToArray();
            }

            internal ObjectStateDefinition CreateDefinition() => new(objectId, defaultState, keys);
        }
    }
}
