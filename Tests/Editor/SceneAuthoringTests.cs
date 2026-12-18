using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class SceneAuthoringTests
    {
        private string folder;
        private string scope;
        private string kitchen;
        private string garden;
        private GameConfig game;
        private Scene activeBefore;

        [SetUp]
        public void SetUp()
        {
            activeBefore = SceneManager.GetActiveScene();
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "__DA2Scenes_" + Guid.NewGuid().ToString("N")));
            scope = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Scenes"));
            kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            garden = SceneAssetCommands.Create(scope, "Garden");
            game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/GameConfig.asset");
        }

        [TearDown]
        public void TearDown()
        {
            if (activeBefore.IsValid() && activeBefore.isLoaded)
                SceneManager.SetActiveScene(activeBefore);
            for (int index = SceneManager.sceneCount - 1; index >= 0; index--)
            {
                var scene = SceneManager.GetSceneAt(index);
                if (scene.path.StartsWith(folder + "/", StringComparison.Ordinal))
                    EditorSceneManager.CloseScene(scene, true);
            }
            if (game)
                Undo.ClearUndo(game);
            if (!string.IsNullOrEmpty(folder))
                AssetDatabase.DeleteAsset(folder);
        }

        [Test]
        public void CatalogResolvesRegisteredScenesOutsideScopeAndRecentlyDeletedAssets()
        {
            var registered = GameplaySceneCommands.Register(game, garden);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            Assert.That(registered.Value.SceneId.IsValid, Is.True);
            Assert.That(registered.Value.UnityGuid, Is.EqualTo(garden));
            Assert.That(registered.Value.DisplayName, Is.EqualTo("Garden"));
            Assert.That(GameplaySceneCommands.Register(game, garden).Value.SceneId, Is.EqualTo(registered.Value.SceneId));

            var map = new SceneRegistrationMap(game.Scenes);
            Assert.That(map.Find(registered.Value.SceneId), Is.SameAs(map.Find(garden.ToUpperInvariant())));
            Assert.Throws<InvalidOperationException>(() => new SceneRegistrationMap(new[] { registered.Value, registered.Value }));
            var initial = map.Read(scope, new[] { garden, garden.ToUpperInvariant() });
            Assert.That(initial.Scenes.Count, Is.EqualTo(2));
            Assert.That(initial.Scenes.All(info => info.ScopeStatus == SceneStatus.Available &&
                info.OpenStatus == SceneOpenStatus.Unloaded), Is.True);

            Assert.That(SceneAssetCommands.Move(garden, folder).Status, Is.EqualTo(CommandStatus.Success));
            var moved = map.Read(scope, null);
            var gardenInfo = moved.Scenes.Single(info => info.UnityGuid == garden);
            Assert.That(gardenInfo.ScopeStatus, Is.EqualTo(SceneStatus.OutsideScope));
            Assert.That(moved.Revision, Is.GreaterThan(initial.Revision));
            Assert.That(AssetDatabase.DeleteAsset(gardenInfo.Path), Is.True);
            Assert.That(AssetDatabase.AssetPathToGUID(gardenInfo.Path), Is.EqualTo(garden));
            Assert.That(AssetDatabase.AssetPathToGUID(gardenInfo.Path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.Empty);
            var deleted = map.Read(scope, null).Scenes.Single(info => info.UnityGuid == garden);
            Assert.That(deleted.ScopeStatus, Is.EqualTo(SceneStatus.Missing));
            Assert.That(deleted.OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));
        }

        [Test]
        public void CreatePreservesDirtyUntitledScene()
        {
            var previous = SceneManager.GetActiveScene();
            var untitled = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .FirstOrDefault(scene => string.IsNullOrEmpty(scene.path));
            bool reuseDirty = untitled.IsValid() && untitled.isDirty;
            bool replaceScratch = untitled.IsValid() && !reuseDirty && SceneManager.sceneCount == 1;
            var previousSetup = previous.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            Assume.That(reuseDirty || replaceScratch || !untitled.IsValid(),
                "Run with saved scenes or an Untitled scratch scene.");

            if (!reuseDirty)
                untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                    replaceScratch ? NewSceneMode.Single : NewSceneMode.Additive);
            try
            {
                Assert.That(SceneManager.GetActiveScene() == untitled || SceneManager.SetActiveScene(untitled), Is.True);
                if (!reuseDirty)
                {
                    ObjectFactory.CreateGameObject(untitled, HideFlags.None, "Unsaved");
                    EditorSceneManager.MarkSceneDirty(untitled);
                }
                var roots = untitled.GetRootGameObjects();
                int openCount = SceneManager.sceneCount;

                var result = SceneAssetCommands.CreateScene(scope, "Pantry");
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
                Assert.That(SceneCatalog.Resolve(result.Value, scope).OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(untitled));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(openCount));
                Assert.That(untitled.GetRootGameObjects(), Is.EqualTo(roots));
                Assert.That(untitled.path, Is.Empty);
                Assert.That(untitled.isDirty, Is.True);
            }
            finally
            {
                if (reuseDirty)
                    SceneManager.SetActiveScene(previous);
                else if (replaceScratch)
                {
                    // Save only the test's discarded scratch contents to avoid Unity's unsaved-scene dialog.
                    EditorSceneManager.SaveScene(untitled, folder + "/DiscardedScratch.unity");
                    EditorSceneManager.NewScene(previousSetup, NewSceneMode.Single);
                }
                else
                {
                    SceneManager.SetActiveScene(previous);
                    EditorSceneManager.CloseScene(untitled, true);
                }
            }
        }

        [Test]
        public void OpenAdditiveTwicePreservesActiveSceneUntilRequested()
        {
            var before = SceneManager.GetActiveScene();
            int count = SceneManager.sceneCount;
            Open(kitchen);
            var first = SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(kitchen));
            Open(kitchen);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(count + 1));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(before));
            Assert.That(SceneCatalog.Resolve(kitchen, scope).OpenStatus, Is.EqualTo(SceneOpenStatus.Loaded));

            var result = SceneAssetCommands.OpenAdditive(kitchen, makeActive: true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(first));
        }

        [Test]
        public void RenameAndMoveRequireAnActuallySavedSceneAndKeepGuid()
        {
            var scene = Open(kitchen);
            string original = scene.path;
            ObjectFactory.CreateGameObject(scene, HideFlags.None, "Unsaved change");
            EditorSceneManager.MarkSceneDirty(scene);
            Assert.That(SceneAssetCommands.Rename(kitchen, "Pantry", _ => DirtySceneChoice.Cancel).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(SceneAssetCommands.Rename(kitchen, "Pantry", _ => DirtySceneChoice.DontSave).Status,
                Is.EqualTo(CommandStatus.Rejected));
            Assert.That(SceneAssetCommands.Move(kitchen, folder, _ => DirtySceneChoice.Save, _ => false).Status,
                Is.EqualTo(CommandStatus.Failed));
            Assert.That(SceneAssetCommands.Move(kitchen, folder, _ => DirtySceneChoice.Save, _ => true).Status,
                Is.EqualTo(CommandStatus.Rejected));
            Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(original));
            Assert.That(scene.isDirty, Is.True);

            Assert.That(SceneAssetCommands.Rename(kitchen, "Garden").Status, Is.EqualTo(CommandStatus.Rejected));
            var rename = SceneAssetCommands.Rename(kitchen, "Pantry.unity", _ => DirtySceneChoice.Save);
            Assert.That(rename.Status, Is.EqualTo(CommandStatus.Success), rename.Diagnostic?.Message);
            Assert.That(scene.isDirty, Is.False);
            var move = SceneAssetCommands.Move(kitchen, folder);
            Assert.That(move.Status, Is.EqualTo(CommandStatus.Success), move.Diagnostic?.Message);
            Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(folder + "/Pantry.unity"));
        }

        [Test]
        public void TrashCancellationAndFailureAfterCommitHaveDifferentResults()
        {
            var scene = Open(garden);
            EditorSceneManager.MarkSceneDirty(scene);
            Assert.That(SceneAssetCommands.Trash(garden, _ => false).Status, Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(SceneAssetCommands.Trash(garden, _ => true, _ => DirtySceneChoice.Cancel).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(scene.isLoaded && scene.isDirty, Is.True);
            var partial = SceneAssetCommands.Trash(garden, _ => true, _ => DirtySceneChoice.DontSave,
                afterTrash: () => throw new InvalidOperationException("Injected reconciliation failure"));
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess), partial.Diagnostic?.Message);
            Assert.That(partial.Value, Is.EqualTo(garden));
            Assert.That(partial.Diagnostic.FixAction, Is.EqualTo("Refresh"));
            Assert.That(SceneCatalog.Resolve(garden, scope).ScopeStatus, Is.EqualTo(SceneStatus.Missing));
        }

        [Test]
        public void TrashKeepsReplacementAssetWhenSceneCloseChangesItsPath()
        {
            var scene = Open(garden);
            string confirmedPath = scene.path;
            string movedPath = folder + "/Garden.unity";
            string kitchenPath = AssetDatabase.GUIDToAssetPath(kitchen);
            void ReplaceAfterClose(Scene closed)
            {
                if (closed != scene)
                    return;

                Assert.That(AssetDatabase.MoveAsset(confirmedPath, movedPath), Is.Empty);
                Assert.That(AssetDatabase.MoveAsset(kitchenPath, confirmedPath), Is.Empty);
            }

            EditorSceneManager.sceneClosed += ReplaceAfterClose;
            try
            {
                var result = SceneAssetCommands.Trash(garden, _ => true);
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Failed), result.Diagnostic?.Message);
                Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(confirmedPath));
                Assert.That(AssetDatabase.GUIDToAssetPath(garden), Is.EqualTo(movedPath));
                Assert.That(SceneManager.GetSceneByPath(movedPath).isLoaded, Is.True);
            }
            finally
            {
                EditorSceneManager.sceneClosed -= ReplaceAfterClose;
            }
        }

        [Test]
        public void RelinkPreservesEntryIdAndUnregisterProtectsEntry()
        {
            var registered = GameplaySceneCommands.Register(game, kitchen);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            // Model Kitchen as entry without adding another membership.
            using (var data = new SerializedObject(game))
            {
                data.FindProperty("entrySceneId").FindPropertyRelative("value").stringValue = registered.Value.SceneId.ToString();
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(game);

            var id = registered.Value.SceneId;
            Assert.That(GameplaySceneCommands.Unregister(game, id).Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(kitchen)), Is.True);
            Assert.That(GameplaySceneCommands.Relink(game, id, garden, (_, _) => false).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(kitchen));

            var stale = GameplaySceneCommands.Relink(game, id, garden, (_, _) =>
            {
                Assert.That(SceneAssetCommands.Move(garden, folder).Status, Is.EqualTo(CommandStatus.Success));
                return true;
            });
            Assert.That(stale.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(kitchen));

            var result = GameplaySceneCommands.Relink(game, id, garden, (_, _) => true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(game.Scenes.Single().SceneId, Is.EqualTo(id));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(garden));
            Assert.That(game.Scenes.Single().DisplayName, Is.EqualTo("Kitchen"));
            Assert.That(game.EntrySceneId, Is.EqualTo(id));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GetAssetPath(game)).Scenes.Single().UnityGuid,
                Is.EqualTo(garden));
        }

        [Test]
        public void SetupGroupsBindingsAndPersistsInactiveRootWithUndoableArtMode()
        {
            var registered = GameplaySceneCommands.Register(game, kitchen);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            var scene = Open(kitchen);
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Selected Gameplay Root");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Kitchen Camera", typeof(Camera), typeof(AudioListener));
            var collider = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Kitchen Collider", typeof(BoxCollider2D));
            var setup = GameplaySceneCommands.Setup(game, kitchen, root);
            Assert.That(setup.Status, Is.EqualTo(CommandStatus.Success), setup.Diagnostic?.Message);
            var entry = scene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>()).Single(item => item);
            Assert.That(entry.SceneId, Is.EqualTo(registered.Value.SceneId));
            Assert.That(entry.GameplayRoot, Is.SameAs(root));
            Assert.That(entry.Bindings, Is.EquivalentTo(new Component[]
                { camera.GetComponent<Camera>(), camera.GetComponent<AudioListener>(), collider.GetComponent<BoxCollider2D>() }));
            Assert.That(root.activeSelf, Is.False);

            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, true).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(root.activeSelf, Is.True);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(root.activeSelf, Is.False);
            Undo.PerformRedo();
            Assert.That(root.activeSelf, Is.True);
            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, false).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            Assert.That(EditorSceneManager.CloseScene(scene, true), Is.True);
            scene = Open(kitchen);
            entry = scene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>()).Single(item => item);
            Assert.That(entry.GameplayRoot.activeSelf, Is.False);
            Assert.That(entry.Bindings.Count, Is.EqualTo(3));

            Assert.That(GameplaySceneCommands.Unregister(game, registered.Value.SceneId).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(game.Scenes, Is.Empty);
            Assert.That(GameplaySceneCommands.Register(game, kitchen).Value.SceneId, Is.EqualTo(entry.SceneId));
        }

        [Test]
        public void ReplacingGameplayRootKeepsExistingBindingsVisibleInArtMode()
        {
            Assert.That(GameplaySceneCommands.Register(game, kitchen).Status, Is.EqualTo(CommandStatus.Success));
            var scene = Open(kitchen);
            var before = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Original root");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Camera", typeof(Camera));
            Assert.That(GameplaySceneCommands.Setup(game, kitchen, before).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(before.activeSelf, Is.False);

            var replacement = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Replacement root");
            Assert.That(GameplaySceneCommands.Setup(game, kitchen, replacement).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(replacement.activeSelf, Is.False);
            Assert.That(before.transform.parent, Is.EqualTo(replacement.transform));
            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, true).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(camera.activeInHierarchy, Is.True);
        }

        private static Scene Open(string guid)
        {
            var result = SceneAssetCommands.OpenAdditive(guid);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            return SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(guid));
        }
    }
}
