using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class CanvasPreferences
    {
        private static string Key => $"DA2.AdventureWorkspace.{Application.dataPath}";
        private static string HistoryKey => Key + ".History";

        [Serializable]
        private sealed class History
        {
            public Visit[] visits;
        }

        [Serializable]
        private sealed class Visit
        {
            public string configGuid;
            public string utc;
        }

        private static string GuidOf(UnityEngine.Object asset) =>
            AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset), AssetPathToGUIDOptions.OnlyExistingAssets);

        internal static string ViewKey(CanvasWorkspace workspace) =>
            workspace && AssetDatabase.Contains(workspace) ? $"{Key}.{GuidOf(workspace)}.View" : null;

        internal static CanvasWorkspace ResolveRecent(string legacyPath = CanvasWorkspace.WorkspacePath)
        {
            var guid = EditorPrefs.GetString(Key, "");
            if (Guid.TryParseExact(guid, "N", out _))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.StartsWith("Assets/", StringComparison.Ordinal))
                {
                    var recent = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
                    if (Valid(recent) && (recent.Game || path == legacyPath))
                        return recent;
                }
            }
            var legacy = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(legacyPath);
            return Valid(legacy) ? legacy : null;

            static bool Valid(CanvasWorkspace value) => value && value.SchemaVersion <= CanvasWorkspace.CurrentSchemaVersion
                && SceneCatalog.IsValidFolder(value.Folder) && (!value.Game || GameSetup.IsComplete(value.Game, value, out _));
        }

        internal static Dictionary<string, DateTime> ReadHistory()
        {
            var dates = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            Visit[] visits;
            try { visits = JsonUtility.FromJson<History>(EditorPrefs.GetString(HistoryKey, ""))?.visits; }
            catch (ArgumentException) { return dates; }

            foreach (var visit in visits ?? Array.Empty<Visit>())
            {
                if (visit == null || !Guid.TryParseExact(visit.configGuid, "N", out _) ||
                    !DateTime.TryParseExact(visit.utc, "O", CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind, out var date) || date.Kind != DateTimeKind.Utc)
                    continue;

                string path = AssetDatabase.GUIDToAssetPath(visit.configGuid);
                if (path.StartsWith("Assets/", StringComparison.Ordinal) && AssetDatabase.LoadAssetAtPath<GameConfig>(path)
                    && (!dates.TryGetValue(visit.configGuid, out var last) || date > last))
                    dates[visit.configGuid] = date;
            }
            return dates;
        }

        internal static void RecordOpen(CanvasWorkspace workspace)
        {
            if (workspace.Game)
            {
                var dates = ReadHistory();
                dates[GuidOf(workspace.Game)] = DateTime.UtcNow;
                var history = new History
                {
                    visits = dates.Select(pair => new Visit
                    {
                        configGuid = pair.Key,
                        utc = pair.Value.ToString("O", CultureInfo.InvariantCulture)
                    }).ToArray()
                };
                EditorPrefs.SetString(HistoryKey, JsonUtility.ToJson(history));
            }
            EditorPrefs.SetString(Key, GuidOf(workspace));
        }
    }
}
