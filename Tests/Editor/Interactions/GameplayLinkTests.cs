using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class GameplayLinkTests
    {
        [Test]
        public void AllObjectPortsRequireCompatibleTargetsAndRejectStaleMembers()
        {
            string folder = "Assets/DA2Links_" + Guid.NewGuid().ToString("N");
            Scene scene = default;
            try
            {
                var game = KitchenGardenFixture.Create(folder, false);
                scene = EditorSceneManager.OpenScene(folder + "/Kitchen.unity", OpenSceneMode.Additive);
                var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
                var rule = set.TriggerBindings[0].Rules[0];
                var other = set.TriggerBindings[1].Rules[0];
                GameplayPort Port(string r, string member, bool condition = false) =>
                    new(set, r, member, CanvasNodeKind.Object, condition);
                var ports = new[] { Port(rule.RuleId, rule.Conditions[0].ConditionId, true),
                    Port(rule.RuleId, rule.Actions[0].ActionId), Port(other.RuleId, other.Actions.Single(a => a.Kind == ActionKind.PlayAnimation).ActionId) };
                foreach (var port in ports)
                {
                    Assert.AreEqual(CommandStatus.Cancelled, GameplayLinks.Change(port, LinkDecision.Cancel, game).Status);
                    Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(port, LinkDecision.Replace, game, "missing").Status);
                    Assert.AreEqual(CommandStatus.Success, GameplayLinks.Change(port, LinkDecision.Replace, game, set.OwnerObjectId).Status);
                    Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(port, LinkDecision.DeleteMember, game).Status);
                    var current = Port(port.RuleId, port.MemberId, port.IsCondition);
                    Assert.AreEqual(CommandStatus.Success, GameplayLinks.Change(current, LinkDecision.ThisObject, game).Status);
                    Undo.PerformUndo();
                    Assert.AreEqual(set.OwnerObjectId, Port(port.RuleId, port.MemberId, port.IsCondition).Original);
                    Undo.PerformRedo();
                    Assert.IsEmpty(Port(port.RuleId, port.MemberId, port.IsCondition).Original);
                }
                var stale = Port(ports[1].RuleId, ports[1].MemberId);
                RuleAuthoring.Edit(set, "Change kind", triggers => triggers.GetArrayElementAtIndex(0)
                    .FindPropertyRelative("rules").GetArrayElementAtIndex(0).FindPropertyRelative("actions")
                    .GetArrayElementAtIndex(0).FindPropertyRelative("kind").intValue = (int)ActionKind.PlayAnimation);
                Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(stale, LinkDecision.DeleteMember, game).Status);
            }
            finally
            {
                if (scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void TypedPortRejectsObjectAndPersistsSceneEdgeThroughReorderUndoAndReload()
        {
            string folderName = "DA2Rules_" + Guid.NewGuid().ToString("N");
            string folder = "Assets/" + folderName;
            AssetDatabase.CreateFolder("Assets", folderName);
            var workspace = ScriptableObject.CreateInstance<CanvasWorkspace>();
            var game = ScriptableObject.CreateInstance<GameConfig>();
            var previous = SceneManager.GetActiveScene();
            Scene kitchen = default;
            string scenePath = folder + "/Kitchen.unity";

            ObjectRuleSet set = null;
            try
            {
                string kitchenGuid = SceneAssetCommands.Create(folder, "Kitchen");
                string gardenGuid = SceneAssetCommands.Create(folder, "Garden");
                kitchen = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                string owner = Guid.NewGuid().ToString("N");
                var door = ObjectFactory.CreateGameObject(kitchen, HideFlags.None, "Back Door")
                    .AddComponent<AdventureObjectIdentity>();
                JsonUtility.FromJsonOverwrite("{\"instanceId\":\"" + owner + "\"}", door);
                string rulesPath = folder + "/Door Rules.asset";
                set = RuleAuthoring.Create(door, rulesPath);
                Assert.That(EditorSceneManager.SaveScene(kitchen, scenePath), Is.True);
                var gardenId = SceneId.New();
                game.AssignInitialEntry(new SceneRegistration(SceneId.New(), kitchenGuid, "Kitchen"));
                game.AddScene(new SceneRegistration(gardenId, gardenGuid, "Garden"));
                workspace.Initialize(game, folder);
                workspace.Reconcile(folder);
                var source = ObjectGraphNode.Build(workspace, kitchenGuid, new[] { door.gameObject }).Single();
                var destination = workspace.Find(gardenGuid);

                RuleAuthoring.Edit(set, "Fixture Rules", triggers =>
                {
                    var rules = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules");
                    RuleAuthoring.AddRule(rules);
                    RuleAuthoring.AddRule(rules);
                    var action = RuleAuthoring.Append(rules.GetArrayElementAtIndex(0).FindPropertyRelative("actions"));
                    action.FindPropertyRelative("actionId").stringValue = "load";
                    action.FindPropertyRelative("kind").intValue = (int)ActionKind.LoadScene;
                });

                string ruleId = set.TriggerBindings[0].Rules[0].RuleId;
                var port = new GameplayPort(set, ruleId, "load", CanvasNodeKind.Scene);
                var rejected = GameplayLinks.Connect(port, source, game);
                Assert.That(rejected.Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(rejected.Diagnostic.SubjectId, Is.EqualTo("load"));
                Assert.That(GameplayLinks.Project(new[] { source }, workspace), Is.Empty);
                Assert.That(GameplayLinks.Connect(port, destination, game).Status, Is.EqualTo(CommandStatus.Success));
                Undo.FlushUndoRecordObjects();

                var edge = GameplayLinks.Project(new[] { source }, workspace).Single().Edge;
                Assert.That(edge.Kind, Is.EqualTo(CanvasEdgeKind.Gameplay));
                Assert.That(edge.From.NodeId, Is.EqualTo(source.NodeId));
                Assert.That(edge.To.NodeId, Is.EqualTo(destination.NodeId));
                Assert.That(workspace.PresentationEdges, Is.Empty);

                RuleAuthoring.Edit(set, "Reorder Rules", triggers =>
                    triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules").MoveArrayElement(0, 1));
                Undo.FlushUndoRecordObjects();
                Assert.That(set.TriggerBindings[0].Rules[1].RuleId, Is.EqualTo(ruleId));
                Assert.That(GameplayLinks.Project(new[] { source }, workspace).Single().Edge.EdgeId, Is.EqualTo(edge.EdgeId));

                port = GameplayLinks.Project(new[] { source }, workspace).Single().Port;
                Assert.AreEqual(CommandStatus.Cancelled, GameplayLinks.Change(port, LinkDecision.Cancel, game).Status);
                Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(port, LinkDecision.ThisObject, game).Status);
                Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(port, LinkDecision.Replace, game, "").Status);
                Assert.AreEqual(CommandStatus.Success, GameplayLinks.Change(port, LinkDecision.DeleteMember, game).Status);
                Assert.IsEmpty(set.TriggerBindings[0].Rules[1].Actions);
                Assert.AreEqual(CommandStatus.Rejected, GameplayLinks.Change(port, LinkDecision.DeleteMember, game).Status);
                Undo.FlushUndoRecordObjects();
                Assert.That(GameplayLinks.Project(new[] { source }, workspace), Is.Empty);
                Undo.PerformUndo();
                Assert.That(GameplayLinks.Project(new[] { source }, workspace).Single().Edge.EdgeId, Is.EqualTo(edge.EdgeId));
                AssetDatabase.SaveAssetIfDirty(set);

                Assert.That(EditorSceneManager.CloseScene(kitchen, true), Is.True);
                AssetDatabase.ImportAsset(rulesPath, ImportAssetOptions.ForceUpdate);
                kitchen = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
                door = kitchen.GetRootGameObjects().Select(root => root.GetComponent<AdventureObjectIdentity>()).Single(item => item);
                source = ObjectGraphNode.Build(workspace, kitchenGuid, new[] { door.gameObject }).Single();
                Assert.That(source.Rules.TriggerBindings[0].Rules[1].Actions[0].Args.Scene, Is.EqualTo(gardenId));
                Assert.That(GameplayLinks.Project(new[] { source }, workspace).Single().Edge.EdgeId, Is.EqualTo(edge.EdgeId));
            }
            finally
            {
                if (set)
                    Undo.ClearUndo(set);
                if (previous.isLoaded)
                    SceneManager.SetActiveScene(previous);
                if (kitchen.isLoaded)
                    EditorSceneManager.CloseScene(kitchen, true);
                Object.DestroyImmediate(workspace);
                Object.DestroyImmediate(game);
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
