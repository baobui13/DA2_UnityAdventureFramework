using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using DA2.AdventureFramework.Editor.Tests.Spikes;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class GameValidationTests
    {
        private string folder;
        private GameConfig game;
        private string[] paths;

        [SetUp]
        public void CreateFixture()
        {
            folder = "Assets/__DA2_Validation_" + Guid.NewGuid().ToString("N");
            paths = new[] { folder + "/Bootstrap.unity", folder + "/Kitchen.unity", folder + "/Garden.unity" };
            game = KitchenGardenFixture.Create(folder);
        }

        [TearDown]
        public void RemoveFixture()
        {
            foreach (string path in paths ?? Array.Empty<string>())
            {
                var scene = SceneManager.GetSceneByPath(path);
                if (scene.IsValid() && scene.isLoaded)
                    EditorSceneManager.CloseScene(scene, true);
            }

            AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void ValidatesEffectiveScenesAndReportsAnExcludedSceneWithOpenFix()
        {
            int previews = EditorSceneManager.previewSceneCount;
            AssertValid(GameValidator.Validate(game));
            AssertValid(GameValidator.Validate(game, paths));
            var report = GameValidator.Validate(game, paths.Take(2).ToArray());
            Assert.That(report.HasErrors, Is.True);
            var excluded = report.Diagnostics.Single(item => item.Code == "SCENE_PROFILE_EXCLUDED");
            Assert.That(excluded.SourceLocator, Is.EqualTo(paths[2]));
            Assert.That(ValidationReport.OpenFix(excluded), Is.True);
            Assert.That(AssetDatabase.GetAssetPath(Selection.activeObject), Is.EqualTo(paths[2]));
            Assert.That(GameValidator.Validate(game, new[] { paths[1], paths[0], paths[2] }).Diagnostics
                .Any(item => item.Code == "BOOTSTRAP_BUILD_ORDER"), Is.True);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
        }

        [Test]
        public void ValidatesTheRequestedProfileInsteadOfTheActiveOneAndFlagsDirtyScenes()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneLinux64)
                Assert.Ignore("Run with Linux Standalone active.");

            string previous = AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile());
            var global = EditorBuildSettings.globalScenes;
            try
            {
                EditorBuildSettings.globalScenes = paths.Select(path => new EditorBuildSettingsScene(path, true)).ToArray();
                var inherited = BuildContextSpikeTests.CreateLinuxProfile(folder, "InheritGlobal");
                var missingGarden = BuildContextSpikeTests.CreateLinuxProfile(folder, "MissingGarden");
                missingGarden.overrideGlobalScenes = true;
                missingGarden.scenes = paths.Take(2).Select(path => new EditorBuildSettingsScene(path, true)).ToArray();
                BuildProfile.SetActiveBuildProfile(missingGarden);
                AssertValid(GameValidator.ValidateBuild(game, inherited));
                Assert.That(GameValidator.ValidateBuild(game, missingGarden).Diagnostics.Single().Code,
                    Is.EqualTo("SCENE_PROFILE_EXCLUDED"));

                missingGarden.scenes = paths.Select(path => new EditorBuildSettingsScene(path, path != paths[2])).ToArray();
                Assert.That(GameValidator.ValidateBuild(game, missingGarden).Diagnostics.Single().Code,
                    Is.EqualTo("SCENE_PROFILE_EXCLUDED"));

                var scene = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
                var root = scene.GetRootGameObjects().Single(item => item.name == "Gameplay");
                root.SetActive(true);
                EditorSceneManager.MarkSceneDirty(scene);
                var dirty = GameValidator.ValidateBuild(game, inherited);
                Assert.That(dirty.Diagnostics.Select(item => item.Code), Does.Contain("SCENE_DIRTY"));
                Assert.That(dirty.Diagnostics.Select(item => item.Code), Does.Contain("SCENE_ROOT_ACTIVE"));
            }
            finally
            {
                BuildProfile.SetActiveBuildProfile(AssetDatabase.LoadAssetAtPath<BuildProfile>(previous));
                EditorBuildSettings.globalScenes = global;
            }
        }

        [Test]
        public void BuildValidationFlagsMissingGameplayListenerOnAClosedScene()
        {
            var scene = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
            var listener = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AudioListener>(true)).Single();
            listener.enabled = false;
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            EditorSceneManager.CloseScene(scene, true);

            var diagnostic = GameValidator.Validate(game, paths).Diagnostics.Single();
            Assert.That(diagnostic.Code, Is.EqualTo("SCENE_STAGING_INVALID"));
            Assert.That(diagnostic.Message, Does.Contain("AudioListener"));
            Assert.That(ValidationReport.OpenFix(diagnostic), Is.True);
            Assert.That(Selection.activeGameObject.name, Is.EqualTo("Gameplay"));
            Assert.That(Selection.activeGameObject.scene.path, Is.EqualTo(paths[2]));
        }

        [Test]
        public void TypedRuleReferencesAreValidatedAcrossClosedScenes()
        {
            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            using var data = new SerializedObject(door);
            var triggers = data.FindProperty("triggerBindings");
            var click = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules").GetArrayElementAtIndex(0)
                .FindPropertyRelative("actions");
            var use = triggers.GetArrayElementAtIndex(1).FindPropertyRelative("rules").GetArrayElementAtIndex(0)
                .FindPropertyRelative("actions");
            use.GetArrayElementAtIndex(0).FindPropertyRelative("args.operand").stringValue = "missing-item";
            click.GetArrayElementAtIndex(0).FindPropertyRelative("args.objectState.value").stringValue = "missing-state";
            click.GetArrayElementAtIndex(1).FindPropertyRelative("args.value.type").intValue = (int)StateValueType.Int32;
            click.GetArrayElementAtIndex(2).FindPropertyRelative("args.scene.value").stringValue = SceneId.New().ToString();
            data.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(door);

            var errors = GameValidator.Validate(game).Diagnostics.Where(item => item.Code == "RULE_BAD_REFERENCE").ToArray();
            Assert.That(errors, Has.Length.EqualTo(4));
            Assert.That(errors.All(item => item.SourceLocator == folder + "/BackDoor.asset"), Is.True);
            Assert.That(ValidationReport.OpenFix(errors[0]), Is.True);
            Assert.That(Selection.activeObject, Is.EqualTo(door));

            triggers.GetArrayElementAtIndex(1).FindPropertyRelative("rules").GetArrayElementAtIndex(0)
                .FindPropertyRelative("enabled").boolValue = false;
            data.ApplyModifiedPropertiesWithoutUndo();
            var report = GameValidator.Validate(game);
            Assert.That(report.Diagnostics.Count(item => item.Code == "RULE_BAD_REFERENCE" &&
                item.Severity == AdventureSeverity.Warning), Is.EqualTo(1));
            Assert.That(report.Diagnostics.Count(item => item.Code == "RULE_BAD_REFERENCE" &&
                item.Severity == AdventureSeverity.Error), Is.EqualTo(3));
        }

        [Test]
        public void ReportsEntryCatalogAndDuplicateObjectAndSelectsItsHierarchyLocator()
        {
            var scene = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var pickup = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AdventureObjectIdentity>(true))
                .Single(identity => identity.name == "BrassKey");
            var duplicate = GameObjectUtility.DuplicateGameObject(pickup.gameObject);
            duplicate.name = "Duplicate Key";
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            EditorSceneManager.CloseScene(scene, true);
            string instanceId = game.Scenes[0].SceneId.ToString();
            using (var data = new SerializedObject(game))
            {
                data.FindProperty("entrySceneId.value").stringValue = SceneId.New().ToString();
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var state = game.ContentConfig.StateDefinitions;
            using (var data = new SerializedObject(state))
            {
                data.FindProperty("items").GetArrayElementAtIndex(0).FindPropertyRelative("maxStack").intValue = 0;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var report = GameValidator.Validate(game);
            Assert.That(report.Diagnostics.Any(item => item.Code == "ENTRY_SCENE_INVALID" && item.SubjectId != instanceId), Is.True);
            Assert.That(report.Diagnostics.Any(item => item.Code == "STATE_CATALOG_INVALID"), Is.True);
            var diagnostic = report.Diagnostics.Single(item => item.Code == "OBJECT_ID_DUPLICATE" &&
                item.SourceLocator.Contains("Duplicate Key"));
            Assert.That(ValidationReport.OpenFix(diagnostic), Is.True);
            Assert.That(Selection.activeGameObject.name, Is.EqualTo("Duplicate Key"));
            Assert.That(Selection.activeGameObject.scene.path, Is.EqualTo(paths[1]));
        }

        private static void AssertValid(ValidationReport report) =>
            Assert.That(report.HasErrors, Is.False, string.Join("\n", report.Diagnostics.Select(item => $"{item.Code} {item.Message}")));
    }
}
