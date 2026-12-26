using System;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class PuzzleRoomTemplate
    {
        [Serializable]
        private class Definitions
        {
            public StateDefinition[] flags = { new StateDefinition("power", new StateValue(false)) };
        }

        internal static void Populate(GameTemplates writer)
        {
            var states = ScriptableObject.CreateInstance<StateDefinitionsAsset>();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new Definitions()), states);
            writer.Assign(states, "StateDefinitions.asset", "stateDefinitions");
            writer.Add("Switch", -2, Color.yellow, new InteractionRule(RuleAuthoring.NewId(), true,
                Array.Empty<RuleCondition>(), new[] {
                new RuleAction(RuleAuthoring.NewId(), ActionKind.SetFlag, new ActionArgs("power", value: new StateValue(true))),
                Feedback("Power on") }));
            writer.Add("Door", 2, Color.cyan, Door(false, "Locked"), Door(true, "Open"));
        }

        private static InteractionRule Door(bool power, string message) =>
            new(RuleAuthoring.NewId(), true, new[] { new RuleCondition(ConditionKind.FlagEquals, "power", new StateValue(power)) },
                new[] { Feedback(message) });

        private static RuleAction Feedback(string message) =>
            new(RuleAuthoring.NewId(), ActionKind.ShowFeedback, new ActionArgs(text: message));
    }
}
