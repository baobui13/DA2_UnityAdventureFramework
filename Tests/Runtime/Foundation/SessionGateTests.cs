using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Runtime.Tests.Foundation
{
    public sealed class SessionGateTests
    {
        [Test]
        public void GateAllowsOneWriterRejectsStaleTokensAndSupportsRecovery()
        {
            var gate = new SessionGate();
            Assert.That(gate.Read().Status, Is.EqualTo(SessionStatus.Menu));
            Assert.That(gate.TryBeginGameplay(0, out _), Is.False);
            Assert.That(gate.TryBeginNewGame(out var start), Is.True);
            Assert.That(gate.Read().Status, Is.EqualTo(SessionStatus.Busy));
            Assert.That(gate.TryBeginNewGame(out _), Is.False);
            Assert.That(gate.TryCommit(start), Is.True);
            long firstEpoch = gate.Read().SceneEpoch;
            Assert.That(gate.Read().Status, Is.EqualTo(SessionStatus.Ready));
            Assert.That(gate.TryBeginGameplay(firstEpoch - 1, out _), Is.False);
            Assert.That(gate.TryBeginGameplay(firstEpoch, out var interaction), Is.True);
            Assert.That(gate.TryCommit(start), Is.False);
            Assert.That(gate.TryRollback(interaction), Is.True);
            Assert.That(gate.Read().SceneEpoch, Is.EqualTo(firstEpoch));
            Assert.That(gate.TryBeginGameplay(firstEpoch, out var fault), Is.True);
            Assert.That(gate.TryFault(fault), Is.True);
            Assert.That(gate.Read().Status, Is.EqualTo(SessionStatus.Faulted));
            Assert.That(gate.TryBeginGameplay(gate.Read().SceneEpoch, out _), Is.False);
            Assert.That(gate.TryBeginNewGame(out var retry), Is.True);
            Assert.That(gate.TryCommit(retry), Is.True);
            Assert.That(gate.Read().Status, Is.EqualTo(SessionStatus.Ready));
            Assert.That(gate.Read().SceneEpoch, Is.GreaterThan(firstEpoch));
            Assert.That(gate.TryBeginNewGame(out var replay), Is.True);
            Assert.That(gate.TryCommit(replay), Is.True);
            Assert.That(gate.TryRollback(retry), Is.False);
        }

        [Test]
        public void BootstrapRejectsDuplicateAndClosesPendingOperationWhenDisabled()
        {
            var ownerObject = new GameObject("Owner", typeof(AdventureBootstrap));
            var duplicateObject = new GameObject("Duplicate");
            try
            {
                var owner = ownerObject.GetComponent<AdventureBootstrap>();
                Assert.That(AdventureBootstrap.Current, Is.SameAs(owner));
                LogAssert.Expect(LogType.Error, "[DUPLICATE_BOOTSTRAP] Only one Adventure Bootstrap may be active.");
                var duplicate = duplicateObject.AddComponent<AdventureBootstrap>();
                Assert.That(duplicate.enabled, Is.False);
                Assert.That(AdventureBootstrap.Current, Is.SameAs(owner));

                var session = owner.Session;
                Assert.That(session.TryBeginNewGame(out var start), Is.True);
                Assert.That(session.TryCommit(start), Is.True);
                long previousEpoch = session.Read().SceneEpoch;
                Assert.That(session.TryBeginGameplay(previousEpoch, out var pending), Is.True);
                owner.enabled = false;
                Assert.That(session.Read().Status, Is.EqualTo(SessionStatus.Closed));
                owner.enabled = true;
                Assert.That(owner.Session, Is.Not.SameAs(session));
                Assert.That(owner.Session.Read().Status, Is.EqualTo(SessionStatus.Menu));
                Assert.That(owner.Session.TryCommit(pending), Is.False);
                Assert.That(owner.Session.TryBeginNewGame(out var restart), Is.True);
                Assert.That(owner.Session.TryCommit(restart), Is.True);
                Assert.That(owner.Session.TryBeginGameplay(previousEpoch, out _), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(duplicateObject);
                Object.DestroyImmediate(ownerObject);
            }
        }
    }
}
