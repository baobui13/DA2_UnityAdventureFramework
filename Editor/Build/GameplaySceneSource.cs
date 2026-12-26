using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class GameplaySceneSource
    {
        internal static (Camera[] Cameras, AudioListener[] Listeners) Devices(GameObject root) =>
            (root.GetComponentsInChildren<Camera>(true), root.GetComponentsInChildren<AudioListener>(true));

        internal static byte[] Capture(AdventureSceneEntry entry)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            var root = entry.GameplayRoot;

            // Use hierarchy positions for scene references. Instance IDs change on each preview load.
            WriteComponent(writer, entry);
            WriteComponent(writer, entry.PlayerRoot);
            writer.Write(entry.Points.Count);
            foreach (var point in entry.Points)
            {
                writer.Write(point?.Id ?? "");
                writer.Write(point?.Label ?? "");
                WriteAnchor(writer, point?.CameraAnchor);
                WriteAnchor(writer, point?.SpawnAnchor);
            }
            writer.Write(entry.Bindings.Count);
            foreach (var binding in entry.Bindings)
            {
                WriteComponent(writer, binding);
                writer.Write(binding is Behaviour behaviour && behaviour.enabled);
            }

            var (cameras, listeners) = Devices(root);
            writer.Write(cameras.Length);
            foreach (var camera in cameras)
            {
                WriteComponent(writer, camera);
                writer.Write(camera.enabled);
            }
            writer.Write(listeners.Length);
            foreach (var listener in listeners)
            {
                WriteComponent(writer, listener);
                writer.Write(listener.enabled);
            }

            var identities = root.GetComponentsInChildren<AdventureObjectIdentity>(true);
            writer.Write(identities.Length);
            foreach (var identity in identities)
            {
                WriteComponent(writer, identity);
                writer.Write(identity.InstanceId ?? "");
                writer.Write(identity.AuthoredDefaults.State.ToString());
            }

            var bindings = root.GetComponentsInChildren<ObjectBinding>(true);
            writer.Write(bindings.Length);
            foreach (var binding in bindings)
            {
                WriteComponent(writer, binding);
                writer.Write(binding.TargetId ?? "");
                writer.Write(binding.InteractionPriority);
                writer.Write(binding.SortingOrder);
                writer.Write(GameCatalogCompiler.AssetKey(binding.RuleSet));
                WriteComponent(writer, binding.VisualBinding);
            }

            var visuals = root.GetComponentsInChildren<ObjectStateBinding>(true);
            writer.Write(visuals.Length);
            foreach (var visual in visuals)
            {
                WriteComponent(writer, visual);
                writer.Write(visual.TargetId ?? "");
                writer.Write(visual.PresentationMap.Count);
                foreach (var pose in visual.PresentationMap)
                {
                    writer.Write(pose.State.ToString());
                    writer.Write(pose.Visible);
                    writer.Write(pose.Interactable);
                }
                WriteTargets(writer, visual.Renderers, target => target.enabled);
                WriteTargets(writer, visual.Colliders, target => target.enabled);
                WriteTargets(writer, visual.Colliders2D, target => target.enabled);
            }

            var animations = root.GetComponentsInChildren<AnimationBinding>(true);
            writer.Write(animations.Length);
            foreach (var animation in animations)
            {
                WriteComponent(writer, animation);
                WriteComponent(writer, animation.Animator);
                writer.Write(GameCatalogCompiler.AssetKey(animation.Animator ? animation.Animator.runtimeAnimatorController : null));
                writer.Write(animation.Layer ?? "");
                writer.Write(animation.TimeoutSeconds);
                writer.Write(animation.StateMap.Count);
                foreach (var pose in animation.StateMap)
                {
                    writer.Write(pose.State.ToString());
                    writer.Write(pose.StatePath ?? "");
                }
                writer.Write(animation.CueMap.Count);
                foreach (var cue in animation.CueMap)
                {
                    writer.Write(cue.Key ?? "");
                    writer.Write(cue.StatePath ?? "");
                    writer.Write(cue.Trigger ?? "");
                    writer.Write(cue.Optional);
                }
            }

            writer.Flush();
            return buffer.ToArray();
        }

        private static void WriteTargets<T>(BinaryWriter writer, IReadOnlyList<T> targets,
            Func<T, bool> enabled) where T : Component
        {
            writer.Write(targets.Count);
            foreach (var target in targets)
            {
                WriteComponent(writer, target);
                writer.Write(target && enabled(target));
            }
        }

        private static void WriteAnchor(BinaryWriter writer, Transform anchor)
        {
            WriteComponent(writer, anchor);
            if (!anchor) return;
            anchor.GetPositionAndRotation(out var position, out var rotation);
            writer.Write(position.x);
            writer.Write(position.y);
            writer.Write(position.z);
            writer.Write(rotation.x);
            writer.Write(rotation.y);
            writer.Write(rotation.z);
            writer.Write(rotation.w);
        }

        private static void WriteComponent(BinaryWriter writer, Component component)
        {
            writer.Write(component != null);
            if (!component)
                return;
            writer.Write(component.GetType().FullName ?? "");
            writer.Write(Array.IndexOf(component.GetComponents<Component>(), component));
            var chain = new Stack<Transform>();
            for (var current = component.transform; current; current = current.parent)
                chain.Push(current);
            writer.Write(chain.Count);
            foreach (var part in chain)
            {
                writer.Write(part.GetSiblingIndex());
                writer.Write(part.name);
                writer.Write(part.gameObject.activeSelf);
            }
        }
    }
}
