using System;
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
        public void IncompleteConfigDoesNotScanMissingScenesOrVerifyCatalog()
        {
            var game = UnityEngine.ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Incomplete");
            AssetDatabase.CreateAsset(game, parent + "/Incomplete.asset");
            int previews = EditorSceneManager.previewSceneCount;
            var report = SetupReport.Check(game);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(report.Structure, Is.EqualTo(SetupReport.State.Error));
            Assert.That(report.Source, Is.EqualTo(SetupReport.State.Error));
            Assert.That(report.UI, Is.EqualTo(SetupReport.State.Error));
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Unchecked));
        }
    }
}
