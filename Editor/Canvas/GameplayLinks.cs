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
                    if (replacement != port.Original)
                        RuleAuthoring.PointField(field).stringValue = string.Empty;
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

        internal sealed class Link
        {
            internal CanvasEdge Edge;
            internal GameplayPort Port;
            internal UsageRow Row;
            internal string OriginalId, Origin, Problem;
            internal string Label => $"{Row.Location.Trigger} · Rule {Row.Context.RuleOrdinal} · " +
                $"{(Row.Location.Field == "condition.operand" ? "Condition" : "Action")} {Row.Context.StepOrdinal} " +
                $"{Row.Location.ExpectedKind} · {Origin}" + (Problem == null ? "" : " · " + Problem);
        }

        // Use the same typed fields as Find Usages. File snapshots never own a writable port.
        internal static Link[] Merge(ObjectGraphNode[] nodes, CanvasWorkspace workspace, UsageIndex index)
        {
            var game = workspace.Game;
            if (!game) return Array.Empty<Link>();
            var links = new List<Link>();
            var objects = new List<(string Id, string Node, string Guid)>();
            var live = nodes.Where(n => !n.Unloaded && n.Target && n.Object).ToArray();
            foreach (var node in live) objects.Add((node.Object.InstanceId, node.NodeId, node.SceneGuid));
            string Node(string guid, string id) => workspace.FindObjectLayout(guid, id)?.NodeId ??
                CanvasWorkspace.ObjectNodeId(string.Empty, id);

            void Add(UsageRow row, string from, ObjectRuleSet set, string origin)
            {
                var loc = row.Location;
                if (loc.SetId == null || row.Role != UsageRole.Direct ||
                    row.Key.Kind is not (ReferenceKind.Scene or ReferenceKind.Object)) return;
                bool condition = loc.Field == "condition.operand";
                bool scene = row.Key.Kind == ReferenceKind.Scene;
                var id = $"{loc.SetId}:{loc.RuleId}:{(condition ? "condition" : "action")}:{loc.MemberId}";
                string target = null, problem = row.Error;
                if (scene)
                {
                    var matches = game.Scenes.Where(r => r != null && r.SceneId.IsValid && r.SceneId.ToString() == row.Key.Id).ToArray();
                    var destination = matches.Length == 1 ? workspace.Find(matches[0].UnityGuid) : null;
                    if (destination?.Status == SceneStatus.Available) target = destination.NodeId;
                    else if (destination?.Status == SceneStatus.OutsideScope) problem = "Scene outside scope";
                    else problem ??= matches.Length > 1 ? "Ambiguous scene" : "Missing scene";
                }
                else
                {
                    var matches = objects.Where(o => string.Equals(o.Id, row.Raw, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (matches.Length == 1)
                    {
                        target = matches[0].Node;
                        if (loc.ExpectedKind == nameof(ActionKind.PlayAnimation) && matches[0].Guid != row.Context.SceneGuid)
                            problem = "Animation target in another scene";
                    }
                    else if (matches.Length > 1) problem = "Ambiguous object";
                    else if (index.Complete) problem ??= "Missing object";
                    else origin += " · Target unverified";
                }
                var port = set ? new GameplayPort(set, loc.RuleId, loc.MemberId,
                    scene ? CanvasNodeKind.Scene : CanvasNodeKind.Object, condition) : default;
                if (set && port.ExpectedKind < 0) problem = "Ambiguous member";
                links.Add(new Link { OriginalId = id, Row = row, Origin = origin, Problem = problem, Port = port,
                    Edge = new CanvasEdge(id, new CanvasPortRef(from, CanvasPortKey.Out),
                        new CanvasPortRef(target, CanvasPortKey.In), CanvasEdgeKind.Gameplay) });
            }

            var files = index.Sources.Where(s => s.Scene && (string.IsNullOrEmpty(s.Path) || !SceneCatalog.IsLoadedScene(
                UnityEngine.SceneManagement.SceneManager.GetSceneByPath(s.Path)))).ToArray();
            foreach (var source in files)
            foreach (var row in source.Rows)
                if (row.Role == UsageRole.Definition && row.Key.Kind == ReferenceKind.Object)
                    objects.Add((row.Raw, Node(row.Context.SceneGuid, row.Raw), row.Context.SceneGuid));
            foreach (var source in files)
            foreach (var row in source.Rows)
                if (row.Location.SetId != null && !string.IsNullOrEmpty(row.Context.OwnerId))
                    Add(row, Node(row.Context.SceneGuid, row.Context.OwnerId), null,
                        source.State == UsageIndex.Freshness.Current && !source.Live ? "File" : "Stale");
            foreach (var node in live)
            {
                if (node.HasWarning || !node.Rules || !string.Equals(node.Rules.OwnerObjectId, node.LayoutId, StringComparison.OrdinalIgnoreCase)) continue;
                var reader = new ReferenceFields(game.GameId);
                reader.Read(node.Rules, new UsageContext { SceneGuid = node.SceneGuid, OwnerId = node.LayoutId });
                foreach (var row in reader.Rows) Add(row, node.NodeId, node.Rules, "Live");
            }
            foreach (var group in links.GroupBy(l => l.OriginalId).Where(g => g.Count() > 1))
            {
                var used = new HashSet<string>();
                foreach (var link in group)
                {
                    var row = link.Row;
                    string key = $"{group.Key}@{row.Context.SceneGuid}/{row.Context.OwnerId}/{row.Location.Source}/{row.Location.Trigger}";
                    // Corrupt duplicate bindings can even share the same rule and step ordinals.
                    // Disambiguate only the UI key and keep every conflicting port read-only.
                    string prefix = key;
                    int suffix = 1;
                    while (!used.Add(key)) key = $"{prefix}/{++suffix}";
                    link.Edge = new CanvasEdge(key, link.Edge.From, link.Edge.To, CanvasEdgeKind.Gameplay);
                    link.Problem = "Duplicate link ID";
                    link.Port = default;
                }
            }
            return links.OrderBy(l => l.Row.Location.Trigger).ThenBy(l => l.Row.Context.RuleOrdinal)
                .ThenBy(l => l.Row.Context.StepOrdinal).ThenBy(l => l.Edge.EdgeId, StringComparer.Ordinal).ToArray();
        }

        // Connection commands only operate on assigned live ports.
        public static IEnumerable<(GameplayPort Port, CanvasEdge Edge)> Project(IEnumerable<ObjectGraphNode> objects,
            CanvasWorkspace workspace) => Merge(objects.ToArray(), workspace, new UsageIndex())
                .Where(link => link.Port.Set && link.Row.Error == null)
                .Select(link => (link.Port, link.Edge));
    }
}
