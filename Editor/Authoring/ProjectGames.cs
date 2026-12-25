using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class GameRow
    {
        internal string ConfigGuid { get; }
        internal string Path { get; }
        internal string Name { get; }
        internal string EntryPath { get; }
        internal string WorkspacePath { get; }
        internal ContentConfig Content { get; }
        internal bool DuplicateId { get; }
        internal bool NeedsRepair { get; }
        internal DateTime? LastOpened { get; }

        internal GameRow(string guid, GameConfig game, CanvasWorkspace workspace, bool duplicate, DateTime? opened)
        {
            ConfigGuid = guid;
            Path = AssetDatabase.GetAssetPath(game);
            Name = string.IsNullOrWhiteSpace(game.DisplayName) ? System.IO.Path.GetFileNameWithoutExtension(Path) : game.DisplayName;
            Content = game.ContentConfig;
            NeedsRepair = !GameSetup.IsComplete(game, workspace, out var entryPath);
            EntryPath = entryPath;
            WorkspacePath = workspace ? AssetDatabase.GetAssetPath(workspace) : null;
            DuplicateId = duplicate;
            LastOpened = opened;
        }
    }

    internal static class ProjectGames
    {
        private static string[] Find(string filter) => AssetDatabase.FindAssets(filter, new[] { "Assets" });

        internal static IEnumerable<CanvasWorkspace> Workspaces(Func<string, string[]> find = null) =>
            (find ?? Find)("t:CanvasWorkspace").Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(path => path, StringComparer.Ordinal)
                .Select(AssetDatabase.LoadAssetAtPath<CanvasWorkspace>)
                .Where(workspace => workspace && workspace.Game);

        internal static GameRow[] Query(Func<string, string[]> find = null)
        {
            var games = (find ?? Find)("t:GameConfig").Distinct(StringComparer.Ordinal)
                .Select(guid => (guid, game: AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GUIDToAssetPath(guid))))
                .Where(item => item.game && AssetDatabase.IsMainAsset(item.game)).ToArray();
            var workspaces = Workspaces(find).ToLookup(workspace => workspace.Game);
            var duplicates = games.Where(item => item.game.GameId.IsValid).GroupBy(item => item.game.GameId)
                .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            var history = CanvasPreferences.ReadHistory();
            return games.Select(item => new GameRow(item.guid, item.game, workspaces[item.game].FirstOrDefault(),
                    duplicates.Contains(item.game.GameId), history.TryGetValue(item.guid, out var date) ? date : null))
                .OrderByDescending(row => row.LastOpened)
                .ThenBy(row => row.Path, StringComparer.Ordinal)
                .ThenBy(row => row.ConfigGuid, StringComparer.Ordinal).ToArray();
        }
    }
}
