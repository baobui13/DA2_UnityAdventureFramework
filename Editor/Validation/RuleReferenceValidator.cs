using System;
using System.Collections.Generic;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal static class RuleReferenceValidator
    {
        internal static void Validate(ObjectRuleSet set, string owner, SceneId source, string bindingLocator,
            StateCatalog catalog, HashSet<string> objectIds,
            Dictionary<string, HashSet<string>> animationCues, IReadOnlyDictionary<string, AudioCue> audioCues,
            ValidationReport report, DialogueValidator dialogues,
            Dictionary<SceneId, Dictionary<string, string>> destinations)
        {
            string path = AssetDatabase.GetAssetPath(set);
            if (!string.Equals(owner, set.OwnerObjectId, StringComparison.OrdinalIgnoreCase) || !objectIds.Contains(owner))
                report.Error("RULE_OWNER_INVALID", "Object", owner, bindingLocator, "Assign the ruleset to its owning Object.");
            if (string.IsNullOrEmpty(path))
                path = bindingLocator;

            void Invalid(string id, string message) => report.Error("RULE_BAD_REFERENCE", "Rule", id, path, message);

            if (string.IsNullOrWhiteSpace(set.RuleSetId))
                Invalid(null, "Ruleset ID is missing.");
            var triggers = new HashSet<InteractionTrigger>();
            var ruleIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in set.TriggerBindings)
            {
                if (binding == null || !Enum.IsDefined(typeof(InteractionTrigger), binding.Trigger) || !triggers.Add(binding.Trigger))
                {
                    Invalid(null, "Trigger bindings must be valid and unique.");
                    continue;
                }

                bool covered = false;
                foreach (var rule in binding.Rules)
                {
                    if (rule == null || string.IsNullOrWhiteSpace(rule.RuleId) || !ruleIds.Add(rule.RuleId))
                    {
                        Invalid(rule?.RuleId, "Rules must have unique IDs within the ruleset.");
                        continue;
                    }

                    void InvalidOperand(string message)
                    {
                        var severity = rule.Enabled ? AdventureSeverity.Error : AdventureSeverity.Warning;
                        report.Add(new AdventureDiagnostic("RULE_BAD_REFERENCE", severity, message,
                            report.GameId, "Rule", rule.RuleId, path));
                    }

                    if (rule.Enabled && covered)
                        report.Add(new AdventureDiagnostic("RULE_UNREACHABLE", AdventureSeverity.Warning,
                            "A previous unconditional rule handles this trigger first.", report.GameId, "Rule", rule.RuleId, path));
                    covered |= rule.Enabled && rule.Conditions.Count == 0;

                    foreach (var condition in rule.Conditions)
                        if (!ValidCondition(condition, owner, catalog))
                            InvalidOperand($"Condition {condition?.ConditionId} has an invalid operand, type or comparison.");

                    if (rule.Enabled && rule.Actions.Count == 0)
                        Invalid(rule.RuleId, "An enabled rule needs an action.");

                    var actionIds = new HashSet<string>(StringComparer.Ordinal);
                    bool changesScene = rule.Actions.Count > 0 && rule.Actions[rule.Actions.Count - 1] is { Kind: ActionKind.LoadScene } terminal &&
                        terminal.Args.Scene != source;
                    for (int index = 0; index < rule.Actions.Count; index++)
                    {
                        var action = rule.Actions[index];
                        if (action == null || string.IsNullOrWhiteSpace(action.ActionId) || !actionIds.Add(action.ActionId))
                            InvalidOperand($"Action {action?.ActionId} needs a unique ID.");
                        else if (action.Kind == ActionKind.StartDialogue)
                            dialogues.CheckStart(rule, action, index == rule.Actions.Count - 1, owner, path);
                        else if (action.Kind == ActionKind.LoadScene && action.Args.DestinationPointId.Length != 0 &&
                            (action.Args.Scene == source || !destinations.TryGetValue(action.Args.Scene, out var points) ||
                             !points.ContainsKey(action.Args.DestinationPointId)))
                            InvalidOperand($"Scene {source}, owner {owner}, rule {rule.RuleId}, action {action.ActionId} · " +
                                $"args.destinationPointId '{action.Args.DestinationPointId}' is invalid for scene {action.Args.Scene}.");
                        else if (!ValidAction(action, owner, catalog, objectIds, index == rule.Actions.Count - 1, changesScene))
                            InvalidOperand($"Action {action.ActionId} has an invalid operand, type, quantity or position.");
                        else if (action.Kind == ActionKind.PlayAnimation &&
                            (!animationCues.TryGetValue(Target(action.Args.Operand, owner), out var cues) ||
                                !cues.Contains(action.Args.Text)))
                            InvalidOperand($"Animation cue '{action.Args.Text}' must be mapped on a target in the rule's scene.");
                        else if (action.Kind == ActionKind.PlayAudio &&
                            (!audioCues.TryGetValue(action.Args.Operand, out var audio) || audio.Category != AudioCategory.Sfx ||
                                (audio.Spatial && action.Args.GlobalAfterTransition)))
                            InvalidOperand($"Audio cue '{action.Args.Operand}' must be an SFX cue. Global audio cannot be spatial.");
                    }
                }
            }
        }

        internal static bool ValidCondition(RuleCondition condition, string owner, StateCatalog catalog)
        {
            if (condition == null || condition.Comparison !=
                (condition.Kind == ConditionKind.HasItem ? RuleComparison.AtLeast : RuleComparison.Equals))
                return false;

            return condition.Kind switch
            {
                ConditionKind.HasItem => condition.Quantity > 0 && catalog.TryGetItem(condition.Operand, out _),
                ConditionKind.SelectedItemIs => catalog.TryGetItem(condition.Operand, out _),
                ConditionKind.FlagEquals => FlagMatches(catalog, condition.Operand, condition.Value),
                ConditionKind.ObjectStateEquals => ObjectMatches(catalog, condition.Operand, owner, condition.ObjectState),
                _ => false
            };
        }

        internal static bool ValidAction(RuleAction action, string owner, StateCatalog catalog, HashSet<string> objectIds,
            bool last, bool changesScene)
        {
            var args = action.Args;
            return action.Kind switch
            {
                ActionKind.GiveItem or ActionKind.ConsumeItem => catalog.TryGetItem(args.Operand, out var item) &&
                    args.Quantity > 0 && args.Quantity <= item.MaxStack,
                ActionKind.SetFlag => FlagMatches(catalog, args.Operand, args.Value),
                ActionKind.SetObjectState => ObjectMatches(catalog, args.Operand, owner, args.ObjectState),
                ActionKind.LoadScene => last && catalog.ContainsScene(args.Scene),
                ActionKind.ShowFeedback => !changesScene && !string.IsNullOrWhiteSpace(args.Text),
                ActionKind.PlayAudio => (!changesScene || args.GlobalAfterTransition) && !string.IsNullOrWhiteSpace(args.Operand),
                ActionKind.PlayAnimation => !changesScene && !string.IsNullOrWhiteSpace(args.Text) &&
                    objectIds.Contains(Target(args.Operand, owner)),
                _ => false
            };
        }

        private static bool FlagMatches(StateCatalog catalog, string id, StateValue value) =>
            catalog.TryGetFlag(id, out var flag) && flag.ValueType == value.Type;

        private static string Target(string operand, string owner) => string.IsNullOrEmpty(operand) ? owner : operand;

        private static bool ObjectMatches(StateCatalog catalog, string operand, string owner, ObjectStateKey key) =>
            catalog.TryGetObject(Target(operand, owner), out var definition) && definition.Allows(key);
    }
}
