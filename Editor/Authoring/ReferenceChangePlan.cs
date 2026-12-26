using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ReferenceChangePlan
    {
        internal CanvasWorkspace Workspace;
        internal UsageIndex Index;
        internal ReferenceKey Before, After;
        internal long Revision, Generation;
        internal UsageRow[] Patches = Array.Empty<UsageRow>(), Contexts = Array.Empty<UsageRow>();
        internal FieldLocator[] Selected;
        internal string[] OpenScenes = Array.Empty<string>();
        internal string Blocker;
        internal bool Unpublished, Consumed;
        internal int Version;
        internal string[] Progress;
        internal bool Rename => Selected == null;

        internal static UsageIndex Scan(CanvasWorkspace workspace)
        {
            var index = new UsageIndex();
            index.Begin(workspace.Game, ReferenceFields.Source(workspace));
            while (index.Running) index.Tick(index.Generation);
            return index;
        }

        internal static ReferenceChangePlan Prepare(CanvasWorkspace workspace, UsageIndex index, ReferenceKey key,
            string target, bool unpublished = false, IEnumerable<FieldLocator> selected = null, int version = 0,
            string[] progress = null)
        {
            var plan = new ReferenceChangePlan
            {
                Workspace = workspace, Index = index, Before = key, After = new ReferenceKey(key.Game, key.Kind, target),
                Revision = index.Revision, Generation = index.Generation, Selected = selected?.Distinct().ToArray(),
                Unpublished = unpublished, Version = version, Progress = progress?.ToArray()
            };
            try { plan.Blocker = plan.Check(); }
            catch (Exception error) { plan.Blocker = error.Message; }
            return plan;
        }

        internal static string PathOf(UsageRow row) => row.Context.AssetPath;
        internal static bool IsSceneField(UsageRow row) =>
            row.Context.AssetPath?.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) == true;

        string Check()
        {
            if (!Workspace || !Workspace.Game || Before.Game != Workspace.Game.GameId ||
                !Index.Matches(Workspace) || !Index.Complete) return "Refresh all sources for this game first.";
            if (Before.Kind == ReferenceKind.AnimationCue || string.IsNullOrWhiteSpace(After.Id) ||
                After.Id != After.Id.Trim() || Before.Equals(After) ||
                Before.Kind == ReferenceKind.Scene && !SceneId.TryParse(After.Id, out _) ||
                Before.Kind == ReferenceKind.Object && !ObjectAuthoring.IsValidId(After.Id))
                return "Enter a different, valid ID.";
            var source = Index.Find(Before).ToArray();
            var target = Index.Find(After).Where(r => r.Role != UsageRole.History).ToArray();
            if (Rename)
            {
                if (source.Count(r => r.Role == UsageRole.Definition) != 1 || target.Length != 0)
                    return "Rename requires one definition and a completely unused destination.";
                Contexts = source.Where(r => r.Role is UsageRole.Direct or UsageRole.Definition or UsageRole.RequiredMirror).ToArray();
                if (Contexts.Any(r => r.Error != null)) return "Repair invalid definitions or owner bindings first.";
            }
            else
            {
                if (target.Count(r => r.Role == UsageRole.Definition) != 1 || Selected.Length == 0)
                    return "Select direct uses and one existing destination of the same type.";
                Contexts = source.Where(r => r.Role == UsageRole.Direct && Selected.Contains(r.Location)).ToArray();
                if (Contexts.Select(r => r.Location).Distinct().Count() != Selected.Length)
                    return "Selected fields are missing or no longer direct uses.";
                foreach (var row in Contexts)
                {
                    string issue = Compatibility(row);
                    if (issue != null) return issue;
                }
            }

            var groups = Contexts.GroupBy(r => r.Location).ToArray();
            if (groups.Any(g => g.Key.Source.StartsWith("session:", StringComparison.Ordinal) ||
                g.GroupBy(r => (r.Context.SceneGuid, r.Context.OwnerId)).Any(c => c.Count() != 1) ||
                g.Select(r => r.Raw).Distinct().Count() != 1))
                return "Ambiguous or unsaved field. Resolve duplicate IDs and save new objects first.";
            Patches = groups.Select(g => g.First()).ToArray();
            OpenScenes = Patches.Where(IsSceneField).Select(r => r.Context.SceneGuid).Distinct()
                .Where(g => !SceneCatalog.IsLoadedScene(SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(g)))).ToArray();
            var paths = Patches.Select(PathOf).ToHashSet();
            if (Rename && Before.Kind == ReferenceKind.Object)
            {
                if (Workspace.ObjectLayouts.Any(l => string.Equals(l.SubjectKey, After.Id, StringComparison.OrdinalIgnoreCase)))
                    return "A layout already uses that ID.";
                paths.Add(AssetDatabase.GetAssetPath(Workspace));
            }
            foreach (var path in paths)
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                    !File.Exists(path) || new FileInfo(path).IsReadOnly || !AssetDatabase.IsOpenForEdit(path))
                    return "Missing or read-only source: " + path;
            var shared = SharedSource(paths);
            if (shared != null) return shared;
            return Rename && !Unpublished ? SaveCompatibilityValidator.CheckRename(Workspace.Game, Before, After, Version, Progress) : null;
        }

        string SharedSource(HashSet<string> paths)
        {
            foreach (var guid in AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var other = AssetDatabase.LoadAssetAtPath<GameConfig>(path);
                if (!other || other == Workspace.Game) continue;
                var dependencies = other.Scenes.Where(r => r != null).Select(r => AssetDatabase.GUIDToAssetPath(r.UnityGuid))
                    .Where(p => !string.IsNullOrEmpty(p)).Append(path).ToArray();
                var content = other.ContentConfig;
                bool sharedContent = content && (paths.Contains(AssetDatabase.GetAssetPath(content.StateDefinitions)) ||
                    paths.Contains(AssetDatabase.GetAssetPath(content.Audio)) ||
                    content.Dialogues.Any(d => d && paths.Contains(AssetDatabase.GetAssetPath(d))));
                if (sharedContent || AssetDatabase.GetDependencies(dependencies, true).Any(paths.Contains))
                    return "Shared with another game: " + path;
            }
            if (Rename && Before.Kind == ReferenceKind.Object)
                foreach (var guid in AssetDatabase.FindAssets("t:CanvasWorkspace", new[] { "Assets" }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    var other = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
                    if (other && other != Workspace && other.ObjectLayouts.Any(l =>
                        string.Equals(l.SubjectKey, Before.Id, StringComparison.OrdinalIgnoreCase)))
                        return "Shared layout: " + path;
                }
            return null;
        }

        string Compatibility(UsageRow row)
        {
            return Compatibility(row, Workspace.Game.ContentConfig, Index, Before, After);
        }

        internal static string Compatibility(UsageRow row, ContentConfig content, UsageIndex index,
            ReferenceKey before, ReferenceKey after)
        {
            var action = row.Location.Field.StartsWith("action.", StringComparison.Ordinal)
                ? JsonUtility.FromJson<RuleAction>(row.Context.MemberSnapshot) : null;
            if (before.Kind == ReferenceKind.Scene && action?.Kind == ActionKind.LoadScene &&
                action.Args.DestinationPointId.Length > 0)
                return "Select the default point before replacing a scene. Point IDs are local to each scene.";
            var condition = row.Location.Field == "condition.operand"
                ? JsonUtility.FromJson<RuleCondition>(row.Context.MemberSnapshot) : null;
            if (before.Kind == ReferenceKind.Item && action != null &&
                action.Args.Quantity > content.StateDefinitions.Items.Single(i => i.ItemId == after.Id).MaxStack)
                return "The quantity exceeds the destination item's stack limit.";
            if (before.Kind == ReferenceKind.AudioCue)
            {
                var cue = content.Audio.Cues.Single(c => c.CueId == after.Id);
                var category = row.Location.Field switch
                {
                    "profiles.music" => AudioCategory.Music, "profiles.ambience" => AudioCategory.Ambience,
                    _ => AudioCategory.Sfx
                };
                if (cue.Category != category) return "Incompatible audio category.";
                if (cue.Spatial && action?.Args.GlobalAfterTransition == true)
                    return "A global cue cannot use spatial audio.";
            }
            if (before.Kind == ReferenceKind.Flag)
            {
                var flags = content.StateDefinitions.Flags;
                if ((action?.Args.Value.Type ?? condition?.Value.Type) != flags.Single(f => f.FlagId == after.Id).ValueType)
                    return "Incompatible flag type.";
            }
            if (before.Kind == ReferenceKind.Object && action?.Kind != ActionKind.PlayAnimation)
            {
                var state = action?.Args.ObjectState ?? condition?.ObjectState;
                if (!state.HasValue || !index.SupportsState(after.Id, state.Value))
                    return "This state does not exist on the target object.";
            }
            if (before.Kind == ReferenceKind.Object && row.Location.ExpectedKind == nameof(ActionKind.PlayAnimation))
            {
                var cue = index.Rows.Single(r => r.Location.Source == row.Location.Source &&
                    r.Location.RuleId == row.Location.RuleId && r.Location.MemberId == row.Location.MemberId &&
                    r.Location.Field == "action.args.text" && r.Context.Equals(row.Context));
                var key = new ReferenceKey(before.Game, ReferenceKind.AnimationCue, cue.Raw, after.Id);
                if (index.Find(key).Count(r => r.Role == UsageRole.Definition && r.Context.SceneGuid == row.Context.SceneGuid) != 1)
                    return "The destination does not support this animation in the source scene.";
            }
            return null;
        }
    }
}
