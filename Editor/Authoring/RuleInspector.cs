using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal static class RuleInspector
    {
        internal static void FocusReference(VisualElement field, FieldLocator locator)
        {
            field.userData = locator;
            field.style.borderLeftWidth = 3;
            field.style.borderLeftColor = new UnityEngine.Color(.3f, .8f, 1);
            field.schedule.Execute(() =>
            {
                field.Focus();
                field.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(field);
            });
        }

        public static void Draw(VisualElement host, ObjectRuleSet set, Action refresh,
            Func<GameplayPort, VisualElement> portView, ContentConfig content, string focusRule = null,
            Action<UsageRow> find = null, FieldLocator? focus = null, UsageIndex index = null,
            Action scan = null, Action<UsageRow> relations = null, SceneId scene = default,
            Action<FieldLocator> remember = null, GameConfig game = null)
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

            ReferenceFields ReadFields()
            {
                var result = new ReferenceFields(default);
                if (set)
                    result.Read(set, new UsageContext { OwnerId = set.OwnerObjectId });
                return result;
            }

            var fields = ReadFields().Rows.ToLookup(row => (row.Location.RuleId, row.Location.MemberId,
                row.Location.Field.StartsWith("condition.", StringComparison.Ordinal)));
            void Usages(Foldout parent, string ruleId, string memberId, bool condition)
            {
                foreach (var row in fields[(ruleId, memberId, condition)])
                {
                    var loc = row.Location;
                    ReferencePicker.Add(parent, set, row, () => content, index, refresh, scan, relations);
                    if (find == null) continue;
                    var button = new Button(() =>
                    {
                        // Bound edits can land before the inspector is rebuilt. Resolve by ID, never by array index.
                        var current = ReadFields().Rows.Where(r => r.Location.Equals(loc)).Take(2).ToArray();
                        if (current.Length == 1) find(current[0]);
                        else refresh();
                    }) { text = "Find Usages · " + row.Key.Kind };
                    parent.Add(button);
                    if (focus.HasValue && focus.Value.Equals(loc))
                    {
                        parent.value = true;
                        parent.schedule.Execute(() =>
                        {
                            var port = parent.Q("rule-port-" + loc.MemberId);
                            VisualElement field = loc.Field != "action.args.text" ? port?.Q<Button>() : null;
                            if (field == null)
                            {
                                string suffix = loc.Field.Substring(loc.Field.IndexOf('.') + 1);
                                var property = parent.Query<PropertyField>().ToList().FirstOrDefault(f =>
                                    f.bindingPath?.EndsWith("." + suffix, StringComparison.Ordinal) == true);
                                field = property?.Q<TextField>();
                            }
                            if (field != null) FocusReference(field, loc);
                        });
                    }
                }
            }

            var triggers = serialized.FindProperty("triggerBindings");
            for (int t = 0; t < triggers.arraySize; t++)
            {
                int triggerIndex = t;
                var trigger = At(triggers, t);
                var triggerPanel = new Foldout { text = ((InteractionTrigger)trigger.FindPropertyRelative("trigger").intValue).ToString() };
                editor.Add(triggerPanel);
                var triggerKind = (InteractionTrigger)trigger.FindPropertyRelative("trigger").intValue;
                triggerPanel.Add(new Button(() => ShowFlow(set, triggerKind, scene, triggerPanel, remember))
                    { text = "Rule Flow", name = "rule-flow", userData = triggerKind });
                Field(triggerPanel, trigger, "fallback", "Fallback");
                if (focus is FieldLocator saved && saved.Trigger == triggerKind && saved.SetId == set.RuleSetId &&
                    saved.Field is "enabled" or "fallback" or "action.args.text")
                    triggerPanel.schedule.Execute(() => FocusStep(triggerPanel, saved));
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
                        var conditionPanel = new Foldout { text = $"Condition {c + 1}", name = "flow-condition",
                            userData = (ruleId, condition.FindPropertyRelative("conditionId").stringValue) };
                        panel.Add(conditionPanel);
                        Usages(conditionPanel, ruleId, condition.FindPropertyRelative("conditionId").stringValue, true);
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
                        var actionPanel = new Foldout { name = "flow-action", text = $"Action {a + 1}",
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
                            member.FindPropertyRelative("args.destinationPointId").stringValue = string.Empty;
                            member.FindPropertyRelative("args").FindPropertyRelative("scene").FindPropertyRelative("value").stringValue = string.Empty;
                        }));

                        var args = action.FindPropertyRelative("args");
                        string actionId = action.FindPropertyRelative("actionId").stringValue;
                        Usages(actionPanel, ruleId, actionId, false);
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
                                var port = new GameplayPort(set, ruleId, actionId, CanvasNodeKind.Scene);
                                actionPanel.Add(portView(port));
                                PointPicker(actionPanel, port, game, scene, args.FindPropertyRelative("destinationPointId").stringValue, refresh);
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
                        args.FindPropertyRelative("destinationPointId").stringValue = string.Empty;
                        args.FindPropertyRelative("quantity").intValue = 1;
                        args.FindPropertyRelative("scene").FindPropertyRelative("value").stringValue = string.Empty;
                    }));
                }
                Button(triggerPanel, "Add Rule", () => Edit(set, "Add Rule",
                    root => RuleAuthoring.AddRule(At(root, triggerIndex).FindPropertyRelative("rules")), refresh));
            }
            editor.Bind(serialized);
        }

        static void PointPicker(VisualElement panel, GameplayPort port, GameConfig game, SceneId source,
            string current, Action refresh)
        {
            var choices = new VisualElement();
            void Select(string id)
            {
                try { RuleAuthoring.SetPoint(port, game, source, id); refresh(); }
                catch (Exception error) { choices.Add(new HelpBox(error.Message, HelpBoxMessageType.Error)); }
            }
            void Show()
            {
                choices.Clear();
                choices.Add(new Button(() => Select("")) { text = "Default · authored pose" });
                try
                {
                    SceneId.TryParse(port.Original, out var destination);
                    var options = RuleAuthoring.PointOptions(game, source, destination);
                    if (!string.IsNullOrEmpty(current) && !options.ContainsKey(current))
                        choices.Add(new HelpBox("Invalid point · " + current, HelpBoxMessageType.Warning));
                    foreach (var pair in options)
                        choices.Add(new Button(() => Select(pair.Key)) { text =
                            (pair.Key == current ? "✓ " : "") + pair.Value + " · " + pair.Key, tooltip = pair.Key });
                }
                catch (Exception error) { choices.Add(new HelpBox(error.Message, HelpBoxMessageType.Error)); }
            }
            panel.Add(new Button(Show) { name = "pick-destination", text = "Point · " +
                (string.IsNullOrEmpty(current) ? "Default" : current) });
            panel.Add(choices);
            panel.Add(new Label("Changing the scene resets the point to Default.") { style = { whiteSpace = WhiteSpace.Normal } });
        }

        static void ShowFlow(ObjectRuleSet set, InteractionTrigger trigger, SceneId scene, Foldout panel, Action<FieldLocator> remember)
        {
            VisualElement root = panel;
            while (root.parent != null && !root.ClassListContains("adventure-window")) root = root.parent;
            var diagram = CanvasViewport.OpenDiagram(root, trigger + " · Rule Flow");
            var snapshot = UnityEngine.JsonUtility.ToJson(set);
            var notice = new Label();
            diagram.Add(notice);
            foreach (var step in RuleFlowProjection.Read(set, trigger, scene))
            {
                var loc = step.Source;
                var line = new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
                line.AddToClassList("flow-line");
                if (step.Kind is RuleFlowProjection.Role.Rule or RuleFlowProjection.Role.Gate)
                    line.AddToClassList("flow-branch");
                line.style.marginLeft = step.Kind == RuleFlowProjection.Role.Rule ? 0 : 20;
                if (loc.Field == null) line.Add(new Label(step.Label));
                else line.Add(new Button(() =>
                {
                    if (!set || panel.panel == null || snapshot != UnityEngine.JsonUtility.ToJson(set) ||
                        !FocusStep(panel, loc))
                    {
                        notice.text = "Source changed or ambiguous. Reopen the trigger.";
                        return;
                    }
                    remember?.Invoke(loc);
                    root.Q("canvas-diagram")?.RemoveFromHierarchy();
                }) { text = step.Label, name = "flow-step", userData = loc });
                line.Add(new Label("  →  " + step.Outcome));
                diagram.Add(line);
            }
        }

        static bool FocusStep(Foldout trigger, FieldLocator loc)
        {
            Foldout panel = trigger;
            if (loc.RuleId != null)
            {
                var matches = trigger.Query<Foldout>("canvas-rule").ToList().Where(f => Equals(f.userData, loc.RuleId)).ToArray();
                if (matches.Length != 1) return false;
                panel = matches[0];
                if (loc.MemberId != null)
                {
                    var name = loc.Field.StartsWith("condition.", StringComparison.Ordinal) ? "flow-condition" : "flow-action";
                    var members = panel.Query<Foldout>(name).ToList()
                        .Where(f => Equals(f.userData, (loc.RuleId, loc.MemberId))).ToArray();
                    if (members.Length != 1) return false;
                    panel = members[0];
                }
            }
            string suffix = loc.Field.Substring(loc.Field.IndexOf('.') + 1);
            var property = panel.Query<PropertyField>().ToList().FirstOrDefault(f =>
                f.bindingPath?.EndsWith("." + suffix, StringComparison.Ordinal) == true);
            VisualElement field = property?.Q<TextField>() ?? (VisualElement)property?.Q<Toggle>() ?? property;
            if (field == null && loc.MemberId != null) field = panel.Q("rule-port-" + loc.MemberId)?.Q<Button>();
            if (field == null) return false;
            for (var parent = panel; parent != null; parent = parent.GetFirstAncestorOfType<Foldout>())
                parent.value = true;
            FocusReference(field, loc);
            return true;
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
