using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor
{
    internal static class GameCatalogCompiler
    {
        internal static ValidationReport Generate(GameConfig game)
        {
            var report = Compile(game, null, out var snapshot, out var bound);
            if (report.HasErrors)
                return report;

            string gamePath = AssetDatabase.GetAssetPath(game);
            try
            {
                string boundPath = AssetDatabase.GetAssetPath(bound);
                if (bound && bound.GameId != game.GameId)
                {
                    report.Error("BOOTSTRAP_CATALOG_CONFLICT", "Scene", null, AssetDatabase.GetAssetPath(game.BootstrapScene),
                        "Bootstrap references a Game Catalog for another game. Assign a Bootstrap for this game.");
                    return report;
                }

                if (!gamePath.StartsWith("Assets/", StringComparison.Ordinal))
                    throw new InvalidOperationException("Save the Game Config under Assets.");

                string path = bound && IsWritableCatalog(boundPath)
                    ? boundPath : Path.ChangeExtension(gamePath, ".Catalog.asset");
                if (!IsWritableCatalog(path))
                    throw new InvalidOperationException("Choose a catalog location under Assets outside Editor and StreamingAssets.");

                var existing = AssetDatabase.LoadMainAssetAtPath(path);
                if (bound && path == boundPath && existing != bound)
                    throw new InvalidOperationException($"The Bootstrap catalog must be a standalone asset at {path}.");
                if (existing && (existing is not GameCatalog current || current.GameId != game.GameId))
                    throw new InvalidOperationException($"A different asset already occupies {path}.");

                if (existing is GameCatalog catalog)
                {
                    if (!SameSnapshot(snapshot, catalog))
                    {
                        EditorUtility.CopySerialized(snapshot, catalog);
                        EditorUtility.SetDirty(catalog);
                    }
                    AssetDatabase.SaveAssetIfDirty(catalog);
                }
                else
                {
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new InvalidOperationException($"A file or folder already occupies {path}.");
                    AssetDatabase.CreateAsset(snapshot, path);
                    catalog = snapshot;
                }

                if (!string.Equals(AssetDatabase.GetAssetPath(catalog), path, StringComparison.Ordinal) ||
                    EditorUtility.IsDirty(catalog))
                    throw new InvalidOperationException($"Unity could not save the Game Catalog at {path}.");

                if (bound != catalog)
                    BindBootstrap(game.BootstrapScene, catalog);

                report.Add(new AdventureDiagnostic("CATALOG_GENERATED", AdventureSeverity.Info,
                    $"Game Catalog {catalog.Fingerprint}", game.GameId, "Catalog", null, path));
            }
            catch (Exception error)
            {
                report.Error("CATALOG_WRITE_FAILED", "Catalog", null, gamePath, error.Message);
            }
            finally
            {
                if (!EditorUtility.IsPersistent(snapshot))
                    Object.DestroyImmediate(snapshot);
            }
            return report;
        }

        internal static ValidationReport Verify(GameConfig game, IReadOnlyList<string> buildScenes, out string fingerprint)
        {
            fingerprint = null;
            var report = Compile(game, buildScenes, out var snapshot, out var catalog);
            if (report.HasErrors)
                return report;

            try
            {
                string bootstrapPath = AssetDatabase.GetAssetPath(game.BootstrapScene);
                if (!catalog)
                    report.Error("CATALOG_MISSING", "Catalog", null, bootstrapPath,
                        "Generate the Game Catalog to assign it to Bootstrap.");
                else if (!IsRuntimeAssetPath(AssetDatabase.GetAssetPath(catalog)) || !SameSnapshot(snapshot, catalog))
                    report.Error("CATALOG_STALE", "Catalog", null, AssetDatabase.GetAssetPath(catalog),
                        "Regenerate the Game Catalog for the current game, schema and source.");
                else if (EditorUtility.IsDirty(catalog))
                    report.Error("CATALOG_DIRTY", "Catalog", null, AssetDatabase.GetAssetPath(catalog),
                        "Generate the Game Catalog to save the verified snapshot.");
                else
                    fingerprint = catalog.Fingerprint;
            }
            finally
            {
                Object.DestroyImmediate(snapshot);
            }
            return report;
        }

        private static ValidationReport Compile(GameConfig game, IReadOnlyList<string> buildScenes,
            out GameCatalog snapshot, out GameCatalog bound)
        {
            snapshot = null;
            bound = null;
            if (!SceneAssetCommands.CanEdit)
            {
                var blocked = new ValidationReport(game ? game.GameId : default);
                blocked.Error("EDIT_MODE_REQUIRED", "Game", null, AssetDatabase.GetAssetPath(game),
                    "Work in Edit Mode outside Prefab Mode.");
                return blocked;
            }

            GameCatalog bootstrapCatalog = null;
            string pressBinding = null;
            int gameplayLayers = 0;
            var sceneSources = new SortedDictionary<string, string>(StringComparer.Ordinal);
            ObjectStateDefinition[] objects = null;
            ObjectRuleSet[] rules = null;
            var report = GameValidator.Validate(game, buildScenes, bootstrap =>
            {
                bootstrapCatalog = bootstrap.Catalog;
                using var serialized = new SerializedObject(bootstrap);
                pressBinding = serialized.FindProperty("gameplayPressBinding").stringValue;
                gameplayLayers = serialized.FindProperty("gameplayLayers").intValue;
            }, entry =>
            {
                var root = entry.GameplayRoot;
                if (!root)
                    return;
                var records = root.GetComponentsInChildren<MonoBehaviour>(true)
                    .Where(component => component is AdventureObjectIdentity or ObjectBinding or ObjectStateBinding)
                    .Select(component => ObjectIdentityValidator.Locate(entry.gameObject.scene.path, component.transform)
                        + "\n" + EditorJsonUtility.ToJson(component))
                    .OrderBy(record => record, StringComparer.Ordinal);
                sceneSources.Add(entry.SceneId.ToString(), JsonUtility.ToJson(new SceneSource { records = records.ToArray() }));
            }, (definitions, ruleSets) =>
            {
                objects = definitions.OrderBy(item => item.ObjectId, StringComparer.Ordinal).ToArray();
                rules = ruleSets.Distinct().OrderBy(rule => rule.RuleSetId, StringComparer.Ordinal)
                    .ThenBy(rule => AssetKey(rule), StringComparer.Ordinal).ToArray();
            }, requireSavedScenes: true);

            if (report.HasErrors)
                return report;

            string gamePath = AssetDatabase.GetAssetPath(game);
            try
            {
                var state = game.ContentConfig.StateDefinitions;
                var audio = game.ContentConfig.Audio;
                var migrations = game.MigrationRefs.OrderBy(item => item.FromVersion).ThenBy(item => item.ToVersion)
                    .ThenBy(item => AssetKey(item.Migration), StringComparer.Ordinal).ToArray();
                foreach (var source in new Object[] { game, game.ContentConfig, state, audio }.Concat(rules)
                    .Concat(migrations.Select(item => item.Migration)).Where(item => item))
                {
                    if (EditorUtility.IsDirty(source))
                        report.Error("SOURCE_ASSET_DIRTY", "Game", null, AssetDatabase.GetAssetPath(source),
                            "Save this source asset before continuing.");
                }
                foreach (var source in new Object[] { state, audio }.Concat(rules)
                    .Concat(migrations.Select(item => item.Migration)).Where(item => item))
                    CheckRuntimeReferences(source, report);
                var migrationSteps = ResolveMigrations(game, migrations, report, gamePath);
                if (report.HasErrors)
                    return report;

                var registrations = game.Scenes.OrderBy(scene => scene.SceneId.ToString(), StringComparer.Ordinal).ToArray();
                var scenes = registrations.Select(scene =>
                    new GameCatalog.SceneLocation(scene.SceneId, AssetDatabase.GUIDToAssetPath(scene.UnityGuid))).ToArray();

                // A length-prefixed stream keeps the digest independent of machine locale and record delimiters.
                using var buffer = new MemoryStream();
                using var writer = new BinaryWriter(buffer, Encoding.UTF8);
                writer.Write(GameCatalog.CurrentSchema);
                writer.Write(game.GameId.ToString());
                writer.Write(game.ContentVersion);
                writer.Write(game.DisplayName ?? "");
                writer.Write(game.EntrySceneId.ToString());
                writer.Write(AssetKey(game.BootstrapScene));
                writer.Write(AssetDatabase.GetAssetPath(game.BootstrapScene));
                writer.Write(pressBinding ?? "");
                writer.Write(gameplayLayers);
                writer.Write(AssetKey(game.ContentConfig));
                writer.Write(migrations.Length);
                if (migrations.Length > 0)
                    writer.Write("runtime-migrations-v1");
                foreach (var migration in migrations)
                {
                    writer.Write(migration.FromVersion);
                    writer.Write(migration.ToVersion);
                    WriteSource(writer, migration.Migration);
                }
                writer.Write(scenes.Length);
                for (int index = 0; index < scenes.Length; index++)
                {
                    var scene = scenes[index];
                    writer.Write(scene.SceneId.ToString());
                    writer.Write(scene.Path);
                    writer.Write(registrations[index].UnityGuid);
                    writer.Write(registrations[index].DisplayName ?? "");
                    writer.Write(sceneSources[scene.SceneId.ToString()]);
                }
                WriteSource(writer, state);
                writer.Write(rules.Length);
                foreach (var rule in rules)
                    WriteSource(writer, rule);
                if (audio)
                    WriteSource(writer, audio);

                using var hash = SHA256.Create();
                string fingerprint = BitConverter.ToString(hash.ComputeHash(buffer.ToArray())).Replace("-", "").ToLowerInvariant();
                var definitions = new GameCatalog.RuntimeDefinitions(state,
                    objects.Select(item => new GameCatalog.ObjectStateRecord(item)).ToArray(), rules);
                snapshot = ScriptableObject.CreateInstance<GameCatalog>();
                snapshot.SetSnapshot(game.GameId, game.ContentVersion, fingerprint, game.EntrySceneId, scenes, definitions, audio, migrationSteps);
                bound = bootstrapCatalog;
            }
            catch (Exception error)
            {
                report.Error("CATALOG_COMPILE_FAILED", "Game", null, gamePath, error.Message);
            }
            return report;
        }

        private static ContentMigrationStep[] ResolveMigrations(GameConfig game, ContentMigrationReference[] references,
            ValidationReport report, string gamePath)
        {
            if (game.ContentVersion < 1)
                report.Error("CONTENT_VERSION_INVALID", "GameConfig", null, gamePath, "Use a positive content version.");

            var steps = new Dictionary<int, ContentMigrationStep>();
            foreach (var reference in references)
            {
                if (reference.FromVersion < 1 || reference.ToVersion <= reference.FromVersion ||
                    reference.ToVersion > game.ContentVersion || steps.ContainsKey(reference.FromVersion) ||
                    reference.Migration is not ContentMigration migration || !migration || !migration.IsValid())
                {
                    report.Error("CONTENT_MIGRATION_INVALID", "GameConfig", null, gamePath,
                        $"Assign a valid, unique migration for {reference.FromVersion} to {reference.ToVersion}.");
                    continue;
                }
                steps.Add(reference.FromVersion, new ContentMigrationStep(reference.FromVersion, reference.ToVersion, migration));
            }

            foreach (var step in steps.Values)
                if (step.ToVersion != game.ContentVersion && !steps.ContainsKey(step.ToVersion))
                    report.Error("CONTENT_MIGRATION_GAP", "GameConfig", null, gamePath,
                        $"Migration from {step.FromVersion} stops at {step.ToVersion} before the current version.");
            return steps.Values.OrderBy(step => step.FromVersion).ToArray();
        }

        [Serializable]
        private sealed class SceneSource
        {
            public string[] records;
        }

        private static string AssetKey(Object asset) =>
            asset && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id)
                ? $"{guid}:{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}" : "";

        private static void WriteSource(BinaryWriter writer, Object asset)
        {
            writer.Write(AssetKey(asset));
            writer.Write(asset ? EditorJsonUtility.ToJson(asset) : "");
        }

        private static void CheckRuntimeReferences(Object asset, ValidationReport report)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (!IsRuntimeAssetPath(path))
                report.Error("CATALOG_RUNTIME_REFERENCE", "Catalog", null, path,
                    "Use a saved runtime asset for this definition.");

            using var serialized = new SerializedObject(asset);
            using var property = serialized.GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference || property.propertyPath == "m_Script")
                    continue;

                var reference = property.objectReferenceValue;
                // Audio validation already reports missing clips with the cue's required/optional severity.
                if (!reference && asset is AudioLibrary && property.propertyPath.EndsWith(".clip", StringComparison.Ordinal))
                    continue;
                bool invalid = reference
                    ? !EditorUtility.IsPersistent(reference) || !IsRuntimeAssetPath(AssetDatabase.GetAssetPath(reference))
                    : property.objectReferenceInstanceIDValue != 0;
                if (invalid)
                    report.Error("CATALOG_RUNTIME_REFERENCE", "Catalog", null, path,
                        $"Assign a valid runtime asset to {property.propertyPath}.");
            }
        }

        private static bool IsWritableCatalog(string path) =>
            IsRuntimeAssetPath(path) && path.StartsWith("Assets/", StringComparison.Ordinal);

        private static bool IsRuntimeAssetPath(string path) =>
            !string.IsNullOrEmpty(path) &&
            !path.Split('/').Any(segment => segment.Equals("Editor", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase));

        private static bool SameSnapshot(GameCatalog snapshot, GameCatalog current)
        {
            snapshot.name = current.name;
            return string.Equals(EditorJsonUtility.ToJson(snapshot), EditorJsonUtility.ToJson(current), StringComparison.Ordinal);
        }

        private static void BindBootstrap(SceneAsset asset, GameCatalog catalog)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            var scene = SceneManager.GetSceneByPath(path);
            bool opened = !SceneCatalog.IsLoadedScene(scene);
            Scene active = SceneManager.GetActiveScene();
            if (opened)
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);

            try
            {
                var bootstrap = GameValidator.ActiveBootstraps(scene).Single();
                using var serialized = new SerializedObject(bootstrap);
                var reference = serialized.FindProperty("catalog");
                var previous = reference.objectReferenceValue;
                reference.objectReferenceValue = catalog;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                try
                {
                    if (!EditorSceneManager.SaveScene(scene))
                        throw new InvalidOperationException($"Could not save the Bootstrap reference in {path}.");
                }
                catch
                {
                    serialized.Update();
                    reference.objectReferenceValue = previous;
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    throw;
                }
            }
            finally
            {
                if (active.IsValid() && active.isLoaded)
                    SceneManager.SetActiveScene(active);
                if (opened)
                    EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
