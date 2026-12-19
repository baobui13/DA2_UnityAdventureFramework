using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class PointerRoutingTests
    {
        [UnityTest]
        public IEnumerator WorldGestureUsesPriorityAndHudCaptureBlocksWorldOnRelease()
        {
            Assert.That(InputSystem.settings.updateMode, Is.EqualTo(InputSettings.UpdateMode.ProcessEventsInDynamicUpdate));
            var scene = SceneManager.CreateScene("DA2 Pointer " + Guid.NewGuid().ToString("N"));
            var root = new GameObject("Gameplay");
            SceneManager.MoveGameObjectToScene(root, scene);
            var entry = new GameObject("Entry").AddComponent<AdventureSceneEntry>();
            SceneManager.MoveGameObjectToScene(entry.gameObject, scene);
            entry.InitializeTemplate(SceneId.New(), root);
            var settings = ScriptableObject.CreateInstance<PanelSettings>();
            var theme = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var texture = new RenderTexture(320, 200, 0);
            settings.targetTexture = texture;
            settings.themeStyleSheet = theme;
            var hud = new GameObject("HUD");
            hud.SetActive(false);
            var document = hud.AddComponent<UIDocument>();
            document.panelSettings = settings;
            hud.SetActive(true);
            var bootstrap = new GameObject("Pointer Bootstrap").AddComponent<AdventureBootstrap>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var sets = new List<ObjectRuleSet>();
            var destinationId = SceneId.New();
            Scene destinationScene = default;

            try
            {
                var camera = new GameObject("Camera").AddComponent<Camera>();
                camera.transform.SetParent(root.transform);
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = 1;
                camera.targetTexture = texture;
                camera.transform.position = new Vector3(100, 100, -10);

                var nearer = Bind(root.transform, 1, -2, "low", sets, destinationId);
                var preferred = Bind(root.transform, 10, 2, "high", sets);
                var duplicate = new GameObject("Extra collider").AddComponent<BoxCollider2D>();
                duplicate.transform.SetParent(preferred.transform, false);
                duplicate.size = new Vector2(4, 4);
                var renderer = preferred.gameObject.AddComponent<SpriteRenderer>();
                var presentation = preferred.gameObject.AddComponent<ObjectStateBinding>();
                JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new PresentationFixture
                {
                    targetId = preferred.TargetId,
                    renderers = new Renderer[] { renderer },
                    colliders2D = new Collider2D[] { preferred.GetComponent<BoxCollider2D>(), duplicate }
                }), presentation);
                Physics2D.SyncTransforms();

                var block = new VisualElement();
                block.AddToClassList("adventure-block-world");
                block.style.position = Position.Absolute;
                block.style.left = 10;
                block.style.top = 10;
                block.style.width = 80;
                block.style.height = 40;
                document.rootVisualElement.Add(block);

                var catalog = new StateCatalog(new[] { new ItemDefinition("low", "Low", 3), new ItemDefinition("high", "High", 3) },
                    Array.Empty<StateDefinition>(), new[] { new ObjectStateDefinition(preferred.TargetId,
                        new ObjectStateKey("Available"), new[] { new ObjectStateKey("Collected") }) }, new[] { entry.SceneId, destinationId });
                bootstrap.ConfigureInteractions(catalog, document);
                Assert.That(SceneObjectRegistry.TryCreate(entry, out var registry, out var diagnostic), Is.True, diagnostic?.Message);
                bootstrap.BindInteractionScene(camera, registry, ~0);
                Assert.That(bootstrap.Session.TryBeginNewGame(out var operation), Is.True);
                var draft = bootstrap.State.BeginDraft(operation);
                draft.SetScene(entry.SceneId);
                Assert.That(bootstrap.State.TryPublish(draft), Is.True);
                Assert.That(bootstrap.Session.TryCommit(operation), Is.True);
                int dispatched = 0;
                bootstrap.InteractionResolved += _ => dispatched++;

                yield return null;
                yield return null;
                var hudPoint = new Vector2(35, 175);
                var worldPoint = new Vector2(170, 140);

                yield return Gesture(mouse, hudPoint, worldPoint);
                yield return Gesture(mouse, hudPoint, hudPoint);
                Assert.That(dispatched, Is.Zero);

                InputState.Change(mouse, new MouseState { position = worldPoint }.WithButton(MouseButton.Left), InputUpdateType.Dynamic);
                yield return null;
                InputSystem.ResetDevice(mouse);
                yield return null;
                yield return null;
                Assert.That(dispatched, Is.Zero, "Resetting the device must not finish a held click.");

                yield return Gesture(mouse, worldPoint, worldPoint);
                Assert.That(dispatched, Is.EqualTo(1));
                Assert.That(bootstrap.State.Snapshot.Quantity("high"), Is.EqualTo(1));
                Assert.That(bootstrap.State.Snapshot.Quantity("low"), Is.Zero);
                Assert.That(nearer, Is.Not.Null);

                Assert.That(bootstrap.State.TrySelect("high"), Is.True);
                bootstrap.SetInteractionModal(true);
                var useWhileModal = new InteractionRequest(preferred.TargetId, InteractionTrigger.UseItem, "high",
                    bootstrap.Session.Read().SceneEpoch);
                Assert.That(bootstrap.TryInteract(useWhileModal).Status, Is.EqualTo(InteractionStatus.Busy));
                Assert.That(bootstrap.State.TrySelect(null), Is.False);
                yield return Gesture(mouse, worldPoint, worldPoint);
                Assert.That(dispatched, Is.EqualTo(1));
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.EqualTo("high"));
                bootstrap.SetInteractionModal(false);

                Assert.That(bootstrap.Session.TryBeginGameplay(bootstrap.Session.Read().SceneEpoch, out operation), Is.True);
                yield return Gesture(mouse, worldPoint, worldPoint);
                Assert.That(bootstrap.Session.TryRollback(operation), Is.True);
                Assert.That(dispatched, Is.EqualTo(1));

                yield return Gesture(mouse, worldPoint, worldPoint);
                Assert.That(dispatched, Is.EqualTo(2));
                Assert.That(bootstrap.State.Snapshot.Quantity("high"), Is.Zero);
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                Assert.That(renderer.enabled, Is.False);
                Assert.That(duplicate.enabled, Is.False);

                renderer.enabled = true;
                duplicate.enabled = true;
                bootstrap.BindInteractionScene(camera, registry, ~0);
                Assert.That(renderer.enabled, Is.False, "Rebinding restores presentation from the committed state.");
                Assert.That(duplicate.enabled, Is.False);
                yield return Gesture(mouse, worldPoint, worldPoint);
                Assert.That(bootstrap.State.Snapshot.Quantity("high"), Is.Zero);
                Assert.That(bootstrap.State.Snapshot.Quantity("low"), Is.EqualTo(1));

                Assert.That(bootstrap.State.TrySelect("low"), Is.True);
                long sourceEpoch = bootstrap.Session.Read().SceneEpoch;
                var request = new InteractionRequest(nearer.TargetId, InteractionTrigger.UseItem, "low", sourceEpoch);
                void ThrowOnAccepted(InteractionResult result)
                {
                    if (result.Status == InteractionStatus.Accepted)
                        throw new InvalidOperationException("Fixture transition handler failed.");
                }
                bootstrap.InteractionResolved += ThrowOnAccepted;
                LogAssert.Expect(LogType.Exception, new Regex("Fixture transition handler failed"));
                yield return Gesture(mouse, worldPoint, worldPoint);
                bootstrap.InteractionResolved -= ThrowOnAccepted;
                Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Ready));
                Assert.That(bootstrap.State.Snapshot.Quantity("low"), Is.EqualTo(1));

                var plan = bootstrap.TryInteract(request);
                Assert.That(plan.Status, Is.EqualTo(InteractionStatus.Accepted));
                Assert.That(bootstrap.CompleteInteractionTransition(plan, true).Status, Is.EqualTo(InteractionStatus.InvalidRequest));
                Assert.That(bootstrap.State.Snapshot.SceneId, Is.EqualTo(entry.SceneId));
                Assert.That(bootstrap.State.Snapshot.Quantity("low"), Is.EqualTo(1));
                Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Busy));

                destinationScene = SceneManager.CreateScene("DA2 Destination " + Guid.NewGuid().ToString("N"));
                var destinationRoot = new GameObject("Destination Gameplay");
                var destinationEntry = new GameObject("Destination Entry").AddComponent<AdventureSceneEntry>();
                SceneManager.MoveGameObjectToScene(destinationRoot, destinationScene);
                SceneManager.MoveGameObjectToScene(destinationEntry.gameObject, destinationScene);
                destinationEntry.InitializeTemplate(destinationId, destinationRoot);
                destinationRoot.SetActive(false);
                Assert.That(SceneObjectRegistry.TryCreate(destinationEntry, out var destinationRegistry, out diagnostic),
                    Is.True, diagnostic?.Message);
                bootstrap.BindInteractionScene(null, destinationRegistry, ~0);
                Assert.That(bootstrap.CompleteInteractionTransition(plan, true).Status, Is.EqualTo(InteractionStatus.InvalidRequest));
                destinationRoot.SetActive(true);
                Assert.That(bootstrap.CompleteInteractionTransition(plan, true).Status, Is.EqualTo(InteractionStatus.Committed));
                Assert.That(bootstrap.State.Snapshot.SceneId, Is.EqualTo(destinationId));
                Assert.That(bootstrap.State.Snapshot.Quantity("low"), Is.Zero);
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.GreaterThan(sourceEpoch));
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                Object.Destroy(bootstrap.gameObject);
                Object.Destroy(hud);
                Object.Destroy(settings);
                Object.Destroy(theme);
                Object.Destroy(texture);
                foreach (var set in sets)
                    Object.Destroy(set);
                SceneManager.UnloadSceneAsync(scene);
                if (destinationScene.isLoaded)
                    SceneManager.UnloadSceneAsync(destinationScene);
            }
        }

        private static IEnumerator Gesture(Mouse mouse, Vector2 start, Vector2 end)
        {
            InputState.Change(mouse, new MouseState { position = start }.WithButton(MouseButton.Left), InputUpdateType.Dynamic);
            yield return null;
            InputState.Change(mouse, new MouseState { position = end }, InputUpdateType.Dynamic);
            yield return null;
            yield return null;
        }

        private static ObjectBinding Bind(Transform parent, int priority, float z, string item, List<ObjectRuleSet> sets,
            SceneId destination = default)
        {
            string id = Guid.NewGuid().ToString("N");
            var target = new GameObject(item);
            target.transform.SetParent(parent);
            target.transform.position = new Vector3(100, 100, z);
            var identity = target.AddComponent<AdventureObjectIdentity>();
            JsonUtility.FromJsonOverwrite("{\"instanceId\":\"" + id + "\"}", identity);
            var collider = target.AddComponent<BoxCollider2D>();
            collider.size = new Vector2(4, 4);
            var consume = new RuleAction("consume", ActionKind.ConsumeItem, new ActionArgs(item, 1));
            var end = destination.IsValid
                ? new RuleAction("load", ActionKind.LoadScene, new ActionArgs(scene: destination))
                : new RuleAction("collect", ActionKind.SetObjectState, new ActionArgs(objectState: new ObjectStateKey("Collected")));
            var use = RuleStateTests.Rule("use", consume, end);
            var set = RuleStateTests.Rules(id, new TriggerBinding(InteractionTrigger.Click, null,
                RuleStateTests.Rule("pickup", new RuleAction("give", ActionKind.GiveItem, new ActionArgs(item, 1)))),
                new TriggerBinding(InteractionTrigger.UseItem, null, use));
            sets.Add(set);
            var binding = target.AddComponent<ObjectBinding>();
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new BindingFixture { targetId = id, ruleSet = set, interactionPriority = priority }),
                binding);
            Assert.That(binding.RuleSet, Is.SameAs(set));
            return binding;
        }

        [Serializable]
        private sealed class PresentationFixture
        {
            public string targetId;
            public Renderer[] renderers;
            public Collider2D[] colliders2D;
            public ObjectPresentation[] presentationMap = { JsonUtility.FromJson<ObjectPresentation>(
                "{\"state\":{\"value\":\"Collected\"},\"visible\":false,\"interactable\":false}") };
        }

        [Serializable]
        private sealed class BindingFixture
        {
            public string targetId;
            public ObjectRuleSet ruleSet;
            public int interactionPriority;
        }
    }
}
