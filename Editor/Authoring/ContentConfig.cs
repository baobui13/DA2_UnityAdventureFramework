using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ContentConfig : ScriptableObject
    {
        [SerializeField] private StateDefinitionsAsset stateDefinitions;

        [SerializeField] private AudioLibrary audio;

        [SerializeField] private DialogueDefinition[] dialogues = Array.Empty<DialogueDefinition>();

        public IReadOnlyList<DialogueDefinition> Dialogues => Array.AsReadOnly(dialogues);
        public AudioLibrary Audio => audio;
        public StateDefinitionsAsset StateDefinitions => stateDefinitions;
    }
}
