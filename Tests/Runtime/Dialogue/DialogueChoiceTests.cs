using System;
using NUnit.Framework;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class DialogueChoiceTests
    {
        [Test]
        public void FailedEffectsAreAtomicAndChoiceOnRepeatedNodeUsesNewView()
        {
            var id = SceneId.New();
            var state = new AdventureSessionState(new SessionGate(), new StateCatalog(
                new[] { new ItemDefinition("key", "Key", 1) },
                new[] { new StateDefinition("heard", new StateValue(false)) },
                Array.Empty<ObjectStateDefinition>(), new[] { id }));
            Assert.That(state.Gate.TryBeginNewGame(out var start), Is.True);
            var draft = state.BeginDraft(start);
            draft.SetScene(id);
            Assert.That(state.TryPublish(draft) && state.Gate.TryCommit(start), Is.True);

            var definition = ScriptableObject.CreateInstance<DialogueDefinition>();
            try
            {
                definition.Configure("npc", "entry", new DialogueNode("entry", "NPC", "Ask a question.", null,
                    true, new DialogueChoice("bad", "Take the hint.", "End",
                        effects: new[]
                        {
                            new RuleAction("heard", ActionKind.SetFlag, new ActionArgs("heard", value: new StateValue(true))),
                            new RuleAction("key", ActionKind.ConsumeItem, new ActionArgs("key"))
                        }, progress: "heard"),
                    new DialogueChoice("loop", "Ask again.", "entry"),
                    new DialogueChoice("finish", "Finish the task.", "entry", progress: "finished")));

                bool present = true;
                var session = new DialogueSession(state, new[] { definition }, _ => present);
                var request = new InteractionRequest("npc", InteractionTrigger.Click, null, state.Gate.Read().SceneEpoch);
                Assert.That(session.TryPrepare("npc", out var graph), Is.True);
                Assert.That(state.Gate.TryBeginGameplay(request.SceneEpoch, out var open), Is.True);
                session.Open(graph, request, open);
                Assert.That(state.Gate.TryCommit(open), Is.True);

                var view = session.View;
                var before = state.Snapshot;
                Assert.That(state.Gate.TryBeginGameplay(request.SceneEpoch, out _), Is.False);
                Assert.That(session.TryChoose(view, "bad"), Is.EqualTo(DialogueStatus.Failed));
                Assert.That(state.Snapshot, Is.SameAs(before));
                Assert.That(session.View, Is.SameAs(view));
                Assert.That(session.TryChoose(view, "loop"), Is.EqualTo(DialogueStatus.Advanced));
                Assert.That(session.TryChoose(view, "loop"), Is.EqualTo(DialogueStatus.Stale));

                state.Changed += (_, _) => present = false;
                Assert.That(session.TryChoose(session.View, "finish"), Is.EqualTo(DialogueStatus.Ended));
                Assert.That(state.Snapshot.DialogueProgress["npc"], Is.EqualTo("finished"));
                Assert.That(state.Gate.HasDialogueModal, Is.False);
                Assert.That(session.View, Is.Null);
                Assert.That(state.Gate.TryBeginGameplay(request.SceneEpoch, out var resumed), Is.True);
                state.Gate.TryRollback(resumed);
            }
            finally { UnityEngine.Object.DestroyImmediate(definition); }
        }

        [Test]
        public void ReachableChoiceLoopWithOnlyAGuardedExitIsRejected()
        {
            var definition = ScriptableObject.CreateInstance<DialogueDefinition>();
            try
            {
                definition.Configure("npc", "start",
                    new DialogueNode("start", "NPC", "Hello.", "loop"),
                    new DialogueNode("loop", "NPC", "Ask a question.", null, false,
                        new DialogueChoice("again", "Go back.", "start"),
                        new DialogueChoice("end", "Leave.", "End",
                            new[] { new RuleCondition(ConditionKind.FlagEquals, "heard") })));
                Assert.That(() => new DialogueGraph(definition), Throws.InstanceOf<ArgumentException>().With.Message.Contains("unconditional"));

                definition.Configure("npc", "entry", new DialogueNode("entry", "NPC", "Hello.", "entry", canClose: true));
                Assert.That(() => new DialogueGraph(definition), Throws.Nothing);
            }
            finally { UnityEngine.Object.DestroyImmediate(definition); }
        }

        [Test]
        public void InvalidDefinitionsStayUnavailableWhileOtherSlotsLoad()
        {
            var invalid = ScriptableObject.CreateInstance<DialogueDefinition>();
            var duplicate = ScriptableObject.CreateInstance<DialogueDefinition>();
            var valid = ScriptableObject.CreateInstance<DialogueDefinition>();
            var catalog = ScriptableObject.CreateInstance<GameCatalog>();
            try
            {
                var effect = new RuleAction("same-id", ActionKind.GiveItem, new ActionArgs("key"));
                invalid.Configure("ambiguous", "entry", new DialogueNode("entry", "NPC", "Hello.", null, true,
                    new DialogueChoice("hint", "Get the hint", "End", effects: new[] { effect, effect })));
                Assert.That(() => new DialogueGraph(invalid), Throws.InstanceOf<DialogueGraphError>()
                    .With.Message.Contains("unique effect IDs"));
                duplicate.Configure("ambiguous", "entry", new DialogueNode("entry", "NPC", "Hello.", "End"));
                valid.Configure("valid", "entry", new DialogueNode("entry", "NPC", "Hello.", null, true,
                    new DialogueChoice("hint", "Get the hint", "End", progress: "heard")));

                var id = SceneId.New();
                catalog.SetSnapshot(GameId.New(), 1, "", id, new[] { new GameCatalog.SceneLocation(id, "Kitchen") },
                    new GameCatalog.RuntimeDefinitions(null, Array.Empty<GameCatalog.ObjectStateRecord>(), Array.Empty<ObjectRuleSet>()),
                    dialogueDefinitions: new[] { null, invalid, duplicate, valid });
                var state = catalog.CreateStateCatalog();
                var session = new DialogueSession(new AdventureSessionState(new SessionGate(), state), catalog.Dialogues);
                Assert.That(session.TryPrepare("ambiguous", out _), Is.False);
                Assert.That(session.TryPrepare("valid", out _), Is.True);

                var save = new SaveEnvelope(catalog.GameId, 1, DateTimeOffset.UnixEpoch, id,
                    new(), new(), new(), new() { ["valid"] = "heard" });
                var preflight = new SavePreflight(catalog, state);
                SaveEnvelopeCodec.Write(save, out var bytes, out _);
                Assert.That(preflight.Read(bytes, out _, out var snapshot, out var error), Is.EqualTo(SaveStatus.Loaded), error);
                Assert.That(snapshot.DialogueProgress["valid"], Is.EqualTo("heard"));

                save.DialogueProgress["ambiguous"] = "heard";
                SaveEnvelopeCodec.Write(save, out bytes, out _);
                Assert.That(preflight.Read(bytes, out _, out snapshot, out error), Is.EqualTo(SaveStatus.MissingContent));
                Assert.That(snapshot, Is.Null);
                Assert.That(error, Does.Contain("SAVE_DIALOGUE_PROGRESS_INVALID: ambiguous"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(catalog);
                UnityEngine.Object.DestroyImmediate(invalid);
                UnityEngine.Object.DestroyImmediate(duplicate);
                UnityEngine.Object.DestroyImmediate(valid);
            }
        }

#if UNITY_EDITOR
        [Test]
        public void ContentMigrationRenamesDialogueAndProgressTogether()
        {
            var definition = ScriptableObject.CreateInstance<DialogueDefinition>();
            var migration = ScriptableObject.CreateInstance<ContentMigration>();
            var catalog = ScriptableObject.CreateInstance<GameCatalog>();
            try
            {
                definition.Configure("npc", "entry", new DialogueNode("entry", "NPC", "Hello.", null, true,
                    new DialogueChoice("hint", "Hint", "End", progress: "heard")));
                using var serialized = new SerializedObject(migration);
                var mappings = serialized.FindProperty("dialogueProgress");
                mappings.arraySize = 1;
                var row = mappings.GetArrayElementAtIndex(0);
                row.FindPropertyRelative("fromDialogueId").stringValue = "old-npc";
                row.FindPropertyRelative("fromProgressId").stringValue = "old-hint";
                row.FindPropertyRelative("toDialogueId").stringValue = "npc";
                row.FindPropertyRelative("toProgressId").stringValue = "heard";
                serialized.ApplyModifiedPropertiesWithoutUndo();

                var id = SceneId.New();
                catalog.SetSnapshot(GameId.New(), 2, "", id, new[] { new GameCatalog.SceneLocation(id, "Kitchen") },
                    new GameCatalog.RuntimeDefinitions(null, Array.Empty<GameCatalog.ObjectStateRecord>(), Array.Empty<ObjectRuleSet>()),
                    migrationSteps: new[] { new ContentMigrationStep(1, 2, migration) }, dialogueDefinitions: new[] { definition });
                var save = new SaveEnvelope(catalog.GameId, 1, DateTimeOffset.UnixEpoch, id,
                    new(), new(), new(), new() { ["old-npc"] = "old-hint" });
                var preflight = new SavePreflight(catalog, catalog.CreateStateCatalog());
                Assert.That(SaveEnvelopeCodec.Write(save, out var bytes, out _), Is.EqualTo(SaveStatus.Saved));
                Assert.That(preflight.Read(bytes, out var metadata, out var snapshot, out var error),
                    Is.EqualTo(SaveStatus.Loaded), error);
                Assert.That(metadata.Value.ContentVersion, Is.EqualTo(1));
                Assert.That(snapshot.DialogueProgress["npc"], Is.EqualTo("heard"));

                save.DialogueProgress["old-npc"] = "unknown";
                SaveEnvelopeCodec.Write(save, out bytes, out _);
                Assert.That(preflight.Read(bytes, out _, out snapshot, out error), Is.EqualTo(SaveStatus.MissingContent));
                Assert.That(snapshot, Is.Null);
                Assert.That(error, Does.Contain("SAVE_DIALOGUE_PROGRESS_INVALID"));

                mappings.arraySize = 2;
                var alternative = mappings.GetArrayElementAtIndex(1);
                alternative.FindPropertyRelative("fromDialogueId").stringValue = "old-npc";
                alternative.FindPropertyRelative("fromProgressId").stringValue = "older-hint";
                alternative.FindPropertyRelative("toDialogueId").stringValue = "npc";
                alternative.FindPropertyRelative("toProgressId").stringValue = "heard";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(migration.IsValid(), Is.True);
                alternative.FindPropertyRelative("fromDialogueId").stringValue = "other-npc";
                serialized.ApplyModifiedPropertiesWithoutUndo();
                Assert.That(migration.IsValid(), Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(catalog);
                UnityEngine.Object.DestroyImmediate(migration);
                UnityEngine.Object.DestroyImmediate(definition);
            }
        }
#endif
    }
}
