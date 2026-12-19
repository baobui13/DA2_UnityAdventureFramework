using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed partial class KitchenGardenPuzzleTests
    {
        [UnityTest]
        public IEnumerator CommitDispatchesOrderedCuesAndRerenderDoesNotReplayThem()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            animator.speed = 0;
            var rule = door.GetComponent<ObjectBinding>().RuleSet.TriggerBindings
                .Single(trigger => trigger.Trigger == InteractionTrigger.UseItem).Rules[0];
            var original = rule.Actions.ToArray();
            var cueActions = original.Where(action => action.Kind is ActionKind.PlayAnimation or ActionKind.PlayAudio).ToArray();
            var feedback = new RuleAction("feedback", ActionKind.ShowFeedback, new ActionArgs(text: "Unlocked."));
            var observed = new List<ActionKind>();

            void BrokenObserver(RuleAction cue, long _)
            {
                if (cue.Kind == ActionKind.PlayAnimation)
                    throw new InvalidOperationException("fixture cue observer failed");
            }

            void Observe(RuleAction cue, long epoch)
            {
                Assert.That(epoch, Is.EqualTo(bootstrap.Session.Read().SceneEpoch));
                Assert.That(State(door.InstanceId), Is.EqualTo("Unlocked"));
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Busy));
                observed.Add(cue.Kind);
            }

            try
            {
                yield return Click(FindObject("BrassKey"));
                var root = bootstrap.GetComponent<UIDocument>().rootVisualElement;
                root.Q<Button>("inventory-brassKey").RemoveFromHierarchy();
                bootstrap.RerenderPresentation();
                Assert.That(root.Query<Button>("inventory-brassKey").ToList(), Has.Count.EqualTo(1));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                SetTestField(rule, "actions", original.Append(feedback).ToArray());
                bootstrap.CueEmitted += BrokenObserver;
                bootstrap.CueEmitted += Observe;
                var result = bootstrap.TryInteract(new InteractionRequest(door.InstanceId, InteractionTrigger.UseItem,
                    "brassKey", bootstrap.Session.Read().SceneEpoch));
                Assert.That(result.Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(result.Diagnostic, Does.Contain("fixture cue observer failed"));
                Assert.That(observed, Is.EqualTo(cueActions.Select(action => action.Kind).Append(ActionKind.ShowFeedback)));
                Assert.That(IsIn(animator, "OpenDoor"), Is.True);
                Assert.That(FeedbackLabel().text, Is.EqualTo("Unlocked."));

                var snapshot = bootstrap.State.Snapshot;
                bootstrap.RerenderPresentation();
                bootstrap.RerenderPresentation();
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
                Assert.That(IsIn(animator, "OpenDoor"), Is.True);
                Assert.That(AudioSources().Count(source => source.clip && source.clip.name == "DoorUnlocked"), Is.EqualTo(1));
                Assert.That(observed, Has.Count.EqualTo(3));
                Assert.That(FeedbackLabel().text, Is.EqualTo("Unlocked."));
                Assert.That(Ready(), Is.True);
            }
            finally
            {
                bootstrap.CueEmitted -= BrokenObserver;
                bootstrap.CueEmitted -= Observe;
                SetTestField(rule, "actions", original);
            }
        }

        [UnityTest]
        public IEnumerator RebindingDuringCueDispatchDropsTheOldBatchAndKeepsTheCommit()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            var registry = coordinator.CurrentRegistry;
            var camera = coordinator.CurrentScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Camera>()).Single();
            var rule = door.GetComponent<ObjectBinding>().RuleSet.TriggerBindings
                .Single(trigger => trigger.Trigger == InteractionTrigger.UseItem).Rules[0];
            var original = rule.Actions.ToArray();
            var feedback = new RuleAction("stale-feedback", ActionKind.ShowFeedback, new ActionArgs(text: "Old batch"));
            int rebinds = 0;
            var notified = new List<ActionKind>();
            void Rebind(RuleAction cue, long _)
            {
                if (cue.Kind != ActionKind.PlayAnimation)
                    return;
                rebinds++;
                bootstrap.BindInteractionScene(null, null, ~0);
                bootstrap.BindInteractionScene(camera, registry, ~0);
            }
            void Observe(RuleAction cue, long _) => notified.Add(cue.Kind);

            try
            {
                yield return Click(FindObject("BrassKey"));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                SetTestField(rule, "actions", original.Append(feedback).ToArray());
                bootstrap.CueEmitted += Rebind;
                bootstrap.CueEmitted += Observe;
                var epoch = bootstrap.Session.Read().SceneEpoch;
                var result = bootstrap.TryInteract(new InteractionRequest(door.InstanceId, InteractionTrigger.UseItem,
                    "brassKey", epoch));

                Assert.That(rebinds, Is.EqualTo(1));
                Assert.That(result.Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(State(door.InstanceId), Is.EqualTo("Unlocked"));
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                Assert.That(notified, Is.Empty);
                Assert.That(FeedbackLabel().text, Is.Empty);
                Assert.That(AudioSources().Any(item => item.clip && item.clip.name == "DoorUnlocked"), Is.False);
                Assert.That(Ready(), Is.True);
            }
            finally
            {
                bootstrap.CueEmitted -= Rebind;
                bootstrap.CueEmitted -= Observe;
                SetTestField(rule, "actions", original);
            }
        }

        [UnityTest]
        public IEnumerator SameSceneRestoreRebindsAnUnchangedSnapshotAndClearsTransientPresentation()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            animator.speed = 0;
            yield return Click(door);
            Assert.That(FeedbackLabel().text, Is.Not.Empty);
            yield return PickUpAndUnlock();
            Assert.That(IsIn(animator, "OpenDoor"), Is.True);

            int emitted = 0;
            bootstrap.CueEmitted += (_, _) => emitted++;
            var snapshot = bootstrap.State.Snapshot;
            var registry = coordinator.CurrentRegistry;
            var currentEpoch = bootstrap.Session.Read().SceneEpoch;
            var track = AudioSources().Single(source => source.clip && source.clip.name == "KitchenMusic");
            var clip = track.clip;
            float master = bootstrap.Audio.GetVolume(AudioVolume.Master);
            bootstrap.Audio.Emit("doorUnlocked", currentEpoch, global: true, target: null);
            Assert.That(AudioSources().Any(source => source.name.StartsWith("SFX") && source.clip), Is.True);
            bootstrap.SetInteractionModal(true);

            int publications = 0;
            bootstrap.State.Changed += (committed, _) =>
            {
                publications++;
                Assert.That(committed, Is.SameAs(snapshot));
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(AudioSources().Any(source => source.name.StartsWith("SFX") && source.clip), Is.False);
            };

            Assert.That(coordinator.TryRestoreSnapshot(snapshot), Is.True);
            Assert.That(coordinator.TryRestoreSnapshot(snapshot), Is.False);
            yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, currentEpoch);
            Assert.That(publications, Is.EqualTo(1));
            Assert.That(coordinator.CurrentRegistry, Is.SameAs(registry));
            Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
            Assert.That(animator.fireEvents, Is.False);
            Assert.That(track.clip, Is.SameAs(clip));
            Assert.That(FeedbackLabel().text, Is.Empty);
            Assert.That(bootstrap.Audio.GetVolume(AudioVolume.Master), Is.EqualTo(master));
            Assert.That(bootstrap.State.IsInteractionModal, Is.False);
            Assert.That(emitted, Is.Zero);
            Assert.That(bootstrap.TryInteract(new InteractionRequest(door.InstanceId, InteractionTrigger.Click, null,
                currentEpoch)).Status, Is.EqualTo(InteractionStatus.StaleTarget));
        }

        [UnityTest]
        public IEnumerator RejectedHandoffRestoresStableSourceAndRetryDispatchesOnlyInDestination()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            animator.speed = 0;
            yield return PickUpAndUnlock();
            Assert.That(IsIn(animator, "OpenDoor"), Is.True);
            var snapshot = bootstrap.State.Snapshot;
            var epoch = bootstrap.Session.Read().SceneEpoch;
            var track = AudioSources().Single(source => source.clip && source.clip.name == "KitchenMusic");
            var clip = track.clip;
            var rule = door.GetComponent<ObjectBinding>().RuleSet.TriggerBindings
                .Single(trigger => trigger.Trigger == InteractionTrigger.Click).Rules[0];
            var original = rule.Actions.ToArray();
            var global = new RuleAction("entry-sfx", ActionKind.PlayAudio, new ActionArgs("doorUnlocked", globalAfterTransition: true));
            int emitted = 0;
            bootstrap.CueEmitted += (cue, dispatchEpoch) =>
            {
                if (cue.ActionId != global.ActionId)
                    return;
                Assert.That(dispatchEpoch, Is.GreaterThan(epoch));
                Assert.That(coordinator.CurrentScene.path, Is.EqualTo(AdditiveSceneLoadingTests.GardenPath));
                Assert.That(AudioSources().Any(source => source.clip && source.clip.name == "GardenMusic"), Is.True);
                emitted++;
            };

            try
            {
                SetTestField(rule, "actions", original.Take(original.Length - 1).Append(global).Append(original[^1]).ToArray());
                bool tested = false;
                coordinator.CheckReadiness = _ =>
                {
                    Assert.That(animator.gameObject.activeInHierarchy, Is.False);
                    Assert.That(animator.fireEvents, Is.True, "Source animation ownership is released before isolation.");
                    tested = true;
                    return false;
                };
                yield return Click(door);
                yield return Until(Ready);
                Assert.That(tested, Is.True);
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(animator.fireEvents, Is.False);
                Assert.That(track.clip, Is.SameAs(clip));
                Assert.That(emitted, Is.Zero);

                coordinator.CheckReadiness = null;
                yield return Click(door);
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
                Assert.That(emitted, Is.EqualTo(1));
                Assert.That(Loaded(AdditiveSceneLoadingTests.KitchenPath), Is.False);
            }
            finally
            {
                coordinator.CheckReadiness = null;
                SetTestField(rule, "actions", original);
            }
        }

        [UnityTest]
        public IEnumerator FaultThenMenuRestoreRebuildsInventoryAndPoseWithoutEntryCues()
        {
            yield return NewGame();
            var audio = bootstrap.Audio;
            float originalMaster = audio.GetVolume(AudioVolume.Master);
            try
            {
                audio.SetVolume(AudioVolume.Master, .37f);
                var door = FindObject("BackDoor");
                string doorId = door.InstanceId;
                yield return Click(door);
                yield return Click(FindObject("BrassKey"));
                var saved = bootstrap.State.Snapshot;
                Assert.That(saved.Quantity("brassKey"), Is.EqualTo(1));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                yield return Click(door);
                Assert.That(State(doorId), Is.EqualTo("Unlocked"));
                var source = door.transform.root.gameObject;
                audio.Emit("doorUnlocked", bootstrap.Session.Read().SceneEpoch, global: true, target: null);
                Assert.That(AudioSources().Any(item => item.name.StartsWith("SFX") && item.clip), Is.True);
                int emitted = 0;
                bootstrap.CueEmitted += (_, _) => emitted++;
                coordinator.CheckReadiness = _ =>
                {
                    UnityEngine.Object.DestroyImmediate(source);
                    return false;
                };
                yield return Click(door);
                yield return Until(() => bootstrap.Session.Read().Status == SessionStatus.Faulted);
                Assert.That(State(doorId), Is.EqualTo("Unlocked"));
                Assert.That(coordinator.CurrentRegistry, Is.Null);
                Assert.That(AudioSources().Any(item => item.name.StartsWith("SFX") && item.clip), Is.False);
                Assert.That(FeedbackLabel().text, Is.Empty);
                Assert.That(coordinator.TryRestoreSnapshot(saved), Is.False);

                coordinator.CheckReadiness = null;
                Assert.That(coordinator.TryReturnToMenu(), Is.True);
                yield return Until(() => bootstrap.Session.Read().Status == SessionStatus.Menu);
                var epoch = bootstrap.Session.Read().SceneEpoch;
                Assert.That(coordinator.TryRestoreSnapshot(saved), Is.True);
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                var restored = FindObject("BackDoor").GetComponent<AnimationBinding>().Animator;
                Assert.That(State(doorId), Is.EqualTo("Locked"));
                Assert.That(IsIn(restored, "LockedIdle"), Is.True);
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.EqualTo(1));
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                var root = bootstrap.GetComponent<UIDocument>().rootVisualElement;
                Assert.That(root.Query<Button>("inventory-brassKey").ToList(), Has.Count.EqualTo(1));
                Assert.That(AudioSources().Any(item => item.clip && item.clip.name == "KitchenMusic"), Is.True);
                Assert.That(AudioSources().Any(item => item.name.StartsWith("SFX") && item.clip), Is.False);
                Assert.That(audio.GetVolume(AudioVolume.Master), Is.EqualTo(.37f));
                Assert.That(emitted, Is.Zero);
            }
            finally
            {
                coordinator.CheckReadiness = null;
                audio.SetVolume(AudioVolume.Master, originalMaster);
                audio.SaveSettings();
            }
        }

        private Label FeedbackLabel() =>
            bootstrap.GetComponent<UIDocument>().rootVisualElement.Q<Label>("adventure-feedback");
    }
}
