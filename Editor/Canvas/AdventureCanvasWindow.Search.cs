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
        readonly List<CanvasResult> visibleRows = new();
        string sourceKey;
        CanvasSearch scan;
        ToolbarMenu scopeMenu;
        bool whole, stopped;
        int page;
        CanvasResult detail;

        void AddOverflow(Toolbar toolbar)
        {
            var more = new ToolbarMenu { text = "More", focusable = true };
            var secondary = toolbar.Children().Where(c => c == snap || c == zoomLabel ||
                c is ToolbarButton { text: "New Scene" or "Reset Local Preferences" or "Edges" }).ToArray();
            more.menu.AppendAction("New Scene", _ => CreateScene());
            more.menu.AppendAction("Reset Local Preferences", _ => CanvasPreferences.Reset(() => workspace));
            more.menu.AppendAction("Snap", _ => snap.value = !snap.value,
                _ => snap.value ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            more.menu.AppendAction("Find Usages", _ => ShowUsages(new ReferenceKey(default, usageKind, usageId, usageOwner)));
            more.menu.AppendAction("Edges", _ => ShowEdges());
            more.menu.AppendAction("Frame Selection", _ => FrameSelection(), _ =>
                frameButton.enabledSelf ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            more.menu.AppendAction("Frame All", _ => FrameCurrentGraph());
            more.menu.AppendAction("Refresh", _ => Refresh());
            more.menu.AppendAction("Filters", _ => filterButton.value = !filterButton.value);
            more.menu.AppendAction("Clear Filters", _ => ClearFilters());
            more.menu.AppendAction("Validate", _ => ValidatePreview());
            toolbar.Add(more);
            toolbar.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.target != toolbar) return;
                bool compact = evt.newRect.width < 1220;
                more.style.display = compact ? DisplayStyle.Flex : DisplayStyle.None;
                foreach (var control in secondary) control.style.display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                foreach (var button in toolbar.Children().OfType<ToolbarButton>())
                    if (button.text is "Frame Selection" or "Frame All" or "Refresh")
                        button.style.display = evt.newRect.width < 860 ? DisplayStyle.None : DisplayStyle.Flex;
            });
        }

        void ResetSearch()
        {
            sourceKey = CanvasSearch.Source(workspace);
            Report = null;
            filters = default;
            retainedSelection = null;
            showingReport = false;
            locating = null;
            focusedRule = null;
            editing = false;
            pendingNavigation = null;
            history.Clear();
            scan?.Stop();
            scan = null;
            detail = null;
            page = 0;
            stopped = whole = false;
            search?.SetValueWithoutNotify("");
            if (scopeMenu != null) scopeMenu.text = "Current Canvas";
        }

        void InvalidateSearch(string guid)
        {
            if (!string.IsNullOrEmpty(guid)) Usages.Invalidate();
            scan?.Invalidate(guid);
            if (scan != null && !scan.Current) ResetSearch();
        }

        void ReadVisible()
        {
            if (sourceKey != CanvasSearch.Source(workspace)) ResetSearch();
            liveRows.Clear();
            foreach (var scene in workspace.Nodes)
            {
                var live = SceneManager.GetSceneByPath(scene.AssetPath);
                if (!SceneCatalog.IsLoadedScene(live)) continue;
                try { liveRows.AddRange(CanvasSearch.Read(workspace, live, scene.SceneGuid)); }
                catch (InvalidOperationException ex) { message.text = ex.Message; }
            }
            UpdateSummaries();
            if ((locating != null || whole && !showingReport && !string.IsNullOrWhiteSpace(search.value)) && !stopped) BeginScan();
        }

        readonly List<CanvasResult> liveRows = new();
        readonly List<CanvasResult> allRows = new();
        readonly Dictionary<string, CanvasResult> summaries = new();

        void UpdateSummaries()
        {
            allRows.Clear();
            allRows.AddRange(liveRows);
            var loaded = liveRows.Select(r => r.Guid).ToHashSet();
            if (scan != null) allRows.AddRange(scan.Rows.Where(r => !loaded.Contains(r.Guid)));
            var read = allRows.Select(r => r.Guid).ToHashSet();
            foreach (var scene in workspace.Nodes.Where(n => !read.Contains(n.SceneGuid)))
            {
                var reg = workspace.Game ? workspace.Game.Scenes.FirstOrDefault(r => Same(r?.UnityGuid, scene.SceneGuid)) : null;
                allRows.Add(new CanvasResult { Guid = scene.SceneGuid, SceneId = reg?.SceneId.ToString(),
                    Path = scene.AssetPath, Hierarchy = scene.AssetPath, Title = scene.Title, NodeId = scene.NodeId,
                    Entry = reg != null && reg.SceneId == workspace.Game.EntrySceneId,
                    Registered = reg != null, IsScene = true, Unread = true });
            }
            summaries.Clear();
            foreach (var row in allRows)
                if (row.IsScene || row.Live) summaries[row.IsScene ? row.Guid : row.ViewKey] = row;
            var saved = allRows.Where(r => !r.IsScene && !r.Live).ToLookup(r => (r.Guid, r.LayoutId));
            var projected = objectCatalog.KnownNodes.Where(n => !objectGroups.ContainsKey(n.SceneGuid))
                .Concat(objectGroups.Values.SelectMany(group => group));
            foreach (var node in projected)
            {
                if (summaries.TryGetValue(node.ViewKey, out var live)) { live.NodeId = node.NodeId; continue; }
                var row = saved[(node.SceneGuid, node.LayoutId)].FirstOrDefault();
                if (row == null && summaries.TryGetValue(node.SceneGuid, out var parent) && parent.Unread)
                {
                    bool managed = ObjectAuthoring.IsValidId(node.LayoutId);
                    row = new CanvasResult { Guid = parent.Guid, Path = parent.Path, SceneId = parent.SceneId,
                        Title = node.Title, Hierarchy = node.Title, NodeId = node.NodeId, LayoutId = node.LayoutId,
                        Registered = parent.Registered, Managed = managed, Instance = managed ? node.LayoutId : null,
                        Global = node.LayoutId?.StartsWith("unity:", StringComparison.Ordinal) == true
                            ? node.LayoutId.Substring(6) : null, Unread = true };
                    allRows.Add(row);
                }
                if (row != null) summaries[node.ViewKey] = row;
            }
            CanvasSearch.Summarize(allRows, Report, Outdated);
            viewport.Summaries = summaries;
        }

        internal void ChangeScopeMode(bool value)
        {
            whole = value;
            scopeMenu.text = whole ? "Whole Workspace" : "Current Canvas";
            stopped = false;
            ChangeSearch();
        }

        void ChangeSearch()
        {
            showUsages = false;
            showingReport = false;
            locating = null;
            ClearDetail();
            page = 0;
            ((ScrollView)inspector).scrollOffset = Vector2.zero;
            if (!whole || string.IsNullOrWhiteSpace(search.value)) { scan?.Stop(); stopped = false; }
            else if (!stopped && scan == null) BeginScan();
            else if (!stopped && !scan.Running && scan.Processed < scan.Total) scan.Start();
            DrawInspector();
        }

        void BeginScan()
        {
            if (!workspace || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (scan == null || !scan.Current) scan = new CanvasSearch(workspace);
            stopped = false;
            scan.Start();
        }

        void TickSearch()
        {
            if (workspace && sourceKey != CanvasSearch.Source(workspace))
            {
                ResetUsages();
                ResetSearch();
                QueueSceneRefresh();
                return;
            }
            if (viewport == null || viewport.IsGesturing || operationDepth != 0) return;
            // A validation edit may queue a refresh before the next search step.
            // Drain it once on update even when the window has no repaint pending.
            if (refreshQueued)
            {
                EditorApplication.delayCall -= ProcessRefresh;
                ProcessRefresh();
                return;
            }
            if (Usages.Running) { TickUsages(); return; }
            if (pendingNavigation is { } request && viewport.Ready)
                Navigate(request.Row, request.Rule, request.Field);
            if (scan == null) return;
            if (!scan.Running)
            {
                if (locating != null && !stopped && scan.Errors.Count == 0) FinishLocate();
                return;
            }
            scan.Step();
            UpdateSummaries();
            RenderNodes();
            if (!scan.Running && scan.Processed < scan.Total) stopped = true;
            if (locating != null && !scan.Running && !stopped) FinishLocate();
            else if (detail == null) DrawInspector();
        }

        void Progress()
        {
            if (scan == null) return;
            inspector.Add(new Label($"{scan.Processed}/{scan.Total} scenes · {scan.Errors.Count} errors"));
            if (scan.Running)
                inspector.Add(new Button(() => { stopped = true; scan.Stop(); DrawInspector(); }) { text = "Stop" });
            else if (stopped || scan.Errors.Count > 0)
                inspector.Add(new Button(() => { BeginScan(); DrawInspector(); }) { text = "Retry" });
            foreach (var error in scan.Errors)
                Note($"{AssetDatabase.GUIDToAssetPath(error.Key)} ({error.Key}) · {error.Value}");
        }

        void Note(string text) => inspector.Add(new Label(text) { style = { whiteSpace = WhiteSpace.Normal } });

        void Pagination(int count)
        {
            int last = Mathf.Max(0, (count - 1) / CanvasSearch.PageSize);
            page = Mathf.Clamp(page, 0, last);
            var bar = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            void Add(string text, int delta, bool enabled)
            {
                var button = new Button(() =>
                {
                    page += delta;
                    ((ScrollView)inspector).scrollOffset = Vector2.zero;
                    DrawInspector();
                }) { text = text };
                button.SetEnabled(enabled);
                bar.Add(button);
            }
            Add("Previous", -1, page > 0);
            bar.Add(new Label($"{page + 1} / {last + 1}"));
            Add("Next", 1, page < last);
            inspector.Add(bar);
        }

        void Copyable(string text)
        {
            if (!string.IsNullOrEmpty(text)) inspector.Add(new TextField { value = text, isReadOnly = true });
        }

        void DrawSearchResults(string text)
        {
            Note(whole ? "Whole Workspace · ignores filters" : "Current Canvas");
            if (whole) Progress();
            var matches = CanvasSearch.Match(whole ? scan?.Rows ?? Enumerable.Empty<CanvasResult>() : visibleRows, text);
            Note($"{matches.Length} matches");
            Pagination(matches.Length);
            foreach (var row in CanvasSearch.Page(matches, page))
            {
                inspector.Add(new Button(() => Navigate(row)) { text = row.Title, userData = row.Key });
                Note(row.IsScene ? row.Path : $"{row.Path} · {row.Hierarchy}");
                Copyable(string.IsNullOrEmpty(row.Instance) ? row.SceneId : row.Instance);
                Copyable(row.NodeId ?? row.Global ?? row.Guid);
            }
        }

    }
}
