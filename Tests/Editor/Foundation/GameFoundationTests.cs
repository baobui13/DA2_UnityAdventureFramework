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
}
