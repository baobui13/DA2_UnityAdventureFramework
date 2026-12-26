using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class UsageIndexTests
    {
        const string Id = "key05";
        string folder;
        GameConfig game;
        Scene kitchen, garden;
        readonly UsageIndex index = new();

        [Serializable]
        sealed class Rules
        {
            public TriggerBinding[] triggerBindings;
        }

        static void SetRules(ObjectRuleSet set, InteractionRule rule)
        {
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new Rules
            {
                triggerBindings = new[] { new TriggerBinding(InteractionTrigger.Click, Id, rule) }
            }), set);
            EditorUtility.SetDirty(set);
        }

        [SetUp]
        public void Create()
        {
            folder = "Assets/DA2Links_" + Guid.NewGuid().ToString("N");
            game = KitchenGardenFixture.Create(folder, false);
            kitchen = EditorSceneManager.OpenScene(folder + "/Kitchen.unity", OpenSceneMode.Additive);
            garden = EditorSceneManager.OpenScene(folder + "/Garden.unity", OpenSceneMode.Additive);
            var lamp = ObjectFactory.CreateGameObject(garden, HideFlags.None, "Lamp");
            lamp.transform.SetParent(ObjectAuthoring.GetGameplayRoot(garden, game.Scenes[1].SceneId));
            lamp.SetActive(false);
            var identity = lamp.AddComponent<AdventureObjectIdentity>();
            JsonUtility.FromJsonOverwrite("{\"instanceId\":\"" + Guid.NewGuid().ToString("N") + "\"}", identity);
            SetRules(RuleAuthoring.Create(identity, folder + "/Lamp.asset"),
                new InteractionRule("disabled", false, Array.Empty<RuleCondition>(),
                    new[] { new RuleAction("give", ActionKind.GiveItem, new ActionArgs(Id)) }));
            var pickup = kitchen.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<ObjectBinding>(true))
                .First(b => b.RuleSet && b.name == "BrassKey");
            SetRules(pickup.RuleSet, new InteractionRule("click", true,
                new[] { new RuleCondition(ConditionKind.HasItem, Id), new RuleCondition(ConditionKind.FlagEquals, Id) },
                new[] { new RuleAction("hint", ActionKind.ShowFeedback, new ActionArgs(text: Id)),
                    new RuleAction("sound", ActionKind.PlayAudio, new ActionArgs(Id)),
                    new RuleAction("talk", ActionKind.StartDialogue, new ActionArgs(Id)) }));
            using (var state = new SerializedObject(game.ContentConfig.StateDefinitions))
            {
                RuleAuthoring.Append(state.FindProperty("items")).boxedValue = new ItemDefinition(Id, "Key", 2);
                RuleAuthoring.Append(state.FindProperty("flags")).boxedValue = new StateDefinition(Id, new StateValue(false));
                state.ApplyModifiedPropertiesWithoutUndo();
            }
            using (var library = new SerializedObject(game.ContentConfig.Audio))
            {
                var cues = library.FindProperty("cues");
                RuleAuthoring.Append(cues).boxedValue = new AudioCue(Id, AudioCategory.Sfx, game.ContentConfig.Audio.Cues[0].Clip);
                library.ApplyModifiedPropertiesWithoutUndo();
            }
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            ReferenceFieldsTests.SetChoice(dialogue, new RuleCondition(ConditionKind.HasItem, Id));
            AssetDatabase.CreateAsset(dialogue, folder + "/Talk.asset");
            using var data = new SerializedObject(game.ContentConfig);
            var list = data.FindProperty("dialogues");
            list.arraySize = 1;
            list.GetArrayElementAtIndex(0).objectReferenceValue = dialogue;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.IsTrue(EditorSceneManager.SaveScene(garden));
            EditorSceneManager.CloseScene(garden, true);
        }

        [TearDown]
        public void Cleanup()
        {
            index.Cancel();
            if (garden.isLoaded) EditorSceneManager.CloseScene(garden, true);
            if (kitchen.isLoaded) EditorSceneManager.CloseScene(kitchen, true);
            AssetDatabase.DeleteAsset(folder);
        }

        UsageRow[] Find(ReferenceKind kind) => index.Find(new ReferenceKey(game.GameId, kind, Id))
            .Where(r => r.Role == UsageRole.Direct).ToArray();

        void Scan()
        {
            index.Begin(game, "workspace");
            while (index.Running) index.Tick(index.Generation);
        }

        [Test]
        public void ClosedLiveAndDirtyScenesReplaceTheirRows()
        {
            int previews = EditorSceneManager.previewSceneCount;
            var selection = Selection.activeObject;
            var active = SceneManager.GetActiveScene();
            Scan();
            Assert.IsTrue(index.Complete, index.Status);
            Assert.AreEqual(previews, EditorSceneManager.previewSceneCount);
            Assert.AreEqual(selection, Selection.activeObject);
            Assert.AreEqual(active, SceneManager.GetActiveScene());
            Assert.IsFalse(kitchen.isDirty);
            var fields = Find(ReferenceKind.Item).Select(r => r.Location).ToArray();
            CollectionAssert.AreEquivalent(new[] { "give", game.ContentConfig.Dialogues[0].Nodes[0].Choices[0]
                .Conditions[0].ConditionId, AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset")
                .TriggerBindings[0].Rules[0].Conditions[0].ConditionId }, fields.Select(f => f.MemberId));
            Assert.AreEqual(2, Find(ReferenceKind.Flag).Length);
            Assert.AreEqual(1, Find(ReferenceKind.AudioCue).Length);
            Assert.AreEqual(1, Find(ReferenceKind.Dialogue).Length);
            var music = index.Find(new ReferenceKey(game.GameId, ReferenceKind.AudioCue, "gardenMusic"))
                .Single(r => r.Role == UsageRole.Direct);
            Assert.AreEqual("profiles.music", music.Location.Field);
            Assert.Throws<ArgumentException>(() => index.Find(new ReferenceKey(game.GameId, ReferenceKind.Item, "")));
            foreach (var kind in new[] { ReferenceKind.Item, ReferenceKind.Flag, ReferenceKind.AudioCue, ReferenceKind.Dialogue })
                Assert.AreEqual(1, index.Find(new ReferenceKey(game.GameId, kind, Id)).Count(r => r.Role == UsageRole.Definition));
            Assert.IsEmpty(index.Find(new ReferenceKey(GameId.New(), ReferenceKind.Item, Id)));
            garden = EditorSceneManager.OpenScene(folder + "/Garden.unity", OpenSceneMode.Additive);
            Scan();
            CollectionAssert.AreEquivalent(fields, Find(ReferenceKind.Item).Select(r => r.Location));
            var lamp = garden.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<ObjectBinding>(true))
                .Single(b => b.name == "Lamp");
            var copy = UnityEngine.Object.Instantiate(lamp, lamp.transform.parent);
            JsonUtility.FromJsonOverwrite("{\"instanceId\":\"" + Guid.NewGuid().ToString("N") + "\"}",
                copy.GetComponent<AdventureObjectIdentity>());
            EditorSceneManager.MarkSceneDirty(garden);
            Scan();
            var shared = Find(ReferenceKind.Item).Where(r => r.Location.MemberId == "give").ToArray();
            Assert.AreEqual(2, shared.Length);
            Assert.AreEqual(1, shared.Select(r => r.Location).Distinct().Count());
            Assert.AreEqual(2, shared.Select(r => r.Context.OwnerId).Distinct().Count());
            Assert.IsTrue(index.Rows.Any(r => r.Error == "OWNER_MISMATCH"));
            UnityEngine.Object.DestroyImmediate(copy.gameObject);
            UnityEngine.Object.DestroyImmediate(lamp.gameObject);
            Scan();
            Assert.AreEqual(2, Find(ReferenceKind.Item).Length);
            Assert.IsTrue(garden.isDirty);
            EditorSceneManager.CloseScene(garden, true);
            AssetDatabase.ImportAsset(folder + "/Garden.unity", ImportAssetOptions.ForceUpdate);
            Scan();
            Assert.AreEqual(3, Find(ReferenceKind.Item).Length);
            Assert.AreEqual(previews, EditorSceneManager.previewSceneCount);
        }

        [Test]
        public void CancellationFailureAndRetryCannotPublishLateResults()
        {
            index.Begin(game, "workspace");
            long token = index.Generation;
            index.Tick(token);
            index.Cancel();
            Assert.IsFalse(index.Complete);
            index.Begin(game, "other");
            long revision = index.Revision;
            index.Tick(token);
            Assert.AreEqual(revision, index.Revision);
            Scan();
            var registration = game.Scenes[1];
            game.ReplaceScene(registration, new SceneRegistration(SceneId.New(), registration.UnityGuid, "Wrong"));
            Scan();
            Assert.IsFalse(index.Complete);
            Assert.AreEqual(3, Find(ReferenceKind.Item).Length);
            game.ReplaceScene(game.Scenes[1], new SceneRegistration(registration.SceneId, Guid.NewGuid().ToString("N"), "Lost"));
            Scan();
            Assert.IsFalse(index.Complete);
            game.ReplaceScene(game.Scenes[1], registration);
            Scan();
            Assert.IsTrue(index.Complete, index.Status);
            Assert.AreEqual(3, Find(ReferenceKind.Item).Length);
            index.Invalidate();
            Assert.IsFalse(index.Complete);
        }
    }
}
