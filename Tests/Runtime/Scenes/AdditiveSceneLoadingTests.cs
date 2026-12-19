using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using DA2.AdventureFramework.Runtime.Tests.Spikes;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class AdditiveSceneLoadingTests
    {
        private const string DecoySuffix = "Decoy/Garden.unity";
        internal static string Folder => Enumerable.Range(0, SceneManager.sceneCountInBuildSettings)
            .Select(SceneUtility.GetScenePathByBuildIndex)
            .Where(path => path.EndsWith("/" + DecoySuffix, System.StringComparison.Ordinal))
            .Select(path => path[..^DecoySuffix.Length])
            .FirstOrDefault(folder => SceneUtility.GetBuildIndexByScenePath(folder + "Bootstrap.unity") >= 0);
        internal static string BootstrapPath => Folder + "Bootstrap.unity";
        internal static string KitchenPath => Folder + "Kitchen.unity";
        internal static string GardenPath => Folder + "Garden.unity";

        [UnityTest]
        public IEnumerator StagesInactiveRootsAndResolvesTheFullPathWithAnIdenticalSceneName()
        {
            string decoyPath = Folder + DecoySuffix;
            if (Folder == null)
                Assert.Ignore("The Kitchen/Garden fixture is available in the DoAn2 consumer project.");

            var previous = SceneManager.GetActiveScene();
            var source = SceneManager.CreateScene("Staging source");
            var sourceRoot = new GameObject("Source gameplay");
            SceneManager.MoveGameObjectToScene(sourceRoot, source);
            Assert.That(SceneManager.SetActiveScene(source), Is.True);
            string path = GardenPath;
#if UNITY_EDITOR
            path = Folder + "Preview/Garden.unity";
            Assert.That(SceneUtility.GetBuildIndexByScenePath(path), Is.EqualTo(-1));
            var oldStart = EditorSceneManager.playModeStartScene;
#endif
            Scene decoy = default, destination = default;
            try
            {
                yield return SceneManager.LoadSceneAsync(decoyPath, LoadSceneMode.Additive);
                decoy = SceneManager.GetSceneByPath(decoyPath);
                Assert.That(decoy.isLoaded, Is.True);

                long baseline = Profiler.GetTotalAllocatedMemoryLong();
                long high = baseline;
                float started = Time.realtimeSinceStartup;
#if UNITY_EDITOR
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(BootstrapPath);
                var load = new AdventureSceneLoad(path, EditorSceneManager.LoadSceneAsyncInPlayMode);
#else
                var load = new AdventureSceneLoad(path, SceneManager.LoadSceneAsync);
#endif
                while (!load.IsDone)
                {
                    high = System.Math.Max(high, Profiler.GetTotalAllocatedMemoryLong());
                    yield return null;
                }

                destination = load.Scene;
                high = System.Math.Max(high, Profiler.GetTotalAllocatedMemoryLong());
                TestContext.WriteLine($"Additive load {path}: {(Time.realtimeSinceStartup - started) * 1000:F1} ms; " +
                    $"Unity tracked allocation baseline {baseline} bytes; sampled high {high} bytes.");
                Assert.That(destination.path, Is.EqualTo(path));
                Assert.That(destination.name, Is.EqualTo(decoy.name));
                Assert.That(destination.handle, Is.Not.EqualTo(decoy.handle));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(source));
                Assert.That(sourceRoot.activeInHierarchy, Is.True);

                var entry = destination.GetRootGameObjects().Select(root => root.GetComponent<AdventureSceneEntry>()).Single(item => item);
                var root = entry.GameplayRoot;
                Assert.That(root.activeSelf, Is.False);
                var probe = root.AddComponent<StagingLifecycleProbe>();
                Assert.That(SceneObjectRegistry.TryCreate(entry, out var registry, out var diagnostic), Is.True, diagnostic?.Message);
#if !UNITY_EDITOR
                Assert.That(registry.Count, Is.EqualTo(2));
#endif
                Assert.That(registry.IsActive, Is.False);
                Assert.That(probe.AwakeCount, Is.Zero);
                Assert.That(probe.EnableCount, Is.Zero);

                Assert.That(SceneManager.SetActiveScene(destination), Is.True);
                Assert.That(sourceRoot.activeInHierarchy, Is.True);
                sourceRoot.SetActive(false);
                root.SetActive(true);
                Assert.That(probe.AwakeCount, Is.EqualTo(1));
                Assert.That(probe.EnableCount, Is.EqualTo(1));
                Assert.That(registry.IsActive, Is.True);
                yield return SceneManager.UnloadSceneAsync(source);
                Assert.That(source.isLoaded, Is.False);
                Assert.That(previous.isLoaded && destination.isLoaded && decoy.isLoaded, Is.True);
            }
            finally
            {
#if UNITY_EDITOR
                EditorSceneManager.playModeStartScene = oldStart;
#endif
                SceneManager.SetActiveScene(previous);
                foreach (var scene in new[] { source, destination, decoy })
                    if (scene.IsValid() && scene.isLoaded)
                        SceneManager.UnloadSceneAsync(scene);
            }
#if UNITY_EDITOR
            Assert.That(EditorSceneManager.playModeStartScene, Is.EqualTo(oldStart));
#endif
            yield return null;
        }
    }
}
