using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using static DA2.AdventureFramework.Editor.RuleFlowProjection;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class RuleFlowProjectionTests
    {
        readonly SceneId kitchen = SceneId.New(), garden = SceneId.New();
        ObjectRuleSet set;
        DialogueDefinition dialogue;
        DialogueSession session;
        AdventureSessionState state;
        InteractionRunner runner;
        Step[] steps;
        readonly List<string> cues = new();

        [SetUp]
        public void Start()
        {
            cues.Clear();
            var catalog = new StateCatalog(new[] { new ItemDefinition("key", "Key", 1) },
                Array.Empty<StateDefinition>(), Array.Empty<ObjectStateDefinition>(), new[] { kitchen, garden });
            state = new AdventureSessionState(new SessionGate(), catalog);
            Assert.True(state.Gate.TryBeginNewGame(out var operation));
            var draft = state.BeginDraft(operation);
            draft.SetScene(kitchen);
            Assert.True(state.TryPublish(draft));
            Assert.True(state.Gate.TryCommit(operation));
            set = ScriptableObject.CreateInstance<ObjectRuleSet>();
            dialogue = ScriptableObject.CreateInstance<DialogueDefinition>();
            runner = new InteractionRunner(state, (cue, _) => cues.Add(cue.Args.Text));
        }

        [TearDown]
        public void Cleanup()
        {
            UnityEngine.Object.DestroyImmediate(set);
            UnityEngine.Object.DestroyImmediate(dialogue);
        }

        static RuleAction Give => new("give", ActionKind.GiveItem, new ActionArgs("key"));
        static InteractionRule Rule(string id, params RuleAction[] actions) =>
            new(id, true, Array.Empty<RuleCondition>(), actions);

        InteractionResult Run(params InteractionRule[] rules)
        {
            var binding = new TriggerBinding(InteractionTrigger.Click, "locked", rules);
            JsonUtility.FromJsonOverwrite(@"{""ownerObjectId"":""door"",""ruleSetId"":""set"",""triggerBindings"":[" +
                JsonUtility.ToJson(binding) + "]}", set);
            var before = JsonUtility.ToJson(set);
            steps = Read(set, InteractionTrigger.Click, kitchen).ToArray();
            Assert.AreEqual(before, JsonUtility.ToJson(set));
            var result = runner.TryInteract(new InteractionRequest("door", InteractionTrigger.Click, null,
                state.Gate.Read().SceneEpoch), set);
            if (result.RuleId != null) Assert.True(steps.Any(s => s.Source.RuleId == result.RuleId));
            if (result.ActionId != null) Assert.True(steps.Any(s => s.Source.MemberId == result.ActionId));
            return result;
        }

        [Test]
        public void AllConditionsAreCheckedBeforeTheFalseBranch()
        {
            var result = Run(new InteractionRule("bad", true, new[] { new RuleCondition(ConditionKind.HasItem, "key"),
                new RuleCondition(ConditionKind.HasItem, "invalid") }, new[] { Give }), Rule("later", Give));
            Assert.AreEqual((InteractionStatus.Failed, "bad"), (result.Status, result.RuleId));
            Assert.AreEqual(2, steps.TakeWhile(s => s.Kind != Role.Gate).Count(s =>
                s.Kind == Role.Condition && s.Outcome.Contains("Invalid → Failed")));
            StringAssert.Contains("False → Rule 2", steps.First(s => s.Kind == Role.Gate).Outcome);
            Assert.Zero(state.Snapshot.Quantity("key"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DisabledRulesFirstMatchAndFallback(bool match)
        {
            var rules = new List<InteractionRule> { new("off", false, Array.Empty<RuleCondition>(), new[] { Give }),
                new("skip", true, new[] { new RuleCondition(ConditionKind.HasItem, "key") }, new[] { Give }) };
            if (match) { rules.Add(Rule("winner", Give)); rules.Add(Rule("later", Give)); }
            var result = Run(rules.ToArray());
            Assert.False(steps.Any(s => s.Source.RuleId is "off" or "later"));
            Assert.AreEqual(match ? "winner" : null, result.RuleId);
            Assert.AreEqual(match ? InteractionStatus.Committed : InteractionStatus.NoMatch, result.Status);
            Assert.AreEqual(result.Status, steps.Last().Status);
            if (!match) StringAssert.Contains(cues.Single(), steps.Last().Outcome);
            Assert.AreEqual(match ? 1 : 0, state.Snapshot.Quantity("key"));
        }

        [TestCase(ActionKind.PlayAudio)]
        [TestCase(ActionKind.PlayAnimation)]
        [TestCase(ActionKind.ShowFeedback)]
        [TestCase(ActionKind.StartDialogue)]
        [TestCase(ActionKind.GiveItem)]
        [TestCase(ActionKind.ConsumeItem)]
        public void InvalidArgumentsCannotReachPublish(ActionKind kind)
        {
            var result = Run(Rule("broken", Give, new RuleAction("invalid", kind, new ActionArgs())));
            Assert.AreEqual(InteractionStatus.Failed, result.Status);
            Assert.AreEqual("invalid", result.ActionId);
            Assert.AreEqual(result.Status, steps.Last().Status);
            Assert.AreEqual(result.ActionId, steps.Last().Source.MemberId);
            Assert.False(steps.Any(s => s.Kind == Role.Commit));
            Assert.Zero(state.Snapshot.Quantity("key"));
        }

        [Test]
        public void MiddleFailureDiscardsDraft()
        {
            var result = Run(Rule("bad", Give, new RuleAction("overflow", ActionKind.GiveItem, new ActionArgs("key")),
                new RuleAction("later", ActionKind.ShowFeedback, new ActionArgs(text: "later"))));
            Assert.AreEqual((InteractionStatus.Failed, "bad", "overflow"), (result.Status, result.RuleId, result.ActionId));
            StringAssert.Contains("discard draft", steps.Single(s => s.Source.MemberId == result.ActionId).Outcome);
            Assert.Zero(state.Snapshot.Quantity("key"));
            Assert.IsEmpty(cues);
        }

        [TestCase(true, true, true)]
        [TestCase(true, true, false)]
        [TestCase(true, false, true)]
        [TestCase(false, false, true)]
        public void TransitionPreparationAndCuePolicy(bool change, bool global, bool prepared)
        {
            var result = Run(Rule("load", Give, new RuleAction("sound", ActionKind.PlayAudio,
                new ActionArgs("bell", globalAfterTransition: global)),
                new RuleAction("load", ActionKind.LoadScene, new ActionArgs(scene: change ? garden : kitchen))));
            Assert.AreEqual(change && global, steps.Any(s => s.Kind == Role.Prepare));
            if (change && global)
            {
                Assert.AreEqual(InteractionStatus.Accepted, result.Status);
                Assert.Zero(state.Snapshot.Quantity("key"));
                Assert.IsEmpty(cues);
                result = runner.CompleteTransition(result, prepared);
            }
            bool committed = !change || global && prepared;
            Assert.AreEqual(committed ? InteractionStatus.Committed : InteractionStatus.Failed, result.Status, result.Diagnostic);
            Assert.AreEqual(committed ? 1 : 0, state.Snapshot.Quantity("key"));
            Assert.AreEqual(committed && change ? garden : kitchen, state.Snapshot.SceneId);
            Assert.AreEqual(committed ? 1 : 0, cues.Count);
            if (change && !global) Assert.AreEqual("sound", result.ActionId);
            if (committed) Assert.Less(Array.FindIndex(steps, s => s.Kind == Role.Commit),
                Array.FindIndex(steps, s => s.Kind == Role.Cues));
            else Assert.True(steps.Any(s => s.Status == InteractionStatus.Failed || s.Kind == Role.Prepare));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DialogueOpensOnlyAfterCommit(bool last)
        {
            // Dialogue wiring is internal to Runtime. Keep the test assembly out of its public API.
            JsonUtility.FromJsonOverwrite(@"{""dialogueId"":""talk"",""entryNodeId"":""start"",""nodes"":[
                {""nodeId"":""start"",""speaker"":""NPC"",""text"":""Hello"",""next"":""End"",""canClose"":true,""choices"":[]}]}", dialogue);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            session = (DialogueSession)Activator.CreateInstance(typeof(DialogueSession), flags, null,
                new object[] { state, new[] { dialogue }, null }, null);
            runner = (InteractionRunner)Activator.CreateInstance(typeof(InteractionRunner), flags, null,
                new object[] { state, null, session }, null);
            var talk = new RuleAction("start", ActionKind.StartDialogue, new ActionArgs("talk"));
            var result = Run(last ? Rule("dialogue", Give, talk) : Rule("dialogue", talk, Give));
            Assert.AreEqual(last ? InteractionStatus.Committed : InteractionStatus.Failed, result.Status, result.Diagnostic);
            Assert.AreEqual(result.Status, steps.Last().Status);
            Assert.AreEqual(last ? "talk" : null, session.View?.DialogueId);
            Assert.AreEqual(last ? 1 : 0, state.Snapshot.Quantity("key"));
            if (last) Assert.AreEqual(Role.Commit, steps[^3].Kind);
            else Assert.AreEqual("start", result.ActionId);
        }
    }
}
