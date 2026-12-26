using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor
{
    internal enum ReferenceKind { Scene, Object, AudioCue, AnimationCue, Item, Flag, Dialogue }
    internal enum UsageRole { Definition, RequiredMirror, Direct, Implicit, History }

    internal readonly struct ReferenceKey : IEquatable<ReferenceKey>
    {
        internal readonly GameId Game;
        internal readonly ReferenceKind Kind;
        internal readonly string Id, Scope;

        internal ReferenceKey(GameId game, ReferenceKind kind, string id, string owner = null)
        {
            Game = game;
            Kind = kind;
            Id = kind == ReferenceKind.Scene && SceneId.TryParse(id, out var scene) ? scene.ToString() :
                kind == ReferenceKind.Object ? id?.ToLowerInvariant() : id;
            Scope = kind == ReferenceKind.AnimationCue ? owner?.ToLowerInvariant() : null;
        }

        public bool Equals(ReferenceKey other) =>
            Game == other.Game && Kind == other.Kind && Id == other.Id && Scope == other.Scope;
        public override bool Equals(object obj) => obj is ReferenceKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Game, Kind, Id, Scope);
    }

    // Value types only. A snapshot must outlive any preview scene used to build it.
    internal struct FieldLocator
    {
        internal string Source, SetId, RuleId, MemberId, NodeId, ChoiceId, RowKey, Field, ExpectedKind;
        internal InteractionTrigger? Trigger;
    }

    internal struct UsageContext
    {
        internal string SceneGuid, OwnerId, Hierarchy, AssetPath;
        internal int RuleOrdinal, StepOrdinal;
        internal bool Disabled;
        internal string MemberSnapshot;
    }

    internal readonly struct UsageRow
    {
        internal readonly ReferenceKey Key;
        internal readonly FieldLocator Location;
        internal readonly UsageContext Context;
        internal readonly UsageRole Role;
        internal readonly string Raw, Error;

        internal UsageRow(ReferenceKey key, FieldLocator location, UsageContext context, UsageRole role,
            string raw, string error)
        {
            Key = key;
            Location = location;
            Context = context;
            Role = role;
            Raw = raw;
            Error = error;
        }
    }

    internal sealed class ReferenceFields
    {
        readonly GameId game;
        readonly List<UsageRow> rows = new();
        internal IReadOnlyList<UsageRow> Rows => rows;
        internal ReferenceFields(GameId game) => this.game = game;

        internal static string Source(Object value)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(value);
            return id.targetObjectId == 0 || id.assetGUID.Empty()
                ? "session:" + value.GetEntityId() : id.ToString();
        }

        void Add(FieldLocator loc, UsageContext context, ReferenceKind kind, string field, string raw,
            UsageRole role = UsageRole.Direct, string scope = null, string error = null)
        {
            loc.Field = field;
            if (kind == ReferenceKind.Object && role == UsageRole.Direct && string.IsNullOrEmpty(raw))
                role = UsageRole.Implicit;
            var id = role == UsageRole.Implicit ? context.OwnerId : raw;
            if (kind == ReferenceKind.Scene && !SceneId.TryParse(id, out _)) error ??= "INVALID_SCENE";
            if (kind == ReferenceKind.Object && !ObjectAuthoring.IsValidId(id)) error ??= "INVALID_OBJECT";
            if (kind == ReferenceKind.AnimationCue && !ObjectAuthoring.IsValidId(scope)) error ??= "INVALID_SCOPE";
            if (string.IsNullOrWhiteSpace(id)) error ??= "MISSING_ID";
            rows.Add(new UsageRow(new ReferenceKey(game, kind, id, scope), loc, context, role, raw, error));
        }

        internal void Members(FieldLocator loc, UsageContext context, IReadOnlyList<RuleCondition> conditions,
            IReadOnlyList<RuleAction> actions)
        {
            for (int i = 0; i < conditions.Count; i++)
            {
                var condition = conditions[i];
                context.StepOrdinal = i + 1;
                context.MemberSnapshot = JsonUtility.ToJson(condition);
                loc.MemberId = condition?.ConditionId;
                loc.ExpectedKind = condition?.Kind.ToString();
                var kind = condition?.Kind switch
                {
                    ConditionKind.HasItem or ConditionKind.SelectedItemIs => ReferenceKind.Item,
                    ConditionKind.FlagEquals => ReferenceKind.Flag,
                    ConditionKind.ObjectStateEquals => ReferenceKind.Object,
                    _ => throw new InvalidOperationException("Unknown or missing condition " + loc.MemberId)
                };
                Add(loc, context, kind, "condition.operand", condition.Operand);
            }

            for (int i = 0; i < actions.Count; i++)
            {
                var action = actions[i] ?? throw new InvalidOperationException("Missing action in " + loc.RuleId);
                context.StepOrdinal = i + 1;
                context.MemberSnapshot = JsonUtility.ToJson(action);
                loc.MemberId = action.ActionId;
                loc.ExpectedKind = action.Kind.ToString();
                var args = action.Args;
                switch (action.Kind)
                {
                    case ActionKind.ShowFeedback: continue;
                    case ActionKind.LoadScene:
                        Add(loc, context, ReferenceKind.Scene, "action.args.scene.value", args.Scene.ToString());
                        continue;
                }

                var kind = action.Kind switch
                {
                    ActionKind.GiveItem or ActionKind.ConsumeItem => ReferenceKind.Item,
                    ActionKind.SetFlag => ReferenceKind.Flag,
                    ActionKind.SetObjectState or ActionKind.PlayAnimation => ReferenceKind.Object,
                    ActionKind.PlayAudio => ReferenceKind.AudioCue,
                    ActionKind.StartDialogue => ReferenceKind.Dialogue,
                    _ => throw new InvalidOperationException("Unknown action " + loc.MemberId)
                };
                Add(loc, context, kind, "action.args.operand", args.Operand);
                if (action.Kind == ActionKind.PlayAnimation)
                    Add(loc, context, ReferenceKind.AnimationCue, "action.args.text", args.Text,
                        scope: string.IsNullOrEmpty(args.Operand) ? context.OwnerId : args.Operand);
            }
        }

        internal void Read(Object source, UsageContext context = default)
        {
            var loc = new FieldLocator { Source = Source(source) };
            if (source is ScriptableObject) context.AssetPath = AssetDatabase.GetAssetPath(source);
            void Definition(ReferenceKind kind, string field, string value, string scope = null) =>
                Add(loc, context, kind, field, value, UsageRole.Definition, scope);
            void Mirror(string field, string value) =>
                Add(loc, context, ReferenceKind.Object, field, value, UsageRole.RequiredMirror,
                    error: string.Equals(context.OwnerId, value, StringComparison.OrdinalIgnoreCase) ? null : "OWNER_MISMATCH");

            switch (source)
            {
                case GameConfig config:
                    Add(loc, context, ReferenceKind.Scene, "entrySceneId.value", config.EntrySceneId.ToString());
                    foreach (var registration in config.Scenes)
                    {
                        loc.RowKey = registration.UnityGuid;
                        Definition(ReferenceKind.Scene, "scenes.sceneId.value", registration.SceneId.ToString());
                    }
                    break;
                case AdventureSceneEntry entry:
                    Add(loc, context, ReferenceKind.Scene, "sceneId.value", entry.SceneId.ToString(), UsageRole.RequiredMirror);
                    break;
                case AdventureObjectIdentity identity:
                    Definition(ReferenceKind.Object, "instanceId", identity.InstanceId);
                    break;
                case ObjectStateBinding state: Mirror("targetId", state.TargetId); break;
                case ObjectBinding binding:
                    Mirror("targetId", binding.TargetId);
                    if (binding.RuleSet) Read(binding.RuleSet, context);
                    break;
                case AnimationBinding animation:
                    foreach (var cue in animation.CueMap)
                    {
                        loc.RowKey = JsonUtility.ToJson(cue);
                        Definition(ReferenceKind.AnimationCue, "cueMap.key", cue.Key, animation.TargetId);
                    }
                    break;
                case ObjectRuleSet set:
                    loc.SetId = set.RuleSetId;
                    Mirror("ownerObjectId", set.OwnerObjectId);
                    foreach (var trigger in set.TriggerBindings)
                    {
                        loc.Trigger = trigger.Trigger;
                        context.RuleOrdinal = 0;
                        foreach (var rule in trigger.Rules)
                        {
                            context.RuleOrdinal++;
                            context.Disabled = !rule.Enabled;
                            loc.RuleId = rule.RuleId;
                            Members(loc, context, rule.Conditions, rule.Actions);
                        }
                    }
                    break;
                case DialogueDefinition dialogue:
                    Definition(ReferenceKind.Dialogue, "dialogueId", dialogue.DialogueId);
                    foreach (var node in dialogue.Nodes)
                    foreach (var choice in node.Choices)
                    {
                        loc.NodeId = node.NodeId;
                        loc.ChoiceId = choice.ChoiceId;
                        Members(loc, context, choice.Conditions, choice.Effects);
                    }
                    break;
                case StateDefinitionsAsset definitions:
                    foreach (var item in definitions.Items)
                    {
                        loc.RowKey = JsonUtility.ToJson(item);
                        Definition(ReferenceKind.Item, "items.itemId", item.ItemId);
                    }
                    foreach (var flag in definitions.Flags)
                    {
                        loc.RowKey = JsonUtility.ToJson(flag);
                        Definition(ReferenceKind.Flag, "flags.flagId", flag.FlagId);
                    }
                    break;
                case AudioLibrary audio:
                    foreach (var cue in audio.Cues)
                    {
                        loc.RowKey = JsonUtility.ToJson(cue);
                        Definition(ReferenceKind.AudioCue, "cues.cueId", cue.CueId);
                    }
                    foreach (var profile in audio.Profiles)
                    {
                        loc.RowKey = JsonUtility.ToJson(profile);
                        Add(loc, context, ReferenceKind.Scene, "profiles.sceneId.value", profile.SceneId.ToString());
                        if (!string.IsNullOrEmpty(profile.Music))
                            Add(loc, context, ReferenceKind.AudioCue, "profiles.music", profile.Music);
                        if (!string.IsNullOrEmpty(profile.Ambience))
                            Add(loc, context, ReferenceKind.AudioCue, "profiles.ambience", profile.Ambience);
                    }
                    break;
                case ContentMigration migration:
                    History(migration, loc, context);
                    break;
            }
        }

        void History(ContentMigration migration, FieldLocator loc, UsageContext context)
        {
            using var data = new SerializedObject(migration);
            void ReadArray(string name, ReferenceKind kind, params string[] fields)
            {
                var array = data.FindProperty(name);
                for (int i = 0; i < array.arraySize; i++)
                {
                    var row = array.GetArrayElementAtIndex(i);
                    loc.RowKey = row.contentHash.ToString();
                    foreach (var field in fields)
                        Add(loc, context, kind, name + "." + field, row.FindPropertyRelative(field).stringValue,
                            UsageRole.History);
                }
            }
            ReadArray("scenes", ReferenceKind.Scene, "fromId", "toId");
            ReadArray("objects", ReferenceKind.Object, "fromId", "toId");
            ReadArray("items", ReferenceKind.Item, "fromId", "toId");
            ReadArray("flags", ReferenceKind.Flag, "fromId", "toId");
            ReadArray("dialogueProgress", ReferenceKind.Dialogue, "fromDialogueId", "toDialogueId");
            ReadArray("previousFlagDefaults", ReferenceKind.Flag, "id");
            ReadArray("previousObjectDefaults", ReferenceKind.Object, "id");
        }
    }
}
