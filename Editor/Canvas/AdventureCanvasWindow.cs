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
    internal sealed partial class AdventureCanvasWindow : EditorWindow
    {
        private const string StylePath = "Packages/com.da2.adventure-framework/Editor/Canvas/AdventureCanvas.uss";

        [SerializeField] private string selectedGuid;
        [SerializeField] private List<string> expandedScenes = new();
        private readonly Dictionary<string, IReadOnlyList<ObjectGraphNode>> objectGroups = new();
        private readonly ObjectCatalog objectCatalog = new();
        private string selectedObjectKey;
        private bool refreshQueued;
        private bool sceneRefreshPending;
        private bool undoSavePending;
        private int operationDepth;
        private AdventureDiagnostic sceneCommandDiagnostic;
        private bool subscribed;
        private ISceneCatalog catalog;
        private string selectedEdgeId;
        private HashSet<string> proxyEdgeIds;
        private string linkSourceId;
        private GameplayLinks.Link[] gameplayLinks = Array.Empty<GameplayLinks.Link>();
        private GameplayPort? activeRulePort;
        private AdventureDiagnostic portDiagnostic;
        private ToolbarMenu hiddenMenu;
        private ToolbarSearchField search;
        private string viewKey;
        [SerializeField] private CanvasWorkspace workspace;
        private CanvasViewport viewport;
        private ObjectField scope;
        private VisualElement inspector;
        private Label message;
        private Label zoomLabel;
        private TextField sceneNameField;
        private Vector2Field nodePositionField;

        private bool binding;
        internal static event Action WorkspaceOpened;

        [MenuItem("Window/Adventure Framework/Adventure Canvas")]
        private static void Open()
        {
            var target = CanvasPreferences.ResolveRecent();
            if (!target)
            {
                GameSetupWindow.Open();
                return;
            }
            var result = OpenFor(target);
            if (result.Status != CommandStatus.Success)
                EditorUtility.DisplayDialog("Adventure Canvas", result.Diagnostic.Message, "OK");
        }

        internal static CommandResult<CanvasWorkspace> OpenFor(CanvasWorkspace target)
        {
            var path = AssetDatabase.GetAssetPath(target);
            CommandResult<CanvasWorkspace> Error(CommandStatus status, string reason) =>
                new(status, step: "Open workspace", diagnostic: new AdventureDiagnostic("CANVAS_OPEN_FAILED",
                    AdventureSeverity.Error, reason, target && target.Game ? target.Game.GameId : default,
                    "CanvasWorkspace", target ? target.WorkspaceId : null, path));

            if (!target || !AssetDatabase.Contains(target) || EditorApplication.isPlayingOrWillChangePlaymode ||
                EditorApplication.isUpdating || EditorApplication.isCompiling)
                return Error(CommandStatus.Rejected, "Select a saved workspace in Edit Mode after import and compilation.");

            var window = GetWindow<AdventureCanvasWindow>(false, "Adventure Canvas", false);
            if (window.binding || window.operationDepth != 0 || window.viewport?.IsGesturing == true)
                return Error(CommandStatus.Rejected, "Finish the current Canvas operation before opening a game.");

            window.minSize = new Vector2(570, 320);
            window.binding = true;
            try
            {
                if (window.workspace != target || window.viewport == null)
                    window.Bind(target, SceneCatalog.Reader);
                else
                    target.CheckSchema();
            }
            catch (Exception error)
            {
                return Error(CommandStatus.Failed, error.Message);
            }
            finally { window.binding = false; }

            CanvasPreferences.RecordOpen(target);
            WorkspaceOpened?.Invoke();
            window.Focus();
            return new(CommandStatus.Success, target);
        }

        internal void Bind(CanvasWorkspace target, ISceneCatalog source)
        {
            target.CheckSchema();
            SaveUndoChanges();
            undoSavePending = false;
            var previous = (workspace, catalog, selectedGuid, selectedObjectKey, selectedEdgeId, proxyEdgeIds,
                linkSourceId, activeRulePort, portDiagnostic, sceneCommandDiagnostic);
            workspace = target;
            catalog = source;
            selectedGuid = null;
            selectedObjectKey = null;
            selectedEdgeId = null;
            proxyEdgeIds = null;
            linkSourceId = null;
            activeRulePort = null;
            portDiagnostic = null;
            expandedScenes.Clear();
            sceneCommandDiagnostic = null;
            try
            {
                RebuildWorkspace();
            }
            catch (Exception error)
            {
                (workspace, catalog, selectedGuid, selectedObjectKey, selectedEdgeId, proxyEdgeIds,
                    linkSourceId, activeRulePort, portDiagnostic, sceneCommandDiagnostic) = previous;
                try { RebuildWorkspace(); }
                catch (Exception restore)
                {
                    throw new InvalidOperationException(
                        $"{error.Message} Could not restore the previous Canvas. {restore.Message}", restore);
                }
                throw;
            }
        }

        private void RebuildWorkspace()
        {
            ResetSceneDetails();
            ResetUsages();
            ResetLinkFilters();
            ResetSearch();
            objectCatalog.Clear();
            objectGroups.Clear();
            gameplayLinks = Array.Empty<GameplayLinks.Link>();
            CreateGUI();
        }

        private void Subscribe()
        {
            if (subscribed)
                return;
            subscribed = true;
            EditorBuildSettings.sceneListChanged += RefreshBuildDetails;
            EditorApplication.update += TickSearch;
            SceneAssetChanges.Changed += SceneSourceChanged;
            ObjectAuthoring.Changed += QueueObjectSceneRefresh;
            Undo.undoRedoPerformed += OnUndoRedo;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.hierarchyChanged += QueueObjectRefresh;
            Selection.selectionChanged += OnHierarchySelection;
            ObjectChangeEvents.changesPublished += OnObjectChanges;
            EditorApplication.projectChanged += OnProjectChanged;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            EditorSceneManager.sceneDirtied += OnSceneClosed;
            EditorSceneManager.sceneSaved += OnSceneClosed;
            if (workspace)
                QueueSceneRefresh();
        }

        private void OnProjectChanged()
        {
            Usages.Invalidate();
            viewport?.ClearThumbnails();
            QueueObjectRefresh();
        }

        private void OnDisable()
        {
            ResetSceneDetails();
            ResetUsages();
            ResetLinkFilters();
            ResetSearch();
            viewport?.LoseFocus();
            viewport?.ClearThumbnails();
            Unsubscribe();
            SaveUndoChanges();
        }

        private void Unsubscribe()
        {
            if (!subscribed)
                return;
            subscribed = false;
            EditorBuildSettings.sceneListChanged -= RefreshBuildDetails;
            EditorApplication.update -= TickSearch;
            SceneAssetChanges.Changed -= SceneSourceChanged;
            ObjectAuthoring.Changed -= QueueObjectSceneRefresh;
            Undo.undoRedoPerformed -= OnUndoRedo;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.hierarchyChanged -= QueueObjectRefresh;
            Selection.selectionChanged -= OnHierarchySelection;
            ObjectChangeEvents.changesPublished -= OnObjectChanges;
            EditorApplication.projectChanged -= OnProjectChanged;
            EditorApplication.delayCall -= ProcessRefresh;
            refreshQueued = false;
            sceneRefreshPending = false;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            EditorSceneManager.sceneDirtied -= OnSceneClosed;
            EditorSceneManager.sceneSaved -= OnSceneClosed;
        }

        private void OnLostFocus()
        {
            viewport?.LoseFocus();
        }

        private CanvasPreferences.Options options = new();
        private void ApplyOptions()
        {
            viewport.ShowMap = options.minimap;
            viewport.ShowThumbnails = options.thumbnails;
        }

        private void SaveOptions()
        {
            CanvasPreferences.SaveOptions(workspace.WorkspaceId, options);
            ApplyOptions();
        }

        internal void VisitView(Vector2 pan, float zoom)
        {
            if (viewport.IsGesturing || !float.IsFinite(pan.x) || !float.IsFinite(pan.y)) return;
            var previous = Capture();
            viewport.SetView(pan, zoom);
            if (previous.Pan == viewport.GraphToView(Vector2.zero) && previous.Scale == viewport.Scale) return;
            pendingNavigation = null;
            Push(previous);
            SaveView(pan, viewport.Scale);
        }

        private void DrawBookmarks()
        {
            inspector.Clear();
            inspector.Add(new Label("Bookmarks"));
            var name = new TextField("Name");
            inspector.Add(name);
            inspector.Add(new Button(() => Run(() =>
            {
                options.Put(name.value, viewport.GraphToView(Vector2.zero), viewport.Scale);
                SaveOptions();
                DrawBookmarks();
            })) { text = "Add current view" });
            foreach (var entry in options.bookmarks)
            {
                var field = new TextField { value = entry.name };
                inspector.Add(field);
                inspector.Add(new Button(() =>
                {
                    VisitView(entry.pan, entry.zoom);
                    DrawInspector();
                }) { text = "Go to " + entry.name });
                inspector.Add(new Button(() => Run(() =>
                {
                    options.Put(field.value, entry.pan, entry.zoom, entry);
                    SaveOptions();
                    DrawBookmarks();
                })) { text = "Rename" });
                inspector.Add(new Button(() =>
                {
                    options.bookmarks.Remove(entry);
                    SaveOptions();
                    DrawBookmarks();
                }) { text = "Delete" });
            }
            inspector.Add(new Button(DrawInspector) { text = "Close" });
        }

        private ToolbarToggle snap;
        internal bool BusyFor(CanvasWorkspace target) => workspace == target && viewport?.IsGesturing == true;

        internal void ResetViewFor(CanvasWorkspace target)
        {
            if (workspace != target || viewport == null) return;
            snap.SetValueWithoutNotify(false);
            viewport.Snap = false;
            options = new();
            ApplyOptions();
            DrawInspector();
            viewport.UnregisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
            if (viewport.layout.width > 0 && viewport.layout.height > 0)
                FrameInitialView();
            else
                viewport.RegisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
        }

        public void CreateGUI()
        {
            VisualElement root = rootVisualElement;
            viewport?.CancelGesture();
            string previousQuery = search?.value ?? "";
            root.Clear();
            catalog ??= SceneCatalog.Reader;
            viewKey = CanvasPreferences.ViewKey(workspace);
            root.AddToClassList("adventure-window");
            var styles = AssetDatabase.LoadAssetAtPath<StyleSheet>(StylePath);
            if (styles && !root.styleSheets.Contains(styles))
                root.styleSheets.Add(styles);

            var toolbar = new Toolbar();
            toolbar.Add(new ToolbarButton(CreateScene) { text = "New Scene" });
            toolbar.Add(new ToolbarButton(Refresh) { text = "Refresh" });
            toolbar.Add(new ToolbarButton(FrameCurrentGraph) { text = "Frame All" });
            toolbar.Add(backButton = new ToolbarButton(Back) { text = "Back" });
            var view = new ToolbarMenu { text = "View" };
            view.menu.AppendAction("Minimap", _ =>
            {
                options.minimap = !options.minimap;
                SaveOptions();
            }, _ => options.minimap ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            view.menu.AppendAction("Bookmarks", _ => DrawBookmarks());
            view.menu.AppendAction("Show Thumbnails", _ =>
            {
                options.thumbnails = !options.thumbnails;
                SaveOptions();
            }, _ => options.thumbnails ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            toolbar.Add(view);
            toolbar.Add(frameButton = new ToolbarButton(FrameSelection) { text = "Frame Selection" });
            zoomLabel = new Label("100%");
            zoomLabel.AddToClassList("adventure-zoom");
            toolbar.Add(zoomLabel);
            toolbar.Add(new ToolbarButton(() => CanvasPreferences.Reset(() => workspace))
                { text = "Reset Local Preferences" });
            snap = new ToolbarToggle { text = "Snap", value = viewKey != null && EditorPrefs.GetBool(viewKey + ".Snap") };
            snap.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != snap || snap.panel == null) return;
                viewport.Snap = evt.newValue;
                if (viewKey != null)
                    EditorPrefs.SetBool(viewKey + ".Snap", evt.newValue);
            });
            toolbar.Add(snap);
            hiddenMenu = new ToolbarMenu { text = "Hidden" };
            toolbar.Add(hiddenMenu);
            toolbar.Add(new ToolbarButton(() => ShowUsages(new ReferenceKey(default, usageKind, usageId, usageOwner)))
                { text = "Find Usages", name = "find-usages" });
            toolbar.Add(new ToolbarButton(ShowEdges) { text = "Edges" });
            search = new ToolbarSearchField { name = "canvas-search" };
            search.SetValueWithoutNotify(previousQuery);
            search.style.minWidth = 110;
            search.RegisterValueChangedCallback(_ => ChangeSearch());
            toolbar.Add(search);
            scopeMenu = new ToolbarMenu { text = whole ? "Whole Workspace" : "Current Canvas" };
            scopeMenu.menu.AppendAction("Current Canvas", _ => ChangeScopeMode(false));
            scopeMenu.menu.AppendAction("Whole Workspace", _ => ChangeScopeMode(true));
            toolbar.Add(scopeMenu);
            var filterBar = FilterBar();
            filterButton = new ToolbarToggle { text = "Filters (0)", focusable = true };
            filterBar.style.display = DisplayStyle.None;
            filterButton.RegisterValueChangedCallback(e =>
                filterBar.style.display = e.newValue ? DisplayStyle.Flex : DisplayStyle.None);
            toolbar.Add(filterButton);
            toolbar.Add(new ToolbarButton(ValidatePreview) { text = "Validate" });
            AddOverflow(toolbar);
            var controls = new VisualElement { name = "canvas-controls" };
            controls.style.flexShrink = 0;
            controls.Add(toolbar);
            controls.Add(filterBar);
            controls.Add(filterCount);
            root.Add(controls);

            var body = new VisualElement();
            body.AddToClassList("adventure-body");
            viewport = new CanvasViewport();
            viewport.ViewRequested += VisitView;
            viewport.LockedSkipped += count => message.text = $"{count} locked skipped";
            viewport.IndicatorClicked += (key, indicator) => OpenIndicator(key, indicator, true);
            viewport.Snap = snap.value;
            viewport.RegisterCallback<AttachToPanelEvent>(_ => Subscribe());
            viewport.RegisterCallback<DetachFromPanelEvent>(_ => Unsubscribe());
            viewport.SelectionChanged += key => SelectNode(key, false);
            viewport.NodeActivated += key =>
            {
                if (detail != null && (key == detail.Key || key == detail.Guid)) return;
                if (workspace && workspace.Find(key)?.Status == SceneStatus.Available)
                    Run(() => ShowSceneResult(SceneAssetCommands.OpenAdditive(ResolveScene(key).UnityGuid)));
            };
            viewport.EdgeSelected += edge =>
            {
                proxyEdgeIds = null;
                OpenEdge(edge);
            };
            viewport.ProxySelected += choices =>
            {
                proxyEdgeIds = choices.Select(edge => edge.EdgeId).ToHashSet(StringComparer.Ordinal);
                if (choices.Count == 1) OpenEdge(choices[0].EdgeId); else SelectEdge(null);
            };
            viewport.LayoutCommitted += changes => Run(() =>
            {
                workspace.CommitLayouts(changes);
                RefreshObjects();
            });
            var current = viewport;
            viewport.ViewCommitted += (pan, zoom) =>
            {
                if (current == viewport) SaveView(pan, zoom);
            };
            viewport.ZoomChanged += zoom =>
            {
                if (current == viewport) zoomLabel.text = $"{zoom:P0}";
            };
            viewport.ContextMenuRequested += (menu, node, point) =>
            {
                if (node is not TemporaryCard) PopulateContextMenu(menu, node, point);
            };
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
            SetupNodeEditor(sidebar);

            // Local to this view. Leave filter visibility, selection and saved layout untouched.
            void Present(bool enabled)
            {
                EndNodeEdit(true);
                presenting = enabled;
                controls.style.display = sidebar.style.display = enabled ? DisplayStyle.None : DisplayStyle.Flex;
                current.Focus();
            }
            view.menu.AppendAction("Presentation Mode (Esc to exit)", _ => Present(true));
            current.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (!presenting || current.IsGesturing ||
                    evt.keyCode != KeyCode.Escape) return;
                Present(false);
                evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            current.ContextMenuRequested += (menu, _, _) =>
            {
                if (!presenting) return;
                menu.AppendSeparator();
                menu.AppendAction("Frame All", _ => FrameCurrentGraph());
                menu.AppendAction("Exit Presentation Mode", _ => Present(false));
            };
            root.Add(body);

            Run(() =>
            {
                if (workspace && !EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    workspace.Upgrade(expandedScenes);
                    options = CanvasPreferences.ReadOptions(workspace.WorkspaceId);
                    ApplyOptions();
                    expandedScenes.Clear();
                }
                if (workspace)
                    Refresh();
                else
                    DrawInspector();
                if (!RestoreView())
                    viewport.RegisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
            });

            toolbar.SetEnabled(workspace);
            scope.SetEnabled(workspace);
        }

        private bool RestoreView()
        {
            if (viewKey == null || !EditorPrefs.HasKey(viewKey + ".Zoom"))
                return false;
            viewport.SetView(new Vector2(EditorPrefs.GetFloat(viewKey + ".X"), EditorPrefs.GetFloat(viewKey + ".Y")),
                EditorPrefs.GetFloat(viewKey + ".Zoom", 1f));
            return true;
        }

        private void SaveView(Vector2 pan, float zoom)
        {
            if (viewKey == null)
                return;
            EditorPrefs.SetFloat(viewKey + ".X", pan.x);
            EditorPrefs.SetFloat(viewKey + ".Y", pan.y);
            EditorPrefs.SetFloat(viewKey + ".Zoom", zoom);
        }

        private void FrameOnFirstLayout(GeometryChangedEvent evt)
        {
            if (evt.target != viewport || evt.newRect.width <= 0 || evt.newRect.height <= 0)
                return;

            viewport.UnregisterCallback<GeometryChangedEvent>(FrameOnFirstLayout);
            FrameInitialView();
        }

        private void FrameInitialView()
        {
            var keyBeforeFrame = viewKey;
            try
            {
                viewKey = null;
                viewport.SetView(Vector2.zero, 1f);
                FrameCurrentGraph();
            }
            finally
            {
                viewKey = keyBeforeFrame;
            }
        }

        private void FrameCurrentGraph()
        {
            if (workspace)
                viewport.Frame(workspace.Nodes);
        }

        private void Refresh()
        {
            viewport?.ClearThumbnails();
            InvalidateSearch(null);
            objectCatalog.Invalidate();
            RefreshProjection();
        }

        private void RefreshProjection(string placedGuid = null, Vector2 placement = default)
        {
            if (!workspace || viewport == null)
                return;

            Run(() =>
            {
                string folder = workspace.Folder;
                bool valid = SceneCatalog.IsValidFolder(folder);
                EditorApplication.delayCall -= ProcessRefresh;
                refreshQueued = false;
                sceneRefreshPending = false;

                if (!EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    workspace.Reconcile(catalog, folder, placedGuid, placement);
                    SaveUndoChanges();
                }

                scope.SetValueWithoutNotify(valid && folder != "Assets"
                    ? AssetDatabase.LoadAssetAtPath<DefaultAsset>(folder)
                    : null);
                scope.label = folder == "Assets" ? "Scope: Assets" : "Scene folder";
                scope.tooltip = valid ? folder : "Choose an existing folder under Assets.";
                RefreshObjects();
                if (sceneCommandDiagnostic != null)
                    message.text = sceneCommandDiagnostic.Message;
                else if (!valid)
                    message.text = "Scene folder is missing. Choose a folder to resume synchronization.";
                else if (!workspace.Nodes.Any(node => !workspace.IsHidden(node.SceneGuid)))
                    message.text = "No visible scene nodes. Create a scene or use Hidden to show one.";
                else
                    message.text = "Middle drag or Space + drag to pan. Shift-click to extend selection.";
            });
        }

        private void ToggleScene(string guid)
        {
            var node = workspace.Find(guid);
            if (node == null || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            workspace.SetCollapsed(node, !node.Collapsed);
            if (node.Collapsed && selectedGuid == guid)
                selectedObjectKey = null;

            RefreshObjects();
        }

        private void QueueObjectRefresh()
        {
            InvalidateSearch(null);
            objectCatalog.Invalidate();
            QueueRefresh();
        }

        private void SceneSourceChanged()
        {
            MarkOutdated();
            QueueSceneRefresh();
        }

        private void QueueSceneRefresh()
        {
            sceneRefreshPending = true;
            QueueRefresh();
        }

        private void QueueRefresh()
        {
            if (refreshQueued)
                return;

            refreshQueued = true;
            EditorApplication.delayCall += ProcessRefresh;
        }

        private void ProcessRefresh()
        {
            refreshQueued = false;
            if (operationDepth > 0 || viewport?.IsGesturing == true)
            {
                QueueRefresh();
                return;
            }

            cachedDetails = null;
            if (sceneRefreshPending)
                Refresh();
            else
                RefreshObjects();
        }

        private void OnObjectChanges(ref ObjectChangeEventStream changes)
        {
            for (int i = 0; i < changes.length; i++)
            {
                switch (changes.GetEventType(i))
                {
                    case ObjectChangeKind.ChangeAssetObjectProperties:
                        changes.GetChangeAssetObjectPropertiesEvent(i, out var assetChange);
                        var asset = EditorUtility.EntityIdToObject(assetChange.instanceId);
                        if (asset && asset == detailsProfile) RefreshBuildDetails();
                        if (asset is GameConfig or ContentConfig or ObjectRuleSet or AudioLibrary or StateDefinitionsAsset or DialogueDefinition or ContentMigration)
                        {
                            MarkOutdated();
                            QueueObjectRefresh();
                        }
                        break;
                    case ObjectChangeKind.CreateGameObjectHierarchy:
                    case ObjectChangeKind.DestroyGameObjectHierarchy:
                    case ObjectChangeKind.ChangeGameObjectParent:
                    case ObjectChangeKind.UpdatePrefabInstances:
                    case ObjectChangeKind.ChangeGameObjectStructure:
                    case ObjectChangeKind.ChangeGameObjectStructureHierarchy:
                        MarkOutdated();
                        QueueObjectRefresh();
                        return;
                    case ObjectChangeKind.ChangeGameObjectOrComponentProperties:
                        changes.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                        if (EditorUtility.EntityIdToObject(change.instanceId) is GameObject item)
                        {
                            MarkOutdated();
                            QueueObjectSceneRefresh(item.scene);
                        }
                        else if (EditorUtility.EntityIdToObject(change.instanceId) is Component identity)
                        {
                            MarkOutdated();
                            QueueObjectSceneRefresh(identity.gameObject.scene);
                        }
                        break;
                }
            }
        }

        private void RefreshObjects()
        {
            if (!workspace || viewport == null)
                return;

            objectGroups.Clear();
            foreach (var pair in objectCatalog.Project(workspace))
                objectGroups.Add(pair.Key, pair.Value);

            if (detail == null)
            {
                var selected = FindObjectNode(selectedObjectKey);
                if (selected == null) selectedObjectKey = null;
                else selectedGuid = selected.SceneGuid;
            }

            ReadVisible();
            RenderNodes();
            DrawInspector();
        }

        private struct Filters
        {
            internal bool Registered, Rules, Errors;
            internal string Prefab;
            internal bool Active => Registered || Rules || Errors || !string.IsNullOrEmpty(Prefab);
            internal bool Matches(CanvasResult row)
            {
                if (row.IsScene && (Rules || Prefab != null)) return false;
                return (!Registered || row.ValidRegistration) && (!Rules || row.Rules.Count > 0) &&
                    (Prefab == null || Prefab == row.PrefabGuid) && (!Errors || row.DirectErrors.Count > 0);
            }
        }

        private Filters filters;
        private ToolbarToggle filterButton, registeredFilter, rulesFilter, errorsFilter;
        private ObjectField prefabFilter;
        private Label filterCount;
        private readonly HashSet<string> filteredScenes = new();
        private readonly HashSet<CanvasResult> matches = new();
        private string[] retainedSelection;

        private Toolbar FilterBar()
        {
            var bar = new Toolbar();
            ToolbarToggle Toggle(string id, string text)
            {
                var toggle = new ToolbarToggle { name = "filter-" + id, text = text };
                toggle.RegisterValueChangedCallback(_ => ChangeFilters());
                bar.Add(toggle);
                return toggle;
            }
            registeredFilter = Toggle("registered", "Registered");
            rulesFilter = Toggle("rules", "Has rules");
            errorsFilter = Toggle("errors", "Errors");
            prefabFilter = new ObjectField { name = "filter-prefab", objectType = typeof(GameObject),
                allowSceneObjects = false, tooltip = "Nearest source prefab", style = { width = 140 } };
            prefabFilter.RegisterValueChangedCallback(_ => ChangeFilters());
            bar.Add(new Label("Prefab"));
            bar.Add(prefabFilter);
            bar.Add(new ToolbarButton(ClearFilters) { text = "Clear Filters" });
            filterCount = new Label { name = "filter-count" };
            bar.style.flexWrap = Wrap.Wrap;
            bar.style.height = StyleKeyword.Auto;
            bar.SetEnabled(workspace);
            return bar;
        }

        private void ChangeFilters()
        {
            if (viewport.IsGesturing) { SyncFilters(); return; }
            var next = new Filters { Registered = registeredFilter.value, Rules = rulesFilter.value,
                Errors = errorsFilter.value && Report != null && !Outdated,
                Prefab = prefabFilter.value ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefabFilter.value)) : null };
            SetFilters(next);
        }

        internal void ClearFilters() => SetFilters(default);

        private void SetFilters(Filters next)
        {
            if (!workspace || viewport.IsGesturing) return;
            ClearDetail();
            if (next.Active && retainedSelection == null) retainedSelection = viewport.Selection.ToArray();
            filters = next;
            page = 0;
            RenderNodes();
            DrawInspector();
        }

        private void SyncFilters()
        {
            bool canFilter = Report != null && !Outdated && workspace && workspace.Game;
            if (!canFilter) filters.Errors = false;
            int count = (filters.Registered ? 1 : 0) + (filters.Rules ? 1 : 0) + (filters.Errors ? 1 : 0) +
                (filters.Prefab == null ? 0 : 1);
            filterButton.text = $"Filters ({count})";
            filterCount.style.display = filters.Active ? DisplayStyle.Flex : DisplayStyle.None;
            registeredFilter.SetValueWithoutNotify(filters.Registered);
            rulesFilter.SetValueWithoutNotify(filters.Rules);
            errorsFilter.SetValueWithoutNotify(filters.Errors);
            errorsFilter.SetEnabled(canFilter);
            errorsFilter.tooltip = canFilter ? "Current validation errors" : "Validate again to filter errors";
            prefabFilter.SetValueWithoutNotify(filters.Prefab == null ? null :
                AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(filters.Prefab)));
        }

        private bool Included(string key) => !filters.Active ||
            summaries.TryGetValue(key, out var row) && (row.IsScene ? filteredScenes.Contains(row.Guid) : matches.Contains(row));

        private void ProjectFilters()
        {
            SyncFilters();
            matches.Clear();
            filteredScenes.Clear();
            int unknown = 0;
            var scopeIds = workspace.Nodes.Where(n => !workspace.IsHidden(n.SceneGuid)).Select(n => n.SceneGuid).ToHashSet();
            if (filters.Active)
                foreach (var row in allRows)
                {
                    if (!scopeIds.Contains(row.Guid)) continue;
                    if (row.Unread)
                    {
                        if (!row.IsScene) continue;
                        unknown++;
                    }
                    if (!filters.Matches(row)) continue;
                    matches.Add(row);
                    filteredScenes.Add(row.Guid);
                }
            filterCount.text = !filters.Active ? "" : (matches.Count == 0 ? "No matches" :
                $"{matches.Count} match{(matches.Count == 1 ? "" : "es")}") + (unknown > 0 ? $" · {unknown} unread scenes" : "");
            visibleRows.Clear();
            foreach (var scene in workspace.Nodes.Where(n => scopeIds.Contains(n.SceneGuid) && Included(n.SceneGuid)))
            {
                visibleRows.Add(summaries[scene.SceneGuid]);
                if (objectGroups.TryGetValue(scene.SceneGuid, out var nodes))
                    foreach (var node in nodes)
                        if (Included(node.ViewKey) && summaries.TryGetValue(node.ViewKey, out var row)) visibleRows.Add(row);
            }
        }

        private void RenderNodes()
        {
            ProjectFilters();
            TemporaryCards(out var temporary, out var childCard);
            var visible = workspace.Nodes.Where(node => !workspace.IsHidden(node.SceneGuid) &&
                Included(node.SceneGuid) && node.SceneGuid != temporary?.ViewKey).ToArray();
            var groups = objectGroups.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<ICanvasNode>)pair.Value);
            var closed = visible.Where(node => node.Collapsed && node.Status == SceneStatus.Available)
                .ToDictionary(node => node.SceneGuid, node => node.NodeId);
            var proxies = workspace.ObjectLayouts.Where(child => closed.ContainsKey(child.SceneGuid))
                .GroupBy(child => child.NodeId)
                .ToDictionary(group => group.Key, group => closed[group.First().SceneGuid]);
            var knownObjects = objectCatalog.KnownNodes.Where(node => workspace.Find(node.SceneGuid) != null).ToArray();
            foreach (var node in knownObjects)
                if (!string.IsNullOrEmpty(node.NodeId) && closed.TryGetValue(node.SceneGuid, out string parent))
                    proxies.TryAdd(node.NodeId, parent);
            if (filters.Active)
            {
                var valid = matches.Where(r => !r.IsScene && r.NodeId != null).Select(r => r.NodeId).ToHashSet();
                foreach (string key in proxies.Keys.Where(id => !valid.Contains(id)).ToArray()) proxies.Remove(key);
            }
            gameplayLinks = GameplayLinks.Merge(knownObjects, workspace, Usages);
            if (!Outdated && Report != null)
                foreach (var link in gameplayLinks)
                {
                    var loc = link.Row.Location;
                    var issue = Report.Diagnostics.FirstOrDefault(d => d.SubjectKind == "Rule" &&
                        d.SubjectId == loc.RuleId && d.SourceLocator == link.Row.Context.AssetPath &&
                        d.Severity == AdventureSeverity.Error && d.Message.Contains(" " + loc.MemberId + " "));
                    link.Problem ??= issue?.Message;
                }
            if (!filters.Active)
                foreach (var row in Usages.Rows)
                    if (row.Role == UsageRole.Definition && row.Key.Kind == ReferenceKind.Object &&
                        !string.IsNullOrEmpty(row.Raw) && closed.TryGetValue(row.Context.SceneGuid, out var parent))
                        proxies.TryAdd(workspace.FindObjectLayout(row.Context.SceneGuid, row.Raw)?.NodeId ??
                            CanvasWorkspace.ObjectNodeId("", row.Raw), parent);
            edgeInfo.Clear();
            foreach (var link in gameplayLinks)
                edgeInfo.Add(link.Edge.EdgeId, link);
            FilterEdges();
            viewport.DescribeEdge = EdgeLabel;
            viewport.Workspace = workspace;
            viewport.RequireBothEndpoints = filters.Active;
            viewport.SetNodes(visible, selectedObjectKey ?? selectedGuid, groups, ToggleScene, visibleLinks,
                proxies, temporary, childCard, filters.Active ? Included : null);
            if (detail == null && retainedSelection != null)
            {
                viewport.RestoreSelection(retainedSelection, selectedObjectKey ?? selectedGuid);
                if (!filters.Active) retainedSelection = null;
            }
            viewport.SetSelectedEdge(selectedEdgeId);
            hiddenMenu.menu.MenuItems().Clear();
            foreach (var guid in workspace.HiddenSceneGuids)
            {
                string label = workspace.Find(guid)?.Title ?? guid;
                hiddenMenu.menu.AppendAction(label, _ => Run(() =>
                {
                    workspace.SetHidden(guid, false);
                    RefreshObjects();
                }));
            }
            var missing = workspace.Nodes.Where(node => node.Status == SceneStatus.Missing).ToArray();
            foreach (var record in missing)
            {
                var guid = record.SceneGuid;
                hiddenMenu.menu.AppendAction($"Missing/{record.Title} ({guid})/Clean Missing Record", _ =>
                    Run(() => ReviewScene(guid, true)));
            }
            hiddenMenu.SetEnabled((missing.Length > 0 || workspace.HiddenSceneGuids.Count != 0) && !EditorApplication.isPlayingOrWillChangePlaymode);
        }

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

        private void LeaveResults()
        {
            showUsages = false;
            showingReport = false;
            locating = null;
            scan?.Stop();
            stopped = false;
            search?.SetValueWithoutNotify(string.Empty);
            ClearDetail();
        }

        private void SelectNode(string key) => SelectNode(key, true);

        private void SelectNode(string key, bool updateViewport)
        {
            if (detail != null && key != null && (key == detail.Key || key == detail.Guid || key == detail.ViewKey))
            {
                DrawInspector();
                return;
            }
            LeaveResults();
            retainedSelection = null;
            selectedEdgeId = null;
            proxyEdgeIds = null;
            if (updateViewport)
            {
                viewport.SetSelection(key);
                viewport.SetSelectedEdge(null);
            }
            var node = FindObjectNode(key);
            if (node == null)
            {
                selectedGuid = key;
                selectedObjectKey = null;
                bool filtered = onlySelected;
                CaptureScope();
                if (filtered) RefreshLinks();
                DrawInspector();
                return;
            }

            selectedGuid = node.SceneGuid;
            selectedObjectKey = key;
            CaptureScope();
            if (onlySelected) RefreshLinks();
            DrawInspector();
            if (node.Target)
            {
                Selection.activeGameObject = node.Target;
                EditorGUIUtility.PingObject(node.Target);
            }
        }

        private void OnHierarchySelection()
        {
            if (!workspace || viewport == null || detail != null)
                return;

            GameObject selected = Selection.activeGameObject;
            if (selected)
            {
                var node = FindObjectNode(selected.GetInstanceID().ToString());
                if (node != null && Included(node.ViewKey) && node.ViewKey != selectedObjectKey)
                {
                    retainedSelection = null;
                    selectedGuid = node.SceneGuid;
                    selectedObjectKey = node.ViewKey;
                    selectedEdgeId = null;
                    proxyEdgeIds = null;
                    viewport.SetSelectedEdge(null);
                    viewport.SetSelection(selectedObjectKey);
                    CaptureScope();
                    if (onlySelected) RefreshLinks();
                    DrawInspector();
                    return;
                }
            }

            if (selectedObjectKey == null && selectedGuid != null)
                DrawInspector();
        }

        internal void Select(string guid) => SelectNode(guid);

        private void SelectEdge(string edgeId)
        {
            LeaveResults();
            retainedSelection = null;
            if (selectedGuid != null || selectedObjectKey != null) CaptureScope();
            selectedEdgeId = edgeId;
            selectedGuid = null;
            selectedObjectKey = null;
            viewport.SetSelectedEdge(edgeId);
            DrawInspector();
        }

        private void ShowEdges()
        {
            proxyEdgeIds = null;
            SelectEdge(null);
        }

        private ICanvasNode FindByNodeId(string nodeId)
        {
            foreach (var scene in workspace.Nodes)
                if (scene.NodeId == nodeId)
                    return scene;
            foreach (var child in objectGroups.Values.SelectMany(group => group))
                if (child.NodeId == nodeId)
                    return child;
            return null;
        }

        internal enum EdgeFilter { All, Gameplay, Presentation, StateChange, SceneTransition, Errors }
        EdgeFilter edgeFilter;
        bool onlySelected;
        string scopeNode, scopeGroup;
        CanvasEdge[] visibleLinks = Array.Empty<CanvasEdge>();
        readonly Dictionary<string, GameplayLinks.Link> edgeInfo = new();

        void ResetLinkFilters()
        {
            scopeNode = scopeGroup = null;
            edgeFilter = EdgeFilter.All;
            onlySelected = false;
            edgeInfo.Clear();
            visibleLinks = Array.Empty<CanvasEdge>();
        }

        void CaptureScope()
        {
            scopeGroup = selectedObjectKey == null ? selectedGuid : null;
            scopeNode = FindObjectNode(selectedObjectKey)?.NodeId ?? workspace?.Find(scopeGroup)?.NodeId;
            if (scopeNode == null) onlySelected = false;
        }

        void FilterEdges()
        {
            var scope = new HashSet<string>();
            if (onlySelected && scopeNode != null)
            {
                scope.Add(scopeNode);
                if (scopeGroup != null)
                {
                    foreach (var node in objectCatalog.KnownNodes.Where(n => n.SceneGuid == scopeGroup)) scope.Add(node.NodeId);
                    foreach (var node in workspace.ObjectLayouts.Where(n => n.SceneGuid == scopeGroup)) scope.Add(node.NodeId);
                    foreach (var row in Usages.Rows.Where(r => r.Context.SceneGuid == scopeGroup && r.Role == UsageRole.Definition &&
                        r.Key.Kind == ReferenceKind.Object)) scope.Add(CanvasWorkspace.ObjectNodeId("", row.Raw));
                }
            }
            // Invalid identities and broken targets both lack an ID. They are never the same endpoint.
            scope.Remove(null);
            bool Include(CanvasEdge edge)
            {
                if (scope.Count > 0 && !scope.Contains(edge.From.NodeId) && !scope.Contains(edge.To.NodeId)) return false;
                edgeInfo.TryGetValue(edge.EdgeId, out var info);
                return edgeFilter switch
                {
                    EdgeFilter.Gameplay => edge.Kind == CanvasEdgeKind.Gameplay,
                    EdgeFilter.Presentation => edge.Kind == CanvasEdgeKind.Presentation,
                    EdgeFilter.StateChange => info?.Row.Location.ExpectedKind == nameof(ActionKind.SetObjectState),
                    EdgeFilter.SceneTransition => info?.Row.Location.ExpectedKind == nameof(ActionKind.LoadScene),
                    EdgeFilter.Errors => info?.Problem != null,
                    _ => true
                };
            }
            visibleLinks = gameplayLinks.Select(l => l.Edge).Concat(workspace.PresentationEdges).Where(Include).ToArray();
            if (selectedEdgeId != null && !visibleLinks.Any(e => e.EdgeId == selectedEdgeId)) selectedEdgeId = null;
        }

        void ChangeFilter(EdgeFilter filter, bool selected)
        {
            edgeFilter = filter;
            onlySelected = selected;
            proxyEdgeIds = null;
            RefreshLinks();
            DrawInspector();
        }

        void RefreshLinks()
        {
            FilterEdges();
            viewport.SetEdges(visibleLinks);
            viewport.SetSelectedEdge(selectedEdgeId);
        }

        string EdgeLabel(CanvasEdge edge) => edgeInfo.TryGetValue(edge.EdgeId, out var link)
            ? $"{link.Row.Context.OwnerId} → {link.Row.Raw} · {link.Label}"
            : $"{DescribeEndpoint(edge.From.NodeId)} → {DescribeEndpoint(edge.To.NodeId)} · Presentation";

        void OpenEdge(string id)
        {
            if (edgeInfo.TryGetValue(id, out var link)) Reveal(link.Row);
            else SelectEdge(id);
        }

        private IEnumerable<CanvasEdge> CanvasLinks() => visibleLinks;

        private void DrawEdgesInspector()
        {
            inspector.Add(new Label(proxyEdgeIds == null ? "Canvas links" : "Choose a link"));
            var filter = new EnumField("Links", edgeFilter) { name = "edge-filter" };
            filter.RegisterValueChangedCallback(e => ChangeFilter((EdgeFilter)e.newValue, onlySelected));
            inspector.Add(filter);
            var selected = new Toggle("Only selected node") { name = "edge-scope", value = onlySelected };
            selected.SetEnabled(scopeNode != null);
            selected.RegisterValueChangedCallback(e => ChangeFilter(edgeFilter, e.newValue));
            inspector.Add(selected);
            inspector.Add(new Button(() => ChangeFilter(EdgeFilter.All, false)) { text = "Reset links" });
            if (workspace.Game)
            {
                inspector.Add(new Label(Usages.Sources.Any() ? Usages.Status : "Unscanned · Scan to include closed scenes"));
                foreach (var source in Usages.Sources.Where(s => s.Scene))
                    inspector.Add(new Label($"{source.Path} · {(source.State == UsageIndex.Freshness.Current ? source.Live ? "Live" : "File" : source.State.ToString())}"));
                inspector.Add(new Button(() =>
                {
                    if (Usages.Running) CancelUsageScan(); else ScanUsages();
                    DrawInspector();
                }) { text = Usages.Running ? "Cancel scan" : "Scan links" });
            }
            if (!CanvasLinks().Any() && (!workspace.Game || Usages.Complete))
                inspector.Add(new Label("No matching links."));
            foreach (var edge in CanvasLinks().Where(edge =>
                proxyEdgeIds == null || proxyEdgeIds.Contains(edge.EdgeId)))
            {
                var choose = new Button(() => OpenEdge(edge.EdgeId)) { text = EdgeLabel(edge), name = "edge-" + edge.EdgeId };
                choose.style.whiteSpace = WhiteSpace.Normal;
                choose.style.height = StyleKeyword.Auto;
                choose.EnableInClassList("adventure-edge-selected", selectedEdgeId == edge.EdgeId);
                inspector.Add(choose);
                if (selectedEdgeId != edge.EdgeId)
                    continue;
                var visual = viewport.EdgeVisuals.FirstOrDefault(item => item.Edge.EdgeId == edge.EdgeId);
                if (visual.MissingFrom || visual.MissingTo)
                    inspector.Add(new HelpBox("A linked node is hidden, missing or unavailable.", HelpBoxMessageType.Warning));
                if (edge.Kind != CanvasEdgeKind.Presentation) continue;
                var remove = new Button(() => Run(() =>
                {
                    workspace.RemovePresentationEdge(edge);
                    selectedEdgeId = null;
                    RefreshObjects();
                })) { text = "Remove Link" };
                remove.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                inspector.Add(remove);
            }
        }

        private string DescribeEndpoint(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId))
                return "Missing node";
            var visible = FindByNodeId(nodeId);
            if (visible != null)
                return visible.Title;
            var saved = workspace.ObjectLayouts.FirstOrDefault(child => child.NodeId == nodeId);
            return saved == null ? nodeId[..Mathf.Min(8, nodeId.Length)]
                : $"{workspace.Find(saved.SceneGuid)?.Title ?? "Missing scene"} · {saved.DisplayTitle}";
        }

        private void AddPresentationLinkActions(DropdownMenu menu, ICanvasNode item)
        {
            if (activeRulePort.HasValue && item != null)
                menu.AppendAction("Gameplay Link/Connect Here", _ => ConnectRulePort(activeRulePort.Value, item));
            if (item == null || string.IsNullOrEmpty(item.NodeId) || item.HasWarning || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            menu.AppendAction("Presentation Link/Start Here", _ =>
            {
                linkSourceId = item.NodeId;
                message.text = $"Link from {item.Title}. Right-click the destination.";
            });
            if (linkSourceId != null && linkSourceId != item.NodeId)
                menu.AppendAction("Presentation Link/Connect Here", _ => Run(() =>
                {
                    var source = FindByNodeId(linkSourceId);
                    var connected = workspace.ConnectPresentation(source, item);
                    linkSourceId = null;
                    RefreshObjects();
                    SelectEdge(connected.EdgeId);
                }));
            if (linkSourceId != null)
                menu.AppendAction("Presentation Link/Cancel", _ =>
                {
                    linkSourceId = null;
                    message.text = string.Empty;
                });
        }

        private void OpenIndicator(string key, string indicator, bool inline = false)
        {
            if (detail != null && detail.ViewKey == key)
            {
                detail = null;
                editing = false;
                focusedRule = null;
            }
            if (inline && editingKey != key && viewport.TryHeader(key, out _)) EditNode(key);
            else SelectNode(key);
            var node = FindObjectNode(key);
            if (node == null || !summaries.TryGetValue(key, out var row)) return;
            if (!node.Target)
            {
                Note("Open the scene to configure this object.");
                return;
            }
            if (indicator == "State" && editingKey == key && inspector.Q<TextField>("node-default-state") is { } state)
            {
                state.Focus();
                return;
            }
            if (indicator == "Animator" || indicator == "State")
            {
                Component component = indicator == "Animator" ? node.Target.GetComponent<Animator>() : node.Object;
                if (component)
                {
                    Selection.activeObject = component;
                    EditorGUIUtility.PingObject(component);
                }
                else inspector.Insert(0, new Label($"Missing {indicator}. Edit Instance to configure."));
                return;
            }
            var panels = inspector.Query<Foldout>().ToList();
            var choices = new List<(string Label, Foldout Panel)>();
            if (indicator == "PlayAudio")
            {
                foreach (var audio in row.Audio)
                {
                    foreach (var panel in panels.Where(f => Equals(f.userData, (audio.Rule, audio.Action))))
                        choices.Add(($"{audio.Rule} · {panel.text} · {audio.Cue}", panel));
                }
            }
            else
                foreach (var binding in panels.Where(f => f.text == indicator))
                {
                    var rules = binding.Query<Foldout>().ToList().Where(f => f.name == "canvas-rule").ToArray();
                    if (rules.Length < 2) choices.Add(($"{indicator} {choices.Count + 1}", binding));
                    else
                        foreach (var rule in rules)
                            choices.Add(($"{indicator} · {rule.text} · {rule.userData}", rule));
                }
            void FocusPanel(Foldout panel)
            {
                var parent = panel.GetFirstAncestorOfType<Foldout>();
                while (parent != null)
                {
                    parent.value = true;
                    parent = parent.GetFirstAncestorOfType<Foldout>();
                }
                panel.value = true;
                panel.schedule.Execute(() => panel.GetFirstAncestorOfType<ScrollView>()?.ScrollTo(panel));
            }
            ((ScrollView)inspector).scrollOffset = Vector2.zero;
            if (choices.Count == 1) FocusPanel(choices[0].Panel);
            else if (choices.Count == 0)
                inspector.Insert(0, new Label($"{indicator} missing or unavailable. See object settings."));
            else
                foreach (var choice in choices)
                    inspector.Insert(0, new Button(() => FocusPanel(choice.Panel))
                        { text = choice.Label, tooltip = choice.Label, name = "indicator-target" });
        }

        private void DrawObjectInspector(ObjectGraphNode node)
        {
            if (editingKey == null)
            {
                inspector.Add(new Label(node.Title));
                inspector.Add(new Label(node.Subtitle));
            }
            if (node.Unloaded)
            {
                inspector.Add(new Button(() => Run(() => SceneAssetCommands.Open(ResolveScene(node.SceneGuid))))
                    { text = "Open Scene Additive" });
                return;
            }

            if (node.HasWarning)
                inspector.Add(new HelpBox("Use Manage Objects to resolve the missing or duplicate ID.", HelpBoxMessageType.Warning));

            var name = new TextField("Name") { value = node.Title };
            inspector.Add(name);
            var rename = new Button(() => Run(() =>
            {
                ObjectAuthoring.Rename(node.Target, name.value);
                RefreshObjects();
            })) { text = "Rename Object" };
            rename.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            inspector.Add(rename);

            var editInstance = new Button(() =>
            {
                if (node.Target)
                {
                    Selection.activeGameObject = node.Target;
                    EditorGUIUtility.PingObject(node.Target);
                }
            }) { text = "Edit Instance" };
            editInstance.SetEnabled(node.Target);
            inspector.Add(editInstance);

            if (node.Target && PrefabUtility.GetCorrespondingObjectFromSource(node.Target))
            {
                var editPrefab = new Button(() => Run(() =>
                {
                    string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(node.Target);
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                    ObjectAuthoring.EditPrefab(PrefabCatalog.GetReference(prefab));
                })) { text = "Edit Prefab" };
                editPrefab.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                inspector.Add(editPrefab);
            }

            if (!node.Object)
            {
                var register = new Button(() => Run(() => RegisterObject(node.Target, node.Target.scene)))
                    { text = "Register Adventure Object" };
                register.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                inspector.Add(register);
            }

            if (node.Object && !node.HasWarning)
            {
                if (node.Rules)
                {
                    if (string.Equals(node.Rules.OwnerObjectId, node.LayoutId, StringComparison.OrdinalIgnoreCase))
                        RuleInspector.Draw(inspector, node.Rules, RefreshObjects, DrawRulePort, workspace.Game?.ContentConfig,
                            find: ShowRuleUsages, index: Usages, scan: ScanUsages, relations: ShowRelations,
                            scene: SceneForRules(AssetDatabase.AssetPathToGUID(node.Target.scene.path)), game: workspace.Game);
                    else
                        inspector.Add(new HelpBox("This ruleset belongs to a different Adventure Object.", HelpBoxMessageType.Error));
                }
                else
                {
                    var create = new Button(() => Run(() =>
                    {
                        string path = EditorUtility.SaveFilePanelInProject("Create Object Rules", node.Title + " Rules", "asset",
                            "Choose where to store this object's rules.");
                        if (string.IsNullOrEmpty(path))
                            return;
                        RuleAuthoring.Create(node.Object, path);
                        objectCatalog.Invalidate(node.Target.scene);
                        RefreshObjects();
                    })) { text = "Create Object Rules…" };
                    create.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
                    inspector.Add(create);
                }
            }

            var duplicate = new Button(() => Run(() => DuplicateObject(node))) { text = "Duplicate Object" };
            var delete = new Button(() => Run(() => DeleteObject(node))) { text = "Delete Object…" };
            duplicate.SetEnabled(node.Object && !EditorApplication.isPlayingOrWillChangePlaymode);
            delete.SetEnabled(!EditorApplication.isPlayingOrWillChangePlaymode);
            inspector.Add(duplicate);
            inspector.Add(delete);
            inspector.Add(new Button(() => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid), node.Object, workspace.Game)))
                { text = "Manage Objects" });
        }

        private VisualElement DrawRulePort(GameplayPort port)
        {
            var row = new VisualElement { name = "rule-port-" + port.MemberId };
            using var serialized = new SerializedObject(port.Set);
            string value = port.Find(serialized.FindProperty("triggerBindings"))?.stringValue;
            var edge = gameplayLinks.FirstOrDefault(link => link.Port.Set == port.Set && link.OriginalId == port.EdgeId)?.Edge;
            var label = new Label(edge != null ? DescribeEndpoint(edge.To.NodeId) :
                (port.Destination == CanvasNodeKind.Object && string.IsNullOrEmpty(value) ? "This Object" : "Choose Scene"));
            row.Add(label);
            var handle = new Label($"Drag to {port.Destination}") { pickingMode = PickingMode.Position };
            handle.AddToClassList("adventure-gameplay-port");
            row.Add(handle);
            handle.RegisterCallback<PointerDownEvent>(evt =>
                viewport.BeginRuleLink(evt, target => ConnectRulePort(port, target)));
            row.Add(new Button(() =>
            {
                activeRulePort = port;
                message.text = "Right-click a destination and choose Gameplay Link / Connect Here.";
            }) { text = "Choose on Canvas" });
            if (!string.IsNullOrEmpty(value) || port.Destination == CanvasNodeKind.Scene)
            {
                bool focused = focusField is { } field && field.SetId == port.Set.RuleSetId &&
                    field.RuleId == port.RuleId && field.MemberId == port.MemberId &&
                    field.Field == (port.IsCondition ? "condition.operand" :
                        port.Destination == CanvasNodeKind.Scene ? "action.args.scene.value" : "action.args.operand");
                row.Add(new Button(() => ConfirmLink(port)) { text = focused ? "Remove Link" : "Clear Link" });
            }
            if (portDiagnostic != null && portDiagnostic.SubjectId == port.MemberId)
                row.Add(new HelpBox(portDiagnostic.Message, HelpBoxMessageType.Error));
            return row;
        }

        private void ConfirmLink(GameplayPort port)
        {
            if (!port.Set) return;
            var rules = port.Set.TriggerBindings.SelectMany(t => t.Rules).Where(r => r.RuleId == port.RuleId).ToArray();
            if (rules.Length != 1) { message.text = "Missing or ambiguous rule. Refresh."; return; }
            var rule = rules[0];
            inspector.Clear();
            Note($"Edit {port.Destination} link · {port.Set.name} · {port.Set.OwnerObjectId}");
            Note($"Rule {port.RuleId} · {(port.IsCondition ? "Condition" : "Action")} {port.MemberId} → {port.Original}");
            if (port.Destination == CanvasNodeKind.Scene)
                Note("Changing the scene resets its destination point to Default.");
            if (port.IsCondition && rule.Conditions.Count == 1)
                Note("Deleting the last condition makes this rule unconditional.");
            if (!port.IsCondition && rule.Actions.Count == 1)
                Note("Deleting the last action leaves an empty rule. Enabled rules require an action.");
            var cancel = new Button(DrawInspector) { text = "Cancel", name = "link-cancel" };
            inspector.Add(cancel);
            cancel.Focus();
            var target = new TextField(port.Destination + " ID") { name = "link-target" };
            inspector.Add(target);
            void Apply(LinkDecision decision)
            {
                var result = GameplayLinks.Change(port, decision, workspace.Game, target.value);
                if (result.Status != CommandStatus.Success) { message.text = result.Diagnostic?.Message; return; }
                selectedEdgeId = null;
                Usages.Invalidate();
                RefreshObjects();
            }
            inspector.Add(new Button(() => Apply(LinkDecision.Replace)) { text = "Replace target" });
            if (port.Destination == CanvasNodeKind.Object)
                inspector.Add(new Button(() => Apply(LinkDecision.ThisObject)) { text = "Use This Object" });
            inspector.Add(new Button(() => Apply(LinkDecision.DeleteMember))
                { text = port.IsCondition ? "Delete condition" : "Delete action", name = "link-delete" });
        }

        private void ConnectRulePort(GameplayPort port, ICanvasNode node)
        {
            var result = GameplayLinks.Connect(port, node, workspace.Game);
            portDiagnostic = result.Diagnostic;
            if (result.Status == CommandStatus.Success)
            {
                activeRulePort = null;
                message.text = string.Empty;
                RefreshObjects();
                return;
            }
            message.text = portDiagnostic.Message;
            var owner = objectGroups.Values.SelectMany(group => group).FirstOrDefault(source => source.Rules == port.Set);
            if (owner != null)
                SelectNode(owner.ViewKey);
        }

        private void RegisterObject(GameObject target, Scene scene)
        {
            if (!target)
                throw new InvalidOperationException("The selected GameObject no longer exists.");

            var node = FindObjectNode(target.GetInstanceID().ToString());
            ObjectAuthoring.Register(target, scene, workspace.Game, identity =>
            {
                if (node != null)
                    workspace.PromoteObjectLayout(node, identity.InstanceId, withUndo: true);
            });
            RefreshObjects();
            SelectNode(target.GetInstanceID().ToString());
        }

        private void DuplicateObject(ObjectGraphNode node)
        {
            bool rebindRules = ObjectAuthoring.HasRulesInSubtree(node.Target);
            var copy = ObjectAuthoring.Duplicate(node.Target, workspace.Game);
            RefreshObjects();
            SelectNode(copy.GetInstanceID().ToString());
            if (rebindRules)
                ShowNotification(new GUIContent("Assign rules to the duplicated objects."));
        }

        private void DeleteObject(ObjectGraphNode node)
        {
            if (!EditorUtility.DisplayDialog("Delete Adventure Object",
                    $"Remove {node.Title} from the scene? This operation can be undone.", "Delete Object", "Cancel"))
                return;

            ObjectAuthoring.Delete(node.Target, workspace.Game);
            RefreshObjects();
        }

        private void DrawInspector()
        {
            CancelSceneDetails();
            if (editingKey != null && (editingKey != (selectedObjectKey ?? selectedGuid) ||
                !viewport.TryHeader(editingKey, out _) || showUsages || showingReport || detail != null ||
                !string.IsNullOrWhiteSpace(search?.value))) EndNodeEdit(false);
            PositionNodeEditor();
            inspector.Clear();
            sceneNameField = null;
            nodePositionField = null;
            if (showUsages) { DrawUsages(); return; }
            if (!workspace)
            {
                inspector.Add(new Button(GameSetupWindow.Open) { text = "Game Setup" });
                return;
            }
            UpdateCommands();
            if (showingReport && detail == null)
            {
                DrawReport();
                return;
            }
            if (detail != null)
            {
                DrawDetail();
                return;
            }
            if (!string.IsNullOrWhiteSpace(search?.value))
            {
                DrawSearchResults(search.value.Trim());
                return;
            }
            if (selectedGuid == null && selectedObjectKey == null)
            {
                DrawEdgesInspector();
                return;
            }
            if (!Included(selectedObjectKey ?? selectedGuid))
            {
                Note("Selection hidden by filters.");
                return;
            }
            var objectNode = FindObjectNode(selectedObjectKey);
            if (objectNode != null && (objectNode.Target || objectNode.Unloaded))
            {
                if (editingKey != null)
                {
                    DrawObjectParameters(objectNode);
                    DrawObjectInspector(objectNode);
                    return;
                }
                if (summaries.TryGetValue(objectNode.ViewKey, out var summary))
                {
                    Note(summary.Summary);
                    foreach (string indicator in CanvasResult.Indicators)
                        inspector.Add(new Button(() => OpenIndicator(objectNode.ViewKey, indicator))
                            { text = $"{indicator} · {summary.Indicator(indicator)}" });
                }
                inspector.Add(new Button(() => ShowUsages(new ReferenceKey(default, ReferenceKind.Object,
                    objectNode.LayoutId))) { text = "Find Usages", name = "find-object-usages" });
                DrawObjectInspector(objectNode);
                return;
            }

            SceneNode node = workspace.Find(selectedGuid);
            if (node == null)
            {
                inspector.Add(new Label("Select a scene node."));
                return;
            }

            if (editingKey != null) DrawSceneParameters(node);
            inspector.Add(new Button(() => ShowUsages(new ReferenceKey(default, ReferenceKind.Scene,
                workspace.Game?.Scenes.FirstOrDefault(r => r.UnityGuid == node.SceneGuid)?.SceneId.ToString())))
                { text = "Find Usages" });
            var heading = new Label(node.Title);
            heading.AddToClassList("adventure-inspector-title");
            inspector.Add(heading);
            if (editingKey == null && summaries.TryGetValue(node.SceneGuid, out var info)) Note(info.Summary);

            var path = new Label(node.AssetPath);
            path.AddToClassList("adventure-path");
            inspector.Add(path);
            inspector.Add(new Label(CanvasViewport.StatusText(node.Status)));
            if (node.Status == SceneStatus.Missing)
            {
                inspector.Add(new Label("Restore the scene with its original .meta file or relink its registration."));
                inspector.Add(new Button(() => Run(() => ReviewScene(node.SceneGuid, true))) { text = "Clean Missing Record" });
            }

            var name = new TextField("Name") { value = node.Title };
            sceneNameField = name;
            name.AddToClassList("adventure-inspector-action");
            var rename = new Button(() => Run(() =>
            {
                ShowSceneResult(SceneAssetCommands.Rename(ResolveSelected().UnityGuid, name.value));
            })) { text = "Rename Scene" };
            var open = new Button(() => Run(() => ShowSceneResult(SceneAssetCommands.OpenAdditive(ResolveSelected().UnityGuid))))
                { text = "Open Additive" };

            bool editable = node.Status == SceneStatus.Available && SceneCatalog.IsValidFolder(workspace.Folder)
                && !EditorApplication.isPlayingOrWillChangePlaymode;
            name.SetEnabled(editable);
            rename.SetEnabled(editable);
            open.SetEnabled(editable);
            inspector.Add(name);
            inspector.Add(rename);
            inspector.Add(open);
            var move = new ObjectField("Move to folder") { objectType = typeof(DefaultAsset), allowSceneObjects = false };
            move.SetEnabled(editable);
            move.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue)
                    Run(() => ShowSceneResult(SceneAssetCommands.Move(node.SceneGuid, AssetDatabase.GetAssetPath(evt.newValue))));
                move.SetValueWithoutNotify(null);
            });
            inspector.Add(move);
            DrawSceneDetails(node);
            DrawGameplaySceneActions(node);
            var objects = new Button(() => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid), game: workspace.Game)))
                { text = "Objects" };
            objects.SetEnabled(node.Status == SceneStatus.Available);
            inspector.Add(objects);
            if (objectGroups.TryGetValue(node.SceneGuid, out var children))
            {
                var scene = SceneManager.GetSceneByPath(node.AssetPath);
                if (!scene.isLoaded)
                    inspector.Add(new Label(children.Count == 0 ? "Open the scene additively to discover its objects."
                        : "Open the scene additively to edit its objects."));
                else if (children.Count == 0)
                    inspector.Add(new Label("No GameObjects in this scene."));

                GameObject current = Selection.activeGameObject;
                var register = new Button(() => Run(() =>
                {
                    RegisterObject(current, scene);
                })) { text = "Register Selected GameObject" };
                register.SetEnabled(editable && scene.isLoaded && current && current.scene == scene
                    && !current.GetComponent<AdventureObjectIdentity>());
                inspector.Add(register);
            }

            var position = new Vector2Field("Canvas position") { value = node.Layout.position };
            string guid = node.SceneGuid;
            var note = new TextField("Group note") { multiline = true, value = workspace.GetAnnotation(guid)?.note ?? "" };
            inspector.Add(note);
            inspector.Add(new Button(() => Run(() =>
            {
                workspace.Annotate(guid, note.value, workspace.GetAnnotation(guid)?.image);
                RenderNodes();
            })) { text = "Apply Note (empty to clear)" });
            var image = new ObjectField("Scene image")
            {
                objectType = typeof(Texture2D), allowSceneObjects = false, value = workspace.GetAnnotation(guid)?.image
            };
            image.RegisterValueChangedCallback(evt => Run(() =>
            {
                workspace.Annotate(guid, workspace.GetAnnotation(guid)?.note, evt.newValue as Texture2D);
                RenderNodes();
            }));
            inspector.Add(image);
            position.SetEnabled(!workspace.IsLocked(node.NodeId));
            nodePositionField = position;
            position.AddToClassList("adventure-inspector-action");
            inspector.Add(position);
            var apply = new Button(() => Run(() => SetNodePosition(node, position.value))) { text = "Apply Position" };
            apply.SetEnabled(!workspace.IsLocked(node.NodeId));
            inspector.Add(apply);
        }

        private void DrawGameplaySceneActions(SceneNode node)
        {
            GameConfig game = workspace.Game;
            if (!game || !SceneAssetCommands.CanEdit)
                return;

            var registration = game.Scenes.FirstOrDefault(scene => scene?.UnityGuid == node.SceneGuid);
            if (registration == null)
            {
                if (node.Status == SceneStatus.Available)
                    inspector.Add(new Button(() => Run(() => ShowSceneResult(GameplaySceneCommands.Register(game, node.SceneGuid))))
                        { text = "Register Scene" });
                return;
            }

            inspector.Add(new Label(registration.DisplayName + " · Registered Scene"));
            if (registration.SceneId == game.EntrySceneId)
                inspector.Add(new Label("Entry Scene"));
            else if (node.Status == SceneStatus.Available)
                inspector.Add(new Button(() => Run(() => ChangeEntry(node.SceneGuid))) { text = "Set as Entry" });
            var unregister = new Button(() => Run(() => ShowSceneResult(
                GameplaySceneCommands.Unregister(game, registration.SceneId)))) { text = "Unregister Scene" };
            unregister.SetEnabled(registration.SceneId != game.EntrySceneId);
            inspector.Add(unregister);

            if (node.Status == SceneStatus.Missing)
            {
                var replacement = new ObjectField("Replacement scene")
                    { objectType = typeof(SceneAsset), allowSceneObjects = false };
                inspector.Add(replacement);
                inspector.Add(new Button(() => Run(() =>
                {
                    string path = AssetDatabase.GetAssetPath(replacement.value);
                    string guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                    ShowSceneResult(GameplaySceneCommands.Relink(game, registration.SceneId, guid,
                        (original, target) => EditorUtility.DisplayDialog("Relink Scene",
                            $"Keep the ID for {original.DisplayName} and link it to {target.Path}?",
                            "Relink Scene", "Cancel")));
                })) { text = "Relink Scene" });
                return;
            }

            if (node.Status == SceneStatus.OutsideScope)
                inspector.Add(new Button(() => Run(() => ShowSceneResult(SceneAssetCommands.OpenAdditive(node.SceneGuid))))
                    { text = "Open Additive" });
            var root = new ObjectField("Gameplay root") { objectType = typeof(GameObject), allowSceneObjects = true };
            bool loaded = SceneCatalog.Resolve(node.SceneGuid, workspace.Folder).OpenStatus == SceneOpenStatus.Loaded;
            root.SetEnabled(loaded);
            inspector.Add(root);
            var setup = new Button(() => Run(() => ShowSceneResult(GameplaySceneCommands.Setup(game, node.SceneGuid,
                root.value as GameObject)))) { text = "Setup Gameplay Scene" };
            setup.SetEnabled(loaded);
            inspector.Add(setup);

            foreach (bool editArt in new[] { true, false })
            {
                var mode = new Button(() => Run(() => ShowSceneResult(
                    GameplaySceneCommands.SetArtMode(game, node.SceneGuid, editArt))))
                    { text = editArt ? "Edit Scene Art" : "Prepare for Play" };
                mode.SetEnabled(loaded);
                inspector.Add(mode);
            }
        }

        internal void ShowSceneResult<T>(CommandResult<T> result, string placedGuid = null, Vector2 placement = default)
        {
            if (result.Status == CommandStatus.Cancelled)
                return;

            sceneCommandDiagnostic = result.Diagnostic;
            if (result.Status is CommandStatus.Success or CommandStatus.PartialSuccess)
            {
                cachedDetails = null;
                Usages.Invalidate();
                MarkOutdated();
                RefreshProjection(placedGuid, placement);
            }
            else if (result.Diagnostic != null)
                message.text = result.Diagnostic.Message;
        }

        private void PopulateContextMenu(DropdownMenu menu, ICanvasNode item, Vector2 graphPosition)
        {
            if (item != null && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                if (item is SceneNode or ObjectGraphNode)
                    menu.AppendAction("Edit Node", _ => EditNode(item.ViewKey));
                var targets = viewport.Targets(item);
                void AddLayout(string label, CanvasWorkspace.Arrangement mode) =>
                    menu.AppendAction(label, _ => Run(() =>
                    {
                        int skipped = targets.Count(n => workspace.IsLocked(n.NodeId));
                        string suffix = $" · {skipped} locked skipped";
                        try
                        {
                            IReadOnlyList<ICanvasNode> siblings = item is ObjectGraphNode child
                                ? objectGroups[child.SceneGuid] : workspace.Nodes;
                            Rect Bounds(ICanvasNode n)
                            {
                                if (n is not SceneNode scene || !objectGroups.TryGetValue(scene.SceneGuid, out var group))
                                    return n.Layout;
                                var frame = CanvasViewport.GetFrameBounds(n.Layout, group, out var offset);
                                frame.size = Vector2.Max(frame.size, scene.ExpandedSize);
                                return frame;
                            }
                            bool changed = workspace.Arrange(mode, targets, siblings, Bounds, viewport.Snap);
                            if (changed) RefreshObjects();
                            message.text = (changed ? label : "No change") + suffix;
                        }
                        catch (InvalidOperationException e) { message.text = e.Message + suffix; }
                    }));
                AddLayout("Align Left", CanvasWorkspace.Arrangement.AlignLeft);
                AddLayout("Distribute Horizontal", CanvasWorkspace.Arrangement.Horizontal);
                AddLayout("Distribute Vertical", CanvasWorkspace.Arrangement.Vertical);
                AddLayout("Auto Arrange", CanvasWorkspace.Arrangement.Grid);
                foreach (bool locked in new[] { true, false })
                    menu.AppendAction(locked ? "Lock" : "Unlock", _ => Run(() =>
                    {
                        workspace.SetLocked(targets, locked);
                        RenderNodes();
                        DrawInspector();
                    }));
            }
            if (item is ObjectGraphNode objectNode)
            {
                if (objectNode.Unloaded)
                {
                    AddPresentationLinkActions(menu, objectNode);
                    return;
                }
                menu.AppendAction("Select in Hierarchy", _ => SelectNode(objectNode.ViewKey));
                var editStatus = EditorApplication.isPlayingOrWillChangePlaymode
                    ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal;
                menu.AppendAction("Duplicate Object", _ => Run(() => DuplicateObject(objectNode)),
                    objectNode.Object ? editStatus : DropdownMenuAction.Status.Disabled);
                menu.AppendAction("Delete Object…", _ => Run(() => DeleteObject(objectNode)), editStatus);
                menu.AppendAction("Manage Objects", _ => Run(() =>
                    AdventureObjectsWindow.Open(ResolveScene(objectNode.SceneGuid), objectNode.Object, workspace.Game)));
                AddPresentationLinkActions(menu, item);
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

            if (workspace.Game && workspace.Game.Scenes.Any(r => r?.UnityGuid == node.SceneGuid))
                menu.AppendAction("Set as Entry", _ => Run(() => ChangeEntry(node.SceneGuid)), sceneActionStatus);
            menu.AppendAction("Open Additive",
                _ => Run(() => ShowSceneResult(SceneAssetCommands.OpenAdditive(ResolveScene(node.SceneGuid).UnityGuid))), sceneActionStatus);
            menu.AppendAction("Open Additive and Set Active",
                _ => Run(() => ShowSceneResult(SceneAssetCommands.OpenAdditive(node.SceneGuid, makeActive: true))), sceneActionStatus);
            menu.AppendAction("Objects", _ => Run(() => AdventureObjectsWindow.Open(ResolveScene(node.SceneGuid), game: workspace.Game)),
                node.Status == SceneStatus.Available ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            menu.AppendAction(node.Collapsed ? "Expand Scene" : "Collapse Scene",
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
            AddPresentationLinkActions(menu, item);
            menu.AppendAction("Hide Scene Node", _ => Run(() =>
            {
                workspace.SetHidden(node.SceneGuid, true);
                Select(null);
                RefreshObjects();
            }), EditorApplication.isPlayingOrWillChangePlaymode ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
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
            var created = SceneAssetCommands.CreateNumberedScene(folder);
            if (created.Status == CommandStatus.Success)
                selectedGuid = created.Value;

            ShowSceneResult(created, created.Status == CommandStatus.Success ? created.Value : null, graphPosition);
        }

        private void DeleteScene(string guid) => ReviewScene(guid, false);

        private void ChangeEntry(string guid)
        {
            var canvas = workspace;
            var game = canvas.Game;
            var map = new SceneRegistrationMap(game.Scenes);
            var previous = map.Find(game.EntrySceneId);
            var target = map.Find(guid);
            if (target == null || previous == target) return;
            string Describe(SceneRegistration scene) => scene == null ? "Unassigned" :
                $"{scene.DisplayName} · {AssetDatabase.GUIDToAssetPath(scene.UnityGuid) ?? ""} ({scene.UnityGuid})";
            var snapshot = EditorJsonUtility.ToJson(game);
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (!EditorUtility.DisplayDialog("Set as Entry", Describe(previous) + " → " + Describe(target) +
                "\nNew games start here after Generate. Existing saves keep their own scene.",
                "Set as Entry", "Cancel")) return;
            if (!canvas || canvas != workspace || canvas.Game != game || snapshot != EditorJsonUtility.ToJson(game) ||
                AssetDatabase.GUIDToAssetPath(guid) != path)
                throw new InvalidOperationException("Game or scene changed. Refresh and select the target again.");
            var result = GameplaySceneCommands.SetEntry(game, guid);
            ShowSceneResult(result);
            if (result.Status == CommandStatus.Success) WorkspaceOpened?.Invoke();
        }

        internal void ReviewScene(string guid, bool clean)
        {
            var canvas = workspace;
            SceneImpact plan;
            try
            {
                plan = SceneImpact.Read(canvas, guid, () =>
                    EditorUtility.DisplayCancelableProgressBar("Scene references", "Reading registered scenes", .5f));
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                message.text = ex.Message;
                inspector.Clear();
                inspector.Add(new HelpBox(ex.Message, HelpBoxMessageType.Error));
                inspector.Add(new Button(() => Run(() => ReviewScene(guid, clean))) { text = "Scan again" });
                return;
            }
            finally { EditorUtility.ClearProgressBar(); }
            inspector.Clear();
            void Line(string text) => inspector.Add(new Label(text) { style = { whiteSpace = WhiteSpace.Normal } });
            string operation = clean ? "Clean Missing Record" : "Move to Trash";
            Line(operation + " · " + canvas.Find(guid)?.Title);
            Line(plan.Path + "\nGUID " + guid + "\n" + plan.Scope);
            Line(plan.Registration == null ? "Unregistered" : $"Scene ID {plan.SceneKey} · " +
                (plan.Entry ? "Entry" : "Registered"));
            foreach (string profile in plan.Profiles) Line(profile);
            var sources = new Foldout { text = $"Sources ({plan.Sources.Length})", value = false };
            foreach (string source in plan.Sources) sources.Add(new Label(source) { style = { whiteSpace = WhiteSpace.Normal } });
            inspector.Add(sources);
            Line($"Objects ({plan.Objects.Length}) · " + string.Join(", ", plan.Objects));
            Line($"Presentation edges · {plan.DirectLinks} direct · {plan.Links.Length - plan.DirectLinks} child only");
            if (clean)
            {
                var ids = canvas.SceneNodeIds(guid);
                Line($"Remove node, {canvas.ObjectLayouts.Count(x => x.SceneGuid == guid)} layouts, " +
                    $"{ids.Count(canvas.IsLocked)} locks, annotation: {canvas.GetAnnotation(guid) != null}, hidden: {canvas.IsHidden(guid)}.");
                Line("Only Canvas data and the remaining registration will be removed. Existing saves may need migration.");
                if (plan.Blockers.Length != 0)
                    inspector.Add(new HelpBox(string.Join("\n", plan.Blockers) +
                        "\nSet another Entry, open the references below or Relink the missing scene.", HelpBoxMessageType.Error));
                if (canvas.Game && SceneId.TryParse(plan.SceneKey, out var id))
                    inspector.Add(new Button(() => ShowUsages(new ReferenceKey(canvas.Game.GameId, ReferenceKind.Scene,
                        id.ToString()))) { text = "Find Usages" });
                inspector.Add(new Button(() =>
                {
                    if (canvas.IsHidden(guid)) canvas.SetHidden(guid, false);
                    RefreshObjects();
                    Select(guid);
                    DrawInspector();
                }) { text = "Back to Relink" });
            }
            else if (plan.Entry || plan.References.Length > 0)
                inspector.Add(new HelpBox("The game may fail to build. Registrations, rules and links will remain. " +
                    "File deletion has no Canvas Undo.", HelpBoxMessageType.Warning));
            inspector.Add(new Button(() => Run(() => ReviewScene(guid, clean))) { text = "Scan again" });
            inspector.Add(new Button(DrawInspector) { text = "Cancel" });
            if (plan.DirtySources.Length > 0)
            {
                Line("Save these sources before proceeding: " + string.Join(", ", plan.DirtySources));
                inspector.Add(new Button(() => Run(() =>
                {
                    if (workspace != canvas || SceneImpact.Read(canvas, guid).Stamp != plan.Stamp)
                        throw new InvalidOperationException("Sources changed. Scan again before saving.");
                    if (!EditorUtility.DisplayDialog("Save affected sources", string.Join("\n", plan.DirtySources),
                        "Save and rescan", "Cancel")) return;
                    foreach (var path in plan.DirtySources)
                    {
                        var scene = SceneManager.GetSceneByPath(path);
                        if (SceneCatalog.IsLoadedScene(scene) && scene.isDirty &&
                            (!EditorSceneManager.SaveScene(scene) || scene.isDirty))
                            throw new InvalidOperationException("Save failed for " + path);
                        var asset = AssetDatabase.LoadMainAssetAtPath(path);
                        if (asset && EditorUtility.IsDirty(asset))
                        {
                            AssetDatabase.SaveAssetIfDirty(asset);
                            if (EditorUtility.IsDirty(asset)) throw new InvalidOperationException("Save failed for " + path);
                        }
                    }
                    ReviewScene(guid, clean);
                })) { text = "Save and rescan" });
            }
            else if (plan.Missing == clean && (!clean || plan.Blockers.Length == 0))
            {
                inspector.Add(new Button(() => Run(() =>
                {
                    if (workspace != canvas) throw new InvalidOperationException("Workspace changed. Scan again.");
                    if (clean)
                    {
                        var result = GameplaySceneCommands.Clean(canvas, plan, _ => EditorUtility.DisplayDialog(operation,
                            $"Remove {plan.Path} ({guid}), its Canvas data, {plan.Links.Length} links and registration? " +
                            "Old save slots may need a migration. No files will be deleted.", "Clean", "Cancel"));
                        if (result.Status == CommandStatus.Success)
                        {
                            selectedGuid = selectedObjectKey = selectedEdgeId = null;
                            retainedSelection = null;
                            proxyEdgeIds = null;
                            ResetUsages();
                            ResetLinkFilters();
                        }
                        ShowSceneResult(result);
                        if (result.Status == CommandStatus.Success && result.Changes.Count > 2)
                            message.text = string.Join("\n", result.Changes.Skip(2));
                    }
                    else
                        ShowSceneResult(plan.Trash(canvas, current => EditorUtility.DisplayDialog(operation,
                            $"Move {current.Path} to Trash? {plan.References.Length} references will remain. " +
                            "Restore with the original .meta to recover links.", operation, "Cancel")));
                })) { text = operation });
            }
            Line($"Gameplay references ({plan.References.Length})");
            foreach (var group in plan.References.GroupBy(row => row.Context.AssetPath))
            {
                Line(group.Key);
                foreach (var row in group)
                    inspector.Add(new Button(() => Run(() => Reveal(row)))
                    {
                        name = "scene-impact-row", userData = row, text = SceneImpact.Describe(row), style = { whiteSpace = WhiteSpace.Normal, height = StyleKeyword.Auto }
                    });
            }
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
                Undo.FlushUndoRecordObjects();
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

                var created = SceneAssetCommands.CreateScene(
                    System.IO.Path.GetDirectoryName(path).Replace('\\', '/'),
                    System.IO.Path.GetFileNameWithoutExtension(path));
                if (created.Status == CommandStatus.Success)
                    selectedGuid = created.Value;
                ShowSceneResult(created);
                if (created.Status == CommandStatus.Success)
                    viewport.Frame(workspace.Nodes);
            });
        }

        private SceneInfo ResolveSelected() => ResolveScene(selectedGuid);

        private SceneInfo ResolveScene(string guid)
        {
            SceneInfo selected = catalog.Resolve(guid, workspace.Folder);
            if (selected.Status != SceneStatus.Available)
                throw new InvalidOperationException("The selected scene is no longer available in this folder.");

            return selected;
        }

        private void SaveUndoChanges()
        {
            if (!undoSavePending || !workspace || EditorApplication.isPlayingOrWillChangePlaymode)
                return;

            ReferenceChangeCommand.SaveUnrelated(workspace);
            if (workspace.Game)
                ReferenceChangeCommand.SaveUnrelated(workspace.Game);
            foreach (var set in objectCatalog.KnownNodes.Select(node => node.Rules).Where(set => set).Distinct())
                ReferenceChangeCommand.SaveUnrelated(set);
            undoSavePending = false;
        }

        private void OnUndoRedo()
        {
            Usages.Invalidate();
            undoSavePending = true;
            QueueSceneRefresh();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            ResetSceneDetails();
            ResetUsages();
            ResetLinkFilters();
            ResetSearch();
            QueueSceneRefresh();
        }

        private void OnSceneOpened(Scene scene, OpenSceneMode mode) => QueueObjectSceneRefresh(scene);
        private void OnSceneClosed(Scene scene) => QueueObjectSceneRefresh(scene);

        private void QueueObjectSceneRefresh(Scene scene)
        {
            InvalidateSearch(scene.IsValid() ? AssetDatabase.AssetPathToGUID(scene.path) : null);
            objectCatalog.Invalidate(scene);
            QueueRefresh();
        }

        private void Run(Action operation)
        {
            operationDepth++;
            try
            {
                operation();
            }
            catch (Exception error) when (!binding)
            {
                message.text = error.Message;
                if (error is not InvalidOperationException)
                    Debug.LogException(error);
            }
            finally
            {
                operationDepth--;
            }
        }
    }
}
