using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class CanvasWorkspace : ScriptableObject
    {
        private const string WorkspaceFolder = "Assets/Editor/AdventureCanvas";
        internal const string WorkspacePath = WorkspaceFolder + "/CanvasWorkspace.asset";

        [SerializeField] private string workspaceId;
        internal const int CurrentSchemaVersion = 2;
        [SerializeField] private int schemaVersion = CurrentSchemaVersion;
        [SerializeField] private GameConfig gameRef;
        [SerializeField] private string folderGuid;
        [SerializeField] private List<SceneNode> nodes = new();
        [SerializeField] private List<ObjectNodeLayout> objectLayouts = new();

        [SerializeField] private List<string> hiddenSceneGuids = new();
        [SerializeField] private List<CanvasEdge> presentationEdges = new();

        public string WorkspaceId => workspaceId;
        public int SchemaVersion => schemaVersion;
        public GameConfig Game => gameRef;
        public string Folder => folderGuid == "Assets" ? "Assets" : AssetDatabase.GUIDToAssetPath(folderGuid);
        public IReadOnlyList<SceneNode> Nodes => nodes;
        public IReadOnlyList<string> HiddenSceneGuids => hiddenSceneGuids;
        public IReadOnlyList<CanvasEdge> PresentationEdges => presentationEdges;
        public IEnumerable<ObjectNodeLayout> ObjectLayouts => objectLayouts;
        public string SceneScope => Folder;

        public static CanvasWorkspace LoadOrCreate()
        {
            CanvasWorkspace workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(WorkspacePath);
            if (workspace)
                return workspace;

            if (AssetDatabase.LoadMainAssetAtPath(WorkspacePath))
                throw new InvalidOperationException($"The workspace path is already in use: {WorkspacePath}");

            if (!AssetDatabase.IsValidFolder("Assets/Editor"))
                AssetDatabase.CreateFolder("Assets", "Editor");
            if (!AssetDatabase.IsValidFolder(WorkspaceFolder))
                AssetDatabase.CreateFolder("Assets/Editor", "AdventureCanvas");

            workspace = CreateInstance<CanvasWorkspace>();
            workspace.SetFolder(AssetDatabase.IsValidFolder("Assets/Scenes") ? "Assets/Scenes" : "Assets");
            AssetDatabase.CreateAsset(workspace, WorkspacePath);
            return workspace;
        }

        internal void Initialize(GameConfig game, string folder)
        {
            workspaceId = Guid.NewGuid().ToString("N");
            schemaVersion = CurrentSchemaVersion;
            gameRef = game;
            SetFolder(folder);
        }

        public void SetFolder(string folder)
        {
            folderGuid = folder == "Assets" ? "Assets" : AssetDatabase.AssetPathToGUID(folder);
        }

        public SceneNode Find(string guid)
        {
            return nodes.Find(node => node.SceneGuid == guid);
        }

        internal void CheckSchema()
        {
            if (schemaVersion > CurrentSchemaVersion)
                throw new InvalidOperationException("This workspace requires a newer Adventure Framework.");
        }

        internal bool Upgrade(IEnumerable<string> formerlyExpanded = null)
        {
            CheckSchema();
            bool needsId = string.IsNullOrEmpty(workspaceId);
            bool changed = needsId;
            if (needsId)
                workspaceId = Guid.NewGuid().ToString("N");
            if (schemaVersion < CurrentSchemaVersion || needsId)
            {
                foreach (var node in nodes)
                    if (formerlyExpanded?.Contains(node.SceneGuid) == true)
                        node.SetCollapsed(false);
                schemaVersion = CurrentSchemaVersion;
                changed = true;
            }
            if (changed)
                Save();
            return changed;
        }

        public void Reconcile(string folder, string placedGuid = null, Vector2 placement = default) =>
            Reconcile(SceneCatalog.Reader, folder, placedGuid, placement);

        internal void Reconcile(ISceneCatalog catalog, string folder, string placedGuid = null, Vector2 placement = default)
        {
            var existing = nodes.GroupBy(node => node.SceneGuid, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            bool changed = false;

            var registrations = gameRef
                ? gameRef.Scenes.Where(scene => scene != null && !string.IsNullOrEmpty(scene.UnityGuid))
                    .GroupBy(scene => scene.UnityGuid, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase)
                : null;
            var includeGuids = registrations == null ? existing.Keys.AsEnumerable()
                : existing.Keys.Concat(registrations.Keys);
            foreach (var scene in catalog.Read(folder, includeGuids).Scenes)
            {
                if (existing.TryGetValue(scene.UnityGuid, out var node))
                {
                    changed |= node.Update(scene);
                    continue;
                }

                var registration = registrations?.GetValueOrDefault(scene.UnityGuid);
                if (scene.ScopeStatus != SceneStatus.Available && registration == null)
                    continue;

                node = new SceneNode(scene, scene.UnityGuid == placedGuid ? placement : FindFreePosition(),
                    registration?.DisplayName);
                existing.Add(scene.UnityGuid, node);
                nodes.Add(node);
                changed = true;
            }

            if (changed)
                Save();
        }

        internal bool IsHidden(string guid) => hiddenSceneGuids.Contains(guid);

        internal void SetHidden(string guid, bool hidden)
        {
            if (Find(guid) == null || IsHidden(guid) == hidden)
                return;
            Undo.RecordObject(this, hidden ? "Hide Scene Node" : "Show Scene Node");
            if (hidden)
                hiddenSceneGuids.Add(guid);
            else
                hiddenSceneGuids.Remove(guid);
            Save();
        }

        internal void SetCollapsed(SceneNode node, bool collapsed)
        {
            if (node.Collapsed == collapsed)
                return;
            Undo.RecordObject(this, collapsed ? "Collapse Scene Group" : "Expand Scene Group");
            node.SetCollapsed(collapsed);
            Save();
        }

        internal bool CommitLayouts(IReadOnlyList<CanvasLayoutChange> changes)
        {
            if (changes.Any(change => !IsValid(change.Layout)))
                throw new InvalidOperationException("Canvas bounds must be finite and at least 120 × 64.");
            var edits = changes.Where(HasLayoutChange).ToArray();
            if (edits.Length == 0)
                return false;

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(this, edits.Length == 1 ? "Change Canvas Node Layout" : "Move Canvas Nodes");
            foreach (var edit in edits)
            {
                if (edit.Node is SceneNode scene)
                {
                    if (edit.ExpandedResize)
                        scene.SetExpandedSize(edit.Layout.size);
                    else
                        scene.Layout = edit.Layout;
                }
                else if (edit.Node is ObjectGraphNode child)
                    SetObjectLayout(child.SceneGuid, child.LayoutId, edit.Layout, child.NodeId);
            }
            Undo.FlushUndoRecordObjects();
            Save();
            Undo.IncrementCurrentGroup();
            return true;
        }

        private static bool IsValid(Rect layout) => float.IsFinite(layout.x) && float.IsFinite(layout.y)
            && float.IsFinite(layout.width) && float.IsFinite(layout.height) && layout.width >= 120f && layout.height >= 64f;

        private bool HasLayoutChange(CanvasLayoutChange change)
        {
            if (change.Node is SceneNode scene && nodes.Contains(scene))
                return change.ExpandedResize ? scene.ExpandedSize != change.Layout.size : scene.Layout != change.Layout;
            return change.Node is ObjectGraphNode child && child.CanEditLayout && child.Layout != change.Layout;
        }

        internal CanvasEdge ConnectPresentation(ICanvasNode from, ICanvasNode to)
        {
            if (string.IsNullOrEmpty(from?.NodeId) || string.IsNullOrEmpty(to?.NodeId) || from.NodeId == to.NodeId)
                throw new InvalidOperationException("Choose two different scene or saved object nodes.");
            var source = new CanvasPortRef(from.NodeId, CanvasPortKey.Out);
            var target = new CanvasPortRef(to.NodeId, CanvasPortKey.In);
            var existing = presentationEdges.Find(edge => edge.From.Equals(source) && edge.To.Equals(target));
            if (existing != null)
                return existing;

            Undo.RecordObject(this, "Connect Presentation Edge");
            KeepEndpoint(from);
            KeepEndpoint(to);
            var edge = new CanvasEdge(Guid.NewGuid().ToString("N"), source, target, CanvasEdgeKind.Presentation);
            presentationEdges.Add(edge);
            Undo.FlushUndoRecordObjects();
            Save();
            return edge;
        }

        private void KeepEndpoint(ICanvasNode node)
        {
            if (node is ObjectGraphNode child)
                SetObjectLayout(child.SceneGuid, child.LayoutId, child.Layout, child.NodeId).SetTitle(child.Title);
        }

        internal void RemovePresentationEdge(CanvasEdge edge)
        {
            if (!presentationEdges.Contains(edge))
                return;
            Undo.RecordObject(this, "Remove Presentation Edge");
            presentationEdges.Remove(edge);
            Undo.FlushUndoRecordObjects();
            Save();
        }

        internal static string ObjectNodeId(string sceneGuid, string subjectKey)
        {
            if (string.IsNullOrEmpty(subjectKey))
                return null;
            using var algorithm = SHA256.Create();
            var hash = algorithm.ComputeHash(Encoding.UTF8.GetBytes(sceneGuid + "\n" + subjectKey));
            return new Guid(hash.AsSpan(0, 16)).ToString("N");
        }

        public void CommitLayout(SceneNode node, Rect layout)
        {
            if (node.Layout == layout)
                return;

            Undo.RecordObject(this, "Change Scene Node Layout");
            node.Layout = layout;
            Save();
        }

        public bool TryGetObjectLayout(string sceneGuid, string instanceId, out Rect layout)
        {
            var entry = objectLayouts.Find(item => item.Matches(sceneGuid, instanceId));
            layout = entry?.Layout ?? default;
            return entry != null;
        }

        public void CommitObjectLayout(string sceneGuid, string instanceId, Rect layout)
        {
            var entry = objectLayouts.Find(item => item.Matches(sceneGuid, instanceId));
            if (entry != null && entry.Layout == layout)
                return;

            Undo.RecordObject(this, "Change Object Node Layout");
            SetObjectLayout(sceneGuid, instanceId, layout);
            Save();
        }

        private ObjectNodeLayout SetObjectLayout(string sceneGuid, string instanceId, Rect layout, string nodeId = null)
        {
            var entry = objectLayouts.Find(item => item.Matches(sceneGuid, instanceId));
            if (entry == null)
            {
                entry = new ObjectNodeLayout(sceneGuid, instanceId, layout, nodeId);
                objectLayouts.Add(entry);
            }
            else
                entry.Layout = layout;
            return entry;
        }

        internal ObjectNodeLayout FindObjectLayout(string sceneGuid, string key) =>
            objectLayouts.Find(item => item.Matches(sceneGuid, key));

        internal void PromoteObjectLayout(ObjectGraphNode node, string key, bool withUndo)
        {
            var previous = FindObjectLayout(node.SceneGuid, node.LayoutId);
            if (FindObjectLayout(node.SceneGuid, key) != null)
                return;

            if (withUndo)
                Undo.RecordObject(this, "Register Adventure Object");
            if (previous == null)
                SetObjectLayout(node.SceneGuid, key, node.Layout, node.NodeId).SetTitle(node.Title);
            else
                previous.Relocate(node.SceneGuid, key, previous.Layout);
            EditorUtility.SetDirty(this);
            if (withUndo)
                Undo.FlushUndoRecordObjects();
        }

        internal void ReconcileMovedObject(string sceneGuid, string instanceId, ObjectGraphNode previous)
        {
            if (FindObjectLayout(sceneGuid, instanceId) != null)
                return;
            var candidates = objectLayouts.Where(item => item.SubjectKey == instanceId).Take(2).ToArray();
            if (candidates.Length > 1)
                return;
            var entry = candidates.FirstOrDefault();
            if (entry == null && previous == null)
                return;
            string oldScene = entry?.SceneGuid ?? previous.SceneGuid;
            if (oldScene == sceneGuid)
                return;

            Rect layout = entry?.Layout ?? previous.Layout;
            if (Find(oldScene) is SceneNode from && Find(sceneGuid) is SceneNode to)
                layout.position += from.Layout.position - to.Layout.position;
            if (entry != null)
                entry.Relocate(sceneGuid, instanceId, layout);
            else
                SetObjectLayout(sceneGuid, instanceId, layout, previous.NodeId).SetTitle(previous.Title);
            EditorUtility.SetDirty(this);
        }

        public void Save()
        {
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        private Vector2 FindFreePosition()
        {
            int index = 0;
            while (true)
            {
                var position = new Vector2(36 + (index % 3) * 276, 36 + (index / 3) * 172);
                var space = new Rect(position - new Vector2(12, 12), SceneNode.DefaultSize + new Vector2(24, 24));
                if (!nodes.Exists(node => node.Layout.Overlaps(space)))
                    return position;

                index++;
            }
        }
    }

    [Serializable]
    internal sealed class ObjectNodeLayout
    {
        [SerializeField] private string sceneGuid;
        [SerializeField] private string instanceId;
        [SerializeField] private Rect layout;
        [SerializeField] private string displayTitle;
        [SerializeField] private string nodeId;

        public string SceneGuid => sceneGuid;
        public string SubjectKey => instanceId;
        public string DisplayTitle => string.IsNullOrEmpty(displayTitle)
            ? (instanceId ?? string.Empty)[..Mathf.Min(8, instanceId?.Length ?? 0)] : displayTitle;
        internal void SetTitle(string value) => displayTitle = value;
        public string NodeId => string.IsNullOrEmpty(nodeId) ? CanvasWorkspace.ObjectNodeId(sceneGuid, instanceId) : nodeId;
        public CanvasNodeKind Kind => CanvasNodeKind.Object;
        public Rect Layout { get => layout; set => layout = value; }

        public ObjectNodeLayout(string sceneGuid, string instanceId, Rect layout, string nodeId = null)
        {
            this.sceneGuid = sceneGuid;
            this.instanceId = instanceId;
            this.layout = layout;
            this.nodeId = nodeId;
        }

        internal void Relocate(string scene, string key, Rect bounds)
        {
            nodeId = NodeId;
            sceneGuid = scene;
            instanceId = key;
            layout = bounds;
        }

        public bool Matches(string scene, string id) => sceneGuid == scene && instanceId == id;
    }

    [Serializable]
    internal sealed class SceneNode : ICanvasNode
    {
        internal static readonly Vector2 DefaultSize = new(236, 112);

        [SerializeField] private string nodeId;
        [SerializeField] private string sceneGuid;
        [SerializeField] private string assetPath;
        [SerializeField] private string fallbackTitle;
        [SerializeField] private Rect layout;
        [SerializeField] private SceneStatus status;
        [SerializeField] private Vector2 expandedSize;
        [SerializeField] private bool expanded;

        public string ViewKey => sceneGuid;
        public string Subtitle => CanvasViewport.StatusText(status);
        public string Tooltip => assetPath;
        public bool HasWarning => status != SceneStatus.Available;
        public bool CanEditLayout => true;
        public string NodeId => nodeId;
        public CanvasNodeKind Kind => CanvasNodeKind.Scene;
        public string SubjectKey => sceneGuid;
        public string ParentNodeId => null;
        public bool Collapsed => !expanded;
        public Vector2 ExpandedSize => expandedSize;
        internal void SetCollapsed(bool value) => expanded = !value;
        internal void SetExpandedSize(Vector2 size) => expandedSize = size;
        public string SceneGuid => sceneGuid;
        public string AssetPath => assetPath;
        public string Title => string.IsNullOrEmpty(assetPath)
            ? fallbackTitle ?? sceneGuid
            : System.IO.Path.GetFileNameWithoutExtension(assetPath);
        public SceneStatus Status => status;
        public Rect Layout { get => layout; set => layout = value; }

        public SceneNode(SceneInfo scene, Vector2 position, string fallbackTitle = null)
        {
            nodeId = Guid.NewGuid().ToString("N");
            sceneGuid = scene.Guid;
            this.fallbackTitle = fallbackTitle;
            layout = new Rect(position, DefaultSize);
            Update(scene);
        }

        public bool Update(SceneInfo scene)
        {
            string lastKnownPath = scene.Status == SceneStatus.Missing ? assetPath : scene.Path;
            if (status == scene.Status && assetPath == lastKnownPath)
                return false;

            status = scene.Status;
            assetPath = lastKnownPath;
            return true;
        }
    }
}
