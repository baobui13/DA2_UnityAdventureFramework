using System;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal sealed class ReferenceMigrationTests
    {
        [Test]
        public void SceneObjectAndFlagsPreserveExplicitAndSparseValues()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            var migration = ScriptableObject.CreateInstance<ContentMigration>();
            try
            {
                game.Initialize("Versioned");
                using var data = new SerializedObject(game);
                data.FindProperty("contentVersion").intValue = 2;
                var step = RuleAuthoring.Append(data.FindProperty("migrationRefs"));
                step.FindPropertyRelative("fromVersion").intValue = 1;
                step.FindPropertyRelative("toVersion").intValue = 2;
                step.FindPropertyRelative("migration").objectReferenceValue = migration;
                data.ApplyModifiedPropertiesWithoutUndo();
                string oldId = SceneId.New().ToString(), next = SceneId.New().ToString();
                string Check(ReferenceKind kind) => SaveCompatibilityValidator.CheckRename(game,
                    new ReferenceKey(game.GameId, kind, oldId), new ReferenceKey(game.GameId, kind, next), 1, null);
                using var source = new SerializedObject(migration);
                foreach (var name in new[] { "scenes", "objects", "flags", "items" })
                {
                    var row = RuleAuthoring.Append(source.FindProperty(name));
                    row.FindPropertyRelative("fromId").stringValue = oldId;
                    row.FindPropertyRelative("toId").stringValue = next;
                }
                source.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsNull(Check(ReferenceKind.Scene));
                Assert.NotNull(Check(ReferenceKind.Flag));
                Assert.NotNull(Check(ReferenceKind.Object));
                var flag = RuleAuthoring.Append(source.FindProperty("previousFlagDefaults"));
                flag.FindPropertyRelative("id").stringValue = oldId;
                flag.FindPropertyRelative("value").boxedValue = new StateValue(false);
                var obj = RuleAuthoring.Append(source.FindProperty("previousObjectDefaults"));
                obj.FindPropertyRelative("id").stringValue = oldId;
                obj.FindPropertyRelative("state.value").stringValue = "Locked";
                source.ApplyModifiedPropertiesWithoutUndo();
                Assert.IsNull(Check(ReferenceKind.Flag));
                Assert.IsNull(Check(ReferenceKind.Object));
                var collision = RuleAuthoring.Append(source.FindProperty("items"));
                collision.FindPropertyRelative("fromId").stringValue = "collision";
                collision.FindPropertyRelative("toId").stringValue = next;
                source.ApplyModifiedPropertiesWithoutUndo();
                Assert.NotNull(Check(ReferenceKind.Item));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(migration);
                UnityEngine.Object.DestroyImmediate(game);
            }
        }

        [Test]
        public void ReleasedKeysRequireContinuousMappingsAndEveryProgressPair()
        {
            var game = ScriptableObject.CreateInstance<GameConfig>();
            var first = ScriptableObject.CreateInstance<ContentMigration>();
            var second = ScriptableObject.CreateInstance<ContentMigration>();
            try
            {
                game.Initialize("Migration");
                string Check(ReferenceKind kind, int version, string[] progress = null) =>
                    SaveCompatibilityValidator.CheckRename(game, new ReferenceKey(game.GameId, kind, "old"),
                        new ReferenceKey(game.GameId, kind, "new"), version, progress);
                Assert.IsNull(Check(ReferenceKind.AudioCue, 0));
                Assert.NotNull(Check(ReferenceKind.Item, 0));
                using var data = new SerializedObject(game);
                data.FindProperty("contentVersion").intValue = 3;
                var refs = data.FindProperty("migrationRefs");
                refs.arraySize = 2;
                for (int i = 0; i < 2; i++)
                {
                    var step = refs.GetArrayElementAtIndex(i);
                    step.FindPropertyRelative("fromVersion").intValue = i + 1;
                    step.FindPropertyRelative("toVersion").intValue = i + 2;
                    step.FindPropertyRelative("migration").objectReferenceValue = i == 0 ? first : second;
                }
                data.ApplyModifiedPropertiesWithoutUndo();
                Assert.NotNull(Check(ReferenceKind.Item, 1));
                JsonUtility.FromJsonOverwrite("{\"items\":[{\"fromId\":\"old\",\"toId\":\"mid\"}]}", first);
                JsonUtility.FromJsonOverwrite("{\"items\":[{\"fromId\":\"mid\",\"toId\":\"new\"}]}", second);
                Assert.IsNull(Check(ReferenceKind.Item, 1));
                Assert.NotNull(Check(ReferenceKind.Dialogue, 1));
                var pairs = new[] { "one", "two" };
                void Map(string progress)
                {
                    JsonUtility.FromJsonOverwrite("{\"dialogueProgress\":[{\"fromDialogueId\":\"old\",\"toDialogueId\":\"new\"," +
                        "\"fromProgressId\":\"" + progress + "\",\"toProgressId\":\"" + progress + "\"}]}", first);
                }
                Map("one");
                Assert.That(Check(ReferenceKind.Dialogue, 1, pairs), Does.Contain("two"));
                using var source = new SerializedObject(first);
                var list = source.FindProperty("dialogueProgress");
                list.arraySize = 2;
                foreach (var key in new[] { "fromProgressId", "toProgressId" })
                    list.GetArrayElementAtIndex(1).FindPropertyRelative(key).stringValue = "two";
                source.ApplyModifiedPropertiesWithoutUndo();
                string before = JsonUtility.ToJson(first);
                Assert.IsNull(Check(ReferenceKind.Dialogue, 1, pairs));
                Assert.AreEqual(before, JsonUtility.ToJson(first));
                Assert.AreEqual(3, game.ContentVersion);
                refs.arraySize = 1;
                data.ApplyModifiedPropertiesWithoutUndo();
                Assert.NotNull(Check(ReferenceKind.Item, 1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
                UnityEngine.Object.DestroyImmediate(game);
            }
        }
    }
}
