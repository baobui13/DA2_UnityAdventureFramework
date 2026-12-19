using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ContentConfig : ScriptableObject
    {
        [SerializeField] private StateDefinitionsAsset stateDefinitions;

        [SerializeField] private AudioLibrary audio;

        public AudioLibrary Audio => audio;
        public StateDefinitionsAsset StateDefinitions => stateDefinitions;
    }
}
