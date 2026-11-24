using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class AdventureCanvasWindow : EditorWindow
    {
        private const string StylePath = "Packages/com.da2.adventure-framework/Editor/Canvas/AdventureCanvas.uss";

        [SerializeField] private string selectedGuid;
        private CanvasWorkspace workspace;
        private CanvasViewport viewport;
        private ObjectField scope;
        private VisualElement inspector;
        private Label message;
        private Label zoomLabel;
        private TextField sceneNameField;
        private Vector2Field nodePositionField;

        [MenuItem("Window/Adventure Framework/Adventure Canvas")]
        private static void Open()
        {
            var window = GetWindow<AdventureCanvasWindow>("Adventure Canvas");
            window.minSize = new Vector2(570, 320);
        }

        private void OnEnable()
        {
            SceneAssetChanges.Changed += Refresh;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private void OnDisable()
        {
            SceneAssetChanges.Changed -= Refresh;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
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
            toolbar.Add(new ToolbarButton(() => viewport.Frame(workspace.Nodes)) { text = "Frame All" });
            zoomLabel = new Label("100%");
            zoomLabel.AddToClassList("adventure-zoom");
            toolbar.Add(zoomLabel);
            root.Add(toolbar);

            var body = new VisualElement();
            body.AddToClassList("adventure-body");
            viewport = new CanvasViewport();
            viewport.SelectionChanged += Select;
            viewport.LayoutCommitted += (node, layout) => Run(() => ChangeLayout(node, layout));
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
                workspace = CanvasWorkspace.LoadOrCreate();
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
            viewport.Frame(workspace.Nodes);
        }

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
                viewport.SetNodes(workspace.Nodes, selectedGuid);
                DrawInspector();
                if (!valid)
                    message.text = "Scene folder is missing. Choose a folder to resume synchronization.";
                else if (workspace.Nodes.Count == 0)
                    message.text = "No scenes in this folder. Create a scene to add its first node.";
                else
                    message.text = "Right-click for options. Middle drag to pan. Scroll to zoom.";
            });
        }

        private void Select(string guid)
        {
            selectedGuid = guid;
            viewport.SetSelection(guid);
            DrawInspector();
        }

        private void DrawInspector()
        {
            inspector.Clear();
            sceneNameField = null;
            nodePositionField = null;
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

            var position = new Vector2Field("Canvas position") { value = node.Layout.position };
            nodePositionField = position;
            position.AddToClassList("adventure-inspector-action");
            inspector.Add(position);
            inspector.Add(new Button(() => Run(() => SetNodePosition(node, position.value)))
                { text = "Apply Position" });
        }

        private void PopulateContextMenu(DropdownMenu menu, SceneNode node, Vector2 graphPosition)
        {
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
            viewport.SetNodes(workspace.Nodes, selectedGuid);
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
