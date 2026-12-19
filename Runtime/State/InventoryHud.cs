using System;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class InventoryHud : IDisposable
    {
        internal const string BlockingClass = "adventure-block-world";
        private readonly UIDocument document;
        private readonly AdventureSessionState state;
        private readonly VisualElement root;
        private readonly VisualElement slots = new() { pickingMode = PickingMode.Ignore };
        private readonly Label feedback = new() { name = "adventure-feedback", pickingMode = PickingMode.Ignore };
        private Button pressedControl;
        private SessionSnapshot rendered;
        private string renderedSelection;
        public int GestureVersion { get; private set; }

        public InventoryHud(UIDocument document, AdventureSessionState state)
        {
            this.document = document;
            this.state = state;
            root = document.rootVisualElement;
            slots.style.flexDirection = FlexDirection.Row;
            slots.style.position = Position.Absolute;
            slots.style.left = 12;
            slots.style.bottom = 12;
            feedback.style.position = Position.Absolute;
            feedback.style.left = 12;
            feedback.style.bottom = 54;
            root.Add(slots);
            root.Add(feedback);
            root.RegisterCallback<PointerDownEvent>(OnDown, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerUpEvent>(OnUp, TrickleDown.TrickleDown);
        }

        private static bool IsBlocking(VisualElement element)
        {
            for (; element != null; element = element.parent)
                if (element.ClassListContains(BlockingClass))
                    return true;
            return false;
        }

        private void OnDown(PointerDownEvent evt)
        {
            if (evt.pointerId != PointerId.mousePointerId || evt.button != 0)
                return;
            if (IsBlocking(evt.target as VisualElement))
                GestureVersion++;
            pressedControl = evt.target as Button;
        }

        private void OnUp(PointerUpEvent evt)
        {
            if (evt.pointerId != PointerId.mousePointerId || evt.button != 0)
                return;
            if (IsBlocking(evt.target as VisualElement) ||
                (pressedControl != null && pressedControl.HasPointerCapture(evt.pointerId)))
                GestureVersion++;
            pressedControl = null;
        }

        public bool Blocks(Vector2 screenPosition)
        {
            var panel = root.panel;
            if (panel == null)
                return false;
            if (IsBlocking(panel.GetCapturingElement(PointerId.mousePointerId) as VisualElement))
                return true;

            var texture = document.panelSettings ? document.panelSettings.targetTexture : null;
            float height = texture ? texture.height : Screen.height;
            Vector2 position = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screenPosition.x, height - screenPosition.y));
            return IsBlocking(panel.Pick(position));
        }

        public void ShowFeedback(string text) => feedback.text = text ?? string.Empty;

        internal void Render(SessionSnapshot snapshot, SessionSelection selection, bool rebuild)
        {
            if (!rebuild && ReferenceEquals(rendered, snapshot) && renderedSelection == selection.CurrentItemId)
                return;
            rendered = snapshot;
            renderedSelection = selection.CurrentItemId;
            slots.Clear();
            foreach (var item in snapshot.Inventory.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                if (!state.Catalog.TryGetItem(item.Key, out var definition))
                    continue;
                string id = item.Key;
                bool selected = selection.CurrentItemId == id;
                var button = new Button(() => state.TrySelect(state.Selection.CurrentItemId == id ? null : id))
                {
                    text = $"{(selected ? "Selected · " : "")}{definition.DisplayName} ×{item.Value}",
                    name = "inventory-" + id
                };
                button.AddToClassList(BlockingClass);
                if (definition.Icon)
                {
                    var icon = new Image { sprite = definition.Icon, pickingMode = PickingMode.Ignore };
                    icon.style.width = 20;
                    icon.style.height = 20;
                    button.Add(icon);
                }
                slots.Add(button);
            }
        }

        public void Dispose()
        {
            root.UnregisterCallback<PointerDownEvent>(OnDown, TrickleDown.TrickleDown);
            root.UnregisterCallback<PointerUpEvent>(OnUp, TrickleDown.TrickleDown);
            slots.RemoveFromHierarchy();
            feedback.RemoveFromHierarchy();
        }
    }
}
