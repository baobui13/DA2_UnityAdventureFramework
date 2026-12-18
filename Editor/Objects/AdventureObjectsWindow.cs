using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class AdventureObjectsWindow : EditorWindow
    {
        [SerializeField] private string sceneGuid;
        [SerializeField] private GameConfig game;
        [SerializeField] private GameObject selectedPrefab;
        [SerializeField] private AdventureObjectIdentity selectedObject;

        private Label sceneLabel;
        private Button newPrefab;
        private Button editPrefab;
        private Button openScene;
        private Button placeObject;
        private ObjectField prefabField;
        private TextField instanceName;
        private ScrollView objectList;
        private VisualElement details;
        private HelpBox error;

        public static void Open(SceneInfo scene, AdventureObjectIdentity selection = null, GameConfig game = null)
        {
            var window = GetWindow<AdventureObjectsWindow>("Adventure Objects");
            window.minSize = new Vector2(380, 340);
            if (selection || window.sceneGuid != scene.Guid)
                window.selectedObject = selection;
            window.sceneGuid = scene.Guid;
            window.game = game;
            window.Refresh();
        }

        private void OnEnable()
        {
            EditorApplication.hierarchyChanged += Refresh;
            EditorApplication.projectChanged += Refresh;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneClosed += OnSceneClosed;
            Undo.undoRedoPerformed += Refresh;
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Refresh;
            EditorApplication.projectChanged -= Refresh;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneClosed -= OnSceneClosed;
            Undo.undoRedoPerformed -= Refresh;
        }

        public void CreateGUI()
        {
            var root = rootVisualElement;
            root.Clear();
            root.style.paddingLeft = 8;
            root.style.paddingRight = 8;

            sceneLabel = new Label();
            root.Add(sceneLabel);
            openScene = new Button(() => Run(() => SceneAssetCommands.Open(GetSceneInfo()))) { text = "Open Scene Additive" };
            root.Add(openScene);

            prefabField = new ObjectField("Prefab")
            {
                objectType = typeof(GameObject),
                allowSceneObjects = false
            };
            prefabField.RegisterValueChangedCallback(evt =>
            {
                selectedPrefab = evt.newValue as GameObject;
                error.style.display = DisplayStyle.None;
                Refresh();
            });
            root.Add(prefabField);

            var prefabActions = new VisualElement();
            prefabActions.style.flexDirection = FlexDirection.Row;
            newPrefab = new Button(() => Run(CreatePrefab)) { text = "New Prefab" };
            editPrefab = new Button(() => Run(() => ObjectAuthoring.EditPrefab(PrefabCatalog.GetReference(selectedPrefab))))
                { text = "Edit Prefab" };
            prefabActions.Add(new Button(BrowsePrefabs) { text = "Browse Prefabs" });
            prefabActions.Add(newPrefab);
            prefabActions.Add(editPrefab);
            root.Add(prefabActions);

            instanceName = new TextField("Instance name");
            root.Add(instanceName);
            placeObject = new Button(() => Run(() =>
            {
                selectedObject = game
                    ? ObjectAuthoring.Place(PrefabCatalog.GetReference(selectedPrefab), game, sceneGuid, instanceName.value)
                    : ObjectAuthoring.Place(selectedPrefab, GetLoadedScene(), instanceName.value);
                instanceName.value = string.Empty;
                SelectInHierarchy(selectedObject);
            })) { text = "Place Object" };
            root.Add(placeObject);

            objectList = new ScrollView();
            objectList.style.flexGrow = 1;
            root.Add(objectList);
            details = new VisualElement();
            root.Add(details);
            error = new HelpBox(string.Empty, HelpBoxMessageType.Error);
            error.style.display = DisplayStyle.None;
            root.Add(error);
            Refresh();
        }

        private SceneInfo GetSceneInfo()
        {
            return SceneCatalog.Resolve(sceneGuid, "Assets");
        }

        private Scene GetLoadedScene()
        {
            SceneInfo info = GetSceneInfo();
            return info.Status == SceneStatus.Available ? SceneManager.GetSceneByPath(info.Path) : default;
        }

        private void BrowsePrefabs()
        {
            var menu = new GenericMenu();
            foreach (var item in PrefabCatalog.Read())
            {
                menu.AddItem(new GUIContent(item.Path["Assets/".Length..]), false, () => Run(() =>
                {
                    selectedPrefab = PrefabCatalog.Resolve(item.Reference);
                    if (!selectedPrefab)
                        throw new InvalidOperationException("The selected prefab asset is unavailable.");
                }));
            }
            if (menu.GetItemCount() == 0)
                menu.AddDisabledItem(new GUIContent("No prefabs under Assets"));
            menu.ShowAsContext();
        }

        private void CreatePrefab()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Create Adventure Prefab", "New Prefab", "prefab", "Choose a prefab path under Assets.");
            if (string.IsNullOrEmpty(path))
                return;

            selectedPrefab = ObjectAuthoring.CreatePrefab(path);
            EditorGUIUtility.PingObject(selectedPrefab);
        }

        private void Refresh()
        {
            if (sceneLabel == null)
                return;

            SceneInfo info = GetSceneInfo();
            Scene scene = info.Status == SceneStatus.Available ? SceneManager.GetSceneByPath(info.Path) : default;
            bool loaded = SceneCatalog.IsLoadedScene(scene);
            bool editable = !EditorApplication.isPlayingOrWillChangePlaymode;
            sceneLabel.text = info.Status == SceneStatus.Available
                ? $"Scene: {info.Name}{(loaded ? "" : " (closed)")}"
                : "Scene asset unavailable";
            sceneLabel.tooltip = info.Path;
            openScene.style.display = loaded ? DisplayStyle.None : DisplayStyle.Flex;
            openScene.SetEnabled(editable && info.Status == SceneStatus.Available);
            newPrefab.SetEnabled(editable);
            editPrefab.SetEnabled(editable && selectedPrefab);
            placeObject.SetEnabled(editable && loaded && selectedPrefab && PrefabStageUtility.GetCurrentPrefabStage() == null);
            prefabField.SetValueWithoutNotify(selectedPrefab);

            var objects = ObjectAuthoring.List(scene, game);
            if (!selectedObject || selectedObject.gameObject.scene != scene)
                selectedObject = null;

            var byId = ObjectAuthoring.ListLoadedIdentities(game, scene)
                .ToLookup(item => item.InstanceId, StringComparer.OrdinalIgnoreCase);
            var conflicts = selectedObject
                ? byId[selectedObject.InstanceId].Where(item => item != selectedObject).ToArray()
                : Array.Empty<AdventureObjectIdentity>();
            objectList.Clear();
            foreach (var item in objects)
            {
                bool invalid = !ObjectAuthoring.IsValidId(item.InstanceId) || byId[item.InstanceId].Skip(1).Any();
                string marker = selectedObject == item ? "  •" : "";
                var button = new Button(() =>
                {
                    selectedObject = item;
                    SelectInHierarchy(item);
                    Refresh();
                })
                {
                    text = item.name + (invalid ? "  (check ID)" : "") + marker,
                    tooltip = item.InstanceId
                };
                objectList.Add(button);
            }

            if (loaded && objects.Count == 0)
                objectList.Add(new Label("No adventure objects in this scene."));

            DrawDetails(editable && PrefabStageUtility.GetCurrentPrefabStage() == null, conflicts);
        }

        private void DrawDetails(bool editable, IReadOnlyList<AdventureObjectIdentity> conflicts)
        {
            details.Clear();
            var item = selectedObject;
            if (!item)
                return;

            var prefab = PrefabUtility.GetCorrespondingObjectFromSource(item.gameObject);
            details.Add(new Label(prefab ? $"Prefab: {prefab.name}" : "No prefab link"));
            details.Add(new Label($"ID: {item.InstanceId}") { tooltip = item.InstanceId });
            var name = new TextField("Name") { value = item.name };
            details.Add(name);
            details.Add(new Button(() => Run(() => ObjectAuthoring.Rename(item, name.value))) { text = "Rename" });
            details.Add(new Button(() => Run(() =>
            {
                bool rebindRules = ObjectAuthoring.HasRulesInSubtree(item.gameObject);
                selectedObject = ObjectAuthoring.Duplicate(item, game);
                SelectInHierarchy(selectedObject);
                if (rebindRules)
                    ShowNotification(new GUIContent("Assign rules to the duplicated objects."));
            })) { text = "Duplicate Object" });

            if (!ObjectAuthoring.IsValidId(item.InstanceId))
                details.Add(new Button(() => Run(() => ObjectAuthoring.RepairId(item, game))) { text = "Assign New ID" });
            else if (conflicts.Count != 0)
            {
                details.Add(new HelpBox("Choose the canonical instance. This copy receives a new ID and needs its rules rebound.",
                    HelpBoxMessageType.Warning));
                details.Add(new Button(() =>
                {
                    var menu = new GenericMenu();
                    foreach (var canonical in conflicts)
                        menu.AddItem(new GUIContent(ObjectLocator(canonical)), false,
                            () => Run(() => ObjectAuthoring.RepairId(item, game, canonical)));
                    menu.ShowAsContext();
                }) { text = "Choose Canonical Object…" });
            }

            if (game)
            {
                var destinations = game.Scenes.Where(registration => registration.UnityGuid != sceneGuid)
                    .Where(registration => SceneCatalog.Resolve(registration.UnityGuid, "Assets").OpenStatus
                        == SceneOpenStatus.Loaded).ToArray();
                if (destinations.Length != 0)
                    details.Add(new Button(() =>
                    {
                        var menu = new GenericMenu();
                        foreach (var destination in destinations)
                            menu.AddItem(new GUIContent(destination.DisplayName), false, () => Run(() =>
                            {
                                ObjectAuthoring.Move(item, game, destination.UnityGuid);
                                sceneGuid = destination.UnityGuid;
                                SelectInHierarchy(item);
                            }));
                        menu.ShowAsContext();
                    }) { text = "Move to Scene…" });
            }

            details.Add(new Button(() => Run(() =>
            {
                if (!EditorUtility.DisplayDialog("Delete Adventure Object",
                        $"Remove {item.name} from {item.gameObject.scene.name}? This operation can be undone.",
                        "Delete Object", "Cancel"))
                    return;

                ObjectAuthoring.Delete(item, game);
                selectedObject = null;
            })) { text = "Delete Object..." });
            details.SetEnabled(editable);
        }

        private static string ObjectLocator(AdventureObjectIdentity item)
        {
            var path = new Stack<string>();
            for (Transform current = item.transform; current; current = current.parent)
                path.Push($"{current.name} [{current.GetSiblingIndex()}]".Replace('/', '∕'));
            return item.gameObject.scene.path.Replace('/', '∕') + " · " + string.Join(" › ", path);
        }

        private static void SelectInHierarchy(AdventureObjectIdentity item)
        {
            Selection.activeGameObject = item.gameObject;
            EditorGUIUtility.PingObject(item.gameObject);
        }

        private void Run(Action action)
        {
            error.style.display = DisplayStyle.None;
            try
            {
                action();
                Refresh();
            }
            catch (Exception exception)
            {
                error.text = exception.Message;
                error.style.display = DisplayStyle.Flex;
                if (exception is not InvalidOperationException)
                    Debug.LogException(exception);
            }
        }

        private void OnPlayModeStateChanged(PlayModeStateChange _) => Refresh();
        private void OnSceneOpened(Scene _, OpenSceneMode mode) => Refresh();
        private void OnSceneClosed(Scene _) => Refresh();
    }
}
