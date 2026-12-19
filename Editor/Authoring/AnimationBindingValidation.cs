using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class AnimationBindingValidation
    {
        internal static void Check(AnimationBinding binding, ObjectStateDefinition definition,
            Action<string, AdventureSeverity, string> report)
        {
            void Error(string code, string message) => report(code, AdventureSeverity.Error, message);
            if (!ObjectAuthoring.IsValidId(binding.TargetId))
                Error("ANIMATION_TARGET_INVALID", "Register the owning Object before using this binding.");
            if (!binding.OwnsAnimator || !binding.Animator.enabled)
                Error("ANIMATION_ANIMATOR_INVALID", "Assign an enabled Animator owned by this Object.");

            var states = ReadStates(binding, out var controller, out var overrides);
            if (!controller || !controller.layers.Any(layer => layer.name == binding.Layer))
                Error("ANIMATION_LAYER_INVALID", $"Select a controller layer matching '{binding.Layer}'.");
            if (!float.IsFinite(binding.TimeoutSeconds) || binding.TimeoutSeconds <= 0)
                Error("ANIMATION_TIMEOUT_INVALID", "Set a positive finite cue timeout.");

            var checkedMotions = new HashSet<Motion>();
            void CheckEvents(Motion motion)
            {
                if (!motion || !checkedMotions.Add(motion))
                    return;
                if (motion is BlendTree tree)
                    foreach (var child in tree.children)
                        CheckEvents(child.motion is AnimationClip childClip
                            ? ResolveClip(childClip, overrides) : child.motion);
                else if (motion is AnimationClip clip && AnimationUtility.GetAnimationEvents(clip).Length > 0)
                    report("ANIMATION_EVENTS_IGNORED", AdventureSeverity.Warning,
                        $"Animation Events on '{clip.name}' are suppressed while Adventure controls this Animator. Use a rule action for gameplay effects.");
            }

            var stateKeys = new HashSet<ObjectStateKey>();
            foreach (var entry in binding.StateMap)
            {
                if (!entry.State.IsValid || !stateKeys.Add(entry.State) || (definition != null && !definition.Allows(entry.State)))
                    Error("ANIMATION_STATE_KEY_INVALID", $"Stable key '{entry.State}' must be a unique Object state.");
                if (!states.TryGetValue(entry.StatePath ?? string.Empty, out var motion) || !motion)
                    Error("ANIMATION_STABLE_INVALID", $"Stable state '{entry.StatePath}' needs an unambiguous state with motion on layer '{binding.Layer}'.");
                else
                    CheckEvents(motion);
            }
            if (definition == null || definition.Keys.Any(key => !stateKeys.Contains(key)))
                Error("ANIMATION_STABLE_INCOMPLETE", "Map every authored Object state to a stable Animator state.");

            var cueKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cue in binding.CueMap)
            {
                if (string.IsNullOrWhiteSpace(cue.Key) || !cueKeys.Add(cue.Key))
                    Error("ANIMATION_CUE_KEY_INVALID", $"Cue key '{cue.Key}' must be nonempty and unique.");
                var severity = cue.Optional ? AdventureSeverity.Warning : AdventureSeverity.Error;
                if (!states.TryGetValue(cue.StatePath ?? string.Empty, out var motion) || !motion)
                    report("ANIMATION_CUE_STATE_INVALID", severity,
                        $"Cue '{cue.Key}' needs an unambiguous state with motion on layer '{binding.Layer}'.");
                else
                    CheckEvents(motion);
                if (!string.IsNullOrEmpty(cue.Trigger) && (!controller || !controller.parameters.Any(parameter =>
                    parameter.name == cue.Trigger && parameter.type == AnimatorControllerParameterType.Trigger)))
                    report("ANIMATION_CUE_PARAMETER_INVALID", severity, $"Cue '{cue.Key}' needs a Trigger named '{cue.Trigger}'.");
            }
        }

        internal static Dictionary<string, Motion> ReadStates(AnimationBinding binding, out AnimatorController controller) =>
            ReadStates(binding, out controller, out _);

        private static Dictionary<string, Motion> ReadStates(AnimationBinding binding, out AnimatorController controller,
            out IReadOnlyList<AnimatorOverrideController> overrides)
        {
            var overrideControllers = new List<AnimatorOverrideController>();
            RuntimeAnimatorController runtime = binding.Animator ? binding.Animator.runtimeAnimatorController : null;
            while (runtime is AnimatorOverrideController overrideController)
            {
                overrideControllers.Add(overrideController);
                runtime = overrideController.runtimeAnimatorController;
            }

            overrides = overrideControllers;
            controller = runtime as AnimatorController;
            var states = new Dictionary<string, Motion>(StringComparer.Ordinal);
            if (!controller)
                return states;

            var source = controller;
            var layers = source.layers;
            int index = Array.FindIndex(layers, layer => layer.name == binding.Layer);
            if (index < 0)
                return states;

            var layer = layers[index];
            var machine = layer.syncedLayerIndex >= 0 ? layers[layer.syncedLayerIndex].stateMachine : layer.stateMachine;
            void Scan(AnimatorStateMachine current, string prefix)
            {
                foreach (var child in current.states)
                {
                    var motion = source.GetStateEffectiveMotion(child.state, index);
                    if (motion is AnimationClip clip)
                        motion = ResolveClip(clip, overrideControllers);
                    string path = prefix + child.state.name;
                    if (!states.TryAdd(path, motion))
                        states[path] = null; // Unity resolves full paths, so ambiguous mappings are invalid.
                }
                foreach (var child in current.stateMachines)
                    Scan(child.stateMachine, prefix + child.stateMachine.name + ".");
            }

            Scan(machine, layer.name + ".");
            return states;
        }

        private static AnimationClip ResolveClip(AnimationClip clip, IReadOnlyList<AnimatorOverrideController> overrides)
        {
            for (int index = overrides.Count - 1; index >= 0; index--)
                if (overrides[index][clip] is AnimationClip replacement && replacement)
                    clip = replacement;

            return clip;
        }
    }
}
