using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class ReferenceFieldsTests
    {
        const string Owner = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        const string Id = "key05";

        [Test]
        public void PickerFiltersCueScopeAndChoiceAndRestoresBrokenValues()
        {
            var config = ScriptableObject.CreateInstance<ContentConfig>();
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            var audio = ScriptableObject.CreateInstance<AudioLibrary>();
            var state = ScriptableObject.CreateInstance<StateDefinitionsAsset>();
            try
            {
                JsonUtility.FromJsonOverwrite(@"{""items"":[{""itemId"":""coin"",""maxStack"":2}],
                    ""flags"":[{""flagId"":""seen""}]}", state);
                JsonUtility.FromJsonOverwrite(@"{""cues"":[{""cueId"":""music""},{""cueId"":""bell"",""category"":2},
                    {""cueId"":""local"",""category"":2,""spatial"":true}]}", audio);
                SetChoice(dialogue, new RuleCondition(ConditionKind.HasItem, "broken"));
                // This choice is conditional. Give the dialogue a guaranteed exit as well.
                using (var graph = new SerializedObject(dialogue))
                {
                    graph.FindProperty("nodes.Array.data[0].canClose").boolValue = true;
                    graph.ApplyModifiedPropertiesWithoutUndo();
                }
                using (var data = new SerializedObject(config))
                {
                    data.FindProperty("stateDefinitions").objectReferenceValue = state;
                    data.FindProperty("audio").objectReferenceValue = audio;
                    var list = data.FindProperty("dialogues");
                    list.arraySize = 1;
                    list.GetArrayElementAtIndex(0).objectReferenceValue = dialogue;
                    data.ApplyModifiedPropertiesWithoutUndo();
                }
                var fields = new ReferenceFields(default);
                fields.Read(dialogue);
                var item = fields.Rows[1];
                CollectionAssert.AreEqual(new[] { "coin" }, ReferencePicker.Options(item, config, null));
                CollectionAssert.AreEqual(new[] { "seen" }, ReferencePicker.Options(fields.Rows[2], config, null));
                Assert.False(ReferencePicker.Apply(dialogue, item, config, null, null));
                Assert.False(ReferencePicker.Apply(dialogue, item, config, null, "seen"));
                Assert.AreEqual("broken", dialogue.Nodes[0].Choices[0].Conditions[0].Operand);
                Undo.IncrementCurrentGroup();
                Assert.True(ReferencePicker.Apply(dialogue, item, config, null, "coin"));
                var after = new ReferenceFields(default);
                after.Read(dialogue);
                Assert.AreEqual(item.Location, after.Rows.Single(r => r.Key.Id == "coin").Location);
                Undo.PerformUndo();
                Assert.AreEqual("broken", dialogue.Nodes[0].Choices[0].Conditions[0].Operand);
                foreach (bool global in new[] { false, true })
                {
                    var reader = new ReferenceFields(default);
                    reader.Members(default, default, Array.Empty<RuleCondition>(), new[] {
                        new RuleAction("audio", ActionKind.PlayAudio, new ActionArgs("bad", globalAfterTransition: global)),
                        new RuleAction("talk", ActionKind.StartDialogue, new ActionArgs("bad")) });
                    CollectionAssert.AreEqual(global ? new[] { "bell" } : new[] { "bell", "local" },
                        ReferencePicker.Options(reader.Rows[0], config, null));
                    CollectionAssert.AreEqual(new[] { Id }, ReferencePicker.Options(reader.Rows[1], config, null));
                    foreach (var row in reader.Rows)
                    {
                        var loc = row.Location;
                        loc.ChoiceId = "pick";
                        Assert.False(ReferencePicker.Supported(new UsageRow(row.Key, loc, row.Context, row.Role, row.Raw, null)));
                    }
                }
            }
            finally
            {
                Undo.ClearUndo(dialogue);
                foreach (var asset in new ScriptableObject[] { config, dialogue, state, audio })
                    UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void DialoguePickerExcludesBrokenGraphsAndDuplicateIds()
        {
            var config = ScriptableObject.CreateInstance<ContentConfig>();
            var first = ScriptableObject.CreateInstance<DialogueDefinition>();
            var second = ScriptableObject.CreateInstance<DialogueDefinition>();
            try
            {
                using var data = new SerializedObject(config);
                var list = data.FindProperty("dialogues");
                list.arraySize = 2;
                list.GetArrayElementAtIndex(0).objectReferenceValue = first;
                list.GetArrayElementAtIndex(1).objectReferenceValue = second;
                data.ApplyModifiedPropertiesWithoutUndo();
                const string valid = @"{""dialogueId"":""talk"",""entryNodeId"":""start"",""nodes"":[
                    {""nodeId"":""start"",""text"":""Hello"",""next"":""End"",""choices"":[]}]}";
                JsonUtility.FromJsonOverwrite(valid, first);
                JsonUtility.FromJsonOverwrite(@"{""dialogueId"":""missingEntry""}", second);
                var fields = new ReferenceFields(default);
                fields.Members(default, default, Array.Empty<RuleCondition>(), new[] {
                    new RuleAction("talk", ActionKind.StartDialogue, new ActionArgs("broken")) });
                CollectionAssert.AreEqual(new[] { "talk" }, ReferencePicker.Options(fields.Rows[0], config, null));
                JsonUtility.FromJsonOverwrite(valid, second);
                Assert.IsEmpty(ReferencePicker.Options(fields.Rows[0], config, null));
            }
            finally
            {
                foreach (var asset in new ScriptableObject[] { config, first, second })
                    UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void AnimationPickerRequiresCurrentSceneAndOwner()
        {
            var folder = "Assets/Picker" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            try
            {
                var game = KitchenGardenFixture.Create(folder, false);
                var index = new UsageIndex();
                index.Begin(game, "picker");
                while (index.Running) index.Tick(index.Generation);
                var row = index.Rows.First(r => r.Key.Kind == ReferenceKind.AnimationCue && r.Role == UsageRole.Direct);
                CollectionAssert.Contains(ReferencePicker.Options(row, game.ContentConfig, index), "OpenDoor", index.Status);
                var other = new ReferenceKey(game.GameId, ReferenceKind.AnimationCue, "OpenDoor", Owner);
                Assert.IsEmpty(ReferencePicker.Options(new UsageRow(other, row.Location, row.Context, row.Role, row.Raw, null),
                    game.ContentConfig, index));
                index.Cancel();
                Assert.IsEmpty(ReferencePicker.Options(row, game.ContentConfig, index));
            }
            finally { AssetDatabase.DeleteAsset(folder); }
        }

        [Test]
        public void EveryKindHasAnExplicitClassification()
        {
            var conditions = new[] { ConditionKind.HasItem, ConditionKind.SelectedItemIs, ConditionKind.FlagEquals,
                ConditionKind.ObjectStateEquals };
            var actions = new[] { ActionKind.GiveItem, ActionKind.ConsumeItem, ActionKind.SetFlag,
                ActionKind.SetObjectState, ActionKind.ShowFeedback, ActionKind.PlayAudio, ActionKind.PlayAnimation,
                ActionKind.LoadScene, ActionKind.StartDialogue };
            CollectionAssert.AreEquivalent(conditions, Enum.GetValues(typeof(ConditionKind)));
            CollectionAssert.AreEquivalent(actions, Enum.GetValues(typeof(ActionKind)));
            var reader = new ReferenceFields(GameId.New());
            var scene = SceneId.New();
            reader.Members(default, new UsageContext { OwnerId = Owner },
                conditions.Select(k => new RuleCondition(k, Id)).ToArray(),
                actions.Select(k => new RuleAction(k.ToString(), k, new ActionArgs(Id, text: Id, scene: scene))).ToArray());
            CollectionAssert.AreEqual(new[] {
                "HasItem:Item:condition.operand", "SelectedItemIs:Item:condition.operand",
                "FlagEquals:Flag:condition.operand", "ObjectStateEquals:Object:condition.operand",
                "GiveItem:Item:action.args.operand", "ConsumeItem:Item:action.args.operand",
                "SetFlag:Flag:action.args.operand", "SetObjectState:Object:action.args.operand",
                "PlayAudio:AudioCue:action.args.operand", "PlayAnimation:Object:action.args.operand",
                "PlayAnimation:AnimationCue:action.args.text", "LoadScene:Scene:action.args.scene.value",
                "StartDialogue:Dialogue:action.args.operand"
            }, reader.Rows.Select(r => $"{r.Location.ExpectedKind}:{r.Key.Kind}:{r.Location.Field}"));
            Assert.That(reader.Rows.Single(r => r.Key.Kind == ReferenceKind.Scene).Raw, Is.EqualTo(scene.ToString()));
            Assert.That(reader.Rows.Single(r => r.Location.MemberId == "SetObjectState").Error, Is.Not.Empty);
        }

        [Test]
        public void ImplicitOwnerScopesCueAndMissingSceneRemainsVisible()
        {
            var reader = new ReferenceFields(GameId.New());
            foreach (var owner in new[] { Owner, Guid.NewGuid().ToString("N") })
                reader.Members(default, new UsageContext { OwnerId = owner }, Array.Empty<RuleCondition>(),
                    new[] { new RuleAction("a", ActionKind.PlayAnimation, new ActionArgs(text: Id)),
                        new RuleAction("b", ActionKind.LoadScene, default) });
            Assert.That(reader.Rows.Count(r => r.Role == UsageRole.Implicit), Is.EqualTo(2));
            Assert.That(reader.Rows.Where(r => r.Key.Kind == ReferenceKind.AnimationCue)
                .Select(r => r.Key).Distinct().Count(), Is.EqualTo(2));
            Assert.That(reader.Rows.Count(r => r.Error == "INVALID_SCENE"), Is.EqualTo(2));
        }

        [Test]
        public void ChoiceUsesStableMemberAndIgnoresLabelProgressAndNext()
        {
            var dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            try
            {
                var condition = new RuleCondition(ConditionKind.HasItem, Id);
                SetChoice(dialogue, condition);
                var reader = new ReferenceFields(GameId.New());
                reader.Read(dialogue);
                CollectionAssert.AreEqual(new[] { UsageRole.Definition, UsageRole.Direct, UsageRole.Direct },
                    reader.Rows.Select(r => r.Role));
                var loc = reader.Rows[1].Location;
                Assert.That((loc.NodeId, loc.ChoiceId, loc.MemberId), Is.EqualTo(("start", "pick", condition.ConditionId)));
                Assert.That(reader.Rows[2].Location.MemberId, Is.EqualTo("effect"));
            }
            finally { UnityEngine.Object.DestroyImmediate(dialogue); }
        }

        internal static void SetChoice(DialogueDefinition dialogue, RuleCondition condition)
        {
            var effect = new RuleAction("effect", ActionKind.SetFlag, new ActionArgs(Id, value: new StateValue(true)));
            JsonUtility.FromJsonOverwrite("{\"dialogueId\":\"key05\",\"entryNodeId\":\"start\",\"nodes\":[{" +
                "\"nodeId\":\"start\",\"text\":\"key05\",\"choices\":[{\"choiceId\":\"pick\",\"label\":\"key05\"," +
                "\"next\":\"End\",\"progressId\":\"key05\",\"conditions\":[" + JsonUtility.ToJson(condition) +
                "],\"effects\":[" + JsonUtility.ToJson(effect) + "]}]}]}", dialogue);
        }

        [Test]
        public void ProfilesBindingsAndHistoryHaveSeparateRoles()
        {
            var audio = ScriptableObject.CreateInstance<AudioLibrary>();
            var migration = ScriptableObject.CreateInstance<ContentMigration>();
            var obj = new GameObject("Lamp");
            try
            {
                JsonUtility.FromJsonOverwrite("{\"profiles\":[{\"music\":\"track\",\"ambience\":\"rain\"},{}]}", audio);
                JsonUtility.FromJsonOverwrite("{\"items\":[{\"fromId\":\"old\",\"toId\":\"key05\"}]}", migration);
                var reader = new ReferenceFields(GameId.New());
                reader.Read(audio);
                reader.Read(migration);
                foreach (var component in new Component[] { obj.AddComponent<ObjectBinding>(),
                    obj.AddComponent<ObjectStateBinding>() })
                {
                    JsonUtility.FromJsonOverwrite("{\"targetId\":\"" + Owner + "\"}", component);
                    reader.Read(component, new UsageContext { OwnerId = Owner });
                }
                CollectionAssert.AreEqual(new[] { "profiles.music", "profiles.ambience" },
                    reader.Rows.Where(r => r.Key.Kind == ReferenceKind.AudioCue).Select(r => r.Location.Field));
                CollectionAssert.AreEqual(new[] { "old", Id }, reader.Rows.Where(r => r.Role == UsageRole.History)
                    .Select(r => r.Raw));
                Assert.That(reader.Rows.Count(r => r.Role == UsageRole.RequiredMirror && r.Raw == Owner), Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(obj);
                UnityEngine.Object.DestroyImmediate(audio);
                UnityEngine.Object.DestroyImmediate(migration);
            }
        }
    }
}
