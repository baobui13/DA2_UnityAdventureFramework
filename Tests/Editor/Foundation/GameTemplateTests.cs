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
    public sealed class GameTemplateTests
    {
        private string parent;

        [SetUp]
        public void Setup()
        {
            string name = "Templates_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", name);
            parent = "Assets/" + name;
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(parent);

        [Test]
        public void PreviewRestoresBlankAndCancelWritesNothing()
        {
            var window = ScriptableObject.CreateInstance<GameSetupWindow>();
            try
            {
                window.ShowUtility();
                var root = window.rootVisualElement;
                var template = root.Query<DropdownField>().ToList().Single(f => f.label == "Template");
                var menu = root.Query<DropdownField>().ToList().Single(f => f.label == "UI Mode");
                var devices = root.Query<Toggle>().ToList().Single(f => f.label.StartsWith("Add 2D"));
                menu.index = 1;
                devices.value = false;
                foreach (int index in new[] { 1, 2 })
                {
                    template.index = index;
                    Assert.False(menu.enabledSelf || devices.enabledSelf);
                    Assert.True(devices.value);
                    Assert.AreEqual(0, menu.index);
                    foreach (string file in GameTemplates.Files((GameTemplate)index, true))
                        Assert.True(root.Query<HelpBox>().ToList().Any(box => box.text.Contains(file)), file);
                }
                template.index = 0;
                Assert.True(menu.enabledSelf && devices.enabledSelf);
                Assert.False(devices.value);
                Assert.AreEqual(1, menu.index);
                Assert.AreEqual(CommandStatus.Cancelled, GameSetup.CreateChecked(parent, "Cancelled", false).Status);
                Assert.IsEmpty(Directory.GetFileSystemEntries(parent));
            }
            finally { window.Close(); }
        }

        [TestCase(0, 0)]
        [TestCase(1, 2)]
        [TestCase(2, 1)]
        public void IndependentCopies(int choice, int count)
        {
            var template = (GameTemplate)choice;
            var a = GameTemplates.Create(parent, "A", template);
            var b = GameTemplates.Create(parent, "B", template);
            GameConfig First() => AssetDatabase.LoadAssetAtPath<GameConfig>(parent + "/A/GameConfig.asset");
            GameConfig Second() => AssetDatabase.LoadAssetAtPath<GameConfig>(parent + "/B/GameConfig.asset");
            var identities = new System.Collections.Generic.HashSet<string>();
            foreach (var result in new[] { a, b })
            {
                Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
                var game = result == a ? First() : Second();
                Assert.True(identities.Add(game.GameId.ToString()));
                Assert.True(identities.Add(game.EntrySceneId.ToString()));
                TestContext.WriteLine($"{game.name} Game={game.GameId} Entry={game.EntrySceneId}");
                if (template == GameTemplate.NpcDialogue)
                {
                    var dialogue = game.ContentConfig.Dialogues.Single();
                    Assert.True(identities.Add(dialogue.DialogueId));
                    Assert.True(identities.Add(dialogue.EntryNodeId));
                    TestContext.WriteLine($"Dialogue={dialogue.DialogueId} EntryNode={dialogue.EntryNodeId}");
                }
                string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(game));
                foreach (string path in GameTemplates.Files(template, true))
                    CollectionAssert.Contains(result.Changes, folder + "/" + path);
                var scene = EditorSceneManager.OpenScene(folder + "/Scenes/Entry.unity", OpenSceneMode.Additive);
                try
                {
                    var objects = ObjectAuthoring.List(scene);
                    Assert.AreEqual(count, objects.Count);
                    foreach (var obj in objects)
                    {
                        var rules = RuleAuthoring.FindBinding(obj).RuleSet;
                        Assert.AreEqual(obj.InstanceId, rules.OwnerObjectId);
                        Assert.True(identities.Add(obj.InstanceId));
                        Assert.True(identities.Add(rules.RuleSetId));
                        Assert.False(obj.gameObject.activeInHierarchy);
                        Assert.IsNotNull(obj.GetComponent<BoxCollider2D>());
                        Assert.IsNotNull(obj.GetComponent<SpriteRenderer>().sprite);
                        StringAssert.StartsWith(folder + "/", AssetDatabase.GetAssetPath(rules));
                        TestContext.WriteLine($"{folder} {game.GameId} {game.EntrySceneId} {obj.name} {obj.InstanceId} {rules.RuleSetId}");
                    }
                }
                finally { EditorSceneManager.CloseScene(scene, true); }
                var report = GameCatalogCompiler.Generate(game);
                Assert.False(report.HasErrors, string.Join("\n", report.Diagnostics.Select(d => d.Message)));
            }
            Assert.AreNotEqual(First().GameId, Second().GameId);
            Assert.AreNotEqual(First().EntrySceneId, Second().EntrySceneId);
            foreach (string file in GameTemplates.Files(template, true))
            {
                string first = parent + "/A/" + file;
                string second = parent + "/B/" + file;
                Assert.AreNotEqual(AssetDatabase.AssetPathToGUID(first), AssetDatabase.AssetPathToGUID(second));
                TestContext.WriteLine($"{file} {AssetDatabase.AssetPathToGUID(first)} {AssetDatabase.AssetPathToGUID(second)}");
                Assert.False(AssetDatabase.GetDependencies(first).Any(path => path.StartsWith(parent + "/B/")));
                Assert.False(AssetDatabase.GetDependencies(second).Any(path => path.StartsWith(parent + "/A/")));
            }
            string editable = GameTemplates.Files(template, true).Last();
            if (template == GameTemplate.Blank)
                editable = "ContentConfig.asset";
            string secondPath = parent + "/B/" + editable;
            var bytes = File.ReadAllBytes(secondPath);
            var source = AssetDatabase.LoadMainAssetAtPath(parent + "/A/" + editable);
            AssetDatabase.SetLabels(source, new[] { "edited" });
            Assert.IsEmpty(AssetDatabase.GetLabels(AssetDatabase.LoadMainAssetAtPath(secondPath)));
            if (template != GameTemplate.Blank)
            {
                using var data = new SerializedObject(source);
                data.FindProperty("triggerBindings").GetArrayElementAtIndex(0).FindPropertyRelative("fallback").stringValue = "Edited";
                Assert.True(data.ApplyModifiedPropertiesWithoutUndo());
                AssetDatabase.SaveAssetIfDirty(source);
            }
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(secondPath));
        }

        [Test]
        public void InterruptedRulesAreNeverReplayed()
        {
            var result = GameSetup.CreateChecked(parent, "Partial", true,
                devices: Setup2DMode.Minimal, ui: SetupUIMode.Default, template: GameTemplate.PuzzleRoom,
                beforeWrite: step => { if (step.Contains("DoorRules")) throw new IOException("Injected"); });
            Assert.AreEqual(CommandStatus.PartialSuccess, result.Status);
            StringAssert.Contains("DoorRules.asset", result.Step);
            TestContext.WriteLine(result.Step + "\n" + string.Join("\n", result.Changes));
            CollectionAssert.Contains(result.Changes, parent + "/Partial/SwitchRules.asset");
            Assert.AreEqual(CommandStatus.Success, GameSetup.Repair(result.Value).Status);
            Assert.False(File.Exists(parent + "/Partial/DoorRules.asset"));
        }
    }
}
