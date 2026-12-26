using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class GameValidator
    {
        internal static ValidationReport ValidateBuild(GameConfig game, BuildProfile profile)
        {
            return Validate(game, EffectiveScenes(profile));
        }

        internal static string[] EffectiveScenes(BuildProfile profile) =>
            (profile ? profile.GetScenesForBuild() : EditorBuildSettings.globalScenes)
                .Where(scene => scene.enabled).Select(scene => scene.path).ToArray();

        internal static IEnumerable<AdventureBootstrap> ActiveBootstraps(Scene scene) =>
            scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AdventureBootstrap>(true))
                .Where(component => component.enabled && component.gameObject.activeInHierarchy);

        // A null scene list means Editor preview. A supplied list is the effective list for this build.
        internal static ValidationReport Validate(GameConfig game, IReadOnlyList<string> buildScenes = null,
            Action<AdventureBootstrap> collectBootstrap = null,
            Action<AdventureSceneEntry> collectScene = null,
            Action<IEnumerable<ObjectStateDefinition>, IEnumerable<ObjectRuleSet>, ContentMigrationStep[]> collectDefinitions = null,
            bool requireSavedScenes = false)
        {
            var report = new ValidationReport(game ? game.GameId : default);
            if (!game)
            {
                report.Error("GAME_CONFIG_MISSING", "Game", null, null, "Select a Game Config.");
                return report;
            }

            requireSavedScenes |= buildScenes != null;
            string gamePath = AssetDatabase.GetAssetPath(game);
            string bootstrap = AssetDatabase.GetAssetPath(game.BootstrapScene);
            if (!game.GameId.IsValid || game.ContentVersion <= 0)
                report.Error("GAME_CONFIG_INVALID", "Game", game.GameId.ToString(), gamePath,
                    "The Game Config needs a valid ID and positive content version.");

            if (string.IsNullOrEmpty(bootstrap))
                report.Error("BOOTSTRAP_MISSING", "Game", null, gamePath, "Assign the Bootstrap scene.");
            else
            {
                if (requireSavedScenes && SceneManager.GetSceneByPath(bootstrap).isDirty)
                    report.Error("SCENE_DIRTY", "Scene", null, bootstrap, "Save the Bootstrap scene before continuing.");
                Inspect(bootstrap, requireSavedScenes, report, scene =>
                {
                    var bootstraps = ActiveBootstraps(scene).ToArray();
                    if (bootstraps.Length != 1)
                        report.Error("BOOTSTRAP_INVALID", "Scene", null, bootstrap,
                            "The Bootstrap scene needs exactly one active Adventure Bootstrap.");
                    else
                        collectBootstrap?.Invoke(bootstraps[0]);
                });
            }

            if (buildScenes != null && (buildScenes.Count == 0 || !SamePath(bootstrap, buildScenes[0])))
                report.Error("BOOTSTRAP_BUILD_ORDER", "Game", null, gamePath, "Place Bootstrap first in the effective scene list.");

            var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (buildScenes != null)
            {
                foreach (string path in buildScenes)
                {
                    if (string.IsNullOrWhiteSpace(path) || !AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                        report.Error("BUILD_SCENE_INVALID", "Scene", null, path ?? gamePath,
                            "Use the full asset path of a saved scene in the effective scene list.");
                    else if (!included.Add(path))
                        report.Error("BUILD_SCENE_DUPLICATE", "Scene", null, path,
                            "Include each scene only once in the effective scene list.");
                }
            }

            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var scenes = new HashSet<SceneId>();
            var objectIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var destinations = new Dictionary<SceneId, Dictionary<string, string>>();
            var animationCues = new Dictionary<SceneId, Dictionary<string, HashSet<string>>>();
            var objects = new Dictionary<string, ObjectStateDefinition>(StringComparer.OrdinalIgnoreCase);
            var rules = new List<(ObjectRuleSet Set, string Owner, SceneId Scene, string Locator)>();
            foreach (var entry in game.Scenes)
            {
                if (entry == null)
                {
                    report.Error("SCENE_REGISTRATION_INVALID", "Scene", null, gamePath, "Remove the empty scene registration.");
                    continue;
                }

                string path = AssetDatabase.GUIDToAssetPath(entry.UnityGuid);
                string id = entry.SceneId.ToString();
                if (!entry.SceneId.IsValid || !scenes.Add(entry.SceneId))
                    report.Error("SCENE_ID_INVALID", "Scene", id, gamePath, "Each registered scene needs a unique valid Scene ID.");
                if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                {
                    report.Error("SCENE_DESTINATION_MISSING", "Scene", id, gamePath, "Relink the missing registered scene.");
                    continue;
                }
                if (!paths.Add(path) || SamePath(path, bootstrap))
                {
                    report.Error("SCENE_REGISTRATION_INVALID", "Scene", id, gamePath, "Register each gameplay scene once.");
                    continue;
                }

                var loaded = SceneManager.GetSceneByPath(path);
                if (buildScenes != null && !included.Contains(path))
                    report.Error("SCENE_PROFILE_EXCLUDED", "Scene", id, path, "Enable this scene in the effective build scene list.");

                if (requireSavedScenes && loaded.IsValid() && loaded.isDirty)
                    report.Error("SCENE_DIRTY", "Scene", id, path, "Save the scene before continuing.");

                var cues = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                animationCues.TryAdd(entry.SceneId, cues);
                Inspect(path, requireSavedScenes, report, scene => ScanGameplay(scene, entry.SceneId, report, objectIds, objects, rules, cues, metadata =>
                {
                    destinations[entry.SceneId] = SavedSceneScanner.Points(metadata, error =>
                        report.Error("SCENE_POINT_INVALID", "Scene", id, path, error));
                    collectScene?.Invoke(metadata);
                }));
            }

            foreach (string path in included)
            {
                if (!paths.Contains(path) && !SamePath(path, bootstrap) && SceneManager.GetSceneByPath(path).isDirty)
                    report.Error("SCENE_DIRTY", "Scene", null, path, "Save the scene before building.");
            }

            if (!game.EntrySceneId.IsValid || !scenes.Contains(game.EntrySceneId))
                report.Error("ENTRY_SCENE_INVALID", "Game", game.EntrySceneId.ToString(), gamePath,
                    "Assign the entry to a registered gameplay scene.");

            foreach (var diagnostic in ObjectIdentityValidator.Validate(game, useSavedScenes: requireSavedScenes))
                report.Add(diagnostic);

            StateCatalog catalog;
            var config = game.ContentConfig;
            var definitions = config ? config.StateDefinitions : null;
            if (!config)
                report.Error("CONTENT_CONFIG_MISSING", "Game", null, gamePath, "Assign the Content Config.");
            string contentPath = definitions ? AssetDatabase.GetAssetPath(definitions) :
                config ? AssetDatabase.GetAssetPath(config) : gamePath;

            try
            {
                catalog = definitions ? definitions.CreateCatalog(objects.Values, scenes) :
                    new StateCatalog(Array.Empty<ItemDefinition>(), Array.Empty<StateDefinition>(), objects.Values, scenes);
            }
            catch (ArgumentException error)
            {
                report.Error("STATE_CATALOG_INVALID", "State", null, contentPath, error.Message);
                return report;
            }

            var dialogues = new DialogueValidator(config, catalog, objectIds, report);
            var migrations = SaveCompatibilityValidator.Check(game, catalog, report, dialogues.Definitions);
            var audioCues = AudioValidation.Check(config ? config.Audio : null, scenes, report);
            foreach (var rule in rules)
                RuleReferenceValidator.Validate(rule.Set, rule.Owner, rule.Scene, rule.Locator, catalog, objectIds, animationCues[rule.Scene], audioCues, report, dialogues, destinations);
            if (!report.HasErrors)
                collectDefinitions?.Invoke(objects.Values, rules.Select(rule => rule.Set), migrations);
            return report;
        }

        private static void ScanGameplay(Scene scene, SceneId id, ValidationReport report,
            HashSet<string> objectIds,
            Dictionary<string, ObjectStateDefinition> objects,
            List<(ObjectRuleSet Set, string Owner, SceneId Scene, string Locator)> rules,
            Dictionary<string, HashSet<string>> animationCues, Action<AdventureSceneEntry> collectScene)
        {
            var entries = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();
            if (entries.Length != 1 || entries[0].SceneId != id)
            {
                report.Error("SCENE_ENTRY_INVALID", "Scene", id.ToString(), scene.path,
                    "Use one Adventure Scene Entry with the registered Scene ID.");
                return;
            }

            var entry = entries[0];
            var root = entry.GameplayRoot;
            if (root && root.activeSelf)
                report.Error("SCENE_ROOT_ACTIVE", "Scene", id.ToString(), ObjectIdentityValidator.Locate(scene.path, root.transform),
                    "Save the gameplay root inactive for additive staging.");

            bool hasRegistry = SceneObjectRegistry.TryCreate(entry, out _, out var error);
            if (!hasRegistry)
            {
                if (error.Code is not ("OBJECT_ID_DUPLICATE" or "OBJECT_ID_INVALID"))
                    report.Error(error.Code, error.SubjectKind, error.SubjectId, scene.path, error.Message);
                if (error.Code == "OBJECT_REGISTRY_INVALID_ROOT")
                    return;
            }
            if (!root.activeSelf)
            {
                try { AdventureSceneContent.GetStagedCamera(entry); }
                catch (InvalidOperationException exception)
                {
                    report.Error("SCENE_STAGING_INVALID", "Scene", id.ToString(),
                        ObjectIdentityValidator.Locate(scene.path, root.transform), exception.Message,
                        "Check the gameplay root hierarchy, camera, listener and Scene Entry bindings.");
                }
            }

            collectScene?.Invoke(entry);
            foreach (var animation in root.GetComponentsInChildren<AnimationBinding>(true))
                if (!animation.TryGetComponent<AdventureObjectIdentity>(out _))
                    report.Error("ANIMATION_TARGET_INVALID", "Object", null,
                        ObjectIdentityValidator.Locate(scene.path, animation.transform),
                        "Register the owning Object before using this binding.");

            var visuals = root.GetComponentsInChildren<ObjectStateBinding>(true);
            foreach (var identity in root.GetComponentsInChildren<AdventureObjectIdentity>(true))
            {
                string locator = ObjectIdentityValidator.Locate(scene.path, identity.transform);
                if (!ObjectAuthoring.IsValidId(identity.InstanceId))
                    continue;
                objectIds.Add(identity.InstanceId);
                var visual = visuals.FirstOrDefault(binding => string.Equals(binding.TargetId, identity.InstanceId,
                    StringComparison.OrdinalIgnoreCase));
                ObjectStateDefinition definition = null;
                if (visual || identity.AuthoredDefaults.State.IsValid)
                    try
                    {
                        definition = ObjectStateDefinition.FromBinding(identity, visual);
                        objects.TryAdd(identity.InstanceId, definition);
                    }
                    catch (ArgumentException exception)
                    {
                        report.Error("OBJECT_STATE_INVALID", "Object", identity.InstanceId, locator, exception.Message);
                    }

                if (identity.TryGetComponent<AnimationBinding>(out var animation))
                {
                    AnimationBindingValidation.Check(animation, definition, (code, severity, message) =>
                        report.Add(new AdventureDiagnostic(code, severity, message, report.GameId,
                            "Object", identity.InstanceId, locator, "Open the Object's Animation Binding and inspect its Animator.")));
                    animationCues.TryAdd(identity.InstanceId, new HashSet<string>(
                        animation.CueMap.Select(cue => cue.Key), StringComparer.Ordinal));
                }
            }

            foreach (var binding in root.GetComponentsInChildren<ObjectBinding>(true))
            {
                if (binding.RuleSet)
                    rules.Add((binding.RuleSet, binding.TargetId, id, ObjectIdentityValidator.Locate(scene.path, binding.transform)));
            }
        }

        private static void Inspect(string path, bool requireSavedScene, ValidationReport report, Action<Scene> inspect)
        {
            try
            {
                SavedSceneScanner.Inspect(path, requireSavedScene, inspect);
            }
            catch (Exception error)
            {
                report.Error("SCENE_SCAN_FAILED", "Scene", null, path, error.Message, "Open the scene asset to check its contents.");
            }
        }

        private static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
    }
}
