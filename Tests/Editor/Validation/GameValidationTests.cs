using System;
using System.Collections;
using System.Linq;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using DA2.AdventureFramework.Editor.Tests.Spikes;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed partial class GameValidationTests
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
        public void AddingAnimationBindingBeforeRegistrationLeavesTheObjectRegisterable()
        {
            var scene = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var root = scene.GetRootGameObjects().Single(item => item.name == "Gameplay");
            var target = new GameObject("Unregistered animation");
            SceneManager.MoveGameObjectToScene(target, scene);
            target.transform.SetParent(root.transform);
            var binding = target.AddComponent<AnimationBinding>();
            Assert.That(target.GetComponent<AdventureObjectIdentity>(), Is.Null);
            Assert.That(binding.TargetId, Is.Empty);

            var diagnostic = GameValidator.Validate(game).Diagnostics.Single(item => item.Code == "ANIMATION_TARGET_INVALID");
            Assert.That(diagnostic.Severity, Is.EqualTo(AdventureSeverity.Error));
            Assert.That(diagnostic.SourceLocator, Does.Contain("Unregistered animation"));

            var editor = (AnimationBindingInspector)UnityEditor.Editor.CreateEditor(binding);
            try { Assert.That(editor.CreateInspectorGUI(), Is.Not.Null); }
            finally { UnityEngine.Object.DestroyImmediate(editor); }

            var identity = ObjectAuthoring.Register(target, scene, game);
            Assert.That(ObjectAuthoring.IsValidId(identity.InstanceId), Is.True);
            Assert.That(binding.TargetId, Is.EqualTo(identity.InstanceId));
            Assert.That(GameValidator.Validate(game).Diagnostics.Select(item => item.Code),
                Does.Not.Contain("ANIMATION_TARGET_INVALID"));
        }

        [Test]
        public void AnimationInspectorPreviewRestoresPoseBeforeSavingAndWhenClosed()
        {
            var scene = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var root = scene.GetRootGameObjects().Single(item => item.name == "Gameplay");
            root.SetActive(true);
            var binding = root.GetComponentInChildren<AnimationBinding>();
            var clip = binding.Animator.runtimeAnimatorController.animationClips.Single(item => item.name == "OpenDoor");
            var renderer = binding.Animator.GetComponent<SpriteRenderer>();
            var original = renderer.color;
            var editor = (AnimationBindingInspector)UnityEditor.Editor.CreateEditor(binding);
            try
            {
                editor.CreateInspectorGUI();
                Assert.That(editor.BeginPreview(clip), Is.True);
                editor.Sample(clip.length);
                Assert.That(renderer.color.g, Is.GreaterThan(original.g));
                Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
                Assert.That(AnimationMode.InAnimationMode(), Is.False);
                Assert.That(renderer.color, Is.EqualTo(original));

                Assert.That(editor.BeginPreview(clip), Is.True);
                editor.Sample(clip.length);
                Assert.That(renderer.color.g, Is.GreaterThan(original.g));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(editor);
                Assert.That(AnimationMode.InAnimationMode(), Is.False);
                Assert.That(renderer.color, Is.EqualTo(original));
            }
        }

        [Test]
        public void ValidatesFullPathsOnTheSelectedLayerAndOptionalTriggerTypes()
        {
            var scene = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var binding = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AnimationBinding>(true)).Single();
            var controller = (AnimatorController)binding.Animator.runtimeAnimatorController;
            var original = controller.layers[0].stateMachine.states.Single(child => child.state.name == "OpenDoor").state;
            controller.AddLayer("Overlay");
            controller.layers[1].stateMachine.AddState("OpenDoor").motion = original.motion;
            controller.AddParameter("Open", AnimatorControllerParameterType.Bool);

            using var data = new SerializedObject(binding);
            var cue = data.FindProperty("cueMap").GetArrayElementAtIndex(0);
            cue.FindPropertyRelative("statePath").stringValue = "Overlay.OpenDoor";
            cue.FindPropertyRelative("trigger").stringValue = "Open";
            cue.FindPropertyRelative("optional").boolValue = true;
            data.ApplyModifiedPropertiesWithoutUndo();
            var warnings = GameValidator.Validate(game);
            Assert.That(warnings.HasErrors, Is.False);
            Assert.That(warnings.Diagnostics.Where(item => item.Severity == AdventureSeverity.Warning)
                .Select(item => item.Code), Is.EquivalentTo(new[] { "ANIMATION_CUE_STATE_INVALID", "ANIMATION_CUE_PARAMETER_INVALID" }));

            cue.FindPropertyRelative("statePath").stringValue = "Base Layer.OpenDoor";
            cue.FindPropertyRelative("optional").boolValue = false;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(GameValidator.Validate(game).Diagnostics.Single(item => item.Code == "ANIMATION_CUE_PARAMETER_INVALID")
                .Severity, Is.EqualTo(AdventureSeverity.Error));

            cue.FindPropertyRelative("trigger").stringValue = string.Empty;
            data.FindProperty("layer").stringValue = "Missing Layer";
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(GameValidator.Validate(game).Diagnostics.Select(item => item.Code), Does.Contain("ANIMATION_LAYER_INVALID"));

            data.FindProperty("layer").stringValue = "Base Layer";
            data.FindProperty("animator").objectReferenceValue = null;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(GameValidator.Validate(game).Diagnostics.Select(item => item.Code), Does.Contain("ANIMATION_ANIMATOR_INVALID"));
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
                Assert.That(dirty.Diagnostics.Select(item => item.Code), Does.Not.Contain("SCENE_ROOT_ACTIVE"));
                Assert.That(GameValidator.Validate(game).Diagnostics.Select(item => item.Code), Does.Contain("SCENE_ROOT_ACTIVE"));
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
        public void AudioClipValidationDistinguishesOptionalAndRequiredAndRebuildsCatalog()
        {
            var audio = game.ContentConfig.Audio;
            var report = GameCatalogCompiler.Generate(game);
            Assert.That(report.HasErrors, Is.False);
            var catalog = AssetDatabase.LoadAssetAtPath<GameCatalog>(folder + "/KitchenGarden.Catalog.asset");
            Assert.That(catalog.Audio, Is.EqualTo(audio));
            string previousFingerprint = catalog.Fingerprint;

            using var data = new SerializedObject(audio);
            var cue = data.FindProperty("cues").GetArrayElementAtIndex(1);
            cue.FindPropertyRelative("clip").objectReferenceValue = null;
            data.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(audio);
            var required = GameCatalogCompiler.Generate(game);
            Assert.That(required.HasErrors, Is.True);
            Assert.That(required.Diagnostics.Single(item => item.Code == "AUDIO_CLIP_MISSING").SubjectId,
                Is.EqualTo("doorUnlocked"));

            cue.FindPropertyRelative("optional").boolValue = true;
            data.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(audio);
            var optional = GameCatalogCompiler.Generate(game);
            Assert.That(optional.HasErrors, Is.False);
            var warning = optional.Diagnostics.Single(item => item.Code == "AUDIO_CLIP_MISSING");
            Assert.That(warning.Severity, Is.EqualTo(AdventureSeverity.Warning));
            Assert.That(warning.FixAction, Is.Not.Empty);
            Assert.That(ValidationReport.OpenFix(warning), Is.True);
            Assert.That(Selection.activeObject, Is.SameAs(audio));
            Assert.That(catalog.Fingerprint, Is.Not.EqualTo(previousFingerprint));
        }

        [Test]
        public void AudioValidationChecksProfilesAndRuleCueCategory()
        {
            var audio = game.ContentConfig.Audio;
            using (var data = new SerializedObject(audio))
            {
                data.FindProperty("profiles").GetArrayElementAtIndex(0).FindPropertyRelative("music").stringValue = "gardenAmbience";
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            using (var data = new SerializedObject(door))
            {
                var actions = data.FindProperty("triggerBindings").GetArrayElementAtIndex(1).FindPropertyRelative("rules")
                    .GetArrayElementAtIndex(0).FindPropertyRelative("actions");
                actions.GetArrayElementAtIndex(actions.arraySize - 1).FindPropertyRelative("args.operand").stringValue = "gardenMusic";
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var report = GameValidator.Validate(game);
            Assert.That(report.Diagnostics.Select(item => item.Code), Does.Contain("AUDIO_PROFILE_CUE"));
            Assert.That(report.Diagnostics.Single(item => item.Code == "RULE_BAD_REFERENCE").SourceLocator,
                Is.EqualTo(folder + "/BackDoor.asset"));
        }

        [UnityTest]
        public IEnumerator AudioInspectorPreviewStopsOnSelectionChangeAndClose()
        {
            Selection.activeObject = game.ContentConfig.Audio;
            yield return null;
            var editor = (AudioLibraryInspector)UnityEditor.Editor.CreateEditor(game.ContentConfig.Audio);
            var clip = game.ContentConfig.Audio.Cues[0].Clip;
            var playing = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil").GetMethod("IsPreviewClipPlaying");
            try
            {
                editor.StartPreview(clip);
                Assert.That(editor.OwnsPreview, Is.True);
                // AudioUtil runs asynchronously. Selection changes must stop even a just-queued preview.
                Selection.activeObject = game.ContentConfig;
                yield return null;
                Assert.That(editor.OwnsPreview, Is.False);
                Assert.That((bool)playing.Invoke(null, null), Is.False);
                editor.StartPreview(clip);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(editor);
            }
            Assert.That((bool)playing.Invoke(null, null), Is.False);
        }

        [Test, Explicit("Requires the pre-006 AdventurePuzzle assets in the consumer project.")]
        public void LegacyAdventurePuzzleUsesDefaultDestination()
        {
            const string folder = "Assets/AdventurePuzzle/";
            string path = folder + "Garden.unity";
            Assert.That(File.ReadAllText(path), Does.Not.Contain("points:"));
            Assert.That(File.ReadAllText(folder + "BackDoor.asset"), Does.Not.Contain("destinationPointId:"));
            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "BackDoor.asset");
            var load = door.TriggerBindings.SelectMany(t => t.Rules).SelectMany(r => r.Actions)
                .Single(a => a.Kind == ActionKind.LoadScene);
            Assert.That(load.Args.DestinationPointId, Is.Empty);
            SavedSceneScanner.Inspect(path, true, scene =>
            {
                var entry = scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
                Assert.That(entry.SceneId, Is.EqualTo(load.Args.Scene));
                Assert.That(entry.Points, Is.Empty);
                Assert.IsFalse(entry.PlayerRoot);
            });
        }

        [Test]
        public void DestinationPointsResolveClosedScenesAndInvalidateGeneratedCatalog()
        {
            var garden = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
            var entry = garden.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
            var anchor = ObjectFactory.CreateGameObject(garden, HideFlags.None, "West").transform;
            anchor.SetParent(entry.GameplayRoot.transform);
            using var data = new SerializedObject(entry);
            var point = SceneEntryInspector.AddPoint(data.FindProperty("points"));
            string id = point.FindPropertyRelative("id").stringValue;
            point.FindPropertyRelative("cameraAnchor").objectReferenceValue = anchor;
            data.ApplyModifiedProperties();
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            EditorSceneManager.CloseScene(garden, true);
            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            var rule = door.TriggerBindings[0].Rules[0];
            var action = rule.Actions[2];
            var port = new GameplayPort(door, rule.RuleId, action.ActionId, CanvasNodeKind.Scene);
            RuleAuthoring.Edit(door, "Choose West", triggers =>
                RuleAuthoring.PointField(port.Find(triggers)).stringValue = id);
            AssertValid(GameCatalogCompiler.Generate(game));
            using var config = new SerializedObject(game);
            config.FindProperty("scenes").MoveArrayElement(0, 1);
            config.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(game);
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
            string moved = folder + "/Courtyard.unity";
            Assert.That(AssetDatabase.MoveAsset(paths[2], moved), Is.Empty);
            paths[2] = moved;
            AssertValid(GameCatalogCompiler.Generate(game));
            garden = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
            entry = garden.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
            entry.Points[0].CameraAnchor.position += Vector3.right;
            EditorSceneManager.MarkSceneDirty(garden);
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Select(d => d.Code), Contains.Item("CATALOG_STALE"));
            using var changed = new SerializedObject(entry);
            changed.FindProperty("points").arraySize = 0;
            changed.ApplyModifiedProperties();
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            EditorSceneManager.CloseScene(garden, true);
            string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Invalid.x86_64");
            try
            {
                var build = AdventurePlayerBuild.Build(game, new BuildPlayerOptions
                    { target = BuildTarget.StandaloneLinux64, scenes = paths, locationPathName = output });
                Assert.That(build.Diagnostics.Any(d => d.Message.Contains("destinationPointId")), Is.True);
                Assert.IsFalse(File.Exists(output));
                Assert.That(File.ReadAllText(output + ".adventure-build.json"), Does.Contain("ValidationFailed"));
            }
            finally
            {
                if (Directory.Exists(Path.GetDirectoryName(output))) Directory.Delete(Path.GetDirectoryName(output), true);
            }
            foreach (var report in new[] { GameCatalogCompiler.Generate(game), GameCatalogCompiler.Verify(game, paths, out _),
                         GameValidator.Validate(game, paths) })
            {
                Assert.That(report.HasErrors, Is.True);
                Assert.That(report.Diagnostics.Any(d => d.Message.Contains(action.ActionId) &&
                    d.Message.Contains("destinationPointId") && d.Message.Contains(id)), Is.True);
            }
            RuleAuthoring.Edit(door, "Disable", triggers => triggers.GetArrayElementAtIndex(0)
                .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("enabled").boolValue = false);
            var disabled = GameValidator.Validate(game).Diagnostics.Single(d => d.Message.Contains("destinationPointId"));
            Assert.That(disabled.Severity, Is.EqualTo(AdventureSeverity.Warning));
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

        [Test]
        public void CatalogGenerationBindsBootstrapAndKeepsTheAssetIdentityAcrossRegeneration()
        {
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single().Code,
                Is.EqualTo("CATALOG_MISSING"));
            AssertValid(GameCatalogCompiler.Generate(game));

            string catalogPath = folder + "/KitchenGarden.Catalog.asset";
            string guid = AssetDatabase.AssetPathToGUID(catalogPath);
            var catalog = AssetDatabase.LoadAssetAtPath<GameCatalog>(catalogPath);
            Assert.That(catalog.GameId, Is.EqualTo(game.GameId));
            Assert.That(catalog.ContentVersion, Is.EqualTo(game.ContentVersion));
            Assert.That(catalog.ArtifactSchema, Is.EqualTo(1));
            Assert.That(catalog.Scenes.Select(scene => scene.Path), Is.EquivalentTo(paths.Skip(1)));
            Assert.That(catalog.Definitions.Items.Single().ItemId, Is.EqualTo("brassKey"));
            Assert.That(catalog.Definitions.Flags.Single().FlagId, Is.EqualTo("heardHint"));
            Assert.That(catalog.Definitions.ObjectStates, Has.Count.EqualTo(4));
            Assert.That(catalog.Definitions.Rules, Has.Count.EqualTo(3));

            // Verification must agree when authoring scenes are already open and the list order differs.
            EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            AssertValid(GameCatalogCompiler.Verify(game, new[] { paths[0], paths[2], paths[1] }, out string first));
            AssertValid(GameCatalogCompiler.Generate(game));
            Assert.That(catalog.Fingerprint, Is.EqualTo(first));

            var state = game.ContentConfig.StateDefinitions;
            using var data = new SerializedObject(state);
            var item = data.FindProperty("items").GetArrayElementAtIndex(0);
            item.FindPropertyRelative("displayName").stringValue = "New key label";
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(GameCatalogCompiler.Generate(game).Diagnostics.Single().Code, Is.EqualTo("SOURCE_ASSET_DIRTY"));
            Assert.That(catalog.Fingerprint, Is.EqualTo(first));
            AssetDatabase.SaveAssetIfDirty(state);
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single().Code, Is.EqualTo("CATALOG_STALE"));
            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out string second));
            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(AssetDatabase.AssetPathToGUID(catalogPath), Is.EqualTo(guid));
        }

        [Test]
        public void CatalogShipsContentMigrationReferencesAndRejectsVersionGaps()
        {
            var migration = ScriptableObject.CreateInstance<ContentMigration>();
            AssetDatabase.CreateAsset(migration, folder + "/Migration.asset");

            using var config = new SerializedObject(game);
            config.FindProperty("contentVersion").intValue = 3;
            var references = config.FindProperty("migrationRefs");
            references.arraySize = 1;
            var reference = references.GetArrayElementAtIndex(0);
            reference.FindPropertyRelative("fromVersion").intValue = 1;
            reference.FindPropertyRelative("toVersion").intValue = 2;
            reference.FindPropertyRelative("migration").objectReferenceValue = migration;
            config.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(game);
            Assert.That(GameCatalogCompiler.Generate(game).Diagnostics.Any(item => item.Code == "CONTENT_MIGRATION_GAP"), Is.True);

            reference.FindPropertyRelative("toVersion").intValue = 3;
            config.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(game);
            AssertValid(GameCatalogCompiler.Generate(game));

            var catalog = AssetDatabase.LoadAssetAtPath<GameCatalog>(folder + "/KitchenGarden.Catalog.asset");
            using var compiled = new SerializedObject(catalog);
            var shipped = compiled.FindProperty("migrations");
            Assert.That(shipped.arraySize, Is.EqualTo(1));
            Assert.That(shipped.GetArrayElementAtIndex(0).FindPropertyRelative("migration").objectReferenceValue,
                Is.SameAs(migration));
        }

        [Test]
        public void RegeneratesTheBoundCatalogAfterAssetRenamesAndSavesAnIdenticalDirtySnapshot()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            string original = folder + "/KitchenGarden.Catalog.asset";
            string moved = folder + "/Moved.Catalog.asset";
            string guid = AssetDatabase.AssetPathToGUID(original);
            Assert.That(AssetDatabase.MoveAsset(original, moved), Is.Empty);
            Assert.That(AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(game), "RenamedGame"), Is.Empty);

            var catalog = AssetDatabase.LoadAssetAtPath<GameCatalog>(moved);
            EditorUtility.SetDirty(catalog);
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single().Code, Is.EqualTo("CATALOG_DIRTY"));
            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
            Assert.That(AssetDatabase.AssetPathToGUID(moved), Is.EqualTo(guid));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(folder + "/RenamedGame.Catalog.asset"), Is.Null);
        }

        [Test]
        public void RefusesToRebindBootstrapToAnotherGame()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            var other = UnityEngine.Object.Instantiate(game);
            other.Initialize("Another Game");
            AssetDatabase.CreateAsset(other, folder + "/AnotherGame.asset");

            var conflict = GameCatalogCompiler.Generate(other).Diagnostics.Single();
            Assert.That(conflict.Code, Is.EqualTo("BOOTSTRAP_CATALOG_CONFLICT"));
            Assert.That(conflict.SourceLocator, Is.EqualTo(paths[0]));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(folder + "/AnotherGame.Catalog.asset"), Is.Null);
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
        }

        [Test]
        public void PlayerWrapperRejectsTheExplicitAndProfileListsBeforeCallingUnityBuild()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Rejected.x86_64");
            try
            {
                var explicitList = AdventurePlayerBuild.Build(game, new BuildPlayerOptions
                {
                    scenes = paths.Take(2).ToArray(),
                    target = BuildTarget.StandaloneLinux64,
                    locationPathName = output
                });
                Assert.That(explicitList.Diagnostics.Single().Code, Is.EqualTo("SCENE_PROFILE_EXCLUDED"));
                Assert.That(explicitList.Diagnostics.Single().SourceLocator, Is.EqualTo(paths[2]));
                Assert.That(File.Exists(output), Is.False);
                string json = File.ReadAllText(output + ".adventure-build.json");
                Assert.That(json, Does.Contain("ValidationFailed").And.Contain("\"severity\": \"Error\"")
                    .And.Contain($"\"locator\": \"{paths[2]}\""));

                var profile = BuildContextSpikeTests.CreateLinuxProfile(folder, "DisabledGarden");
                profile.overrideGlobalScenes = true;
                profile.scenes = paths.Select(path => new EditorBuildSettingsScene(path, path != paths[2])).ToArray();
                var selectedProfile = AdventurePlayerBuild.Build(game, profile, output);
                Assert.That(selectedProfile.Diagnostics.Single().Code, Is.EqualTo("SCENE_PROFILE_EXCLUDED"));
                Assert.That(selectedProfile.Diagnostics.Single().SourceLocator, Is.EqualTo(paths[2]));
                Assert.That(File.Exists(output), Is.False);
            }
            finally
            {
                if (Directory.Exists(Path.GetDirectoryName(output)))
                    Directory.Delete(Path.GetDirectoryName(output), true);
            }
        }

        [Test]
        public void PlayerWrapperRejectsAnUnsavedExtraSceneInTheEffectiveList()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            string path = folder + "/Extra.unity";
            Assert.That(AssetDatabase.CopyAsset(paths[2], path), Is.True);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                Assert.That(EditorSceneManager.MarkSceneDirty(scene), Is.True);
                var report = GameCatalogCompiler.Verify(game, paths.Append(path).ToArray(), out _);
                var error = report.Diagnostics.Single();
                Assert.That(error.Code, Is.EqualTo("SCENE_DIRTY"));
                Assert.That(error.SourceLocator, Is.EqualTo(path));
                AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void WarnsThatFrameworkControlledAnimationEventsAreSuppressed()
        {
            var kitchen = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var animator = kitchen.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Animator>(true)).Single();
            var clip = animator.runtimeAnimatorController.animationClips.Single(item => item.name == "OpenDoor");
            AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { functionName = "ChangeGameState" } });

            var report = GameValidator.Validate(game);
            AssertValid(report);
            var issue = report.Diagnostics.Single(item => item.Code == "ANIMATION_EVENTS_IGNORED");
            Assert.That(issue.Severity, Is.EqualTo(AdventureSeverity.Warning));
            Assert.That(ValidationReport.OpenFix(issue), Is.True);
            Assert.That(Selection.activeGameObject, Is.SameAs(animator.gameObject));
        }

        [Test]
        public void StagingRejectsAnEnabledCameraAndListenerUnderAnInactiveChild()
        {
            var garden = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
            var camera = garden.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>(true)).Single();
            camera.gameObject.SetActive(false);
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            EditorSceneManager.CloseScene(garden, true);

            var issue = GameValidator.Validate(game, paths).Diagnostics.Single();
            Assert.That(issue.Code, Is.EqualTo("SCENE_STAGING_INVALID"));
            Assert.That(issue.SourceLocator, Does.StartWith(paths[2] + " :: Gameplay"));
            Assert.That(issue.FixAction, Is.Not.Empty);
        }

        [Test]
        public void MigrationValidationResolvesChainedTargetsAndSparseDefaultsBeforeGeneration()
        {
            var migration = ScriptableObject.CreateInstance<ContentMigration>();
            var next = ScriptableObject.CreateInstance<ContentMigration>();
            AssetDatabase.CreateAsset(migration, folder + "/Migration.asset");
            AssetDatabase.CreateAsset(next, folder + "/NextMigration.asset");

            void SetRename(ContentMigration asset, string field, string from, string to)
            {
                using var data = new SerializedObject(asset);
                var rows = data.FindProperty(field);
                rows.arraySize = 1;
                var row = rows.GetArrayElementAtIndex(0);
                row.FindPropertyRelative("fromId").stringValue = from;
                row.FindPropertyRelative("toId").stringValue = to;
                data.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(asset);
            }

            using var config = new SerializedObject(game);
            config.FindProperty("contentVersion").intValue = 3;
            var references = config.FindProperty("migrationRefs");
            references.arraySize = 2;
            for (int index = 0; index < references.arraySize; index++)
            {
                var row = references.GetArrayElementAtIndex(index);
                row.FindPropertyRelative("fromVersion").intValue = index + 1;
                row.FindPropertyRelative("toVersion").intValue = index + 2;
                row.FindPropertyRelative("migration").objectReferenceValue = index == 0 ? migration : next;
            }
            config.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(game);
            SetRename(migration, "items", "ancientKey", "oldKey");
            SetRename(next, "items", "oldKey", "brassKey");
            AssertValid(GameValidator.Validate(game));

            SetRename(next, "items", "oldKey", "unknownKey");
            var report = GameValidator.Validate(game);
            Assert.That(report.Diagnostics.Count(item => item.Code == "CONTENT_MIGRATION_TARGET"), Is.EqualTo(2));
            var issue = report.Diagnostics.Single(item => item.SubjectId == "2");
            Assert.That(issue.Severity, Is.EqualTo(AdventureSeverity.Error));
            Assert.That(ValidationReport.OpenFix(issue), Is.True);
            Assert.That(Selection.activeObject, Is.SameAs(next));
            Assert.That(GameCatalogCompiler.Generate(game).HasErrors, Is.True);

            SetRename(next, "items", "oldKey", "brassKey");
            using var defaults = new SerializedObject(migration);
            var flags = defaults.FindProperty("previousFlagDefaults");
            flags.arraySize = 1;
            flags.GetArrayElementAtIndex(0).FindPropertyRelative("id").stringValue = "removedFlag";
            defaults.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(GameValidator.Validate(game).Diagnostics.Single().Code, Is.EqualTo("CONTENT_MIGRATION_DEFAULT"));
        }

        [Test]
        public void SavedSceneScanReleasesPreviewAndPreservesSetupEvenWhenVisitorThrows()
        {
            var kitchen = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            SceneManager.SetActiveScene(kitchen);
            var selection = Selection.activeObject = kitchen.GetRootGameObjects().First();
            int previews = EditorSceneManager.previewSceneCount;
            var setup = EditorSceneManager.GetSceneManagerSetup().Select(scene => (scene.path, scene.isLoaded, scene.isActive)).ToArray();

            Assert.Throws<InvalidOperationException>(() => SavedSceneScanner.Inspect(paths[2], true, scene =>
            {
                Assert.That(EditorSceneManager.IsPreviewScene(scene), Is.True);
                Assert.That(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AdventureObjectIdentity>(true)),
                    Is.Not.Empty);
                throw new InvalidOperationException("Fixture visitor failed.");
            }));

            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(EditorSceneManager.GetSceneManagerSetup().Select(scene => (scene.path, scene.isLoaded, scene.isActive)),
                Is.EqualTo(setup));
            Assert.That(Selection.activeObject, Is.SameAs(selection));
        }

        [Test]
        public void ChangingAnAnimationBindingInvalidatesCatalogAfterTheSceneIsSaved()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            var kitchen = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var binding = kitchen.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AnimationBinding>(true)).Single();
            using var data = new SerializedObject(binding);
            data.FindProperty("timeoutSeconds").floatValue += 1;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(EditorSceneManager.MarkSceneDirty(kitchen), Is.True);
            Assert.That(GameCatalogCompiler.Generate(game).Diagnostics.Single().Code, Is.EqualTo("SCENE_DIRTY"));
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            EditorSceneManager.CloseScene(kitchen, true);
            var stale = GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single();
            Assert.That(stale.Code, Is.EqualTo("CATALOG_STALE"));
            Assert.That(ValidationReport.CanLocate(stale), Is.True);
            var selection = Selection.objects;
            try
            {
                Assert.That(ValidationReport.OpenFix(stale), Is.True);
                Assert.That(AssetDatabase.GetAssetPath(Selection.activeObject), Is.EqualTo(stale.SourceLocator));
            }
            finally
            {
                Selection.objects = selection;
            }
            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
        }

        [Test]
        public void DirtyGameConfigBlocksGenerationBuildVerificationAndBatchPreview()
        {
            AssertValid(GameCatalogCompiler.Generate(game));
            var oldStart = EditorSceneManager.playModeStartScene;
            using var config = new SerializedObject(game);
            config.FindProperty("contentVersion").intValue = 0;
            config.ApplyModifiedPropertiesWithoutUndo();

            Assert.That(GameCatalogCompiler.Generate(game).Diagnostics.Single().Code, Is.EqualTo("SOURCE_ASSET_DIRTY"));
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single().Code, Is.EqualTo("SOURCE_ASSET_DIRTY"));
            if (Application.isBatchMode)
            {
                var issue = AdventurePreview.Start(game).Diagnostics.Single(item => item.Code == "SOURCE_ASSET_DIRTY");
                Assert.That(issue.SourceLocator, Is.EqualTo(AssetDatabase.GetAssetPath(game)));
                Assert.That(EditorSceneManager.playModeStartScene, Is.EqualTo(oldStart));
            }
        }

        [Test]
        public void OpenFixSelectsTheObjectWhenTheHierarchyNameContainsSeparators()
        {
            var garden = EditorSceneManager.OpenScene(paths[2], OpenSceneMode.Additive);
            var gameplay = garden.GetRootGameObjects().Single(root => root.name == "Gameplay");
            gameplay.name = "Garden/Gameplay %2F";
            gameplay.SetActive(true);

            var issue = GameValidator.Validate(game).Diagnostics.Single(item => item.Code == "SCENE_ROOT_ACTIVE");
            Assert.That(ValidationReport.CanLocate(issue), Is.True);
            Assert.That(ValidationReport.OpenFix(issue), Is.True);
            Assert.That(Selection.activeGameObject, Is.SameAs(gameplay));
        }

        [Test]
        public void AnimationEventDiagnosticReadsTheReplacementClipInsideABlendTree()
        {
            var kitchen = EditorSceneManager.OpenScene(paths[1], OpenSceneMode.Additive);
            var animator = kitchen.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Animator>(true)).Single();
            var controller = (AnimatorController)animator.runtimeAnimatorController;
            var state = controller.layers[0].stateMachine.states.Single(child => child.state.name == "OpenDoor").state;
            var original = (AnimationClip)state.motion;
            var tree = new BlendTree { name = "DoorBlend", blendParameter = "OpenAmount" };
            controller.AddParameter("OpenAmount", AnimatorControllerParameterType.Float);
            AssetDatabase.AddObjectToAsset(tree, controller);
            tree.AddChild(original);
            state.motion = tree;

            var replacement = new AnimationClip { name = "OverrideDoor" };
            AssetDatabase.CreateAsset(replacement, folder + "/OverrideDoor.anim");
            var overrides = new AnimatorOverrideController(controller);
            AssetDatabase.CreateAsset(overrides, folder + "/Overrides.overrideController");
            overrides[original] = replacement;
            animator.runtimeAnimatorController = overrides;

            var events = new[] { new AnimationEvent { functionName = "ChangeGameState" } };
            AnimationUtility.SetAnimationEvents(original, events);
            Assert.That(GameValidator.Validate(game).Diagnostics.Select(item => item.Code),
                Does.Not.Contain("ANIMATION_EVENTS_IGNORED"));

            AnimationUtility.SetAnimationEvents(replacement, events);
            var issue = GameValidator.Validate(game).Diagnostics.Single(item => item.Code == "ANIMATION_EVENTS_IGNORED");
            Assert.That(issue.Message, Does.Contain(replacement.name));
        }

        [Test]
        public void GenerateReportsFailureWhenSceneSavingClearsTheBootstrapReference()
        {
            Scene active = SceneManager.GetActiveScene();
            var selection = Selection.activeObject;
            void ClearCatalog(Scene scene, string path)
            {
                if (path != paths[0])
                    return;

                using var data = new SerializedObject(GameValidator.ActiveBootstraps(scene).Single());
                data.FindProperty("catalog").objectReferenceValue = null;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.sceneSaving += ClearCatalog;
            try
            {
                var report = GameCatalogCompiler.Generate(game);
                Assert.That(report.HasErrors, Is.True);
                var issue = report.Diagnostics.Single(item => item.Code == "BOOTSTRAP_CATALOG_WRITE_FAILED");
                Assert.That(issue.SourceLocator, Is.EqualTo(paths[0]));
            }
            finally
            {
                EditorSceneManager.sceneSaving -= ClearCatalog;
            }

            Assert.That(SceneManager.GetSceneByPath(paths[0]).isLoaded, Is.False);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            Assert.That(Selection.activeObject, Is.EqualTo(selection));
            Assert.That(GameCatalogCompiler.Verify(game, paths, out _).Diagnostics.Single().Code, Is.EqualTo("CATALOG_MISSING"));
            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
        }

        [Test]
        public void GenerateReportsStaleCatalogWhenSceneSavingChangesABootstrapInput()
        {
            void ChangeGameplayLayers(Scene scene, string path)
            {
                if (path != paths[0])
                    return;

                using var data = new SerializedObject(GameValidator.ActiveBootstraps(scene).Single());
                data.FindProperty("gameplayLayers").intValue ^= 1;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.sceneSaving += ChangeGameplayLayers;
            try
            {
                var report = GameCatalogCompiler.Generate(game);
                Assert.That(report.Diagnostics.Single().Code, Is.EqualTo("CATALOG_STALE"));
            }
            finally
            {
                EditorSceneManager.sceneSaving -= ChangeGameplayLayers;
            }

            AssertValid(GameCatalogCompiler.Generate(game));
            AssertValid(GameCatalogCompiler.Verify(game, paths, out _));
        }

        private static void AssertValid(ValidationReport report) =>
            Assert.That(report.HasErrors, Is.False, string.Join("\n", report.Diagnostics.Select(item => $"{item.Code} {item.Message}")));
    }
}
