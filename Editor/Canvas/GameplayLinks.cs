using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal enum LinkDecision { Cancel, Replace, ThisObject, DeleteMember }

    internal readonly struct GameplayPort
    {
        public ObjectRuleSet Set { get; }
        public string RuleId { get; }
        public string MemberId { get; }
        public CanvasNodeKind Destination { get; }
        public bool IsCondition { get; }
        internal readonly int ExpectedKind;
        internal readonly string Original;
        readonly string memberSnapshot, owner, setId;
        readonly InteractionTrigger trigger;
        public string EdgeId => $"{Set.RuleSetId}:{RuleId}:{(IsCondition ? "condition" : "action")}:{MemberId}";

        public GameplayPort(ObjectRuleSet set, string ruleId, string memberId, CanvasNodeKind destination, bool condition = false)
        {
            Set = set;
            RuleId = ruleId;
            MemberId = memberId;
            Destination = destination;
            IsCondition = condition;
            ExpectedKind = -1;
            Original = null;
            owner = set ? set.OwnerObjectId : null;
            setId = set ? set.RuleSetId : null;
            memberSnapshot = null;
            trigger = default;
            if (!set) return;
            var matches = set.TriggerBindings.SelectMany(t => t.Rules).Where(r => r.RuleId == ruleId).ToArray();
            if (matches.Length != 1) return;
            var rule = matches[0];
            trigger = set.TriggerBindings.Single(t => t.Rules.Contains(rule)).Trigger;
            if (condition)
            {
                var items = rule.Conditions.Where(c => c.ConditionId == memberId).ToArray();
                if (items.Length != 1) return;
                memberSnapshot = UnityEngine.JsonUtility.ToJson(items[0]);
                ExpectedKind = (int)items[0].Kind;
                Original = items[0].Operand;
            }
            else
            {
                var items = rule.Actions.Where(a => a.ActionId == memberId).ToArray();
                if (items.Length != 1) return;
                memberSnapshot = UnityEngine.JsonUtility.ToJson(items[0]);
                ExpectedKind = (int)items[0].Kind;
                Original = destination == CanvasNodeKind.Scene ? items[0].Args.Scene.ToString() : items[0].Args.Operand;
            }
        }

        public SerializedProperty Find(SerializedProperty triggers)
        {
            if (!Set || ExpectedKind < 0) return null;
            var current = new GameplayPort(Set, RuleId, MemberId, Destination, IsCondition);
            if (ExpectedKind != current.ExpectedKind || Original != current.Original || current.trigger != trigger ||
                owner != current.owner || setId != current.setId || memberSnapshot != current.memberSnapshot) return null;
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

            return Change(port, LinkDecision.Replace, game, id);
        }

        internal static CommandResult<string> Change(GameplayPort port, LinkDecision decision, GameConfig game,
            string replacement = null)
        {
            if (decision == LinkDecision.Cancel) return new(CommandStatus.Cancelled);
            if (!port.Set || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                !AssetDatabase.IsOpenForEdit(port.Set) || !game)
                return Reject("The source is no longer editable.", port.MemberId);
            using var data = new SerializedObject(port.Set);
            var triggers = data.FindProperty("triggerBindings");
            var field = port.Find(triggers);
            if (field == null) return Reject("The rule or member changed. Refresh.", port.MemberId);
            if (decision == LinkDecision.ThisObject && string.IsNullOrEmpty(port.Original))
                return Reject("This member already targets its owner.", port.MemberId);
            if (decision == LinkDecision.DeleteMember)
            {
                if (!RuleAuthoring.DeleteMember(triggers, port))
                    return Reject("Member not found.", port.MemberId);
            }
            else
            {
                if (decision != LinkDecision.ThisObject && decision != LinkDecision.Replace)
                    return Reject("Select a link operation.", port.MemberId);
                if (port.Destination == CanvasNodeKind.Scene)
                {
                    if (decision != LinkDecision.Replace || !SceneId.TryParse(replacement, out var scene) ||
                        game.Scenes.Count(r => r?.SceneId == scene) != 1)
                        return Reject("Choose one registered scene.", port.MemberId);
                    replacement = scene.ToString();
                }
                else
                {
                    string target = decision == LinkDecision.ThisObject ? port.Set.OwnerObjectId : replacement;
                    if (!Supports(port, game, target))
                        return Reject("The object is unavailable or lacks the required state or animation cue.", port.MemberId);
                    if (decision == LinkDecision.ThisObject) replacement = string.Empty;
                }
                field.stringValue = replacement;
            }
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Edit Gameplay Link");
            data.ApplyModifiedProperties();
            ReferenceChangeCommand.Protect(port.Set);
            Undo.IncrementCurrentGroup();
            return new(CommandStatus.Success, port.EdgeId);
        }

        static bool Supports(GameplayPort port, GameConfig game, string target)
        {
            if (!ObjectAuthoring.IsValidId(target)) return false;
            var objects = ObjectAuthoring.ListLoadedIdentities(game).Where(i =>
                string.Equals(i.InstanceId, target, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (objects.Length != 1) return false;
            var item = objects[0];
            var rule = port.Set.TriggerBindings.SelectMany(t => t.Rules).Single(r => r.RuleId == port.RuleId);
            var action = port.IsCondition ? null : rule.Actions.Single(a => a.ActionId == port.MemberId);
            if (action?.Kind == ActionKind.PlayAnimation)
                return item.TryGetComponent<AnimationBinding>(out var animation) &&
                    animation.CueMap.Count(c => c.Key == action.Args.Text) == 1 &&
                    ObjectAuthoring.ListLoadedIdentities(game).Any(i => i.gameObject.scene == item.gameObject.scene &&
                        string.Equals(i.InstanceId, port.Set.OwnerObjectId, StringComparison.OrdinalIgnoreCase));
            var state = port.IsCondition ? rule.Conditions.Single(c => c.ConditionId == port.MemberId).ObjectState
                : action.Args.ObjectState;
            try { return ObjectStateDefinition.FromBinding(item, item.GetComponent<ObjectStateBinding>()).Allows(state); }
            catch (ArgumentException) { return false; }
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
