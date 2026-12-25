using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    public class ContentAssignmentTests
    {
        private string folder;
        private ContentConfig content;

        [SetUp]
        public void Setup()
        {
            folder = "Assets/" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            content = ScriptableObject.CreateInstance<ContentConfig>();
            AssetDatabase.CreateAsset(content, folder + "/Content.asset");
        }

        [TearDown]
        public void Cleanup() => AssetDatabase.DeleteAsset(folder);

        [TestCase("audio")]
        [TestCase("stateDefinitions")]
        [TestCase("dialogues")]
        public void CreateUndoRedo(string field)
        {
            var inspector = UnityEditor.Editor.CreateEditor(content);
            try
            {
                Assert.IsNotNull(inspector.CreateInspectorGUI().Q<Button>("create-" + field));
                var request = new ContentAssignment(content, field);
                var result = request.Create(folder + "/New.asset");
                Assert.AreEqual(CommandStatus.Success, result.Status, result.Step);
                Assert.AreEqual(CommandStatus.Rejected, request.Create(folder + "/Double.asset").Status);
                Assert.AreEqual(result.Value, Read());
                Undo.PerformUndo();
                Assert.IsNull(Read());
                Assert.IsTrue(AssetDatabase.Contains(result.Value));
                Undo.PerformRedo();
                Assert.AreEqual(result.Value, Read());
                Assert.IsNull(AssetDatabase.LoadMainAssetAtPath(folder + "/Double.asset"));
            }
            finally { UnityEngine.Object.DestroyImmediate(inspector); }

            UnityEngine.Object Read() => field switch
            {
                "audio" => content.Audio,
                "stateDefinitions" => content.StateDefinitions,
                _ => content.Dialogues.Count == 0 ? null : content.Dialogues[0]
            };
        }

        [Test]
        public void DialogueSlotAndStaleOrder()
        {
            DialogueDefinition Add(string name) =>
                (DialogueDefinition)new ContentAssignment(content, "dialogues").Create(folder + "/" + name + ".asset").Value;
            var first = Add("First");
            var last = Add("Last");
            Assert.AreEqual("Hello!", first.Nodes[0].Text);
            Assert.AreEqual("End", first.Nodes[0].Next);
            var data = new SerializedObject(content);
            var list = data.FindProperty("dialogues");
            list.InsertArrayElementAtIndex(1);
            list.GetArrayElementAtIndex(1).objectReferenceValue = null;
            data.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(content);
            var stale = new ContentAssignment(content, "dialogues", 1);
            list.MoveArrayElement(0, 2);
            list.MoveArrayElement(0, 1);
            data.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(content);
            Assert.AreEqual(CommandStatus.Rejected, stale.Create(folder + "/Old.asset").Status);
            var duplicate = ScriptableObject.CreateInstance<DialogueDefinition>();
            EditorUtility.CopySerialized(first, duplicate);
            AssetDatabase.CreateAsset(duplicate, folder + "/Duplicate.asset");
            Assert.AreEqual(CommandStatus.Rejected, new ContentAssignment(content, "dialogues", 1).Assign(duplicate).Status);
            var middle = new ContentAssignment(content, "dialogues", 1).Create(folder + "/Middle.asset");
            CollectionAssert.AreEqual(new[] { last, middle.Value, first }, content.Dialogues);
            Undo.PerformUndo();
            CollectionAssert.AreEqual(new DialogueDefinition[] { last, null, first }, content.Dialogues);
            Undo.PerformRedo();
            Assert.AreEqual(middle.Value, content.Dialogues[1]);
            Assert.AreEqual(CommandStatus.Rejected, new ContentAssignment(content, "dialogues").Assign(first).Status);
            AssetDatabase.DeleteAsset(folder + "/Middle.asset");
            Assert.AreEqual(CommandStatus.Rejected,
                new ContentAssignment(content, "dialogues", 1).Create(folder + "/Replacement.asset").Status);
        }

        [Test]
        public void SharedContentRequiresConsentAndCurrentGame()
        {
            for (int i = 0; i < 2; i++)
            {
                var game = ScriptableObject.CreateInstance<GameConfig>();
                game.AssignContent(content);
                AssetDatabase.CreateAsset(game, folder + "/" + i + ".asset");
            }
            var path = folder + "/Shared.asset";
            var staleOwners = new ContentAssignment(content, "audio", initialOwners: new[] { folder + "/0.asset" });
            Assert.AreEqual(CommandStatus.Rejected, staleOwners.Create(path).Status);
            Assert.IsFalse(System.IO.File.Exists(path));
            Assert.AreEqual(CommandStatus.Cancelled, new ContentAssignment(content, "audio").Create(path).Status);
            bool selected = true;
            var stale = new ContentAssignment(content, "audio", current: () => selected, confirm: games =>
            {
                selected = false;
                return true;
            });
            Assert.AreEqual(CommandStatus.Rejected, stale.Create(path).Status);
            Assert.IsFalse(System.IO.File.Exists(path));
            var accepted = new ContentAssignment(content, "audio", confirm: games => games.Length == 2);
            Assert.AreEqual(CommandStatus.Success, accepted.Create(path).Status);
            Assert.IsFalse(new ContentAssignment(content, "audio").CanRemove());
            Assert.IsTrue(new ContentAssignment(content, "audio", confirm: games => games.Length == 2).CanRemove());
        }

        [Test]
        public void SetupAndGenerate()
        {
            var game = GameSetup.CreateBlank(folder, "Blank", Setup2DMode.Minimal, SetupUIMode.SelfManaged).Value;
            content = game.ContentConfig;
            var window = ScriptableObject.CreateInstance<GameSetupWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Query<UnityEditor.UIElements.ObjectField>().ToList()
                    .Find(f => f.objectType == typeof(GameConfig)).value = game;
                var library = ScriptableObject.CreateInstance<AudioLibrary>();
                AssetDatabase.CreateAsset(library, folder + "/Existing.asset");
                var inspector = UnityEditor.Editor.CreateEditor(content);
                try
                {
                    var panel = inspector.CreateInspectorGUI();
                    window.rootVisualElement.Add(panel);
                    panel.Q("audio--1").Q<UnityEditor.UIElements.ObjectField>().value = library;
                    Assert.AreEqual(library, content.Audio);
                    Undo.PerformUndo();
                    Assert.IsNull(content.Audio);
                    Assert.IsNotNull(panel.Q<Button>("create-audio"));
                    Undo.PerformRedo();
                    Assert.AreEqual(library, window.rootVisualElement.Q<ScrollView>().contentContainer
                        .Q("audio--1").Q<UnityEditor.UIElements.ObjectField>().value);
                    panel.RemoveFromHierarchy();
                    AssetDatabase.SaveAssetIfDirty(content);
                }
                finally { UnityEngine.Object.DestroyImmediate(inspector); }
                foreach (var field in new[] { "stateDefinitions", "dialogues" })
                {
                    Assert.IsNotNull(window.rootVisualElement.Q<Button>("create-" + field));
                    var result = new ContentAssignment(content, field).Create(folder + "/" + field + ".asset");
                    Assert.AreEqual(CommandStatus.Success, result.Status, result.Step);
                }
                Assert.IsFalse(GameCatalogCompiler.Generate(game).HasErrors);
            }
            finally { window.Close(); }
        }

        [Test]
        public void CancelConflictAndRecover()
        {
            var request = new ContentAssignment(content, "audio");
            Assert.AreEqual(CommandStatus.Cancelled, request.Create("").Status);
            Assert.AreEqual(CommandStatus.Rejected, request.Create(folder + "/Content.asset").Status);
            var partial = new ContentAssignment(content, "audio").Create(folder + "/Library.asset", () => throw new Exception("Injected"));
            Assert.AreEqual(CommandStatus.PartialSuccess, partial.Status);
            Assert.IsNull(content.Audio);
            Assert.AreEqual(CommandStatus.Success, new ContentAssignment(content, "audio").Assign(partial.Value).Status);
        }
    }
}
