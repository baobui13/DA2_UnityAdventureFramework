using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed partial class AdventureCanvasWindow
    {
        // Expand one node at a time. Keep the same controls alive for rule pickers,
        // pending confirmations and diagnostics. Never resize the saved workspace.
        private string editingKey;
        private VisualElement nodePanel;
        private VisualElement editBar;
        private Label editTitle;
        private bool presenting;

        private void SetupNodeEditor(VisualElement sidebar)
        {
            editingKey = null;
            presenting = false;
            nodePanel = sidebar;
            editBar = new VisualElement { name = "node-edit-bar" };
            editTitle = new Label();
            editBar.Add(editTitle);
            editBar.Add(new Button(() => EndNodeEdit(true)) { name = "finish-node-edit", text = "Done" });
            editBar.style.display = DisplayStyle.None;
            sidebar.Insert(0, editBar);
            viewport.EditRequested += EditNode;
            viewport.LinkRequested += (source, target) => Run(() =>
            {
                if (!workspace || source.HasWarning || target.HasWarning || !SceneAssetCommands.CanEdit ||
                    source is TemporaryCard || target is TemporaryCard) return;
                var link = workspace.ConnectPresentation(source, target);
                RefreshObjects();
                SelectEdge(link.EdgeId);
            });
            viewport.ZoomChanged += _ => PositionNodeEditor();
            viewport.RegisterCallback<GeometryChangedEvent>(_ => PositionNodeEditor());
            sidebar.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (editingKey == null || evt.keyCode != KeyCode.Escape) return;
                EndNodeEdit(true);
                evt.StopPropagation();
            });
        }

        internal void EditNode(string key)
        {
            if (!workspace || !viewport.TryHeader(key, out _)) return;
            if (key == editingKey) { EndNodeEdit(true); return; }
            LeaveResults();
            editingKey = key;
            scope.style.display = DisplayStyle.None;
            editBar.style.display = DisplayStyle.Flex;
            nodePanel.AddToClassList("adventure-inline");
            nodePanel.style.display = DisplayStyle.Flex;
            SelectNode(key);
            ((ScrollView)inspector).scrollOffset = Vector2.zero;
            PositionNodeEditor();
        }

        private void EndNodeEdit(bool redraw)
        {
            if (editingKey == null) return;
            editingKey = null;
            nodePanel.RemoveFromClassList("adventure-inline");
            nodePanel.style.left = nodePanel.style.top = StyleKeyword.Null;
            nodePanel.style.display = presenting ? DisplayStyle.None : DisplayStyle.Flex;
            editBar.style.display = DisplayStyle.None;
            scope.style.display = DisplayStyle.Flex;
            if (redraw)
            {
                DrawInspector();
                viewport.Focus();
            }
        }

        private void PositionNodeEditor()
        {
            if (editingKey == null || !viewport.TryHeader(editingKey, out var header) ||
                !float.IsFinite(viewport.layout.width) || !float.IsFinite(viewport.layout.height)) return;
            // Anchor below the title, keeping all actions reachable at the edges.
            nodePanel.style.left = Mathf.Clamp(header.x, 0, Mathf.Max(0, viewport.layout.width - 352));
            nodePanel.style.top = Mathf.Clamp(header.yMax, 0, Mathf.Max(0, viewport.layout.height - 410));
        }

        private void DrawNodeLinks(ICanvasNode node)
        {
            var links = new Foldout { text = "Layout links", value = false, name = "node-links" };
            links.Add(new Label("Drag the right socket onto another node. Gameplay uses rule ports."));
            foreach (var edge in workspace.PresentationEdges.Where(e =>
                e.From.NodeId == node.NodeId || e.To.NodeId == node.NodeId))
            {
                var remove = new Button(() => Run(() =>
                {
                    workspace.RemovePresentationEdge(edge);
                    RefreshObjects();
                })) { text = $"Remove  ·  {DescribeEndpoint(edge.From.NodeId)} → {DescribeEndpoint(edge.To.NodeId)}" };
                remove.SetEnabled(SceneAssetCommands.CanEdit);
                links.Add(remove);
            }
            inspector.Add(links);
        }

        private void DrawObjectParameters(ObjectGraphNode node)
        {
            var owner = workspace.Find(node.SceneGuid);
            editTitle.text = $"Object   /   {node.Title}";
            var change = new Button(() =>
            {
                var menu = new GenericMenu();
                bool found = false;
                foreach (var scene in workspace.Game.Scenes.Where(s => s != null && s.UnityGuid != node.SceneGuid))
                {
                    var path = AssetDatabase.GUIDToAssetPath(scene.UnityGuid);
                    if (!SceneManager.GetSceneByPath(path).isLoaded) continue;
                    found = true;
                    menu.AddItem(new GUIContent(path), false, () => Run(() =>
                    {
                        if (!node.Target || !SceneAssetCommands.CanEdit ||
                            AssetDatabase.AssetPathToGUID(node.Target.scene.path) != node.SceneGuid) return;
                        ObjectAuthoring.Move(node.Object, workspace.Game, scene.UnityGuid);
                        RevealObject(scene.UnityGuid, node.Target);
                    }));
                }
                if (!found) menu.AddDisabledItem(new GUIContent("Open another registered scene additively"));
                menu.ShowAsContext();
            }) { text = $"Owner scene    /    {owner?.Title}    ▾", name = "node-owner",
                tooltip = "Move this object and its children to a loaded gameplay scene" };
            change.SetEnabled(workspace.Game && node.Object && !node.HasWarning && SceneAssetCommands.CanEdit);
            inspector.Add(change);
            if (node.Target && node.Object && !node.HasWarning)
            {
                var state = new TextField("Default state") { value = node.Object.AuthoredDefaults.State.ToString(),
                    name = "node-default-state", isDelayed = true };
                state.SetEnabled(SceneAssetCommands.CanEdit);
                state.RegisterValueChangedCallback(evt => Run(() =>
                {
                    try { ObjectAuthoring.SetDefaultState(node.Object, workspace.Game, evt.newValue); }
                    finally { if (node.Object) state.SetValueWithoutNotify(node.Object.AuthoredDefaults.State.ToString()); }
                    RefreshObjects();
                }));
                inspector.Add(state);
            }
            if (node.Rules)
                inspector.Add(new Label($"Rules   /   {node.Rules.name}") { tooltip = node.Rules.OwnerObjectId });
            DrawNodeLinks(node);
        }

        private void RevealObject(string guid, GameObject item)
        {
            var scene = workspace.Find(guid);
            if (scene != null && scene.Collapsed) workspace.SetCollapsed(scene, false);
            objectCatalog.Invalidate();
            RefreshObjects();
            string key = item.GetInstanceID().ToString();
            SelectNode(key);
            if (viewport.TryHeader(key, out _)) FrameSelection();
            else message.text = "Object updated. Check the scene scope and active filters.";
        }

        private void DrawSceneParameters(SceneNode node)
        {
            editTitle.text = $"Scene   /   {node.Title}";
            DrawNodeLinks(node);
            var scene = SceneManager.GetSceneByPath(node.AssetPath);
            if (!scene.isLoaded || node.Status != SceneStatus.Available) return;
            var prefab = new ObjectField("Prefab") { objectType = typeof(GameObject), allowSceneObjects = false };
            inspector.Add(prefab);
            var place = new Button(() => Run(() =>
            {
                if (prefab.value is not GameObject asset || !SceneAssetCommands.CanEdit) return;
                var identity = workspace.Game
                    ? ObjectAuthoring.Place(PrefabCatalog.GetReference(asset), workspace.Game, node.SceneGuid, asset.name)
                    : ObjectAuthoring.Place(asset, scene, asset.name);
                RevealObject(node.SceneGuid, identity.gameObject);
            })) { text = "Add object to scene", name = "node-place" };
            place.SetEnabled(false);
            prefab.RegisterValueChangedCallback(evt => place.SetEnabled(evt.newValue && SceneAssetCommands.CanEdit));
            inspector.Add(place);
        }
    }
}
