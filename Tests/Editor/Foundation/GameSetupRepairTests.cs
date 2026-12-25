using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    public sealed class GameSetupRepairTests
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

        [TestCase("Bootstrap.unity")]
        [TestCase("Entry.unity")]
        public void InterruptedSaveKeepsUnlinkedAssetForManualRecovery(string target)
        {
            string activePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
            var selection = Selection.objects;
            int count = UnityEngine.SceneManagement.SceneManager.sceneCount;
            int previews = EditorSceneManager.previewSceneCount;
            var partial = GameSetup.CreateChecked(parent, "Interrupted", true, afterSceneSave: path =>
            {
                if (Path.GetFileName(path) == target)
                    throw new IOException("Test fault after saving " + target);
            });
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess));
            string path = partial.Changes.Single(item => item.EndsWith("/" + target, StringComparison.Ordinal));
            var snapshot = File.ReadAllBytes(path);
            var game = partial.Value;
            Assert.That(game, Is.Not.Null);
            var id = game.GameId;
            var retry = GameSetup.Repair(game);
            Assert.That(retry.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(retry.Changes, Is.Empty);
            Assert.That(game.GameId, Is.EqualTo(id));
            Assert.That(game.EntrySceneId.IsValid, Is.False);
            Assert.That((bool)game.BootstrapScene, Is.EqualTo(target == "Entry.unity"));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(UnityEngine.SceneManagement.SceneManager.sceneCount, Is.EqualTo(count));
            Assert.That(UnityEngine.SceneManagement.SceneManager.GetActiveScene().path, Is.EqualTo(activePath));
            CollectionAssert.AreEqual(selection, Selection.objects);
            Debug.Log($"G08 {target}: {partial.Step} [{string.Join(", ", partial.Changes)}] retry={retry.Status}");
        }

        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void MissingDevicesAreRestoredOnce(bool camera, bool listener)
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            string path = GameSetup.ResolveEntry(game);
            Edit(path, root =>
            {
                var entry = root.scene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>()).Single(item => item);
                using var serialized = new SerializedObject(entry);
                serialized.FindProperty("bindings").ClearArray();
                serialized.ApplyModifiedPropertiesWithoutUndo();
                var device = root.GetComponentInChildren<Camera>(true).gameObject;
                if (camera) UnityEngine.Object.DestroyImmediate(device.GetComponent<Camera>());
                if (listener) UnityEngine.Object.DestroyImmediate(device.GetComponent<AudioListener>());
            });
            Assert.That(GameSetup.Repair(game).Changes, Does.Contain(path));
            Assert.That(SetupReport.Check(game).Source, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(GameSetup.Repair(game).Changes, Is.Empty);
        }

        private static void Edit(string path, Action<GameObject> edit)
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                    if (root.GetComponentInChildren<Camera>(true) || root.GetComponent<AdventureBootstrap>())
                        edit(root);
                Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void CatalogDistinguishesDirtyAssetsFromStaleSavedSources()
        {
            var game = GameSetup.CreateBlank(parent, "Catalog", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            var generated = GameCatalogCompiler.Generate(game);
            Assert.That(generated.HasErrors, Is.False, string.Join("\n", generated.Diagnostics.Select(d => d.Message)));
            var report = SetupReport.Check(game);
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Pass), report.Details);
            var catalog = AssetDatabase.LoadAssetAtPath<GameCatalog>(Path.ChangeExtension(AssetDatabase.GetAssetPath(game), ".Catalog.asset"));
            Assert.That(catalog, Is.Not.Null);
            EditorUtility.SetDirty(catalog);
            try
            {
                Assert.That(SetupReport.Check(game).Details, Does.Contain("CATALOG_DIRTY"));
            }
            finally
            {
                AssetDatabase.SaveAssetIfDirty(catalog);
            }
            using var serialized = new SerializedObject(game);
            serialized.FindProperty("displayName").stringValue = "Changed title";
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.That(SetupReport.Check(game).Catalog, Is.EqualTo(SetupReport.State.Unchecked));
            AssetDatabase.SaveAssetIfDirty(game);
            report = SetupReport.Check(game);
            Assert.That(report.Details, Does.Contain("CATALOG_STALE"), report.Details);
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Error));
        }

        [Test]
        public void SharedEntryCannotReceiveDevices()
        {
            var game = GameSetup.CreateBlank(parent, "Manual", Setup2DMode.Manual, SetupUIMode.SelfManaged).Value;
            string configPath = AssetDatabase.GetAssetPath(game);
            var other = GameSetup.CreateBlank(parent, "Other", Setup2DMode.Manual, SetupUIMode.SelfManaged).Value;
            game = AssetDatabase.LoadAssetAtPath<GameConfig>(configPath);
            other.AddScene(game.Scenes.Single());
            EditorUtility.SetDirty(other);
            AssetDatabase.SaveAssetIfDirty(other);
            var path = GameSetup.ResolveEntry(game);
            var snapshot = File.ReadAllBytes(path);
            var result = GameSetup.Repair(game, true, false);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Diagnostic.Message, Does.Contain(AssetDatabase.GetAssetPath(other)));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
        }

        [TestCase("disabled")]
        [TestCase("wrongObject")]
        [TestCase("theme")]
        public void InvalidDocumentIsNotReplaced(string problem)
        {
            var game = GameSetup.CreateBlank(parent, "Menu", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            var path = AssetDatabase.GetAssetPath(game.BootstrapScene);
            Edit(path, root =>
            {
                var document = root.GetComponent<UIDocument>();
                var panel = document.panelSettings;
                if (problem == "disabled")
                    document.enabled = false;
                if (problem == "wrongObject")
                {
                    UnityEngine.Object.DestroyImmediate(document);
                    var holder = new GameObject("Wrong");
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(holder, root.scene);
                    holder.AddComponent<UIDocument>().panelSettings = panel;
                }
                if (problem == "theme")
                {
                    panel.themeStyleSheet = null;
                    EditorUtility.SetDirty(panel);
                    AssetDatabase.SaveAssetIfDirty(panel);
                }
            });
            var snapshot = File.ReadAllBytes(path);
            Assert.That(SetupReport.Check(game).UI, Is.EqualTo(SetupReport.State.Error));
            Assert.That(GameSetup.Repair(game).Status, Is.EqualTo(CommandStatus.Rejected));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
        }

        [Test]
        public void ConflictDoesNotHideBootstrapOrWriteEntry()
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            string path = GameSetup.ResolveEntry(game);
            Edit(path, root => root.AddComponent<Camera>());
            var snapshot = File.ReadAllBytes(path);
            var report = SetupReport.Check(game);
            Assert.That(report.Source, Is.EqualTo(SetupReport.State.Error));
            Assert.That(report.UI, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Unchecked));
            Assert.That(GameSetup.Repair(game).Status, Is.EqualTo(CommandStatus.Rejected));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
        }

        [Test]
        public void LostDocumentReusesConfirmedPanel()
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            string path = AssetDatabase.GetAssetPath(game.BootstrapScene);
            Edit(path, root => UnityEngine.Object.DestroyImmediate(root.GetComponent<UIDocument>()));
            Assert.That(SetupReport.Check(game).UI, Is.EqualTo(SetupReport.State.Error));
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(parent + "/Blank/UI/Panel.asset");
            Assert.That(GameSetup.Repair(game, true, true, panel).Changes, Does.Contain(path));
            Assert.That(SetupReport.Check(game).UI, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(GameSetup.Repair(game).Changes, Is.Empty);
        }

        [TestCase("disabled")]
        [TestCase("inactive")]
        [TestCase("binding")]
        [TestCase("outside")]
        [TestCase("activeRoot")]
        public void AmbiguousDevicesAreBlocked(string problem)
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.SelfManaged).Value;
            string path = GameSetup.ResolveEntry(game);
            Edit(path, root =>
            {
                var camera = root.GetComponentInChildren<Camera>(true);
                switch (problem)
                {
                    case "disabled": camera.enabled = false; break;
                    case "inactive": camera.gameObject.SetActive(false); break;
                    case "binding": UnityEngine.Object.DestroyImmediate(camera); break;
                    case "outside": camera.transform.SetParent(null); break;
                    case "activeRoot": root.SetActive(true); break;
                }
            });
            var snapshot = File.ReadAllBytes(path);
            Assert.That(GameSetup.Repair(game).Status, Is.EqualTo(CommandStatus.Rejected));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
        }

        [Test]
        public void DirtyEntryBlocksCheckAndRepair()
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.SelfManaged).Value;
            string path = GameSetup.ResolveEntry(game);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                EditorSceneManager.MarkSceneDirty(scene);
                var report = SetupReport.Check(game);
                Assert.That(report.Source, Is.EqualTo(SetupReport.State.Error));
                Assert.That(report.UI, Is.EqualTo(SetupReport.State.Pass));
                Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Unchecked));
                Assert.That(GameSetup.Repair(game).Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(scene.isDirty, Is.True);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void RepeatedRepairPreservesEntry()
        {
            var game = GameSetup.CreateBlank(parent, "Blank", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            var path = GameSetup.ResolveEntry(game);
            int previews = EditorSceneManager.previewSceneCount;
            var report = SetupReport.Check(game);
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            Assert.That(report.Source, Is.EqualTo(SetupReport.State.Pass), report.Details);
            Assert.That(report.UI, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(report.Catalog, Is.EqualTo(SetupReport.State.Error));
            var snapshot = File.ReadAllBytes(path);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                Assert.That(GameSetup.Repair(game).Changes, Is.Empty);
                CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
            }
        }
    }
}
