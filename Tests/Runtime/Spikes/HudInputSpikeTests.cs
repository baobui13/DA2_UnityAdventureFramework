using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using MouseButton = UnityEngine.InputSystem.LowLevel.MouseButton;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Runtime.Tests.Spikes
{
    public sealed class HudInputSpikeTests
    {
        [UnityTest]
        public IEnumerator HudConsumesGestureBeforeGameplayHitTesting()
        {
            var mouse = InputSystem.AddDevice<Mouse>();
            var panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            var texture = new RenderTexture(320, 200, 0);
            panelSettings.targetTexture = texture;
            panelSettings.themeStyleSheet = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            var hudObject = new GameObject("HUD spike");
            hudObject.SetActive(false);
            var document = hudObject.AddComponent<UIDocument>();
            document.panelSettings = panelSettings;
            var cameraObject = new GameObject("Gameplay camera spike", typeof(Camera));
            var camera = cameraObject.GetComponent<Camera>();
            camera.enabled = false;
            camera.orthographic = true;
            camera.orthographicSize = 1;
            camera.targetTexture = texture;
            camera.transform.position = new Vector3(100, 100, -10);
            var world = new GameObject("Gameplay collider", typeof(BoxCollider2D));
            world.transform.position = new Vector3(100, 100);
            var collider = world.GetComponent<BoxCollider2D>();
            collider.size = new Vector2(4, 4);
            Physics2D.SyncTransforms();

            using var map = new InputActionMap("HUD input spike");
            var click = map.AddAction("Click", InputActionType.Button, "<Mouse>/leftButton");
            map.devices = new InputDevice[] { mouse };
            var queued = new Queue<Vector2>();
            click.performed += _ => queued.Enqueue(mouse.position.ReadValue());
            map.Enable();

            try
            {
                hudObject.SetActive(true);
                var root = document.rootVisualElement;
                root.pickingMode = PickingMode.Ignore;
                var button = new VisualElement { name = "HUD button" };
                button.style.position = Position.Absolute;
                button.style.left = 10;
                button.style.top = 10;
                button.style.width = 80;
                button.style.height = 40;
                root.Add(button);
                var panel = root.panel;
                Assert.That(panel, Is.Not.Null);
                yield return null;
                yield return null;

                int uiCalls = 0;
                int gameplayCalls = 0;
                button.RegisterCallback<PointerDownEvent>(evt =>
                {
                    uiCalls++;
                    evt.StopImmediatePropagation();
                });
                foreach (var topLeft in new[] { new Vector2(35, 25), new Vector2(175, 60) })
                {
                    var screen = new Vector2(topLeft.x, texture.height - topLeft.y);
                    // Direct device-state injection exercises real InputAction monitors in a headless Editor.
                    InputState.Change(mouse, new MouseState { position = screen }.WithButton(MouseButton.Left),
                        InputUpdateType.Dynamic);
                    yield return null;
                    Assert.That(queued.Count, Is.EqualTo(1));

                    // Render texture fixture uses its height as the screen surface height.
                    var position = queued.Dequeue();
                    var panelPosition = RuntimePanelUtils.ScreenToPanel(panel,
                        new Vector2(position.x, texture.height - position.y));
                    var hit = panel.Pick(panelPosition);
                    var worldPoint = camera.ScreenToWorldPoint(position);
                    Assert.That(Physics2D.OverlapPoint(worldPoint), Is.EqualTo(collider),
                        "The same world target lies under both gestures.");
                    var overHud = topLeft.x < 90;
                    Assert.That(hit == button, Is.EqualTo(overHud));
                    if (hit == button)
                    {
                        // Deliver the HUD event after the InputAction has queued the gesture.
                        using var evt = PointerDownEvent.GetPooled();
                        evt.target = hit;
                        hit.SendEvent(evt);
                    }
                    else if (Physics2D.OverlapPoint(worldPoint) == collider)
                    {
                        gameplayCalls++;
                    }

                    InputState.Change(mouse, new MouseState { position = screen }, InputUpdateType.Dynamic);
                    yield return null;
                }

                Assert.That(uiCalls, Is.EqualTo(1));
                Assert.That(gameplayCalls, Is.EqualTo(1));
                Assert.That(queued, Is.Empty);
                TestContext.WriteLine("Two InputAction gestures queued. UI Toolkit panel pick routed one to HUD " +
                    "and one to the physics target. HUD propagation stop did not own the action queue.");
            }
            finally
            {
                map.Disable();
                InputSystem.RemoveDevice(mouse);
                Object.Destroy(hudObject);
                Object.Destroy(world);
                Object.Destroy(cameraObject);
                Object.Destroy(panelSettings.themeStyleSheet);
                Object.Destroy(panelSettings);
                Object.Destroy(texture);
            }
        }
    }
}
