using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    // Keep values only: preview scenes have already closed when the inspector renders this.
    internal sealed class SceneImpact
    {
        internal CommandResult<string> Trash(CanvasWorkspace canvas, Func<SceneInfo, bool> confirm,
            Func<string, bool> moveToTrash = null)
        {
            if (Missing || !canvas || canvas.Find(Guid) == null || canvas.SchemaVersion != CanvasWorkspace.CurrentSchemaVersion)
                return new(CommandStatus.Rejected, Guid, step: "Trash", diagnostic: new AdventureDiagnostic(
                    "SCENE_REVIEW_EXPIRED", AdventureSeverity.Error, "Refresh the workspace and select an existing scene.",
                    game ? game.GameId : default, "Scene", Guid, Path));
            return SceneAssetCommands.Trash(Guid, info =>
            {
                if (info.Path != Path || !confirm(info)) return false;
                Verify(canvas);
                return true;
            }, beforeTrash: () => Verify(canvas, afterClose: true), moveToTrash: moveToTrash, afterTrash: () =>
            {
                if (!IsMissing(Guid))
                    throw new InvalidOperationException("Restore the scene with its original .meta and refresh.");
                if (Verified)
                {
                    canvas.Find(Guid).Remember(canvas.Game, SceneKey, Objects);
                    canvas.Save();
                    if (EditorUtility.IsDirty(canvas))
                        throw new InvalidOperationException("Save the workspace or restore the scene with its .meta.");
                }
                canvas.Reconcile(canvas.Folder);
            });
        }

        internal readonly string Guid, Path, SceneKey, Stamp;
        readonly string targetState;
        internal readonly SceneRegistration Registration;
        internal readonly string[] Objects, Links, Blockers, DirtySources;
        internal readonly UsageRow[] References;
        internal readonly bool Missing, Entry, Verified;
        internal readonly int DirectLinks;
        internal readonly string Scope;
        internal readonly string[] Sources;
        internal readonly string[] Profiles;
        readonly CanvasWorkspace workspace;
        readonly GameConfig game;

        internal static bool IsMissing(string guid) =>
            System.Guid.TryParseExact(guid, "N", out var parsed) && parsed != System.Guid.Empty &&
            Gone(AssetDatabase.GUIDToAssetPath(guid));

        private static bool Gone(string path) => string.IsNullOrEmpty(path) ||
            (!File.Exists(path) && !File.Exists(path + ".meta") && !Directory.Exists(path) &&
             string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)));

        internal static SceneImpact Read(CanvasWorkspace canvas, string guid, Func<bool> cancel = null) =>
            new(canvas, canvas.Game, guid, cancel);

        internal static SceneImpact MissingRegistration(GameConfig config, string guid) =>
            new(null, config, guid, null);

        SceneImpact(CanvasWorkspace canvas, GameConfig config, string guid, Func<bool> cancel)
        {
            workspace = canvas;
            game = config;
            Guid = guid;
            var node = canvas ? canvas.Find(guid) : null;
            var path = AssetDatabase.GUIDToAssetPath(guid);
            Missing = IsMissing(guid);
            if (!Missing && (SceneCatalog.Resolve(guid, "Assets").Status != SceneStatus.Available ||
                !File.Exists(path) || AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) != guid))
                throw new InvalidOperationException("Resolve the conflicting scene asset or GUID before continuing.");
            if (Missing && node != null && !string.IsNullOrEmpty(node.AssetPath) &&
                (File.Exists(node.AssetPath) || File.Exists(node.AssetPath + ".meta") ||
                 !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(node.AssetPath, AssetPathToGUIDOptions.OnlyExistingAssets))))
                throw new InvalidOperationException("The previous path is occupied. Refresh or Relink before cleaning.");
            Path = Missing ? node?.AssetPath : path;
            if (!Missing && config && config.BootstrapScene && AssetDatabase.GetAssetPath(config.BootstrapScene) == path)
                throw new InvalidOperationException("The game bootstrap cannot be removed.");
            Registration = config ? new SceneRegistrationMap(config.Scenes).Find(guid) : null;
            SceneKey = Registration?.SceneId.ToString() ?? node?.LastSceneId;
            bool relinked = config && Registration == null && !string.IsNullOrEmpty(SceneKey) &&
                config.Scenes.Any(scene => scene.SceneId.ToString() == SceneKey);
            Entry = !relinked && config && config.EntrySceneId.IsValid && config.EntrySceneId.ToString() == SceneKey;
            Scope = config ? $"{config.DisplayName} · {config.GameId}" : "No game attached. Gameplay references not checked.";
            var ids = canvas ? canvas.SceneNodeIds(guid) : new HashSet<string>();
            var links = canvas ? canvas.PresentationEdges.Where(edge =>
                ids.Contains(edge.From.NodeId) || ids.Contains(edge.To.NodeId)).ToArray() : Array.Empty<CanvasEdge>();
            DirectLinks = links.Where(edge => edge.From.NodeId == node?.NodeId || edge.To.NodeId == node?.NodeId)
                .Select(edge => edge.EdgeId).Distinct().Count();
            Links = links.Select(edge => edge.EdgeId).Distinct().ToArray();

            var key = new StringBuilder();
            if (canvas)
            {
                key.Append(EditorUtility.GetDirtyCount(canvas)).Append(canvas.WorkspaceId);
                key.Append(ReferenceFields.Source(canvas)).Append(EditorJsonUtility.ToJson(canvas));
            }
            key.Append(guid).Append(Path).Append(SceneKey).Append(Missing);
            var dirty = new HashSet<string>();
            void Track(string asset)
            {
                key.AppendLine(asset).Append(AssetDatabase.GetAssetDependencyHash(asset));
                var loaded = SceneManager.GetSceneByPath(asset);
                if (SceneCatalog.IsLoadedScene(loaded))
                {
                    if (asset != Path) key.Append(loaded.GetHashCode()).Append(loaded.isDirty);
                    if (loaded.isDirty) dirty.Add(asset);
                }
            }
            var targetScene = Missing ? default : SceneManager.GetSceneByPath(path);
            targetState = !Missing && SceneCatalog.IsLoadedScene(targetScene) ? targetScene.GetHashCode().ToString() : "";
            if (!Missing) Track(path);
            var sourceNames = new List<string>();
            var index = new UsageIndex();
            var rows = Array.Empty<UsageRow>();
            if (config)
            {
                try
                {
                    index.Begin(config, canvas ? ReferenceFields.Source(canvas) : null, Missing ? guid : null);
                    while (index.Running)
                    {
                        if (cancel?.Invoke() == true) throw new OperationCanceledException();
                        index.Tick(index.Generation);
                    }
                    if (!index.Complete)
                        throw new InvalidOperationException(index.Status + "\nRepair or Relink the failed sources and refresh.");
                    foreach (var source in index.Sources)
                    {
                        if (string.IsNullOrEmpty(source.Path)) continue;
                        Track(source.Path);
                        sourceNames.Add((source.Live ? "Live · " : "Saved · ") + source.Path);
                        if (source.Dirty) dirty.Add(source.Path);
                        key.Append(source.Dirty).Append(source.Path != Path && source.Live).Append(source.Snapshot);
                        dirty.UnionWith(source.DirtyRules);
                        foreach (var rules in source.RuleSources) key.AppendLine(rules.Key).Append(rules.Value);
                    }
                    rows = index.Rows.Distinct().ToArray();
                    foreach (var row in rows)
                        key.Append(JsonUtility.ToJson(row.Location)).Append(JsonUtility.ToJson(row.Context))
                            .Append(row.Raw).Append(row.Role).Append(row.Error);
                }
                finally { index.Cancel(); }
            }

            Sources = sourceNames.ToArray();
            var audio = config && config.ContentConfig ? config.ContentConfig.Audio : null;
            Profiles = audio ? audio.Profiles.Where(profile => profile.SceneId.ToString() == SceneKey)
                .Select(profile => $"Music: {profile.Music} · Ambience: {profile.Ambience}").ToArray() : Array.Empty<string>();
            DirtySources = dirty.OrderBy(value => value).ToArray();
            foreach (var source in DirtySources) key.AppendLine(source);
            Stamp = Hash128.Compute(key.ToString()).ToString();
            var definitions = rows.Where(row => row.Role == UsageRole.Definition &&
                row.Key.Kind == ReferenceKind.Object).ToArray();
            Verified = Missing ? node?.IdentitiesVerified == true && node.MatchesGame(config) && node.LastSceneId == SceneKey : Registration != null;
            Objects = Missing && Verified ? node.LastObjectIds.ToArray() :
                definitions.Where(row => row.Context.SceneGuid == guid).Select(row => row.Key.Id)
                    .OrderBy(id => id, StringComparer.Ordinal).ToArray();
            var owned = Objects.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var known = definitions.Select(row => row.Key.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var scenes = rows.Where(row => row.Role == UsageRole.Definition && row.Key.Kind == ReferenceKind.Scene)
                .Select(row => row.Key.Id).ToHashSet();
            var blockers = new List<string>();
            if (Entry) blockers.Add("Set another scene as Entry first.");
            if (Missing && node?.IdentitiesVerified == true && !node.MatchesGame(config))
                blockers.Add("Reconnect the game that owned the scene before cleaning.");
            if (Missing && !config && node?.IdentitiesVerified != true && !string.IsNullOrEmpty(SceneKey))
                blockers.Add("Reconnect the original game to verify references.");
            if (definitions.Any(r => r.Error != null) || definitions.GroupBy(r => r.Key).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Repair duplicate or invalid object identities and scan again.");
            // Relink moved the gameplay identity to another asset. Only unresolved IDs can still belong to the old record.
            if (relinked) owned.ExceptWith(known);
            if (Missing && owned.Overlaps(known))
                blockers.Add("Object identities are invalid or ambiguous. Repair them before continuing.");

            bool Affected(UsageRow row) => row.Key.Kind switch
            {
                ReferenceKind.Scene => !relinked && row.Key.Id == SceneKey ||
                    Missing && string.IsNullOrEmpty(SceneKey) && !scenes.Contains(row.Key.Id),
                ReferenceKind.Object => owned.Contains(row.Key.Id) ||
                    Missing && !Verified && !known.Contains(row.Key.Id),
                _ => false
            };
            References = rows.Where(row => row.Role != UsageRole.Definition && Affected(row)).ToArray();
            foreach (var row in References)
            {
                if (row.Context.SceneGuid == guid || row.Role == UsageRole.History &&
                    row.Location.Field.EndsWith(".fromId", StringComparison.Ordinal)) continue;
                if (row.Location.Field == "entrySceneId.value" && Entry) continue;
                blockers.Add(Describe(row));
            }
            Blockers = blockers.ToArray();
        }

        internal static string Describe(UsageRow row)
        {
            var context = row.Context;
            var loc = row.Location;
            var rule = string.IsNullOrEmpty(loc.RuleId) ? "" :
                $"{loc.Trigger} · {loc.ExpectedKind} · Rule {context.RuleOrdinal} {loc.RuleId} · Step {context.StepOrdinal} {loc.MemberId}";
            return $"{context.AssetPath} · {context.Hierarchy} {context.OwnerId} · {rule} {loc.Field} {row.Key.Id}" +
                (context.Disabled ? " (disabled)" : "") + $" · {row.Role}";
        }

        internal void Verify(CanvasWorkspace current, bool afterClose = false)
        {
            if (!SceneAssetCommands.CanEdit || !current || current != workspace || current.Game != game ||
                DirtySources.Length != 0)
                throw new InvalidOperationException("Save changes and scan again.");
            var now = Read(current, Guid);
            if (now.DirtySources.Length != 0 || now.Stamp != Stamp || now.targetState != (afterClose ? "" : targetState))
                throw new InvalidOperationException("Scene sources changed or are dirty. Save changes and scan again.");
        }
    }
}
