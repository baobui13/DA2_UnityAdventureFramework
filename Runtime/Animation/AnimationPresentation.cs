using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    internal sealed class AnimationPresentation
    {
        private readonly Dictionary<string, Target> targets = new(StringComparer.OrdinalIgnoreCase);
        private SceneObjectRegistry registry;
        private SessionSnapshot snapshot;
        private long epoch;

        internal bool IsBoundTo(SceneObjectRegistry current, long sceneEpoch) => registry == current && epoch == sceneEpoch;

        internal void Bind(SceneObjectRegistry current, SessionSnapshot committed, long sceneEpoch)
        {
            if (current?.SceneId != committed.SceneId || !current.IsActive)
            {
                Clear();
                return;
            }

            if (registry != current || epoch != sceneEpoch)
            {
                Clear();
                registry = current;
                epoch = sceneEpoch;
                foreach (var identity in current.Identities)
                    if (identity && identity.TryGetComponent<AnimationBinding>(out var binding))
                        targets.Add(identity.InstanceId, new Target(binding));
            }

            snapshot = committed;
            foreach (var target in targets.Values)
                target.Bind(snapshot);
        }

        internal void Emit(string id, string key, long sceneEpoch, SessionSnapshot committed)
        {
            if (sceneEpoch != epoch || registry?.IsActive != true)
                return;
            snapshot = committed;
            if (targets.TryGetValue(id, out var target) && registry.TryGet(id, out _))
                target.Emit(key, committed);
            else
                Debug.LogWarning($"ANIMATION_CUE_MISSING: Target {id} has no animation binding for '{key}'.");
        }

        internal void Tick()
        {
            if (registry?.IsActive != true)
            {
                Clear();
                return;
            }

            foreach (var target in targets.Values)
                target.Tick(snapshot);
        }

        internal void Clear()
        {
            foreach (var target in targets.Values)
                target.Release(snapshot);
            targets.Clear();
            registry = null;
            snapshot = null;
        }

        private sealed class Target
        {
            private readonly AnimationBinding binding;
            private readonly Animator animator;
            private readonly bool authoredFireEvents;
            private ObjectStateKey applied;
            private bool hasApplied;
            private int cueLayer;
            private int cueState;
            private string cueTrigger;
            private bool cueEntered;
            private double deadline;

            internal Target(AnimationBinding binding)
            {
                this.binding = binding;
                animator = binding.OwnsAnimator ? binding.Animator : null;
                if (animator)
                {
                    authoredFireEvents = animator.fireEvents;
                    animator.fireEvents = false;
                }
            }

            internal void Bind(SessionSnapshot committed)
            {
                if (cueState != 0 || !binding)
                    return;
                if (animator && !animator.isActiveAndEnabled)
                {
                    hasApplied = false;
                    return;
                }

                committed.TryGetObject(binding.TargetId, out var state);
                if (hasApplied && applied.Equals(state))
                    return;
                hasApplied = true;
                applied = state;
                foreach (var mapping in binding.StateMap)
                    if (mapping.State.Equals(state) && TryResolve(mapping.StatePath, out var layer, out var hash))
                    {
                        Play(layer, hash);
                        return;
                    }

                Warn("ANIMATION_STABLE_INVALID", $"Cannot bind stable state '{state}' on layer '{binding.Layer}'.");
            }

            internal void Emit(string key, SessionSnapshot committed)
            {
                if (!binding)
                    return;
                if (cueState != 0)
                    Finish(committed);
                if (!binding.TryGetCue(key, out var cue))
                {
                    Warn("ANIMATION_CUE_MISSING", $"No cue mapping for '{key}'.");
                    return;
                }

                if (!TryResolve(cue.StatePath, out var layer, out var hash) ||
                    (!string.IsNullOrEmpty(cue.Trigger) && !HasTrigger(cue.Trigger)))
                {
                    Warn(cue.Optional ? "ANIMATION_CUE_SKIPPED" : "ANIMATION_CUE_INVALID",
                        $"Cue '{key}' needs state '{cue.StatePath}' and a valid Trigger parameter when specified.");
                    return;
                }

                cueLayer = layer;
                cueState = hash;
                cueTrigger = cue.Trigger;
                cueEntered = false;
                float timeout = binding.TimeoutSeconds;
                deadline = Time.realtimeSinceStartupAsDouble + (float.IsFinite(timeout) && timeout > 0f ? timeout : 5f);
                if (string.IsNullOrEmpty(cueTrigger))
                    Play(layer, hash);
                else
                    animator.SetTrigger(cueTrigger);
            }

            internal void Tick(SessionSnapshot committed)
            {
                if (cueState == 0 || !binding)
                    return;

                if (animator && animator.isActiveAndEnabled && cueLayer < animator.layerCount)
                {
                    var current = animator.GetCurrentAnimatorStateInfo(cueLayer);
                    bool inCue = current.fullPathHash == cueState;
                    if ((inCue && current.normalizedTime >= 1f) || (cueEntered && !inCue))
                    {
                        Finish(committed);
                        return;
                    }
                    cueEntered |= inCue;
                }

                if (Time.realtimeSinceStartupAsDouble >= deadline)
                {
                    Warn("ANIMATION_CUE_TIMEOUT", $"Cue on layer '{binding.Layer}' timed out.");
                    Finish(committed);
                }
            }

            internal void Release(SessionSnapshot committed)
            {
                try
                {
                    if (cueState != 0 && committed != null && animator && animator.isActiveAndEnabled)
                        Finish(committed);
                    else
                        ResetCue();
                }
                finally
                {
                    if (animator)
                        animator.fireEvents = authoredFireEvents;
                }
            }

            private void Finish(SessionSnapshot committed)
            {
                ResetCue();
                hasApplied = false;
                Bind(committed);
            }

            private void ResetCue()
            {
                if (animator && !string.IsNullOrEmpty(cueTrigger) && HasTrigger(cueTrigger))
                    animator.ResetTrigger(cueTrigger);
                cueState = 0;
                cueTrigger = null;
            }

            private bool TryResolve(string path, out int layer, out int hash)
            {
                layer = -1;
                hash = 0;
                if (!animator || !animator.isActiveAndEnabled || !animator.runtimeAnimatorController ||
                    !binding.IsFullPath(path))
                    return false;
                layer = animator.GetLayerIndex(binding.Layer);
                hash = Animator.StringToHash(path);
                return layer >= 0 && hash != 0 && animator.HasState(layer, hash);
            }

            private bool HasTrigger(string name)
            {
                foreach (var parameter in animator.parameters)
                    if (parameter.name == name && parameter.type == AnimatorControllerParameterType.Trigger)
                        return true;
                return false;
            }

            private void Play(int layer, int hash)
            {
                animator.Play(hash, layer, 0f);
                animator.Update(0f);
            }

            private void Warn(string code, string message)
            {
                if (binding)
                    Debug.LogWarning($"{code}: {binding.TargetId}: {message}", binding);
            }
        }
    }
}
