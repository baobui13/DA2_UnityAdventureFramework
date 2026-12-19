using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ContentConfig : ScriptableObject
    {
        [SerializeField] private StateDefinitionsAsset stateDefinitions;

        public StateDefinitionsAsset StateDefinitions => stateDefinitions;
    }
}
