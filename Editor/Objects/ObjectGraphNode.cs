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
        public string LayoutId { get; }
        public string ViewKey { get; }
        public string NodeId { get; }
        public string SubjectKey => LayoutId;
        public string ParentNodeId { get; }
        public CanvasNodeKind Kind => CanvasNodeKind.Object;
        public string SceneGuid { get; }
        public string Title => Target.name;
        public string Subtitle { get; }
        public string Tooltip => Object ? Object.InstanceId : "Scene GameObject";
        public bool HasWarning { get; }
        public bool CanEditLayout => !string.IsNullOrEmpty(LayoutId);
        public Rect Layout { get; set; }

        private ObjectGraphNode(GameObject item, AdventureObjectIdentity identity, string sceneGuid, string parentNodeId, bool invalidId)
        {
            Target = item;
            Object = identity;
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
                }
            }

            NodeId = CanvasWorkspace.ObjectNodeId(sceneGuid, LayoutId);
            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(item);
            Subtitle = invalidId ? "Object · Check ID" : !identity ? "Scene GameObject"
                : prefab ? "Object · " + prefab.name : "Object";
        }

        public static IReadOnlyList<ObjectGraphNode> Build(
            CanvasWorkspace workspace, string sceneGuid, IReadOnlyList<GameObject> objects)
        {
            string parentNodeId = workspace.Find(sceneGuid)?.NodeId;
            var entries = objects.Select(item => (item, identity: item.GetComponent<AdventureObjectIdentity>())).ToArray();
            var counts = entries.Where(entry => entry.identity)
                .GroupBy(entry => entry.identity.InstanceId ?? string.Empty)
                .ToDictionary(group => group.Key, group => group.Count());
            var nodes = entries.Select(entry => new ObjectGraphNode(
                entry.item, entry.identity, sceneGuid, parentNodeId, entry.identity &&
                    (string.IsNullOrEmpty(entry.identity.InstanceId) || counts[entry.identity.InstanceId] > 1))).ToArray();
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
