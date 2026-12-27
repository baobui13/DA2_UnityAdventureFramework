using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal interface ICanvasNode
    {
        string ViewKey { get; }
        string NodeId { get; }
        string SubjectKey { get; }
        string ParentNodeId { get; }
        CanvasNodeKind Kind { get; }
        string Title { get; }
        string Subtitle { get; }
        string Tooltip { get; }
        bool HasWarning { get; }
        bool CanEditLayout { get; }
        Rect Layout { get; }
    }

    internal readonly struct CanvasLayoutChange
    {
        public ICanvasNode Node { get; }
        public Rect Layout { get; }
        public bool ExpandedResize { get; }

        public CanvasLayoutChange(ICanvasNode node, Rect layout, bool expandedResize = false)
        {
            Node = node;
            Layout = layout;
            ExpandedResize = expandedResize;
        }
    }

    internal sealed class CanvasPreviewCache
    {
        private sealed class Entry
        {
            internal double started;
            internal int used;
            internal Texture2D texture;
            internal bool pending;
        }

        private readonly Dictionary<(string, long), Entry> entries = new();
        private int tick;
        internal int Count => entries.Count;
        internal int Requests { get; private set; }
        internal Func<UnityEngine.Object, Texture2D> Load = AssetPreview.GetAssetPreview;
        internal Func<UnityEngine.Object, bool> Loading = asset => AssetPreview.IsLoadingAssetPreview(asset.GetInstanceID());

        internal void Clear() => entries.Clear();

        internal Texture2D Get(UnityEngine.Object asset, double now, out bool pending, bool retryOnly = false)
        {
            pending = false;
            if (!asset || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long local))
                return null;
            var key = (guid, local);
            if (!entries.TryGetValue(key, out var entry))
            {
                // Polling must not reinsert evicted requests and restart their timeout.
                if (retryOnly) return null;
                if (entries.Count >= 64) entries.Remove(entries.OrderBy(pair => pair.Value.used).First().Key);
                entries.Add(key, entry = new Entry { started = now, pending = true });
            }
            entry.used = ++tick;
            if (entry.pending && now - entry.started >= 2) entry.pending = false;
            if (entry.pending)
            {
                Requests++;
                entry.texture = Load(asset);
                entry.pending = !entry.texture && Loading(asset);
            }
            pending = entry.pending;
            return entry.texture;
        }
    }

    internal sealed class CanvasViewport : VisualElement
    {
        internal IReadOnlyDictionary<string, CanvasResult> Summaries = new Dictionary<string, CanvasResult>();
        internal event Action<string, string> IndicatorClicked;
        // Keep temporary diagrams outside the transformed graph and its gesture handlers.
        internal static ScrollView OpenDiagram(VisualElement root, string title)
        {
            root.Q("canvas-diagram")?.RemoveFromHierarchy();
            var layer = new VisualElement { name = "canvas-diagram", focusable = true };
            layer.style.position = Position.Absolute;
            layer.style.top = layer.style.bottom = layer.style.left = layer.style.right = 0;
            layer.AddToClassList("adventure-diagram");
            var close = new Button(layer.RemoveFromHierarchy) { text = "Close  ·  " + title, name = "close-diagram" };
            layer.Add(close);
            var scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal);
            layer.Add(scroll);
            layer.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Escape) layer.RemoveFromHierarchy();
                e.StopPropagation();
            });
            root.Add(layer);
            close.Focus();
            return scroll;
        }

        private enum Gesture { None, Pan, Move, Resize, Marquee, Link }

        private sealed class Card
        {
            public ICanvasNode Node;
            public VisualElement Element;
            public Label Title;
            public Label Status, Badge;
            public Image Thumbnail;
            public bool PreviewPending;
            public VisualElement Indicators;
            public CanvasResult Summary;
            public Card Parent;
            public Rect Display;
            public Rect Minimum;
            public Vector2 Offset;
            public bool Expanded;
            public bool HasToggle;
            public bool HasGrip;
            public Rect World => Parent == null ? Display : new Rect(Display.position + Parent.Display.position, Display.size);
        }

        private readonly struct CardLayout
        {
            public readonly ICanvasNode Node;
            public readonly string ParentKey;
            public readonly Rect Bounds;
            public readonly Rect Minimum;
            public readonly Vector2 Offset;
            public readonly bool Expanded;

            public CardLayout(ICanvasNode node, Rect bounds, string parentKey = null, Vector2 offset = default,
                Rect minimum = default, bool expanded = false)
            {
                Node = node;
                Bounds = bounds;
                ParentKey = parentKey;
                Offset = offset;
                Minimum = minimum;
                Expanded = expanded;
            }

            public bool Matches(Card card, bool hasToggle) => Node.ViewKey == card.Node.ViewKey &&
                Node.Kind == card.Node.Kind && ParentKey == card.Parent?.Node.ViewKey &&
                Expanded == card.Expanded && Node.CanEditLayout == card.HasGrip && hasToggle == card.HasToggle;
        }

        internal const float MinimumZoom = 0.25f;
        internal const float MaximumZoom = 2f;
        internal const float GridSpacing = 16f;
        private const int EdgesPerMesh = 32;
        private static readonly Vector2 MinimumNodeSize = new(120, 64);
        private static readonly Vector2 FrameInset = new(32, 96);
        private static readonly Vector2 FramePadding = new(32, 32);

        private readonly VisualElement content = new();
        private readonly VisualElement edgeLayer = new();
        private readonly List<VisualElement> edgeMeshes = new();
        private readonly VisualElement marquee = new();
        private readonly Dictionary<string, Card> cards = new(StringComparer.Ordinal);
        private readonly List<Card> cardOrder = new();
        private readonly List<CardLayout> cardLayouts = new();
        private readonly HashSet<string> selection = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Rect> anchors = new(StringComparer.Ordinal);
        private readonly HashSet<Card> previewCards = new();
        private readonly List<int> previewEdges = new();
        private readonly List<CanvasEdgeVisual> visuals = new();
        private readonly Dictionary<string, string> proxies = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<CanvasEdge>> proxyEdges = new(StringComparer.Ordinal);
        private readonly List<Button> proxyButtons = new();
        private readonly HashSet<Card> resizedFrames = new();
        private IReadOnlyList<CanvasEdge> edges = Array.Empty<CanvasEdge>();
        private Action<string> toggleScene;
        private (Card card, Rect layout, Rect parentLayout)[] moving = Array.Empty<(Card, Rect, Rect)>();
        private CanvasLayoutChange[] preview = Array.Empty<CanvasLayoutChange>();
        private string primary;
        private string selectedEdge;
        private Gesture gesture;
        private int pointerId = -1;
        private int button;
        private Vector2 start;
        private Vector2 initialPan;
        private bool space;
        private bool extendMarquee;
        private Vector2 pan;
        private bool dense = true;
        private float zoom = 1f;

        internal event Action<string> SelectionChanged;
        internal event Action<string> EdgeSelected;
        internal event Action<IReadOnlyList<CanvasEdge>> ProxySelected;
        internal event Action<string> NodeActivated;
        internal event Action<string> EditRequested;
        internal event Action<ICanvasNode, ICanvasNode> LinkRequested;
        private ICanvasNode linkSource;
        private Action<ICanvasNode> ruleDrop;

        internal void BeginRuleLink(PointerDownEvent evt, Action<ICanvasNode> drop)
        {
            if (evt.button != 0 || IsGesturing || !SceneAssetCommands.CanEdit) return;
            ruleDrop = drop;
            Begin(evt, Gesture.Link);
            wireEnd = start;
            wire.MarkDirtyRepaint();
        }
        private readonly VisualElement wire = new() { pickingMode = PickingMode.Ignore };
        private Vector2 wireEnd;

        internal bool TryHeader(string key, out Rect header)
        {
            header = default;
            if (key == null || !cards.TryGetValue(key, out var card)) return false;
            header = new Rect(GraphToView(card.World.position), new Vector2(card.World.width, 32) * zoom);
            return true;
        }
        internal event Action<IReadOnlyList<CanvasLayoutChange>> LayoutCommitted;
        internal event Action<DropdownMenu, ICanvasNode, Vector2> ContextMenuRequested;
        internal event Action<float> ZoomChanged;
        internal event Action<Vector2, float> ViewCommitted;

        internal bool RequireBothEndpoints { get; set; }
        internal CanvasWorkspace Workspace { get; set; }
        internal ICanvasNode[] Targets(ICanvasNode item) => selection.Contains(item.ViewKey)
            ? cardOrder.Where(c => selection.Contains(c.Node.ViewKey)).Select(c => c.Node).ToArray()
            : new[] { item };

        internal bool Snap { get; set; }
        internal bool IsGesturing => gesture != Gesture.None;
        internal IReadOnlyList<CanvasEdgeVisual> EdgeVisuals => visuals;
        internal IReadOnlyCollection<string> Selection => selection;

        internal readonly CanvasPreviewCache Previews = new();
        private IVisualElementScheduledItem previewUpdate;
        private bool showThumbnails;
        internal bool ShowThumbnails
        {
            get => showThumbnails;
            set
            {
                if (value == showThumbnails) return;
                showThumbnails = value;
                ClearThumbnails();
                QueueThumbnails();
            }
        }

        private static void HideThumbnail(Card card)
        {
            card.PreviewPending = false;
            if (card.Thumbnail == null) return;
            card.Thumbnail.image = null;
            card.Thumbnail.style.display = DisplayStyle.None;
        }

        internal void ClearThumbnails()
        {
            previewUpdate?.Pause();
            previewUpdate = null;
            Previews.Clear();
            foreach (var card in cardOrder) HideThumbnail(card);
        }

        private void QueueThumbnails(long delay = 0)
        {
            if (!showThumbnails || !dense || IsGesturing) return;
            if (previewUpdate != null)
            {
                if (delay > 0) return;
                previewUpdate.Pause();
            }
            previewUpdate = schedule.Execute(() =>
            {
                previewUpdate = null;
                if (!IsGesturing) UpdateThumbnails(retryOnly: delay > 0);
            }).StartingIn(delay);
        }

        internal static UnityEngine.Object PreviewSource(ObjectGraphNode child)
        {
            if (!child.Target) return null;
            var renderer = child.Target.GetComponent<SpriteRenderer>();
            if (renderer && renderer.sprite) return renderer.sprite;
            return PrefabUtility.GetCorrespondingObjectFromSource(child.Target);
        }

        internal void UpdateThumbnails(bool retryOnly = false)
        {
            if (!showThumbnails || !dense || !Ready || IsGesturing) return;
            var visible = VisibleGraph;
            var resolved = new Dictionary<UnityEngine.Object, (Texture2D texture, bool pending)>();
            bool retry = false;
            double now = EditorApplication.timeSinceStartup;
            foreach (var card in cardOrder)
            {
                if (retryOnly && !card.PreviewPending) continue;
                card.PreviewPending = false;
                if (card.Display.width < 212 || card.Display.height < 96 ||
                    !visible.Overlaps(card.World) || card.Node is not (SceneNode or ObjectGraphNode))
                {
                    HideThumbnail(card);
                    continue;
                }

                Texture2D texture = null;
                if (card.Node is SceneNode scene && Workspace)
                    texture = Workspace.GetAnnotation(scene.SceneGuid)?.image;
                else if (card.Node is ObjectGraphNode child)
                {
                    var source = PreviewSource(child);
                    if (source)
                    {
                        if (!resolved.TryGetValue(source, out var result))
                        {
                            result.texture = Previews.Get(source, now, out result.pending, retryOnly);
                            resolved.Add(source, result);
                        }
                        texture = result.texture;
                        card.PreviewPending = result.pending;
                        retry |= result.pending;
                    }
                }
                if (card.Thumbnail == null)
                {
                    var image = new Image { name = "node-thumbnail", pickingMode = PickingMode.Ignore };
                    image.style.width = image.style.height = 28;
                    image.style.alignSelf = Align.Center;
                    image.style.flexShrink = 0;
                    card.Title.parent.Insert(0, image);
                    card.Thumbnail = image;
                }
                card.Thumbnail.style.display = DisplayStyle.Flex;
                card.Thumbnail.image = texture ? texture :
                    EditorGUIUtility.IconContent(card.Node is SceneNode ? "SceneAsset Icon" : "GameObject Icon").image;
            }
            if (retry) QueueThumbnails(100);
        }

        private readonly VisualElement minimap = new() { name = "canvas-minimap" };
        internal event Action<Vector2, float> ViewRequested;
        internal event Action<int> LockedSkipped;
        internal bool ShowMap
        {
            get => minimap.style.display.value == DisplayStyle.Flex;
            set => minimap.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private Rect VisibleGraph => new(ViewToGraph(Vector2.zero), layout.size / zoom);

        private (Vector2 origin, float scale) MapTransform()
        {
            Rect view = VisibleGraph;
            Vector2 min = view.min, max = view.max;
            foreach (var card in cardOrder)
            {
                min = Vector2.Min(min, card.World.min);
                max = Vector2.Max(max, card.World.max);
            }
            Vector2 size = minimap.layout.size;
            float scale = Mathf.Min((size.x - 10) / (max.x - min.x), (size.y - 10) / (max.y - min.y));
            return ((size - (max + min) * scale) * .5f, scale);
        }

        private void DrawMap(MeshGenerationContext context)
        {
            if (!Ready || cardOrder.Count == 0) return;
            var (origin, scale) = MapTransform();
            var pen = context.painter2D;
            void Box(Rect rect, bool frame)
            {
                var a = origin + rect.min * scale;
                var b = origin + rect.max * scale;
                pen.BeginPath();
                pen.MoveTo(a);
                pen.LineTo(new Vector2(b.x, a.y));
                pen.LineTo(b);
                pen.LineTo(new Vector2(a.x, b.y));
                pen.ClosePath();
                if (frame) pen.Stroke();
                else pen.Fill();
            }
            foreach (var card in cardOrder)
            {
                pen.fillColor = card.Parent == null ? new Color(.24f, .39f, .52f) : new Color(.55f, .78f, .89f);
                Box(card.World, false);
            }
            pen.strokeColor = Color.white;
            pen.lineWidth = 1.5f;
            Box(VisibleGraph, true);
        }

        public CanvasViewport()
        {
            AddToClassList("adventure-viewport");
            focusable = true;
            generateVisualContent += DrawGrid;

            content.AddToClassList("adventure-content");
            content.pickingMode = PickingMode.Ignore;
            content.style.transformOrigin = new TransformOrigin(0, 0, 0);
            Add(content);
            edgeLayer.AddToClassList("adventure-content");
            edgeLayer.pickingMode = PickingMode.Ignore;
            content.Add(edgeLayer);

            marquee.AddToClassList("adventure-marquee");
            marquee.pickingMode = PickingMode.Ignore;
            marquee.style.display = DisplayStyle.None;
            Add(marquee);
            wire.AddToClassList("adventure-content");
            wire.generateVisualContent += context =>
            {
                if (gesture != Gesture.Link) return;
                var pen = context.painter2D;
                pen.strokeColor = ruleDrop != null
                    ? new Color32(89, 224, 193, 255) : new Color32(142, 167, 255, 255);
                pen.lineWidth = 3;
                pen.BeginPath();
                pen.MoveTo(start);
                pen.BezierCurveTo(start + Vector2.right * 60, wireEnd - Vector2.right * 60, wireEnd);
                pen.Stroke();
            };
            Add(wire);
            ShowMap = false;
            minimap.SetEnabled(false);
            minimap.style.position = Position.Absolute;
            minimap.style.right = minimap.style.bottom = 12;
            minimap.style.width = 180;
            minimap.style.height = 116;
            minimap.style.backgroundColor = new Color(.06f, .08f, .11f, .92f);
            minimap.generateVisualContent += DrawMap;
            RegisterCallback<GeometryChangedEvent>(_ => minimap.MarkDirtyRepaint());
            Add(minimap);
            RegisterCallback<GeometryChangedEvent>(_ => QueueThumbnails());
            RegisterCallback<DetachFromPanelEvent>(_ => ClearThumbnails());
            RegisterCallback<AttachToPanelEvent>(_ => QueueThumbnails());

            RegisterCallback<ContextualMenuPopulateEvent>(PopulateContextMenu);
            RegisterCallback<PointerUpEvent>(OpenContextMenu, TrickleDown.TrickleDown);
            RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<TooltipEvent>(evt =>
            {
                if (IsGesturing || DescribeEdge == null || !float.IsFinite(hoverPoint.x)) return;
                var hits = PickEdges(this.WorldToLocal(hoverPoint));
                if (hits.Count == 0) return;
                evt.tooltip = string.Join("\n", hits.Select(DescribeEdge));
                evt.rect = new Rect(hoverPoint, Vector2.one);
                evt.StopPropagation();
            });
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerCaptureOutEvent>(evt =>
            {
                if (evt.target == this && evt.pointerId == pointerId)
                    EndGesture(false);
            });
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(OnKeyDown);
            RegisterCallback<KeyUpEvent>(evt => { if (evt.keyCode == KeyCode.Space) space = false; });
            RegisterCallback<FocusOutEvent>(evt =>
            {
                if (evt.relatedTarget is not VisualElement next || (next != this && !Contains(next)))
                    LoseFocus();
            });
            RegisterCallback<DetachFromPanelEvent>(_ => LoseFocus());
        }

        public void SetNodes(IReadOnlyList<SceneNode> nodes, string selected,
            IReadOnlyDictionary<string, IReadOnlyList<ICanvasNode>> groups, Action<string> toggle,
            IReadOnlyList<CanvasEdge> projectedEdges, IReadOnlyDictionary<string, string> collapsedChildren,
            ICanvasNode temporary = null, ICanvasNode childCard = null, Func<string, bool> includeChild = null)
        {
            CancelGesture();
            toggleScene = toggle;

            proxies.Clear();
            foreach (var pair in collapsedChildren)
                proxies.Add(pair.Key, pair.Value);

            cardLayouts.Clear();
            foreach (var scene in nodes)
            {
                if (!groups.TryGetValue(scene.SceneGuid, out var children))
                    continue;

                // Hidden siblings still determine the local origin and minimum frame size.
                Rect minimum = GetFrameBounds(scene.Layout, children, out Vector2 offset);
                var bounds = new Rect(minimum.position, Vector2.Max(minimum.size, scene.ExpandedSize));
                cardLayouts.Add(new CardLayout(scene, bounds, minimum: minimum, expanded: true));
                foreach (var child in children)
                {
                    if (includeChild != null && !includeChild(child.ViewKey)) continue;
                    var layout = child.Layout;
                    layout.position += offset;
                    cardLayouts.Add(new CardLayout(child, layout, scene.ViewKey, offset));
                }
            }

            foreach (var scene in nodes)
                if (!groups.ContainsKey(scene.SceneGuid))
                    cardLayouts.Add(new CardLayout(scene, scene.Layout));

            if (temporary != null)
            {
                if (childCard == null) cardLayouts.Add(new CardLayout(temporary, temporary.Layout));
                else
                {
                    var bounds = GetFrameBounds(temporary.Layout, new[] { childCard }, out var offset);
                    cardLayouts.Add(new CardLayout(temporary, bounds, minimum: bounds, expanded: true));
                    var rect = childCard.Layout;
                    rect.position += offset;
                    cardLayouts.Add(new CardLayout(childCard, rect, temporary.ViewKey, offset));
                }
            }

            if (CanReuseCards())
            {
                for (int i = 0; i < cardLayouts.Count; i++)
                    RefreshCard(cardOrder[i], cardLayouts[i]);
            }
            else
            {
                foreach (var card in cardOrder)
                    if (card.Parent == null)
                        card.Element.RemoveFromHierarchy();
                cards.Clear();
                cardOrder.Clear();
                foreach (var layout in cardLayouts)
                    AddCard(layout);
                edgeLayer.BringToFront();
            }
            cardLayouts.Clear();

            selection.IntersectWith(cards.Keys);
            if (primary != selected && selected != null && cards.ContainsKey(selected))
            {
                selection.Clear();
                selection.Add(selected);
            }
            primary = selected != null && selection.Contains(selected) ? selected : selection.FirstOrDefault();
            DrawSelection();
            SetEdges(projectedEdges);
            minimap.SetEnabled(cardOrder.Count > 0);
            QueueThumbnails();
            if (ShowMap) minimap.MarkDirtyRepaint();
        }

        private bool CanReuseCards()
        {
            if (cardLayouts.Count != cardOrder.Count)
                return false;
            for (int i = 0; i < cardLayouts.Count; i++)
            {
                var layout = cardLayouts[i];
                if (!layout.Matches(cardOrder[i], HasToggle(layout)))
                    return false;
            }
            return true;
        }

        private bool HasToggle(CardLayout layout) =>
            layout.ParentKey == null && toggleScene != null && layout.Node.CanEditLayout && !layout.Node.HasWarning;

        internal static Rect GetFrameBounds(Rect scene, IReadOnlyList<ICanvasNode> children, out Vector2 offset)
        {
            var minimum = Vector2.zero;
            var maximum = Vector2.zero;
            foreach (var child in children)
            {
                minimum = Vector2.Min(minimum, child.Layout.min);
                maximum = Vector2.Max(maximum, child.Layout.max);
            }

            offset = FrameInset - minimum;
            scene.size = Vector2.Max(scene.size, maximum + offset + FramePadding);
            return scene;
        }

        private void AddCard(CardLayout layout)
        {
            var node = layout.Node;
            Card parent = layout.ParentKey == null ? null : cards[layout.ParentKey];
            var card = new Card
            {
                Parent = parent,
                Expanded = layout.Expanded,
                HasToggle = HasToggle(layout),
                HasGrip = node.CanEditLayout,
                Element = new VisualElement
                {
                    focusable = true,
                    usageHints = layout.Expanded ? UsageHints.GroupTransform : UsageHints.DynamicTransform
                }
            };
            var element = card.Element;
            element.AddToClassList("adventure-node");
            element.EnableInClassList("adventure-scene-frame", layout.Expanded);
            element.EnableInClassList("adventure-object-node", node.Kind == CanvasNodeKind.Object);

            var header = new VisualElement();
            header.AddToClassList("adventure-node-header");
            var title = new Label { name = "node-title" };
            card.Title = title;
            title.AddToClassList("adventure-node-title");
            title.RegisterCallback<PointerDownEvent>(evt => StartNodeGesture(evt, card, false));
            header.Add(title);
            card.Badge = new Label { pickingMode = PickingMode.Ignore };
            card.Badge.AddToClassList("adventure-badge");
            header.Add(card.Badge);
            if (card.HasToggle)
            {
                header.Add(new Button(() => toggleScene(card.Node.ViewKey)) { text = layout.Expanded ? "−" : "+",
                    tooltip = layout.Expanded ? "Collapse scene" : "Expand scene" });
            }
            element.Add(header);
            if (node is SceneNode or ObjectGraphNode)
            {
                card.Badge.pickingMode = PickingMode.Position;
                card.Badge.tooltip = "Edit node parameters, ownership and links";
                card.Badge.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || IsGesturing) return;
                    evt.StopPropagation();
                    EditRequested?.Invoke(card.Node.ViewKey);
                });
            }

            var status = new Label();
            card.Status = status;
            status.AddToClassList("adventure-node-status");
            element.Add(status);
            if (node is SceneNode or ObjectGraphNode)
            {
                var input = new VisualElement { pickingMode = PickingMode.Ignore };
                input.AddToClassList("adventure-in");
                element.Add(input);
                var output = new VisualElement { tooltip = "Drag to another node · Layout link only" };
                output.AddToClassList("adventure-out");
                output.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0 || IsGesturing || card.Node.HasWarning ||
                        EditorApplication.isPlayingOrWillChangePlaymode) return;
                    linkSource = card.Node;
                    Begin(evt, Gesture.Link);
                    wireEnd = start;
                    wire.MarkDirtyRepaint();
                });
                element.Add(output);
            }
            if (card.HasGrip)
            {
                var grip = new VisualElement { tooltip = "Resize node", name = "node-resize" };
                grip.AddToClassList("adventure-resize");
                grip.RegisterCallback<PointerDownEvent>(evt => StartNodeGesture(evt, card, true));
                element.Add(grip);
            }

            element.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0)
                    return;
                ChooseNode(card.Node.ViewKey, evt.shiftKey, false);
                evt.StopPropagation();
            });
            element.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter && ReferenceEquals(evt.target, element))
                {
                    ChooseNode(card.Node.ViewKey, false, false);
                    NodeActivated?.Invoke(card.Node.ViewKey);
                    evt.StopPropagation();
                }
            });
            RefreshCard(card, layout);
            (parent?.Element ?? content).Add(element);
            cards.Add(node.ViewKey, card);
            cardOrder.Add(card);
        }

        private void RefreshCard(Card card, CardLayout layout)
        {
            var node = layout.Node;
            card.Node = node;
            card.Element.userData = node;
            card.Offset = layout.Offset;
            card.Minimum = layout.Minimum;
            if (!card.Display.Equals(layout.Bounds))
                ApplyLayout(card, layout.Bounds);
            bool entry = Workspace && Workspace.Game && node is SceneNode registered &&
                Workspace.Game.Scenes.Any(scene => scene != null && scene.UnityGuid == registered.SceneGuid &&
                    scene.SceneId == Workspace.Game.EntrySceneId);
            card.Title.text = (Workspace && Workspace.IsLocked(node.NodeId) ? "[L] " : "") +
                (entry ? "[Entry] " : "") + node.Title;
            card.Element.EnableInClassList("adventure-entry", entry);
            card.Summary = null;
            if (node is SceneNode or ObjectGraphNode) Summaries.TryGetValue(node.ViewKey, out card.Summary);
            var row = card.Summary;
            string tooltip = row == null ? node.Tooltip : node.Tooltip + "\n" + row.Summary;
            var note = Workspace && node is SceneNode scene ? Workspace.GetAnnotation(scene.SceneGuid)?.note : null;
            if (!string.IsNullOrEmpty(note)) tooltip += "\n" + note;
            card.Element.tooltip = tooltip;
            Density(card);
            if (card.Title.tooltip != tooltip)
                card.Title.tooltip = tooltip;
            card.Status.text = row?.IsScene == true ? row.SceneInfo : node.Subtitle;
            if (!string.IsNullOrEmpty(note)) card.Status.text += " · " + note;
            card.Status.EnableInClassList("adventure-warning", node.HasWarning);
        }

        internal static int IndicatorSlots(Vector2 size, float scale) => scale < .75f ? 0 :
            Mathf.Max(0, Mathf.FloorToInt((size.y - 52) / 19)) * Mathf.Max(0, Mathf.FloorToInt((size.x - 16) / 102));

        void Density(Card card)
        {
            var row = card.Summary;
            var size = card.Display.size;
            card.Badge.style.display = card.Node is SceneNode or ObjectGraphNode ? DisplayStyle.Flex : DisplayStyle.None;
            if (row == null)
            {
                card.Badge.text = "Edit";
                card.Badge.EnableInClassList("adventure-issue", card.Node.HasWarning);
            }
            else
            {
                string errors = row.Errors switch
                {
                    "Not validated" => "E?", "Out of date" => "Old", "Unread" => "?", _ => $"E{row.ErrorIds.Count}"
                };
                string registration = row.Unread && !row.IsScene ? "?" : row.ValidRegistration ? "Reg" : row.Managed ? "ID!" : "Unreg";
                card.Badge.EnableInClassList("adventure-issue", card.Node.HasWarning || row.ErrorIds.Count > 0 ||
                    (!row.Unread && row.Managed && !row.ValidRegistration));
                card.Badge.text = size.x < 180 ? $"{registration} {errors}" :
                    size.x < 300 ? $"{registration} {errors}  ·  Edit" : $"{row.Registration} · {errors}  ·  Edit";
            }
            card.Status.style.display = (row == null || row.IsScene && zoom >= .75f && size.y >= 72) ? DisplayStyle.Flex : DisplayStyle.None;
            if (card.Node is not ObjectGraphNode) return;
            int slots = row == null ? 0 : Math.Min(CanvasResult.Indicators.Length, IndicatorSlots(size, zoom));
            if (slots == 0)
            {
                if (card.Indicators != null)
                {
                    card.Indicators.style.display = DisplayStyle.None;
                    card.Indicators.RemoveFromHierarchy();
                }
                return;
            }
            if (card.Indicators == null)
            {
                card.Indicators = new VisualElement();
                card.Indicators.AddToClassList("adventure-indicators");
            }
            if (card.Indicators.parent == null)
                card.Element.Insert(card.Element.childCount - (card.HasGrip ? 1 : 0), card.Indicators);
            card.Indicators.style.display = DisplayStyle.Flex;
            for (int i = 0; i < CanvasResult.Indicators.Length; i++)
            {
                string name = CanvasResult.Indicators[i];
                if (i == card.Indicators.childCount)
                    card.Indicators.Add(new Button(() => IndicatorClicked?.Invoke(card.Node.ViewKey, name))
                        { name = "indicator-" + name });
                var button = (Button)card.Indicators[i];
                string value = row.Indicator(name);
                button.text = $"{name} {value}";
                bool configured = !row.Unread && (name switch
                {
                    "State" => !string.IsNullOrEmpty(row.State),
                    "PlayAudio" => row.Audio.Count > 0,
                    _ => value == "Yes"
                });
                button.EnableInClassList("adventure-configured", configured);
                button.tooltip = card.Element.tooltip;
                button.style.display = i < slots ? DisplayStyle.Flex : DisplayStyle.None;
            }
        }

        public void SetSelection(string key)
        {
            selection.Clear();
            if (key != null)
                selection.Add(key);
            primary = key;
            DrawSelection();
        }

        internal void SetSelectedEdge(string id)
        {
            if (selectedEdge == id)
                return;
            int previous = selectedEdge == null ? -1 : visuals.FindIndex(visual => visual.Edge.EdgeId == selectedEdge);
            selectedEdge = id;
            if (previous >= 0)
                RepaintEdgeMesh(previous);
            int current = id == null ? -1 : visuals.FindIndex(visual => visual.Edge.EdgeId == id);
            if (current >= 0)
                RepaintEdgeMesh(current);
        }

        private void ChooseNode(string key, bool extend, bool keepSelected)
        {
            if (extend)
            {
                if (!selection.Add(key))
                    selection.Remove(key);
            }
            else if (!keepSelected || !selection.Contains(key))
            {
                selection.Clear();
                selection.Add(key);
            }

            primary = selection.Contains(key) ? key : selection.FirstOrDefault();
            SetSelectedEdge(null);
            DrawSelection();
            SelectionChanged?.Invoke(primary);
        }

        private void DrawSelection()
        {
            foreach (var entry in cards)
                entry.Value.Element.EnableInClassList("adventure-node-selected", selection.Contains(entry.Key));
        }

        internal Vector2 ViewToGraph(Vector2 point) => (point - pan) / zoom;
        internal Vector2 GraphToView(Vector2 point) => point * zoom + pan;

        internal void SetView(Vector2 offset, float scale)
        {
            if (!float.IsFinite(offset.x) || !float.IsFinite(offset.y) || !float.IsFinite(scale))
                return;
            pan = offset;
            zoom = Mathf.Clamp(scale, MinimumZoom, MaximumZoom);
            UpdateTransform();
        }

        internal void ZoomAt(Vector2 cursor, float scale)
        {
            var anchor = ViewToGraph(cursor);
            zoom = Mathf.Clamp(scale, MinimumZoom, MaximumZoom);
            pan = cursor - anchor * zoom;
            UpdateTransform();
        }

        internal float Scale => zoom;
        internal bool Ready => layout.width > 48 && layout.height > 48 && float.IsFinite(layout.width + layout.height);

        internal void RestoreSelection(IEnumerable<string> keys, string preferred)
        {
            selection.Clear();
            selection.UnionWith(keys.Where(cards.ContainsKey));
            primary = selection.Contains(preferred) ? preferred : selection.FirstOrDefault();
            DrawSelection();
        }

        internal bool FrameKeys(IEnumerable<string> keys, out bool clipped)
        {
            clipped = false;
            var bounds = keys.Where(cards.ContainsKey).Select(key => cards[key].World).ToArray();
            if (!Ready || bounds.Length == 0) return false;
            var min = bounds.Select(r => r.min).Aggregate(Vector2.Min);
            var max = bounds.Select(r => r.max).Aggregate(Vector2.Max);
            var extent = max - min;
            float fit = Mathf.Min((layout.width - 48) / extent.x, (layout.height - 48) / extent.y);
            if (!float.IsFinite(fit) || fit <= 0) return false;
            clipped = fit < MinimumZoom;
            float scale = Mathf.Clamp(fit, MinimumZoom, MaximumZoom);
            SetView(layout.size * .5f - (min + max) * (.5f * scale), scale);
            ViewCommitted?.Invoke(pan, zoom);
            return true;
        }

        public void Frame(IReadOnlyList<ICanvasNode> nodes)
        {
            var bounds = nodes.Where(node => cards.ContainsKey(node.ViewKey)).Select(node => cards[node.ViewKey].World).ToArray();
            if (layout.width <= 0 || layout.height <= 0 || bounds.Length == 0)
                return;

            var min = bounds[0].min;
            var max = bounds[0].max;
            foreach (var rect in bounds)
            {
                min = Vector2.Min(min, rect.min);
                max = Vector2.Max(max, rect.max);
            }

            var area = new Rect(min, max - min);
            float scale = Mathf.Min((layout.width - 64) / area.width, (layout.height - 64) / area.height);
            zoom = Mathf.Clamp(scale, MinimumZoom, 1f);
            pan = layout.size * 0.5f - area.center * zoom;
            UpdateTransform();
            ViewCommitted?.Invoke(pan, zoom);
        }

        public void CancelGesture()
        {
            if (IsGesturing)
                EndGesture(false);
        }

        internal void LoseFocus()
        {
            space = false;
            CancelGesture();
        }

        public static string StatusText(SceneStatus status) => status switch
        {
            SceneStatus.Available => "Scene asset",
            SceneStatus.OutsideScope => "Outside scope",
            _ => "Missing scene"
        };

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Space)
                space = true;
            else if (evt.keyCode == KeyCode.Escape)
            {
                if (IsGesturing)
                    CancelGesture();
                else
                {
                    SetSelection(null);
                    SetSelectedEdge(null);
                    SelectionChanged?.Invoke(null);
                }
                evt.StopPropagation();
            }
        }

        private void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.target == minimap)
            {
                if (evt.button == 0 && cardOrder.Count > 0 && Ready && !IsGesturing)
                {
                    var (origin, scale) = MapTransform();
                    var target = (minimap.WorldToLocal(evt.position) - origin) / scale;
                    ViewRequested?.Invoke(layout.size * .5f - target * zoom, zoom);
                }
                evt.StopPropagation();
                return;
            }
            if (evt.button == 2 || (evt.button == 0 && space))
            {
                Begin(evt, Gesture.Pan);
                return;
            }
            if (evt.button != 0 || IsGesturing)
                return;
            bool blank = evt.target == this;
            bool groupBackground = evt.target is VisualElement { userData: SceneNode scene }
                && cards[scene.ViewKey].Expanded;
            if (!blank && !groupBackground)
                return;

            var hits = PickEdges(this.WorldToLocal((Vector2)evt.position));
            if (hits.Count > 0)
            {
                if (hits.Count == 1) EdgeSelected?.Invoke(hits[0].EdgeId);
                else ProxySelected?.Invoke(hits);
                evt.StopPropagation();
                return;
            }

            if (blank)
            {
                extendMarquee = evt.shiftKey;
                Begin(evt, Gesture.Marquee);
            }
        }

        private void StartNodeGesture(PointerDownEvent evt, Card card, bool resize)
        {
            if (evt.button != 0 || IsGesturing)
                return;

            if (evt.clickCount == 2 && !resize)
            {
                ChooseNode(card.Node.ViewKey, false, false);
                NodeActivated?.Invoke(card.Node.ViewKey);
                evt.StopPropagation();
                return;
            }

            ChooseNode(card.Node.ViewKey, evt.shiftKey, !resize);
            if (!resize && !evt.shiftKey && Workspace)
            {
                int locked = cardOrder.Count(c => selection.Contains(c.Node.ViewKey) && Workspace.IsLocked(c.Node.NodeId));
                if (locked > 0) LockedSkipped?.Invoke(locked);
            }
            if (evt.shiftKey || !card.Node.CanEditLayout || !resize && Workspace && Workspace.IsLocked(card.Node.NodeId))
            {
                evt.StopPropagation();
                return;
            }

            Begin(evt, resize ? Gesture.Resize : Gesture.Move);
            moving = resize ? new[] { (card, card.Display, card.Parent?.Display ?? default) }
                : cards.Values.Where(item => selection.Contains(item.Node.ViewKey) && item.Node.CanEditLayout && (!Workspace || !Workspace.IsLocked(item.Node.NodeId))
                    && (item.Parent == null || !selection.Contains(item.Parent.Node.ViewKey)))
                    .Select(item => (item, item.Display, item.Parent?.Display ?? default)).ToArray();
            PreparePreviewEdges();
        }

        private void Begin(PointerDownEvent evt, Gesture kind)
        {
            if (IsGesturing)
                return;
            gesture = kind;
            pointerId = evt.pointerId;
            button = evt.button;
            start = this.WorldToLocal((Vector2)evt.position);
            initialPan = pan;
            this.CapturePointer(pointerId);
            Focus();
            evt.StopPropagation();
        }

        Vector2 hoverPoint;
        private void OnPointerMove(PointerMoveEvent evt)
        {
            hoverPoint = evt.position;
            if (evt.pointerId != pointerId)
                return;
            var cursor = this.WorldToLocal((Vector2)evt.position);
            switch (gesture)
            {
                case Gesture.Pan:
                    pan = initialPan + cursor - start;
                    UpdateTransform();
                    break;
                case Gesture.Move:
                case Gesture.Resize:
                    UpdateNodePreview(cursor);
                    break;
                case Gesture.Link:
                    wireEnd = cursor;
                    wire.MarkDirtyRepaint();
                    break;
                case Gesture.Marquee:
                    ApplyRect(marquee, Bounds(start, cursor));
                    marquee.style.display = DisplayStyle.Flex;
                    break;
            }
            evt.StopPropagation();
        }

        private void UpdateNodePreview(Vector2 cursor)
        {
            Vector2 delta = (cursor - start) / zoom;
            if (preview.Length != moving.Length)
                preview = new CanvasLayoutChange[moving.Length];
            resizedFrames.Clear();
            bool geometryChanged = false;
            for (int i = 0; i < moving.Length; i++)
            {
                var (card, initial, _) = moving[i];
                var display = initial;
                if (gesture == Gesture.Resize)
                {
                    var size = initial.size + delta;
                    if (Snap)
                        size = SnapPoint(size);
                    display.size = Vector2.Max(card.Expanded ? card.Minimum.size : MinimumNodeSize, size);
                }
                else
                {
                    display.position += delta;
                    if (Snap)
                        display.position = SnapPoint(display.position - card.Offset) + card.Offset;
                    if (card.Parent != null)
                        display.position = Vector2.Max(display.position, FrameInset);
                }

                var model = display;
                model.position -= card.Offset;
                bool expandedResize = card.Expanded && gesture == Gesture.Resize;
                if (card.Expanded && !expandedResize)
                    model.size = card.Node.Layout.size;
                preview[i] = new CanvasLayoutChange(card.Node, model, expandedResize);
                if (card.Display.Equals(display))
                    continue;
                geometryChanged = true;
                if (card.Parent != null)
                    resizedFrames.Add(card.Parent);
                if (gesture == Gesture.Move)
                {
                    card.Display = display;
                    Vector2 translation = display.position - initial.position;
                    card.Element.style.translate = new Translate(translation.x, translation.y);
                }
                else
                    ApplyLayout(card, display);
            }

            foreach (var parent in resizedFrames)
            {
                var size = parent.Minimum.size;
                foreach (var child in cards.Values.Where(card => card.Parent == parent))
                    size = Vector2.Max(size, child.Display.max + FramePadding);
                var bounds = parent.Display;
                bounds.size = Vector2.Max(size, ((SceneNode)parent.Node).ExpandedSize);
                ApplyLayout(parent, bounds);
            }
            if (geometryChanged && ShowMap) minimap.MarkDirtyRepaint();
            if (geometryChanged)
                UpdatePreviewEdges();
        }

        private static Vector2 SnapPoint(Vector2 value) =>
            new(Mathf.Round(value.x / GridSpacing) * GridSpacing, Mathf.Round(value.y / GridSpacing) * GridSpacing);

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != pointerId || evt.button != button)
                return;
            var cursor = this.WorldToLocal((Vector2)evt.position);
            if (gesture == Gesture.Link)
            {
                var source = linkSource;
                var drop = ruleDrop;
                var hit = panel.Pick(evt.position);
                while (hit != null && hit != this && hit.userData is not ICanvasNode) hit = hit.parent;
                var target = hit?.userData as ICanvasNode;
                EndGesture(false);
                evt.StopPropagation();
                if (target == null || (cursor - start).sqrMagnitude <= 16) return;
                if (drop != null) drop(target);
                else if (source != null && source.NodeId != target.NodeId) LinkRequested?.Invoke(source, target);
                return;
            }
            if (gesture == Gesture.Marquee)
                CompleteMarquee(cursor);
            EndGesture(true);
            evt.StopPropagation();
        }

        private void CompleteMarquee(Vector2 cursor)
        {
            if (!extendMarquee)
                selection.Clear();

            if ((cursor - start).sqrMagnitude > 16f)
            {
                Rect bounds = Bounds(ViewToGraph(start), ViewToGraph(cursor));
                foreach (var entry in cards)
                {
                    var rect = entry.Value.World;
                    if (entry.Value.Expanded)
                        rect.height = Mathf.Min(64f, rect.height);
                    if (bounds.Overlaps(rect))
                        selection.Add(entry.Key);
                }
            }

            primary = selection.FirstOrDefault();
            SetSelectedEdge(null);
            DrawSelection();
            SelectionChanged?.Invoke(primary);
        }

        private void EndGesture(bool commit)
        {
            var kind = gesture;
            var id = pointerId;
            gesture = Gesture.None;
            QueueThumbnails();
            pointerId = -1;
            if (this.HasPointerCapture(id))
                this.ReleasePointer(id);

            if (ShowMap) minimap.MarkDirtyRepaint();
            if (kind == Gesture.Link)
            {
                linkSource = null;
                ruleDrop = null;
                wire.MarkDirtyRepaint();
                return;
            }
            if (kind == Gesture.Pan)
            {
                if (commit)
                    ViewCommitted?.Invoke(pan, zoom);
                else
                {
                    pan = initialPan;
                    UpdateTransform();
                }
            }

            if (kind == Gesture.Marquee)
                marquee.style.display = DisplayStyle.None;

            var changes = preview;
            preview = Array.Empty<CanvasLayoutChange>();
            resizedFrames.Clear();
            var previous = moving;
            moving = Array.Empty<(Card, Rect, Rect)>();
            if (commit && changes.Length > 0)
            {
                if (kind == Gesture.Move)
                    foreach (var (card, _, _) in previous)
                        ApplyLayout(card, card.Display);
                LayoutCommitted?.Invoke(changes);
            }
            else if (previous.Length > 0)
            {
                foreach (var (card, layout, parentLayout) in previous)
                {
                    ApplyLayout(card, layout);
                    if (card.Parent != null && resizedFrames.Add(card.Parent))
                        ApplyLayout(card.Parent, parentLayout);
                }
                resizedFrames.Clear();
                UpdatePreviewEdges();
            }
            previewCards.Clear();
            previewEdges.Clear();
        }

        private static Rect Bounds(Vector2 a, Vector2 b)
        {
            var min = Vector2.Min(a, b);
            return new Rect(min, Vector2.Max(a, b) - min);
        }

        private void OpenContextMenu(PointerUpEvent evt)
        {
            if (evt.button != 1 || IsGesturing)
                return;

            panel?.contextualMenuManager?.DisplayMenu(evt, this);
            evt.StopPropagation();
        }

        private void PopulateContextMenu(ContextualMenuPopulateEvent evt)
        {
            ICanvasNode node = null;
            for (var element = panel?.Pick(evt.mousePosition); element != null && element != this; element = element.parent)
            {
                if (element.userData is ICanvasNode item)
                {
                    node = item;
                    break;
                }
            }
            ContextMenuRequested?.Invoke(evt.menu, node, ViewToGraph(this.WorldToLocal(evt.mousePosition)));
        }

        private void OnWheel(WheelEvent evt)
        {
            if (IsGesturing)
                return;
            ZoomAt(this.WorldToLocal(evt.mousePosition), zoom * Mathf.Pow(1.08f, -evt.delta.y));
            ViewCommitted?.Invoke(pan, zoom);
            evt.StopPropagation();
        }

        private void UpdateTransform()
        {
            content.style.translate = new Translate(pan.x, pan.y);
            content.style.scale = new Scale(new Vector3(zoom, zoom, 1));
            MarkDirtyRepaint();
            if (ShowMap) minimap.MarkDirtyRepaint();
            if (dense != (zoom >= .75f))
            {
                dense = zoom >= .75f;
                foreach (var card in cardOrder)
                {
                    Density(card);
                    if (!dense) HideThumbnail(card);
                }
            }
            QueueThumbnails();
            ZoomChanged?.Invoke(zoom);
        }

        internal void SetEdges(IReadOnlyList<CanvasEdge> projectedEdges)
        {
            edges = projectedEdges;
            hoverPoint = Vector2.negativeInfinity;
            RebuildEdges();
            if (gesture is Gesture.Move or Gesture.Resize) PreparePreviewEdges();
            BuildProxyButtons();
        }

        private void RebuildEdges()
        {
            anchors.Clear();
            foreach (var card in cards.Values)
                if (!string.IsNullOrEmpty(card.Node.NodeId) && !card.Node.HasWarning)
                    anchors[card.Node.NodeId] = card.World;
            int index = 0;
            int dirtyMesh = -1;
            foreach (var edge in edges)
            {
                if (CanvasEdgeVisual.TryProject(edge, anchors, proxies, out var visual, RequireBothEndpoints))
                {
                    if (index == visuals.Count)
                    {
                        visuals.Add(visual);
                        RepaintChangedEdgeMesh(index, ref dirtyMesh);
                    }
                    else if (UpdateEdgeVisual(index, visual))
                        RepaintChangedEdgeMesh(index, ref dirtyMesh);
                    index++;
                }
            }
            if (index < visuals.Count)
            {
                visuals.RemoveRange(index, visuals.Count - index);
                RepaintChangedEdgeMesh(index, ref dirtyMesh);
            }

            int requiredMeshes = (visuals.Count + EdgesPerMesh - 1) / EdgesPerMesh;
            while (edgeMeshes.Count > requiredMeshes)
            {
                int last = edgeMeshes.Count - 1;
                edgeMeshes[last].RemoveFromHierarchy();
                edgeMeshes.RemoveAt(last);
            }
            while (edgeMeshes.Count < requiredMeshes)
            {
                int firstEdge = edgeMeshes.Count * EdgesPerMesh;
                var mesh = new VisualElement { pickingMode = PickingMode.Ignore };
                mesh.AddToClassList("adventure-content");
                mesh.generateVisualContent += context => DrawEdges(context, firstEdge);
                edgeMeshes.Add(mesh);
                edgeLayer.Add(mesh);
            }
        }

        // The set of endpoints stays fixed until release, cancellation or a new projection.
        private void PreparePreviewEdges()
        {
            previewCards.Clear();
            previewEdges.Clear();
            foreach (var (card, _, _) in moving)
            {
                previewCards.Add(card);
                // Child layout changes can also resize the scene frame.
                if (card.Parent != null) previewCards.Add(card.Parent);
            }
            if (gesture == Gesture.Move)
                foreach (var card in cardOrder)
                    if (card.Parent != null && selection.Contains(card.Parent.Node.ViewKey))
                        previewCards.Add(card);

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var card in previewCards)
                if (!card.Node.HasWarning && !string.IsNullOrEmpty(card.Node.NodeId)) ids.Add(card.Node.NodeId);

            // Keep draw order so each dirty mesh is marked once, even for multi-selection.
            for (int i = 0; i < visuals.Count; i++)
            {
                var visual = visuals[i];
                if (ids.Contains(visual.FromProxy ?? visual.Edge.From.NodeId) ||
                    ids.Contains(visual.ToProxy ?? visual.Edge.To.NodeId))
                    previewEdges.Add(i);
            }
        }

        private void UpdatePreviewEdges()
        {
            foreach (var card in previewCards)
                if (!card.Node.HasWarning && !string.IsNullOrEmpty(card.Node.NodeId))
                    anchors[card.Node.NodeId] = card.World;
            int dirtyMesh = -1;
            foreach (int index in previewEdges)
                if (CanvasEdgeVisual.TryProject(visuals[index].Edge, anchors, proxies, out var visual, RequireBothEndpoints) &&
                    UpdateEdgeVisual(index, visual))
                    RepaintChangedEdgeMesh(index, ref dirtyMesh);
        }

        private bool UpdateEdgeVisual(int index, CanvasEdgeVisual visual)
        {
            var previous = visuals[index];
            visuals[index] = visual;
            return previous.Edge != visual.Edge || !previous.From.Equals(visual.From) ||
                !previous.To.Equals(visual.To) || previous.MissingFrom != visual.MissingFrom ||
                previous.MissingTo != visual.MissingTo;
        }

        private void RepaintChangedEdgeMesh(int edgeIndex, ref int dirtyMesh)
        {
            // The caller visits edges in draw order, so all changes to a mesh are contiguous.
            int index = edgeIndex / EdgesPerMesh;
            if (index == dirtyMesh)
                return;
            dirtyMesh = index;
            RepaintEdgeMesh(edgeIndex);
        }

        private void RepaintEdgeMesh(int edgeIndex)
        {
            int meshIndex = edgeIndex / EdgesPerMesh;
            if (meshIndex < edgeMeshes.Count)
                edgeMeshes[meshIndex].MarkDirtyRepaint();
        }

        private void BuildProxyButtons()
        {
            foreach (var button in proxyButtons)
                button.RemoveFromHierarchy();
            proxyButtons.Clear();
            proxyEdges.Clear();
            foreach (var visual in visuals)
            {
                AddProxy(visual.FromProxy, CanvasPortKey.Out, visual.Edge);
                AddProxy(visual.ToProxy, CanvasPortKey.In, visual.Edge);
            }
            if (proxyEdges.Count == 0)
                return;

            var ports = new[] { CanvasPortKey.In, CanvasPortKey.Out };
            foreach (var card in cards.Values)
            {
                foreach (var port in ports)
                {
                    var choices = EdgesAtProxy(card.Node.NodeId, port);
                    if (choices.Count == 0)
                        continue;
                    var proxy = new Button
                    {
                        name = $"proxy-{card.Node.NodeId}-{port}",
                        text = $"{(port == CanvasPortKey.In ? "In" : "Out")} {choices.Count}",
                        tooltip = "List edges attached to this collapsed group."
                    };
                    proxy.AddToClassList("adventure-edge-proxy");
                    proxy.style.left = port == CanvasPortKey.In ? 0 : StyleKeyword.Auto;
                    proxy.style.right = port == CanvasPortKey.Out ? 0 : StyleKeyword.Auto;
                    proxy.clicked += () => ProxySelected?.Invoke(choices);
                    card.Element.Add(proxy);
                    proxyButtons.Add(proxy);
                }
            }
        }

        private void AddProxy(string nodeId, CanvasPortKey port, CanvasEdge edge)
        {
            if (nodeId == null)
                return;
            string key = nodeId + port;
            if (!proxyEdges.TryGetValue(key, out var linked))
                proxyEdges[key] = linked = new List<CanvasEdge>();
            linked.Add(edge);
        }

        internal IReadOnlyList<CanvasEdge> EdgesAtProxy(string nodeId, CanvasPortKey port) =>
            nodeId != null && proxyEdges.TryGetValue(nodeId + port, out var choices) ? choices : Array.Empty<CanvasEdge>();

        internal Func<CanvasEdge, string> DescribeEdge;
        internal string PickEdge(Vector2 point) => PickEdges(point).FirstOrDefault()?.EdgeId;

        internal List<CanvasEdge> PickEdges(Vector2 viewportPoint)
        {
            var hits = new List<CanvasEdge>();
            Vector2 point = ViewToGraph(viewportPoint);
            float max = 7f / zoom;
            foreach (var visual in visuals)
                if (visual.Hits(point, max)) hits.Add(visual.Edge);
            return hits;
        }

        private void DrawEdges(MeshGenerationContext context, int firstEdge)
        {
            var painter = context.painter2D;
            Color currentColor = default;
            int curves = 0;
            int end = Mathf.Min(firstEdge + EdgesPerMesh, visuals.Count);
            for (int i = firstEdge; i < end; i++)
            {
                var visual = visuals[i];
                bool selected = visual.Edge.EdgeId == selectedEdge;
                Color color = selected ? new Color32(255, 213, 130, 255)
                    : visual.MissingFrom || visual.MissingTo ? new Color32(246, 150, 110, 255)
                    : visual.Edge.Kind == CanvasEdgeKind.Gameplay ? new Color32(89, 224, 193, 255)
                    : new Color32(142, 167, 255, 255);
                // Preserve crossing order even when the stroke style changes between neighbors.
                if (curves == 0 || !currentColor.Equals(color))
                {
                    if (curves > 0)
                        painter.Stroke();
                    painter.strokeColor = color;
                    painter.lineWidth = selected ? 4f : 2f;
                    painter.BeginPath();
                    currentColor = color;
                    curves = 0;
                }
                painter.MoveTo(visual.From);
                painter.BezierCurveTo(visual.FromControl, visual.ToControl, visual.To);
                if (selected && !visual.MissingTo)
                {
                    // The final tangent always enters the input from the left.
                    painter.MoveTo(visual.To + new Vector2(-10, -6));
                    painter.LineTo(visual.To);
                    painter.LineTo(visual.To + new Vector2(-10, 6));
                }
                curves++;
            }
            if (curves > 0)
                painter.Stroke();
        }

        private void DrawGrid(MeshGenerationContext context)
        {
            if (contentRect.width <= 0 || contentRect.height <= 0)
                return;
            float spacing = GridSpacing * zoom;
            while (spacing < 13)
                spacing *= 2;

            var painter = context.painter2D;
            painter.strokeColor = new Color32(33, 40, 53, 255);
            painter.lineWidth = 1f;
            painter.BeginPath();
            for (float x = Mathf.Repeat(pan.x, spacing); x < contentRect.width; x += spacing)
            {
                painter.MoveTo(new Vector2(x, 0));
                painter.LineTo(new Vector2(x, contentRect.height));
            }
            for (float y = Mathf.Repeat(pan.y, spacing); y < contentRect.height; y += spacing)
            {
                painter.MoveTo(new Vector2(0, y));
                painter.LineTo(new Vector2(contentRect.width, y));
            }
            painter.Stroke();
        }

        private void ApplyLayout(Card card, Rect rect)
        {
            bool resized = card.Display.size != rect.size;
            card.Display = rect;
            if (resized && card.Node != null) Density(card);
            card.Element.style.translate = StyleKeyword.None;
            ApplyRect(card.Element, rect);
        }

        private static void ApplyRect(VisualElement element, Rect rect)
        {
            element.style.left = rect.x;
            element.style.top = rect.y;
            element.style.width = rect.width;
            element.style.height = rect.height;
        }
    }
}
