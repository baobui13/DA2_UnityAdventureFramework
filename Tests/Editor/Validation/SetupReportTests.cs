using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DA2.AdventureFramework.Editor.Tests.Validation
{
    public sealed class SetupReportTests
    {
        private string parent;

        [SetUp]
        public void SetUp()
        {
            string name = "DA2Creation_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            parent = "Assets/" + name;
        }

        [TearDown]
        public void TearDown() => AssetDatabase.DeleteAsset(parent);

        [Test]
        public void MissingCatalogDoesNotInvalidateEntry()
        {
            var game = KitchenGardenFixture.Create(parent);
            var workspace = UnityEngine.ScriptableObject.CreateInstance<CanvasWorkspace>();
            workspace.Initialize(game, parent);
            AssetDatabase.CreateAsset(workspace, parent + "/Workspace.asset");
            int previews = EditorSceneManager.previewSceneCount;
            var report = SetupReport.Check(game);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(report.Source, Is.EqualTo(SetupReport.State.Pass), report.Details);
            Assert.That(report.UI, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Error));
        }
    }
}
