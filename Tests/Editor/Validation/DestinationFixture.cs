using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class DestinationFixture : IPrebuildSetup, IPostBuildCleanup
    {
        const string Key = "DA2.DestinationFixture";

        public void Setup()
        {
            string folder = "Assets/DA2Points_" + Guid.NewGuid().ToString("N");
            SessionState.SetString(Key, folder);
            var game = KitchenGardenFixture.Create(folder, sceneManagement: true);
            var scene = EditorSceneManager.OpenScene(folder + "/Garden.unity", OpenSceneMode.Additive);
            try
            {
                var entry = scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
                Transform Child(string name, Vector3 position, float angle)
                {
                    var child = ObjectFactory.CreateGameObject(scene, HideFlags.None, name).transform;
                    child.SetParent(entry.GameplayRoot.transform);
                    child.SetPositionAndRotation(position, Quaternion.Euler(0, 0, angle));
                    return child;
                }
                using var data = new SerializedObject(entry);
                data.FindProperty("playerRoot").objectReferenceValue = Child("Player", Vector3.zero, 0);
                foreach (int side in new[] { -1, 1 })
                {
                    string label = side < 0 ? "West" : "East";
                    var point = SceneEntryInspector.AddPoint(data.FindProperty("points"));
                    point.FindPropertyRelative("label").stringValue = label;
                    point.FindPropertyRelative("cameraAnchor").objectReferenceValue =
                        Child(label, new Vector3(3 * side, 2, -9), side * 15);
                    point.FindPropertyRelative("spawnAnchor").objectReferenceValue =
                        Child(label + " Spawn", new Vector3(side, 0, 0), side * 90);
                    var set = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + (side < 0 ? "/BackDoor.asset" : "/DoorEast.asset"));
                    RuleAuthoring.Edit(set, "Assign point", triggers =>
                    {
                        var rule = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules").GetArrayElementAtIndex(0);
                        rule.FindPropertyRelative("enabled").boolValue = true;
                        rule.FindPropertyRelative("conditions").arraySize = 0;
                        var actions = rule.FindPropertyRelative("actions");
                        actions.GetArrayElementAtIndex(actions.arraySize - 1).FindPropertyRelative("args.destinationPointId")
                            .stringValue = point.FindPropertyRelative("id").stringValue;
                    });
                }
                data.ApplyModifiedPropertiesWithoutUndo();
                EditorSceneManager.MarkSceneDirty(scene);
                Assert.IsTrue(EditorSceneManager.SaveScene(scene));
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
            var report = GameCatalogCompiler.Generate(game);
            Assert.IsFalse(report.HasErrors, string.Join("\n", report.Diagnostics.Select(d => d.Message)));
        }

        public void Cleanup()
        {
            string folder = SessionState.GetString(Key, "");
            if (folder.StartsWith("Assets/DA2Points_", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder))
                AssetDatabase.DeleteAsset(folder);
            SessionState.EraseString(Key);
        }
    }
}
