using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal abstract class CanvasFixture
    {
        protected string folder;
        protected GameConfig game;
        protected Scene kitchen;
        protected Scene garden;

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
            workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(game, folder);
            workspace.Reconcile(folder);
            var prefab = PrefabCatalog.GetReference(ObjectAuthoring.CreatePrefab(folder + "/Gate.prefab"));
            ObjectAuthoring.Place(prefab, game, GuidOf(kitchen), "Door");
            door = ObjectAuthoring.Place(prefab, game, GuidOf(garden), "Door");
            AddChild(door.transform.parent, "Sleeping").SetActive(false);
            EditorSceneManager.SaveScene(kitchen);
            EditorSceneManager.SaveScene(garden);
        }

        [TearDown]
        public void TearDown()
        {
            if (garden.IsValid() && garden.isLoaded)
                EditorSceneManager.CloseScene(garden, true);
            if (kitchen.IsValid() && kitchen.isLoaded)
                EditorSceneManager.CloseScene(kitchen, true);
            UnityEngine.Object.DestroyImmediate(workspace);
            AssetDatabase.DeleteAsset(folder);
        }

        protected CanvasWorkspace workspace;
        protected AdventureObjectIdentity door;

        protected CanvasSearch Scan()
        {
            var scan = new CanvasSearch(workspace);
            scan.Start();
            while (scan.Running) scan.Step();
            return scan;
        }

        protected ObjectRuleSet Rules(AdventureObjectIdentity owner, string file)
        {
            var set = RuleAuthoring.Create(owner, folder + "/" + file + ".asset");
            var action = new RuleAction("audio", ActionKind.PlayAudio, new ActionArgs("chime-id"));
            var animation = new RuleAction("open", ActionKind.PlayAnimation, new ActionArgs(text: "Bell"));
            var rule = new InteractionRule("shared", true, Array.Empty<RuleCondition>(), new[] { action, animation });
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RuleData
            {
                triggerBindings = new[] { new TriggerBinding(InteractionTrigger.Click, null, rule) }
            }), set);
            EditorUtility.SetDirty(set);
            return set;
        }

        [Serializable]
        sealed class RuleData
        {
            public TriggerBinding[] triggerBindings;
        }

        protected Scene OpenGameplayScene(string name)
        {
            string guid = SceneAssetCommands.Create(folder, name);
            var scene = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(guid), OpenSceneMode.Additive);
            Assert.That(GameplaySceneCommands.Register(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(GameplaySceneCommands.Setup(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            return scene;
        }

        protected static string GuidOf(Scene scene) => AssetDatabase.AssetPathToGUID(scene.path);

        protected static GameObject AddChild(Transform parent, string name)
        {
            var child = ObjectFactory.CreateGameObject(parent.gameObject.scene, HideFlags.None, name);
            child.transform.SetParent(parent);
            return child;
        }

        protected static void SetId(AdventureObjectIdentity identity, string value)
        {
            using var data = new SerializedObject(identity);
            data.FindProperty("instanceId").stringValue = value;
            data.ApplyModifiedPropertiesWithoutUndo();
        }
    }

    internal sealed class CanvasSearchTests : CanvasFixture
    {
        [Test]
        public void ClosedAndLiveHaveSameKeysAndDoNotWrite()
        {
            string id = door.InstanceId, path = garden.path, guid = GuidOf(garden);
            workspace.SetHidden(guid, true);
            string before = EditorJsonUtility.ToJson(workspace);
            string[] Read() => Scan().Rows.Where(r => r.Guid == guid).Select(r =>
                $"{r.NodeId}/{r.Instance}/{r.Hierarchy}/{r.Prefab}/{r.SceneId}").ToArray();
            var live = Read();
            Assert.That(live.Any(r => r.Contains(id) && r.Contains("Gate.prefab")), Is.True);
            Assert.That(live.Any(r => r.Contains("Sleeping")), Is.True);
            EditorSceneManager.CloseScene(garden, true);
            int previews = EditorSceneManager.previewSceneCount;
            var selected = Selection.activeObject;
            Assert.That(Read(), Is.EquivalentTo(live));
            Assert.That(Selection.activeObject, Is.EqualTo(selected));
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(SceneManager.GetSceneByPath(path).isLoaded, Is.False);
            Assert.That(EditorJsonUtility.ToJson(workspace), Is.EqualTo(before));
        }

        [Test]
        public void SceneGuidsAreCaseInsensitiveAndDuplicateRegistrationsAreRejected()
        {
            string guid = GuidOf(garden);
            var original = game.Scenes.Single(r => r.UnityGuid == guid);
            var upper = new SceneRegistration(original.SceneId, guid.ToUpperInvariant(), original.DisplayName);
            game.ReplaceScene(original, upper);
            var scan = Scan();
            Assert.That(scan.Total, Is.EqualTo(2));
            Assert.That(scan.Errors, Is.Empty);
            Assert.That(scan.Rows.Single(r => r.Instance == door.InstanceId).Registered, Is.True);

            game.AddScene(original);
            scan.Invalidate(guid);
            scan.Start();
            while (scan.Running) scan.Step();
            Assert.That(scan.Errors.Keys, Is.EquivalentTo(new[] { guid }));
            Assert.That(scan.Rows.Any(r => r.Guid == guid), Is.False);
            game.RemoveScene(original);
            scan.Start();
            while (scan.Running) scan.Step();
            Assert.That(scan.Errors, Is.Empty);
            Assert.That(scan.Rows.Count(r => r.Instance == door.InstanceId), Is.EqualTo(1));
        }

        [Test]
        public void StopRetryDirtyUnregisteredAndBadRoot()
        {
            SceneAssetCommands.Create(folder, "Other");
            var parent = door.transform.parent;
            door.name = "Unsaved";
            EditorSceneManager.MarkSceneDirty(garden);
            string disk = File.ReadAllText(garden.path);
            var scan = new CanvasSearch(workspace);
            scan.Start();
            scan.Step();
            scan.Stop();
            scan.Step();
            Assert.That(scan.Processed, Is.EqualTo(1));
            scan.Start();
            while (scan.Running) scan.Step();
            Assert.That(scan.Rows.Count(r => r.Title == "Unsaved"), Is.EqualTo(1));
            Assert.That(scan.Rows.Single(r => r.Title == "Other").Registered, Is.False);
            Assert.That(garden.isDirty, Is.True);
            Assert.That(File.ReadAllText(garden.path), Is.EqualTo(disk));
            UnityEngine.Object.DestroyImmediate(parent.gameObject);
            Assert.That(Scan().Errors.ContainsKey(GuidOf(garden)), Is.True);
        }

        [Test]
        public void EveryFieldRanksExactIdsAndPagesWithoutReadingAgain()
        {
            for (int i = 0; i < 27; i++) AddChild(door.transform.parent, $"Door {i:00}");
            Rules(door, "GardenDoor");
            var scan = Scan();
            var row = scan.Rows.Single(r => r.Instance == door.InstanceId);

            foreach (var field in new[] { row.Guid, row.SceneId, row.NodeId, row.Instance, "gate",
                         row.Prefab, row.PrefabGuid, "playaudio", "CHIME-ID", "Bell" })
                Assert.That(CanvasSearch.Match(scan.Rows, field), Does.Contain(row), field);
            var matches = CanvasSearch.Match(scan.Rows, "door");
            Assert.That(matches.Length, Is.EqualTo(29));
            Assert.That(matches[0].Guid, Is.EqualTo(GuidOf(garden)));
            Assert.That(CanvasSearch.Page(matches, 1).Last().Instance, Is.Not.EqualTo(door.InstanceId));
            Assert.That(CanvasSearch.Page(matches, 1).Last().Guid, Is.EqualTo(GuidOf(kitchen)));
            matches[0].Hierarchy = row.Instance;
            Assert.That(CanvasSearch.Match(scan.Rows, row.Instance.ToUpperInvariant()).First(), Is.SameAs(row));
            Assert.That(scan.Processed, Is.EqualTo(2));
            Assert.That(scan.Running, Is.False);
        }

    }
}
