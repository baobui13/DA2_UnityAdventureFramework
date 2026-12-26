using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal static class RuleInspector
    {
        public static void Draw(VisualElement host, ObjectRuleSet set, Action refresh,
            Func<GameplayPort, VisualElement> portView, ContentConfig content, string focusRule = null)
        {
            var editor = new VisualElement { name = "rule-inspector" };
            host.Add(editor);
            editor.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            var serialized = new SerializedObject(set);
            editor.RegisterCallback<DetachFromPanelEvent>(evt =>
            {
                if (evt.target == editor)
                {
                    editor.Unbind();
                    serialized.Dispose();
                }
            });

            foreach (string warning in RuleAuthoring.Warnings(set))
                editor.Add(new HelpBox(warning, HelpBoxMessageType.Warning));

            var triggers = serialized.FindProperty("triggerBindings");
            for (int t = 0; t < triggers.arraySize; t++)
            {
                int triggerIndex = t;
                var trigger = At(triggers, t);
                var triggerPanel = new Foldout { text = ((InteractionTrigger)trigger.FindPropertyRelative("trigger").intValue).ToString() };
                editor.Add(triggerPanel);
                Field(triggerPanel, trigger, "fallback", "Fallback");
                var rules = trigger.FindPropertyRelative("rules");
                for (int r = 0; r < rules.arraySize; r++)
                {
                    int ruleIndex = r;
                    var rule = At(rules, r);
                    string ruleId = rule.FindPropertyRelative("ruleId").stringValue;
                    var panel = new Foldout { name = "canvas-rule", text = $"Rule {r + 1}", userData = ruleId };
                    triggerPanel.Add(panel);
                    if (!string.IsNullOrEmpty(focusRule))
                    {
                        panel.value = ruleId == focusRule;
                        if (panel.value)
                        {
                            triggerPanel.value = true;
                            panel.schedule.Execute(() => panel.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(panel));
                        }
                    }
                    Field(panel, rule, "enabled", "Enabled");
                    var reorder = new VisualElement();
                    reorder.style.flexDirection = FlexDirection.Row;
                    panel.Add(reorder);

                    SerializedProperty RuleList(SerializedProperty root) => At(root, triggerIndex).FindPropertyRelative("rules");
                    void UpdateRule(string label, Action<SerializedProperty> change) =>
                        Edit(set, label, root => change(At(RuleList(root), ruleIndex)), refresh);

                    Button(reorder, "Up", () => Edit(set, "Move Rule Up",
                        root => RuleList(root).MoveArrayElement(ruleIndex, ruleIndex - 1), refresh), r > 0);
                    Button(reorder, "Down", () => Edit(set, "Move Rule Down",
                        root => RuleList(root).MoveArrayElement(ruleIndex, ruleIndex + 1), refresh), r + 1 < rules.arraySize);
                    Button(reorder, "Delete Rule", () => Edit(set, "Delete Rule",
                        root => RuleList(root).DeleteArrayElementAtIndex(ruleIndex), refresh));

                    var conditions = rule.FindPropertyRelative("conditions");
                    for (int c = 0; c < conditions.arraySize; c++)
                    {
                        int conditionIndex = c;
                        var condition = At(conditions, c);
                        var conditionPanel = new Foldout { text = $"Condition {c + 1}" };
                        panel.Add(conditionPanel);
                        var kind = (ConditionKind)condition.FindPropertyRelative("kind").intValue;
                        var choose = new EnumField("Condition", kind);
                        conditionPanel.Add(choose);
                        choose.RegisterValueChangedCallback(evt => UpdateRule("Change Condition", item =>
                        {
                            var member = At(item.FindPropertyRelative("conditions"), conditionIndex);
                            var next = (ConditionKind)evt.newValue;
                            member.FindPropertyRelative("kind").intValue = (int)next;
                            member.FindPropertyRelative("comparison").intValue = (int)(next == ConditionKind.HasItem ?
                                RuleComparison.AtLeast : RuleComparison.Equals);
                            member.FindPropertyRelative("operand").stringValue = string.Empty;
                        }));
                        if (kind == ConditionKind.ObjectStateEquals)
                        {
                            conditionPanel.Add(portView(new GameplayPort(set, ruleId,
                                condition.FindPropertyRelative("conditionId").stringValue, CanvasNodeKind.Object, true)));
                            Field(conditionPanel, condition, "objectState", "State Key");
                        }
                        else
                        {
                            Field(conditionPanel, condition, "operand", kind == ConditionKind.FlagEquals ? "Flag ID" : "Item ID");
                            if (kind == ConditionKind.HasItem)
                                Field(conditionPanel, condition, "quantity", "Minimum");
                            if (kind == ConditionKind.FlagEquals)
                                Field(conditionPanel, condition, "value", "Expected Value");
                        }
                        Button(conditionPanel, "Delete Condition", () => UpdateRule("Delete Condition",
                            item => item.FindPropertyRelative("conditions").DeleteArrayElementAtIndex(conditionIndex)));
                    }

                    Button(panel, "Add Condition", () => UpdateRule("Add Condition", item =>
                    {
                        var member = RuleAuthoring.Append(item.FindPropertyRelative("conditions"));
                        member.FindPropertyRelative("conditionId").stringValue = RuleAuthoring.NewId();
                        member.FindPropertyRelative("kind").intValue = (int)ConditionKind.HasItem;
                        member.FindPropertyRelative("comparison").intValue = (int)RuleComparison.AtLeast;
                        member.FindPropertyRelative("operand").stringValue = string.Empty;
                        member.FindPropertyRelative("quantity").intValue = 1;
                    }));

                    var actions = rule.FindPropertyRelative("actions");
                    for (int a = 0; a < actions.arraySize; a++)
                    {
                        int actionIndex = a;
                        var action = At(actions, a);
                        var actionPanel = new Foldout { text = $"Action {a + 1}",
                            userData = (ruleId, action.FindPropertyRelative("actionId").stringValue) };
                        panel.Add(actionPanel);
                        var kind = (ActionKind)action.FindPropertyRelative("kind").intValue;
                        var choose = new EnumField("Action", kind);
                        actionPanel.Add(choose);
                        choose.RegisterValueChangedCallback(evt => UpdateRule("Change Action", item =>
                        {
                            var member = At(item.FindPropertyRelative("actions"), actionIndex);
                            member.FindPropertyRelative("kind").intValue = (int)(ActionKind)evt.newValue;
                            member.FindPropertyRelative("args").FindPropertyRelative("operand").stringValue = string.Empty;
                            member.FindPropertyRelative("args").FindPropertyRelative("scene").FindPropertyRelative("value").stringValue = string.Empty;
                        }));

                        var args = action.FindPropertyRelative("args");
                        string actionId = action.FindPropertyRelative("actionId").stringValue;
                        switch (kind)
                        {
                            case ActionKind.StartDialogue:
                                Field(actionPanel, args, "operand", "Dialogue ID");
                                var open = new Button(() =>
                                {
                                    string id = args.FindPropertyRelative("operand").stringValue;
                                    if (!content)
                                        return;
                                    foreach (var definition in content.Dialogues)
                                        if (definition && definition.DialogueId == id)
                                        {
                                            DialogueDefinitionInspector.OpenNode(definition, null);
                                            Selection.activeObject = definition;
                                            EditorGUIUtility.PingObject(definition);
                                            return;
                                        }
                                }) { text = "Open Dialogue" };
                                actionPanel.Add(open);
                                break;
                            case ActionKind.LoadScene:
                                actionPanel.Add(portView(new GameplayPort(set, ruleId, actionId, CanvasNodeKind.Scene)));
                                break;
                            case ActionKind.SetObjectState:
                            case ActionKind.PlayAnimation:
                                actionPanel.Add(portView(new GameplayPort(set, ruleId, actionId, CanvasNodeKind.Object)));
                                Field(actionPanel, args, kind == ActionKind.SetObjectState ? "objectState" : "text",
                                    kind == ActionKind.SetObjectState ? "State Key" : "Cue ID");
                                break;
                            case ActionKind.GiveItem:
                            case ActionKind.ConsumeItem:
                                Field(actionPanel, args, "operand", "Item ID");
                                Field(actionPanel, args, "quantity", "Quantity");
                                break;
                            case ActionKind.SetFlag:
                                Field(actionPanel, args, "operand", "Flag ID");
                                Field(actionPanel, args, "value", "Value");
                                break;
                            case ActionKind.ShowFeedback:
                                Field(actionPanel, args, "text", "Message");
                                break;
                            case ActionKind.PlayAudio:
                                Field(actionPanel, args, "operand", "Cue ID");
                                Field(actionPanel, args, "globalAfterTransition", "Global After Transition");
                                break;
                        }

                        Button(actionPanel, "Move Action Up", () => UpdateRule("Move Action Up",
                            item => item.FindPropertyRelative("actions").MoveArrayElement(actionIndex, actionIndex - 1)), a > 0);
                        Button(actionPanel, "Move Action Down", () => UpdateRule("Move Action Down",
                            item => item.FindPropertyRelative("actions").MoveArrayElement(actionIndex, actionIndex + 1)), a + 1 < actions.arraySize);
                        Button(actionPanel, "Delete Action", () => UpdateRule("Delete Action",
                            item => item.FindPropertyRelative("actions").DeleteArrayElementAtIndex(actionIndex)));
                    }
                    Button(panel, "Add Action", () => UpdateRule("Add Action", item =>
                    {
                        var action = RuleAuthoring.Append(item.FindPropertyRelative("actions"));
                        action.FindPropertyRelative("actionId").stringValue = RuleAuthoring.NewId();
                        action.FindPropertyRelative("kind").intValue = (int)ActionKind.ShowFeedback;
                        var args = action.FindPropertyRelative("args");
                        args.FindPropertyRelative("text").stringValue = string.Empty;
                        args.FindPropertyRelative("operand").stringValue = string.Empty;
                        args.FindPropertyRelative("quantity").intValue = 1;
                        args.FindPropertyRelative("scene").FindPropertyRelative("value").stringValue = string.Empty;
                    }));
                }
                Button(triggerPanel, "Add Rule", () => Edit(set, "Add Rule",
                    root => RuleAuthoring.AddRule(At(root, triggerIndex).FindPropertyRelative("rules")), refresh));
            }
            editor.Bind(serialized);
        }

        private static SerializedProperty At(SerializedProperty array, int index) => array.GetArrayElementAtIndex(index);

        private static void Field(VisualElement parent, SerializedProperty property, string name, string label)
        {
            parent.Add(new PropertyField(property.FindPropertyRelative(name), label));
        }

        private static void Button(VisualElement parent, string text, Action action, bool enabled = true)
        {
            var button = new Button(action) { text = text };
            button.SetEnabled(enabled);
            parent.Add(button);
        }

        private static void Edit(ObjectRuleSet set, string label, Action<SerializedProperty> edit, Action refresh)
        {
            RuleAuthoring.Edit(set, label, edit);
            refresh();
        }
    }
}
