using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal interface ICanvasNode
    {
        string ViewKey { get; }
        string Title { get; }
        string Subtitle { get; }
        string Tooltip { get; }
        bool HasWarning { get; }
        bool CanEditLayout { get; }
        Rect Layout { get; }
    }

    internal sealed class CanvasViewport : VisualElement
    {
        private const float MinimumZoom = 0.25f;
        private const float MaximumZoom = 2.5f;
        internal const float GridSpacing = 24f;
        private static readonly Vector2 MinimumNodeSize = new(168, 96);
        private static readonly Vector2 FrameInset = new(16, 72);
        private static readonly Vector2 FramePadding = new(16, 16);

        private readonly VisualElement content = new();
        private readonly Dictionary<string, VisualElement> cards = new();
        private readonly Dictionary<string, Rect> frameBounds = new();
        private Vector2 draggedOffset;
        private Vector2 draggedFrameSize;
        private Vector2 pan;
        private float zoom = 1f;
        private int pointerId = -1;
        private Vector2 dragStart;
        private Vector2 initialPan;
        private ICanvasNode draggedNode;
        private VisualElement draggedCard;
        private Rect preview;
        private bool resizing;

        internal event Action<string> SelectionChanged;
        internal event Action<ICanvasNode, Rect> LayoutCommitted;
        internal event Action<DropdownMenu, ICanvasNode, Vector2> ContextMenuRequested;
        internal event Action<float> ZoomChanged;

        public CanvasViewport()
        {
            AddToClassList("adventure-viewport");
            focusable = true;
            generateVisualContent += DrawGrid;

            content.AddToClassList("adventure-content");
            content.pickingMode = PickingMode.Ignore;
            content.style.transformOrigin = new TransformOrigin(0, 0, 0);
            Add(content);
            RegisterCallback<ContextualMenuPopulateEvent>(PopulateContextMenu);
            RegisterCallback<PointerUpEvent>(OpenContextMenu, TrickleDown.TrickleDown);

            RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 2 && BeginGesture(evt))
                    return;

                if (evt.button == 0 && ReferenceEquals(evt.target, this))
                    SelectionChanged?.Invoke(null);
            });
            RegisterCallback<PointerMoveEvent>(OnPointerMove);
            RegisterCallback<PointerUpEvent>(OnPointerUp);
            RegisterCallback<PointerCaptureOutEvent>(evt =>
            {
                if (evt.pointerId == pointerId)
                    EndGesture(false);
            });
            RegisterCallback<WheelEvent>(OnWheel);
            RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape && pointerId >= 0)
                {
                    EndGesture(false);
                    evt.StopPropagation();
                }
            });
        }

        public void SetNodes(IReadOnlyList<SceneNode> nodes, string selection,
            IReadOnlyDictionary<string, IReadOnlyList<ObjectGraphNode>> groups, Action<string> toggle)
        {
            CancelGesture();
            content.Clear();
            cards.Clear();
            frameBounds.Clear();

            // Draw group frames first so neighboring collapsed scenes remain accessible.
            foreach (var scene in nodes)
            {
                if (!groups.TryGetValue(scene.SceneGuid, out var children))
                    continue;

                Rect bounds = GetFrameBounds(scene.Layout, children, out Vector2 offset);
                var frame = AddCard(content, scene, bounds, Vector2.zero, false, toggle, true);
                frameBounds.Add(scene.ViewKey, bounds);
                foreach (var child in children)
                {
                    Rect layout = child.Layout;
                    layout.position += offset;
                    AddCard(frame, child, layout, offset, true, null, false);
                }
            }

            foreach (var scene in nodes)
            {
                if (!groups.ContainsKey(scene.SceneGuid))
                    AddCard(content, scene, scene.Layout, Vector2.zero, true, toggle, false);
            }

            SetSelection(selection);
        }

        internal static Rect GetFrameBounds(Rect scene, IReadOnlyList<ObjectGraphNode> children, out Vector2 offset)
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

        private VisualElement AddCard(VisualElement parent, ICanvasNode node, Rect layout, Vector2 offset,
            bool canResize, Action<string> toggle, bool expanded)
        {
            var card = new VisualElement { userData = node };
            card.AddToClassList("adventure-node");
            card.EnableInClassList("adventure-scene-frame", expanded);
            card.EnableInClassList("adventure-object-node", node is ObjectGraphNode);
            ApplyLayout(card, layout);

            var header = new VisualElement();
            header.AddToClassList("adventure-node-header");
            var title = new Label(node.Title) { tooltip = node.Tooltip };
            title.AddToClassList("adventure-node-title");
            title.RegisterCallback<PointerDownEvent>(evt =>
                StartNodeGesture(evt, node, card, false, offset, expanded ? layout.size : Vector2.zero));
            header.Add(title);
            if (toggle != null && !node.HasWarning)
            {
                var button = new Button(() => toggle(node.ViewKey))
                {
                    text = expanded ? "−" : "+",
                    tooltip = expanded ? "Collapse scene" : "Expand scene"
                };
                header.Add(button);
            }
            card.Add(header);

            var status = new Label(node.Subtitle);
            status.AddToClassList("adventure-node-status");
            status.EnableInClassList("adventure-warning", node.HasWarning);
            card.Add(status);

            if (canResize && node.CanEditLayout)
            {
                var resize = new VisualElement { tooltip = "Resize node" };
                resize.AddToClassList("adventure-resize");
                resize.RegisterCallback<PointerDownEvent>(evt => StartNodeGesture(evt, node, card, true, offset, Vector2.zero));
                card.Add(resize);
            }

            card.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0)
                {
                    if (pointerId < 0)
                        SelectionChanged?.Invoke(node.ViewKey);
                    evt.StopPropagation();
                }
            });
            parent.Add(card);
            cards.Add(node.ViewKey, card);
            return card;
        }

        public void SetSelection(string guid)
        {
            foreach (var entry in cards)
                entry.Value.EnableInClassList("adventure-node-selected", entry.Key == guid);
        }

        private void OpenContextMenu(PointerUpEvent evt)
        {
            if (evt.button != 1 || pointerId >= 0)
                return;

            panel.contextualMenuManager.DisplayMenu(evt, this);
            evt.StopPropagation();
        }

        private void PopulateContextMenu(ContextualMenuPopulateEvent evt)
        {
            // The menu event targets the viewport. Pick the clicked element in panel coordinates.
            ICanvasNode node = null;
            for (var element = panel.Pick(evt.mousePosition); element != null && element != this; element = element.parent)
            {
                if (element.userData is ICanvasNode sceneNode)
                {
                    node = sceneNode;
                    break;
                }
            }

            Vector2 position = (this.WorldToLocal(evt.mousePosition) - pan) / zoom;
            ContextMenuRequested?.Invoke(evt.menu, node, position);
        }

        public void Frame(IReadOnlyList<ICanvasNode> nodes)
        {
            if (layout.width <= 0 || layout.height <= 0 || nodes.Count == 0)
                return;

            Rect bounds = GetDisplayedBounds(nodes[0]);
            for (int i = 1; i < nodes.Count; i++)
            {
                Rect node = GetDisplayedBounds(nodes[i]);
                bounds = Rect.MinMaxRect(
                    Mathf.Min(bounds.xMin, node.xMin), Mathf.Min(bounds.yMin, node.yMin),
                    Mathf.Max(bounds.xMax, node.xMax), Mathf.Max(bounds.yMax, node.yMax));
            }

            float scale = Mathf.Min((layout.width - 64) / bounds.width, (layout.height - 64) / bounds.height);
            zoom = Mathf.Clamp(scale, MinimumZoom, 1f);
            pan = layout.size * 0.5f - bounds.center * zoom;
            UpdateTransform();
        }

        private Rect GetDisplayedBounds(ICanvasNode node) =>
            frameBounds.TryGetValue(node.ViewKey, out var bounds) ? bounds : node.Layout;

        public void CancelGesture()
        {
            if (pointerId >= 0)
                EndGesture(false);
        }

        public static string StatusText(SceneStatus status)
        {
            return status switch
            {
                SceneStatus.Available => "Scene asset",
                SceneStatus.OutsideScope => "Outside scope",
                _ => "Missing scene"
            };
        }

        private bool BeginGesture(PointerDownEvent evt)
        {
            if (pointerId >= 0)
                return false;

            pointerId = evt.pointerId;
            dragStart = this.WorldToLocal((Vector2)evt.position);
            initialPan = pan;
            this.CapturePointer(pointerId);
            Focus();
            evt.StopPropagation();
            return true;
        }

        private void StartNodeGesture(PointerDownEvent evt, ICanvasNode node, VisualElement card, bool resize, Vector2 offset, Vector2 frameSize)
        {
            if (evt.button != 0 || !node.CanEditLayout || !BeginGesture(evt))
                return;

            draggedNode = node;
            draggedCard = card;
            resizing = resize;
            draggedOffset = offset;
            draggedFrameSize = frameSize;
            preview = node.Layout;
            SelectionChanged?.Invoke(node.ViewKey);
        }

        private void OnPointerMove(PointerMoveEvent evt)
        {
            if (evt.pointerId != pointerId)
                return;

            Vector2 delta = this.WorldToLocal((Vector2)evt.position) - dragStart;
            if (draggedNode == null)
            {
                pan = initialPan + delta;
                UpdateTransform();
            }
            else
            {
                preview = draggedNode.Layout;
                if (resizing)
                    preview.size = Vector2.Max(MinimumNodeSize, preview.size + delta / zoom);
                else
                    preview.position += delta / zoom;

                if (draggedCard.parent.userData is SceneNode parent && frameBounds.TryGetValue(parent.ViewKey, out Rect bounds))
                {
                    if (!resizing)
                        preview.position = Vector2.Max(preview.position, FrameInset - draggedOffset);
                    bounds.size = Vector2.Max(bounds.size, preview.max + draggedOffset + FramePadding);
                    ApplyLayout(draggedCard.parent, bounds);
                }

                ApplyDragLayout(draggedCard, preview);
            }

            evt.StopPropagation();
        }

        private void OnPointerUp(PointerUpEvent evt)
        {
            if (evt.pointerId != pointerId || evt.button != (draggedNode == null ? 2 : 0))
                return;

            EndGesture(true);
            evt.StopPropagation();
        }

        private void EndGesture(bool commit)
        {
            int id = pointerId;
            pointerId = -1;
            if (this.HasPointerCapture(id))
                this.ReleasePointer(id);

            ICanvasNode node = draggedNode;
            VisualElement card = draggedCard;
            draggedNode = null;
            draggedCard = null;
            if (node == null)
            {
                if (!commit)
                {
                    pan = initialPan;
                    UpdateTransform();
                }

                return;
            }

            if (commit)
                LayoutCommitted?.Invoke(node, preview);
            else
            {
                ApplyDragLayout(card, node.Layout);
                if (card.parent?.userData is SceneNode parent && frameBounds.TryGetValue(parent.ViewKey, out Rect bounds))
                    ApplyLayout(card.parent, bounds);
            }
        }

        private void ApplyDragLayout(VisualElement card, Rect rect)
        {
            rect.position += draggedOffset;
            if (draggedFrameSize != Vector2.zero)
                rect.size = draggedFrameSize;
            ApplyLayout(card, rect);
        }

        private void OnWheel(WheelEvent evt)
        {
            if (pointerId >= 0)
                return;

            Vector2 cursor = this.WorldToLocal(evt.mousePosition);
            Vector2 anchor = (cursor - pan) / zoom;
            zoom = Mathf.Clamp(zoom * Mathf.Pow(1.08f, -evt.delta.y), MinimumZoom, MaximumZoom);
            pan = cursor - anchor * zoom;
            UpdateTransform();
            evt.StopPropagation();
        }

        private void UpdateTransform()
        {
            content.style.translate = new Translate(pan.x, pan.y);
            content.style.scale = new Scale(new Vector3(zoom, zoom, 1));
            MarkDirtyRepaint();
            ZoomChanged?.Invoke(zoom);
        }

        private void DrawGrid(MeshGenerationContext context)
        {
            if (contentRect.width <= 0 || contentRect.height <= 0)
                return;

            float spacing = GridSpacing * zoom;
            while (spacing < 13)
                spacing *= 2;

            Painter2D painter = context.painter2D;
            painter.strokeColor = new Color32(54, 59, 65, 255);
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

        private static void ApplyLayout(VisualElement card, Rect rect)
        {
            card.style.left = rect.x;
            card.style.top = rect.y;
            card.style.width = rect.width;
            card.style.height = rect.height;
        }
    }
}
