using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class CanvasResult
    {
        internal string Guid, SceneId, Path, Title, Hierarchy, Instance, Global, ViewKey, NodeId, LayoutId;
        internal string Prefab, PrefabGuid, State;
        internal bool Registered, Live, Managed, Animator, IsScene;
        internal int Order, Count;
        internal bool Dirty, Entry, Unread, ValidRegistration;
        internal string Errors;
        internal readonly HashSet<int> ErrorIds = new();
        internal readonly HashSet<int> DirectErrors = new();
        internal readonly List<(string Rule, string Action, string Cue)> Audio = new();
        internal string Registration => Unread && !IsScene ? "Unread" : ValidRegistration ? "Registered" : Managed ? "ID conflict" : "Unregistered";
        internal string SceneInfo => $"{(Entry ? "Entry · " : "")}{(Live ? "Open" : "Closed")}{(Dirty ? " · Dirty" : "")} · " +
            (Unread ? "Unread" : $"{Count} objects");
        internal string Indicator(string name) => Unread ? "Unread" : name switch
        {
            "State" => string.IsNullOrEmpty(State) ? "Missing" : State,
            "Animator" => Animator ? "Yes" : "No",
            "PlayAudio" => Audio.Count.ToString(),
            _ => Triggers.Contains(name) ? "Yes" : "No"
        };
        internal static readonly string[] Indicators = { "Click", "UseItem", "State", "Animator", "PlayAudio" };
        internal string Summary => $"{(Unread ? "Unread" : Live ? "Live" : "Saved")} · {Registration} · {Errors}\n{Path} · {SceneId}\n{Guid}\n" +
            (IsScene ? SceneInfo : $"{Hierarchy} · {Instance}\n{Prefab}\n" +
                string.Join(" · ", Indicators.Select(i => $"{i}: {Indicator(i)}")) +
                (Audio.Count > 0 ? "\n" + string.Join(", ", Audio.Select(a => a.Cue)) : ""));
        internal readonly List<string> Actions = new(), Cues = new(), Triggers = new();
        internal readonly List<(string Asset, string Set, string Owner, string Rule)> Rules = new();
        internal string Key => IsScene ? Guid : $"{Guid}/{Instance}/{Global ?? ViewKey ?? Order.ToString()}";
    }

    internal sealed class CanvasSearch
    {
        readonly CanvasWorkspace workspace;
        readonly Queue<string> pending = new();
        readonly Dictionary<string, List<CanvasResult>> data = new();
        readonly string source;
        int generation;
        internal readonly Dictionary<string, string> Errors = new();
        internal IEnumerable<CanvasResult> Rows => data.Values.SelectMany(rows => rows);
        internal bool Running { get; private set; }
        internal int Processed => data.Count + Errors.Count;
        internal int Total => Processed + pending.Count;
        internal bool Current => workspace && source == Source(workspace);
        internal static string Source(CanvasWorkspace w)
        {
            if (!w) return null;
            string game = w.Game ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(w.Game)) : "";
            return $"{w.WorkspaceId}/{w.Folder}/{game}/{w.Game?.GameId}";
        }

        internal CanvasSearch(CanvasWorkspace workspace)
        {
            this.workspace = workspace;
            source = Source(workspace);
        }

        internal const int PageSize = 25;
        internal static IEnumerable<T> Page<T>(IEnumerable<T> rows, int page) => rows.Skip(page * PageSize).Take(PageSize);

        internal static CanvasResult[] Match(IEnumerable<CanvasResult> rows, string text)
        {
            var compare = StringComparer.OrdinalIgnoreCase;
            bool Contains(string value) => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true;
            bool Exact(CanvasResult r) => compare.Equals(text, r.Guid) || compare.Equals(text, r.SceneId) ||
                compare.Equals(text, r.Instance) || compare.Equals(text, r.NodeId) || compare.Equals(text, r.PrefabGuid);
            return rows.Where(r => Contains(r.Title) || Contains(r.Hierarchy) || Contains(r.Guid) ||
                    Contains(r.SceneId) || Contains(r.NodeId) || Contains(r.Instance) || Contains(r.Prefab) ||
                    Contains(r.PrefabGuid) || r.Actions.Any(Contains) || r.Cues.Any(Contains))
                .OrderByDescending(Exact).ThenBy(r => r.Path, compare).ThenBy(r => r.Hierarchy, compare)
                .ThenBy(r => r.Key, compare).ThenBy(r => r.Order).ToArray();
        }

        internal void Stop()
        {
            generation++;
            Running = false;
        }

        internal void Start()
        {
            Stop();
            pending.Clear();
            Errors.Clear();
            var ids = SceneCatalog.List(workspace.Folder).Select(s => s.Guid)
                .Concat(workspace.Game ? workspace.Game.Scenes.Where(s => s != null).Select(s => s.UnityGuid)
                    : Enumerable.Empty<string>()).Select(g => SceneCatalog.NormalizeGuid(g) ?? "")
                .Distinct().ToArray();
            foreach (var old in data.Keys.Except(ids).ToArray()) data.Remove(old);
            foreach (string id in ids)
                if (!data.ContainsKey(id)) pending.Enqueue(id);
            Running = pending.Count > 0;
        }

        internal void Invalidate(string guid)
        {
            generation++;
            guid = SceneCatalog.NormalizeGuid(guid);
            foreach (string id in data.Keys.Where(id => guid == null || guid == id).ToArray())
            {
                data.Remove(id);
                pending.Enqueue(id);
            }
        }

        internal void Step()
        {
            if (!Running || pending.Count == 0 || !Current || EditorApplication.isPlayingOrWillChangePlaymode) { Stop(); return; }
            int ticket = generation;
            string guid = pending.Dequeue();
            int previews = EditorSceneManager.previewSceneCount;
            try
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Scene asset missing.");
                List<CanvasResult> rows = null;
                SavedSceneScanner.Inspect(path, false, scene => rows = Read(workspace, scene, guid));
                if (ticket == generation && Current) data[guid] = rows;
            }
            catch (Exception ex)
            {
                if (ticket == generation) Errors[guid] = ex.Message;
                if (EditorSceneManager.previewSceneCount > previews || ex.Message.Contains("close the preview")) Stop();
            }
            if (ticket == generation) Running = pending.Count > 0 && Current;
        }

        internal static List<CanvasResult> Read(CanvasWorkspace w, Scene scene, string guid)
        {
            if (!scene.IsValid() || !scene.isLoaded || AssetDatabase.AssetPathToGUID(scene.path) != guid)
                throw new InvalidOperationException("Scene has changed.");
            var game = w.Game;
            var regs = game ? game.Scenes.Where(r => r != null &&
                string.Equals(r.UnityGuid, guid, StringComparison.OrdinalIgnoreCase)).ToArray()
                : Array.Empty<SceneRegistration>();
            var id = regs.FirstOrDefault()?.SceneId ?? default;
            if (regs.Length > 1 || (regs.Length == 1 && (!id.IsValid || game.Scenes.Count(r => r?.SceneId == id) != 1)))
                throw new InvalidOperationException("Invalid or duplicate scene registration.");
            var root = ObjectAuthoring.GetGameplayRoot(scene, id);
            bool live = SceneCatalog.IsLoadedScene(scene);
            CanvasResult Row() => new() { Guid = guid, Path = scene.path, SceneId = id.ToString(),
                Registered = id.IsValid, Live = live };
            var parent = Row();
            parent.IsScene = true;
            parent.Entry = game && id.IsValid && game.EntrySceneId == id;
            parent.Dirty = live && scene.isDirty;
            parent.Title = scene.name;
            parent.Hierarchy = scene.path;
            parent.NodeId = w.Find(guid)?.NodeId;
            var rows = new List<CanvasResult> { parent };
            var animations = scene.GetRootGameObjects().SelectMany(rootObject =>
                rootObject.GetComponentsInChildren<AnimationBinding>(true)).Where(a => !string.IsNullOrEmpty(a.TargetId))
                .ToLookup(a => a.TargetId, StringComparer.OrdinalIgnoreCase);
            var bindings = ObjectCatalog.Bindings(scene).ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var item in ObjectAuthoring.ReadCandidates(scene, root))
            {
                var row = Row();
                rows.Add(row);
                row.Order = rows.Count;
                row.Title = item.name;
                row.Hierarchy = AnimationUtility.CalculateTransformPath(item.transform, null);
                var identity = item.GetComponent<AdventureObjectIdentity>();
                row.Managed = identity;
                row.Instance = identity ? identity.InstanceId : null;
                row.State = identity ? identity.AuthoredDefaults.State.ToString() : null;
                row.Animator = item.GetComponent<Animator>();
                var global = GlobalObjectId.GetGlobalObjectIdSlow(item);
                if (global.targetObjectId != 0 && global.assetGUID.ToString() == guid) row.Global = global.ToString();
                if (live) row.ViewKey = item.GetInstanceID().ToString();
                row.LayoutId = identity ? row.Instance : row.Global == null ? null : "unity:" + row.Global;
                if (!string.IsNullOrEmpty(row.LayoutId))
                    row.NodeId = w.FindObjectLayout(guid, row.LayoutId)?.NodeId ??
                        CanvasWorkspace.ObjectNodeId(identity ? "" : guid, row.LayoutId);
                row.Prefab = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(item);
                if (!string.IsNullOrEmpty(row.Prefab)) row.PrefabGuid = AssetDatabase.AssetPathToGUID(row.Prefab);
                if (!string.IsNullOrEmpty(row.Instance) && bindings.TryGetValue(row.Instance, out var group))
                    foreach (var binding in group)
                        if (binding.RuleSet) CaptureRules(row, binding.RuleSet, game, animations);
            }
            return rows;
        }

        internal static void Summarize(List<CanvasResult> rows, ValidationReport report, bool outdated)
        {
            var parents = rows.Where(r => r.IsScene).ToDictionary(r => r.Guid);
            var identities = rows.Where(r => r.Managed).ToLookup(r => r.Instance, StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                row.Count = 0;
                row.ErrorIds.Clear();
                row.DirectErrors.Clear();
                row.ValidRegistration = row.IsScene ? row.Registered :
                    !row.Unread && ObjectAuthoring.IsValidId(row.Instance) && identities[row.Instance].Count() == 1;
            }
            foreach (var child in rows.Where(r => !r.IsScene)) parents[child.Guid].Count++;
            if (report != null && !outdated)
            {
                var issues = report.Diagnostics;
                for (int i = 0; i < issues.Count; i++)
                {
                    if (issues[i].Severity != AdventureSeverity.Error) continue;
                    var owner = AdventureCanvasWindow.ResolveDiagnostic(issues[i], rows);
                    if (owner == null) continue;
                    owner.DirectErrors.Add(i);
                    owner.ErrorIds.Add(i);
                    parents[owner.Guid].ErrorIds.Add(i);
                }
            }
            foreach (var row in rows)
                row.Errors = report == null ? "Not validated" : outdated ? "Out of date" :
                    row.Unread && row.ErrorIds.Count == 0 ? "Unread" : $"{row.ErrorIds.Count} errors";
        }

        static void CaptureRules(CanvasResult row, ObjectRuleSet set, GameConfig game,
            ILookup<string, AnimationBinding> animations)
        {
            string asset = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(set));
            foreach (var trigger in set.TriggerBindings.Where(t => t != null))
            {
                row.Triggers.Add(trigger.Trigger.ToString());
                foreach (var rule in trigger.Rules.Where(r => r != null))
                {
                    row.Rules.Add((asset, set.RuleSetId, set.OwnerObjectId, rule.RuleId));
                    foreach (var action in rule.Actions.Where(a => a != null))
                    {
                        row.Actions.Add(action.Kind.ToString());
                        if (action.Kind == ActionKind.PlayAnimation)
                        {
                            string cue = action.Args.Text;
                            row.Cues.Add(cue);
                            string owner = string.IsNullOrEmpty(action.Args.Operand) ? row.Instance : action.Args.Operand;
                            foreach (var mapping in animations[owner].SelectMany(a => a.CueMap).Where(m => m.Key == cue))
                            {
                                row.Cues.Add(mapping.StatePath);
                                row.Cues.Add(mapping.Trigger);
                            }
                        }
                        if (action.Kind != ActionKind.PlayAudio) continue;
                        string key = action.Args.Operand;
                        row.Audio.Add((rule.RuleId, action.ActionId, key));
                        row.Cues.Add(key);
                        var audio = game && game.ContentConfig ? game.ContentConfig.Audio : null;
                        var clip = audio ? audio.Cues.FirstOrDefault(c => c != null && c.CueId == key)?.Clip : null;
                        if (clip) row.Cues.Add(clip.name);
                    }
                }
            }
        }
    }
}
