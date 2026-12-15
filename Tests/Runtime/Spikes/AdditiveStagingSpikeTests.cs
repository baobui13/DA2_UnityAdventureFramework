#if UNITY_EDITOR
using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Runtime.Tests.Spikes
{
    public sealed class AdditiveStagingSpikeTests : IPrebuildSetup, IPostBuildCleanup
    {
        private const string FixtureKey = "DA2.AdditiveStagingSpike.Folder";
        private Scene previous, bootstrap, kitchen, garden;
        private AsyncOperation load;

        public void Setup()
        {
            var folder = "DA2StagingSpike_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder);
            SessionState.SetString(FixtureKey, "Assets/" + folder);
            var current = SceneManager.GetActiveScene();
            var replaceEmpty = SceneManager.sceneCount == 1 && string.IsNullOrEmpty(current.path) &&
                !current.isDirty && current.rootCount == 0;
            var mode = replaceEmpty ? NewSceneMode.Single : NewSceneMode.Additive;
            var fixture = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, mode);
            try
            {
                var root = new GameObject("Garden gameplay", typeof(BoxCollider2D));
                SceneManager.MoveGameObjectToScene(root, fixture);
                root.SetActive(false);
                var child = new GameObject("Lifecycle probe", typeof(StagingLifecycleProbe));
                child.transform.SetParent(root.transform);
                Assert.That(EditorSceneManager.SaveScene(fixture, GardenPath()), Is.True);
            }
            finally
            {
                if (replaceEmpty)
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                else
                    EditorSceneManager.CloseScene(fixture, true);
            }
        }

        public void Cleanup()
        {
            var folder = SessionState.GetString(FixtureKey, "");
            if (AssetDatabase.IsValidFolder(folder))
                AssetDatabase.DeleteAsset(folder);
            SessionState.EraseString(FixtureKey);
        }

        [UnityTest]
        public IEnumerator InactiveGameplaySurvivesAdditivePrepareUntilExplicitHandoff()
        {
            previous = SceneManager.GetActiveScene();
            bootstrap = SceneManager.CreateScene("Bootstrap spike");
            kitchen = SceneManager.CreateScene("Kitchen spike");
            var sourceRoot = new GameObject("Kitchen gameplay");
            SceneManager.MoveGameObjectToScene(sourceRoot, kitchen);
            Assert.That(SceneManager.SetActiveScene(kitchen), Is.True);

            load = EditorSceneManager.LoadSceneAsyncInPlayMode(GardenPath(), new LoadSceneParameters(LoadSceneMode.Additive));
            Assert.That(load, Is.Not.Null);
            yield return load;
            garden = SceneManager.GetSceneByPath(GardenPath());
            Assert.That(garden.isLoaded && kitchen.isLoaded && bootstrap.isLoaded, Is.True);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(kitchen));
            Assert.That(sourceRoot.activeInHierarchy, Is.True);

            var root = garden.GetRootGameObjects().Single();
            var probe = root.GetComponentInChildren<StagingLifecycleProbe>(true);
            Assert.That(root.activeSelf, Is.False);
            Assert.That(probe, Is.Not.Null);
            Assert.That(probe.AwakeCount, Is.Zero);
            Assert.That(probe.EnableCount, Is.Zero);

            Assert.That(SceneManager.SetActiveScene(garden), Is.True);
            Assert.That(sourceRoot.activeInHierarchy, Is.True, "Changing the active scene leaves source gameplay active.");
            Assert.That(root.activeInHierarchy, Is.False);
            sourceRoot.SetActive(false);
            root.SetActive(true);
            Assert.That(probe.AwakeCount, Is.EqualTo(1));
            Assert.That(probe.EnableCount, Is.EqualTo(1));
            yield return SceneManager.UnloadSceneAsync(kitchen);
            Assert.That(kitchen.isLoaded, Is.False);
            Assert.That(garden.isLoaded && bootstrap.isLoaded, Is.True);
            TestContext.WriteLine("Inactive child discovered during prepare with Awake=0, OnEnable=0. " +
                "Explicit activation produced Awake=1, OnEnable=1. Bootstrap survived source unload.");
        }

        [UnityTearDown]
        public IEnumerator UnloadFixtures()
        {
            if (load != null && !load.isDone)
                yield return load;
            if (previous.IsValid() && previous.isLoaded)
                SceneManager.SetActiveScene(previous);
            garden = SceneManager.GetSceneByPath(GardenPath());
            foreach (var scene in new[] { garden, kitchen, bootstrap })
                if (scene.IsValid() && scene.isLoaded)
                    yield return SceneManager.UnloadSceneAsync(scene);
        }

        private static string GardenPath() => SessionState.GetString(FixtureKey, "") + "/Garden.unity";
    }
}
#endif
