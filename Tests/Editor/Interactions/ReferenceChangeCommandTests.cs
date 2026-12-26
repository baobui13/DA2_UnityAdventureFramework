using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class ReferenceChangeCommandTests : ReferenceChangeFixture
    {
        [Test]
        public void RenamePreservesAutomaticallyPlacedNode()
        {
            var scene = EditorSceneManager.OpenScene(folder + "/Kitchen.unity", OpenSceneMode.Additive);
            string guid = game.Scenes[0].UnityGuid;
            var objects = ObjectAuthoring.ReadGameplayObjects(scene, game);
            var node = ObjectGraphNode.Build(workspace, guid, objects).Single(n => n.Object && n.LayoutId != door);
            Assert.IsNull(workspace.FindObjectLayout(guid, node.LayoutId));
            var key = new ReferenceKey(game.GameId, ReferenceKind.Object, node.LayoutId);
            var plan = ReferenceChangePlan.Prepare(workspace, ReferenceChangePlan.Scan(workspace), key,
                Guid.NewGuid().ToString("N"), true);
            var result = ReferenceChangeCommand.Apply(plan, true);
            Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
            var renamed = workspace.FindObjectLayout(guid, plan.After.Id);
            Assert.AreEqual(node.NodeId, renamed.NodeId);
            Assert.AreEqual(node.Layout, renamed.Layout);
            Undo.PerformUndo();
            Assert.IsNull(workspace.FindObjectLayout(guid, plan.After.Id));
        }

        [Test]
        public void RetargetRejectsUsesAddedOutsideTheSelectionAfterPreview()
        {
            var key = Key(ReferenceKind.AudioCue);
            var field = index.Find(key).Single(r => r.Role == UsageRole.Direct).Location;
            var plan = ReferenceChangePlan.Prepare(workspace, index, key, "kitchenMusic", selected: new[] { field });
            Assert.IsNull(plan.Blocker);
            var audio = game.ContentConfig.Audio;
            using var data = new SerializedObject(audio);
            data.FindProperty("profiles").GetArrayElementAtIndex(0).FindPropertyRelative("music").stringValue = key.Id;
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.AreEqual(CommandStatus.Rejected, ReferenceChangeCommand.Apply(plan, true).Status);
            Assert.IsTrue(audio.Profiles.All(profile => profile.Music == key.Id));
        }

        [Test]
        public void ReleasedItemRenameChecksMigrationAndPersistsAfterReload()
        {
            var key = Key(ReferenceKind.Item);
            var migration = UnityEngine.ScriptableObject.CreateInstance<ContentMigration>();
            UnityEngine.JsonUtility.FromJsonOverwrite("{\"items\":[{\"fromId\":\"brassKey\",\"toId\":\"item005\"}]}", migration);
            AssetDatabase.CreateAsset(migration, folder + "/Migration.asset");
            using var config = new SerializedObject(game);
            config.FindProperty("contentVersion").intValue = 2;
            var step = RuleAuthoring.Append(config.FindProperty("migrationRefs"));
            step.FindPropertyRelative("fromVersion").intValue = 1;
            step.FindPropertyRelative("toVersion").intValue = 2;
            step.FindPropertyRelative("migration").objectReferenceValue = migration;
            config.ApplyModifiedPropertiesWithoutUndo();
            var plan = ReferenceChangePlan.Prepare(workspace, ReferenceChangePlan.Scan(workspace), key, "item005", version: 1);
            Assert.IsNull(plan.Blocker);
            var result = ReferenceChangeCommand.Apply(plan, true);
            Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
            foreach (string path in result.Changes)
            {
                AssetDatabase.SaveAssetIfDirty(AssetDatabase.LoadMainAssetAtPath(path));
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            var scan = ReferenceChangePlan.Scan(workspace);
            Assert.AreEqual(UsageRole.History, scan.Find(key).Single().Role);
            Assert.AreEqual(1, scan.Find(plan.After).Count(r => r.Role == UsageRole.Definition));
            Assert.AreEqual(plan.Contexts.Length, scan.Find(plan.After).Count(r => r.Role != UsageRole.History));
        }

        [Test]
        public void SharedGameReadOnlyAndNewUseBlockChanges()
        {
            var key = Key(ReferenceKind.Item);
            ReferenceChangePlan Plan() => ReferenceChangePlan.Prepare(workspace, index, key, "other", true);
            var copy = UnityEngine.Object.Instantiate(game);
            AssetDatabase.CreateAsset(copy, folder + "/Other.asset");
            Assert.That(Plan().Blocker, Does.Contain("Other.asset"));
            AssetDatabase.DeleteAsset(folder + "/Other.asset");
            var file = new System.IO.FileInfo(AssetDatabase.GetAssetPath(game.ContentConfig.StateDefinitions));
            try
            {
                file.IsReadOnly = true;
                Assert.That(Plan().Blocker, Does.Contain("read-only"));
            }
            finally { file.IsReadOnly = false; }
            var plan = Plan();
            Assert.IsNull(plan.Blocker);
            var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BrassKey.asset");
            using var data = new SerializedObject(set);
            var actions = data.FindProperty("triggerBindings").GetArrayElementAtIndex(0).FindPropertyRelative("rules")
                .GetArrayElementAtIndex(0).FindPropertyRelative("actions");
            RuleAuthoring.Append(actions).boxedValue = new RuleAction("new", ActionKind.GiveItem, new ActionArgs(key.Id));
            data.ApplyModifiedPropertiesWithoutUndo();
            Assert.AreEqual(CommandStatus.Rejected, ReferenceChangeCommand.Apply(plan, true).Status);
            Assert.AreEqual(key.Id, set.TriggerBindings[0].Rules[0].Actions.Last().Args.Operand);
        }

        [Test]
        public void RetargetOneOfTwoUsesAndReload()
        {
            var audio = game.ContentConfig.Audio;
            using var data = new SerializedObject(audio);
            data.FindProperty("profiles").GetArrayElementAtIndex(0).FindPropertyRelative("music").stringValue = "gardenMusic";
            data.ApplyModifiedPropertiesWithoutUndo();
            var scan = ReferenceChangePlan.Scan(workspace);
            var key = Key(ReferenceKind.AudioCue);
            var rows = scan.Find(key).Where(r => r.Role == UsageRole.Direct).ToArray();
            Assert.AreEqual(2, rows.Length);
            var plan = ReferenceChangePlan.Prepare(workspace, scan, key, "kitchenMusic", selected: new[] { rows[0].Location });
            var result = ReferenceChangeCommand.Apply(plan, true);
            Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
            AssetDatabase.SaveAssetIfDirty(audio);
            AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(audio), ImportAssetOptions.ForceUpdate);
            scan = ReferenceChangePlan.Scan(workspace);
            Assert.AreEqual(1, scan.Find(key).Count(r => r.Role == UsageRole.Direct));
            Assert.AreEqual(1, scan.Find(plan.After).Count(r => r.Role == UsageRole.Direct));
            Assert.AreEqual(1, scan.Find(key).Count(r => r.Role == UsageRole.Definition));
        }

        [Test]
        public void RenameSixTypesPreservesFilesAndUndo()
        {
            var edge = workspace.ConnectPresentation(workspace.Find(game.Scenes[0].UnityGuid),
                workspace.Find(game.Scenes[1].UnityGuid));
            var bounds = workspace.ObjectLayouts.Single().Layout;
            foreach (var kind in new[] { ReferenceKind.AudioCue, ReferenceKind.Item, ReferenceKind.Flag,
                ReferenceKind.Dialogue, ReferenceKind.Scene, ReferenceKind.Object })
            {
                var before = Key(kind);
                var node = workspace.ObjectLayouts.Single().NodeId;
                var plan = ReferenceChangePlan.Prepare(workspace, ReferenceChangePlan.Scan(workspace), before,
                    Guid.NewGuid().ToString("N"), true);
                Assert.IsNull(plan.Blocker, kind + " " + plan.Blocker);
                var files = plan.Patches.Select(r => r.Context.AssetPath).Distinct().ToDictionary(p => p, File.ReadAllBytes);
                var result = ReferenceChangeCommand.Apply(plan, true);
                Assert.AreEqual(CommandStatus.Success, result.Status, kind + " " + result.Diagnostic?.Message);
                Assert.AreEqual(node, workspace.ObjectLayouts.Single().NodeId);
                Assert.AreEqual(bounds, workspace.ObjectLayouts.Single().Layout);
                Assert.AreEqual(edge.EdgeId, workspace.PresentationEdges.Single().EdgeId);
                var scan = ReferenceChangePlan.Scan(workspace);
                Assert.IsEmpty(scan.Find(before));
                Assert.IsTrue(scan.Find(plan.After).Any(r => r.Role == UsageRole.Definition));
                Undo.PerformUndo();
                Assert.IsTrue(ReferenceChangePlan.Scan(workspace).Find(before).Any(r => r.Role == UsageRole.Definition));
                Undo.PerformRedo();
                Assert.IsTrue(ReferenceChangePlan.Scan(workspace).Find(plan.After).Any(r => r.Role == UsageRole.Definition));
                Undo.PerformUndo();
                foreach (var file in files) CollectionAssert.AreEqual(file.Value, File.ReadAllBytes(file.Key));
            }
        }

        [Test]
        public void CancelAndStalePreviewNeverWrite()
        {
            var scene = ReferenceChangePlan.Prepare(workspace, index, Key(ReferenceKind.Scene), SceneId.New().ToString(), true);
            Assert.AreEqual(CommandStatus.Cancelled, ReferenceChangeCommand.Apply(scene, false).Status);
            var key = Key(ReferenceKind.Item);
            var plan = ReferenceChangePlan.Prepare(workspace, index, key, "newItem", true);
            index.Invalidate();
            Assert.AreEqual(CommandStatus.Rejected, ReferenceChangeCommand.Apply(plan, true).Status);
            Assert.IsTrue(ReferenceChangePlan.Scan(workspace).Find(key).Any());
        }

        [Test]
        public void RollbackReportsVerifiedAndUnverifiedRecovery()
        {
            foreach (bool partial in new[] { false, true })
            {
                var key = Key(ReferenceKind.Item);
                var plan = ReferenceChangePlan.Prepare(workspace, ReferenceChangePlan.Scan(workspace), key, "newItem", true);
                var result = ReferenceChangeCommand.Apply(plan, true, i =>
                {
                    if (i == (partial ? -1 : 1)) throw new InvalidOperationException("Injected");
                }, () => !partial);
                Assert.AreEqual(partial ? CommandStatus.PartialSuccess : CommandStatus.Failed, result.Status, result.Diagnostic?.Message);
                Assert.IsTrue(ReferenceChangePlan.Scan(workspace).Find(key).Any(r => r.Role == UsageRole.Definition));
                Assert.AreEqual(CommandStatus.Rejected, ReferenceChangeCommand.Apply(plan, true).Status);
            }
        }
    }
}
