using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests
{
    // The same fixture is used for local authoring, Play Mode and the Linux test player.
    internal static class KitchenGardenFixture
    {
        private const string ProjectFolder = "Assets/AdventurePuzzle";

        public static void CreateProjectAssets()
        {
            var driver = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().Single(type => type.Name == "KitchenGardenGame");
            Create(ProjectFolder, driver);
        }

        internal static GameConfig Create(string folder, Type driver = null)
        {
            var previous = SceneManager.GetActiveScene();
            bool replaceUntitled = SceneManager.sceneCount == 1 && string.IsNullOrEmpty(previous.path) && !previous.isDirty;
            var previousSetup = previous.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            var gamePath = folder + "/KitchenGarden.asset";
            if (AssetDatabase.LoadMainAssetAtPath(gamePath))
                throw new InvalidOperationException($"Fixture already exists at {gamePath}.");
            if (!AssetDatabase.IsValidFolder(folder))
                AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));

            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen and Garden");
            AssetDatabase.CreateAsset(game, gamePath);
            var content = ScriptableObject.CreateInstance<ContentConfig>();
            AssetDatabase.CreateAsset(content, folder + "/Content.asset");

            var state = ScriptableObject.CreateInstance<StateDefinitionsAsset>();
            using (var data = new SerializedObject(state))
            {
                var items = data.FindProperty("items");
                items.arraySize = 1;
                var item = items.GetArrayElementAtIndex(0);
                item.FindPropertyRelative("itemId").stringValue = "brassKey";
                item.FindPropertyRelative("displayName").stringValue = "Brass Key";
                item.FindPropertyRelative("maxStack").intValue = 1;
                var flags = data.FindProperty("flags");
                flags.arraySize = 1;
                flags.GetArrayElementAtIndex(0).FindPropertyRelative("flagId").stringValue = "heardHint";
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            AssetDatabase.CreateAsset(state, folder + "/State.asset");
            Edit(content, "stateDefinitions", state);
            var kitchenId = SceneId.New();
            var gardenId = SceneId.New();
            string kitchenPath = folder + "/Kitchen.unity";
            string gardenPath = folder + "/Garden.unity";
            var kitchen = CreateScene(kitchenPath, kitchenId, "Kitchen", new Color(.18f, .21f, .26f), out var kitchenRoot,
                replaceUntitled ? NewSceneMode.Single : NewSceneMode.Additive);
            var garden = CreateScene(gardenPath, gardenId, "Garden", new Color(.13f, .30f, .24f), out var gardenRoot);
            var pickup = CreateObject(kitchenRoot, "BrassKey", -2.5f, new Color(.93f, .74f, .25f), "Available", "Collected", false);
            var door = CreateDoor(folder, kitchenRoot, "BackDoor", 2.5f, out var prefab);
            AddDoorAnimation(folder, door);
            var spare = CreateDoor(folder, gardenRoot, "SpareDoor", -2.5f, out _, prefab);
            var gate = CreateObject(gardenRoot, "ReturnGate", 2.5f, new Color(.52f, .69f, .86f), "Available");
            string pickupId = pickup.InstanceId;
            string doorId = door.InstanceId;
            string spareId = spare.InstanceId;
            string gateId = gate.InstanceId;

            Rules(folder, pickup, new TriggerBinding(InteractionTrigger.Click, null,
                Rule(new[] { IsState("Available") }, Action(ActionKind.GiveItem, new ActionArgs("brassKey")),
                    SetState("Collected"))),
                new TriggerBinding(InteractionTrigger.UseItem, null));
            Rules(folder, door,
                new TriggerBinding(InteractionTrigger.Click, "The back door is locked.",
                    Rule(new[] { IsState("Unlocked") },
                        Action(ActionKind.SetObjectState, new ActionArgs(spareId, objectState: new ObjectStateKey("Unlocked"))),
                        Action(ActionKind.SetFlag, new ActionArgs("heardHint", value: new StateValue(true))), Load(gardenId))),
                new TriggerBinding(InteractionTrigger.UseItem, null,
                    Rule(new[] { IsState("Locked"), new RuleCondition(ConditionKind.SelectedItemIs, "brassKey") },
                        Action(ActionKind.ConsumeItem, new ActionArgs("brassKey")), SetState("Unlocked"),
                        OpenDoorCue()),
                    Rule(new[] { IsState("Locked") }, Action(ActionKind.GiveItem, new ActionArgs("brassKey")))));
            Rules(folder, gate, new TriggerBinding(InteractionTrigger.Click, null, Rule(Array.Empty<RuleCondition>(), Load(kitchenId))));

            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.SaveScene(garden), Is.True);

            string bootPath = folder + "/Bootstrap.unity";
            var boot = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            var bootObject = new GameObject("Adventure Bootstrap", typeof(AdventureBootstrap));
            SceneManager.MoveGameObjectToScene(bootObject, boot);
            Assert.That(EditorSceneManager.SaveScene(boot, bootPath), Is.True);
            if (driver != null)
            {
                string themePath = folder + "/AdventureTheme.tss";
                File.WriteAllText(themePath, "@import url(\"unity-theme://default\");\n");
                AssetDatabase.ImportAsset(themePath, ImportAssetOptions.ForceSynchronousImport);
                var panel = ScriptableObject.CreateInstance<PanelSettings>();
                panel.themeStyleSheet = AssetDatabase.LoadAssetAtPath<ThemeStyleSheet>(themePath);
                AssetDatabase.CreateAsset(panel, folder + "/Panel.asset");
                bootObject.AddComponent<UIDocument>().panelSettings = panel;
                var component = bootObject.AddComponent(driver);
                using var data = new SerializedObject(component);
                data.FindProperty("stateDefinitions").objectReferenceValue = state;
                SetScene(data, "kitchen", kitchenId);
                SetScene(data, "garden", gardenId);
                data.FindProperty("pickupId").stringValue = pickupId;
                data.FindProperty("doorId").stringValue = doorId;
                data.FindProperty("spareDoorId").stringValue = spareId;
                data.FindProperty("returnGateId").stringValue = gateId;
                data.ApplyModifiedPropertiesWithoutUndo();

                AssetDatabase.CreateFolder(folder, "Decoy");
                var decoy = CreateScene(folder + "/Decoy/Garden.unity", SceneId.New(), "Decoy", Color.gray, out _);
                EditorSceneManager.CloseScene(decoy, true);
                AssetDatabase.CreateFolder(folder, "Preview");
                var preview = CreateScene(folder + "/Preview/Garden.unity", gardenId, "Preview Garden", Color.gray, out _);
                EditorSceneManager.CloseScene(preview, true);
            }

            Assert.That(EditorSceneManager.SaveScene(boot, bootPath), Is.True);
            game = AssetDatabase.LoadAssetAtPath<GameConfig>(gamePath);
            game.AssignContent(AssetDatabase.LoadAssetAtPath<ContentConfig>(folder + "/Content.asset"));
            game.AssignInitialEntry(new SceneRegistration(kitchenId, AssetDatabase.AssetPathToGUID(kitchenPath), "Kitchen"));
            game.AddScene(new SceneRegistration(gardenId, AssetDatabase.AssetPathToGUID(gardenPath), "Garden"));
            game.AssignBootstrap(AssetDatabase.LoadAssetAtPath<SceneAsset>(bootPath));
            EditorUtility.SetDirty(game);
            AssetDatabase.SaveAssets();
            if (replaceUntitled)
                EditorSceneManager.NewScene(previousSetup, NewSceneMode.Single);
            else
            {
                SceneManager.SetActiveScene(previous);
                foreach (var scene in new[] { boot, kitchen, garden })
                    EditorSceneManager.CloseScene(scene, true);
            }
            return AssetDatabase.LoadAssetAtPath<GameConfig>(gamePath);
        }

        private static Scene CreateScene(string path, SceneId id, string title, Color background, out GameObject root,
            NewSceneMode mode = NewSceneMode.Additive)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, mode);
            root = new GameObject("Gameplay");
            SceneManager.MoveGameObjectToScene(root, scene);
            root.SetActive(false);
            var entry = new GameObject("Adventure Scene Entry").AddComponent<AdventureSceneEntry>();
            SceneManager.MoveGameObjectToScene(entry.gameObject, scene);
            entry.InitializeTemplate(id, root);
            var camera = new GameObject("Camera", typeof(Camera), typeof(AudioListener)).GetComponent<Camera>();
            SceneManager.MoveGameObjectToScene(camera.gameObject, scene);
            camera.transform.SetParent(root.transform);
            camera.transform.position = new Vector3(0, 0, -10);
            camera.orthographic = true;
            camera.orthographicSize = 5;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = background;
            Label(root.transform, title, new Vector2(0, 2));
            Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
            return scene;
        }

        internal static RuleAction OpenDoorCue() => Action(ActionKind.PlayAnimation, new ActionArgs(text: "OpenDoor"));

        internal static void AddDoorAnimation(string folder, AdventureObjectIdentity door)
        {
            var controller = AnimatorController.CreateAnimatorControllerAtPath(folder + "/BackDoor.controller");
            var machine = controller.layers[0].stateMachine;
            var locked = new Color(.65f, .37f, .24f);
            var unlocked = new Color(.20f, .68f, .39f);
            AddState("LockedIdle", locked, locked, .5f);
            AddState("UnlockedIdle", unlocked, unlocked, .5f);
            AddState("OpenDoor", locked, unlocked, .45f);

            void AddState(string name, Color start, Color end, float duration)
            {
                var clip = new AnimationClip { name = name };
                string[] channels = { "r", "g", "b" };
                for (int channel = 0; channel < channels.Length; channel++)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(SpriteRenderer),
                        $"m_Color.{channels[channel]}"), AnimationCurve.Linear(0, start[channel], duration, end[channel]));
                AssetDatabase.AddObjectToAsset(clip, controller);
                machine.AddState(name).motion = clip;
            }

            var animator = door.gameObject.AddComponent<Animator>();
            animator.runtimeAnimatorController = controller;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var binding = door.gameObject.AddComponent<AnimationBinding>();
            using var data = new SerializedObject(binding);
            data.FindProperty("animator").objectReferenceValue = animator;
            var stable = data.FindProperty("stateMap");
            stable.arraySize = 2;
            SetStable(0, "Locked");
            SetStable(1, "Unlocked");

            void SetStable(int index, string state)
            {
                var entry = stable.GetArrayElementAtIndex(index);
                entry.FindPropertyRelative("state.value").stringValue = state;
                entry.FindPropertyRelative("statePath").stringValue = $"Base Layer.{state}Idle";
            }

            var cues = data.FindProperty("cueMap");
            cues.arraySize = 1;
            var cue = cues.GetArrayElementAtIndex(0);
            cue.FindPropertyRelative("key").stringValue = "OpenDoor";
            cue.FindPropertyRelative("statePath").stringValue = "Base Layer.OpenDoor";
            data.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        private static AdventureObjectIdentity CreateDoor(string folder, GameObject root, string name, float x,
            out GameObject prefab, GameObject source = null)
        {
            if (!source)
            {
                var template = new GameObject("Door", typeof(BoxCollider2D), typeof(SpriteRenderer));
                var renderer = template.GetComponent<SpriteRenderer>();
                renderer.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
                renderer.color = new Color(.65f, .37f, .24f);
                template.GetComponent<BoxCollider2D>().size = new Vector2(1.5f, 1.5f);
                source = PrefabUtility.SaveAsPrefabAsset(template, folder + "/Door.prefab");
                UnityEngine.Object.DestroyImmediate(template);
            }

            prefab = source;
            var obj = (GameObject)PrefabUtility.InstantiatePrefab(source, root.scene);
            obj.transform.SetParent(root.transform, false);
            return ConfigureObject(obj, name, x, "Locked", "Unlocked", true);
        }

        private static AdventureObjectIdentity CreateObject(GameObject root, string name, float x, Color color,
            string initial, string alternate = null, bool availableAfter = true)
        {
            var obj = new GameObject(name, typeof(BoxCollider2D), typeof(SpriteRenderer));
            SceneManager.MoveGameObjectToScene(obj, root.scene);
            obj.transform.SetParent(root.transform, false);
            var renderer = obj.GetComponent<SpriteRenderer>();
            renderer.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            renderer.color = color;
            obj.GetComponent<BoxCollider2D>().size = new Vector2(1.5f, 1.5f);
            return ConfigureObject(obj, name, x, initial, alternate, availableAfter);
        }

        private static AdventureObjectIdentity ConfigureObject(GameObject obj, string name, float x, string initial,
            string alternate, bool availableAfter)
        {
            obj.name = name;
            obj.transform.localPosition = new Vector3(x, 0);
            if (obj.GetComponent<SpriteRenderer>().sprite is Sprite sprite)
                obj.transform.localScale = Vector3.one / Mathf.Max(sprite.bounds.size.x, .1f);
            obj.GetComponent<BoxCollider2D>().size = Vector2.one * (1.25f / obj.transform.localScale.x);

            var identity = obj.AddComponent<AdventureObjectIdentity>();
            using (var data = new SerializedObject(identity))
            {
                data.FindProperty("instanceId").stringValue = RuleAuthoring.NewId();
                data.FindProperty("authoredDefaults.state.value").stringValue = initial;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var label = Label(obj.transform, name == "BrassKey" ? "Brass Key" : name == "BackDoor" ? "Back Door" :
                name == "SpareDoor" ? "Spare Door" : "Return Gate", new Vector2(0, -1.1f) / obj.transform.localScale.x);
            var visual = obj.AddComponent<ObjectStateBinding>();
            using (var data = new SerializedObject(visual))
            {
                data.FindProperty("targetId").stringValue = identity.InstanceId;
                var map = data.FindProperty("presentationMap");
                map.arraySize = alternate == null ? 1 : 2;
                SetPresentation(map.GetArrayElementAtIndex(0), initial, true);
                if (alternate != null)
                {
                    var changed = map.GetArrayElementAtIndex(1);
                    SetPresentation(changed, alternate, availableAfter);
                    if (name == "SpareDoor")
                        changed.FindPropertyRelative("interactable").boolValue = false;
                }
                var renderers = data.FindProperty("renderers");
                renderers.arraySize = 2;
                renderers.GetArrayElementAtIndex(0).objectReferenceValue = obj.GetComponent<SpriteRenderer>();
                renderers.GetArrayElementAtIndex(1).objectReferenceValue = label.GetComponent<MeshRenderer>();
                var colliders = data.FindProperty("colliders2D");
                colliders.arraySize = 1;
                colliders.GetArrayElementAtIndex(0).objectReferenceValue = obj.GetComponent<BoxCollider2D>();
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            return identity;
        }

        private static TextMesh Label(Transform parent, string text, Vector2 position)
        {
            var label = new GameObject(text).AddComponent<TextMesh>();
            SceneManager.MoveGameObjectToScene(label.gameObject, parent.gameObject.scene);
            label.transform.SetParent(parent, false);
            label.transform.localPosition = new Vector3(position.x, position.y, -.1f);
            label.characterSize = .1f / parent.lossyScale.x;
            label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.GetComponent<MeshRenderer>().sharedMaterial = label.font.material;
            label.fontSize = 36;
            label.anchor = TextAnchor.MiddleCenter;
            label.text = text;
            return label;
        }

        private static void SetPresentation(SerializedProperty property, string state, bool available)
        {
            property.FindPropertyRelative("state.value").stringValue = state;
            property.FindPropertyRelative("visible").boolValue = available;
            property.FindPropertyRelative("interactable").boolValue = available;
        }

        private static void Rules(string folder, AdventureObjectIdentity owner, params TriggerBinding[] triggers)
        {
            var set = RuleAuthoring.Create(owner, $"{folder}/{owner.name}.asset");
            JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(new RuleData
            {
                ruleSetId = set.RuleSetId, ownerObjectId = owner.InstanceId, triggerBindings = triggers
            }), set);
            EditorUtility.SetDirty(set);
            Edit(RuleAuthoring.FindBinding(owner), "visualBinding", owner.GetComponent<ObjectStateBinding>());
        }

        [Serializable]
        private sealed class RuleData
        {
            public string ruleSetId;
            public string ownerObjectId;
            public TriggerBinding[] triggerBindings;
        }

        private static void SetScene(SerializedObject data, string property, SceneId value) =>
            data.FindProperty(property + ".value").stringValue = value.ToString();

        private static void Edit(UnityEngine.Object value, string property, UnityEngine.Object reference)
        {
            using var data = new SerializedObject(value);
            data.FindProperty(property).objectReferenceValue = reference;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        private static RuleCondition IsState(string key) =>
            new(ConditionKind.ObjectStateEquals, objectState: new ObjectStateKey(key));
        private static RuleAction SetState(string key) =>
            Action(ActionKind.SetObjectState, new ActionArgs(objectState: new ObjectStateKey(key)));
        private static RuleAction Load(SceneId id) => Action(ActionKind.LoadScene, new ActionArgs(scene: id));
        private static RuleAction Action(ActionKind kind, ActionArgs args) => new(RuleAuthoring.NewId(), kind, args);
        private static InteractionRule Rule(RuleCondition[] conditions, params RuleAction[] actions) =>
            new(RuleAuthoring.NewId(), true, conditions, actions);
    }
}
