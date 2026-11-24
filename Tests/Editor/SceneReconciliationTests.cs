using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class SceneReconciliationTests
    {
        private string fixtureFolder;
        private string scope;
        private CanvasWorkspace workspace;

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
            if (workspace)
                Undo.ClearUndo(workspace);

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
