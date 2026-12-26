#if UNITY_EDITOR
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Runtime.Tests
{
    [PrebuildSetup("DA2.AdventureFramework.Editor.Tests.DestinationFixture")]
    [PostBuildCleanup("DA2.AdventureFramework.Editor.Tests.DestinationFixture")]
    public sealed class DestinationPointTests
    {
        AdventureBootstrap bootstrap;
        Scene previous;
        string folder;
        string slots;
        bool omitPlayer;

        [UnityTest]
        public IEnumerator TwoDoorsRollbackAndRestoreUseTheRequestedPoseOnlyOnce()
        {
            folder = SessionState.GetString("DA2.DestinationFixture", "");
            Assert.IsNotEmpty(folder);
            previous = SceneManager.GetActiveScene();
            yield return EditorSceneManager.LoadSceneAsyncInPlayMode(folder + "/Bootstrap.unity",
                new LoadSceneParameters(LoadSceneMode.Additive));
            yield return null;
            bootstrap = AdventureBootstrap.Current;
            yield return Ready();
            var scenes = bootstrap.Scenes;
            slots = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "DA2Points" + System.Guid.NewGuid().ToString("N"))).FullName;
            bootstrap.Saves.Storage = new SaveStorage(new SavePreflight(bootstrap.Catalog, bootstrap.State.Catalog), slots);
            var snapshot = bootstrap.State.Snapshot;
            var camera = Entry().GameplayRoot.GetComponentInChildren<Camera>();
            long epoch = bootstrap.Session.Read().SceneEpoch;
            scenes.CheckReadiness = s =>
            {
                EntryIn(s).GameplayRoot.GetComponentInChildren<Camera>().transform.position += Vector3.up;
                return true;
            };
            yield return Use("DoorWest");
            Assert.That(scenes.LastError, Is.Not.Null);
            Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
            Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
            Assert.That(camera.isActiveAndEnabled, Is.True);
            Check(camera.transform, new Vector3(0, 0, -10), 0);
            scenes.CheckReadiness = null;
            yield return Use("DoorWest");
            Check(Entry().GameplayRoot.GetComponentInChildren<Camera>().transform, new Vector3(-3, 2, -9), -15);
            Check(Entry().PlayerRoot, Vector3.left, -90);
            Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Saved));
            yield return Use("ReturnGate");
            Check(Entry().GameplayRoot.GetComponentInChildren<Camera>().transform, new Vector3(0, 0, -10), 0);
            omitPlayer = true;
            SceneManager.sceneLoaded += OnLoad;
            yield return Use("DoorEast");
            Assert.That(scenes.LastError, Is.Null);
            Assert.That(scenes.CurrentScene.name, Is.EqualTo("Garden"));
            Assert.IsFalse(Entry().PlayerRoot);
            Check(Entry().GameplayRoot.GetComponentInChildren<Camera>().transform, new Vector3(3, 2, -9), 15);
            yield return Use("ReturnGate");
            omitPlayer = false;
            Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
            yield return Ready();
            Check(Entry().GameplayRoot.GetComponentInChildren<Camera>().transform, new Vector3(0, 0, -10), 0);
            Check(Entry().PlayerRoot, Vector3.zero, 0);
        }

        void OnLoad(Scene scene, LoadSceneMode mode)
        {
            if (!omitPlayer || scene.path != folder + "/Garden.unity") return;
            using var data = new SerializedObject(EntryIn(scene));
            data.FindProperty("playerRoot").objectReferenceValue = null;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        AdventureSceneEntry Entry() => EntryIn(bootstrap.Scenes.CurrentScene);
        static AdventureSceneEntry EntryIn(Scene scene) =>
            scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);

        static void Check(Transform actual, Vector3 position, float angle)
        {
            Assert.That(Vector3.Distance(actual.position, position), Is.LessThanOrEqualTo(.001f));
            Assert.That(Quaternion.Angle(actual.rotation, Quaternion.Euler(0, 0, angle)), Is.LessThanOrEqualTo(.1f));
        }

        IEnumerator Use(string name)
        {
            var owner = Entry().GameplayRoot.GetComponentsInChildren<AdventureObjectIdentity>().Single(o => o.name == name);
            var result = bootstrap.TryInteract(new InteractionRequest(owner.InstanceId, InteractionTrigger.Click, null,
                bootstrap.Session.Read().SceneEpoch));
            Assert.AreEqual(InteractionStatus.Accepted, result.Status, result.Diagnostic);
            yield return Ready();
        }

        IEnumerator Ready()
        {
            float end = Time.realtimeSinceStartup + 15;
            while (bootstrap.Session.Read().Status == SessionStatus.Busy && Time.realtimeSinceStartup < end)
                yield return null;
            Assert.AreEqual(SessionStatus.Ready, bootstrap.Session.Read().Status, bootstrap.Scenes.LastError);
        }

        [UnitySetUp]
        public IEnumerator Setup()
        {
            AdventureBootstrap.PreviewLoader = EditorSceneManager.LoadSceneAsyncInPlayMode;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            SceneManager.sceneLoaded -= OnLoad;
            AdventureBootstrap.PreviewLoader = null;
            if (previous.isLoaded) SceneManager.SetActiveScene(previous);
            if (bootstrap) yield return SceneManager.UnloadSceneAsync(bootstrap.gameObject.scene);
            if (slots != null && Directory.Exists(slots)) Directory.Delete(slots, true);
        }
    }
}
#endif
