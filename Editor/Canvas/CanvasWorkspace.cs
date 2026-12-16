using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class CanvasWorkspace : ScriptableObject
    {
        private const string WorkspaceFolder = "Assets/Editor/AdventureCanvas";
        internal const string WorkspacePath = WorkspaceFolder + "/CanvasWorkspace.asset";

        [SerializeField] private string workspaceId;
        [SerializeField] private int schemaVersion = 1;
        [SerializeField] private GameConfig gameRef;
        [SerializeField] private string folderGuid;
        [SerializeField] private List<SceneNode> nodes = new();
        [SerializeField] private List<ObjectNodeLayout> objectLayouts = new();

        public string WorkspaceId => workspaceId;
        public int SchemaVersion => schemaVersion;
        public GameConfig Game => gameRef;
        public string Folder => folderGuid == "Assets" ? "Assets" : AssetDatabase.GUIDToAssetPath(folderGuid);
        public IReadOnlyList<SceneNode> Nodes => nodes;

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

        public void Reconcile(string folder, string placedGuid = null, Vector2 placement = default)
        {
            var existing = new HashSet<string>(StringComparer.Ordinal);
            bool changed = false;

            foreach (var node in nodes)
            {
                existing.Add(node.SceneGuid);
                SceneInfo scene = SceneCatalog.Resolve(node.SceneGuid, folder);
                changed |= node.Update(scene);
            }

            foreach (var scene in SceneCatalog.List(folder))
            {
                if (!existing.Add(scene.Guid))
                    continue;

                nodes.Add(new SceneNode(scene, scene.Guid == placedGuid ? placement : FindFreePosition()));
                changed = true;
            }

            if (changed)
                Save();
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
            if (entry == null)
                objectLayouts.Add(new ObjectNodeLayout(sceneGuid, instanceId, layout));
            else
                entry.Layout = layout;
            Save();
        }

        public void ForgetDeletedScene(string guid)
        {
            SceneNode node = Find(guid);
            if (node == null)
                return;

            nodes.Remove(node);
            Save();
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

        public Rect Layout { get => layout; set => layout = value; }

        public ObjectNodeLayout(string sceneGuid, string instanceId, Rect layout)
        {
            this.sceneGuid = sceneGuid;
            this.instanceId = instanceId;
            this.layout = layout;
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
        [SerializeField] private Rect layout;
        [SerializeField] private SceneStatus status;

        public string ViewKey => sceneGuid;
        public string Subtitle => CanvasViewport.StatusText(status);
        public string Tooltip => assetPath;
        public bool HasWarning => status != SceneStatus.Available;
        public bool CanEditLayout => true;
        public string NodeId => nodeId;
        public string SceneGuid => sceneGuid;
        public string AssetPath => assetPath;
        public string Title => System.IO.Path.GetFileNameWithoutExtension(assetPath);
        public SceneStatus Status => status;
        public Rect Layout { get => layout; set => layout = value; }

        public SceneNode(SceneInfo scene, Vector2 position)
        {
            nodeId = Guid.NewGuid().ToString("N");
            sceneGuid = scene.Guid;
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
