using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    internal sealed class PointerRouter
    {
        private readonly AdventureSessionState state;
        private readonly InventoryHud hud;
        private readonly Action<InteractionRequest> dispatch;
        private readonly List<Collider2D> hits = new();
        private readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        private Camera camera;
        private SceneObjectRegistry registry;
        private ContactFilter2D filter;
        private Plane plane;
        private bool pressed;
        private bool released;
        private bool hudBlocked;
        private int gestureVersion;
        private Vector2 releasePosition;
        private SessionView down;
        private bool escape;
        private SessionView escapeView;

        public PointerRouter(AdventureSessionState state, InventoryHud hud, Action<InteractionRequest> dispatch)
        {
            this.state = state;
            this.hud = hud;
            this.dispatch = dispatch;
        }

        public void Bind(Camera camera, SceneObjectRegistry registry, LayerMask layers, float planeZ)
        {
            this.camera = camera;
            this.registry = registry;
            filter = new ContactFilter2D { useTriggers = true };
            filter.SetLayerMask(layers);
            plane = new Plane(Vector3.forward, new Vector3(0, 0, planeZ));
            CancelInput();
        }

        public void SetModal(bool blocked)
        {
            if (state.IsInteractionModal != blocked)
                CancelInput();
            state.IsInteractionModal = blocked;
        }

        public void Press(Vector2 position)
        {
            pressed = false;
            if (released || state.IsInteractionModal)
                return;
            down = state.Gate.Read();
            if (down.Status != SessionStatus.Ready)
                return;

            pressed = true;
            hudBlocked = hud?.Blocks(position) == true;
            gestureVersion = hud?.GestureVersion ?? 0;
        }

        public void Release(Vector2 position)
        {
            if (!pressed)
                return;
            pressed = false;
            released = true;
            releasePosition = position;
            hudBlocked |= hud?.Blocks(position) == true;
        }

        public void CancelInput() => pressed = released = escape = false;

        public void Escape()
        {
            escapeView = state.Gate.Read();
            escape = !state.IsInteractionModal && escapeView.Status == SessionStatus.Ready;
        }

        private static bool IsCurrent(SessionView before, SessionView now) =>
            now.Status == SessionStatus.Ready && before.SceneEpoch == now.SceneEpoch && before.Revision == now.Revision;

        public void Dispatch()
        {
            var view = state.Gate.Read();
            if (escape)
            {
                escape = false;
                if (IsCurrent(escapeView, view))
                    state.TrySelect(null);
                view = state.Gate.Read();
            }

            if (!released)
                return;
            released = false;
            if (!IsCurrent(down, view) || hudBlocked || (hud != null &&
                (hud.GestureVersion != gestureVersion || hud.Blocks(releasePosition))) ||
                !camera || registry == null || registry.SceneId != state.Snapshot.SceneId)
                return;

            var ray = camera.ScreenPointToRay(releasePosition);
            if (!plane.Raycast(ray, out float distance))
                return;
            var binding = Pick(ray.GetPoint(distance));
            if (!binding)
                return;

            string item = state.Selection.CurrentItemId;
            dispatch(new InteractionRequest(binding.TargetId, item == null ? InteractionTrigger.Click : InteractionTrigger.UseItem,
                item, view.SceneEpoch));
        }

        internal ObjectBinding Pick(Vector2 point)
        {
            if (registry == null)
                return null;

            ObjectBinding best = null;
            seen.Clear();
            registry.OverlapPoint(point, filter, hits);
            foreach (var hit in hits)
            {
                var owner = registry.ResolveCollider(hit);
                if (!owner || !seen.Add(owner.InstanceId) || !TryGetInteractable(owner.InstanceId, out var binding))
                    continue;

                if (!best || binding.InteractionPriority > best.InteractionPriority ||
                    (binding.InteractionPriority == best.InteractionPriority && (binding.SortingOrder > best.SortingOrder ||
                     (binding.SortingOrder == best.SortingOrder &&
                      string.CompareOrdinal(binding.TargetId, best.TargetId) < 0))))
                    best = binding;
            }
            return best;
        }

        public bool TryGetInteractable(string id, out ObjectBinding binding)
        {
            binding = null;
            if (registry == null || registry.SceneId != state.Snapshot.SceneId ||
                !registry.TryGet(id, out var owner) || !owner.gameObject.activeInHierarchy ||
                !registry.TryGetBinding(id, out binding) || !binding.isActiveAndEnabled || !binding.RuleSet)
                return false;

            return !registry.TryGetStateBinding(id, out var visual) ||
                !state.Snapshot.TryGetObject(id, out var key) ||
                !visual.TryGetPresentation(key, out var presentation) || presentation.Interactable;
        }
    }
}
