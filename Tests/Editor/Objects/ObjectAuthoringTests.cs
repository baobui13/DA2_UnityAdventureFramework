using System;
using System.Linq;
using System.Collections;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class ObjectAuthoringTests
    {
        private sealed class TestRuleSet : ObjectRuleSet { }

        private string folder;
        private Scene kitchen;
        private Scene hall;
        private Scene previousActive;

        [SetUp]
        public void SetUp()
        {
            previousActive = SceneManager.GetActiveScene();
            folder = AssetDatabase.GUIDToAssetPath(
                AssetDatabase.CreateFolder("Assets", "__DA2ObjectTests_" + Guid.NewGuid().ToString("N")));
            kitchen = OpenFixture("Kitchen");
            hall = OpenFixture("Hall");
        }

        private Scene OpenFixture(string name)
        {
            string guid = SceneAssetCommands.Create(folder, name);
            return EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(guid), OpenSceneMode.Additive);
        }

        [TearDown]
        public void TearDown()
        {
            if (previousActive.IsValid() && previousActive.isLoaded)
                SceneManager.SetActiveScene(previousActive);
            if (hall.IsValid() && hall.isLoaded)
                EditorSceneManager.CloseScene(hall, true);
            if (kitchen.IsValid() && kitchen.isLoaded)
                EditorSceneManager.CloseScene(kitchen, true);
            if (!string.IsNullOrEmpty(folder))
                AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void CatalogTracksGuidAfterRenameAndRejectsDeletedOrAmbiguousPrefabPaths()
        {
            var first = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var reference = PrefabCatalog.GetReference(first);
            Assert.That(PrefabCatalog.Read(folder).Count, Is.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.CreatePrefab(folder + "/door.prefab"));
            Assert.That(AssetDatabase.RenameAsset(AssetDatabase.GetAssetPath(first), "Gate"), Is.Empty);
            Assert.That(AssetDatabase.GetAssetPath(PrefabCatalog.Resolve(reference)), Is.EqualTo(folder + "/Gate.prefab"));
            Assert.That(AssetDatabase.DeleteAsset(folder + "/Gate.prefab"), Is.True);
            Assert.That(PrefabCatalog.Resolve(reference), Is.Null);
            Assert.That(PrefabCatalog.Read(folder), Is.Empty);
        }

        [Test]
        public void CatalogPlacesVariantsAndRejectsIdentityOnPrefabAssets()
        {
            var source = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(source, kitchen);
            var variant = PrefabUtility.SaveAsPrefabAsset(instance, folder + "/DoorVariant.prefab", out bool saved);
            UnityEngine.Object.DestroyImmediate(instance);
            Assert.That(saved, Is.True);
            Assert.That(PrefabUtility.GetPrefabAssetType(variant), Is.EqualTo(PrefabAssetType.Variant));
            var identity = ObjectAuthoring.Place(variant, kitchen, "Variant Instance");
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(identity.gameObject), Is.EqualTo(variant));

            string invalidPath = folder + "/Invalid.prefab";
            var invalidRoot = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Prefab With Identity");
            var inherited = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Child Identity");
            inherited.transform.SetParent(invalidRoot.transform);
            ObjectAuthoring.Register(inherited, kitchen);
            var invalid = PrefabUtility.SaveAsPrefabAsset(invalidRoot, invalidPath, out saved);
            UnityEngine.Object.DestroyImmediate(invalidRoot);
            Assert.That(saved, Is.True);
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Place(invalid, kitchen, null));
            Assert.That(ObjectAuthoring.List(kitchen).Count, Is.EqualTo(1));
        }

        [Test]
        public void PrefabStageIsExcludedFromGameplaySceneAndPlacement()
        {
            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var reference = PrefabCatalog.GetReference(prefab);
            ObjectAuthoring.EditPrefab(reference);
            try
            {
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                Assert.That(stage, Is.Not.Null);
                Assert.That(stage.assetPath, Is.EqualTo(folder + "/Door.prefab"));
                Assert.That(SceneCatalog.Resolve(reference.AssetGuid, folder).ScopeStatus, Is.EqualTo(SceneStatus.Missing));
                Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Place(prefab, stage.scene, null));
            }
            finally
            {
                StageUtility.GoToMainStage();
            }
        }

        [Test]
        public void GamePlacementTargetsInactiveGameplayRootAndPersistsInstanceOverrides()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/GameConfig.asset");
            string kitchenGuid = AssetDatabase.AssetPathToGUID(kitchen.path);
            string hallGuid = AssetDatabase.AssetPathToGUID(hall.path);
            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var reference = PrefabCatalog.GetReference(prefab);
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Place(reference, game, kitchenGuid, null));
            Assert.That(GameplaySceneCommands.Register(game, kitchenGuid).Status, Is.EqualTo(CommandStatus.Success));
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Place(reference, game, kitchenGuid, null));
            Assert.That(GameplaySceneCommands.Register(game, hallGuid).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(GameplaySceneCommands.Setup(game, kitchenGuid).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(GameplaySceneCommands.Setup(game, hallGuid).Status, Is.EqualTo(CommandStatus.Success));
            var kitchenRoot = SceneEntry(kitchen).GameplayRoot;
            var hallRoot = SceneEntry(hall).GameplayRoot;
            Assert.That(SceneManager.SetActiveScene(hall), Is.True);
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.SaveScene(hall), Is.True);

            var backDoor = ObjectAuthoring.Place(reference, game, kitchenGuid, "Back Door");
            var frontDoor = ObjectAuthoring.Place(reference, game, hallGuid, "Front Door");
            string backId = backDoor.InstanceId;
            Assert.That(backDoor.transform.parent, Is.EqualTo(kitchenRoot.transform));
            Assert.That(frontDoor.transform.parent, Is.EqualTo(hallRoot.transform));
            Assert.That(backId, Is.Not.EqualTo(frontDoor.InstanceId));
            Assert.That(kitchen.isDirty && hall.isDirty, Is.True);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(hall));

            Undo.PerformUndo();
            Assert.That(ObjectAuthoring.List(hall), Is.Empty);
            Assert.That(ObjectAuthoring.List(kitchen).Count, Is.EqualTo(1));
            Undo.PerformRedo();
            Assert.That(ObjectAuthoring.List(hall).Count, Is.EqualTo(1));

            var position = new Vector3(4, 2, 0);
            using (var edit = new SerializedObject(backDoor.transform))
            {
                edit.FindProperty("m_LocalPosition").vector3Value = position;
                edit.ApplyModifiedProperties();
            }
            Assert.That(ObjectAuthoring.List(hall)[0].transform.localPosition, Is.EqualTo(Vector3.zero));
            string path = kitchen.path;
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Place(reference, game, kitchenGuid, null));
            kitchen = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var reopened = ObjectAuthoring.List(kitchen)[0];
            Assert.That(reopened.InstanceId, Is.EqualTo(backId));
            Assert.That(reopened.name, Is.EqualTo("Back Door"));
            Assert.That(reopened.transform.localPosition, Is.EqualTo(position));
            Assert.That(reopened.transform.parent, Is.EqualTo(SceneEntry(kitchen).GameplayRoot.transform));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(reopened.gameObject), Is.EqualTo(prefab));
            Assert.That(prefab.GetComponent<AdventureObjectIdentity>(), Is.Null);
        }

        [Test]
        public void RegistryExposesSerializedDefaultsAndPresentationForLocalBinding()
        {
            var id = SceneId.New();
            var root = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Gameplay");
            var entry = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Entry").AddComponent<AdventureSceneEntry>();
            entry.InitializeTemplate(id, root);
            var door = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Door");
            door.transform.SetParent(root.transform);
            var identity = ObjectAuthoring.Register(door, kitchen);
            using (var data = new SerializedObject(identity))
            {
                data.FindProperty("authoredDefaults").FindPropertyRelative("state").FindPropertyRelative("value").stringValue = "Closed";
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var presentation = door.AddComponent<ObjectStateBinding>();
            using (var data = new SerializedObject(presentation))
            {
                data.FindProperty("targetId").stringValue = identity.InstanceId;
                var map = data.FindProperty("presentationMap");
                map.arraySize = 1;
                var closed = map.GetArrayElementAtIndex(0);
                closed.FindPropertyRelative("state").FindPropertyRelative("value").stringValue = "Closed";
                closed.FindPropertyRelative("visible").boolValue = true;
                closed.FindPropertyRelative("interactable").boolValue = false;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            var binding = door.AddComponent<ObjectBinding>();
            using (var data = new SerializedObject(binding))
            {
                data.FindProperty("targetId").stringValue = identity.InstanceId;
                data.FindProperty("visualBinding").objectReferenceValue = presentation;
                data.ApplyModifiedPropertiesWithoutUndo();
            }

            root.SetActive(false);
            string instanceId = identity.InstanceId;
            string path = kitchen.path;
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
            kitchen = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);

            Assert.That(SceneObjectRegistry.TryCreate(SceneEntry(kitchen), out var registry, out var error), Is.True, error?.Message);
            Assert.That(registry.TryGet(instanceId, out var savedIdentity), Is.True);
            Assert.That(registry.TryGetBinding(instanceId, out var savedBinding), Is.True);
            Assert.That(registry.TryGetStateBinding(instanceId, out var savedPresentation), Is.True);
            Assert.That(savedBinding.VisualBinding, Is.EqualTo(savedPresentation));
            Assert.That(savedPresentation.TryGetPresentation(savedIdentity.AuthoredDefaults.State, out var mapped), Is.True);
            Assert.That(mapped.Visible, Is.True);
            Assert.That(mapped.Interactable, Is.False);
            Assert.That(savedPresentation.TryGetPresentation(new ObjectStateKey("Open"), out _), Is.False);

            var external = ObjectFactory.CreateGameObject(hall, HideFlags.None, "Collider in another scene", typeof(BoxCollider2D))
                .GetComponent<BoxCollider2D>();
            using (var data = new SerializedObject(savedPresentation))
            {
                var colliders = data.FindProperty("colliders2D");
                colliders.arraySize = 1;
                colliders.GetArrayElementAtIndex(0).objectReferenceValue = external;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            Assert.That(savedPresentation.Colliders2D[0], Is.EqualTo(external));
            Assert.That(SceneObjectRegistry.TryCreate(SceneEntry(kitchen), out registry, out var foreign), Is.False);
            Assert.That(registry, Is.Null);
            Assert.That(foreign.Code, Is.EqualTo("OBJECT_PRESENTATION_COMPONENT_INVALID"));
        }

        private static AdventureSceneEntry SceneEntry(Scene scene) =>
            System.Array.Find(scene.GetRootGameObjects(), root => root.GetComponent<AdventureSceneEntry>())
                .GetComponent<AdventureSceneEntry>();

        [Test]
        public void PlacesObjectsInRequestedScenesAndKeepsPrefabReusable()
        {
            string path = folder + "/Door.prefab";
            GameObject prefab = ObjectAuthoring.CreatePrefab(path);
            Assert.That(prefab.GetComponents<Component>(), Has.Length.EqualTo(1));
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.CreatePrefab(path));
            Assert.That(SceneManager.SetActiveScene(hall), Is.True);

            var backDoor = ObjectAuthoring.Place(prefab, kitchen, "BackDoor");
            var frontDoor = ObjectAuthoring.Place(prefab, hall, "FrontDoor");
            string backDoorId = backDoor.InstanceId;

            Assert.That(backDoorId, Is.Not.Empty);
            Assert.That(frontDoor.InstanceId, Is.Not.EqualTo(backDoorId));
            Assert.That(ObjectAuthoring.List(kitchen), Is.EqualTo(new[] { backDoor }));
            Assert.That(ObjectAuthoring.List(hall), Is.EqualTo(new[] { frontDoor }));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(backDoor.gameObject), Is.EqualTo(prefab));
            Assert.That(prefab.GetComponent<AdventureObjectIdentity>(), Is.Null);

            ObjectAuthoring.Rename(backDoor, "GardenDoor");
            Assert.That(backDoor.InstanceId, Is.EqualTo(backDoorId));
            Assert.That(frontDoor.name, Is.EqualTo("FrontDoor"));
            Assert.That(prefab.name, Is.EqualTo("Door"));

            string scenePath = folder + "/Kitchen.unity";
            Assert.That(EditorSceneManager.SaveScene(kitchen, scenePath), Is.True);
            Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
            kitchen = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);

            var reloaded = ObjectAuthoring.List(kitchen)[0];
            Assert.That(reloaded.InstanceId, Is.EqualTo(backDoorId));
            Assert.That(reloaded.name, Is.EqualTo("GardenDoor"));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(reloaded.gameObject), Is.EqualTo(prefab));
        }

        [Test]
        public void ObjectGraphRetainsLayoutWithoutChangingSceneTransform()
        {
            GameObject prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var door = ObjectAuthoring.Place(prefab, kitchen, "BackDoor");
            var hallDoor = ObjectAuthoring.Place(prefab, hall, "FrontDoor");
            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            AssetDatabase.CreateAsset(workspace, folder + "/Workspace.asset");
            var layout = new Rect(-184, 212, 280, 130);
            var worldPosition = door.transform.position;

            workspace.CommitObjectLayout("kitchen", door.InstanceId, layout);
            ObjectAuthoring.Rename(door, "GardenDoor");
            var kitchenGraph = ObjectGraphNode.Build(workspace, "kitchen", ObjectAuthoring.ListSceneObjects(kitchen));
            var hallGraph = ObjectGraphNode.Build(workspace, "hall", ObjectAuthoring.ListSceneObjects(hall));

            Assert.That(kitchenGraph.Count, Is.EqualTo(1));
            Assert.That(kitchenGraph[0].Object, Is.EqualTo(door));
            Assert.That(kitchenGraph[0].Title, Is.EqualTo("GardenDoor"));
            Assert.That(kitchenGraph[0].Layout, Is.EqualTo(layout));
            Assert.That(door.transform.position, Is.EqualTo(worldPosition));
            Assert.That(hallGraph.Count, Is.EqualTo(1));
            Assert.That(hallGraph[0].Object, Is.EqualTo(hallDoor));
            Assert.That(hallGraph[0].Layout, Is.Not.EqualTo(layout));

            var copy = ObjectAuthoring.Duplicate(door);
            using var serialized = new SerializedObject(copy);
            serialized.FindProperty("instanceId").stringValue = door.InstanceId;
            serialized.ApplyModifiedProperties();
            var conflictingGraph = ObjectGraphNode.Build(workspace, "kitchen", ObjectAuthoring.ListSceneObjects(kitchen));

            Assert.That(conflictingGraph.Count, Is.EqualTo(2));
            Assert.That(conflictingGraph[0].ViewKey, Is.Not.EqualTo(conflictingGraph[1].ViewKey));
            Assert.That(conflictingGraph[0].CanEditLayout || conflictingGraph[1].CanEditLayout, Is.False);
            Assert.That(workspace.TryGetObjectLayout("kitchen", door.InstanceId, out Rect saved), Is.True);
            Assert.That(saved, Is.EqualTo(layout));
        }

        [Test]
        public void ExpandedFrameContainsChildrenAndRegisteredObjectKeepsItsIdentity()
        {
            GameObject prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var placed = ObjectAuthoring.Place(prefab, kitchen, "Door");
            var existing = new GameObject("Existing");
            SceneManager.MoveGameObjectToScene(existing, kitchen);
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Register(existing, hall));

            var registered = ObjectAuthoring.Register(existing, kitchen);
            Assert.That(ObjectAuthoring.Register(existing, kitchen), Is.SameAs(registered));
            Assert.That(registered.InstanceId, Is.Not.Empty.And.Not.EqualTo(placed.InstanceId));

            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            AssetDatabase.CreateAsset(workspace, folder + "/Workspace.asset");
            workspace.CommitObjectLayout("kitchen", placed.InstanceId, new Rect(-180, -64, 220, 112));
            var children = ObjectGraphNode.Build(workspace, "kitchen", ObjectAuthoring.ListSceneObjects(kitchen));
            var collapsed = new Rect(220, -110, 236, 112);
            Rect frame = CanvasViewport.GetFrameBounds(collapsed, children, out Vector2 offset);
            Assert.That(frame.position, Is.EqualTo(collapsed.position));
            foreach (var child in children)
            {
                Assert.That(child.Layout.xMin + offset.x, Is.GreaterThan(0));
                Assert.That(child.Layout.yMin + offset.y, Is.GreaterThan(0));
                Assert.That(child.Layout.xMax + offset.x, Is.LessThan(frame.width));
                Assert.That(child.Layout.yMax + offset.y, Is.LessThan(frame.height));
            }
        }

        [Test]
        public void GraphDiscoversNativeHierarchyObjectsWithoutAddingIdentity()
        {
            var parent = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Parent");
            var child = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Native child");
            child.transform.SetParent(parent.transform);
            child.SetActive(false);
            ObjectFactory.CreateGameObject(hall, HideFlags.None, "Other scene");

            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            AssetDatabase.CreateAsset(workspace, folder + "/Workspace.asset");
            string scenePath = folder + "/Kitchen.unity";
            Assert.That(EditorSceneManager.SaveScene(kitchen, scenePath), Is.True);
            string guid = AssetDatabase.AssetPathToGUID(scenePath);
            var nodes = ObjectGraphNode.Build(workspace, guid, ObjectAuthoring.ListSceneObjects(kitchen));
            Assert.That(nodes.Count, Is.EqualTo(2));
            Assert.That(nodes[1].Target, Is.EqualTo(child));
            Assert.That(nodes[1].Object, Is.Null);
            Assert.That(nodes[1].CanEditLayout, Is.True);

            var layout = new Rect(140, 160, 240, 112);
            workspace.CommitObjectLayout(guid, nodes[1].LayoutId, layout);
            ObjectAuthoring.Rename(child, "Renamed");
            nodes = ObjectGraphNode.Build(workspace, guid, ObjectAuthoring.ListSceneObjects(kitchen));
            Assert.That(nodes[1].Title, Is.EqualTo("Renamed"));
            Assert.That(nodes[1].Layout, Is.EqualTo(layout));
            Assert.That(child.GetComponent<AdventureObjectIdentity>(), Is.Null);

            ObjectAuthoring.Delete(child);
            Assert.That(ObjectAuthoring.ListSceneObjects(kitchen), Is.EqualTo(new[] { parent }));
        }

        [Test]
        public void DuplicateSubtreeRekeysLocalBindingsAndUndoRestoresTheCopyWithItsNewIds()
        {
            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Duplicate.prefab");
            var original = ObjectAuthoring.Place(prefab, kitchen, "Door");
            var latch = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Latch");
            latch.transform.SetParent(original.transform);
            var child = ObjectAuthoring.Register(latch, kitchen);
            var ruleSet = ScriptableObject.CreateInstance<TestRuleSet>();
            AssetDatabase.CreateAsset(ruleSet, folder + "/Rules.asset");
            var bindingHolder = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Latch bindings");
            bindingHolder.transform.SetParent(original.transform);
            SetBindings(child, ruleSet, bindingHolder);
            Assert.That(ObjectAuthoring.HasRulesInSubtree(original.gameObject), Is.True);

            var copy = ObjectAuthoring.Duplicate(original);
            var copyChild = copy.GetComponentsInChildren<AdventureObjectIdentity>(true)[1];
            string[] copyIds = { copy.InstanceId, copyChild.InstanceId };
            Assert.That(copyIds, Is.Unique);
            Assert.That(copy.InstanceId, Is.Not.EqualTo(original.InstanceId));
            Assert.That(copyChild.InstanceId, Is.Not.EqualTo(child.InstanceId));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(copy.gameObject), Is.EqualTo(prefab));
            var copyBinding = copy.GetComponentInChildren<ObjectBinding>(true);
            var copyVisual = copy.GetComponentInChildren<ObjectStateBinding>(true);
            Assert.That(copyBinding.TargetId, Is.EqualTo(copyChild.InstanceId));
            Assert.That(copyVisual.TargetId, Is.EqualTo(copyChild.InstanceId));
            Assert.That(copyBinding.VisualBinding, Is.SameAs(copyVisual));
            Assert.That(copyBinding.RuleSet, Is.Null);
            Assert.That(ObjectAuthoring.HasRulesInSubtree(copy.gameObject), Is.False);
            Assert.That(bindingHolder.GetComponent<ObjectBinding>().RuleSet, Is.EqualTo(ruleSet));

            Undo.PerformUndo();
            Assert.That(ObjectAuthoring.List(kitchen), Has.Count.EqualTo(2));
            Undo.PerformRedo();
            Assert.That(ObjectAuthoring.List(kitchen).Select(item => item.InstanceId), Is.SupersetOf(copyIds));
        }

        [Test]
        public void FixNativeDuplicatePreservesCanonicalIdentityAndUndoRestoresTheDuplicate()
        {
            var item = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Door");
            var original = ObjectAuthoring.Register(item, kitchen);
            SetBindings(original, null);
            var copy = GameObjectUtility.DuplicateGameObject(item).GetComponent<AdventureObjectIdentity>();
            string originalId = original.InstanceId;
            Assert.That(ObjectAuthoring.FindIdConflicts(copy, null), Is.EqualTo(new[] { original }));
            Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.RepairId(copy));
            ObjectAuthoring.RepairId(copy, canonical: original);
            string fixedId = copy.InstanceId;
            Assert.That(fixedId, Is.Not.EqualTo(originalId));
            Assert.That(original.InstanceId, Is.EqualTo(originalId));
            Assert.That(original.GetComponent<ObjectBinding>().TargetId, Is.EqualTo(originalId));
            Assert.That(copy.GetComponent<ObjectBinding>().TargetId, Is.EqualTo(fixedId));

            Undo.PerformUndo();
            Assert.That(copy.InstanceId, Is.EqualTo(originalId));
            Assert.That(copy.GetComponent<ObjectBinding>().TargetId, Is.EqualTo(originalId));
            Undo.PerformRedo();
            Assert.That(copy.InstanceId, Is.EqualTo(fixedId));
        }

        [Test]
        public void MovePrefabSubtreeKeepsLinkOverrideAndSceneInOneUndoGroup()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Move");
            AssetDatabase.CreateAsset(game, folder + "/Game.asset");
            string source = AssetDatabase.AssetPathToGUID(kitchen.path);
            string destination = AssetDatabase.AssetPathToGUID(hall.path);
            foreach (string guid in new[] { source, destination })
            {
                Assert.That(GameplaySceneCommands.Register(game, guid).Status, Is.EqualTo(CommandStatus.Success));
                Assert.That(GameplaySceneCommands.Setup(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            }

            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var door = ObjectAuthoring.Place(PrefabCatalog.GetReference(prefab), game, source, "Back Door");
            var parent = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Cabinet");
            parent.transform.SetParent(SceneEntry(kitchen).GameplayRoot.transform);
            Undo.SetTransformParent(door.transform, parent.transform, "Nest Door");
            var child = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Handle");
            child.transform.SetParent(door.transform);
            var handle = ObjectAuthoring.Register(child, kitchen, game);
            string id = door.InstanceId;
            string childId = handle.InstanceId;
            SetBindings(door, null, parent);
            Assert.That(Assert.Throws<InvalidOperationException>(() => ObjectAuthoring.Move(door, game, destination))
                .Message, Does.Contain("target"));
            Assert.That(door.transform.parent, Is.EqualTo(parent.transform));
            Assert.That(door.gameObject.scene, Is.EqualTo(kitchen));

            UnityEngine.Object.DestroyImmediate(parent.GetComponent<ObjectBinding>());
            UnityEngine.Object.DestroyImmediate(parent.GetComponent<ObjectStateBinding>());
            SetBindings(door, null);
            ObjectAuthoring.Move(door, game, destination);
            Assert.That(door.transform.parent, Is.EqualTo(SceneEntry(hall).GameplayRoot.transform));
            Assert.That(door.gameObject.scene, Is.EqualTo(hall));
            Assert.That(handle.gameObject.scene, Is.EqualTo(hall));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(door.gameObject), Is.EqualTo(prefab));

            Undo.PerformUndo();
            Assert.That(door.transform.parent, Is.EqualTo(parent.transform));
            Assert.That(door.gameObject.scene, Is.EqualTo(kitchen));
            Assert.That(handle.gameObject.scene, Is.EqualTo(kitchen));
            Assert.That(door.GetComponent<ObjectBinding>().TargetId, Is.EqualTo(id));

            Undo.PerformRedo();
            Assert.That(door.gameObject.scene, Is.EqualTo(hall));
            string destinationPath = hall.path;
            Assert.That(EditorSceneManager.SaveScene(hall), Is.True);
            Assert.That(EditorSceneManager.CloseScene(hall, true), Is.True);
            hall = EditorSceneManager.OpenScene(destinationPath, OpenSceneMode.Additive);
            var reopened = ObjectAuthoring.List(hall).Single(item => item.InstanceId == id);
            Assert.That(reopened.name, Is.EqualTo("Back Door"));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(reopened.gameObject), Is.EqualTo(prefab));
            Assert.That(reopened.GetComponentsInChildren<AdventureObjectIdentity>(true)
                .Any(item => item.InstanceId == childId), Is.True);
        }

        [Test]
        public void MovedObjectOnlyAppearsInDestinationCacheAfterBothScenesClose()
        {
            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(null, folder);
            AssetDatabase.CreateAsset(workspace, folder + "/MovedWorkspace.asset");
            workspace.Reconcile(folder);
            string source = AssetDatabase.AssetPathToGUID(kitchen.path);
            string destination = AssetDatabase.AssetPathToGUID(hall.path);
            workspace.Find(source).SetCollapsed(false);
            workspace.Find(destination).SetCollapsed(false);

            var door = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Door");
            ObjectAuthoring.Register(door, kitchen);
            var catalog = new ObjectCatalog();
            var original = catalog.Project(workspace)[source].Single();

            SceneManager.MoveGameObjectToScene(door, hall);
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
            catalog.Invalidate();
            var moved = catalog.Project(workspace);
            Assert.That(moved[source], Is.Empty);
            Assert.That(moved[destination].Single().NodeId, Is.EqualTo(original.NodeId));

            Assert.That(EditorSceneManager.SaveScene(hall), Is.True);
            Assert.That(EditorSceneManager.CloseScene(hall, true), Is.True);
            var closed = catalog.Project(workspace);
            Assert.That(closed[source], Is.Empty);
            Assert.That(closed[destination].Single().Unloaded, Is.True);
        }

        [UnityTest, Explicit("Run in its own Editor with graphics.")]
        public IEnumerator CanvasOpensThePrefabAndEditsOnlyTheSelectedInstanceThroughInspector()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/Game.asset");
            Assert.That(EditorSceneManager.SaveScene(hall, folder + "/Garden.unity"), Is.True);
            string source = AssetDatabase.AssetPathToGUID(kitchen.path);
            string destination = AssetDatabase.AssetPathToGUID(hall.path);
            foreach (string guid in new[] { source, destination })
            {
                Assert.That(GameplaySceneCommands.Register(game, guid).Status, Is.EqualTo(CommandStatus.Success));
                Assert.That(GameplaySceneCommands.Setup(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            }

            var prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var reference = PrefabCatalog.GetReference(prefab);
            Assert.That(SceneManager.SetActiveScene(hall), Is.True);
            var gardenDoor = ObjectAuthoring.Place(reference, game, destination, "Garden Door");
            var kitchenDoor = ObjectAuthoring.Place(reference, game, source, "Kitchen Door");
            string id = kitchenDoor.InstanceId;
            Assert.That(kitchenDoor.gameObject.scene, Is.EqualTo(kitchen));
            Assert.That(id, Is.Not.EqualTo(gardenDoor.InstanceId));
            var instanceOnly = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Instance-only Handle");
            instanceOnly.transform.SetParent(kitchenDoor.transform);
            ObjectAuthoring.Register(instanceOnly, kitchen, game);
            Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
            Assert.That(EditorSceneManager.SaveScene(hall), Is.True);

            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(game, folder);
            AssetDatabase.CreateAsset(workspace, folder + "/Canvas.asset");
            workspace.Reconcile(folder);
            workspace.Find(source).SetCollapsed(false);
            workspace.Find(destination).SetCollapsed(false);
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            var priorSelection = Selection.activeObject;
            try
            {
                window.Bind(workspace, SceneCatalog.Reader);
                window.position = new Rect(40, 40, 950, 590);
                window.Show();
                yield return null;
                yield return null;
                var ui = window.rootVisualElement;
                yield return WaitForNode(ui, "Kitchen Door", source, "Managed · Door");
                Selection.activeGameObject = instanceOnly;
                yield return null;
                Assert.That(ui.Query<Button>().ToList().Any(button => button.text == "Edit Instance"), Is.True);
                Assert.That(ui.Query<Button>().ToList().Any(button => button.text == "Edit Prefab"), Is.False);
                Selection.activeGameObject = kitchenDoor.gameObject;
                yield return null;

                Submit(ui.Query<Button>().ToList().Single(button => button.text == "Edit Prefab"));
                Assert.That(PrefabStageUtility.GetCurrentPrefabStage().assetPath, Is.EqualTo(folder + "/Door.prefab"));
                StageUtility.GoToMainStage();
                yield return null;
                Selection.activeGameObject = gardenDoor.gameObject;
                Selection.activeGameObject = kitchenDoor.gameObject;
                Selection.activeObject = null;
                Submit(ui.Query<Button>().ToList().Single(button => button.text == "Edit Instance"));
                Assert.That(Selection.activeGameObject, Is.SameAs(kitchenDoor.gameObject));

                var transformInspector = UnityEditor.Editor.CreateEditor(Selection.activeTransform);
                var position = new Vector3(4, 2, 0);
                try
                {
                    var serialized = transformInspector.serializedObject;
                    Undo.IncrementCurrentGroup();
                    serialized.FindProperty("m_LocalPosition").vector3Value = position;
                    Assert.That(serialized.ApplyModifiedProperties(), Is.True);
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(transformInspector);
                }

                Assert.That(kitchen.isDirty, Is.True);
                Assert.That(hall.isDirty, Is.False);
                Assert.That(gardenDoor.transform.localPosition, Is.EqualTo(Vector3.zero));
                Undo.PerformUndo();
                Assert.That(kitchenDoor.transform.localPosition, Is.EqualTo(Vector3.zero));
                Undo.PerformRedo();
                Assert.That(kitchenDoor.transform.localPosition, Is.EqualTo(position));

                string path = kitchen.path;
                Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
                Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
                yield return WaitForNode(ui, "Kitchen Door", source, "Unloaded");
                kitchen = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                yield return WaitForNode(ui, "Kitchen Door", source, "Managed · Door");
                var reopened = FindNode(ui, "Kitchen Door", source).Object;
                Assert.That(reopened.InstanceId, Is.EqualTo(id));
                Assert.That(reopened.transform.localPosition, Is.EqualTo(position));
                Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(reopened.gameObject), Is.EqualTo(prefab));
                Assert.That(prefab.transform.localPosition, Is.EqualTo(Vector3.zero));
            }
            finally
            {
                if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                    StageUtility.GoToMainStage();
                Selection.activeObject = priorSelection;
                window.Close();
            }
        }

        [UnityTest, Explicit("Run in its own Editor with graphics.")]
        public IEnumerator CanvasObservesHierarchyRegistrationMoveRemovalAndUnloadedCache()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/Game.asset");
            Assert.That(EditorSceneManager.SaveScene(hall, folder + "/Garden.unity"), Is.True);
            string source = AssetDatabase.AssetPathToGUID(kitchen.path);
            string destination = AssetDatabase.AssetPathToGUID(hall.path);
            foreach (string guid in new[] { source, destination })
            {
                Assert.That(GameplaySceneCommands.Register(game, guid).Status, Is.EqualTo(CommandStatus.Success));
                Assert.That(GameplaySceneCommands.Setup(game, guid).Status, Is.EqualTo(CommandStatus.Success));
            }

            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(game, folder);
            AssetDatabase.CreateAsset(workspace, folder + "/Canvas.asset");
            workspace.Reconcile(folder);
            workspace.Find(source).SetCollapsed(false);
            workspace.Find(destination).SetCollapsed(false);
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, SceneCatalog.Reader);
            window.position = new Rect(40, 40, 950, 590);
            window.Show();
            yield return null;
            yield return null;
            var root = window.rootVisualElement;
            Assert.That(root.Q<CanvasViewport>().panel, Is.Not.Null);
            var priorSelection = Selection.activeObject;
            try
            {
                var cabinet = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Cabinet");
                cabinet.transform.SetParent(SceneEntry(kitchen).GameplayRoot.transform);
                var door = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Door");
                door.transform.SetParent(cabinet.transform);
                door.SetActive(false);
                yield return WaitForNode(root, "Door", source);
                var discovered = FindNode(root, "Door", source);
                Assert.That(discovered.Subtitle, Is.EqualTo("Discovered"));
                var layout = new Rect(88, 72, 236, 112);
                workspace.CommitLayouts(new[] { new CanvasLayoutChange(discovered, layout) });
                yield return null;
                var doorCard = root.Query<VisualElement>(className: "adventure-object-node").ToList()
                    .Single(element => element.userData is ObjectGraphNode node && node.Target == door);
                using (var select = KeyDownEvent.GetPooled('\r', KeyCode.Return, EventModifiers.None))
                {
                    select.target = doorCard;
                    doorCard.SendEvent(select);
                }
                var register = root.Query<Button>().ToList()
                    .Single(button => button.text == "Register Adventure Object");
                Submit(register);

                var identity = door.GetComponent<AdventureObjectIdentity>();
                string id = identity.InstanceId;
                Assert.That(FindNode(root, "Door", source).NodeId, Is.EqualTo(discovered.NodeId));
                Assert.That(FindNode(root, "Door", source).Layout, Is.EqualTo(layout));
                Undo.PerformUndo();
                Assert.That(door.GetComponent<AdventureObjectIdentity>(), Is.Null, "Register must use a single Undo.");
                yield return WaitForNode(root, "Door", source, "Discovered");
                Assert.That(FindNode(root, "Door", source).NodeId, Is.EqualTo(discovered.NodeId));
                Undo.PerformRedo();
                identity = door.GetComponent<AdventureObjectIdentity>();
                Assert.That(identity, Is.Not.Null, "Redo must restore the registration component.");
                Assert.That(identity.InstanceId, Is.EqualTo(id));
                yield return WaitForNode(root, "Door", source, "Managed");

                var edge = workspace.ConnectPresentation(FindNode(root, "Door", source), workspace.Find(source));
                SetBindings(identity, null);
                ObjectAuthoring.Move(identity, game, destination);
                Assert.That(door.scene, Is.EqualTo(hall));
                Assert.That(door.transform.parent, Is.EqualTo(SceneEntry(hall).GameplayRoot.transform));
                yield return WaitForNode(root, "Door", destination);
                var moved = FindNode(root, "Door", destination);
                Assert.That(moved.NodeId, Is.EqualTo(discovered.NodeId));
                Assert.That(edge.From.NodeId, Is.EqualTo(moved.NodeId));
                Assert.That(moved.Layout.position + workspace.Find(destination).Layout.position,
                    Is.EqualTo(layout.position + workspace.Find(source).Layout.position));
                Assert.That(identity.InstanceId, Is.EqualTo(id));
                Undo.PerformUndo();
                yield return WaitForNode(root, "Door", source);
                Assert.That(door.transform.parent, Is.EqualTo(cabinet.transform));
                Assert.That(door.scene, Is.EqualTo(kitchen));
                Assert.That(identity.GetComponent<ObjectBinding>().TargetId, Is.EqualTo(id));
                Assert.That(FindNode(root, "Door", source).Layout, Is.EqualTo(layout));
                Undo.PerformRedo();
                yield return WaitForNode(root, "Door", destination);

                var groupCard = root.Query<VisualElement>(className: "adventure-scene-frame").ToList()
                    .Single(element => element.userData == workspace.Find(destination));
                Submit(groupCard.Query<Button>().ToList().Single(button => button.text == "−"));
                Assert.That(FindNode(root, "Door", destination), Is.Null);
                var proxy = root.Q<Button>($"proxy-{workspace.Find(destination).NodeId}-Out");
                Assert.That(proxy, Is.Not.Null);
                Submit(proxy);
                Assert.That(root.Q<Button>($"edge-{edge.EdgeId}"), Is.Not.Null);
                groupCard = root.Query<VisualElement>(className: "adventure-node").ToList()
                    .Single(element => element.userData == workspace.Find(destination));
                Submit(groupCard.Query<Button>().ToList().Single(button => button.text == "+"));
                Assert.That(FindNode(root, "Door", destination).Layout, Is.EqualTo(moved.Layout));

                ObjectAuthoring.Delete(identity, game);
                double deadline = EditorApplication.timeSinceStartup + 2;
                while (EditorApplication.timeSinceStartup < deadline && FindNode(root, "Door", destination) != null)
                    yield return null;
                Assert.That(FindNode(root, "Door", destination), Is.Null);
                Undo.PerformUndo();
                yield return WaitForNode(root, "Door", destination);
                Assert.That(FindNode(root, "Door", destination).Object.InstanceId, Is.EqualTo(id));

                var prefab = ObjectAuthoring.CreatePrefab(folder + "/StageOnly.prefab");
                ObjectAuthoring.EditPrefab(PrefabCatalog.GetReference(prefab));
                var stage = PrefabStageUtility.GetCurrentPrefabStage();
                Assert.That(ObjectAuthoring.ReadGameplayObjects(stage.scene, game), Is.Empty);
                Assert.That(ObjectAuthoring.ReadGameplayObjects(stage.scene, null), Is.Empty);
                StageUtility.GoToMainStage();

                Assert.That(EditorSceneManager.SaveScene(hall), Is.True);
                Assert.That(EditorSceneManager.CloseScene(hall, true), Is.True);
                yield return WaitForNode(root, "Door", destination, "Unloaded");
                Assert.That(FindNode(root, "Door", destination).NodeId, Is.EqualTo(discovered.NodeId));
                Assert.That(FindNode(root, "Door", destination).Target, Is.Null);
                hall = EditorSceneManager.OpenScene(folder + "/Garden.unity", OpenSceneMode.Additive);
                yield return WaitForNode(root, "Door", destination, "Managed");
                Assert.That(FindNode(root, "Door", destination).NodeId, Is.EqualTo(discovered.NodeId));
                Assert.That(FindNode(root, "Door", destination).Object.InstanceId, Is.EqualTo(id));

                var loose = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Loose Handle");
                loose.transform.SetParent(SceneEntry(kitchen).GameplayRoot.transform);
                yield return WaitForNode(root, "Loose Handle", source, "Discovered");
                var beforeSave = FindNode(root, "Loose Handle", source);
                Assert.That(EditorSceneManager.SaveScene(kitchen), Is.True);
                double saveDeadline = EditorApplication.timeSinceStartup + 2;
                while (EditorApplication.timeSinceStartup < saveDeadline &&
                    FindNode(root, "Loose Handle", source)?.LayoutId.StartsWith("unity:", StringComparison.Ordinal) != true)
                    yield return null;
                var saved = FindNode(root, "Loose Handle", source);
                Assert.That(saved.LayoutId, Does.StartWith("unity:"));
                Assert.That(saved.NodeId, Is.EqualTo(beforeSave.NodeId));
            }
            finally
            {
                if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                    StageUtility.GoToMainStage();
                Selection.activeObject = priorSelection;
                window.Close();
            }
        }

        private static void Submit(Button button)
        {
            using var submit = NavigationSubmitEvent.GetPooled();
            submit.target = button;
            button.SendEvent(submit);
        }

        private static ObjectGraphNode FindNode(VisualElement root, string title, string sceneGuid) =>
            root.Query<VisualElement>(className: "adventure-object-node").ToList()
                .Select(element => element.userData).OfType<ObjectGraphNode>()
                .SingleOrDefault(node => node.Title == title && node.SceneGuid == sceneGuid);

        private static IEnumerator WaitForNode(VisualElement root, string title, string sceneGuid, string subtitle = null)
        {
            double deadline = EditorApplication.timeSinceStartup + 5;
            while (true)
            {
                var node = FindNode(root, title, sceneGuid);
                if (node != null && (subtitle == null || node.Subtitle == subtitle))
                    yield break;
                if (EditorApplication.timeSinceStartup >= deadline)
                    Assert.Fail($"Canvas did not show {title} in {sceneGuid} ({subtitle}). Actual: {node?.Subtitle ?? "absent"}.");
                yield return null;
            }
        }

        private static void SetBindings(AdventureObjectIdentity item, ObjectRuleSet rules, GameObject owner = null)
        {
            owner ??= item.gameObject;
            var visual = owner.AddComponent<ObjectStateBinding>();
            using (var state = new SerializedObject(visual))
            {
                state.FindProperty("targetId").stringValue = item.InstanceId;
                state.ApplyModifiedPropertiesWithoutUndo();
            }
            using var binding = new SerializedObject(owner.AddComponent<ObjectBinding>());
            binding.FindProperty("targetId").stringValue = item.InstanceId;
            binding.FindProperty("ruleSet").objectReferenceValue = rules;
            binding.FindProperty("visualBinding").objectReferenceValue = visual;
            binding.ApplyModifiedPropertiesWithoutUndo();
        }

        [Test]
        public void DuplicateUsesNewIdentityAndDeleteCanBeUndone()
        {
            GameObject prefab = ObjectAuthoring.CreatePrefab(folder + "/Door.prefab");
            var original = ObjectAuthoring.Place(prefab, kitchen, "BackDoor");
            var copy = ObjectAuthoring.Duplicate(original);
            string copyId = copy.InstanceId;

            Assert.That(copyId, Is.Not.EqualTo(original.InstanceId).And.Not.Empty);
            Assert.That(copy.gameObject.scene, Is.EqualTo(kitchen));
            Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(copy.gameObject), Is.EqualTo(prefab));

            Undo.IncrementCurrentGroup();
            ObjectAuthoring.Delete(copy);
            Assert.That(ObjectAuthoring.List(kitchen), Has.Count.EqualTo(1));
            Undo.PerformUndo();
            Assert.That(ObjectAuthoring.List(kitchen), Has.Some.Property("InstanceId").EqualTo(copyId));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Door.prefab"), Is.EqualTo(prefab));
        }
    }
}
