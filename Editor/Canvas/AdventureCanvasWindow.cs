using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class AdventureCanvasWindow : EditorWindow
    {
        private const string StylePath = "Packages/com.da2.adventure-framework/Editor/Canvas/AdventureCanvas.uss";

        [SerializeField] private string selectedGuid;
        [SerializeField] private List<string> expandedScenes = new();
        private readonly Dictionary<string, IReadOnlyList<ObjectGraphNode>> objectGroups = new();
        private string selectedObjectKey;
        private bool refreshQueued;
        [SerializeField] private CanvasWorkspace workspace;
        private CanvasViewport viewport;
        private ObjectField scope;
        private VisualElement inspector;
        private Label message;
        private Label zoomLabel;
        private TextField sceneNameField;
        private Vector2Field nodePositionField;

        private static string RecentWorkspaceKey => $"DA2.AdventureWorkspace.{Application.dataPath}";

        [MenuItem("Window/Adventure Framework/Adventure Canvas")]
        private static void Open()
        {
            string path = AssetDatabase.GUIDToAssetPath(EditorPrefs.GetString(RecentWorkspaceKey, string.Empty));
            var recent = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            var legacy = recent ? recent : AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(CanvasWorkspace.WorkspacePath);
            if (legacy)
                OpenFor(legacy);
            else
                GameSetupWindow.Open();
        }

        internal static void OpenFor(CanvasWorkspace target)
        {
            var window = GetWindow<AdventureCanvasWindow>("Adventure Canvas");
            window.minSize = new Vector2(570, 320);
            EditorPrefs.SetString(RecentWorkspaceKey, AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(target)));
            if (window.workspace == target)
                return;

            window.workspace = target;
            window.selectedGuid = null;
            window.selectedObjectKey = null;
            window.expandedScenes.Clear();
            window.CreateGUI();
        }

        private void OnEnable()
        {
            SceneAssetChanges.Changed += Refresh;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.hierarchyChanged += QueueObjectRefresh;
            Selection.selectionChanged += OnHierarchySelection;
            ObjectChangeEvents.changesPublished += OnObjectChanges;
            EditorApplication.projectChanged += QueueObjectRefresh;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            EditorSceneManager.sceneSaved += OnSceneClosed;
        }

        private void OnDisable()
        {
            SceneAssetChanges.Changed -= Refresh;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.hierarchyChanged -= QueueObjectRefresh;
            Selection.selectionChanged -= OnHierarchySelection;
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            EditorApplication.projectChanged -= QueueObjectRefresh;
            EditorApplication.delayCall -= RefreshObjects;
            refreshQueued = false;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            EditorSceneManager.sceneSaved -= OnSceneClosed;
            viewport?.CancelGesture();
        }

        private void OnLostFocus()
        {
            viewport?.CancelGesture();
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            viewport?.CancelGesture();
            root.Clear();
            root.AddToClassList("adventure-window");
            var styles = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (styles && !root.styleSheets.Contains(styles))
                root.styleSheets.Add(styles);

            var toolbar = new Toolbar();
            toolbar.Add(new ToolbarButton(CreateScene) { text = "New Scene" });
            toolbar.Add(new ToolbarButton(Refresh) { text = "Refresh" });
            toolbar.Add(new ToolbarButton(FrameCurrentGraph) { text = "Frame All" });
            zoomLabel = new Label("100%");
            zoomLabel.AddToClassList("adventure-zoom");
            toolbar.Add(zoomLabel);
            root.Add(toolbar);

            var body = new VisualElement();
            body.AddToClassList("adventure-body");
            viewport = new CanvasViewport();
            viewport.SelectionChanged += SelectNode;
            viewport.LayoutCommitted += (node, layout) => Run(() => CommitNodeLayout(node, layout));
            viewport.ZoomChanged += zoom => zoomLabel.text = $"{zoom:P0}";
            viewport.ContextMenuRequested += PopulateContextMenu;
            body.Add(viewport);

            var sidebar = new VisualElement();
            sidebar.AddToClassList("adventure-sidebar");
            scope = new ObjectField("Scene folder") { objectType = typeof(DefaultAsset), allowSceneObjects = false };
            scope.RegisterValueChangedCallback(evt => ChangeScope(evt.newValue));
            sidebar.Add(scope);
            inspector = new ScrollView();
            inspector.AddToClassList("adventure-inspector");
            sidebar.Add(inspector);
            message = new Label();
            message.AddToClassList("adventure-message");
            sidebar.Add(message);
            body.Add(sidebar);
            root.Add(body);

            Run(() =>
            {
                if (!workspace)
                    workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(CanvasWorkspace.WorkspacePath);
                Refresh();
                viewport.RegisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
            });

            toolbar.SetEnabled(workspace);
            scope.SetEnabled(workspace);
        }

        private void FrameOnFirstLayout(GeometryChangedEvent evt)
        {
            if (evt.newRect.width <= 0 || evt.newRect.height <= 0)
                return;

            viewport.UnregisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
            FrameCurrentGraph();
        }

        private void FrameCurrentGraph() => viewport.Frame(workspace.Nodes);

        private void Refresh()
        {
            if (!workspace || viewport == null)
                return;

            Run(() =>
            {
                string folder = workspace.Folder;
                bool valid = SceneCatalog.IsValidFolder(folder);
                if (valid && !EditorApplication.isPlayingOrWillChangePlaymode)
                    workspace.Reconcile(folder);

                scope.SetValueWithoutNotify(valid && folder != "Assets"
                    ? AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder)
                    : null);
                scope.label = folder == "Assets" ? "Scope: Assets" : "Scene folder";
                scope.tooltip = valid ? folder : "Choose an existing folder under Assets.";
                RefreshObjects();
                if (!valid)
                    message.text = "Scene folder is missing. Choose a folder to resume synchronization.";
                else if (workspace.Nodes.Count == 0)
                    message.text = "No scenes in this folder. Create a scene to add its first node.";
                else
                    message.text = "Right-click for options. Middle drag to pan. Scroll to zoom.";
            });
        }

        private void ToggleScene(string guid)
        {
            if (!expandedScenes.Remove(guid))
                expandedScenes.Add(guid);
            else if (selectedGuid == guid)
                selectedObjectKey = null;

            RefreshObjects();
        }

        private void QueueObjectRefresh()
        {
            if (refreshQueued || expandedScenes.Count == 0)
                return;

            refreshQueued = true;
            EditorApplication.delayCall += RefreshObjects;
        }

        private void OnObjectChanges(ref ObjectChangeEventStream changes)
        {
            if (expandedScenes.Count == 0)
                return;

            for (int i = 0; i < changes.length; i++)
            {
                switch (changes.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeGameObjectStructure:
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        QueueObjectRefresh();
                        return;
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        changes.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                        if (EditorUtility.EntityIdToObject(change.instanceId) is AdventureObjectIdentity)
                        {
                            QueueObjectRefresh();
                            return;
                        }
                        break;
                }
            }
        }

        private void RefreshObjects()
        {
            EditorApplication.delayCall -= RefreshObjects;
            refreshQueued = false;
            if (!workspace || viewport == null)
                return;

            objectGroups.Clear();
            foreach (var node in workspace.Nodes)
            {
                if (node.Status != SceneStatus.Available || !expandedScenes.Contains(node.SceneGuid))
                    continue;

                var scene = SceneManager.GetSceneByPath(node.AssetPath);
                objectGroups[node.SceneGuid] = ObjectGraphNode.Build(workspace, node.SceneGuid, ObjectAuthoring.ListSceneObjects(scene));
            }

            if (FindObjectNode(selectedObjectKey) == null)
                selectedObjectKey = null;

            RenderNodes();
            DrawInspector();
        }

        private void RenderNodes() =>
            viewport.SetNodes(workspace.Nodes, selectedObjectKey ?? selectedGuid, objectGroups, ToggleScene);

        private ObjectGraphNode FindObjectNode(string key)
        {
            if (key != null)
                foreach (var nodes in objectGroups.Values)
                {
                    var match = nodes.FirstOrDefault(item => item.ViewKey == key);
                    if (match != null)
                        return match;
                }

            return null;
        }

        private void SelectNode(string key)
        {
            var node = FindObjectNode(key);
            if (node == null)
            {
                Select(key);
                return;
            }

            selectedGuid = node.SceneGuid;
            selectedObjectKey = key;
            viewport.SetSelection(key);
            DrawInspector();
            if (node.Target)
            {
                Selection.activeGameObject = node.Target;
                EditorGUIUtility.PingObject(node.Target);
            }
        }

        private void OnHierarchySelection()
        {
            if (!workspace || viewport == null)
                return;

            GameObject selected = Selection.activeGameObject;
            if (selected)
            {
                var node = FindObjectNode(selected.GetInstanceID().ToString());
                if (node != null && node.ViewKey != selectedObjectKey)
                {
                    selectedGuid = node.SceneGuid;
                    selectedObjectKey = node.ViewKey;
                    viewport.SetSelection(selectedObjectKey);
                    DrawInspector();
                    return;
                }
            }

            if (selectedObjectKey == null && selectedGuid != null)
                DrawInspector();
        }

        private void CommitNodeLayout(ICanvasNode node, Rect layout)
        {
            if (node is SceneNode sceneNode)
            {
                ChangeLayout(sceneNode, layout);
                if (objectGroups.ContainsKey(sceneNode.SceneGuid))
                    RenderNodes();
            }
            else if (node is ObjectGraphNode objectNode && objectNode.CanEditLayout && objectNode.Layout != layout)
            {
                workspace.CommitObjectLayout(objectNode.SceneGuid, objectNode.LayoutId, layout);
                RefreshObjects();
            }
        }

        private void Select(string guid)
        {
            selectedGuid = guid;
            selectedObjectKey = null;
            viewport.SetSelection(guid);
            DrawInspector();
        }

        private void DrawObjectInspector(ObjectGraphNode node)
        {
            inspector.Add(new Label(node.Title));
            inspector.Add(new Label(node.Subtitle));
            if (node.HasWarning)
                inspector.Add(new HelpBox("Use Manage Objects to resolve the missing or duplicate ID.", HelpBoxMessageType.Warning));

            if (!node.Object)
            {
                var register = new Button(() => Run(() => RegisterObject(node.Target, node.Target.scene, node.SceneGuid)))
                    { text = "Register Adventure Object" };
                register.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                inspector.Add(register);
                if (!node.CanEditLayout)
                    inspector.Add(new Label("Save the scene or register this object to arrange its node."));
            }

            var name = new TextField("Name") { value = node.Title };
            inspector.Add(name);
            var rename = new Button(() => Run(() =>
            {
                ObjectAuthoring.Rename(node.Target, name.value);
                RefreshObjects();
            })) { text = "Rename Object" };
            rename.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            inspector.Add(rename);
            var duplicate = new Button(() => Run(() => DuplicateObject(node))) { text = "Duplicate Object" };
            var delete = new Button(() => Run(() => DeleteObject(node))) { text = "Delete Object…" };
            duplicate.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            delete.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            inspector.Add(duplicate);
            inspector.Add(delete);
            inspector.Add(new Button(() => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid), node.Object)))
                { text = "Manage Objects" });
        }

        private void RegisterObject(GameObject target, Scene scene, string sceneGuid)
        {
            if (!target)
                throw new InvalidOperationException("The selected GameObject no longer exists.");

            var node = FindObjectNode(target.GetInstanceID().ToString());
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            var identity = ObjectAuthoring.Register(target, scene);
            if (node != null)
                workspace.CommitObjectLayout(sceneGuid, identity.InstanceId, node.Layout);
            Undo.CollapseUndoOperations(group);
            RefreshObjects();
            SelectNode(target.GetInstanceID().ToString());
        }

        private void DuplicateObject(ObjectGraphNode node)
        {
            var copy = ObjectAuthoring.Duplicate(node.Target);
            RefreshObjects();
            SelectNode(copy.GetInstanceID().ToString());
        }

        private void DeleteObject(ObjectGraphNode node)
        {
            if (!EditorUtility.DisplayDialog("Delete Adventure Object",
                    $"Remove {node.Title} from the scene? This operation can be undone.", "Delete Object", "Cancel"))
                return;

            ObjectAuthoring.Delete(node.Target);
            RefreshObjects();
        }

        private void DrawInspector()
        {
            inspector.Clear();
            sceneNameField = null;
            nodePositionField = null;
            var objectNode = FindObjectNode(selectedObjectKey);
            if (objectNode != null && objectNode.Target)
            {
                DrawObjectInspector(objectNode);
                return;
            }

            SceneNode node = workspace.Find(selectedGuid);
            if (node == null)
            {
                inspector.Add(new Label("Select a scene node."));
                return;
            }

            var heading = new Label(node.Title);
            heading.AddToClassList("adventure-inspector-title");
            inspector.Add(heading);

            var path = new Label(node.AssetPath);
            path.AddToClassList("adventure-path");
            inspector.Add(path);
            inspector.Add(new Label(CanvasViewport.StatusText(node.Status)));

            var name = new TextField("Name") { value = node.Title };
            sceneNameField = name;
            name.AddToClassList("adventure-inspector-action");
            var rename = new Button(() => Run(() =>
            {
                SceneAssetCommands.Rename(ResolveSelected(), name.value);
                Refresh();
            })) { text = "Rename Scene" };
            var open = new Button(() => Run(() => SceneAssetCommands.Open(ResolveSelected())))
                { text = "Open Additive" };

            bool editable = node.Status == SceneStatus.Available && SceneCatalog.IsValidFolder(workspace.Folder)
                && !EditorApplication.isPlayingOrWillChangePlaymode;
            name.SetEnabled(editable);
            rename.SetEnabled(editable);
            open.SetEnabled(editable);
            inspector.Add(name);
            inspector.Add(rename);
            inspector.Add(open);
            var objects = new Button(() => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid))))
                { text = "Objects" };
            objects.SetEnabled(node.Status == SceneStatus.Available);
            inspector.Add(objects);
            if (objectGroups.TryGetValue(node.SceneGuid, out var children))
            {
                var scene = SceneManager.GetSceneByPath(node.AssetPath);
                if (!scene.isLoaded)
                    inspector.Add(new Label("Open the scene additively to see its objects."));
                else if (children.Count == 0)
                    inspector.Add(new Label("No GameObjects in this scene."));

                GameObject current = Selection.activeGameObject;
                var register = new Button(() => Run(() =>
                {
                    RegisterObject(current, scene, node.SceneGuid);
                })) { text = "Register Selected GameObject" };
                register.SetEnabled(editable && scene.isLoaded && current && current.scene == scene
                    && !current.GetComponent<AdventureObjectIdentity>());
                inspector.Add(register);
            }

            var position = new Vector2Field("Canvas position") { value = node.Layout.position };
            nodePositionField = position;
            position.AddToClassList("adventure-inspector-action");
            inspector.Add(position);
            inspector.Add(new Button(() => Run(() => SetNodePosition(node, position.value)))
                { text = "Apply Position" });
        }

        private void PopulateContextMenu(DropdownMenu menu, ICanvasNode item, Vector2 graphPosition)
        {
            if (item is ObjectGraphNode objectNode)
            {
                menu.AppendAction("Select in Hierarchy", _ => SelectNode(objectNode.ViewKey));
                var editStatus = EditorApplication.isPlayingOrWillChangePlaymode
                    ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                menu.AppendAction("Duplicate Object", _ => Run(() => DuplicateObject(objectNode)), editStatus);
                menu.AppendAction("Delete Object…", _ => Run(() => DeleteObject(objectNode)), editStatus);
                menu.AppendAction("Manage Objects", _ => Run(() =>
                    AdventureObjectsWindow.Open(ResolveScene(objectNode.SceneGuid), objectNode.Object)));
                return;
            }

            var node = item as SceneNode;
            bool canEditScene = workspace && SceneCatalog.IsValidFolder(workspace.Folder)
                && !EditorApplication.isPlayingOrWillChangePlaymode;
            if (node == null)
            {
                menu.AppendAction("New Scene", _ => Run(() => CreateSceneAt(graphPosition)),
                    canEditScene ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                return;
            }

            Select(node.SceneGuid);
            var sceneActionStatus = canEditScene && node.Status == SceneStatus.Available
                ? DropdownMenuAction.Status.Normal
                : DropdownMenuAction.Status.Disabled;

            menu.AppendAction("Open Additive",
                _ => Run(() => SceneAssetCommands.Open(ResolveScene(node.SceneGuid))), sceneActionStatus);
            menu.AppendAction("Objects", _ => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid))),
                node.Status == SceneStatus.Available ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            menu.AppendAction(expandedScenes.Contains(node.SceneGuid) ? "Collapse Scene" : "Expand Scene",
                _ => Run(() => ToggleScene(node.SceneGuid)),
                node.Status == SceneStatus.Available ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            menu.AppendAction("Rename...", _ =>
            {
                Select(node.SceneGuid);
                sceneNameField?.schedule.Execute(() => sceneNameField?.Focus());
            }, sceneActionStatus);
            menu.AppendSeparator();
            menu.AppendAction("Position/Edit X and Y...", _ =>
            {
                Select(node.SceneGuid);
                var x = nodePositionField?.Q<FloatField>();
                x?.schedule.Execute(x.Focus);
            });
            menu.AppendAction("Position/Snap to Grid", _ => Run(() =>
            {
                Vector2 current = node.Layout.position;
                float step = CanvasViewport.GridSpacing;
                SetNodePosition(node, new Vector2(Mathf.Round(current.x / step), Mathf.Round(current.y / step)) * step);
            }));
            menu.AppendSeparator();
            menu.AppendAction("Delete Scene...", _ => Run(() => DeleteScene(node.SceneGuid)), sceneActionStatus);
        }

        private void SetNodePosition(SceneNode node, Vector2 position)
        {
            if (!float.IsFinite(position.x) || !float.IsFinite(position.y))
                throw new InvalidOperationException("Enter finite X and Y coordinates.");

            Rect layout = node.Layout;
            layout.position = position;
            ChangeLayout(node, layout);
            RenderNodes();
        }

        private void ChangeLayout(SceneNode node, Rect layout)
        {
            workspace.CommitLayout(node, layout);
            if (selectedGuid == node.SceneGuid)
                nodePositionField?.SetValueWithoutNotify(layout.position);
        }

        private void CreateSceneAt(Vector2 graphPosition)
        {
            string folder = workspace.Folder;
            selectedGuid = SceneAssetCommands.CreateNumbered(folder);
            workspace.Reconcile(folder, selectedGuid, graphPosition);
            Refresh();
        }

        private void DeleteScene(string guid)
        {
            SceneInfo scene = ResolveScene(guid);
            if (!EditorUtility.DisplayDialog("Delete Scene",
                    $"Move this scene asset to the trash?\n\n{scene.Path}",
                    "Move to Trash", "Cancel") || !SceneAssetCommands.MoveToTrash(scene))
            {
                return;
            }

            workspace.ForgetDeletedScene(guid);
            if (selectedGuid == guid)
                selectedGuid = null;
            Refresh();
        }

        private void ChangeScope(UnityEngine.Object folder)
        {
            Run(() =>
            {
                string path = folder ? AssetDatabase.GetAssetPath(folder) : "Assets";
                if (!SceneCatalog.IsValidFolder(path) || EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    Refresh();
                    throw new InvalidOperationException("Choose a folder under Assets in Edit Mode.");
                }

                if (path == workspace.Folder)
                    return;

                Undo.RecordObject(workspace, "Change Adventure Scene Folder");
                workspace.SetFolder(path);
                workspace.Save();
                Refresh();
            });
        }

        private void CreateScene()
        {
            Run(() =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                    throw new InvalidOperationException("Scene authoring is available in Edit Mode.");

                string folder = workspace.Folder;
                if (!SceneCatalog.IsValidFolder(folder))
                    throw new InvalidOperationException("Choose a scene folder first.");

                string path = EditorUtility.SaveFilePanelInProject(
                    "Create Adventure Scene", "New Scene", "unity", "Choose a location within the scene folder.", folder);
                if (string.IsNullOrEmpty(path))
                    return;

                if (!path.StartsWith(folder + "/", StringComparison.Ordinal))
                    throw new InvalidOperationException("Save the scene inside the selected scene folder.");

                selectedGuid = SceneAssetCommands.Create(
                    System.IO.Path.GetDirectoryName(path).Replace('\\', '/'),
                    System.IO.Path.GetFileNameWithoutExtension(path));
                Refresh();
                viewport.Frame(workspace.Nodes);
            });
        }

        private SceneInfo ResolveSelected() => ResolveScene(selectedGuid);

        private SceneInfo ResolveScene(string guid)
        {
            SceneInfo selected = SceneCatalog.Resolve(guid, workspace.Folder);
            if (selected.Status != SceneStatus.Available)
                throw new InvalidOperationException("The selected scene is no longer available in this folder.");

            return selected;
        }

        private void OnUndoRedo()
        {
            if (workspace)
                AssetDatabase.SaveAssetIfDirty(workspace);

            Refresh();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            Refresh();
        }

        private void OnSceneOpened(Scene _, OpenSceneMode mode) => QueueObjectRefresh();
        private void OnSceneClosed(Scene _) => QueueObjectRefresh();

        private void Run(Action operation)
        {
            try
            {
                operation();
            }
            catch (Exception error)
            {
                message.text = error.Message;
                if (error is not InvalidOperationException)
                    Debug.LogException(error);
            }
        }
    }
}
