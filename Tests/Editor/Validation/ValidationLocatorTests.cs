using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class ValidationLocatorTests
    {
        private const string PackageAsset = "Packages/com.da2.adventure-framework/Editor/Canvas/AdventureCanvas.uss";

        [Test]
        public void ExistingAbsoluteBuildOutputIsReportTextOnly()
        {
            string path = Path.GetTempFileName();
            try
            {
                AssertNotLocatable(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase(" ")]
        [TestCase("/missing/builds/KitchenGarden.x86_64")]
        [TestCase("C:/Builds/KitchenGarden.x86_64")]
        [TestCase(@"C:\Builds\KitchenGarden.x86_64")]
        [TestCase("Builds/KitchenGarden.x86_64")]
        [TestCase("AssetsBackup/Content.asset")]
        [TestCase("PackagesBackup/Content.asset")]
        [TestCase("Assets/")]
        [TestCase("Assets//Content.asset")]
        [TestCase("Assets/./Content.asset")]
        [TestCase("Assets/../" + PackageAsset)]
        [TestCase(@"Assets/Other\Content.asset")]
        [TestCase("Assets/Broken\0Locator.asset")]
        [TestCase("Assets/__DA2_MissingLocator__/Missing.asset")]
        public void InvalidOrMissingLocatorDoesNotNavigateOrWarn(string locator)
        {
            AssertNotLocatable(locator);
        }

        [Test]
        public void PackageAssetLocatorStillSelectsTheAsset()
        {
            var asset = AssetDatabase.LoadMainAssetAtPath(PackageAsset);
            Assert.That(asset, Is.Not.Null);
            var diagnostic = Diagnostic(PackageAsset);
            var selection = Selection.objects;
            try
            {
                Assert.That(ValidationReport.CanLocate(diagnostic), Is.True);
                Assert.That(Selection.objects, Is.EqualTo(selection));
                Assert.That(ValidationReport.OpenFix(diagnostic), Is.True);
                Assert.That(Selection.activeObject, Is.EqualTo(asset));
            }
            finally
            {
                Selection.objects = selection;
            }
        }

        [Test]
        public void PrefabHierarchyLocatorStillSelectsTheChildInPrefabStage()
        {
            var selection = Selection.objects;
            string path = AssetDatabase.GenerateUniqueAssetPath("Assets/__DA2_LocatorFixture.prefab");
            var preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var root = ObjectFactory.CreateGameObject(preview, HideFlags.None, "Locator Root");
                var child = ObjectFactory.CreateGameObject(preview, HideFlags.None, "Door/Target");
                child.transform.SetParent(root.transform);
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }

            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                string locator = ObjectIdentityValidator.Locate(path, prefab.transform.GetChild(0));
                var diagnostic = new AdventureDiagnostic("OBJECT_ID_ON_PREFAB", AdventureSeverity.Error,
                    "Remove the scene identity from this prefab.", default, "Prefab", null, locator);
                Assert.That(ValidationReport.CanLocate(diagnostic), Is.True);
                Assert.That(PrefabStageUtility.GetCurrentPrefabStage(), Is.Null);
                Assert.That(ValidationReport.OpenFix(diagnostic), Is.True);
                Assert.That(PrefabStageUtility.GetCurrentPrefabStage().assetPath, Is.EqualTo(path));
                Assert.That(Selection.activeGameObject.name, Is.EqualTo("Door/Target"));
            }
            finally
            {
                if (PrefabStageUtility.GetCurrentPrefabStage() != null)
                    StageUtility.GoToMainStage();
                Selection.objects = selection;
                AssetDatabase.DeleteAsset(path);
            }
        }

        private static void AssertNotLocatable(string locator)
        {
            var invalidPaths = new List<string>();
            var diagnostic = Diagnostic(locator);
            var selection = Selection.objects;
            void RecordWarning(string message, string trace, LogType type)
            {
                if (message.StartsWith("Invalid AssetDatabase path:", System.StringComparison.Ordinal))
                    invalidPaths.Add(message);
            }

            Application.logMessageReceived += RecordWarning;
            try
            {
                bool canLocate = ValidationReport.CanLocate(diagnostic);
                bool opened = ValidationReport.OpenFix(diagnostic);
                Assert.That(invalidPaths, Is.Empty);
                Assert.That(canLocate, Is.False);
                Assert.That(opened, Is.False);
                Assert.That(Selection.objects, Is.EqualTo(selection));
                Assert.That(diagnostic.SourceLocator, Is.EqualTo(locator));
                Assert.That(diagnostic.FixAction, Is.EqualTo("Inspect the build report."));
            }
            finally
            {
                Application.logMessageReceived -= RecordWarning;
                Selection.objects = selection;
            }
        }

        private static AdventureDiagnostic Diagnostic(string locator) =>
            new("PLAYER_BUILD_SUCCEEDED", AdventureSeverity.Info, "Built StandaloneLinux64.",
                default, "Game", null, locator, "Inspect the build report.");
    }
}
