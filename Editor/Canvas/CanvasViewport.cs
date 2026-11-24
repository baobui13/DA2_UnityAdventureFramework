using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class CanvasViewport : VisualElement
    {
        private const float MinimumZoom = 0.25f;
        private const float MaximumZoom = 2.5f;
        internal const float GridSpacing = 24f;
        private static readonly Vector2 MinimumNodeSize = new(168, 96);

        private readonly VisualElement content = new();
        private readonly Dictionary<string, VisualElement> cards = new();
        private Vector2 pan;
        private float zoom = 1f;
        private int pointerId = -1;
        private Vector2 dragStart;
        private Vector2 initialPan;
        private SceneNode draggedNode;
        private VisualElement draggedCard;
        private Rect preview;
        private bool resizing;

        internal event Action<string> SelectionChanged;
        internal event Action<SceneNode, Rect> LayoutCommitted;
        internal event Action<DropdownMenu, SceneNode, Vector2> ContextMenuRequested;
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

        public void SetNodes(IReadOnlyList<SceneNode> nodes, string selection)
        {
            CancelGesture();
            content.Clear();
            cards.Clear();

            foreach (SceneNode node in nodes)
            {
                var card = new VisualElement { userData = node };
                card.AddToClassList("adventure-node");
                ApplyLayout(card, node.Layout);

                var title = new Label(node.Title);
                title.AddToClassList("adventure-node-title");
                title.tooltip = node.AssetPath;
                card.Add(title);

                var status = new Label(StatusText(node.Status));
                status.AddToClassList("adventure-node-status");
                if (node.Status != SceneStatus.Available)
                    status.AddToClassList("adventure-warning");
                card.Add(status);

                var resize = new VisualElement { tooltip = "Resize node" };
                resize.AddToClassList("adventure-resize");
                card.Add(resize);

                title.RegisterCallback<PointerDownEvent>(evt => StartNodeGesture(evt, node, card, false));
                resize.RegisterCallback<PointerDownEvent>(evt => StartNodeGesture(evt, node, card, true));
                card.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button == 0 && pointerId < 0)
                        SelectionChanged?.Invoke(node.SceneGuid);
                });

                content.Add(card);
                cards.Add(node.SceneGuid, card);
            }

            SetSelection(selection);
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
            SceneNode node = null;
            for (var element = panel.Pick(evt.mousePosition); element != null && element != this; element = element.parent)
            {
                if (element.userData is SceneNode sceneNode)
                {
                    node = sceneNode;
                    break;
                }
            }

            Vector2 position = (this.WorldToLocal(evt.mousePosition) - pan) / zoom;
            ContextMenuRequested?.Invoke(evt.menu, node, position);
        }

        public void Frame(IReadOnlyList<SceneNode> nodes)
        {
            if (layout.width <= 0 || layout.height <= 0 || nodes.Count == 0)
                return;

            Rect bounds = nodes[0].Layout;
            for (int i = 1; i < nodes.Count; i++)
            {
                Rect node = nodes[i].Layout;
                bounds = Rect.MinMaxRect(
                    Mathf.Min(bounds.xMin, node.xMin), Mathf.Min(bounds.yMin, node.yMin),
                    Mathf.Max(bounds.xMax, node.xMax), Mathf.Max(bounds.yMax, node.yMax));
            }

            float scale = Mathf.Min((layout.width - 64) / bounds.width, (layout.height - 64) / bounds.height);
            zoom = Mathf.Clamp(scale, MinimumZoom, 1f);
            pan = layout.size * 0.5f - bounds.center * zoom;
            UpdateTransform();
        }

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

        private void StartNodeGesture(PointerDownEvent evt, SceneNode node, VisualElement card, bool resize)
        {
            if (evt.button != 0 || !BeginGesture(evt))
                return;

            draggedNode = node;
            draggedCard = card;
            resizing = resize;
            preview = node.Layout;
            SelectionChanged?.Invoke(node.SceneGuid);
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

                ApplyLayout(draggedCard, preview);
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

            SceneNode node = draggedNode;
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
                ApplyLayout(card, node.Layout);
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
