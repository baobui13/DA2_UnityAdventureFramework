using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class UsageIndex
    {
        internal enum Freshness { Unscanned, Reading, Current, Stale, Failed }

        internal sealed class Source
        {
            internal string Path, Error;
            internal bool Dirty;
            internal string Snapshot;
            internal readonly Dictionary<string, string> RuleSources = new();
            internal readonly HashSet<string> DirtyRules = new();
            internal bool Scene, Live;
            internal readonly Dictionary<string, ObjectStateDefinition> Objects = new(StringComparer.OrdinalIgnoreCase);
            internal Freshness State;
            internal long Revision;
            internal IReadOnlyList<UsageRow> Rows = Array.Empty<UsageRow>();
        }

        readonly Dictionary<string, Source> sources = new();
        readonly Queue<SceneRegistration> pending = new();
        string workspace, config;
        GameId game;
        internal long Generation { get; private set; }
        internal long Revision { get; private set; }
        internal bool Matches(CanvasWorkspace value) => workspace == ReferenceFields.Source(value) &&
            config == ReferenceFields.Source(value.Game) && game == value.Game.GameId;
        internal bool Running => pending.Count > 0;
        internal int Inspections { get; private set; }
        internal IEnumerable<Source> Sources => sources.Values;
        internal bool Complete => !Running && sources.Count > 0 && Sources.All(s => s.State == Freshness.Current);
        internal string Status
        {
            get
            {
                string Count(bool scene) => $"{Sources.Count(s => s.Scene == scene && s.State == Freshness.Current)}/{Sources.Count(s => s.Scene == scene)}";
                return $"{(Complete ? "Complete" : "Incomplete")} · Scenes {Count(true)} · Assets {Count(false)}" +
                    string.Concat(Sources.Where(s => s.Error != null).Select(s => $"\n{s.Path}: {s.Error}"));
            }
        }

        internal bool SupportsState(string id, ObjectStateKey state) =>
            Sources.Any(s => s.State == Freshness.Current && s.Objects.TryGetValue(id, out var def) && def.Allows(state));

        internal IEnumerable<UsageRow> Rows => Sources.SelectMany(s => s.Rows);
        internal IEnumerable<UsageRow> Find(ReferenceKey key)
        {
            if (string.IsNullOrWhiteSpace(key.Id) ||
                (key.Kind == ReferenceKind.AnimationCue && string.IsNullOrWhiteSpace(key.Scope)))
                throw new ArgumentException("Enter an ID and, for animation, a target object ID.");
            return Rows.Where(r => r.Key.Equals(key)).OrderBy(r => r.Context.AssetPath, StringComparer.Ordinal)
                .ThenBy(r => r.Context.OwnerId, StringComparer.Ordinal).ThenBy(r => r.Location.Trigger)
                .ThenBy(r => r.Context.RuleOrdinal).ThenBy(r => r.Context.StepOrdinal)
                .ThenBy(r => r.Location.Field, StringComparer.Ordinal);
        }

        internal void Cancel()
        {
            Generation++;
            pending.Clear();
            foreach (var source in Sources)
            {
                source.State = Freshness.Stale;
                source.Revision = ++Revision;
            }
        }

        internal void Invalidate() => Cancel();

        internal void Begin(GameConfig target, string workspaceId, string missingGuid = null)
        {
            Cancel();
            var old = new Dictionary<string, Source>(sources);
            sources.Clear();
            if (!target) return;
            var identity = ReferenceFields.Source(target);
            if (game != target.GameId || workspace != workspaceId || config != identity) old.Clear();
            game = target.GameId;
            workspace = workspaceId;
            config = identity;

            Source Register(string key, string path, bool scene = false)
            {
                var source = new Source { Path = path, Scene = scene, Revision = ++Revision };
                if (old.TryGetValue(key, out var previous)) source.Rows = previous.Rows;
                sources.Add(key, source);
                return source;
            }

            void Asset(ScriptableObject value, string label)
            {
                if (!value)
                {
                    Fail(Register("missing:" + label, label), "Missing asset");
                    return;
                }
                string key = ReferenceFields.Source(value);
                if (sources.ContainsKey(key)) return;
                var source = Register(key, AssetDatabase.GetAssetPath(value));
                source.Live = true;
                source.Dirty = EditorUtility.IsDirty(value);
                source.Snapshot = EditorJsonUtility.ToJson(value);
                Read(source, Generation, reader => reader.Read(value));
            }

            Asset(target, "Game");
            if (!game.IsValid || target.Scenes.Count == 0)
                Fail(sources[config], "Invalid game or missing scenes");
            var content = target.ContentConfig;
            Asset(content, "Content");
            if (content)
            {
                Asset(content.StateDefinitions, "State definitions");
                if (content.Audio) Asset(content.Audio, "Audio");
                else
                {
                    using var serialized = new SerializedObject(content);
                    if (serialized.FindProperty("audio").objectReferenceInstanceIDValue != 0)
                        Asset(null, "Audio");
                }
                int i = 0;
                foreach (var dialogue in content.Dialogues) Asset(dialogue, "Dialogue " + ++i);
            }
            int step = 0;
            foreach (var migration in target.MigrationRefs)
                Asset(migration?.Migration as ContentMigration, "Migration " + ++step);
            foreach (var registration in target.Scenes)
            {
                var guid = registration?.UnityGuid;
                if (string.IsNullOrEmpty(guid) || !registration.SceneId.IsValid || sources.ContainsKey(guid) ||
                    target.Scenes.Count(r => r?.SceneId == registration.SceneId) != 1)
                {
                    Fail(sources[config], "Invalid or duplicate scene registration");
                    continue;
                }
                Register(guid, AssetDatabase.GUIDToAssetPath(guid), true);
                if (guid == missingGuid && SceneImpact.IsMissing(guid))
                {
                    sources[guid].Path = null;
                    sources[guid].Rows = Array.Empty<UsageRow>();
                    sources[guid].State = Freshness.Current;
                }
                else
                    pending.Enqueue(registration);
            }
        }

        void Fail(Source source, string error)
        {
            source.Error = error;
            source.State = Freshness.Failed;
            source.Revision = ++Revision;
        }

        void Read(Source source, long token, Action<ReferenceFields> collect)
        {
            source.State = Freshness.Reading;
            var reader = new ReferenceFields(game);
            try
            {
                collect(reader);
                if (token != Generation) return;
                source.Rows = reader.Rows;
                source.State = Freshness.Current;
                source.Revision = ++Revision;
            }
            catch (Exception ex)
            {
                if (token == Generation) Fail(source, ex.Message);
            }
        }

        internal void Tick(long token)
        {
            if (token != Generation || !Running) return;
            var registration = pending.Dequeue();
            var guid = registration.UnityGuid;
            var source = sources[guid];
            Read(source, token, reader =>
            {
                if (string.IsNullOrEmpty(source.Path) || !AssetDatabase.LoadAssetAtPath<SceneAsset>(source.Path))
                    throw new InvalidOperationException("Missing scene " + guid);
                source.Live = SceneCatalog.IsLoadedScene(SceneManager.GetSceneByPath(source.Path));
                Inspections++;
                SavedSceneScanner.Inspect(source.Path, false, scene =>
                {
                    source.Dirty = source.Live && scene.isDirty;
                    var gameplay = ObjectAuthoring.GetGameplayRoot(scene, registration.SceneId);
                    var visuals = gameplay.GetComponentsInChildren<ObjectStateBinding>(true);
                    foreach (var item in gameplay.GetComponentsInChildren<AdventureObjectIdentity>(true))
                    {
                        if (!ObjectAuthoring.IsValidId(item.InstanceId) || !item.AuthoredDefaults.State.IsValid) continue;
                        var visual = visuals.FirstOrDefault(v =>
                            string.Equals(v.TargetId, item.InstanceId, StringComparison.OrdinalIgnoreCase));
                        try { source.Objects.TryAdd(item.InstanceId, ObjectStateDefinition.FromBinding(item, visual)); }
                        catch (ArgumentException) { /* An invalid state map cannot be used as a retarget destination. */ }
                    }
                    foreach (var root in scene.GetRootGameObjects())
                    foreach (var component in root.GetComponentsInChildren<Component>(true))
                    {
                        if (component is ObjectBinding owner && owner.RuleSet)
                        {
                            string rulePath = AssetDatabase.GetAssetPath(owner.RuleSet);
                            if (EditorUtility.IsDirty(owner.RuleSet)) source.DirtyRules.Add(rulePath);
                            source.RuleSources.TryAdd(rulePath, EditorJsonUtility.ToJson(owner.RuleSet));
                        }
                        if (component is ObjectBinding binding && !binding.RuleSet)
                        {
                            using var serialized = new SerializedObject(binding);
                            if (serialized.FindProperty("ruleSet").objectReferenceInstanceIDValue != 0)
                                throw new InvalidOperationException("Missing rule set in " + component.name);
                        }
                        if (!component) throw new InvalidOperationException("Missing script in " + root.name);
                        if (component is not (AdventureSceneEntry or AdventureObjectIdentity or ObjectBinding
                            or ObjectStateBinding or AnimationBinding)) continue;
                        var identity = component.GetComponent<AdventureObjectIdentity>();
                        reader.Read(component, new UsageContext
                        {
                            SceneGuid = guid, AssetPath = source.Path,
                            Hierarchy = AnimationUtility.CalculateTransformPath(component.transform, null),
                            OwnerId = identity ? identity.InstanceId : null
                        });
                    }
                });
            });
        }
    }
}
