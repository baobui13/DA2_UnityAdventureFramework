using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal enum SceneBuildContext { None, Global, Profile, Explicit }

    // A snapshot never owns Unity objects from the temporary scene.
    internal sealed class SceneDetails
    {
        internal readonly struct Device
        {
            internal readonly string Kind, Status, Path;
            readonly GlobalObjectId locator;
            readonly EntityId liveId;

            internal Device(string kind, Component component, string status)
            {
                Kind = kind;
                Status = status;
                Path = AnimationUtility.CalculateTransformPath(component.transform, null);
                locator = GlobalObjectId.GetGlobalObjectIdSlow(component);
                liveId = component.GetEntityId();
            }

            internal Component Resolve(string guid)
            {
                var component = (locator.targetObjectId != 0
                    ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(locator)
                    : EditorUtility.EntityIdToObject(liveId)) as Component;
                return component && AssetDatabase.AssetPathToGUID(component.gameObject.scene.path) == guid
                    ? component : null;
            }
        }

        readonly List<Device> devices = new();
        internal IReadOnlyList<Device> Devices => devices;
        internal SceneInfo Info { get; private set; }
        internal SceneId Id { get; private set; }
        internal string Registration { get; private set; }
        internal string Source { get; private set; }
        internal string Audio { get; private set; }
        internal string Error { get; private set; }

        internal static SceneDetails Read(CanvasWorkspace workspace, string guid)
        {
            var result = new SceneDetails { Info = SceneCatalog.Resolve(guid, workspace.Folder) };
            var game = workspace.Game;
            var matches = game ? game.Scenes.Where(r => r?.UnityGuid == guid).ToArray() : Array.Empty<SceneRegistration>();
            if (matches.Length == 1)
            {
                result.Id = matches[0].SceneId;
                result.Registration = (game.EntrySceneId == result.Id ? "Entry" : "Registered") + " · " + result.Id;
            }
            else result.Registration = matches.Length == 0 ? "Unregistered" : "Duplicate registration";

            try
            {
                var library = game && game.ContentConfig ? game.ContentConfig.Audio : null;
                result.Audio = !result.Id.IsValid ? "No unique registration" :
                    !library ? "Missing Audio Library" : result.ReadAudio(library);
            }
            catch (Exception ex) { result.Audio = "Audio read failed · " + ex.Message; }

            result.Source = "Missing";
            if (result.Info.ScopeStatus != SceneStatus.Missing)
            {
                result.Source = "Saved";
                try { SavedSceneScanner.Inspect(result.Info.Path, false, result.Inspect); }
                catch (Exception ex) { result.Error = "Scene read failed · " + ex.Message; }
            }
            return result;
        }

        string ReadAudio(AudioLibrary library)
        {
            var profiles = library.Profiles.Where(p => p != null && p.SceneId == Id).ToArray();
            if (profiles.Length == 0) return "No scene profile";
            if (profiles.Length > 1) return "Duplicate scene profiles";
            var profile = profiles[0];
            string Cue(string key) => string.IsNullOrEmpty(key) ? "None" :
                library.Cues.Count(c => c != null && c.CueId == key) switch
                {
                    0 => key + " (missing)",
                    1 => key,
                    _ => key + " (duplicate)"
                };
            return $"Music · {Cue(profile.Music)}\nAmbience · {Cue(profile.Ambience)}";
        }

        void Inspect(Scene scene)
        {
            if (Info.OpenStatus == SceneOpenStatus.Loaded)
                Source = scene.isDirty ? "Open · Unsaved" : "Open · Saved";
            var entries = scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();
            foreach (var entry in entries)
            {
                devices.Add(new Device("Scene Entry", entry, entry.SceneId.ToString()));
                var root = entry.GameplayRoot;
                if (!root || root.scene != scene) continue;
                var points = SavedSceneScanner.Points(entry, issue => devices.Add(new Device("Destination error", entry, issue)));
                if (entry.Points.Count == 0) devices.Add(new Device("Destination", entry, "Default only"));
                foreach (var point in points)
                    devices.Add(new Device("Destination", entry, point.Value + " · " + point.Key));
                devices.Add(new Device("Gameplay root", root.transform, root.activeSelf ? "Active" : "Inactive"));
                var (cameras, listeners) = GameplaySceneSource.Devices(root);
                foreach (var camera in cameras)
                    devices.Add(new Device("Camera", camera, camera.enabled ? "Enabled" : "Disabled"));
                foreach (var listener in listeners)
                    devices.Add(new Device("Listener", listener, listener.enabled ? "Enabled" : "Disabled"));
            }
            if (entries.Length != 1) Error = entries.Length == 0 ? "Missing Scene Entry" : "Duplicate Scene Entries";
            else if (Id.IsValid && entries[0].SceneId != Id) Error = "Scene Entry ID differs from Game Config";
            else if (!entries[0].GameplayRoot || entries[0].GameplayRoot.scene != scene) Error = "Invalid gameplay root";
            else
            {
                try { AdventureSceneContent.GetStagedCamera(entries[0]); }
                catch (InvalidOperationException ex) { Error = ex.Message; }
            }
        }

        internal string Build(SceneBuildContext context, BuildProfile profile = null, string[] explicitPaths = null)
        {
            if (context == SceneBuildContext.None || context == SceneBuildContext.Profile && !profile ||
                context == SceneBuildContext.Explicit && explicitPaths == null) return "No context";
            if (Info.ScopeStatus == SceneStatus.Missing) return "Missing scene";
            try
            {
                bool supplied = context == SceneBuildContext.Explicit;
                var selected = context == SceneBuildContext.Profile ? profile : null;
                var paths = supplied ? explicitPaths : GameValidator.EffectiveScenes(selected);
                bool Matches(string path) => string.Equals(path?.Replace('\\', '/'), Info.Path, StringComparison.OrdinalIgnoreCase);
                var indices = Enumerable.Range(0, paths.Length).Where(i => Matches(paths[i])).ToArray();
                if (indices.Length != 0)
                    return (indices.Length == 1 ? "Included" : "Duplicate") + $" [{string.Join(", ", indices)}]";
                if (!supplied)
                {
                    var raw = selected && selected.overrideGlobalScenes ? selected.scenes : EditorBuildSettings.globalScenes;
                    if (raw.Any(s => !s.enabled && Matches(s.path))) return "Disabled";
                }
                return "Absent";
            }
            catch (Exception ex) { return "Build list read failed · " + ex.Message; }
        }
    }
}
