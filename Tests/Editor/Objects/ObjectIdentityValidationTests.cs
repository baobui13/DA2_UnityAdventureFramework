using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class ObjectIdentityValidationTests
    {
        private string folder;
        private GameConfig game;
        private Scene kitchen;
        private Scene garden;

        [SetUp]
        public void SetUp()
        {
            folder = "Assets/__DA2IdentityTests_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/Game.asset");
            kitchen = OpenGameplayScene("Kitchen");
            garden = OpenGameplayScene("Garden");
        }

        [TearDown]
        public void TearDown()
        {
            if (garden.IsValid() && garden.isLoaded)
                EditorSceneManager.CloseScene(garden, true);
            if (kitchen.IsValid() && kitchen.isLoaded)
                EditorSceneManager.CloseScene(kitchen, true);
            AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void GlobalValidationFindsNativeAndCrossSceneDuplicatesIncludingClosedScenes()
        {
            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var reference = PrefabCatalog.GetReference(prefab);
            var canonical = ObjectAuthoring.Place(reference, game, GuidOf(kitchen), "Kitchen Door");
            var gardenDoor = ObjectAuthoring.Place(reference, game, GuidOf(garden), "Garden Door");
            Assert.That(ObjectIdentityValidator.Validate(game), Is.Empty);

            var copy = GameObjectUtility.DuplicateGameObject(canonical.gameObject).GetComponent<AdventureObjectIdentity>();
            SetId(gardenDoor, canonical.InstanceId.ToUpperInvariant());
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            string gardenPath = garden.path;
            Assert.That(EditorSceneManager.CloseScene(garden, true), Is.True);

            var active = SceneManager.GetActiveScene();
            int openCount = SceneManager.sceneCount;
            int previews = EditorSceneManager.previewSceneCount;
            var errors = ObjectIdentityValidator.Validate(game);
            Assert.That(errors.Select(error => error.Code), Is.EqualTo(Enumerable.Repeat("OBJECT_ID_DUPLICATE", 3)));
            Assert.That(errors.Count(error => error.SourceLocator.StartsWith(gardenPath, StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(errors.Select(error => error.SourceLocator).Distinct().Count(), Is.EqualTo(3));
            Assert.That(errors.All(error => error.GameId == game.GameId && error.Severity == AdventureSeverity.Error), Is.True);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(openCount));
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));

            string id = canonical.InstanceId;
            ObjectAuthoring.RepairId(copy, game, canonical);
            Assert.That(ObjectIdentityValidator.Validate(game).Count, Is.EqualTo(2));
            Undo.PerformUndo();
            Assert.That(ObjectIdentityValidator.Validate(game).Count, Is.EqualTo(3));
            Undo.PerformRedo();

            garden = EditorSceneManager.OpenScene(gardenPath, OpenSceneMode.Additive);
            gardenDoor = ObjectAuthoring.List(garden, game).Single();
            ObjectAuthoring.RepairId(gardenDoor, game, canonical);
            Assert.That(canonical.InstanceId, Is.EqualTo(id));
            Assert.That(ObjectIdentityValidator.Validate(game), Is.Empty);
            SetId(gardenDoor, "");
            Assert.That(ObjectIdentityValidator.Validate(game).Single().Code, Is.EqualTo("OBJECT_ID_INVALID"));
        }

        [Test]
        public void ApplyingIdentityToPrefabIsReportedAtItsAssetAndBlocksPlayerBuild()
        {
            string prefabPath = folder + "/Door.prefab";
            var prefab = ObjectAuthoring.CreatePrefab(prefabPath);
            var reference = PrefabCatalog.GetReference(prefab);
            var original = ObjectAuthoring.Place(reference, game, GuidOf(kitchen), "Kitchen Door");
            Assert.That(PrefabUtility.IsAddedComponentOverride(original), Is.True);
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
            AssetDatabase.SaveAssetIfDirty(game);
            Assert.That(ObjectIdentityBuildCheck.Validate(new[] { kitchen.path }), Is.Empty);

            PrefabUtility.ApplyAddedComponent(original, prefabPath, InteractionMode.AutomatedAction);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath).GetComponent<AdventureObjectIdentity>(),
                Is.Not.Null);
            var error = ObjectIdentityBuildCheck.Validate(new[] { kitchen.path }).Single();
            Assert.That(error.Code, Is.EqualTo("OBJECT_ID_ON_PREFAB"));
            Assert.That(error.SourceLocator, Does.StartWith(prefabPath + " :: Door["));
            Assert.That(error.FixAction, Does.Contain("Prefab Mode"));
            Assert.That(ObjectIdentityBuildCheck.Validate(new[] { "Assets/Unrelated.unity" }), Is.Empty);

            const BuildTarget target = BuildTarget.StandaloneLinux64;
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                Assert.Ignore("Run with Linux Standalone Build Support to verify the actual build callback.");

            var copy = GameObjectUtility.DuplicateGameObject(original.gameObject);
            Assert.That(copy.GetComponent<AdventureObjectIdentity>().InstanceId, Is.EqualTo(original.InstanceId));
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            string outputFolder = Path.Combine(Path.GetTempPath(), Path.GetFileName(folder));
            string output = Path.Combine(outputFolder, "Invalid.x86_64");
            var diagnostic = new Regex(@"(?s)\[OBJECT_ID_DUPLICATE\].*Kitchen\.unity.*\[OBJECT_ID_ON_PREFAB\].*Door\.prefab");
            LogAssert.Expect(LogType.Exception, diagnostic);
            try
            {
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { kitchen.path },
                    target = target,
                    locationPathName = output
                });
                Assert.That(report == null || report.summary.result != BuildResult.Succeeded, Is.True);
                Assert.That(File.Exists(output), Is.False);
            }
            finally
            {
                if (Directory.Exists(outputFolder))
                    Directory.Delete(outputFolder, recursive: true);
            }
        }

        [Test]
        public void PrefabIdentityUsedOnlyByBootstrapReportsTheDefiningPrefab()
        {
            string sourcePath = folder + "/Door.prefab";
            var prefab = ObjectAuthoring.CreatePrefab(sourcePath);
            string bootstrapGuid = SceneAssetCommands.Create(folder, "Bootstrap");
            string bootstrapPath = AssetDatabase.GUIDToAssetPath(bootstrapGuid);
            var bootstrap = EditorSceneManager.OpenScene(bootstrapPath, OpenSceneMode.Additive);
            try
            {
                game.AssignBootstrap(AssetDatabase.LoadAssetAtPath<SceneAsset>(bootstrapPath));
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, bootstrap);
                var variant = PrefabUtility.SaveAsPrefabAsset(instance, folder + "/DoorVariant.prefab");
                Assert.That(PrefabUtility.GetPrefabAssetType(variant), Is.EqualTo(PrefabAssetType.Variant));
                var identity = ObjectAuthoring.Register(instance, bootstrap);
                PrefabUtility.ApplyAddedComponent(identity, sourcePath, InteractionMode.AutomatedAction);
                UnityEngine.Object.DestroyImmediate(instance);
                PrefabUtility.InstantiatePrefab(variant, bootstrap);
                Assert.That(EditorSceneManager.SaveScene(bootstrap), Is.True);
                Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
                Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
                Assert.That(variant.GetComponent<AdventureObjectIdentity>(), Is.Not.Null);

                var error = ObjectIdentityBuildCheck.Validate(new[] { bootstrapPath }).Single();
                Assert.That(error.Code, Is.EqualTo("OBJECT_ID_ON_PREFAB"));
                Assert.That(error.SourceLocator, Does.StartWith(sourcePath + " :: "));
            }
            finally
            {
                EditorSceneManager.CloseScene(bootstrap, true);
            }
        }

        [Test]
        public void AnonymousCollidersMapToOneRegisteredTargetAndNeverToANativeDuplicate()
        {
            var root = ObjectAuthoring.GetGameplayRoot(kitchen, game.Scenes[0].SceneId);
            var target = AddChild(root, "Door");
            var original = ObjectAuthoring.Register(target, kitchen, game);
            var face = AddChild(target.transform, "Front").AddComponent<BoxCollider2D>();
            var edge = AddChild(target.transform, "Edge").AddComponent<BoxCollider>();
            var anonymous = AddChild(root, "Unregistered").AddComponent<BoxCollider2D>();
            var entry = kitchen.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>())
                .Single(item => item);
            Assert.That(SceneObjectRegistry.TryCreate(entry, out var registry, out var error), Is.True, error?.Message);
            Assert.That(registry.ResolveCollider(face), Is.SameAs(original));
            Assert.That(registry.ResolveCollider(edge), Is.SameAs(original));
            Assert.That(registry.ResolveCollider(anonymous), Is.Null);

            var copy = GameObjectUtility.DuplicateGameObject(target).GetComponent<AdventureObjectIdentity>();
            var copiedFace = copy.GetComponentInChildren<BoxCollider2D>(true);
            Assert.That(registry.ResolveCollider(copiedFace), Is.Null);
            Assert.That(SceneObjectRegistry.TryCreate(entry, out _, out error), Is.False);
            Assert.That(error.Code, Is.EqualTo("OBJECT_ID_DUPLICATE"));

            ObjectAuthoring.RepairId(copy, game, original);
            Assert.That(SceneObjectRegistry.TryCreate(entry, out registry, out error), Is.True, error?.Message);
            Assert.That(registry.ResolveCollider(copiedFace), Is.SameAs(copy));
            Assert.That(registry.ResolveCollider(face), Is.SameAs(original));
        }

        private Scene OpenGameplayScene(string name)
        {
            string guid = SceneAssetCommands.Create(folder, name);
            var scene = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(guid), OpenSceneMode.Additive);
            Assert.That(GameplaySceneCommands.Register(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(GameplaySceneCommands.Setup(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            return scene;
        }

        private static string GuidOf(Scene scene) => AssetDatabase.AssetPathToGUID(scene.path);

        private static GameObject AddChild(Transform parent, string name)
        {
            var child = ObjectFactory.CreateGameObject(parent.gameObject.scene, HideFlags.None, name);
            child.transform.SetParent(parent);
            return child;
        }

        private static void SetId(AdventureObjectIdentity identity, string value)
        {
            using var data = new SerializedObject(identity);
            data.FindProperty("instanceId").stringValue = value;
            data.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
