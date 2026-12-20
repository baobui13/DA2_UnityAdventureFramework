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
        private readonly List<AdventureDiagnostic> diagnostics = new();
        private readonly GameId gameId;

        internal ValidationReport(GameId gameId) => this.gameId = gameId;

        internal GameId GameId => gameId;
        internal IReadOnlyList<AdventureDiagnostic> Diagnostics => diagnostics.AsReadOnly();
        internal bool HasErrors => diagnostics.Any(item => item.Severity == AdventureSeverity.Error);

        internal void Add(AdventureDiagnostic diagnostic) => diagnostics.Add(diagnostic);

        internal void Error(string code, string kind, string id, string locator, string message, string fix = null) =>
            Add(new AdventureDiagnostic(code, AdventureSeverity.Error, message, gameId, kind, id, locator, fix));

        internal static bool CanLocate(AdventureDiagnostic diagnostic) =>
            !string.IsNullOrEmpty(diagnostic.SourceLocator) &&
            AssetDatabase.LoadMainAssetAtPath(AssetPath(diagnostic));

        private static string AssetPath(AdventureDiagnostic diagnostic) =>
            diagnostic.SourceLocator.Split(new[] { " :: " }, 2, StringSplitOptions.None)[0];

        internal static bool OpenFix(AdventureDiagnostic diagnostic)
        {
            var locator = diagnostic.SourceLocator;
            if (string.IsNullOrEmpty(locator))
                return false;

            var parts = locator.Split(new[] { " :: " }, 2, StringSplitOptions.None);
            var asset = AssetDatabase.LoadMainAssetAtPath(parts[0]);
            if (!asset)
                return false;

            if (parts.Length == 2 && asset is DialogueDefinition dialogue)
                DialogueDefinitionInspector.OpenNode(dialogue, parts[1]);
            else if (parts.Length == 2 && asset is SceneAsset)
            {
                var scene = SceneManager.GetSceneByPath(parts[0]);
                if (!SceneCatalog.IsLoadedScene(scene))
                    scene = EditorSceneManager.OpenScene(parts[0], OpenSceneMode.Additive);

                var target = FindTransform(scene.GetRootGameObjects().Select(root => root.transform), parts[1]);
                if (target)
                    asset = target.gameObject;
            }
            else if (parts.Length == 2 && asset is GameObject)
            {
                var stage = PrefabStageUtility.OpenPrefab(parts[0]);
                if (stage != null)
                {
                    var target = FindTransform(new[] { stage.prefabContentsRoot.transform }, parts[1]);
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
