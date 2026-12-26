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
