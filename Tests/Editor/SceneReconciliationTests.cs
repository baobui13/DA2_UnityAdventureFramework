using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class SceneReconciliationTests
    {
        private string fixtureFolder;
        private string scope;
        private CanvasWorkspace workspace;
        private AdventureCanvasWindow window;

        [SetUp]
        public void CreateFixture()
        {
            string folderGuid = AssetDatabase.CreateFolder("Assets", "AdventureCanvasTests_" + Guid.NewGuid().ToString("N"));
            fixtureFolder = AssetDatabase.GUIDToAssetPath(folderGuid);
            scope = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(fixtureFolder, "Scenes"));
            workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.SetFolder(scope);
            AssetDatabase.CreateAsset(workspace, fixtureFolder + "/Workspace.asset");
        }

        [TearDown]
        public void RemoveFixture()
        {
            if (window)
                window.Close();
            if (workspace)
            {
                Undo.ClearUndo(workspace);
                var key = $"DA2.AdventureWorkspace.{Application.dataPath}.{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(workspace))}.View";
                foreach (var suffix in new[] { ".X", ".Y", ".Zoom", ".Snap" })
                    EditorPrefs.DeleteKey(key + suffix);
            }

            if (!string.IsNullOrEmpty(fixtureFolder))
                AssetDatabase.DeleteAsset(fixtureFolder);
        }

        [Test]
        public void CreateAndRenamePreservesNodeIdentityAndSavedLayout()
        {
            string originalScene = SceneManager.GetActiveScene().path;
            int originalCount = SceneManager.sceneCount;
            string kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            string garden = SceneAssetCommands.Create(scope, "Garden");

            workspace.Reconcile(scope);
            SceneNode node = workspace.Find(kitchen);
            string nodeId = node.NodeId;
            var layout = new Rect(321, 189, 280, 144);
            workspace.CommitLayout(node, layout);

            // Simulate a rename from the Project window.
            Assert.That(AssetDatabase.RenameAsset(node.AssetPath, "GrandmaKitchen"), Is.Empty);
            workspace.Reconcile(scope);
            workspace.Reconcile(scope);

            Assert.That(workspace.Nodes.Select(item => item.SceneGuid), Is.EquivalentTo(new[] { kitchen, garden }));
            Assert.That(workspace.Find(kitchen).NodeId, Is.EqualTo(nodeId));
            Assert.That(workspace.Find(kitchen).Title, Is.EqualTo("GrandmaKitchen"));
            Assert.That(workspace.Find(kitchen).Layout, Is.EqualTo(layout));
            Assert.That(EditorUtility.IsDirty(workspace), Is.False);
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(originalScene));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(originalCount));
        }

        [Test]
        public void MoveOutsideScopeAndDeleteRetainTheDiagnosticNode()
        {
            string kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            workspace.Reconcile(scope);
            string nodeId = workspace.Find(kitchen).NodeId;
            string originalPath = workspace.Find(kitchen).AssetPath;
            string movedPath = fixtureFolder + "/Kitchen.unity";

            Assert.That(AssetDatabase.MoveAsset(originalPath, movedPath), Is.Empty);
            workspace.Reconcile(scope);
            Assert.That(workspace.Find(kitchen).Status, Is.EqualTo(SceneStatus.OutsideScope));
            Assert.That(workspace.Find(kitchen).NodeId, Is.EqualTo(nodeId));

            Assert.That(AssetDatabase.MoveAsset(movedPath, originalPath), Is.Empty);
            workspace.Reconcile(scope);
            Assert.That(workspace.Find(kitchen).Status, Is.EqualTo(SceneStatus.Available));
            Assert.That(workspace.Find(kitchen).NodeId, Is.EqualTo(nodeId));

            Assert.That(AssetDatabase.DeleteAsset(originalPath), Is.True);
            workspace.Reconcile(scope);
            Assert.That(workspace.Find(kitchen).Status, Is.EqualTo(SceneStatus.Missing));
            Assert.That(workspace.Find(kitchen).AssetPath, Is.EqualTo(originalPath));
            Assert.That(workspace.Find(kitchen).NodeId, Is.EqualTo(nodeId));
        }

        [Test]
        public void SceneLayoutAndEdgesSurviveMovesTrashRestoreAndWorkspaceReload()
        {
            string kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            string garden = SceneAssetCommands.Create(scope, "Garden");
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, fixtureFolder + "/GameConfig.asset");
            workspace.Initialize(game, scope);
            Assert.That(GameplaySceneCommands.Register(game, garden).Status, Is.EqualTo(CommandStatus.Success));
            workspace.Reconcile(scope);

            var gardenNode = workspace.Find(garden);
            string nodeId = gardenNode.NodeId;
            var layout = new Rect(320, 210, 236, 112);
            workspace.CommitLayout(gardenNode, layout);
            workspace.SetCollapsed(gardenNode, false);
            workspace.CommitLayouts(new[] { new CanvasLayoutChange(gardenNode, new Rect(layout.position, new Vector2(490, 330)), true) });
            workspace.SetCollapsed(gardenNode, true);
            var edge = workspace.ConnectPresentation(workspace.Find(kitchen), gardenNode);
            string inside = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(scope, "Inside"));

            for (int i = 0; i < 3; i++)
            {
                Assert.That(SceneAssetCommands.Rename(garden, $"Garden{i}").Status, Is.EqualTo(CommandStatus.Success));
                Assert.That(SceneAssetCommands.Move(garden, i % 2 == 0 ? inside : scope).Status, Is.EqualTo(CommandStatus.Success));
                workspace.Reconcile(scope);
                Assert.That(workspace.Nodes.Count(node => node.SceneGuid == garden), Is.EqualTo(1));
            }

            Assert.That(SceneAssetCommands.Move(garden, fixtureFolder).Status, Is.EqualTo(CommandStatus.Success));
            workspace.Reconcile(scope);
            Assert.That(workspace.Find(garden).Status, Is.EqualTo(SceneStatus.OutsideScope));
            workspace.SetHidden(garden, true);
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(garden));
            workspace.SetHidden(garden, false);

            Assert.That(SceneAssetCommands.Move(garden, scope).Status, Is.EqualTo(CommandStatus.Success));
            workspace.Reconcile(scope);
            string path = AssetDatabase.GUIDToAssetPath(garden);
            byte[] sceneBytes = File.ReadAllBytes(path);
            byte[] metaBytes = File.ReadAllBytes(path + ".meta");
            Assert.That(AssetDatabase.MoveAssetToTrash(path), Is.True);
            workspace.Reconcile(scope);
            Assert.That(workspace.Find(garden).Status, Is.EqualTo(SceneStatus.Missing));
            Assert.That(workspace.Find(garden).AssetPath, Is.EqualTo(path));
            var viewport = new CanvasViewport();
            viewport.SetNodes(workspace.Nodes, null, new Dictionary<string, IReadOnlyList<ICanvasNode>>(), _ => { },
                workspace.PresentationEdges, new Dictionary<string, string>());
            Assert.That(viewport.EdgeVisuals.Single().MissingTo, Is.True);

            File.WriteAllBytes(path, sceneBytes);
            File.WriteAllBytes(path + ".meta", metaBytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.That(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.EqualTo(garden));
            workspace.Reconcile(scope);

            string workspacePath = AssetDatabase.GetAssetPath(workspace);
            Undo.ClearUndo(workspace);
            Resources.UnloadAsset(workspace);
            workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(workspacePath);
            workspace.Reconcile(scope);

            var restored = workspace.Find(garden);
            Assert.That(workspace.Nodes.Select(node => node.SceneGuid), Is.EquivalentTo(new[] { kitchen, garden }));
            Assert.That(restored.NodeId, Is.EqualTo(nodeId));
            Assert.That(restored.Layout, Is.EqualTo(layout));
            Assert.That(restored.ExpandedSize, Is.EqualTo(new Vector2(490, 330)));
            Assert.That(restored.Collapsed, Is.True);
            Assert.That(restored.Status, Is.EqualTo(SceneStatus.Available));
            Assert.That(workspace.PresentationEdges.Single().EdgeId, Is.EqualTo(edge.EdgeId));
            Assert.That(workspace.PresentationEdges.Single().To.NodeId, Is.EqualTo(nodeId));
            Assert.That(EditorUtility.IsDirty(workspace), Is.False);
        }

        [Test]
        public void WorkspaceProjectsRegisteredMissingScenesBeforeTheirFirstDiscovery()
        {
            string garden = SceneAssetCommands.Create(fixtureFolder, "Garden");
            var game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Garden");
            AssetDatabase.CreateAsset(game, fixtureFolder + "/GameConfig.asset");
            workspace.Initialize(game, scope);
            Assert.That(GameplaySceneCommands.Register(game, garden).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(garden)), Is.True);

            workspace.Reconcile(scope);
            var node = workspace.Nodes.Single();
            Assert.That(node.SceneGuid, Is.EqualTo(garden));
            Assert.That(node.Title, Is.EqualTo("Garden"));
            Assert.That(node.Status, Is.EqualTo(SceneStatus.Missing));
            Assert.That(node.AssetPath, Is.Null.Or.Empty);
        }

        [UnityTest, Explicit("Run in its own Editor with graphics.")]
        public IEnumerator WindowCoalescesImportsAndUndoAndRetainsPartialTrashDiagnostic()
        {
            string kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            string garden = SceneAssetCommands.Create(scope, "Garden");
            var counted = new CountingSceneCatalog();
            window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            window.Bind(workspace, counted);
            window.Show();
            yield return null;
            yield return null;
            var gardenNode = workspace.Find(garden);
            string id = gardenNode.NodeId;
            var initial = gardenNode.Layout;
            var edge = workspace.ConnectPresentation(workspace.Find(kitchen), gardenNode);
            Undo.IncrementCurrentGroup();
            workspace.CommitLayouts(new[] {
                new CanvasLayoutChange(gardenNode, new Rect(initial.position + new Vector2(74, 35), initial.size))
            });
            var created = SceneAssetCommands.CreateScene(scope, "Pantry");
            Assert.That(created.Status, Is.EqualTo(CommandStatus.Success), created.Diagnostic?.Message);
            window.ShowSceneResult(created, created.Value, new Vector2(482, 32));
            string newNodeId = workspace.Find(created.Value).NodeId;
            Label GardenTitle() => window.rootVisualElement.Query<Label>("node-title").ToList()
                .Single(title => (title.parent.parent.userData as SceneNode)?.SceneGuid == garden);
            var gardenTitle = GardenTitle();

            int previousReads = counted.Reads;
            Assert.That(SceneAssetCommands.Rename(garden, "Courtyard").Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(SceneAssetCommands.Rename(kitchen, "Kitchenette").Status, Is.EqualTo(CommandStatus.Success));
            Undo.PerformUndo();
            Assert.That(counted.Reads, Is.EqualTo(previousReads));
            yield return null;
            yield return null;
            Assert.That(counted.Reads, Is.EqualTo(previousReads + 1));
            Assert.That(workspace.Find(garden).Layout, Is.EqualTo(initial));
            Assert.That(workspace.Find(garden).Title, Is.EqualTo("Courtyard"));
            Assert.That(GardenTitle(), Is.SameAs(gardenTitle));
            Assert.That(gardenTitle.text, Is.EqualTo("Courtyard"));
            Assert.That(gardenTitle.parent.parent.userData, Is.SameAs(workspace.Find(garden)));
            Assert.That(workspace.Find(garden).NodeId, Is.EqualTo(id));
            Assert.That(workspace.Find(created.Value).NodeId, Is.EqualTo(newNodeId));
            Assert.That(workspace.Find(created.Value).Layout.position, Is.EqualTo(new Vector2(482, 32)));

            var cancelled = SceneAssetCommands.Trash(garden, _ => false);
            window.ShowSceneResult(cancelled);
            Assert.That(counted.Reads, Is.EqualTo(previousReads + 1));
            Assert.That(workspace.Find(garden).Status, Is.EqualTo(SceneStatus.Available));

            const string fault = "Injected post-trash refresh failure";
            var partial = SceneAssetCommands.Trash(garden, _ => true, afterTrash: () => throw new InvalidOperationException(fault));
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess), partial.Diagnostic?.Message);
            window.ShowSceneResult(partial);
            yield return null;
            yield return null;
            Assert.That(workspace.Find(garden).Status, Is.EqualTo(SceneStatus.Missing));
            Assert.That(workspace.Find(garden).NodeId, Is.EqualTo(id));
            Assert.That(workspace.PresentationEdges.Single().EdgeId, Is.EqualTo(edge.EdgeId));
            Assert.That(window.rootVisualElement.Q<Label>(className: "adventure-message").text, Is.EqualTo(fault));
            window.CreateGUI();
            Assert.That(window.rootVisualElement.Q<Label>(className: "adventure-message").text, Is.EqualTo(fault));

            Undo.IncrementCurrentGroup();
            workspace.SetHidden(garden, true);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            window.CreateGUI();
            Assert.That(EditorUtility.IsDirty(workspace), Is.False);

            Undo.IncrementCurrentGroup();
            workspace.SetHidden(garden, true);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            window.Close();
            window = null;

            string workspacePath = AssetDatabase.GetAssetPath(workspace);
            Undo.ClearUndo(workspace);
            Resources.UnloadAsset(workspace);
            workspace = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(workspacePath);
            Assert.That(workspace.IsHidden(garden), Is.False);
            Assert.That(workspace.Find(garden).NodeId, Is.EqualTo(id));
        }

        private sealed class CountingSceneCatalog : ISceneCatalog
        {
            public int Reads { get; private set; }

            public SceneInfo Resolve(string guid, string folder) => SceneCatalog.Resolve(guid, folder);

            public SceneCatalogSnapshot Read(string folder, IEnumerable<string> includeGuids)
            {
                Reads++;
                return SceneCatalog.Reader.Read(folder, includeGuids);
            }
        }

        [Test]
        public void DuplicateSceneNameDoesNotCreateAnotherAsset()
        {
            string kitchen = SceneAssetCommands.Create(scope, "Kitchen");

            Assert.Throws<InvalidOperationException>(() => SceneAssetCommands.Create(scope, "Kitchen"));
            Assert.That(SceneCatalog.List(scope).Select(scene => scene.Guid), Is.EqualTo(new[] { kitchen }));
        }

        [Test]
        public void NumberedCreationSkipsExistingNameAndKeepsRequestedPosition()
        {
            SceneAssetCommands.Create(scope, "Scene1");
            string second = SceneAssetCommands.CreateNumbered(scope);
            string third = SceneAssetCommands.CreateNumbered(scope);
            var position = new Vector2(-96, 240);

            workspace.Reconcile(scope, second, position);
            workspace.Reconcile(scope);

            Assert.That(workspace.Find(second).Title, Is.EqualTo("scene2"));
            Assert.That(workspace.Find(third).Title, Is.EqualTo("scene3"));
            Assert.That(workspace.Find(second).Layout.position, Is.EqualTo(position));
            Assert.That(workspace.Nodes.Count, Is.EqualTo(3));
        }
    }
}
