using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [CreateAssetMenu(fileName = "Dialogue", menuName = "Adventure Framework/Dialogue")]
    public sealed class DialogueDefinition : ScriptableObject
    {
        public const string End = "End";

        [SerializeField] private string dialogueId;
        [SerializeField] private string entryNodeId;
        [SerializeField] private DialogueNode[] nodes = Array.Empty<DialogueNode>();

        public string DialogueId => dialogueId;
        public string EntryNodeId => entryNodeId;
        public IReadOnlyList<DialogueNode> Nodes => Array.AsReadOnly(nodes);

        internal void Configure(string id, string entry, params DialogueNode[] graph)
        {
            dialogueId = id;
            entryNodeId = entry;
            nodes = (DialogueNode[])graph.Clone();
        }
    }

    [Serializable]
    public sealed class DialogueNode
    {
        [SerializeField] private string nodeId;
        [SerializeField] private string speaker;
        [SerializeField, TextArea] private string text;
        [SerializeField] private bool canClose;
        [SerializeField] private string next;
        [SerializeField] private DialogueChoice[] choices = Array.Empty<DialogueChoice>();

        public string NodeId => nodeId;
        public string Speaker => speaker;
        public string Text => text;
        public bool CanClose => canClose;
        public string Next => next;
        public IReadOnlyList<DialogueChoice> Choices => Array.AsReadOnly(choices);

        internal DialogueNode(string id, string speaker, string text, string next,
            bool canClose = false, params DialogueChoice[] choices)
        {
            nodeId = id;
            this.speaker = speaker;
            this.text = text;
            this.next = next;
            this.canClose = canClose;
            this.choices = (DialogueChoice[])choices.Clone();
        }
    }

    [Serializable]
    public sealed class DialogueChoice
    {
        [SerializeField] private string choiceId;
        [SerializeField] private string label;
        [SerializeField] private RuleCondition[] conditions = Array.Empty<RuleCondition>();
        [SerializeField] private RuleAction[] effects = Array.Empty<RuleAction>();
        [SerializeField] private string next;
        [SerializeField] private string progressId;

        public string ChoiceId => choiceId;
        public string Label => label;
        public IReadOnlyList<RuleCondition> Conditions => Array.AsReadOnly(conditions);
        public IReadOnlyList<RuleAction> Effects => Array.AsReadOnly(effects);
        public string Next => next;
        public string ProgressId => progressId;

        internal DialogueChoice(string id, string label, string next, RuleCondition[] conditions = null,
            RuleAction[] effects = null, string progress = null)
        {
            choiceId = id;
            this.label = label;
            this.next = next;
            this.conditions = conditions ?? Array.Empty<RuleCondition>();
            this.effects = effects ?? Array.Empty<RuleAction>();
            progressId = progress;
        }
    }
}
