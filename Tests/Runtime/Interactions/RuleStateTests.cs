using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class RuleStateTests
    {
        private readonly SceneId kitchen = SceneId.New();
        private readonly SceneId garden = SceneId.New();
        private AdventureSessionState state;

        [SetUp]
        public void StartSession()
        {
            var catalog = new StateCatalog(new[] { new ItemDefinition("key", "Brass Key", 2) },
                new[] { new StateDefinition("open", new StateValue(false)) },
                new[] { Door("firstDoor"), Door("otherDoor") }, new[] { kitchen, garden });
            state = new AdventureSessionState(new SessionGate(), catalog);
            Assert.That(state.Gate.TryBeginNewGame(out var operation), Is.True);
            var draft = state.BeginDraft(operation);
            Assert.That(draft.SetScene(kitchen), Is.EqualTo(StateMutation.Success));
            Assert.That(state.TryPublish(draft), Is.True);
            Assert.That(state.Gate.TryCommit(operation), Is.True);
        }

        [Test]
        public void StackBoundariesAndSparseObjectOverridesAreAtomic()
        {
            Assert.That(state.Snapshot.Quantity("key"), Is.Zero);
            Assert.That(state.Gate.TryBeginGameplay(state.Gate.Read().SceneEpoch, out var operation), Is.True);
            var draft = state.BeginDraft(operation);
            Assert.That(draft.Give("key", 1), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.Give("key", 1), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.Give("key", 1), Is.EqualTo(StateMutation.StackLimit));
            Assert.That(state.TryPublish(draft), Is.False);
            Assert.That(state.Gate.TryRollback(operation), Is.True);
            Assert.That(state.Snapshot.Quantity("key"), Is.Zero);

            Assert.That(state.Gate.TryBeginGameplay(state.Gate.Read().SceneEpoch, out operation), Is.True);
            draft = state.BeginDraft(operation);
            Assert.That(draft.Give("key", 2), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.SetObject("otherDoor", new ObjectStateKey("Unlocked")), Is.EqualTo(StateMutation.Success));
            Assert.That(state.TryPublish(draft), Is.True);
            Assert.That(state.TryPublish(draft), Is.False);
            Assert.That(state.Gate.TryCommit(operation), Is.True);
            var original = state.Snapshot;
            Assert.That(state.TrySelect("key"), Is.True);

            int notifications = 0;
            state.Changed += (snapshot, selection) =>
            {
                notifications++;
                Assert.That(selection.CurrentItemId, Is.Null);
                Assert.That(snapshot.Quantity("key"), Is.Zero);
                Assert.That(state.TrySelect(null), Is.False);
            };
            Assert.That(state.Gate.TryBeginGameplay(state.Gate.Read().SceneEpoch, out operation), Is.True);
            draft = state.BeginDraft(operation);
            Assert.That(draft.Consume("key", 1), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.Consume("key", 1), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.SetScene(garden), Is.EqualTo(StateMutation.Success));
            Assert.That(state.TryPublish(draft), Is.True);
            Assert.That(state.Gate.TryCommit(operation, true), Is.True);
            Assert.That(notifications, Is.EqualTo(1));
            Assert.That(state.Snapshot.Revision, Is.EqualTo(original.Revision + 1));
            Assert.That(original.Quantity("key"), Is.EqualTo(2));
            Assert.That(state.Snapshot.TryGetObject("firstDoor", out var first), Is.True);
            Assert.That(first.ToString(), Is.EqualTo("Locked"));
            Assert.That(state.Snapshot.TryGetObject("otherDoor", out var other), Is.True);
            Assert.That(other.ToString(), Is.EqualTo("Unlocked"));
        }

        [TestCase("key", 0, StateMutation.InvalidQuantity)]
        [TestCase("key", -1, StateMutation.InvalidQuantity)]
        [TestCase("key", int.MaxValue, StateMutation.StackLimit)]
        [TestCase("unknown", 1, StateMutation.InvalidOperand)]
        public void InvalidQuantityOrIdRejectsTheEntireDraft(string item, int quantity, StateMutation expected)
        {
            var before = state.Snapshot;
            Assert.That(state.Gate.TryBeginGameplay(state.Gate.Read().SceneEpoch, out var token), Is.True);
            var draft = state.BeginDraft(token);
            Assert.That(draft.SetFlag("open", new StateValue(true)), Is.EqualTo(StateMutation.Success));
            Assert.That(draft.Give(item, quantity), Is.EqualTo(expected));
            Assert.That(state.TryPublish(draft), Is.False);
            Assert.That(state.Snapshot, Is.SameAs(before));
        }

        [Test]
        public void DestinationPointIsCapturedOnlyWhenChangingScenes()
        {
            var runner = new InteractionRunner(state);
            long epoch = state.Gate.Read().SceneEpoch;
            var request = new InteractionRequest("door", InteractionTrigger.Click, null, epoch);
            TriggerBinding Load(SceneId scene, string point) => new(InteractionTrigger.Click, null,
                Rule("enter", new RuleAction("visit", ActionKind.LoadScene, new ActionArgs(scene: scene, destinationPointId: point))));
            var set = Rules("door", Load(kitchen, "west"));
            try
            {
                Assert.AreEqual(InteractionStatus.Failed, runner.TryInteract(request, set).Status);
                Write(set, "door", Load(kitchen, ""));
                Assert.AreEqual(InteractionStatus.Committed, runner.TryInteract(request, set).Status);
                Assert.AreEqual(epoch, state.Gate.Read().SceneEpoch);
                Write(set, "door", Load(garden, "west"));
                var plan = runner.TryInteract(request, set);
                Write(set, "door", Load(garden, "east"));
                Assert.AreEqual(InteractionStatus.Accepted, plan.Status);
                Assert.AreEqual("west", plan.DestinationPointId);
                runner.CompleteTransition(plan, false);
            }
            finally { Object.DestroyImmediate(set); }
        }

        [Test]
        public void FirstMatchKeepsTheGateAndRollsBackWhenTheLastActionFails()
        {
            var set = Rules("door", new TriggerBinding(InteractionTrigger.Click, "Closed",
                Rule("first", new RuleAction("give", ActionKind.GiveItem, new ActionArgs("key", 1)),
                    new RuleAction("load", ActionKind.LoadScene, new ActionArgs(scene: garden))),
                Rule("second", new RuleAction("flag", ActionKind.SetFlag, new ActionArgs("open", value: new StateValue(true))))));
            try
            {
                var runner = new InteractionRunner(state);
                long epoch = state.Gate.Read().SceneEpoch;
                var request = new InteractionRequest("door", InteractionTrigger.Click, null, epoch);
                var before = state.Snapshot;
                var plan = runner.TryInteract(request, set);
                Assert.That(plan.Status, Is.EqualTo(InteractionStatus.Accepted));
                Assert.That(plan.RuleId, Is.EqualTo("first"));
                Assert.That(plan.Candidate.Quantity("key"), Is.EqualTo(1));
                for (int i = 0; i < 19; i++)
                    Assert.That(runner.TryInteract(request, set).Status, Is.EqualTo(InteractionStatus.Busy));
                Assert.That(runner.CompleteTransition(plan, false).Status, Is.EqualTo(InteractionStatus.Failed));
                Assert.That(state.Snapshot, Is.SameAs(before));
                Assert.That(runner.CompleteTransition(plan, true).Status, Is.EqualTo(InteractionStatus.InvalidRequest));

                Write(set, "door", new TriggerBinding(InteractionTrigger.Click, null,
                    Rule("first", new RuleAction("give", ActionKind.GiveItem, new ActionArgs("key", 1)),
                        new RuleAction("bad", ActionKind.SetFlag, new ActionArgs("open", value: new StateValue(1)))),
                    Rule("second", new RuleAction("give", ActionKind.GiveItem, new ActionArgs("key", 1)))));
                var failure = runner.TryInteract(request, set);
                Assert.That(failure.Status, Is.EqualTo(InteractionStatus.Failed));
                Assert.That(failure.RuleId, Is.EqualTo("first"));
                Assert.That(failure.ActionId, Is.EqualTo("bad"));
                Assert.That(state.Snapshot, Is.SameAs(before));
            }
            finally { Object.DestroyImmediate(set); }
        }

        [Test]
        public void ClosingFromASnapshotObserverPreservesCommitAndDropsTheCue()
        {
            var set = Rules("door", new TriggerBinding(InteractionTrigger.Click, null,
                Rule("collect", new RuleAction("give", ActionKind.GiveItem, new ActionArgs("key", 1)),
                    new RuleAction("feedback", ActionKind.ShowFeedback, new ActionArgs(text: "Collected")))));
            try
            {
                int cues = 0;
                state.Changed += (_, _) => state.Gate.Close();
                var runner = new InteractionRunner(state, (_, _) => cues++);
                var result = runner.TryInteract(
                    new InteractionRequest("door", InteractionTrigger.Click, null, state.Gate.Read().SceneEpoch), set);

                Assert.That(state.Snapshot.Quantity("key"), Is.EqualTo(1));
                Assert.That(state.Gate.Read().Status, Is.EqualTo(SessionStatus.Closed));
                Assert.That(cues, Is.Zero);
                Assert.That(result.Status, Is.EqualTo(InteractionStatus.Committed));
            }
            finally { Object.DestroyImmediate(set); }
        }

        [Test]
        public void KeyPuzzleKeepsCollectedAndUnlockedAcrossSceneCommits()
        {
            var pickup = Rules("pickup", new TriggerBinding(InteractionTrigger.Click, null,
                new InteractionRule("collect", true, new[] { new RuleCondition(ConditionKind.FlagEquals, "open", new StateValue(false)) },
                    new[]
                    {
                        new RuleAction("give", ActionKind.GiveItem, new ActionArgs("key", 1)),
                        new RuleAction("collected", ActionKind.SetFlag, new ActionArgs("open", value: new StateValue(true)))
                    })));
            var door = Rules("firstDoor", new TriggerBinding(InteractionTrigger.Click, "Door is locked",
                new InteractionRule("enter", true, new[] { new RuleCondition(ConditionKind.ObjectStateEquals,
                    objectState: new ObjectStateKey("Unlocked")) },
                    new[] { new RuleAction("visit", ActionKind.LoadScene, new ActionArgs(scene: garden)) })),
                new TriggerBinding(InteractionTrigger.UseItem, null, new InteractionRule("unlock", true,
                    new[]
                    {
                        new RuleCondition(ConditionKind.SelectedItemIs, "key"),
                        new RuleCondition(ConditionKind.HasItem, "key"),
                        new RuleCondition(ConditionKind.ObjectStateEquals, objectState: new ObjectStateKey("Locked"))
                    }, new[]
                    {
                        new RuleAction("consume", ActionKind.ConsumeItem, new ActionArgs("key", 1)),
                        new RuleAction("opened", ActionKind.SetObjectState, new ActionArgs(objectState: new ObjectStateKey("Unlocked")))
                    })));
            var gate = Rules("return", new TriggerBinding(InteractionTrigger.Click, null,
                Rule("return", new RuleAction("return", ActionKind.LoadScene, new ActionArgs(scene: kitchen)))));
            var feedback = new System.Collections.Generic.List<string>();
            var runner = new InteractionRunner(state, (cue, _) => feedback.Add(cue.Args.Text));
            InteractionResult Run(ObjectRuleSet set, string item = null) => runner.TryInteract(
                new InteractionRequest(set.OwnerObjectId, item == null ? InteractionTrigger.Click : InteractionTrigger.UseItem,
                    item, state.Gate.Read().SceneEpoch), set);
            try
            {
                Assert.That(Run(door).Status, Is.EqualTo(InteractionStatus.NoMatch));
                Assert.That(feedback, Is.EqualTo(new[] { "Door is locked" }));
                Assert.That(Run(pickup).Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(Run(pickup).Status, Is.EqualTo(InteractionStatus.NoMatch));
                Assert.That(state.Snapshot.Quantity("key"), Is.EqualTo(1));
                Assert.That(state.TrySelect("key"), Is.True);
                Assert.That(Run(door, "key").Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(state.Snapshot.Quantity("key"), Is.Zero);
                Assert.That(state.Selection.CurrentItemId, Is.Null);

                var outbound = Run(door);
                Assert.That(outbound.Destination, Is.EqualTo(garden));
                long oldEpoch = state.Gate.Read().SceneEpoch;
                Assert.That(runner.CompleteTransition(outbound, true).Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(state.Gate.Read().SceneEpoch, Is.GreaterThan(oldEpoch));
                Assert.That(state.Snapshot.SceneId, Is.EqualTo(garden));
                var inbound = Run(gate);
                Assert.That(inbound.Destination, Is.EqualTo(kitchen));
                Assert.That(runner.CompleteTransition(inbound, true).Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(state.Snapshot.SceneId, Is.EqualTo(kitchen));
                Assert.That(state.Snapshot.TryGetObject("firstDoor", out var unlocked), Is.True);
                Assert.That(unlocked.ToString(), Is.EqualTo("Unlocked"));
                Assert.That(Run(pickup).Status, Is.EqualTo(InteractionStatus.NoMatch));
            }
            finally
            {
                Object.DestroyImmediate(pickup);
                Object.DestroyImmediate(door);
                Object.DestroyImmediate(gate);
            }
        }

        private static ObjectStateDefinition Door(string id) =>
            new(id, new ObjectStateKey("Locked"), new[] { new ObjectStateKey("Unlocked") });

        internal static InteractionRule Rule(string id, params RuleAction[] actions) =>
            new(id, true, Array.Empty<RuleCondition>(), actions);

        internal static ObjectRuleSet Rules(string owner, params TriggerBinding[] bindings)
        {
            var set = ScriptableObject.CreateInstance<ObjectRuleSet>();
            Write(set, owner, bindings);
            return set;
        }

        private static void Write(ObjectRuleSet set, string owner, params TriggerBinding[] bindings) =>
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RuleFixture
            {
                ruleSetId = Guid.NewGuid().ToString("N"),
                ownerObjectId = owner,
                triggerBindings = bindings
            }), set);

        [Serializable]
        private sealed class RuleFixture
        {
            public string ruleSetId;
            public string ownerObjectId;
            public TriggerBinding[] triggerBindings;
        }
    }
}
