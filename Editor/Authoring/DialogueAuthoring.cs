using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal static class DialogueAuthoring
    {
        internal static Dictionary<string, DialogueDefinition> Check(ContentConfig config, ValidationReport report)
        {
            var definitions = new Dictionary<string, DialogueDefinition>(StringComparer.Ordinal);
            if (!config)
                return definitions;
            foreach (var definition in config.Dialogues)
            {
                if (!definition)
                {
                    report.Error("DIALOGUE_DEFINITION_MISSING", "Dialogue", null, AssetDatabase.GetAssetPath(config),
                        "Assign a Dialogue Definition or remove the empty reference.");
                    continue;
                }

                var path = AssetDatabase.GetAssetPath(definition);
                try
                {
                    var graph = new DialogueGraph(definition);
                    if (!definitions.TryAdd(graph.Id, definition))
                        report.Error("DIALOGUE_ID_DUPLICATE", "Dialogue", graph.Id, path, "Assign a unique dialogue ID.");
                }
                catch (ArgumentException error)
                {
                    string node = (error as DialogueGraphError)?.NodeId;
                    report.Error("DIALOGUE_GRAPH_INVALID", "Dialogue", node ?? definition.DialogueId, Locator(path, node), error.Message);
                }
            }
            return definitions;
        }

        internal static void CheckOperands(DialogueDefinition definition, string owner, StateCatalog catalog,
            HashSet<string> objectIds, ValidationReport report)
        {
            var path = AssetDatabase.GetAssetPath(definition);
            foreach (var node in definition.Nodes)
            foreach (var choice in node.Choices)
            {
                foreach (var condition in choice.Conditions)
                    if (!RuleReferenceValidator.ValidCondition(condition, owner, catalog))
                        Error($"Condition '{condition?.ConditionId}' has an invalid operand, type or comparison.");

                foreach (var effect in choice.Effects)
                    if (!RuleReferenceValidator.ValidAction(effect, owner, catalog, objectIds, last: false, changesScene: false))
                        Error($"Effect '{effect.ActionId}' has an invalid operand, type or quantity.");

                void Error(string message) => report.Error("DIALOGUE_CHOICE_INVALID", "Dialogue", node.NodeId, Locator(path, node.NodeId),
                    $"Node '{node.NodeId}', choice '{choice.ChoiceId}': {message}");
            }
        }

        private static string Locator(string path, string node) => node == null ? path : path + " :: " + node;

    }

    [CustomEditor(typeof(DialogueDefinition))]
    internal sealed class DialogueDefinitionInspector : UnityEditor.Editor
    {
        private static event Action<DialogueDefinition, string> NodeRequested;
        private static DialogueDefinition requestedDefinition;
        private static string requestedNode;

        internal static void OpenNode(DialogueDefinition definition, string node)
        {
            requestedDefinition = definition;
            requestedNode = node;
            NodeRequested?.Invoke(definition, node);
        }

        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            root.Add(new PropertyField(serializedObject.FindProperty("dialogueId")));
            root.Add(new PropertyField(serializedObject.FindProperty("entryNodeId")));
            var diagnostic = new HelpBox("", HelpBoxMessageType.Error);
            root.Add(diagnostic);
            var nodes = new VisualElement();
            root.Add(nodes);

            ShowNodes(target == requestedDefinition ? requestedNode : null);
            Validate();
            root.RegisterCallback<SerializedPropertyChangeEvent>(_ => Validate());
            root.RegisterCallback<AttachToPanelEvent>(_ => NodeRequested += OnNodeRequested);
            root.RegisterCallback<DetachFromPanelEvent>(_ => NodeRequested -= OnNodeRequested);
            return root;

            void OnNodeRequested(DialogueDefinition definition, string nodeId)
            {
                if (target == definition)
                    ShowNodes(nodeId);
            }

            void ShowNodes(string nodeId)
            {
                nodes.Clear();
                var list = serializedObject.FindProperty("nodes");
                for (int index = 0; nodeId != null && index < list.arraySize; index++)
                {
                    var node = list.GetArrayElementAtIndex(index);
                    if (node.FindPropertyRelative("nodeId").stringValue != nodeId)
                        continue;
                    nodes.Add(new Button(() =>
                    {
                        if (target == requestedDefinition)
                            requestedNode = null;
                        ShowNodes(null);
                    }) { text = "Show all nodes" });
                    node.isExpanded = true;
                    nodes.Add(new PropertyField(node, nodeId));
                    if (nodes.panel != null)
                        nodes.Bind(serializedObject);
                    return;
                }
                nodes.Add(new PropertyField(list));
                if (nodes.panel != null)
                    nodes.Bind(serializedObject);
            }

            void Validate()
            {
                try
                {
                    _ = new DialogueGraph((DialogueDefinition)target);
                    diagnostic.style.display = DisplayStyle.None;
                }
                catch (ArgumentException error)
                {
                    diagnostic.style.display = DisplayStyle.Flex;
                    diagnostic.text = error.Message;
                }
            }
        }
    }
}
