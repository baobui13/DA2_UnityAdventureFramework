using System;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class ObjectAuthoringTests
    {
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
