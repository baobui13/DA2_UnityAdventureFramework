using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    public enum StateValueType { Bool, Int32, String }

    [Serializable]
    public struct StateValue : IEquatable<StateValue>
    {
        [SerializeField] private StateValueType type;
        [SerializeField] private bool boolValue;
        [SerializeField] private int intValue;
        [SerializeField] private string stringValue;

        public StateValueType Type => type;
        public StateValue(bool value) : this() => boolValue = value;
        public StateValue(int value) : this() { type = StateValueType.Int32; intValue = value; }
        public StateValue(string value) : this() { type = StateValueType.String; stringValue = value ?? ""; }

        internal object ToSaveValue() => type switch
        {
            StateValueType.Bool => boolValue,
            StateValueType.Int32 => intValue,
            StateValueType.String => stringValue ?? "",
            _ => throw new InvalidOperationException("Unknown state value type.")
        };

        public bool Equals(StateValue other) => type == other.type && type switch
        {
            StateValueType.Bool => boolValue == other.boolValue,
            StateValueType.Int32 => intValue == other.intValue,
            StateValueType.String => string.Equals(stringValue ?? "", other.stringValue ?? "", StringComparison.Ordinal),
            _ => false
        };

        public override bool Equals(object obj) => obj is StateValue other && Equals(other);
        public override int GetHashCode() => type switch
        {
            StateValueType.Bool => HashCode.Combine(type, boolValue),
            StateValueType.Int32 => HashCode.Combine(type, intValue),
            _ => HashCode.Combine(type, stringValue ?? "")
        };
    }

    [Serializable]
    public sealed class ItemDefinition
    {
        [SerializeField] private string itemId;
        [SerializeField] private string displayName;
        [SerializeField] private Sprite icon;
        [SerializeField] private int maxStack = 1;

        public string ItemId => itemId;
        public string DisplayName => displayName;
        public Sprite Icon => icon;
        public int MaxStack => maxStack;

        public ItemDefinition(string itemId, string displayName, int maxStack, Sprite icon = null)
        {
            this.itemId = itemId;
            this.displayName = displayName;
            this.maxStack = maxStack;
            this.icon = icon;
        }
    }

    [Serializable]
    public sealed class StateDefinition
    {
        [SerializeField] private string flagId;
        [SerializeField] private StateValueType valueType;
        [SerializeField] private StateValue defaultValue;

        public string FlagId => flagId;
        public StateValueType ValueType => valueType;
        public StateValue DefaultValue => defaultValue;

        public StateDefinition(string flagId, StateValue defaultValue)
        {
            this.flagId = flagId;
            valueType = defaultValue.Type;
            this.defaultValue = defaultValue;
        }
    }

    public sealed class ObjectStateDefinition
    {
        private readonly HashSet<ObjectStateKey> keys;
        public string ObjectId { get; }
        public ObjectStateKey DefaultState { get; }
        internal IEnumerable<ObjectStateKey> Keys => keys;

        public ObjectStateDefinition(string objectId, ObjectStateKey defaultState, IEnumerable<ObjectStateKey> validKeys)
        {
            if (string.IsNullOrWhiteSpace(objectId) || !defaultState.IsValid)
                throw new ArgumentException("Object state requires an ID and a default key.");

            ObjectId = objectId;
            DefaultState = defaultState;
            keys = new HashSet<ObjectStateKey> { defaultState };
            foreach (var key in validKeys)
                if (!key.IsValid || (!keys.Add(key) && !key.Equals(defaultState)))
                    throw new ArgumentException("Object state keys must be valid and unique.", nameof(validKeys));
        }

        public bool Allows(ObjectStateKey key) => keys.Contains(key);

        public static ObjectStateDefinition FromBinding(AdventureObjectIdentity identity, ObjectStateBinding binding)
        {
            if (!identity || (binding && !string.Equals(binding.TargetId, identity.InstanceId, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Object state binding must belong to the supplied identity.");

            var keys = new List<ObjectStateKey>();
            if (binding)
                foreach (var presentation in binding.PresentationMap)
                    keys.Add(presentation.State);
            return new ObjectStateDefinition(identity.InstanceId, identity.AuthoredDefaults.State, keys);
        }
    }

    public sealed class StateCatalog
    {
        private readonly Dictionary<string, ItemDefinition> items = new(StringComparer.Ordinal);
        private readonly Dictionary<string, StateDefinition> flags = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ObjectStateDefinition> objects = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<SceneId> scenes = new();

        public StateCatalog(IEnumerable<ItemDefinition> items, IEnumerable<StateDefinition> flags,
            IEnumerable<ObjectStateDefinition> objects, IEnumerable<SceneId> scenes)
        {
            foreach (var item in items)
                if (item == null || string.IsNullOrWhiteSpace(item.ItemId) || string.IsNullOrWhiteSpace(item.DisplayName) ||
                    item.MaxStack is < 1 or > 999 || !this.items.TryAdd(item.ItemId, item))
                    throw new ArgumentException("Items require unique IDs, labels and stack limits from 1 to 999.", nameof(items));

            foreach (var flag in flags)
                if (flag == null || string.IsNullOrWhiteSpace(flag.FlagId) || !Enum.IsDefined(typeof(StateValueType), flag.ValueType) ||
                    flag.DefaultValue.Type != flag.ValueType || !this.flags.TryAdd(flag.FlagId, flag))
                    throw new ArgumentException("Flags require unique IDs and a default matching their declared type.", nameof(flags));

            foreach (var obj in objects)
                if (obj == null || !this.objects.TryAdd(obj.ObjectId, obj))
                    throw new ArgumentException("Object state requires unique IDs.", nameof(objects));

            foreach (var scene in scenes)
                if (!scene.IsValid || !this.scenes.Add(scene))
                    throw new ArgumentException("Scenes require valid and unique IDs.", nameof(scenes));
        }

        public bool TryGetItem(string id, out ItemDefinition definition) => items.TryGetValue(id ?? "", out definition);
        public bool TryGetFlag(string id, out StateDefinition definition) => flags.TryGetValue(id ?? "", out definition);
        public bool TryGetObject(string id, out ObjectStateDefinition definition) => objects.TryGetValue(id ?? "", out definition);
        public bool ContainsScene(SceneId id) => scenes.Contains(id);
    }
}
