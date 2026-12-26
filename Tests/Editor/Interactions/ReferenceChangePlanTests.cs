using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal abstract class ReferenceChangeFixture
    {
        internal string folder;
        internal GameConfig game;
        internal CanvasWorkspace workspace;
        internal UsageIndex index;
        internal string door;

        [SetUp]
        public void Setup()
        {
            folder = "Assets/DA2Links_" + Guid.NewGuid().ToString("N");
            game = KitchenGardenFixture.Create(folder);
            door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset").OwnerObjectId;
            workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(game, folder);
            AssetDatabase.CreateAsset(workspace, folder + "/Workspace.asset");
            workspace.Reconcile(folder);
            workspace.CommitObjectLayout(game.Scenes[0].UnityGuid, door, new Rect(30, 40, 220, 120));
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            ReferenceFieldsTests.SetChoice(dialogue, new RuleCondition(ConditionKind.HasItem, "brassKey"));
            AssetDatabase.CreateAsset(dialogue, folder + "/Talk.asset");
            using var data = new SerializedObject(game.ContentConfig);
            var list = data.FindProperty("dialogues");
            list.arraySize = 1;
            list.GetArrayElementAtIndex(0).objectReferenceValue = dialogue;
            data.ApplyModifiedPropertiesWithoutUndo();
            index = ReferenceChangePlan.Scan(workspace);
            Assert.IsTrue(index.Complete, index.Status);
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var name in new[] { "Kitchen", "Garden" })
            {
                var scene = SceneManager.GetSceneByPath(folder + "/" + name + ".unity");
                if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
            }
            AssetDatabase.DeleteAsset(folder);
        }

        internal ReferenceKey Key(ReferenceKind kind) => new(game.GameId, kind, kind switch
        {
            ReferenceKind.Item => "brassKey", ReferenceKind.Flag => "heardHint",
            ReferenceKind.AudioCue => "gardenMusic", ReferenceKind.Scene => game.EntrySceneId.ToString(),
            ReferenceKind.Object => door, _ => "key05"
        });

    }

    internal sealed class ReferenceChangePlanTests : ReferenceChangeFixture
    {
        [Test]
        public void DestinationPickerKeepsLocalIdsScopedAcrossReorderReplaceAndUndo()
        {
            var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            var garden = game.Scenes[1];
            var scene = EditorSceneManager.OpenScene(folder + "/Garden.unity", OpenSceneMode.Additive);
            var entry = scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
            var east = ObjectFactory.CreateGameObject(scene, HideFlags.None, "East");
            east.transform.SetParent(entry.GameplayRoot.transform);
            using var data = new SerializedObject(entry);
            var point = SceneEntryInspector.AddPoint(data.FindProperty("points"));
            point.FindPropertyRelative("label").stringValue = "East";
            point.FindPropertyRelative("cameraAnchor").objectReferenceValue = east.transform;
            string id = point.FindPropertyRelative("id").stringValue;
            data.ApplyModifiedProperties();
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            EditorSceneManager.CloseScene(scene, true);
            var options = RuleAuthoring.PointOptions(game, game.EntrySceneId, garden.SceneId);
            Assert.That(options[id], Is.EqualTo("East"));
            Assert.That(RuleAuthoring.PointOptions(game, garden.SceneId, garden.SceneId), Is.Empty);
            Assert.That(SceneDetails.Read(workspace, garden.UnityGuid).Devices.Any(d =>
                d.Kind == "Destination" && d.Status.Contains("East")), Is.True);

            var rule = set.TriggerBindings[0].Rules[0];
            string actionId = rule.Actions[2].ActionId;
            GameplayPort Port() => new(set, rule.RuleId, actionId, CanvasNodeKind.Scene);
            var original = Port();
            Assert.That(RuleAuthoring.SetPoint(original, game, game.EntrySceneId, id), Is.True);
            Assert.That(RuleAuthoring.SetPoint(original, game, game.EntrySceneId, ""), Is.False);
            Assert.That(RuleAuthoring.SetPoint(Port(), game, game.EntrySceneId, "missing"), Is.False);
            var scan = ReferenceChangePlan.Scan(workspace);
            var key = new ReferenceKey(game.GameId, ReferenceKind.Scene, garden.SceneId.ToString());
            var row = scan.Find(key).Single(r => r.Location.MemberId == actionId);
            var plan = ReferenceChangePlan.Prepare(workspace, scan, key, game.EntrySceneId.ToString(), selected: new[] { row.Location });
            Assert.That(plan.Blocker, Does.Contain("point"));
            Assert.That(RuleAuthoring.SetPoint(Port(), game, game.EntrySceneId, ""), Is.True);
            scan = ReferenceChangePlan.Scan(workspace);
            plan = ReferenceChangePlan.Prepare(workspace, scan, key, game.EntrySceneId.ToString(), selected: new[] { row.Location });
            Assert.That(plan.Blocker, Is.Null);
            Assert.That(ReferenceChangeCommand.Apply(plan, false).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(set.TriggerBindings[0].Rules[0].Actions[2].Args.Scene, Is.EqualTo(game.EntrySceneId));
            Undo.PerformUndo();
            Assert.That(RuleAuthoring.SetPoint(Port(), game, game.EntrySceneId, id), Is.True);
            RuleAuthoring.Edit(set, "Move", triggers => triggers.GetArrayElementAtIndex(0)
                .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("actions").MoveArrayElement(2, 1));
            ActionArgs Args() => set.TriggerBindings[0].Rules[0].Actions[1].Args;
            Assert.That(Args().DestinationPointId, Is.EqualTo(id));
            Assert.That(GameplayLinks.Change(Port(), LinkDecision.Replace, game, game.EntrySceneId.ToString()).Status,
                Is.EqualTo(CommandStatus.Success));
            Assert.That(Args().DestinationPointId, Is.Empty);
            Undo.PerformUndo();
            Assert.That(Args().Scene, Is.EqualTo(garden.SceneId));
            Assert.That(Args().DestinationPointId, Is.EqualTo(id));
        }

        [Test]
        public void MovingAnAnimationToAnObjectWithoutItsCueIsBlocked()
        {
            var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            var pickup = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
            using var data = new SerializedObject(set);
            var actions = data.FindProperty("triggerBindings").GetArrayElementAtIndex(1)
                .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("actions");
            foreach (SerializedProperty action in actions)
                if (action.FindPropertyRelative("kind").intValue == (int)ActionKind.PlayAnimation)
                    action.FindPropertyRelative("args.operand").stringValue = door;
            data.ApplyModifiedPropertiesWithoutUndo();
            var scan = ReferenceChangePlan.Scan(workspace);
            var key = Key(ReferenceKind.Object);
            var use = scan.Find(key).Single(r => r.Location.ExpectedKind == "PlayAnimation");
            var plan = ReferenceChangePlan.Prepare(workspace, scan, key, pickup.OwnerObjectId, selected: new[] { use.Location });
            Assert.That(plan.Blocker, Does.Contain("animation"));
        }

        [Test]
        public void PreviewRequiresCompleteUniqueEditableSources()
        {
            int undo = Undo.GetCurrentGroup();
            bool dirty = EditorUtility.IsDirty(game);
            foreach (var kind in new[] { ReferenceKind.Scene, ReferenceKind.Object, ReferenceKind.Item,
                ReferenceKind.AudioCue, ReferenceKind.Flag, ReferenceKind.Dialogue })
            {
                var plan = ReferenceChangePlan.Prepare(workspace, index, Key(kind), Guid.NewGuid().ToString("N"),
                    unpublished: true);
                Assert.IsNull(plan.Blocker, kind + " " + plan.Blocker);
                Assert.AreEqual(1, plan.Patches.Count(r => r.Role == UsageRole.Definition));
                Assert.IsFalse(plan.Patches.Any(r => r.Role is UsageRole.Implicit or UsageRole.History));
                if (kind == ReferenceKind.AudioCue)
                    CollectionAssert.AreEquivalent(new[] { "cues.cueId", "profiles.music" }, plan.Patches.Select(r => r.Location.Field));
            }
            Assert.AreEqual(undo, Undo.GetCurrentGroup());
            Assert.AreEqual(dirty, EditorUtility.IsDirty(game));
            foreach (string invalid in new[] { " ", "invalid", door.ToUpperInvariant() })
                Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, Key(ReferenceKind.Object), invalid, true).Blocker);
            Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, Key(ReferenceKind.AudioCue), "kitchenMusic").Blocker);
            Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, Key(ReferenceKind.Flag), "changed").Blocker);
            index.Invalidate();
            Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, Key(ReferenceKind.Item), "other", true).Blocker);
        }

        [Test]
        public void RetargetOnlyChangesSelectedDirectFields()
        {
            var key = Key(ReferenceKind.AudioCue);
            var field = index.Find(key).Single(r => r.Role == UsageRole.Direct).Location;
            var plan = ReferenceChangePlan.Prepare(workspace, index, key, "kitchenMusic", selected: new[] { field });
            Assert.IsNull(plan.Blocker);
            Assert.AreEqual(field, plan.Patches.Single().Location);
            Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, key, "gardenAmbience", selected: new[] { field }).Blocker);
            Assert.NotNull(ReferenceChangePlan.Prepare(workspace, index, key, "kitchenMusic",
                selected: Array.Empty<FieldLocator>()).Blocker);
        }
    }
}
