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
        internal const int CurrentSchemaVersion = 3;
        [SerializeField] private int schemaVersion = CurrentSchemaVersion;
        [SerializeField] private GameConfig gameRef;
        [SerializeField] private string folderGuid;
        [SerializeField] private List<SceneNode> nodes = new();
        [SerializeField] private List<ObjectNodeLayout> objectLayouts = new();

        [SerializeField] private List<string> hiddenSceneGuids = new();
        [SerializeField] private List<CanvasEdge> presentationEdges = new();

        [Serializable]
        internal sealed class Annotation
        {
            public string guid;
            public string note;
            public Texture2D image;
        }

        [SerializeField] private List<string> lockedNodes = new();
        [SerializeField] private List<Annotation> annotations = new();

        internal Annotation GetAnnotation(string guid) => annotations.Find(a => a.guid == guid);
        internal bool IsLocked(string id) => lockedNodes.Contains(id);

        internal void Annotate(string guid, string note, Texture2D image)
        {
            CheckSchema();
            if (Find(guid) == null || image && !EditorUtility.IsPersistent(image))
                throw new InvalidOperationException("Choose a saved scene node and project texture.");
            var old = GetAnnotation(guid);
            note = note?.Trim() ?? "";
            if ((old?.note ?? "") == note && old?.image == image) return;
            Undo.RecordObject(this, "Edit Canvas Scene");
            if (old != null) annotations.Remove(old);
            if (note.Length > 0 || image) annotations.Add(new Annotation { guid = guid, note = note, image = image });
            Undo.FlushUndoRecordObjects();
            Save();
        }

        private bool CanWrite(ICanvasNode node) => node is SceneNode scene ? nodes.Contains(scene) :
            node is ObjectGraphNode child && child.CanEditLayout && !string.IsNullOrEmpty(child.NodeId)
                && Find(child.SceneGuid) is SceneNode parent && parent.NodeId == child.ParentNodeId;

        private bool PersistentTarget(ICanvasNode node) => CanWrite(node) &&
            !(node is ObjectGraphNode child && child.LayoutId.StartsWith("session:", StringComparison.Ordinal));

        internal void SetLocked(ICanvasNode[] targets, bool value)
        {
            CheckSchema();
            if (!targets.All(PersistentTarget)) throw new InvalidOperationException("Select saved nodes only.");
            var edits = targets.Where(n => IsLocked(n.NodeId) != value).Distinct().ToArray();
            if (edits.Length == 0) return;
            Undo.RecordObject(this, value ? "Lock Canvas Position" : "Unlock Canvas Position");
            foreach (var node in edits)
            {
                if (value)
                {
                    KeepEndpoint(node);
                    if (!IsLocked(node.NodeId)) lockedNodes.Add(node.NodeId);
                }
                else lockedNodes.Remove(node.NodeId);
            }
            Undo.FlushUndoRecordObjects();
            Save();
        }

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
            CheckSchema();
            workspaceId = Guid.NewGuid().ToString("N");
            schemaVersion = CurrentSchemaVersion;
            gameRef = game;
            SetFolder(folder);
        }

        public void SetFolder(string folder)
        {
            CheckSchema();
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
                    if (schemaVersion < 2 && formerlyExpanded?.Contains(node.SceneGuid) == true)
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
            CheckSchema();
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

        internal void RecordSceneIdentities(UsageIndex index)
        {
            if (!gameRef || !index.Complete || !index.Matches(this) || schemaVersion != CurrentSchemaVersion ||
                index.Sources.Any(source => source.Dirty || source.DirtyRules.Count != 0)) return;
            var definitions = index.Rows.Where(row => row.Role == UsageRole.Definition &&
                row.Key.Kind == ReferenceKind.Object).ToArray();
            if (definitions.Any(row => row.Error != null) || definitions.GroupBy(row => row.Key).Any(group => group.Count() > 1))
                return;
            var byScene = definitions.ToLookup(row => row.Context.SceneGuid, row => row.Key.Id);
            bool changed = false;
            foreach (var registration in gameRef.Scenes)
            {
                var node = Find(registration.UnityGuid);
                if (node == null || node.Status == SceneStatus.Missing) continue;
                var objects = byScene[registration.UnityGuid].OrderBy(id => id, StringComparer.Ordinal).ToArray();
                string id = registration.SceneId.ToString();
                if (node.MatchesGame(gameRef) && node.IdentitiesVerified && node.LastSceneId == id &&
                    node.LastObjectIds.SequenceEqual(objects)) continue;
                node.Remember(gameRef, id, objects);
                changed = true;
            }
            if (changed) Save();
        }

        internal HashSet<string> SceneNodeIds(string guid)
        {
            var ids = objectLayouts.Where(layout => layout.SceneGuid == guid).Select(layout => layout.NodeId).ToHashSet();
            if (Find(guid) is SceneNode node) ids.Add(node.NodeId);
            return ids;
        }

        internal void RemoveMissing(string guid)
        {
            CheckSchema();
            if (Find(guid) == null || !SceneImpact.IsMissing(guid))
                throw new InvalidOperationException("Refresh the missing scene record before cleaning.");
            var ids = SceneNodeIds(guid);
            if (nodes.Count(n => n.SceneGuid == guid) != 1 ||
                nodes.Any(n => n.SceneGuid != guid && ids.Contains(n.NodeId)) ||
                objectLayouts.Any(n => n.SceneGuid != guid && ids.Contains(n.NodeId)))
                throw new InvalidOperationException("Repair duplicate Canvas identities before cleaning.");
            nodes.RemoveAll(node => node.SceneGuid == guid);
            objectLayouts.RemoveAll(layout => layout.SceneGuid == guid);
            annotations.RemoveAll(annotation => annotation.guid == guid);
            hiddenSceneGuids.RemoveAll(key => key == guid);
            lockedNodes.RemoveAll(ids.Contains);
            presentationEdges.RemoveAll(edge => ids.Contains(edge.From.NodeId) || ids.Contains(edge.To.NodeId));
        }

        internal bool IsHidden(string guid) => hiddenSceneGuids.Contains(guid);

        internal void SetHidden(string guid, bool hidden)
        {
            CheckSchema();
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
            CheckSchema();
            if (node.Collapsed == collapsed)
                return;
            Undo.RecordObject(this, collapsed ? "Collapse Scene Group" : "Expand Scene Group");
            node.SetCollapsed(collapsed);
            Save();
        }

        internal enum Arrangement { AlignLeft, Horizontal, Vertical, Grid }

        internal bool Arrange(Arrangement mode, ICanvasNode[] selected, IReadOnlyList<ICanvasNode> siblings,
            Func<ICanvasNode, Rect> bounds, bool snap)
        {
            CheckSchema();
            if (!selected.All(PersistentTarget) || selected.Select(n => n.ParentNodeId).Distinct().Count() > 1 ||
                selected.Except(siblings).Any())
                throw new InvalidOperationException("Select editable nodes with the same parent.");
            var moving = selected.Distinct().Where(n => !IsLocked(n.NodeId)).ToArray();
            int axis = mode == Arrangement.Vertical ? 1 : 0;
            bool distribute = mode is Arrangement.Horizontal or Arrangement.Vertical;
            if (moving.Length < (distribute ? 3 : 2))
                throw new InvalidOperationException(distribute ? "Select at least three unlocked nodes." :
                    "Select at least two unlocked nodes.");

            var items = moving.Select(n => (node: n, rect: bounds(n))).ToArray();
            if (items.Any(i => !IsValid(i.rect))) throw new InvalidOperationException("Invalid node bounds.");
            float left = items.Min(i => i.rect.x);
            var changes = new List<CanvasLayoutChange>();
            void Place(ICanvasNode node, Vector2 point) =>
                changes.Add(new CanvasLayoutChange(node, new Rect(point, node.Layout.size)));

            if (mode == Arrangement.AlignLeft)
            {
                foreach (var item in items) Place(item.node, new Vector2(left, item.rect.y));
            }
            else if (distribute)
            {
                var sorted = items.OrderBy(i => i.rect.position[axis])
                    .ThenBy(i => i.node.NodeId, StringComparer.Ordinal).ToArray();
                float gap = (sorted[^1].rect.max[axis] - sorted[0].rect.min[axis] -
                    items.Sum(i => i.rect.size[axis])) / (items.Length - 1);
                if (gap < 0) throw new InvalidOperationException("Not enough space between endpoints.");
                float next = sorted[0].rect.max[axis] + gap;
                for (int i = 1; i < sorted.Length - 1; i++)
                {
                    Vector2 point = sorted[i].rect.position;
                    point[axis] = next;
                    Place(sorted[i].node, point);
                    next += sorted[i].rect.size[axis] + gap;
                }
            }
            else
            {
                const float step = CanvasViewport.GridSpacing;
                float Up(float x) => Mathf.Ceil(x / step) * step;
                float top = items.Min(i => i.rect.y);
                Vector2 origin = snap ? new Vector2(Up(left), Up(top)) : new Vector2(left, top);
                float dx = Up(items.Max(i => i.rect.width) + step);
                float dy = Up(items.Max(i => i.rect.height) + step);
                int cols = Mathf.CeilToInt(Mathf.Sqrt(items.Length));
                int limit = cols * ((items.Length + cols - 1) / cols);
                var blocked = siblings.Except(moving).Select(bounds).ToArray();
                int cell = 0;
                foreach (var item in items.OrderBy(i => i.rect.y).ThenBy(i => i.rect.x)
                    .ThenBy(i => i.node.NodeId, StringComparer.Ordinal))
                {
                    Rect slot;
                    do
                    {
                        if (cell >= limit) throw new InvalidOperationException("Grid blocked by other nodes.");
                        slot = new Rect(origin + new Vector2(cell % cols * dx, cell / cols * dy), item.rect.size);
                        cell++;
                    } while (blocked.Any(r => r.Overlaps(slot)));
                    Place(item.node, slot.position);
                }
            }
            return CommitLayouts(changes);
        }

        internal bool CommitLayouts(IReadOnlyList<CanvasLayoutChange> changes)
        {
            CheckSchema();
            if (changes.Any(change => !IsValid(change.Layout)))
                throw new InvalidOperationException("Canvas bounds must be finite and at least 120 × 64.");
            var edits = new List<CanvasLayoutChange>(changes.Count);
            foreach (var change in changes)
            {
                if (!CanWrite(change.Node)) throw new InvalidOperationException("Select saved nodes only.");
                var current = change.Node is ObjectGraphNode child
                    ? FindObjectLayout(child.SceneGuid, child.LayoutId)?.Layout ?? child.Layout : change.Node.Layout;
                if (IsLocked(change.Node.NodeId) && current.position != change.Layout.position)
                    return false;
                bool changed = change.ExpandedResize && change.Node is SceneNode frame
                    ? frame.ExpandedSize != change.Layout.size : current != change.Layout;
                if (changed) edits.Add(change);
            }
            if (edits.Count == 0)
                return false;

            Undo.IncrementCurrentGroup();
            Undo.RecordObject(this, edits.Count == 1 ? "Change Canvas Node Layout" : "Move Canvas Nodes");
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

        internal CanvasEdge ConnectPresentation(ICanvasNode from, ICanvasNode to)
        {
            CheckSchema();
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
            if (node is not ObjectGraphNode child) return;
            // A lock or link may come from a card projected before the last position commit.
            var entry = FindObjectLayout(child.SceneGuid, child.LayoutId)
                ?? SetObjectLayout(child.SceneGuid, child.LayoutId, child.Layout, child.NodeId);
            entry.SetTitle(child.Title);
        }

        internal void RemovePresentationEdge(CanvasEdge edge)
        {
            CheckSchema();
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
            CheckSchema();
            if (!nodes.Contains(node) || node.Layout == layout || IsLocked(node.NodeId) && node.Layout.position != layout.position)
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
            CheckSchema();
            var entry = objectLayouts.Find(item => item.Matches(sceneGuid, instanceId));
            if (entry != null && (entry.Layout == layout || IsLocked(entry.NodeId) && entry.Layout.position != layout.position))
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

        internal void RenameLayout(ObjectGraphNode original, string after)
        {
            CheckSchema();
            var sceneGuid = original.SceneGuid;
            var current = objectLayouts.SingleOrDefault(item => item.SceneGuid == sceneGuid &&
                string.Equals(item.SubjectKey, original.LayoutId, StringComparison.OrdinalIgnoreCase));
            Undo.RecordObject(this, "Rename Adventure ID");
            if (current != null) current.Relocate(sceneGuid, after, current.Layout);
            else SetObjectLayout(sceneGuid, after, original.Layout, original.NodeId).SetTitle(original.Title);
            EditorUtility.SetDirty(this);
        }

        internal void PromoteObjectLayout(ObjectGraphNode node, string key, bool withUndo)
        {
            CheckSchema();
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
            CheckSchema();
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
            CheckSchema();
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
        [SerializeField] private string verifiedGame;
        [SerializeField] private string lastSceneId;
        [SerializeField] private string[] lastObjectIds;
        [SerializeField] private bool identitiesVerified;

        internal string LastSceneId => lastSceneId;
        internal bool IdentitiesVerified => identitiesVerified;
        internal IReadOnlyList<string> LastObjectIds => lastObjectIds ?? Array.Empty<string>();

        internal bool MatchesGame(GameConfig game) => game && verifiedGame == game.GameId.ToString();

        internal void Remember(GameConfig game, string id, string[] objects)
        {
            verifiedGame = game.GameId.ToString();
            lastSceneId = id;
            lastObjectIds = objects.ToArray();
            identitiesVerified = true;
        }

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
