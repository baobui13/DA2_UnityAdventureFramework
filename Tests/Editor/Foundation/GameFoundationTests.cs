using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    public sealed class GameFoundationTests
    {
        private string parent;

        [SetUp]
        public void CreateFolder()
        {
            var name = "DA2Foundation_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            parent = $"Assets/{name}";
        }

        [TearDown]
        public void DeleteFolder() => AssetDatabase.DeleteAsset(parent);

        [TestCase("Scenes")]
        [TestCase("Editor")]
        [TestCase("Bootstrap.unity")]
        [TestCase("ContentConfig.asset")]
        public void RepairRejectsOccupiedTargetBeforeBootstrap(string target)
        {
            string folder = $"{parent}/Occupied";
            var partial = GameSetup.Create(parent, "Occupied", () => throw new IOException("Stop"));
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess));
            string obstacle = $"{folder}/{target.ToUpperInvariant()}.meta";
            File.WriteAllText(obstacle, "keep");
            var config = File.ReadAllBytes($"{folder}/GameConfig.asset");
            var result = GameSetup.Repair(partial.Value);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(result.Revision, Is.EqualTo(partial.Revision));
            Assert.That(File.ReadAllText(obstacle), Is.EqualTo("keep"));
            Assert.That(File.Exists($"{folder}/Bootstrap.unity"), Is.False);
            CollectionAssert.AreEqual(config, File.ReadAllBytes($"{folder}/GameConfig.asset"));
        }

        [Test]
        public void RepairPreservesUnsavedWorkspaceScope()
        {
            var game = GameSetup.Create(parent, "UnsavedScope").Value;
            var workspace = GameSetup.Open(game).Value;
            workspace.SetFolder($"{parent}/Missing");
            EditorUtility.SetDirty(workspace);
            string path = AssetDatabase.GetAssetPath(workspace);
            var bytes = File.ReadAllBytes(path);
            var result = GameSetup.Repair(game);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(EditorUtility.IsDirty(workspace), Is.True);
            Assert.That(workspace.Folder, Is.Null.Or.Empty);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        }

        [TestCase("Packages")]
        [TestCase("Assets/..")]
        [TestCase("Assets/../Assets")]
        public void OutsideOrAliasedParentCannotCreate(string folder)
        {
            var result = GameSetup.Create(folder, Path.GetFileName(parent) + "_Blocked");
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
        }

        [Test]
        public void PrefabStageBlocksCreation()
        {
            var root = new GameObject("Fixture");
            string path = $"{parent}/Fixture.prefab";
            try { PrefabUtility.SaveAsPrefabAsset(root, path); }
            finally { UnityEngine.Object.DestroyImmediate(root); }

            try
            {
                Assert.That(PrefabStageUtility.OpenPrefab(path), Is.Not.Null);
                var result = GameSetup.Create(parent, "Blocked");
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(result.Changes, Is.Empty);
                Assert.That(Directory.Exists($"{parent}/Blocked"), Is.False);
            }
            finally { StageUtility.GoToMainStage(); }
        }

        [Test]
        public void RepeatedCreatePreservesDirtySavedSceneAndSelection()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var previous = Selection.objects;
            try
            {
                string path = $"{parent}/Unrelated.unity";
                Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
                var bytes = File.ReadAllBytes(path);
                var marker = new GameObject("Unsaved");
                Selection.activeGameObject = marker;
                EditorSceneManager.MarkSceneDirty(scene);
                var first = GameSetup.Create(parent, "Repeat");
                Assert.That(first.Status, Is.EqualTo(CommandStatus.Success), first.Diagnostic?.Message);
                var second = GameSetup.Create(parent, "Repeat");
                Assert.That(second.Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(second.Changes, Is.Empty);
                Assert.That(SceneManager.sceneCount, Is.EqualTo(1));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(scene));
                Assert.That(Selection.activeGameObject, Is.EqualTo(marker));
                Assert.That(scene.isDirty, Is.True);
                CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            }
            finally
            {
                Selection.objects = previous;
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }
        }

        [Test]
        public void RepairDoesNotSaveDirtyConfig()
        {
            var partial = GameSetup.Create(parent, "Dirty", () => throw new IOException("Stop"));
            var game = partial.Value;
            string path = AssetDatabase.GetAssetPath(game);
            var bytes = File.ReadAllBytes(path);
            EditorUtility.SetDirty(game);
            var result = GameSetup.Repair(game);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(EditorUtility.IsDirty(game), Is.True);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
        }

        [TestCase("setup2D")]
        [TestCase("setupUI")]
        public void RepairRejectsUnknownModeWithoutOverwriting(string field)
        {
            var result = GameSetup.Create(parent, "Unknown", () => throw new IOException("Stop"));
            var game = result.Value;
            using var serialized = new SerializedObject(game);
            serialized.FindProperty(field).intValue = 99;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(game);
            var repair = GameSetup.Repair(game);
            Assert.That(repair.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(repair.Diagnostic.Code, Is.EqualTo("INVALID_GAME_SETUP"));
            Assert.That(repair.Changes, Is.Empty);
            serialized.Update();
            Assert.That(serialized.FindProperty(field).intValue, Is.EqualTo(99));
        }

        [Test]
        public void LegacyCallerAndReimportWithoutSetupFieldsKeepIdentity()
        {
            var created = GameSetup.Create(parent, "Legacy", null);
            Assert.That(created.Status, Is.EqualTo(CommandStatus.Success), created.Diagnostic?.Message);
            var game = created.Value;
            Assert.That(game.Setup2D, Is.EqualTo(Setup2DMode.Legacy));
            Assert.That(game.SetupUI, Is.EqualTo(SetupUIMode.Legacy));
            var id = game.GameId;
            var entry = game.EntrySceneId;
            var workspace = GameSetup.Open(game).Value;
            var workspaceId = workspace.WorkspaceId;
            string path = AssetDatabase.GetAssetPath(game);
            var scene = EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(game.Scenes.Single().UnityGuid),
                OpenSceneMode.Additive);
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    Assert.That(root.GetComponentsInChildren<Camera>(true), Is.Empty);
                    Assert.That(root.GetComponentsInChildren<AudioListener>(true), Is.Empty);
                }
            }
            finally { EditorSceneManager.CloseScene(scene, true); }

            Resources.UnloadAsset(workspace);
            Resources.UnloadAsset(game);
            var legacy = File.ReadAllLines(path).Where(line =>
                !line.TrimStart().StartsWith("setup2D:") && !line.TrimStart().StartsWith("setupUI:")).ToArray();
            File.WriteAllLines(path, legacy);
            var bytes = File.ReadAllBytes(path);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            game = AssetDatabase.LoadAssetAtPath<GameConfig>(path);
            Assert.That(GameSetup.Open(game).Value.WorkspaceId, Is.EqualTo(workspaceId));
            Assert.That(game.GameId, Is.EqualTo(id));
            Assert.That(game.EntrySceneId, Is.EqualTo(entry));
            Assert.That(EditorUtility.IsDirty(game), Is.False);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(path));
            using var serialized = new SerializedObject(game);
            foreach (string field in new[] { "setup2D", "setupUI" })
            {
                var property = serialized.FindProperty(field);
                Assert.That(property, Is.Not.Null, field);
                Assert.That(property.intValue, Is.Zero);
                Assert.That(property.enumNames[0], Is.EqualTo("Legacy"));
            }
        }

        [TestCase("")]
        [TestCase("a/b")]
        [TestCase("Editor")]
        [TestCase("StreamingAssets")]
        [TestCase("taken")]
        [TestCase("orphan")]
        public void InvalidDestinationDoesNotWrite(string name)
        {
            File.WriteAllText($"{parent}/Taken", "keep");
            File.WriteAllText($"{parent}/ORPHAN.meta", "keep");
            var result = GameSetup.Create(parent, name);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(Directory.GetFileSystemEntries(parent), Has.Length.EqualTo(2));
            Assert.That(File.ReadAllText($"{parent}/Taken"), Is.EqualTo("keep"));
            Assert.That(File.ReadAllText($"{parent}/ORPHAN.meta"), Is.EqualTo("keep"));
        }

        [Test]
        public void DirtyUntitledBlocksBeforeFolder()
        {
            var scene = SceneManager.GetActiveScene();
            Assert.That(scene.path, Is.Empty);
            Assert.That(scene.isDirty, Is.False);
            var setup = scene.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            try
            {
                EditorSceneManager.MarkSceneDirty(scene);
                var result = GameSetup.Create(parent, "Blocked");
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(result.Changes, Is.Empty);
                Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
                Assert.That(scene.isDirty, Is.True);
            }
            finally { EditorSceneManager.NewScene(setup, NewSceneMode.Single); }
        }

        [Test]
        public void ReadOnlyParentBlocksBeforeFolder()
        {
            var attributes = File.GetAttributes(parent);
            try
            {
                File.SetAttributes(parent, attributes | FileAttributes.ReadOnly);
                Assert.That(File.GetAttributes(parent).HasFlag(FileAttributes.ReadOnly), Is.True);
                Assert.That(GameSetup.Create(parent, "Blocked").Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
            }
            finally { File.SetAttributes(parent, attributes); }
        }

        [TestCase(false, null, CommandStatus.Cancelled)]
        [TestCase(true, "Create game folder", CommandStatus.Failed)]
        [TestCase(true, "Create GameConfig", CommandStatus.PartialSuccess)]
        public void StopBeforeConfig(bool confirmed, string failAt, object expected)
        {
            var result = GameSetup.CreateChecked(parent, "Stopped", confirmed,
                step => { if (step == failAt) throw new IOException(step); });
            Assert.That(result.Status, Is.EqualTo(expected));
            Assert.That(result.Value, Is.Null);
            if (confirmed) Assert.That(result.Step, Is.EqualTo(failAt));
            string folder = $"{parent}/Stopped";
            if (failAt == "Create GameConfig")
            {
                CollectionAssert.AreEqual(new[] { folder }, result.Changes);
                Assert.That(Directory.GetFileSystemEntries(folder), Is.Empty);
            }
            else
            {
                Assert.That(result.Changes, Is.Empty);
                Assert.That(Directory.GetFileSystemEntries(parent), Is.Empty);
            }
        }

        [Test]
        public void SceneReadModelSeparatesScopeFromOpenStateAndKeepsOneRowPerGuid()
        {
            var setup = GameSetup.Create(parent, "Scope");
            Assert.That(setup.Status, Is.EqualTo(CommandStatus.Success), setup.Diagnostic?.Message);
            var registration = setup.Value.Scenes.Single();
            var catalog = SceneCatalog.Reader;
            var row = catalog.Resolve(registration.UnityGuid, parent);
            Assert.That(row.ScopeStatus, Is.EqualTo(SceneStatus.Available));
            Assert.That(row.OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));

            var snapshot = catalog.Read($"{parent}/Scope/Editor", new[] { row.UnityGuid, row.UnityGuid });
            Assert.That(snapshot.Scenes.Single().ScopeStatus, Is.EqualTo(SceneStatus.OutsideScope));
            Assert.That(snapshot.Scenes.Single().Path, Is.EqualTo(row.Path));
            // Opening the first scene replaces only the clean scratch scene created by the test runner.
            Scene opened = EditorSceneManager.OpenScene(row.Path, OpenSceneMode.Single);
            try
            {
                var refreshed = catalog.Read($"{parent}/Scope/Editor", new[] { row.UnityGuid });
                Assert.That(refreshed.Revision, Is.GreaterThan(snapshot.Revision));
                Assert.That(refreshed.Scenes.Single().ScopeStatus, Is.EqualTo(SceneStatus.OutsideScope));
                Assert.That(refreshed.Scenes.Single().OpenStatus, Is.EqualTo(SceneOpenStatus.Loaded));
                Assert.That(snapshot.Scenes.Single().OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            }

            Assert.That(opened.isLoaded, Is.False);
            Assert.That(AssetDatabase.DeleteAsset(row.Path), Is.True);
            Assert.That(catalog.Resolve(row.UnityGuid, parent).ScopeStatus, Is.EqualTo(SceneStatus.Missing));
        }

        [Test]
        public void CreateAndReopenPreserveConfigAndWorkspace()
        {
            var create = GameSetup.Create(parent, "Kitchen Garden");
            Assert.That(create.Status, Is.EqualTo(CommandStatus.Success), create.Diagnostic?.Message);
            var game = create.Value;
            Assert.That(game.DisplayName, Is.EqualTo("Kitchen Garden"));
            Assert.That(game.GameId.IsValid, Is.True);
            Assert.That(GameId.TryParse(game.GameId.ToString(), out var id) && id == game.GameId, Is.True);
            Assert.That(SceneId.TryParse(Guid.Empty.ToString(), out _), Is.False);
            Assert.That(game.ContentVersion, Is.EqualTo(1));
            Assert.That(game.ContentConfig, Is.Not.Null);
            Assert.That(game.MigrationRefs, Is.Empty);
            Assert.That(game.BootstrapScene, Is.Not.Null);
            Assert.That(game.Scenes.Single().SceneId, Is.EqualTo(game.EntrySceneId));

            var original = GameSetup.Open(game);
            Assert.That(original.Status, Is.EqualTo(CommandStatus.Success), original.Diagnostic?.Message);
            Assert.That(original.Value.SchemaVersion, Is.EqualTo(CanvasWorkspace.CurrentSchemaVersion));
            original.Value.Reconcile(original.Value.Folder);
            var node = original.Value.Nodes.Single();
            var layout = new Rect(71, 122, 236, 112);
            original.Value.CommitLayout(node, layout);
            string workspaceId = original.Value.WorkspaceId;
            string workspaceGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(original.Value));
            string workspacePath = AssetDatabase.GUIDToAssetPath(workspaceGuid);
            string configPath = AssetDatabase.GetAssetPath(game);
            Resources.UnloadAsset(original.Value);
            Resources.UnloadAsset(game);
            AssetDatabase.ImportAsset(configPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(workspacePath, ImportAssetOptions.ForceSynchronousImport);
            var reopened = GameSetup.Open(AssetDatabase.LoadAssetAtPath<GameConfig>(configPath));

            Assert.That(reopened.Status, Is.EqualTo(CommandStatus.Success), reopened.Diagnostic?.Message);
            Assert.That(reopened.Value.WorkspaceId, Is.EqualTo(workspaceId));
            Assert.That(reopened.Value.Game.GameId, Is.EqualTo(id));
            Assert.That(reopened.Value.Nodes.Single().Layout, Is.EqualTo(layout));
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(reopened.Value)), Is.EqualTo(workspaceGuid));
        }

        [Test]
        public void DuplicateRejectsBeforeWritingAndRepairKeepsGameIdentity()
        {
            var partial = GameSetup.Create(parent, "Recoverable",
                () => throw new IOException("Injected failure before saving bootstrap"));
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess));
            Assert.That(partial.Step, Is.EqualTo("Create bootstrap scene"));
            Assert.That(partial.Diagnostic.FixAction, Is.EqualTo("Repair Setup"));
            Assert.That(partial.Changes, Has.Count.EqualTo(2));
            GameId id = partial.Value.GameId;
            string path = AssetDatabase.GetAssetPath(partial.Value);
            string guid = AssetDatabase.AssetPathToGUID(path);

            var duplicate = GameSetup.Create(parent, "recoverable");
            Assert.That(duplicate.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(duplicate.Changes, Is.Empty);
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(GameSetup.Open(partial.Value).Status, Is.EqualTo(CommandStatus.Rejected));

            var repaired = GameSetup.Repair(partial.Value);
            Assert.That(repaired.Status, Is.EqualTo(CommandStatus.Success), repaired.Diagnostic?.Message);
            Assert.That(repaired.Value.GameId, Is.EqualTo(id));
            Assert.That(AssetDatabase.AssetPathToGUID(path), Is.EqualTo(guid));
            Assert.That(GameSetup.Open(repaired.Value).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(GameSetup.Repair(repaired.Value).Changes, Is.Empty);
        }

        [Test]
        public void LinuxPlayerBuildAcceptsGeneratedBootstrapAndEntry()
        {
            const BuildTarget linux = BuildTarget.StandaloneLinux64;
            if (EditorUserBuildSettings.activeBuildTarget != linux ||
                !BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, linux))
                Assert.Ignore("Requires an active Linux Standalone target and Linux Build Support.");

            var result = GameSetup.Create(parent, "Player");
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            var game = result.Value;
            var registration = game.Scenes.Single();
            string entryPath = AssetDatabase.GUIDToAssetPath(registration.UnityGuid);
            var entry = EditorSceneManager.OpenScene(entryPath, OpenSceneMode.Additive);
            try
            {
                var root = ObjectAuthoring.GetGameplayRoot(entry, registration.SceneId);
                var camera = new GameObject("Camera", typeof(Camera), typeof(AudioListener));
                SceneManager.MoveGameObjectToScene(camera, entry);
                camera.transform.SetParent(root.transform, false);
                Assert.That(EditorSceneManager.SaveScene(entry), Is.True);
            }
            finally
            {
                EditorSceneManager.CloseScene(entry, true);
            }

            var generation = GameCatalogCompiler.Generate(game);
            Assert.That(generation.HasErrors, Is.False,
                string.Join("\n", generation.Diagnostics.Select(item => item.Message)));
            var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(output);
            try
            {
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = new[] { AssetDatabase.GetAssetPath(game.BootstrapScene), entryPath },
                    target = linux,
                    locationPathName = Path.Combine(output, "Adventure.x86_64")
                });
                Assert.That(report.summary.result, Is.EqualTo(BuildResult.Succeeded));
            }
            finally
            {
                Directory.Delete(output, true);
            }
        }
    }

    public sealed class GameFoundationPlayTests
    {
        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator PlayModeBlocksCreation()
        {
            yield return new UnityEngine.TestTools.EnterPlayMode();
            string name = "DA2Play_" + Guid.NewGuid().ToString("N");
            var result = GameSetup.Create("Assets", name);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(Directory.Exists($"Assets/{name}"), Is.False);
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }
    }
}
