using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class PresentationBatchTests
    {
        [Test]
        public void BatchRunsEachActionOnceAndStopsWhenEpochChanges()
        {
            var gate = new SessionGate();
            Assert.That(gate.TryBeginNewGame(out var start), Is.True);
            Assert.That(gate.TryCommit(start), Is.True);
            long epoch = gate.Read().SceneEpoch;
            Assert.That(gate.TryBeginGameplay(epoch, out var operation), Is.True);

            var batch = new PresentationBatch(operation, epoch, "target", new[]
            {
                Feedback("first"), Feedback("broken"), Feedback("changes-epoch"), Feedback("stale")
            });
            var dispatched = new List<string>();
            var diagnostic = batch.Dispatch(gate, (cue, target) =>
            {
                Assert.That(target, Is.EqualTo("target"));
                dispatched.Add(cue.ActionId);
                switch (cue.ActionId)
                {
                    case "first":
                        batch.Dispatch(gate, (_, _) => Assert.Fail("Reentrant dispatch must be inert."));
                        break;
                    case "broken":
                        throw new InvalidOperationException("fixture failure");
                    case "changes-epoch":
                        gate.AdvanceSceneEpoch(operation);
                        break;
                }
            });

            Assert.That(dispatched, Is.EqualTo(new[] { "first", "broken", "changes-epoch" }));
            Assert.That(diagnostic, Is.EqualTo("broken: fixture failure"));
            var stale = new PresentationBatch(operation, epoch, "target", new[] { Feedback("stale") });
            stale.Dispatch(gate, (_, _) => Assert.Fail("A stale batch must be inert."));
            Assert.That(gate.TryCommitPublishedScene(operation), Is.True);
            var finished = new PresentationBatch(operation, gate.Read().SceneEpoch, "target", new[] { Feedback("late") });
            finished.Dispatch(gate, (_, _) => Assert.Fail("A finished operation cannot dispatch."));
        }

        private static RuleAction Feedback(string actionId) =>
            new(actionId, ActionKind.ShowFeedback, new ActionArgs(text: actionId));
    }
}
