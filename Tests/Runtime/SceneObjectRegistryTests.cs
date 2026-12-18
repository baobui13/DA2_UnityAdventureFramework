using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class SceneObjectRegistryTests
    {
        private readonly List<Scene> scenes = new();

        [UnityTearDown]
        public IEnumerator UnloadFixtures()
        {
            foreach (var scene in scenes)
                if (scene.isLoaded)
                    yield return SceneManager.UnloadSceneAsync(scene);
            scenes.Clear();
        }

        [Test]
        public void RegistryFindsInactiveObjectsAndRoutesCollidersOnlyToLocalNearestOwner()
        {
            var kitchen = CreateScene("Kitchen");
            var garden = CreateScene("Garden");
            string id = Guid.NewGuid().ToString("N");
            var door = CreateIdentity(kitchen.GameplayRoot.transform, "Door", id);
            var handle = CreateIdentity(door.transform, "Handle", Guid.NewGuid().ToString("N"));
            var collider = AddChild(handle.transform, "Handle Hit Area").AddComponent<BoxCollider2D>();
            var doorCollider = AddChild(door.transform, "Door Hit Area").AddComponent<BoxCollider>();
            var foreign = CreateIdentity(garden.GameplayRoot.transform, "Garden Door", id).gameObject.AddComponent<BoxCollider2D>();
            var bindingHost = AddChild(kitchen.GameplayRoot.transform, "Door Bindings");
            JsonUtility.FromJsonOverwrite("{\"targetId\":\"" + id + "\"}", bindingHost.AddComponent<ObjectBinding>());
            JsonUtility.FromJsonOverwrite("{\"targetId\":\"" + id + "\"}", bindingHost.AddComponent<ObjectStateBinding>());

            Assert.That(SceneObjectRegistry.TryCreate(kitchen, out var registry, out var diagnostic), Is.True, diagnostic?.Message);
            Assert.That(registry.SceneId, Is.EqualTo(kitchen.SceneId));
            Assert.That(registry.Count, Is.EqualTo(2));
            Assert.That(handle.gameObject.activeInHierarchy, Is.False);
            Assert.That(registry.TryGet(id, out var owner), Is.True);
            Assert.That(owner, Is.EqualTo(door));
            Assert.That(registry.TryGetBinding(id, out _), Is.True);
            Assert.That(registry.TryGetStateBinding(id, out _), Is.True);
            Assert.That(registry.ResolveCollider(collider), Is.EqualTo(handle));
            Assert.That(registry.ResolveCollider(doorCollider), Is.EqualTo(door));
            Assert.That(registry.ResolveCollider(foreign), Is.Null);
            Assert.That(SceneObjectRegistry.TryCreate(garden, out var other, out _), Is.True);
            Assert.That(other.ResolveCollider(foreign).InstanceId, Is.EqualTo(id));

            door.transform.SetParent(null);
            SceneManager.MoveGameObjectToScene(door.gameObject, garden.gameObject.scene);
            Assert.That(registry.TryGet(id, out _), Is.False);
            Assert.That(registry.TryGetBinding(id, out _), Is.False);
            Assert.That(registry.TryGetStateBinding(id, out _), Is.False);
            Assert.That(registry.ResolveCollider(doorCollider), Is.Null);
            Assert.That(registry.ResolveCollider(collider), Is.Null);
        }

        [Test]
        public void InvalidOrDuplicateIdRejectsTheCandidateRegistry()
        {
            var kitchen = CreateScene("Kitchen");
            var root = kitchen.GameplayRoot.transform;
            string id = Guid.NewGuid().ToString("N");
            CreateIdentity(root, "Door", id);
            var copy = CreateIdentity(root, "Duplicate Door", id.ToUpperInvariant());
            Assert.That(SceneObjectRegistry.TryCreate(kitchen, out var registry, out var duplicate), Is.False);
            Assert.That(registry, Is.Null);
            Assert.That(duplicate.Code, Is.EqualTo("OBJECT_ID_DUPLICATE"));

            JsonUtility.FromJsonOverwrite("{\"instanceId\":\"\"}", copy);
            Assert.That(SceneObjectRegistry.TryCreate(kitchen, out registry, out var invalid), Is.False);
            Assert.That(registry, Is.Null);
            Assert.That(invalid.Code, Is.EqualTo("OBJECT_ID_INVALID"));
        }

        private AdventureSceneEntry CreateScene(string name)
        {
            var scene = SceneManager.CreateScene($"Registry {name} {Guid.NewGuid():N}");
            scenes.Add(scene);
            var root = new GameObject("Gameplay");
            var entry = new GameObject("Scene Entry").AddComponent<AdventureSceneEntry>();
            SceneManager.MoveGameObjectToScene(root, scene);
            SceneManager.MoveGameObjectToScene(entry.gameObject, scene);
            entry.InitializeTemplate(SceneId.New(), root);
            root.SetActive(false);
            return entry;
        }

        private static AdventureObjectIdentity CreateIdentity(Transform parent, string name, string id)
        {
            var identity = AddChild(parent, name).AddComponent<AdventureObjectIdentity>();
            JsonUtility.FromJsonOverwrite("{\"instanceId\":\"" + id + "\"}", identity);
            return identity;
        }

        private static GameObject AddChild(Transform parent, string name)
        {
            var child = new GameObject(name);
            SceneManager.MoveGameObjectToScene(child, parent.gameObject.scene);
            child.transform.SetParent(parent, false);
            return child;
        }
    }
}
