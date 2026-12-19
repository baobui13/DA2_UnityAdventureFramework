using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ObjectGraphNode : ICanvasNode
    {
        public GameObject Target { get; }
        public AdventureObjectIdentity Object { get; }
        public ObjectRuleSet Rules { get; }
        public string LayoutId { get; }
        public string ViewKey { get; }
        public string NodeId { get; }
        public string SubjectKey => LayoutId;
        public string ParentNodeId { get; }
        public CanvasNodeKind Kind => CanvasNodeKind.Object;
        public string SceneGuid { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string Tooltip { get; }
        public bool Unloaded { get; }
        public bool HasWarning { get; }
        public bool CanEditLayout => !string.IsNullOrEmpty(LayoutId);
        public Rect Layout { get; set; }

        private ObjectGraphNode(GameObject item, AdventureObjectIdentity identity, string sceneGuid, string parentNodeId, bool invalidId, CanvasWorkspace workspace, ObjectRuleSet rules)
        {
            Target = item;
            Title = item.name;
            Tooltip = identity ? identity.InstanceId : "Scene GameObject";
            Object = identity;
            Rules = rules;
            SceneGuid = sceneGuid;
            ParentNodeId = parentNodeId;
            ViewKey = item.GetInstanceID().ToString();
            HasWarning = invalidId;
            if (!invalidId)
            {
                if (identity)
                    LayoutId = identity.InstanceId;
                else
                {
                    var id = GlobalObjectId.GetGlobalObjectIdSlow(item);
                    if (id.targetObjectId != 0 && id.assetGUID.ToString() == sceneGuid)
                        LayoutId = "unity:" + id;
                    else
                        LayoutId = $"session:{SessionKey}:{ViewKey}";
                }
            }

            NodeId = workspace.FindObjectLayout(sceneGuid, LayoutId)?.NodeId
                ?? CanvasWorkspace.ObjectNodeId(identity && !invalidId ? string.Empty : sceneGuid, LayoutId);
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(item);
            Subtitle = invalidId ? "Object · Check ID" : !identity ? "Discovered"
                : prefab ? "Managed · " + prefab.name : "Managed";
        }

        private static readonly string SessionKey = GetSessionKey();

        private static string GetSessionKey()
        {
            const string key = "DA2.ObjectProjection.Session";
            string value = SessionState.GetString(key, string.Empty);
            if (string.IsNullOrEmpty(value))
            {
                value = Guid.NewGuid().ToString("N");
                SessionState.SetString(key, value);
            }
            return value;
        }

        internal ObjectGraphNode AsUnloaded(CanvasWorkspace workspace) => new(this, workspace);

        private ObjectGraphNode(ObjectGraphNode source, CanvasWorkspace workspace)
        {
            LayoutId = source.LayoutId;
            NodeId = source.NodeId;
            SceneGuid = source.SceneGuid;
            ParentNodeId = source.ParentNodeId;
            ViewKey = $"unloaded:{SceneGuid}:{source.ViewKey}";
            Title = source.Title;
            Tooltip = source.Tooltip;
            Subtitle = "Unloaded";
            Unloaded = true;
            Rules = source.Rules;
            Layout = workspace.TryGetObjectLayout(SceneGuid, LayoutId, out Rect saved) ? saved : source.Layout;
        }

        public static IReadOnlyList<ObjectGraphNode> Build(
            CanvasWorkspace workspace, string sceneGuid, IReadOnlyList<GameObject> objects, ISet<string> conflictingIds = null,
            IReadOnlyDictionary<GameObject, ObjectGraphNode> previous = null)
        {
            string parentNodeId = workspace.Find(sceneGuid)?.NodeId;
            var entries = objects.Select(item => (item, identity: item.GetComponent<AdventureObjectIdentity>())).ToArray();
            var counts = entries.Where(entry => entry.identity)
                .GroupBy(entry => entry.identity.InstanceId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
            var rulesByTarget = objects.Count == 0 ? new Dictionary<string, ObjectRuleSet>(StringComparer.OrdinalIgnoreCase)
                : objects[0].scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<ObjectBinding>(true))
                    .Where(binding => !string.IsNullOrEmpty(binding.TargetId))
                    .GroupBy(binding => binding.TargetId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First().RuleSet, StringComparer.OrdinalIgnoreCase);
            var nodes = new List<ObjectGraphNode>(entries.Length);
            foreach (var entry in entries)
            {
                bool invalid = entry.identity && (!ObjectAuthoring.IsValidId(entry.identity.InstanceId) ||
                    counts[entry.identity.InstanceId] > 1 || conflictingIds?.Contains(entry.identity.InstanceId) == true);
                var prior = previous?.GetValueOrDefault(entry.item);
                if (entry.identity && !invalid && !EditorApplication.isPlayingOrWillChangePlaymode)
                    workspace.ReconcileMovedObject(sceneGuid, entry.identity.InstanceId, prior);
                var node = new ObjectGraphNode(entry.item, entry.identity, sceneGuid, parentNodeId, invalid, workspace, entry.identity && !invalid ? rulesByTarget.GetValueOrDefault(entry.identity.InstanceId) : null);
                if (!EditorApplication.isPlayingOrWillChangePlaymode && prior != null && !entry.identity && !prior.Object && prior.SceneGuid == sceneGuid &&
                    prior.LayoutId?.StartsWith("session:", StringComparison.Ordinal) == true &&
                    node.LayoutId?.StartsWith("unity:", StringComparison.Ordinal) == true)
                {
                    workspace.PromoteObjectLayout(prior, node.LayoutId, withUndo: false);
                    node = new ObjectGraphNode(entry.item, null, sceneGuid, parentNodeId, false, workspace, null);
                }
                nodes.Add(node);
            }
            var occupied = new List<Rect>();
            var unplaced = new List<ObjectGraphNode>();

            foreach (var node in nodes)
            {
                if (node.CanEditLayout && workspace.TryGetObjectLayout(sceneGuid, node.LayoutId, out Rect layout))
                {
                    node.Layout = layout;
                    occupied.Add(layout);
                }
                else
                {
                    unplaced.Add(node);
                }
            }

            int index = 0;
            foreach (var node in unplaced)
            {
                Rect layout;
                do
                {
                    var position = new Vector2(36 + index % 3 * 276, 36 + index / 3 * 172);
                    layout = new Rect(position, SceneNode.DefaultSize);
                    index++;
                }
                while (occupied.Exists(rect => rect.Overlaps(layout)));

                node.Layout = layout;
            }

            return nodes;
        }
    }
}
