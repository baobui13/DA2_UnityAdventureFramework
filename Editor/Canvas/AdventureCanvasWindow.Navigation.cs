using System;
using System.Collections.Generic;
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
        sealed class TemporaryCard : ICanvasNode
        {
            public string ViewKey { get; set; }
            public string NodeId { get; set; }
            public string SubjectKey => ViewKey;
            public string ParentNodeId { get; set; }
            public CanvasNodeKind Kind { get; set; }
            public string Title { get; set; }
            public string Subtitle => "Temporary · Read only";
            public string Tooltip => Title;
            public bool HasWarning => false;
            public bool CanEditLayout => false;
            public Rect Layout { get; set; }
        }

        sealed class Location
        {
            internal Vector2 Pan, Scroll;
            internal float Scale;
            internal string[] Selection, Retained;
            internal Filters Filters;
            internal string Query, Scene, Child, Edge;
            internal HashSet<string> Proxies;
            internal bool Whole, Report, Editing;
            internal string Rule;
            internal FieldLocator? Field;
            internal (ReferenceKind Kind, string Id, string Owner, int Page)? Usage;
            internal int Page;
            internal CanvasResult Detail;
        }

        readonly List<Location> history = new();
        bool editing;
        // Keep only the latest request while a docked window has no usable layout.
        (CanvasResult Row, string Rule, FieldLocator? Field)? pendingNavigation;
        ToolbarButton backButton, frameButton;
        internal CanvasResult Detail => detail;
        internal CanvasSearch Scan => scan;

        void UpdateCommands()
        {
            backButton.SetEnabled(history.Count > 0);
            frameButton.SetEnabled(viewport.Selection.Count > 0);
        }

        Location Capture() => new()
        {
            Filters = filters, Retained = retainedSelection,
            Pan = viewport.GraphToView(Vector2.zero), Scale = viewport.Scale, Selection = viewport.Selection.ToArray(),
            Editing = editing, Report = showingReport, Rule = focusedRule, Field = focusField,
            Usage = showUsages ? (usageKind, usageId, usageOwner, usagePage) : null,
            Query = search.value, Whole = whole, Page = page, Scroll = ((ScrollView)inspector).scrollOffset,
            Scene = selectedGuid, Child = selectedObjectKey, Edge = selectedEdgeId, Proxies = proxyEdgeIds, Detail = detail
        };

        void Push(Location state)
        {
            if (history.Count == 32) history.RemoveAt(0);
            history.Add(state);
            UpdateCommands();
        }

        internal void Back()
        {
            if (history.Count == 0 || viewport.IsGesturing) return;
            pendingNavigation = null;
            var state = history[^1];
            history.RemoveAt(history.Count - 1);
            Restore(state);
        }

        void Restore(Location state)
        {
            filters = state.Filters;
            retainedSelection = state.Retained;
            showingReport = state.Report && Report != null;
            editing = state.Editing;
            focusedRule = state.Rule;
            focusField = state.Field;
            showUsages = state.Usage.HasValue;
            if (state.Usage is { } usage)
            {
                (usageKind, usageId, usageOwner, usagePage) = usage;
                assetFocus = null;
                usageResult = null;
            }
            whole = state.Whole;
            scopeMenu.text = whole ? "Whole Workspace" : "Current Canvas";
            search.SetValueWithoutNotify(state.Query);
            page = state.Page;
            selectedGuid = state.Scene;
            selectedObjectKey = state.Child;
            selectedEdgeId = state.Edge;
            proxyEdgeIds = state.Proxies;
            detail = state.Detail;
            RenderNodes();
            viewport.RestoreSelection(state.Selection, state.Child ?? state.Scene);
            viewport.SetView(state.Pan, state.Scale);
            SaveView(state.Pan, state.Scale);
            DrawInspector();
            var scroll = (ScrollView)inspector;
            scroll.schedule.Execute(() => scroll.scrollOffset = state.Scroll);
        }

        internal void FrameSelection()
        {
            if (viewport.IsGesturing) return;
            var state = Capture();
            if (!viewport.FrameKeys(state.Selection, out var clipped)) return;
            if (state.Pan != viewport.GraphToView(Vector2.zero) || state.Scale != viewport.Scale) Push(state);
            if (clipped) message.text = "Selection exceeds the view at minimum zoom.";
        }

        void ClearDetail()
        {
            pendingNavigation = null;
            if (detail == null) return;
            TemporaryCards(out var temporary, out _);
            detail = null;
            editing = false;
            focusedRule = null;
            focusField = null;
            if (temporary == null) return;
            selectedObjectKey = null;
            selectedGuid = null;
            RenderNodes();
        }

        void TemporaryCards(out ICanvasNode parent, out ICanvasNode child)
        {
            parent = child = null;
            if (detail == null) return;
            string guid = detail.Guid;
            var scene = workspace.Find(guid);
            if (scene != null && !workspace.IsHidden(guid) && Included(guid) && (detail.IsScene ||
                (detail.ViewKey != null && Included(detail.ViewKey) && objectGroups.TryGetValue(guid, out var nodes) && nodes.Any(n => n.ViewKey == detail.ViewKey && n.Target)))) return;
            float right = workspace.Nodes.Select(n => n.Layout.xMax).DefaultIfEmpty().Max();
            parent = new TemporaryCard { Title = System.IO.Path.GetFileNameWithoutExtension(detail.Path),
                ViewKey = guid, NodeId = scene?.NodeId ?? guid, Kind = CanvasNodeKind.Scene,
                Layout = scene?.Layout ?? new Rect(new Vector2(right + CanvasViewport.GridSpacing, 0), SceneNode.DefaultSize) };
            if (detail.IsScene) return;
            if (!workspace.TryGetObjectLayout(guid, detail.LayoutId, out var rect))
            {
                float bottom = workspace.ObjectLayouts.Where(l => l.SceneGuid == guid).Select(l => l.Layout.yMax).DefaultIfEmpty().Max();
                rect = new Rect(new Vector2(16, bottom + CanvasViewport.GridSpacing), SceneNode.DefaultSize);
            }
            child = new TemporaryCard { Title = detail.Title, ViewKey = detail.Key, NodeId = detail.NodeId ?? detail.Key,
                ParentNodeId = parent.NodeId, Kind = CanvasNodeKind.Object, Layout = rect };
        }

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        CanvasResult ResolveTarget(CanvasResult row, bool verifyClosed = false)
        {
            if (row == null || !workspace || sourceKey != CanvasSearch.Source(workspace) || EditorApplication.isPlayingOrWillChangePlaymode ||
                AssetDatabase.AssetPathToGUID(row.Path) != row.Guid || !AssetDatabase.LoadAssetAtPath<SceneAsset>(row.Path))
                return null;
            var live = SceneManager.GetSceneByPath(row.Path);
            bool loaded = SceneCatalog.IsLoadedScene(live);
            bool stale = !loaded && !visibleRows.Contains(row) &&
                (scan == null || !scan.Current || !scan.Rows.Contains(row));
            if (stale && (!verifyClosed || scan == null || !scan.Current || scan.Running)) return null;
            if (!loaded && !row.IsScene && !row.Managed && row.Global == null && row.ViewKey != null)
                return null;
            if (!row.IsScene && row.Managed && (!ObjectAuthoring.IsValidId(row.Instance) ||
                scan?.Rows.Count(r => Same(r.Instance, row.Instance)) > 1 ||
                (workspace.Game && ObjectAuthoring.ListLoadedIdentities(workspace.Game).Count(i => Same(i.InstanceId, row.Instance)) > 1)))
                return null;
            if (!loaded && !stale) return row;
            // Hierarchy notifications can invalidate a preview between Locate and Open.
            // Re-read only the requested scene, then enforce the same identity checks as live data.
            List<CanvasResult> rows = null;
            if (loaded) rows = CanvasSearch.Read(workspace, live, row.Guid);
            else SavedSceneScanner.Inspect(row.Path, false, scene => rows = CanvasSearch.Read(workspace, scene, row.Guid));
            var matches = rows.Where(r => row.IsScene ? r.IsScene : !r.IsScene && (row.Managed ?
                Same(row.Instance, r.Instance) : !r.Managed && (row.Global != null ? r.Global == row.Global :
                    row.ViewKey != null && row.ViewKey == r.ViewKey))).ToArray();
            if (matches.Length != 1 || !Same(matches[0].SceneId, row.SceneId)) return null;
            var result = matches[0];
            if (row.Global != null && row.Global != result.Global ||
                row.NodeId != null && result.NodeId != null && row.NodeId != result.NodeId) return null;
            return result;
        }

        internal void Navigate(CanvasResult row, string rule = null, FieldLocator? field = null)
        {
            if (viewport.IsGesturing) return;
            pendingNavigation = null;
            if (!viewport.Ready)
            {
                pendingNavigation = (row, rule, field);
                return;
            }
            CanvasResult target;
            try { target = ResolveTarget(row); }
            catch (Exception ex) { message.text = ex.Message; return; }
            if (target == null) { message.text = "Missing, stale or conflicting target. Refresh and search again."; return; }
            var state = Capture();
            showUsages = false;
            editing = field.HasValue && !target.IsScene;
            focusField = field;
            focusedRule = rule;
            detail = target;
            selectedGuid = target.Guid;
            selectedEdgeId = null;
            proxyEdgeIds = null;
            TemporaryCards(out _, out var child);
            selectedObjectKey = target.IsScene ? null : child?.ViewKey ?? target.ViewKey;
            string key = selectedObjectKey ?? selectedGuid;
            RenderNodes();
            viewport.SetSelection(key);
            if (!viewport.FrameKeys(new[] { key }, out bool clipped)) { Restore(state); return; }
            Push(state);
            DrawInspector();
            ((ScrollView)inspector).scrollOffset = Vector2.zero;
            if (clipped) message.text = "Target exceeds the view at minimum zoom.";
        }

        void DrawDetail()
        {
            Note(detail.Title);
            Note(detail.Path);
            Note(detail.Hierarchy);
            Copyable(detail.Instance ?? detail.SceneId);
            Copyable(detail.NodeId ?? detail.Global ?? detail.Guid);
            if (!detail.IsScene && !detail.Managed && detail.Global == null && !detail.Live)
            {
                Note("Read only. No persistent object ID. Refresh after opening the scene.");
                return;
            }
            if (!detail.Registered)
            {
                Note("Register the scene in Game Setup before editing.");
                inspector.Add(new Button(GameSetupWindow.Open) { text = "Game Setup" });
                return;
            }
            if (editing)
            {
                try
                {
                    var live = ResolveTarget(detail);
                    if (live?.Live == true)
                    {
                        DrawEditing(live);
                        return;
                    }
                }
                catch (InvalidOperationException ex) { Note(ex.Message); }
                editing = false;
                Note("Target changed. Refresh and search again.");
            }
            inspector.Add(new Button(() => OpenDetail(guid => SceneAssetCommands.OpenAdditive(guid))) { text = "Open for Editing" });
        }

        GameObject LiveObject(CanvasResult target) =>
            ObjectAuthoring.ReadGameplayObjects(SceneManager.GetSceneByPath(target.Path), workspace.Game)
                .SingleOrDefault(go => go.GetInstanceID().ToString() == target.ViewKey);

        void DrawEditing(CanvasResult target)
        {
            var item = LiveObject(target);
            if (!item) { Note("Target is no longer available."); return; }
            inspector.Add(new Button(() => Selection.activeGameObject = item) { text = "Edit Instance" });
            var identity = item.GetComponent<AdventureObjectIdentity>();
            var rules = identity ? RuleAuthoring.FindBinding(identity)?.RuleSet : null;
            if (!string.IsNullOrEmpty(focusedRule) && (!rules ||
                !detail.Rules.Any(r => r.Rule == focusedRule && r.Set == rules.RuleSetId &&
                    r.Asset == AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(rules)))))
            {
                Note("Rule owner changed. Validate again.");
                return;
            }
            if (rules && Same(rules.OwnerObjectId, target.Instance))
                RuleInspector.Draw(inspector, rules, () => { MarkOutdated(); QueueObjectRefresh(); },
                    DrawRulePort, workspace.Game?.ContentConfig, focusedRule, ShowRuleUsages, focusField,
                    Usages, ScanUsages, ShowRelations, SceneForRules(target.Guid),
                    loc => { focusField = loc; focusedRule = loc.RuleId; }, workspace.Game);
        }

        internal void OpenDetail(Func<string, CommandResult<string>> open)
        {
            try
            {
                if (!detail.Registered || ResolveTarget(detail, verifyClosed: true) == null) { message.text = "Target changed. Refresh and search again."; return; }
                var command = open(detail.Guid);
                if (command.Status == CommandStatus.Cancelled) return;
                if (command.Status != CommandStatus.Success) { message.text = command.Diagnostic?.Message ?? command.Status.ToString(); return; }
                var target = ResolveTarget(detail);
                if (target == null || !target.Live) { message.text = "Identity mismatch. Refresh and search again."; return; }
                if (target.IsScene) { Selection.activeObject = AssetDatabase.LoadAssetAtPath<SceneAsset>(target.Path); return; }
                var item = LiveObject(target);
                if (!item) { message.text = "Target no longer available. Refresh."; return; }
                Selection.activeGameObject = item;
                EditorGUIUtility.PingObject(item);
                editing = true;
                DrawInspector();
            }
            catch (Exception ex) { message.text = ex.Message; }
        }
    }
}
