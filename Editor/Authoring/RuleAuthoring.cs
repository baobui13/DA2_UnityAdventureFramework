using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class RuleAuthoring
    {
        public static ObjectBinding FindBinding(AdventureObjectIdentity identity)
        {
            if (!identity || !identity.gameObject.scene.isLoaded)
                return null;
            return identity.gameObject.scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<ObjectBinding>(true))
                .FirstOrDefault(binding => string.Equals(binding.TargetId, identity.InstanceId, StringComparison.OrdinalIgnoreCase));
        }

        public static ObjectRuleSet Create(AdventureObjectIdentity owner, string assetPath)
        {
            if (!owner || !ObjectAuthoring.IsValidId(owner.InstanceId) || EditorApplication.isPlayingOrWillChangePlaymode ||
                PrefabStageUtility.GetCurrentPrefabStage() != null || AssetDatabase.LoadMainAssetAtPath(assetPath))
                throw new InvalidOperationException("Create rules for a unique scene object and choose a new asset path.");

            var binding = FindBinding(owner);
            if (binding && binding.RuleSet)
                throw new InvalidOperationException("The object already has a ruleset.");
            if (!binding && owner.GetComponent<ObjectBinding>())
                throw new InvalidOperationException("Repair the object's existing binding before creating rules.");

            var set = ScriptableObject.CreateInstance<ObjectRuleSet>();
            using (var so = new SerializedObject(set))
            {
                so.FindProperty("ruleSetId").stringValue = NewId();
                so.FindProperty("ownerObjectId").stringValue = owner.InstanceId;
                var triggers = so.FindProperty("triggerBindings");
                triggers.arraySize = 2;
                triggers.GetArrayElementAtIndex(1).FindPropertyRelative("trigger").intValue = (int)InteractionTrigger.UseItem;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.CreateAsset(set, assetPath);

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Assign Object Rules");
            if (!binding)
                binding = Undo.AddComponent<ObjectBinding>(owner.gameObject);
            using (var so = new SerializedObject(binding))
            {
                so.FindProperty("targetId").stringValue = owner.InstanceId;
                so.FindProperty("ruleSet").objectReferenceValue = set;
                so.ApplyModifiedProperties();
            }
            Undo.CollapseUndoOperations(group);
            EditorSceneManager.MarkSceneDirty(owner.gameObject.scene);
            return set;
        }

        internal static Dictionary<string, string> PointOptions(GameConfig game, SceneId source, SceneId destination)
        {
            var options = new Dictionary<string, string>();
            if (!game || !source.IsValid || !destination.IsValid || source == destination) return options;
            var matches = game.Scenes.Where(r => r?.SceneId == destination).ToArray();
            if (matches.Length != 1) return options;
            string path = AssetDatabase.GUIDToAssetPath(matches[0].UnityGuid);
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path)) return options;
            SavedSceneScanner.Inspect(path, false, scene =>
            {
                var entries = scene.GetRootGameObjects().SelectMany(o =>
                    o.GetComponentsInChildren<AdventureSceneEntry>(true)).ToArray();
                if (entries.Length == 1 && entries[0].SceneId == destination)
                    options = SavedSceneScanner.Points(entries[0]);
            });
            return options;
        }

        internal static bool SetPoint(GameplayPort port, GameConfig game, SceneId source, string id)
        {
            if (!port.Set || EditorApplication.isPlayingOrWillChangePlaymode || !AssetDatabase.IsOpenForEdit(port.Set) ||
                port.Destination != CanvasNodeKind.Scene || id == null) return false;
            if (id.Length > 0 && (!SceneId.TryParse(port.Original, out var target) ||
                !PointOptions(game, source, target).ContainsKey(id))) return false;
            using var data = new SerializedObject(port.Set);
            var scene = port.Find(data.FindProperty("triggerBindings"));
            if (scene == null) return false;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName("Choose Destination Point");
            PointField(scene).stringValue = id;
            if (!data.ApplyModifiedProperties()) return false;
            ReferenceChangeCommand.Protect(port.Set);
            return true;
        }

        internal static SerializedProperty PointField(SerializedProperty sceneValue)
        {
            const string suffix = "scene.value";
            string path = sceneValue.propertyPath;
            return sceneValue.serializedObject.FindProperty(path[..^suffix.Length] + "destinationPointId");
        }

        public static string NewId() => Guid.NewGuid().ToString("N");

        public static void Edit(ObjectRuleSet set, string label, System.Action<SerializedProperty> edit)
        {
            if (!set || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(label);
            using var so = new SerializedObject(set);
            edit(so.FindProperty("triggerBindings"));
            if (so.ApplyModifiedProperties() && AssetDatabase.Contains(set))
                AssetDatabase.SaveAssetIfDirty(set);
        }

        internal static bool DeleteMember(SerializedProperty triggers, GameplayPort port)
        {
            if (port.Find(triggers) == null) return false;
            foreach (SerializedProperty trigger in triggers)
            foreach (SerializedProperty rule in trigger.FindPropertyRelative("rules"))
            {
                if (rule.FindPropertyRelative("ruleId").stringValue != port.RuleId) continue;
                var members = rule.FindPropertyRelative(port.IsCondition ? "conditions" : "actions");
                for (int i = 0; i < members.arraySize; i++)
                {
                    var member = members.GetArrayElementAtIndex(i);
                    if (member.FindPropertyRelative(port.IsCondition ? "conditionId" : "actionId").stringValue != port.MemberId)
                        continue;
                    members.DeleteArrayElementAtIndex(i);
                    return true;
                }
            }
            return false;
        }

        public static void AddRule(SerializedProperty rules)
        {
            var rule = Append(rules);
            rule.FindPropertyRelative("ruleId").stringValue = NewId();
            rule.FindPropertyRelative("enabled").boolValue = true;
            rule.FindPropertyRelative("conditions").ClearArray();
            rule.FindPropertyRelative("actions").ClearArray();
        }

        public static SerializedProperty Append(SerializedProperty array)
        {
            int index = array.arraySize;
            array.InsertArrayElementAtIndex(index);
            return array.GetArrayElementAtIndex(index);
        }

        public static IEnumerable<string> Warnings(ObjectRuleSet set)
        {
            foreach (var trigger in set.TriggerBindings)
            {
                bool covered = false;
                foreach (var rule in trigger.Rules)
                {
                    if (!rule.Enabled)
                        continue;
                    if (covered)
                        yield return $"{trigger.Trigger}: a previous unconditional rule prevents {rule.RuleId[..Math.Min(rule.RuleId.Length, 8)]} from running.";
                    if (rule.Actions.Count == 0)
                        yield return $"{trigger.Trigger}: enabled rule {rule.RuleId} requires an action.";
                    for (int i = 0; i < rule.Actions.Count - 1; i++)
                        if (rule.Actions[i].Kind is ActionKind.LoadScene or ActionKind.StartDialogue)
                            yield return $"{trigger.Trigger}: {rule.Actions[i].Kind} must be last.";
                    covered |= rule.Conditions.Count == 0;
                }
            }
        }
    }
}
