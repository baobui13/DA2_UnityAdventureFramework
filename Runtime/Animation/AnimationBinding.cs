using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [Serializable]
    public struct AnimationStateMapping
    {
        [SerializeField] private ObjectStateKey state;
        [SerializeField] private string statePath;

        public ObjectStateKey State => state;
        public string StatePath => statePath;
    }

    [Serializable]
    public struct AnimationCueMapping
    {
        [SerializeField] private string key;
        [SerializeField] private string statePath;
        [SerializeField] private string trigger;
        [SerializeField] private bool optional;

        public string Key => key;
        public string StatePath => statePath;
        public string Trigger => trigger;
        public bool Optional => optional;
    }

    [DisallowMultipleComponent]
    [AddComponentMenu("Adventure Framework/Animation Binding")]
    public sealed class AnimationBinding : MonoBehaviour
    {
        [SerializeField] private Animator animator;
        [SerializeField] private string layer = "Base Layer";
        [SerializeField] private AnimationStateMapping[] stateMap = Array.Empty<AnimationStateMapping>();
        [SerializeField] private AnimationCueMapping[] cueMap = Array.Empty<AnimationCueMapping>();
        [SerializeField, Min(.01f)] private float timeoutSeconds = 5f;

        // Scene instances inherit their own ID, including instances copied from a prefab.
        public string TargetId => TryGetComponent<AdventureObjectIdentity>(out var identity)
            ? identity.InstanceId
            : string.Empty;
        public Animator Animator => animator;
        public string Layer => layer;
        public IReadOnlyList<AnimationStateMapping> StateMap => stateMap;
        public IReadOnlyList<AnimationCueMapping> CueMap => cueMap;
        public float TimeoutSeconds => timeoutSeconds;

        internal bool OwnsAnimator => animator && TryGetComponent<AdventureObjectIdentity>(out var identity) &&
            animator.GetComponentInParent<AdventureObjectIdentity>(true) == identity;

        internal bool TryGetCue(string key, out AnimationCueMapping cue)
        {
            foreach (var entry in cueMap)
                if (entry.Key == key)
                {
                    cue = entry;
                    return true;
                }

            cue = default;
            return false;
        }

        internal bool IsFullPath(string path) =>
            !string.IsNullOrEmpty(layer) && !string.IsNullOrEmpty(path) &&
            path.StartsWith(layer + ".", StringComparison.Ordinal) && path.Length > layer.Length + 1;
    }
}
