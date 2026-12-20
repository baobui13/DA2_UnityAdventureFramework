using System;
using System.Collections.Generic;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class DialogueValidator
    {
        private readonly Dictionary<string, DialogueDefinition> definitions = new(StringComparer.Ordinal);
        private readonly HashSet<string> registeredIds = new(StringComparer.Ordinal);
        private readonly HashSet<(string dialogue, string owner)> checkedOwners = new();
        private readonly HashSet<(string dialogue, string node)> unreachableNodes = new();
        private readonly StateCatalog catalog;
        private readonly HashSet<string> objectIds;
        private readonly ValidationReport report;

        internal IReadOnlyDictionary<string, DialogueDefinition> Definitions => definitions;

        internal DialogueValidator(ContentConfig config, StateCatalog catalog, HashSet<string> objectIds,
            ValidationReport report)
        {
            this.catalog = catalog;
            this.objectIds = objectIds;
            this.report = report;
            if (!config)
                return;

            string configPath = AssetDatabase.GetAssetPath(config);
            var entries = config.Dialogues;
            for (int index = 0; index < entries.Count; index++)
            {
                var definition = entries[index];
                if (!definition)
                {
                    report.Error("DIALOGUE_DEFINITION_MISSING", "Dialogue", null, configPath,
                        $"Dialogue slot {index + 1} has a missing asset.", "Assign a Dialogue Definition or remove the slot.");
                    continue;
                }

                string id = definition.DialogueId;
                string path = AssetDatabase.GetAssetPath(definition);
                bool hasAssetPath = EditorUtility.IsPersistent(definition) && !string.IsNullOrEmpty(path);
                string AssetLocator() => hasAssetPath ? ValidationReport.DialogueLocator(definition) : configPath;
                if (!string.IsNullOrWhiteSpace(id) && !registeredIds.Add(id))
                {
                    definitions.Remove(id);
                    report.Error("DIALOGUE_ID_DUPLICATE", "Dialogue", id, AssetLocator(),
                        $"Dialogue ID '{id}' appears more than once in Content Config.",
                        "Remove duplicate references or set a distinct Dialogue ID and update the affected rules.");
                    continue;
                }
                if (!hasAssetPath || !GameCatalogCompiler.IsRuntimeAssetPath(path))
                {
                    report.Error("DIALOGUE_ASSET_UNAVAILABLE", "Dialogue", id, AssetLocator(),
                        $"Dialogue '{id}' needs a saved runtime asset.", "Assign a Dialogue asset outside Editor and StreamingAssets.");
                    continue;
                }

                try
                {
                    var graph = new DialogueGraph(definition, node =>
                    {
                        unreachableNodes.Add((id, node));
                        report.Add(new AdventureDiagnostic("DIALOGUE_NODE_UNREACHABLE", AdventureSeverity.Warning,
                            $"Node '{node}' has no path from entry '{definition.EntryNodeId}'.", report.GameId, "Dialogue", node,
                            ValidationReport.DialogueLocator(definition, node),
                            "Link the node from a reachable line or choice if it should appear in play."));
                    });
                    definitions.Add(graph.Id, definition);
                }
                catch (ArgumentException error)
                {
                    string node = (error as DialogueGraphError)?.NodeId;
                    report.Error("DIALOGUE_GRAPH_INVALID", "Dialogue", node ?? id, ValidationReport.DialogueLocator(definition, node), error.Message,
                        "Open the dialogue and correct the graph at the reported node or entry.");
                    continue;
                }

                CheckOperands(definition, owner: null);
            }
        }

        internal void CheckStart(InteractionRule rule, RuleAction action, bool last, string owner, string ruleLocator)
        {
            if (!last)
            {
                RuleIssue("DIALOGUE_RULE_NOT_TERMINAL", "Start Dialogue must be the last action.",
                    "Move Start Dialogue to the end of the rule.");
                return;
            }

            string id = action.Args.Operand;
            if (string.IsNullOrWhiteSpace(id) || !registeredIds.Contains(id))
            {
                RuleIssue("DIALOGUE_RULE_TARGET_MISSING", $"Start Dialogue action '{action.ActionId}' uses unknown Dialogue ID '{id}'.",
                    "Assign a Dialogue Definition in Content Config and use its Dialogue ID.");
                return;
            }

            if (rule.Enabled && definitions.TryGetValue(id, out var definition) && checkedOwners.Add((id, owner)))
                CheckOperands(definition, owner);

            void RuleIssue(string code, string message, string fix) =>
                report.Add(new AdventureDiagnostic(code, rule.Enabled ? AdventureSeverity.Error : AdventureSeverity.Warning,
                    message, report.GameId, "Rule", rule.RuleId, ruleLocator, fix));
        }

        private void CheckOperands(DialogueDefinition definition, string owner)
        {
            foreach (var node in definition.Nodes)
            foreach (var choice in node.Choices)
            {
                foreach (var condition in choice.Conditions)
                {
                    bool usesOwner = condition is { Kind: ConditionKind.ObjectStateEquals } && string.IsNullOrEmpty(condition.Operand);
                    if (usesOwner == (owner != null) && !RuleReferenceValidator.ValidCondition(condition, owner, catalog))
                        Invalid($"Condition '{condition?.ConditionId}' with operand '{condition?.Operand}' has an invalid reference, type or comparison.",
                            "Check the condition's reference and comparison against the game definitions.");
                }

                foreach (var effect in choice.Effects)
                {
                    bool usesOwner = effect.Kind == ActionKind.SetObjectState && string.IsNullOrEmpty(effect.Args.Operand);
                    if (usesOwner == (owner != null) &&
                        !RuleReferenceValidator.ValidAction(effect, owner, catalog, objectIds, last: false, changesScene: false))
                        Invalid($"Effect '{effect.ActionId}' with operand '{effect.Args.Operand}' has an invalid reference, type or quantity.",
                            "Check the effect's reference and value against the game definitions.");
                }

                void Invalid(string message, string fix)
                {
                    string context = owner == null ? "" : $" for Object '{owner}'";
                    var severity = unreachableNodes.Contains((definition.DialogueId, node.NodeId))
                        ? AdventureSeverity.Warning : AdventureSeverity.Error;
                    report.Add(new AdventureDiagnostic("DIALOGUE_CHOICE_INVALID", severity,
                        $"Node '{node.NodeId}', choice '{choice.ChoiceId}'{context}. {message}", report.GameId, "Dialogue",
                        node.NodeId, ValidationReport.DialogueLocator(definition, node.NodeId), fix));
                }
            }
        }
    }
}
