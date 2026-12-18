using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [Serializable]
    public struct ObjectStateKey : IEquatable<ObjectStateKey>
    {
        [SerializeField] private string value;

        public ObjectStateKey(string value) => this.value = value;
        public bool IsValid => !string.IsNullOrWhiteSpace(value);
        public bool Equals(ObjectStateKey other) => string.Equals(ToString(), other.ToString(), StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is ObjectStateKey other && Equals(other);
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
        public override string ToString() => value ?? string.Empty;
    }

    [Serializable]
    public struct ObjectAuthoredDefaults
    {
        [SerializeField] private ObjectStateKey state;
        public ObjectStateKey State => state;
    }

    [Serializable]
    public struct ObjectPresentation
    {
        [SerializeField] private ObjectStateKey state;
        [SerializeField] private bool visible;
        [SerializeField] private bool interactable;

        public ObjectStateKey State => state;
        public bool Visible => visible;
        public bool Interactable => interactable;
    }

    [DisallowMultipleComponent]
    public sealed class ObjectStateBinding : MonoBehaviour
    {
        [SerializeField] private string targetId;
        [SerializeField] private ObjectPresentation[] presentationMap = Array.Empty<ObjectPresentation>();
        [SerializeField] private Renderer[] renderers = Array.Empty<Renderer>();
        [SerializeField] private Collider[] colliders = Array.Empty<Collider>();
        [SerializeField] private Collider2D[] colliders2D = Array.Empty<Collider2D>();

        public string TargetId => targetId;
        public IReadOnlyList<ObjectPresentation> PresentationMap => Array.AsReadOnly(presentationMap);
        public IReadOnlyList<Renderer> Renderers => Array.AsReadOnly(renderers);
        public IReadOnlyList<Collider> Colliders => Array.AsReadOnly(colliders);
        public IReadOnlyList<Collider2D> Colliders2D => Array.AsReadOnly(colliders2D);

        // A missing mapping leaves the scene's authored renderer and collider defaults in effect.
        public bool TryGetPresentation(ObjectStateKey state, out ObjectPresentation presentation)
        {
            if (state.IsValid)
                foreach (var entry in presentationMap)
                {
                    if (!entry.State.Equals(state))
                        continue;
                    presentation = entry;
                    return true;
                }

            presentation = default;
            return false;
        }
    }
}
