using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal readonly struct GameplayPort
    {
        public ObjectRuleSet Set { get; }
        public string RuleId { get; }
        public string MemberId { get; }
        public CanvasNodeKind Destination { get; }
        public bool IsCondition { get; }
        public string EdgeId => $"{Set.RuleSetId}:{RuleId}:{(IsCondition ? "condition" : "action")}:{MemberId}";

        public GameplayPort(ObjectRuleSet set, string ruleId, string memberId, CanvasNodeKind destination, bool condition = false)
        {
            Set = set;
            RuleId = ruleId;
            MemberId = memberId;
            Destination = destination;
            IsCondition = condition;
        }

        public SerializedProperty Find(SerializedProperty triggers)
        {
            foreach (SerializedProperty trigger in triggers)
                foreach (SerializedProperty rule in trigger.FindPropertyRelative("rules"))
                {
                    if (rule.FindPropertyRelative("ruleId").stringValue != RuleId)
                        continue;
                    foreach (SerializedProperty member in rule.FindPropertyRelative(IsCondition ? "conditions" : "actions"))
                    {
                        if (member.FindPropertyRelative(IsCondition ? "conditionId" : "actionId").stringValue != MemberId)
                            continue;
                        int expected = IsCondition ? (int)ConditionKind.ObjectStateEquals : (int)ActionKind.LoadScene;
                        int kind = member.FindPropertyRelative("kind").intValue;
                        if (!IsCondition && Destination == CanvasNodeKind.Object &&
                            kind is (int)ActionKind.SetObjectState or (int)ActionKind.PlayAnimation)
                            return member.FindPropertyRelative("args").FindPropertyRelative("operand");
                        if (kind != expected || (IsCondition ? Destination != CanvasNodeKind.Object : Destination != CanvasNodeKind.Scene))
                            return null;
                        return IsCondition ? member.FindPropertyRelative("operand")
                            : member.FindPropertyRelative("args").FindPropertyRelative("scene").FindPropertyRelative("value");
                    }
                }
            return null;
        }
    }

    internal static class GameplayLinks
    {
        public static CommandResult<string> Connect(GameplayPort port, ICanvasNode destination, GameConfig game)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !port.Set)
                return Reject("The source is no longer editable.", port.MemberId);
            if (destination == null || destination.HasWarning || destination.Kind != port.Destination)
                return Reject($"This port requires a {port.Destination} destination.", port.MemberId);

            string id;
            if (destination is SceneNode scene)
            {
                var registration = game ? game.Scenes.FirstOrDefault(row => row.UnityGuid == scene.SceneGuid) : null;
                if (registration == null || !registration.SceneId.IsValid)
                    return Reject("Register the destination as a gameplay scene first.", port.MemberId);
                id = registration.SceneId.ToString();
            }
            else if (destination is ObjectGraphNode obj && ObjectAuthoring.IsValidId(obj.LayoutId))
                id = obj.LayoutId;
            else
                return Reject("The destination must be a registered Adventure Object.", port.MemberId);

            return Write(port, id);
        }

        public static CommandResult<string> Remove(GameplayPort port) => Write(port, string.Empty);

        private static CommandResult<string> Write(GameplayPort port, string value)
        {
            if (!port.Set || EditorApplication.isPlayingOrWillChangePlaymode)
                return Reject("The source is no longer editable.", port.MemberId);
            bool found = false;
            RuleAuthoring.Edit(port.Set, string.IsNullOrEmpty(value) ? "Remove Gameplay Link" : "Connect Gameplay Link", triggers =>
            {
                var field = port.Find(triggers);
                if (field == null)
                    return;
                found = true;
                field.stringValue = value;
            });
            return found ? new CommandResult<string>(CommandStatus.Success, port.EdgeId)
                : Reject("The source rule, port or port type has changed.", port.MemberId);
        }

        private static CommandResult<string> Reject(string message, string port) =>
            new(CommandStatus.Rejected, diagnostic: new AdventureDiagnostic("GAMEPLAY_PORT_REJECTED",
                AdventureSeverity.Error, message, default, "Rule Port", port, null));

        public static IEnumerable<(GameplayPort Port, CanvasEdge Edge)> Project(IEnumerable<ObjectGraphNode> objects,
            CanvasWorkspace workspace)
        {
            foreach (var source in objects)
            {
                var set = source.Rules;
                if (!set || source.HasWarning || !string.Equals(set.OwnerObjectId, source.LayoutId, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var trigger in set.TriggerBindings)
                    foreach (var rule in trigger.Rules)
                    {
                        foreach (var condition in rule.Conditions)
                            if (condition.Kind == ConditionKind.ObjectStateEquals && !string.IsNullOrEmpty(condition.Operand))
                            {
                                var port = new GameplayPort(set, rule.RuleId, condition.ConditionId, CanvasNodeKind.Object, true);
                                yield return (port, Edge(port, source.NodeId, ObjectNode(objects, condition.Operand)));
                            }
                        foreach (var action in rule.Actions)
                        {
                            if (action.Kind == ActionKind.LoadScene && action.Args.Scene.IsValid)
                            {
                                var port = new GameplayPort(set, rule.RuleId, action.ActionId, CanvasNodeKind.Scene);
                                var registration = workspace.Game ? workspace.Game.Scenes.FirstOrDefault(row => row.SceneId == action.Args.Scene) : null;
                                yield return (port, Edge(port, source.NodeId, workspace.Find(registration?.UnityGuid)?.NodeId));
                            }
                            else if (action.Kind is ActionKind.SetObjectState or ActionKind.PlayAnimation && !string.IsNullOrEmpty(action.Args.Operand))
                            {
                                var port = new GameplayPort(set, rule.RuleId, action.ActionId, CanvasNodeKind.Object);
                                yield return (port, Edge(port, source.NodeId, ObjectNode(objects, action.Args.Operand)));
                            }
                        }
                    }
            }
        }

        private static string ObjectNode(IEnumerable<ObjectGraphNode> objects, string id) =>
            objects.FirstOrDefault(node => !node.HasWarning && string.Equals(node.LayoutId, id, StringComparison.OrdinalIgnoreCase))?.NodeId
                ?? CanvasWorkspace.ObjectNodeId(string.Empty, id);

        private static CanvasEdge Edge(GameplayPort port, string source, string destination) =>
            new(port.EdgeId, new CanvasPortRef(source, CanvasPortKey.Out), new CanvasPortRef(destination, CanvasPortKey.In),
                CanvasEdgeKind.Gameplay);
    }
}
