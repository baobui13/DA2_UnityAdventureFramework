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
                {
                    string bootstrapPath = AssetDatabase.GetAssetPath(game.BootstrapScene);
                    try
                    {
                        BindBootstrap(bootstrapPath, catalog);
                    }
                    catch (Exception error)
                    {
                        report.Error("BOOTSTRAP_CATALOG_WRITE_FAILED", "Scene", null, bootstrapPath, error.Message,
                            "Check the Bootstrap reference and save the scene, then generate the Game Catalog again.");
                        return report;
                    }

                    report = Verify(game, null, out _);
                    if (report.HasErrors)
                        return report;
                }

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

            if (game && EditorUtility.IsDirty(game))
            {
                var blocked = new ValidationReport(game.GameId);
                blocked.Error("SOURCE_ASSET_DIRTY", "Game", null, AssetDatabase.GetAssetPath(game),
                    "Save the Game Config before continuing.");
                return blocked;
            }

            GameCatalog bootstrapCatalog = null;
            string pressBinding = null;
            int gameplayLayers = 0;
            var sceneSources = new Dictionary<SceneId, byte[]>();
            ContentMigrationStep[] migrationSteps = null;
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
                if (entry.GameplayRoot && !sceneSources.ContainsKey(entry.SceneId))
                    sceneSources.Add(entry.SceneId, GameplaySceneSource.Capture(entry));
            }, (definitions, ruleSets, validatedMigrations) =>
            {
                migrationSteps = validatedMigrations;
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
                var dialogues = game.ContentConfig.Dialogues.OrderBy(item => item.DialogueId, StringComparer.Ordinal).ToArray();
                foreach (var source in new Object[] { game.ContentConfig, state, audio }.Concat(rules).Concat(dialogues)
                    .Concat(migrationSteps.Select(item => item.Migration)).Where(item => item))
                {
                    if (EditorUtility.IsDirty(source))
                        report.Error("SOURCE_ASSET_DIRTY", "Game", null, AssetDatabase.GetAssetPath(source),
                            "Save this source asset before continuing.");
                }
                foreach (var source in new Object[] { state, audio }.Concat(rules).Concat(dialogues)
                    .Concat(migrationSteps.Select(item => item.Migration)).Where(item => item))
                    CheckRuntimeReferences(source, report);
                if (report.HasErrors)
                    return report;

                var registrations = game.Scenes.OrderBy(scene => scene.SceneId.ToString(), StringComparer.Ordinal).ToArray();
                var scenes = registrations.Select(scene =>
                    new GameCatalog.SceneLocation(scene.SceneId, AssetDatabase.GUIDToAssetPath(scene.UnityGuid))).ToArray();

                // A length-prefixed stream keeps the digest independent of machine locale and record delimiters.
                using var buffer = new MemoryStream();
                using var writer = new BinaryWriter(buffer, Encoding.UTF8);
                writer.Write(GameCatalog.CurrentSchema);
                writer.Write("gameplay-scene-v2");
                writer.Write(game.GameId.ToString());
                writer.Write(game.ContentVersion);
                writer.Write(game.DisplayName ?? "");
                writer.Write(game.EntrySceneId.ToString());
                writer.Write(AssetKey(game.BootstrapScene));
                writer.Write(AssetDatabase.GetAssetPath(game.BootstrapScene));
                writer.Write(pressBinding ?? "");
                writer.Write(gameplayLayers);
                writer.Write(AssetKey(game.ContentConfig));
                writer.Write(migrationSteps.Length);
                foreach (var migration in migrationSteps)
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
                    var source = sceneSources[scene.SceneId];
                    writer.Write(source.Length);
                    writer.Write(source);
                }
                WriteSource(writer, state);
                writer.Write(rules.Length);
                foreach (var rule in rules)
                    WriteSource(writer, rule);
                if (audio)
                    WriteSource(writer, audio);

                if (dialogues.Length > 0)
                {
                    writer.Write(dialogues.Length);
                    foreach (var definition in dialogues)
                        WriteSource(writer, definition);
                }

                using var hash = SHA256.Create();
                string fingerprint = BitConverter.ToString(hash.ComputeHash(buffer.ToArray())).Replace("-", "").ToLowerInvariant();
                var definitions = new GameCatalog.RuntimeDefinitions(state,
                    objects.Select(item => new GameCatalog.ObjectStateRecord(item)).ToArray(), rules);
                snapshot = ScriptableObject.CreateInstance<GameCatalog>();
                snapshot.SetSnapshot(game.GameId, game.ContentVersion, fingerprint, game.EntrySceneId, scenes, definitions, audio, migrationSteps, dialogues);
                bound = bootstrapCatalog;
            }
            catch (Exception error)
            {
                report.Error("CATALOG_COMPILE_FAILED", "Game", null, gamePath, error.Message);
            }
            return report;
        }

        internal static string AssetKey(Object asset) =>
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

        internal static bool IsRuntimeAssetPath(string path) =>
            !string.IsNullOrEmpty(path) &&
            !path.Split('/').Any(segment => segment.Equals("Editor", StringComparison.OrdinalIgnoreCase) ||
                segment.Equals("StreamingAssets", StringComparison.OrdinalIgnoreCase));

        private static bool SameSnapshot(GameCatalog snapshot, GameCatalog current)
        {
            snapshot.name = current.name;
            return string.Equals(EditorJsonUtility.ToJson(snapshot), EditorJsonUtility.ToJson(current), StringComparison.Ordinal);
        }

        private static void BindBootstrap(string path, GameCatalog catalog)
        {
            var scene = SceneManager.GetSceneByPath(path);
            bool opened = !SceneCatalog.IsLoadedScene(scene);
            bool preserveUnsavedChanges = false;
            Scene active = SceneManager.GetActiveScene();
            var selection = Selection.objects;
            try
            {
                if (opened)
                    scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                if (scene.isDirty)
                {
                    preserveUnsavedChanges = true;
                    throw new InvalidOperationException("Bootstrap has unsaved changes. Save the scene before assigning the catalog.");
                }

                var bootstrap = GameValidator.ActiveBootstraps(scene).Single();
                using var serialized = new SerializedObject(bootstrap);
                var reference = serialized.FindProperty("catalog");
                var previous = reference.objectReferenceValue;
                reference.objectReferenceValue = catalog;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                try
                {
                    if (!EditorSceneManager.SaveScene(scene))
                        throw new InvalidOperationException("Unity could not save the Bootstrap scene.");
                }
                catch
                {
                    preserveUnsavedChanges = scene.IsValid() && scene.isDirty;
                    if (bootstrap && bootstrap.Catalog == catalog)
                    {
                        serialized.Update();
                        reference.objectReferenceValue = previous;
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                    }
                    throw;
                }

                preserveUnsavedChanges = scene.isDirty;
                if (preserveUnsavedChanges || !bootstrap || bootstrap.Catalog != catalog)
                    throw new InvalidOperationException("The Bootstrap reference changed during save or the scene still has unsaved changes.");
            }
            finally
            {
                try
                {
                    if (active.IsValid() && active.isLoaded && SceneManager.GetActiveScene() != active)
                        SceneManager.SetActiveScene(active);
                    if (opened && !preserveUnsavedChanges && SceneCatalog.IsLoadedScene(scene) &&
                        !EditorSceneManager.CloseScene(scene, true))
                        throw new InvalidOperationException("Unity could not close the Bootstrap scene after generation.");
                }
                finally
                {
                    Selection.objects = selection;
                }
            }
        }
    }
}
