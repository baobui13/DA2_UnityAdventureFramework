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

                Assert.That(GameplayLinks.Remove(port).Status, Is.EqualTo(CommandStatus.Success));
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
