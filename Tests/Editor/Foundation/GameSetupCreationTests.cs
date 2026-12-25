using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    public sealed class GameSetupCreationTests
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
        public void LegacyCallbackStopsBeforeBootstrap()
        {
            int calls = 0;
            var result = GameSetup.Create(parent, "Old", () =>
            {
                calls++;
                throw new IOException("Stop");
            });
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(result.Status, Is.EqualTo(CommandStatus.PartialSuccess));
            Assert.That(result.Changes.Count, Is.EqualTo(2));
            Assert.That(result.Value.Setup2D, Is.EqualTo(Setup2DMode.Legacy));
            Assert.That(result.Value.SetupUI, Is.EqualTo(SetupUIMode.Legacy));
        }

        [Test]
        public void FailureAfterPanelPreservesOptionsAndWrittenPaths()
        {
            var result = GameSetup.CreateChecked(parent, "Partial", true,
                beforeBootstrap: () => throw new IOException("Stop after panel"),
                devices: Setup2DMode.Minimal, ui: SetupUIMode.Default);
            string folder = parent + "/Partial";
            string path = folder + "/GameConfig.asset";
            Assert.That(result.Status, Is.EqualTo(CommandStatus.PartialSuccess));
            Assert.That(result.Step, Is.EqualTo("Create bootstrap scene"));
            CollectionAssert.AreEqual(new[] { folder, path, folder + "/UI",
                folder + "/UI/AdventureTheme.tss", folder + "/UI/Panel.asset" }, result.Changes);
            Assert.That(File.Exists(folder + "/Bootstrap.unity"), Is.False);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var saved = AssetDatabase.LoadAssetAtPath<GameConfig>(path);
            Assert.That(saved.Setup2D, Is.EqualTo(Setup2DMode.Minimal));
            Assert.That(saved.SetupUI, Is.EqualTo(SetupUIMode.Default));
            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(folder + "/UI/Panel.asset");
            Assert.That(GameSetup.Repair(saved).Status, Is.EqualTo(CommandStatus.Rejected));
            var recovered = GameSetup.Repair(saved, true, true, panel);
            Assert.That(recovered.Status, Is.EqualTo(CommandStatus.Success), recovered.Diagnostic?.Message);
            Assert.That(SetupReport.Check(recovered.Value).UI, Is.EqualTo(SetupReport.State.Pass));
            Assert.That(GameSetup.Repair(recovered.Value).Changes, Is.Empty);
        }

        [Test]
        public void RebuildingSetupRetainsTheChosenGame()
        {
            var game = GameSetup.Create(parent, "Chosen").Value;
            var window = ScriptableObject.CreateInstance<GameSetupWindow>();
            try
            {
                ObjectField GameField() => window.rootVisualElement.Query<ObjectField>().ToList()
                    .Single(field => field.objectType == typeof(GameConfig));
                window.ShowUtility();
                GameField().value = game;
                window.CreateGUI();
                Assert.That(GameField().value, Is.EqualTo(game));
            }
            finally { window.Close(); }
        }

        [TestCase(99, 2)]
        [TestCase(2, 99)]
        [TestCase(0, 2)]
        public void InvalidModesNeverWriteConfig(int devices, int ui)
        {
            var result = GameSetup.CreateChecked(parent, "Invalid", true,
                devices: (Setup2DMode)devices, ui: (SetupUIMode)ui);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(Directory.Exists(parent + "/Invalid"), Is.False);
        }

        [TestCase("UI.meta")]
        [TestCase("UI/PANEL.asset.meta")]
        [TestCase("UI/adventuretheme.tss.meta")]
        public void RepairRejectsOccupiedMenuPathsBeforeWriting(string obstacle)
        {
            var partial = GameSetup.Create(parent, "Stopped", () => throw new IOException("Stop"));
            using var serialized = new SerializedObject(partial.Value);
            serialized.FindProperty("setupUI").intValue = (int)SetupUIMode.Default;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(partial.Value);
            string folder = parent + "/Stopped";
            if (obstacle.Contains("/"))
                AssetDatabase.CreateFolder(folder, "UI");
            string path = folder + "/" + obstacle;
            File.WriteAllText(path, "keep");
            var result = GameSetup.Repair(partial.Value);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(result.Changes, Is.Empty);
            Assert.That(File.ReadAllText(path), Is.EqualTo("keep"));
            Assert.That(File.Exists(folder + "/Bootstrap.unity"), Is.False);
        }

        [TestCase(true, true)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(false, false)]
        public void BlankReloadsWithSelectedDevicesAndMenu(bool minimal, bool menu)
        {
            var devices = minimal ? Setup2DMode.Minimal : Setup2DMode.Manual;
            var ui = menu ? SetupUIMode.Default : SetupUIMode.SelfManaged;
            string folder = parent + "/Blank";
            var result = GameSetup.CreateBlank(parent, "Blank", devices, ui);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            string path = folder + "/GameConfig.asset";
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var game = AssetDatabase.LoadAssetAtPath<GameConfig>(path);
            Assert.That(game.Setup2D, Is.EqualTo(devices));
            Assert.That(game.SetupUI, Is.EqualTo(ui));
            Assert.That(GameSetup.Open(game).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(game.ContentConfig.Audio, Is.Null);
            Assert.That(game.ContentConfig.StateDefinitions, Is.Null);
            Assert.That(game.ContentConfig.Dialogues, Is.Empty);
            Assert.That(File.Exists(folder + "/GameConfig.Catalog.asset"), Is.False);
            Assert.That(Directory.Exists(folder + "/UI"), Is.EqualTo(menu));
            var scene = EditorSceneManager.OpenPreviewScene(AssetDatabase.GetAssetPath(game.BootstrapScene));
            try
            {
                var roots = scene.GetRootGameObjects();
                var boot = roots.SelectMany(r => r.GetComponentsInChildren<AdventureBootstrap>(true)).Single();
                Assert.That(boot.isActiveAndEnabled, Is.True);
                Assert.That(boot.GetComponent<AudioSource>().playOnAwake, Is.False);
                Assert.That(roots.SelectMany(r => r.GetComponentsInChildren<AudioListener>(true)), Is.Empty);
                var docs = roots.SelectMany(r => r.GetComponentsInChildren<UIDocument>(true)).ToArray();
                Assert.That(docs.Length, Is.EqualTo(menu ? 1 : 0));
                if (menu)
                {
                    Assert.That(docs[0].gameObject, Is.EqualTo(boot.gameObject));
                    Assert.That(docs[0].isActiveAndEnabled, Is.True);
                    var panel = docs[0].panelSettings;
                    Assert.That(AssetDatabase.GetAssetPath(panel), Is.EqualTo(folder + "/UI/Panel.asset"));
                    string theme = folder + "/UI/AdventureTheme.tss";
                    Assert.That(AssetDatabase.GetAssetPath(panel.themeStyleSheet), Is.EqualTo(theme));
                    Assert.That(File.ReadAllText(theme), Does.Contain("unity-theme://default"));
                    Assert.That(result.Changes, Does.Contain(theme));
                }
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }

            scene = EditorSceneManager.OpenPreviewScene(AssetDatabase.GUIDToAssetPath(game.Scenes.Single().UnityGuid));
            try
            {
                var entry = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<AdventureSceneEntry>(true)).Single();
                Assert.That(entry.SceneId, Is.EqualTo(game.EntrySceneId));
                var root = entry.GameplayRoot;
                Assert.That(root.activeSelf, Is.False);
                Assert.That(root.transform.parent, Is.Null);
                var cameras = root.GetComponentsInChildren<Camera>(true);
                var listeners = root.GetComponentsInChildren<AudioListener>(true);
                if (minimal)
                {
                    var camera = cameras.Single();
                    Assert.That(camera.enabled && listeners.Single().enabled && camera.gameObject.activeSelf, Is.True);
                    Assert.That(camera.orthographic, Is.True);
                    Assert.That(camera.orthographicSize, Is.EqualTo(5));
                    Assert.That(camera.transform.localPosition, Is.EqualTo(Vector3.back * 10));
                    Assert.That(camera.transform.localRotation, Is.EqualTo(Quaternion.identity));
                    Assert.That(listeners.Single().gameObject, Is.EqualTo(camera.gameObject));
                    CollectionAssert.AreEquivalent(new Component[] { camera, listeners.Single() }, entry.Bindings);
                }
                else
                {
                    Assert.That(cameras, Is.Empty);
                    Assert.That(listeners, Is.Empty);
                    Assert.That(entry.Bindings, Is.Empty);
                }
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
            Assert.That(GameCatalogCompiler.Generate(game).HasErrors, Is.EqualTo(!minimal));
            if (minimal)
                Assert.That(GameCatalogCompiler.Verify(game, null, out _).HasErrors, Is.False);
        }
    }
}
