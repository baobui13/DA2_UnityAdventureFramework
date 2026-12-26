using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ValidationReport
    {
        private const string DialogueAssetPrefix = "globalID=";
        private static readonly string[] LocatorSeparator = { " :: " };
        private readonly List<AdventureDiagnostic> diagnostics = new();
        private readonly GameId gameId;

        internal ValidationReport(GameId gameId) => this.gameId = gameId;

        internal GameId GameId => gameId;
        internal IReadOnlyList<AdventureDiagnostic> Diagnostics => diagnostics.AsReadOnly();
        internal bool HasErrors => diagnostics.Any(item => item.Severity == AdventureSeverity.Error);

        internal void Add(AdventureDiagnostic diagnostic) => diagnostics.Add(diagnostic);

        internal void Error(string code, string kind, string id, string locator, string message, string fix = null) =>
            Add(new AdventureDiagnostic(code, AdventureSeverity.Error, message, gameId, kind, id, locator, fix));

        internal static bool CanLocate(AdventureDiagnostic diagnostic) => LocateAsset(diagnostic, out _, out _);

        internal static string DialogueLocator(DialogueDefinition definition, string node = null)
        {
            string path = AssetDatabase.GetAssetPath(definition);
            string locator = $"{path}{LocatorSeparator[0]}{DialogueAssetPrefix}{GlobalObjectId.GetGlobalObjectIdSlow(definition)}";
            return node == null ? locator : $"{locator}{LocatorSeparator[0]}{node}";
        }

        private static UnityEngine.Object LocateAsset(AdventureDiagnostic diagnostic, out string path, out string detail)
        {
            path = detail = null;
            if (string.IsNullOrEmpty(diagnostic.SourceLocator))
                return null;

            var parts = diagnostic.SourceLocator.Split(LocatorSeparator, 2, StringSplitOptions.None);
            path = parts[0];
            detail = parts.Length == 2 ? parts[1] : null;
            if (diagnostic.SubjectKind != "Dialogue" || detail?.StartsWith(DialogueAssetPrefix, StringComparison.Ordinal) != true)
                return IsAssetDatabasePath(path) ? AssetDatabase.LoadMainAssetAtPath(path) : null;

            var address = detail.Split(LocatorSeparator, 2, StringSplitOptions.None);
            detail = address.Length == 2 ? address[1] : null;
            return GlobalObjectId.TryParse(address[0].Substring(DialogueAssetPrefix.Length), out var id)
                ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id) as DialogueDefinition : null;
        }

        private static bool IsAssetDatabasePath(string path) =>
            (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)) &&
            !path.Contains('\\') && !path.Any(char.IsControl) &&
            !path.Split('/').Any(segment => string.IsNullOrWhiteSpace(segment) || segment == "." || segment == "..");

        internal static void SelectSource(AdventureDiagnostic diagnostic)
        {
            var source = LocateAsset(diagnostic, out _, out _);
            if (!source) return;
            Selection.activeObject = source;
            EditorGUIUtility.PingObject(source);
        }

        internal static bool OpenFix(AdventureDiagnostic diagnostic)
        {
            var asset = LocateAsset(diagnostic, out string path, out string detail);
            if (!asset)
                return false;

            if (diagnostic.SubjectKind == "Dialogue" && asset is DialogueDefinition dialogue)
                DialogueDefinitionInspector.OpenNode(dialogue, string.IsNullOrEmpty(detail) ? null : detail);
            else if (detail != null && asset is SceneAsset)
            {
                var scene = SceneManager.GetSceneByPath(path);
                if (!SceneCatalog.IsLoadedScene(scene))
                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);

                var target = FindTransform(scene.GetRootGameObjects().Select(root => root.transform), detail);
                if (target)
                    asset = target.gameObject;
            }
            else if (detail != null && asset is GameObject)
            {
                var stage = PrefabStageUtility.OpenPrefab(path);
                if (stage != null)
                {
                    var target = FindTransform(new[] { stage.prefabContentsRoot.transform }, detail);
                    if (target)
                        asset = target.gameObject;
                }
            }

            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            return true;
        }

        private static Transform FindTransform(IEnumerable<Transform> roots, string path)
        {
            Transform target = null;
            foreach (string segment in path.Split('/'))
            {
                var candidates = target ? target.Cast<Transform>() : roots;
                target = candidates.FirstOrDefault(item => ObjectIdentityValidator.FormatHierarchySegment(item) == segment);
                if (!target)
                    break;
            }

            return target;
        }
    }
}
