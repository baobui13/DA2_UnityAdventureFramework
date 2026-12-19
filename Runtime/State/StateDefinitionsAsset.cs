using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [CreateAssetMenu(menuName = "Adventure Framework/State Definitions")]
    public sealed class StateDefinitionsAsset : ScriptableObject
    {
        [SerializeField] private ItemDefinition[] items = Array.Empty<ItemDefinition>();
        [SerializeField] private StateDefinition[] flags = Array.Empty<StateDefinition>();

        internal IReadOnlyList<ItemDefinition> Items => items;
        internal IReadOnlyList<StateDefinition> Flags => flags;

        public StateCatalog CreateCatalog(IEnumerable<ObjectStateDefinition> objects, IEnumerable<SceneId> scenes) =>
            new(items, flags, objects, scenes);
    }
}
