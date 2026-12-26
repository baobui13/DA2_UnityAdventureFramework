using System;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class NpcDialogueTemplate
    {
        internal static void Populate(GameTemplates writer)
        {
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            string entry = RuleAuthoring.NewId();
            dialogue.Configure(RuleAuthoring.NewId(), entry,
                new DialogueNode(entry, "Guide", "Welcome, traveller. Click me again whenever you need directions.",
                    DialogueDefinition.End, true));
            writer.Assign(dialogue, "Dialogue.asset", "dialogues");
            writer.Add("Guide", 0, Color.green, new InteractionRule(RuleAuthoring.NewId(), true,
                Array.Empty<RuleCondition>(), new[] { new RuleAction(RuleAuthoring.NewId(), ActionKind.StartDialogue,
                    new ActionArgs(dialogue.DialogueId)) }));
        }
    }
}
