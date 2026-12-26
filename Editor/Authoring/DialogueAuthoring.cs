using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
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

            var picks = new Foldout { text = "Choice references" };
            root.Add(picks);
            string visibleNode;
            ContentConfig Content()
            {
                var owners = AssetDatabase.FindAssets("t:ContentConfig", new[] { "Assets" })
                    .Select(g => AssetDatabase.LoadAssetAtPath<ContentConfig>(AssetDatabase.GUIDToAssetPath(g)))
                    .Where(c => c && c.Dialogues.Contains((DialogueDefinition)target)).Take(2).ToArray();
                return owners.Length == 1 ? owners[0] : null;
            }

            ShowNodes(target == requestedDefinition ? requestedNode : null);
            Validate();
            root.RegisterCallback<SerializedPropertyChangeEvent>(_ => { Validate(); DrawPicks(); });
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
                visibleNode = nodeId;
                nodes.Clear();
                DrawPicks();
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

            void DrawPicks()
            {
                picks.Clear();
                var dialogue = (DialogueDefinition)target;
                var reader = new ReferenceFields(default);
                reader.Read(dialogue);
                foreach (var row in reader.Rows.Where(ReferencePicker.Supported))
                {
                    var loc = row.Location;
                    if (visibleNode != null && visibleNode != loc.NodeId) continue;
                    picks.Add(new Label($"{loc.NodeId} / {loc.ChoiceId} · {loc.ExpectedKind} {row.Context.StepOrdinal} · {row.Raw}"));
                    ReferencePicker.Add(picks, dialogue, row, Content, null, DrawPicks,
                        relations: current => AdventureCanvasWindow.ShowChoiceRelations(Content(), current));
                }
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
