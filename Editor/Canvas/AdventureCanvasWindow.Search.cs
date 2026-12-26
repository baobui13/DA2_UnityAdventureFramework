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
            more.menu.AppendAction("Edges", _ => ShowEdges());
            more.menu.AppendAction("Frame Selection", _ => FrameSelection(), _ =>
                frameButton.enabledSelf ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            more.menu.AppendAction("Frame All", _ => FrameCurrentGraph());
            more.menu.AppendAction("Refresh", _ => Refresh());
            toolbar.Add(more);
            toolbar.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (evt.target != toolbar) return;
                bool compact = evt.newRect.width < 1080;
                more.style.display = compact ? DisplayStyle.Flex : DisplayStyle.None;
                foreach (var control in secondary) control.style.display = compact ? DisplayStyle.None : DisplayStyle.Flex;
                foreach (var button in toolbar.Children().OfType<ToolbarButton>())
                    if (button.text is "Frame Selection" or "Frame All" or "Refresh")
                        button.style.display = evt.newRect.width < 760 ? DisplayStyle.None : DisplayStyle.Flex;
            });
        }

        void ResetSearch()
        {
            sourceKey = CanvasSearch.Source(workspace);
            Report = null;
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
            scan?.Invalidate(guid);
            if (scan != null && !scan.Current) ResetSearch();
        }

        void ReadVisible()
        {
            if (sourceKey != CanvasSearch.Source(workspace)) ResetSearch();
            var previous = visibleRows.Where(r => !r.IsScene && r.NodeId != null).ToLookup(r => (r.Guid, r.NodeId));
            visibleRows.Clear();
            foreach (var scene in workspace.Nodes.Where(n => !workspace.IsHidden(n.SceneGuid)))
            {
                var live = SceneManager.GetSceneByPath(scene.AssetPath);
                var reg = workspace.Game ? workspace.Game.Scenes.FirstOrDefault(r => Same(r?.UnityGuid, scene.SceneGuid)) : null;
                visibleRows.Add(new CanvasResult { Guid = scene.SceneGuid, SceneId = reg?.SceneId.ToString(),
                    Path = scene.AssetPath, Hierarchy = scene.AssetPath, Title = scene.Title, NodeId = scene.NodeId,
                    Registered = reg != null, IsScene = true, Live = SceneCatalog.IsLoadedScene(live) });
                if (!objectGroups.TryGetValue(scene.SceneGuid, out var nodes)) continue;
                if (SceneCatalog.IsLoadedScene(live))
                {
                    try
                    {
                        var rows = CanvasSearch.Read(workspace, live, scene.SceneGuid).Skip(1).ToDictionary(r => r.ViewKey);
                        foreach (var node in nodes)
                            if (rows.TryGetValue(node.ViewKey, out var row))
                            {
                                row.NodeId = node.NodeId;
                                visibleRows.Add(row);
                            }
                    }
                    catch (InvalidOperationException ex) { message.text = ex.Message; }
                }
                else
                    foreach (var node in nodes)
                    {
                        var cached = previous[(scene.SceneGuid, node.NodeId)].FirstOrDefault();
                        bool managed = ObjectAuthoring.IsValidId(node.LayoutId);
                        visibleRows.Add(cached ?? new CanvasResult { Guid = scene.SceneGuid, Path = scene.AssetPath,
                            SceneId = reg?.SceneId.ToString(), Title = node.Title, Hierarchy = node.Title,
                            NodeId = node.NodeId, LayoutId = node.LayoutId, Registered = reg != null,
                            Managed = managed, Instance = managed ? node.LayoutId : null,
                            Global = node.LayoutId?.StartsWith("unity:", StringComparison.Ordinal) == true
                                ? node.LayoutId.Substring(6) : null, Order = visibleRows.Count });
                    }
            }
            if ((locating != null || whole && !showingReport && !string.IsNullOrWhiteSpace(search.value)) && !stopped) BeginScan();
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
                ResetSearch();
                QueueSceneRefresh();
                return;
            }
            if (refreshQueued || viewport == null || viewport.IsGesturing) return;
            if (pendingNavigation is { } request && viewport.Ready)
                Navigate(request.Row, request.Rule);
            if (scan == null) return;
            if (!scan.Running)
            {
                if (locating != null && !stopped && scan.Errors.Count == 0) FinishLocate();
                return;
            }
            scan.Step();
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
