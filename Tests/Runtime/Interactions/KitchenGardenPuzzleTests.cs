using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class KitchenGardenPuzzleTests
    {
        private AdventureBootstrap bootstrap;
        private SceneCoordinator coordinator;
        private Scene previous;
        private Scene bootstrapScene;
        private Mouse mouse;
        private AsyncOperation heldLoad;
        private readonly List<InteractionResult> interactions = new();

        [UnitySetUp]
        public IEnumerator LoadBootstrap()
        {
            if (AdditiveSceneLoadingTests.Folder == null)
                Assert.Ignore("The Kitchen/Garden fixture is available in the DoAn2 consumer project.");

            previous = SceneManager.GetActiveScene();
            yield return SceneManager.LoadSceneAsync(AdditiveSceneLoadingTests.BootstrapPath, LoadSceneMode.Additive);
            bootstrapScene = SceneManager.GetSceneByPath(AdditiveSceneLoadingTests.BootstrapPath);
            yield return Until(() => AdventureBootstrap.Current && AdventureBootstrap.Current.Scenes != null);
            bootstrap = AdventureBootstrap.Current;
            coordinator = bootstrap.Scenes;
            Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Menu));
            Assert.That(bootstrap.gameObject.scene, Is.EqualTo(bootstrapScene));
            interactions.Clear();
            bootstrap.InteractionResolved += interactions.Add;
            mouse = InputSystem.AddDevice<Mouse>();
        }

        [UnityTearDown]
        public IEnumerator UnloadBootstrap()
        {
            if (heldLoad != null && !heldLoad.isDone)
            {
                heldLoad.allowSceneActivation = true;
                yield return heldLoad;
            }

            if (mouse != null && mouse.added)
                InputSystem.RemoveDevice(mouse);
            if (previous.IsValid() && previous.isLoaded)
                SceneManager.SetActiveScene(previous);
            if (bootstrapScene.IsValid() && bootstrapScene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(bootstrapScene);
            yield return Until(() => !Loaded(AdditiveSceneLoadingTests.KitchenPath) && !Loaded(AdditiveSceneLoadingTests.GardenPath));
            if (previous.IsValid() && previous.isLoaded)
                SceneManager.SetActiveScene(previous);
        }

        [UnityTest]
        public IEnumerator OpenDoorCuePlaysOnceAndRestoreBindsUnlockedPose()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            var stable = animator.runtimeAnimatorController.animationClips.Single(clip => clip.name == "UnlockedIdle");
            var events = stable.events;
            var original = animator.GetComponent<SpriteRenderer>().color;
            int cueCount = 0;
            int stateDuringDispatch = 0;
            bootstrap.CueEmitted += (cue, _) =>
            {
                if (cue.Kind == ActionKind.PlayAnimation && cue.Args.Text == "OpenDoor")
                {
                    cueCount++;
                    stateDuringDispatch = animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
                }
            };

            try
            {
                // There is deliberately no receiver. A restore must suppress the event callback.
                stable.AddEvent(new AnimationEvent { time = .01f, functionName = "UnexpectedStableAnimationEvent" });
                Assert.That(IsIn(animator, "LockedIdle"), Is.True);
                yield return PickUpAndUnlock();
                Assert.That(State(door.InstanceId), Is.EqualTo("Unlocked"));
                Assert.That(cueCount, Is.EqualTo(1));
                Assert.That(stateDuringDispatch, Is.EqualTo(Animator.StringToHash("Base Layer.OpenDoor")));

                var snapshot = bootstrap.State.Snapshot;
                yield return Until(() => IsIn(animator, "UnlockedIdle"));
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
                Assert.That(animator.GetComponent<SpriteRenderer>().color.g, Is.GreaterThan(original.g));

                // Exercise the epoch handoff used by restore, including a visually stale Animator.
                animator.Play("Base Layer.LockedIdle", 0, 0);
                animator.Update(0);
                long epoch = bootstrap.Session.Read().SceneEpoch;
                Assert.That(bootstrap.Session.TryBeginGameplay(epoch, out var operation), Is.True);
                var draft = bootstrap.State.BeginDraft(operation);
                Assert.That(bootstrap.State.TryPublish(draft, clearSelection: true, advanceSceneEpoch: true), Is.True);
                Assert.That(bootstrap.Session.TryCommitPublishedScene(operation), Is.True);
                yield return null;
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(animator.fireEvents, Is.False);

                animator.Play("Base Layer.LockedIdle", 0, 0);
                animator.Update(0);
                var camera = coordinator.CurrentScene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Camera>()).Single();
                bootstrap.BindInteractionScene(camera, coordinator.CurrentRegistry, ~0);
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);

                yield return Click(door);
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
                epoch = bootstrap.Session.Read().SceneEpoch;
                yield return Click(FindObject("ReturnGate"));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                animator = FindObject("BackDoor").GetComponent<AnimationBinding>().Animator;
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(cueCount, Is.EqualTo(1));
            }
            finally
            {
                stable.events = events;
            }
        }

        [UnityTest]
        public IEnumerator OpenDoorTimeoutReturnsToCommittedPoseWithNoGameplayWrite()
        {
            yield return NewGame();
            var binding = FindObject("BackDoor").GetComponent<AnimationBinding>();
            var animator = binding.Animator;
            SetTestField(binding, "timeoutSeconds", .15f);
            animator.speed = 0;
            LogAssert.Expect(LogType.Warning, new Regex("ANIMATION_CUE_TIMEOUT"));
            yield return PickUpAndUnlock();
            var snapshot = bootstrap.State.Snapshot;
            yield return Until(() => IsIn(animator, "UnlockedIdle"));
            Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
            Assert.That(State(binding.TargetId), Is.EqualTo("Unlocked"));
        }

        [UnityTest]
        public IEnumerator DetachingActiveRegistryStopsTheCueAndRestoresStablePose()
        {
            yield return NewGame();
            var binding = FindObject("BackDoor").GetComponent<AnimationBinding>();
            var animator = binding.Animator;
            animator.speed = 0;
            yield return PickUpAndUnlock();
            Assert.That(IsIn(animator, "OpenDoor"), Is.True);
            Assert.That(animator.fireEvents, Is.False);

            bootstrap.BindInteractionScene(null, null, ~0);

            Assert.That(animator.gameObject.activeInHierarchy, Is.True);
            Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
            Assert.That(animator.fireEvents, Is.True);
            Assert.That(State(binding.TargetId), Is.EqualTo("Unlocked"));
        }

        [UnityTest]
        public IEnumerator MissingCueAndReplacementKeepStateCommitted()
        {
            yield return NewGame();
            var door = FindObject("BackDoor");
            var animator = door.GetComponent<AnimationBinding>().Animator;
            var set = door.GetComponent<ObjectBinding>().RuleSet;
            var use = set.TriggerBindings.Single(trigger => trigger.Trigger == InteractionTrigger.UseItem);
            var rule = use.Rules[0];
            var actions = rule.Actions.ToArray();
            int dispatched = 0;
            bootstrap.CueEmitted += (cue, _) =>
            {
                if (cue.Kind == ActionKind.PlayAnimation)
                    dispatched++;
            };

            // A valid replacement restarts the cue. A missing replacement recovers the committed pose.
            var replacements = new[]
            {
                new RuleAction("replace-cue-test", ActionKind.PlayAnimation, new ActionArgs(text: "OpenDoor")),
                new RuleAction("missing-cue-test", ActionKind.PlayAnimation, new ActionArgs(text: "MissingCue"))
            };
            SetTestField(rule, "actions", actions.Concat(replacements).ToArray());
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("ANIMATION_CUE_MISSING.*MissingCue"));
                yield return PickUpAndUnlock();
                Assert.That(dispatched, Is.EqualTo(3));
                Assert.That(IsIn(animator, "UnlockedIdle"), Is.True);
                Assert.That(State(door.InstanceId), Is.EqualTo("Unlocked"));
            }
            finally
            {
                SetTestField(rule, "actions", actions);
            }
        }

        private static void SetTestField<T>(object target, string field, T value) =>
            target.GetType().GetField(field, System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).SetValue(target, value);

        private static bool IsIn(Animator animator, string state) =>
            animator.GetCurrentAnimatorStateInfo(0).fullPathHash == Animator.StringToHash("Base Layer." + state);

        [UnityTest]
        public IEnumerator ThrowingSceneObserverDoesNotInterruptSceneOwnership()
        {
            yield return NewGame();
            yield return PickUpAndUnlock();
            long epoch = bootstrap.Session.Read().SceneEpoch;
            bool observed = false;
            bootstrap.SceneLoaded += scene =>
            {
                if (scene.path == AdditiveSceneLoadingTests.GardenPath)
                    throw new InvalidOperationException("Injected scene-loaded observer failure.");
            };
            bootstrap.SceneLoaded += scene => observed |= scene.path == AdditiveSceneLoadingTests.GardenPath;

            LogAssert.Expect(LogType.Exception, new Regex("Injected scene-loaded observer failure"));
            yield return Click(FindObject("BackDoor"));
            yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
            Assert.That(observed, Is.True);
        }

        [UnityTest]
        public IEnumerator MousePlaysThePuzzleAndKeepsStateAcrossFiveRoundTrips()
        {
            yield return NewGame();
            var pickup = FindObject("BrassKey");
            var door = FindObject("BackDoor");
            string pickupId = pickup.InstanceId;
            string doorId = door.InstanceId;
            long epoch = bootstrap.Session.Read().SceneEpoch;

            yield return Click(door);
            Assert.That(interactions.Single().Status, Is.EqualTo(InteractionStatus.NoMatch));
            Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
            yield return Click(pickup);
            yield return Click(pickup);
            Assert.That(interactions, Has.Count.EqualTo(2));
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.EqualTo(1));
            Assert.That(State(pickupId), Is.EqualTo("Collected"));
            Assert.That(pickup.GetComponent<SpriteRenderer>().enabled, Is.False);
            Assert.That(pickup.GetComponent<BoxCollider2D>().enabled, Is.False);

            var button = bootstrap.GetComponent<UIDocument>().rootVisualElement.Q<Button>("inventory-brassKey");
            Assert.That(button, Is.Not.Null);
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = button;
                button.SendEvent(submit);
            }
            Assert.That(bootstrap.State.Selection.CurrentItemId, Is.EqualTo("brassKey"));
            yield return Click(door);
            Assert.That(interactions.Last().Status, Is.EqualTo(InteractionStatus.Committed));
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
            Assert.That(State(doorId), Is.EqualTo("Unlocked"));

            coordinator.Load = (path, parameters) =>
            {
                heldLoad = SceneManager.LoadSceneAsync(path, parameters);
                heldLoad.allowSceneActivation = false;
                return heldLoad;
            };

            yield return Click(door);
            Assert.That(interactions.Last().Status, Is.EqualTo(InteractionStatus.Accepted));
            Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Busy));
            for (int click = 0; click < 19; click++)
                yield return Click(door);
            Assert.That(interactions.Count, Is.EqualTo(4));
            Assert.That(coordinator.CurrentScene.path, Is.EqualTo(AdditiveSceneLoadingTests.KitchenPath));
            Assert.That(bootstrap.State.Snapshot.TryGetFlag("heardHint", out var hint) && hint.Equals(new StateValue(false)), Is.True);
            Assert.That(door.gameObject.activeInHierarchy, Is.True);
            heldLoad.allowSceneActivation = true;
            coordinator.Load = SceneManager.LoadSceneAsync;
            yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);

            var spare = FindObject("SpareDoor");
            Assert.That(spare.InstanceId, Is.Not.EqualTo(doorId));
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
            Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
            Assert.That(State(doorId), Is.EqualTo("Unlocked"));
            Assert.That(State(spare.InstanceId), Is.EqualTo("Unlocked"));
            Assert.That(spare.GetComponent<BoxCollider2D>().enabled, Is.False);
            Assert.That(!Loaded(AdditiveSceneLoadingTests.KitchenPath), Is.True);
            Assert.That(bootstrap.TryInteract(new InteractionRequest(doorId, InteractionTrigger.Click, null, epoch)).Status,
                Is.EqualTo(InteractionStatus.StaleTarget));

            for (int round = 0; round < 5; round++)
            {
                epoch = bootstrap.Session.Read().SceneEpoch;
                yield return Click(FindObject("ReturnGate"));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(State(pickupId), Is.EqualTo("Collected"));
                Assert.That(State(doorId), Is.EqualTo("Unlocked"));
                pickup = FindObject("BrassKey");
                Assert.That(pickup.GetComponent<SpriteRenderer>().enabled, Is.False);
                Assert.That(pickup.GetComponent<BoxCollider2D>().enabled, Is.False);
                int before = interactions.Count;
                yield return Click(pickup);
                Assert.That(interactions.Count, Is.EqualTo(before));
                if (round == 4)
                    break;

                epoch = bootstrap.Session.Read().SceneEpoch;
                yield return Click(FindObject("BackDoor"));
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
            }

            yield return NewGame();
            Assert.That(State(pickupId), Is.EqualTo("Available"));
            Assert.That(State(doorId), Is.EqualTo("Locked"));
            Assert.That(FindObject("BrassKey").GetComponent<BoxCollider2D>().enabled, Is.True);
        }

        [UnityTest]
        public IEnumerator PrepareReadinessCleanupAndLateHandlePreserveTheCorrectRevision()
        {
            yield return NewGame();
            yield return PickUpAndUnlock();
            var original = bootstrap.State.Snapshot;
            var kitchen = coordinator.CurrentScene;
            var registry = coordinator.CurrentRegistry;
            long epoch = bootstrap.Session.Read().SceneEpoch;

            coordinator.Load = (_, __) => throw new InvalidOperationException("Injected prepare failure.");
            yield return Click(FindObject("BackDoor"));
            yield return Until(Ready);
            Assert.That(coordinator.LastError, Does.Contain("Injected prepare failure"));
            AssertRetained();
            coordinator.Load = SceneManager.LoadSceneAsync;

            coordinator.CheckReadiness = _ => false;
            yield return Click(FindObject("BackDoor"));
            yield return Until(Ready);
            Assert.That(coordinator.LastError, Does.Contain("readiness"));
            Assert.That(Loaded(AdditiveSceneLoadingTests.GardenPath), Is.False);
            AssertRetained();
            coordinator.CheckReadiness = null;

            coordinator.TimeoutSeconds = 0;
            coordinator.Load = (path, parameters) =>
            {
                heldLoad = SceneManager.LoadSceneAsync(path, parameters);
                heldLoad.allowSceneActivation = false;
                return heldLoad;
            };
            yield return Click(FindObject("BackDoor"));
            yield return Until(Ready);
            Assert.That(heldLoad.isDone, Is.False);
            AssertRetained();
            yield return NewGame();
            epoch = bootstrap.Session.Read().SceneEpoch;
            original = bootstrap.State.Snapshot;
            AssertRetained();
            heldLoad.allowSceneActivation = true;
            yield return heldLoad;
            yield return Until(() => !Loaded(AdditiveSceneLoadingTests.GardenPath));
            AssertRetained();
            coordinator.TimeoutSeconds = 30;
            coordinator.Load = SceneManager.LoadSceneAsync;

            yield return PickUpAndUnlock();
            coordinator.Unload = _ => null;
            yield return Click(FindObject("BackDoor"));
            yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch, isolatedSource: true);
            Assert.That(coordinator.LastError, Does.Contain("Gameplay remains isolated"));
            Assert.That(kitchen.isLoaded, Is.True);
            Assert.That(kitchen.GetRootGameObjects().All(root => !root.activeInHierarchy), Is.True);
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
            coordinator.Unload = scene => SceneManager.UnloadSceneAsync(scene);

            epoch = bootstrap.Session.Read().SceneEpoch;
            yield return Click(FindObject("ReturnGate"));
            yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);

            void AssertRetained()
            {
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(original));
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                Assert.That(coordinator.CurrentRegistry, Is.SameAs(registry));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(kitchen));
                Assert.That(registry.IsActive, Is.True);
            }
        }

        [UnityTest]
        public IEnumerator FailedRollbackShowsRecoveryAndAllowsMenuThenNewGame()
        {
            yield return NewGame();
            yield return PickUpAndUnlock();
            var original = bootstrap.State.Snapshot;
            var source = FindObject("BackDoor").transform.root.gameObject;
            coordinator.CheckReadiness = _ =>
            {
                UnityEngine.Object.DestroyImmediate(source);
                return false;
            };
            yield return Click(FindObject("BackDoor"));
            yield return Until(() => bootstrap.Session.Read().Status == SessionStatus.Faulted);
            Assert.That(bootstrap.State.Snapshot, Is.SameAs(original));
            Assert.That(coordinator.CurrentRegistry, Is.Null);
            var hud = bootstrap.GetComponent<UIDocument>().rootVisualElement;
            Assert.That(hud.Q("adventure-scene-menu").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(hud.Q<Label>("adventure-scene-message").text, Does.Contain("readiness"));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(bootstrapScene));
            coordinator.CheckReadiness = null;
            Assert.That(coordinator.TryReturnToMenu(), Is.True);
            yield return Until(() => bootstrap.Session.Read().Status == SessionStatus.Menu);
            yield return NewGame();
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
        }

        private IEnumerator NewGame()
        {
            long epoch = bootstrap.Session.Read().SceneEpoch;
            Assert.That(coordinator.TryNewGame(), Is.True);
            Assert.That(coordinator.TryNewGame(), Is.False);
            yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
        }

        private IEnumerator PickUpAndUnlock()
        {
            yield return Click(FindObject("BrassKey"));
            Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
            yield return Click(FindObject("BackDoor"));
            Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
        }

        private bool Ready() => bootstrap.Session.Read().Status == SessionStatus.Ready;
        private static bool Loaded(string path) => SceneManager.GetSceneByPath(path).isLoaded;

        private IEnumerator AwaitScene(string path, long oldEpoch, bool isolatedSource = false)
        {
            yield return Until(() => bootstrap.Session.Read().Status != SessionStatus.Busy);
            Assert.That(Ready(), Is.True, coordinator.LastError);
            Assert.That(coordinator.CurrentScene.path, Is.EqualTo(path), coordinator.LastError);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(coordinator.CurrentScene));
            Assert.That(bootstrap.Session.Read().SceneEpoch, Is.GreaterThan(oldEpoch));
            Assert.That(coordinator.CurrentRegistry.IsActive, Is.True);
            Assert.That(bootstrapScene.isLoaded, Is.True);
            string other = path == AdditiveSceneLoadingTests.KitchenPath ? AdditiveSceneLoadingTests.GardenPath : AdditiveSceneLoadingTests.KitchenPath;
            Assert.That(Loaded(other), Is.EqualTo(isolatedSource));
            Assert.That(UnityEngine.Object.FindObjectsByType<AdventureBootstrap>(FindObjectsSortMode.None), Has.Length.EqualTo(1));
            Assert.That(UnityEngine.Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None)
                .Count(listener => listener.isActiveAndEnabled), Is.EqualTo(1));
        }

        private AdventureObjectIdentity FindObject(string name) =>
            coordinator.CurrentScene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<AdventureObjectIdentity>(true))
                .Single(item => item.name == name);

        private string State(string id)
        {
            Assert.That(bootstrap.State.Snapshot.TryGetObject(id, out var value), Is.True);
            return value.ToString();
        }

        private IEnumerator Click(AdventureObjectIdentity item)
        {
            var camera = coordinator.CurrentScene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Camera>())
                .Single(candidate => candidate.isActiveAndEnabled);
            Vector2 point = camera.WorldToScreenPoint(item.transform.position);
            Physics2D.SyncTransforms();
            InputState.Change(mouse, new MouseState { position = point }.WithButton(MouseButton.Left), InputUpdateType.Dynamic);
            yield return null;
            InputState.Change(mouse, new MouseState { position = point }, InputUpdateType.Dynamic);
            yield return null;
            yield return null;
        }

        private static IEnumerator Until(Func<bool> condition)
        {
            float expiry = Time.realtimeSinceStartup + 15;
            while (!condition() && Time.realtimeSinceStartup < expiry)
                yield return null;
            Assert.That(condition(), Is.True, "The scene operation did not reach its expected state.");
        }
    }
}
