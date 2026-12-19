using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework
{
    public sealed class SceneObjectRegistry
    {
        private readonly Dictionary<string, AdventureObjectIdentity> identities = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ObjectBinding> bindings = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ObjectStateBinding> states = new(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<Component, bool> presentationDefaults = new();

        private readonly Transform gameplayRoot;
        private readonly Scene scene;

        public SceneId SceneId { get; }
        public int Count => identities.Count;
        internal IEnumerable<AdventureObjectIdentity> Identities => identities.Values;
        internal bool IsActive => scene.isLoaded && gameplayRoot && gameplayRoot.gameObject.activeInHierarchy;

        private SceneObjectRegistry(SceneId id, GameObject root)
        {
            SceneId = id;
            gameplayRoot = root.transform;
            scene = root.scene;
        }

        public static bool TryCreate(AdventureSceneEntry entry, out SceneObjectRegistry registry,
            out AdventureDiagnostic diagnostic)
        {
            registry = null;
            var root = entry ? entry.GameplayRoot : null;
            if (!entry || !entry.SceneId.IsValid || !root || !root.scene.isLoaded ||
                root.scene != entry.gameObject.scene || root.transform.parent || entry.transform.IsChildOf(root.transform))
            {
                return Fail(entry, "OBJECT_REGISTRY_INVALID_ROOT", null,
                    "The loaded scene needs a valid Scene Entry outside its gameplay root.", out diagnostic);
            }

            var candidate = new SceneObjectRegistry(entry.SceneId, root);
            foreach (var identity in root.GetComponentsInChildren<AdventureObjectIdentity>(true))
            {
                string id = identity.InstanceId;
                if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty)
                    return Fail(entry, "OBJECT_ID_INVALID", id, $"Object {identity.name} needs a valid instance ID.", out diagnostic);
                if (!candidate.identities.TryAdd(id, identity))
                    return Fail(entry, "OBJECT_ID_DUPLICATE", id, "More than one object owns this instance ID.", out diagnostic);
            }

            foreach (var binding in root.GetComponentsInChildren<ObjectStateBinding>(true))
            {
                if (!candidate.TryGet(binding.TargetId, out _) || !candidate.states.TryAdd(binding.TargetId, binding))
                    return Fail(entry, "OBJECT_STATE_BINDING_INVALID", binding.TargetId,
                        "A presentation binding needs a unique target inside the scene's gameplay root.", out diagnostic);

                if (!candidate.AreLocal(binding.Renderers) || !candidate.AreLocal(binding.Colliders) ||
                    !candidate.AreLocal(binding.Colliders2D))
                {
                    return Fail(entry, "OBJECT_PRESENTATION_COMPONENT_INVALID", binding.TargetId,
                        "Presentation renderers and colliders must belong to the same gameplay root.", out diagnostic);
                }

                foreach (var renderer in binding.Renderers)
                    candidate.presentationDefaults.TryAdd(renderer, renderer.enabled);
                foreach (var collider in binding.Colliders)
                    candidate.presentationDefaults.TryAdd(collider, collider.enabled);
                foreach (var collider in binding.Colliders2D)
                    candidate.presentationDefaults.TryAdd(collider, collider.enabled);

                var keys = new HashSet<ObjectStateKey>();
                foreach (var presentation in binding.PresentationMap)
                    if (!presentation.State.IsValid || !keys.Add(presentation.State))
                        return Fail(entry, "OBJECT_PRESENTATION_KEY_INVALID", binding.TargetId,
                            "Presentation state keys must be nonempty and unique for the object.", out diagnostic);
            }

            foreach (var binding in root.GetComponentsInChildren<ObjectBinding>(true))
            {
                if (!candidate.TryGet(binding.TargetId, out _) || !candidate.bindings.TryAdd(binding.TargetId, binding) ||
                    (binding.VisualBinding && (!candidate.TryGetStateBinding(binding.TargetId, out var visual) ||
                        visual != binding.VisualBinding)))
                {
                    return Fail(entry, "OBJECT_BINDING_INVALID", binding.TargetId,
                        "An object binding needs a unique local target and a visual binding for that same target.", out diagnostic);
                }
            }

            registry = candidate;
            diagnostic = null;
            return true;
        }

        public bool TryGet(string id, out AdventureObjectIdentity identity) => TryGetLocal(identities, id, out identity);

        public bool TryGetBinding(string id, out ObjectBinding binding) => TryGetTargetBinding(bindings, id, out binding);

        public bool TryGetStateBinding(string id, out ObjectStateBinding binding) => TryGetTargetBinding(states, id, out binding);

        internal void ApplyPresentation(SessionSnapshot snapshot)
        {
            foreach (var id in states.Keys)
            {
                if (!TryGetStateBinding(id, out var binding) || !snapshot.TryGetObject(id, out var state))
                    continue;

                bool mapped = binding.TryGetPresentation(state, out var presentation);
                foreach (var renderer in binding.Renderers)
                    if (IsLocal(renderer))
                        renderer.enabled = mapped ? presentation.Visible : presentationDefaults[renderer];
                foreach (var collider in binding.Colliders)
                    if (IsLocal(collider))
                        collider.enabled = mapped ? presentation.Interactable : presentationDefaults[collider];
                foreach (var collider in binding.Colliders2D)
                    if (IsLocal(collider))
                        collider.enabled = mapped ? presentation.Interactable : presentationDefaults[collider];
            }
        }

        internal void OverlapPoint(Vector2 point, ContactFilter2D filter, List<Collider2D> hits)
        {
            hits.Clear();
            if (scene.isLoaded)
                scene.GetPhysicsScene2D().OverlapPoint(point, filter, hits);
        }

        public AdventureObjectIdentity ResolveCollider(Collider collider) => ResolveOwner(collider);

        public AdventureObjectIdentity ResolveCollider(Collider2D collider) => ResolveOwner(collider);

        private AdventureObjectIdentity ResolveOwner(Component collider)
        {
            var owner = IsLocal(collider)
                ? collider.GetComponentInParent<AdventureObjectIdentity>(includeInactive: true)
                : null;
            return owner && TryGet(owner.InstanceId, out var known) && known == owner ? owner : null;
        }

        private bool IsLocal(Component component) => gameplayRoot && component &&
            component.gameObject.scene == scene && component.transform.IsChildOf(gameplayRoot);

        private bool AreLocal<T>(IReadOnlyList<T> components) where T : Component
        {
            foreach (var component in components)
                if (!IsLocal(component))
                    return false;

            return true;
        }

        private bool TryGetTargetBinding<T>(Dictionary<string, T> entries, string id, out T binding) where T : Component
        {
            binding = null;
            return TryGet(id, out _) && TryGetLocal(entries, id, out binding);
        }

        private bool TryGetLocal<T>(Dictionary<string, T> entries, string id, out T entry) where T : Component
        {
            entry = null;
            if (string.IsNullOrEmpty(id) || !entries.TryGetValue(id, out var value) || !IsLocal(value))
                return false;

            entry = value;
            return true;
        }

        private static bool Fail(AdventureSceneEntry entry, string code, string id, string message,
            out AdventureDiagnostic diagnostic)
        {
            diagnostic = new AdventureDiagnostic(code, AdventureSeverity.Error, message, default, "Object",
                id, entry ? entry.gameObject.scene.path : null);
            return false;
        }
    }
}
