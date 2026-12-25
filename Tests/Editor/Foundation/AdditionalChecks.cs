using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.SceneManagement;
using UnityEditor.UIElements;

namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    public sealed class AdditionalChecks
    {
        string root;
        [SetUp]
        public void Before()
        {
            string folder = "Phase4_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder);
            root = "Assets/" + folder;
        }

        [TearDown]
        public void After() => AssetDatabase.DeleteAsset(root);

        static void Modify(string path, Action<Scene> action)
        {
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                action(scene);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        [Test]
        public void OpenEntryCanUndoBothDevicesAndBindingsTogether()
        {
            var game = GameSetup.CreateBlank(root, "UndoGame", Setup2DMode.Manual, SetupUIMode.SelfManaged).Value;
            var assetPath = AssetDatabase.GetAssetPath(game);
            string path = GameSetup.ResolveEntry(game);
            var current = SceneManager.GetActiveScene();
            bool untitled = SceneManager.sceneCount == 1 && string.IsNullOrEmpty(current.path) && !current.isDirty;
            var priorSetup = current.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            var scene = EditorSceneManager.OpenScene(path, untitled ? OpenSceneMode.Single : OpenSceneMode.Additive);
            try
            {
                var entry = SetupRepair.Components<AdventureSceneEntry>(scene).Single();
                int originalCount = entry.Bindings.Count;
                game = AssetDatabase.LoadAssetAtPath<GameConfig>(assetPath);
                var result = GameSetup.Repair(game, true, false);
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
                Assert.That(entry.Bindings.Count, Is.EqualTo(originalCount + 2));
                Undo.PerformUndo();
                Assert.That(entry.Bindings.Count, Is.EqualTo(originalCount));
                Assert.That(SetupRepair.Components<Camera>(scene), Is.Empty);
                Assert.That(SetupRepair.Components<AudioListener>(scene), Is.Empty);
                Assert.IsTrue(scene.isDirty);
                Undo.PerformRedo();
                Assert.That(entry.Bindings.Count, Is.EqualTo(originalCount + 2));
                Assert.That(SetupRepair.Components<Camera>(scene), Has.Length.EqualTo(1));
                Assert.That(SetupRepair.Components<AudioListener>(scene), Has.Length.EqualTo(1));
            }
            finally
            {
                if (untitled)
                    EditorSceneManager.NewScene(priorSetup, NewSceneMode.Single);
                else
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void CustomCameraAndPanelPreserveBytes()
        {
            var game = GameSetup.CreateBlank(root, "Custom", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            var entry = GameSetup.ResolveEntry(game);
            var boot = AssetDatabase.GetAssetPath(game.BootstrapScene);
            Modify(entry, scene =>
            {
                var camera = SetupRepair.Components<Camera>(scene).Single();
                camera.orthographic = false;
                camera.fieldOfView = 41;
            });
            AssetDatabase.CopyAsset(root + "/Custom/UI/Panel.asset", root + "/CustomPanel.asset");
            Modify(boot, scene => SetupRepair.Components<UIDocument>(scene).Single().panelSettings =
                AssetDatabase.LoadAssetAtPath<PanelSettings>(root + "/CustomPanel.asset"));
            var paths = new[] { entry, boot, root + "/CustomPanel.asset" };
            var hashes = paths.Select(File.ReadAllBytes).ToArray();
            for (int i = 0; i < 2; ++i)
            {
                Assert.AreEqual(SetupReport.State.Pass, SetupReport.Check(game).UI);
                var result = GameSetup.Repair(game);
                Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
                Assert.IsEmpty(result.Changes);
                for (int j = 0; j < paths.Length; j++)
                    CollectionAssert.AreEqual(hashes[j], File.ReadAllBytes(paths[j]));
            }
        }

        [Test]
        public void ExplicitDocumentWarnsForSelfManagedAndLegacyAllowsNoMenu()
        {
            var game = GameSetup.CreateBlank(root, "Custom", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            using var settings = new SerializedObject(game);
            settings.FindProperty("setupUI").intValue = (int)SetupUIMode.SelfManaged;
            settings.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(game);
            Assert.AreEqual(SetupReport.State.Warning, SetupReport.Check(game).UI);
            Assert.IsEmpty(GameSetup.Repair(game).Changes);
            var old = GameSetup.Create(root, "Old").Value;
            Assert.AreEqual(SetupReport.State.Pass, SetupReport.Check(old).UI);
            Assert.IsEmpty(GameSetup.Repair(old).Changes);
        }

        [Test]
        public void WrongCatalogAndProfileRemainReadOnly()
        {
            var source = GameSetup.CreateBlank(root, "Source", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            Assert.IsFalse(GameCatalogCompiler.Generate(source).HasErrors);
            var dest = GameSetup.CreateBlank(root, "Dest", Setup2DMode.Minimal, SetupUIMode.Default).Value;
            string path = AssetDatabase.GetAssetPath(dest.BootstrapScene);
            Modify(path, scene =>
            {
                using var data = new SerializedObject(SetupRepair.Components<AdventureBootstrap>(scene).Single());
                data.FindProperty("catalog").objectReferenceValue = AssetDatabase.LoadAssetAtPath<GameCatalog>(root + "/Source/GameConfig.Catalog.asset");
                data.ApplyModifiedPropertiesWithoutUndo();
            });
            var snapshot = File.ReadAllBytes(path);
            var profile = EditorBuildSettings.globalScenes.Select(item => item.path).ToArray();
            var report = SetupReport.Check(dest);
            Assert.That(report.Details, Does.Contain("CATALOG_STALE"), report.Details);
            Assert.That(GameValidator.ValidateBuild(dest, null).Diagnostics.Any(d=>d.Code=="SCENE_PROFILE_EXCLUDED"), Is.True);
            Assert.That(GameSetup.Open(dest).Status, Is.EqualTo(CommandStatus.Success));
            CollectionAssert.AreEqual(profile, EditorBuildSettings.globalScenes.Select(item => item.path));
            CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
        }

        [Test]
        public void RelinkAndChangedPreviewMustBeReviewed()
        {
            var game = GameSetup.CreateBlank(root, "Device", Setup2DMode.Manual, SetupUIMode.SelfManaged).Value;
            var path = GameSetup.ResolveEntry(game);
            var window = ScriptableObject.CreateInstance<GameSetupWindow>();
            try
            {
                window.ShowUtility();
                var ui = window.rootVisualElement;
                void Press(string text)
                {
                    var button = ui.Query<Button>().ToList().Single(b => b.text == text);
                    Assert.IsTrue(button.enabledInHierarchy);
                    using var evt = NavigationSubmitEvent.GetPooled();
                    evt.target = button;
                    button.SendEvent(evt);
                }
                ui.Query<ObjectField>().ToList().Single(f => f.objectType == typeof(GameConfig)).value = game;
                Press("Repair Setup");
                ui.Query<Toggle>().ToList().Single(t => t.label.StartsWith("Add missing")).value = true;
                Modify(path, scene => SetupRepair.Components<AdventureSceneEntry>(scene).Single().name = "New metadata");
                var snapshot = File.ReadAllBytes(path);
                Press("Apply Repair");
                Assert.That(ui.Q<Label>("setup-report").text, Does.Contain("Source changed"));
                CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
                var registration = game.Scenes.Single();
                game.ReplaceScene(registration, new SceneRegistration(game.EntrySceneId, Guid.NewGuid().ToString("N"), "Missing"));
                EditorUtility.SetDirty(game);
                AssetDatabase.SaveAssetIfDirty(game);
                Assert.AreEqual(CommandStatus.Rejected, GameSetup.Repair(game, true, false).Status);
                CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(path));
            }
            finally { window.Close(); }
        }
    }
}
