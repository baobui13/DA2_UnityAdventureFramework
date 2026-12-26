using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor
{
    internal static class ReferenceChangeCommand
    {
        // Every Canvas can receive the same Undo callback. Leave the affected assets for explicit saving.
        static readonly HashSet<Object> pending = new();

        internal static void Protect(Object asset)
        {
            pending.RemoveWhere(a => !a || !EditorUtility.IsDirty(a));
            pending.Add(asset);
        }

        internal static void SaveUnrelated(Object asset)
        {
            if (!pending.Contains(asset)) AssetDatabase.SaveAssetIfDirty(asset);
        }

        internal static CommandResult<string> Apply(ReferenceChangePlan plan, bool allowOpen,
            Action<int> checkpoint = null, Func<bool> verifyRecovery = null)
        {
            var workspace = plan.Workspace;
            var opened = new List<Scene>();
            var active = SceneManager.GetActiveScene();
            var changed = new HashSet<string>();
            var originals = new Dictionary<Object, string>();
            int group = -1;
            bool keepOpen = false;
            CommandResult<string> Error(CommandStatus status, string text) =>
                new(status, diagnostic: new AdventureDiagnostic("REFERENCE_CHANGE", AdventureSeverity.Error, text,
                    plan.Before.Game, plan.Before.Kind.ToString(), plan.Before.Id, null), changes: changed);

            if (plan.Consumed || plan.Blocker != null || !workspace || !workspace.Game || !plan.Index.Matches(workspace) ||
                plan.Revision != plan.Index.Revision || plan.Generation != plan.Index.Generation ||
                EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                return Error(CommandStatus.Rejected, plan.Blocker ?? "Preview expired. Refresh the sources.");
            plan.Consumed = true;
            if (!allowOpen && plan.OpenScenes.Length > 0) return new(CommandStatus.Cancelled);

            try
            {
                foreach (var guid in plan.OpenScenes)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (SceneManager.GetSceneByPath(path).isLoaded) continue;
                    var result = SceneAssetCommands.OpenAdditive(guid);
                    if (result.Status != CommandStatus.Success) return result;
                    opened.Add(SceneManager.GetSceneByPath(path));
                }

                var scan = ReferenceChangePlan.Scan(workspace);
                var current = ReferenceChangePlan.Prepare(workspace, scan, plan.Before, plan.After.Id,
                    plan.Unpublished, plan.Selected, plan.Version, plan.Progress);
                // The preview includes unselected uses too. A changed scope requires a fresh decision.
                if (current.Blocker != null || !scan.Find(plan.Before).SequenceEqual(plan.Index.Find(plan.Before)) ||
                    !scan.Find(plan.After).SequenceEqual(plan.Index.Find(plan.After)))
                    return Error(CommandStatus.Rejected, current.Blocker ?? "Sources changed. Preview again.");
                var owners = current.Patches.GroupBy(r => r.Location.Source).Select(g =>
                {
                    if (!GlobalObjectId.TryParse(g.Key, out var id)) throw new InvalidOperationException("Invalid source.");
                    var owner = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
                    if (!owner || ReferenceFields.Source(owner) != g.Key || owner is Component c &&
                        (EditorSceneManager.IsPreviewScene(c.gameObject.scene) || EditorUtility.IsPersistent(c)))
                        throw new InvalidOperationException("Cannot resolve " + g.First().Context.AssetPath);
                    return (owner, rows: g.ToArray());
                }).ToArray();
                ObjectGraphNode originalNode = null;
                if (plan.Rename && plan.Before.Kind == ReferenceKind.Object)
                {
                    // Resolve automatic placement while the old identity still exists. Projection must not
                    // reconcile other layouts or record Undo before this command starts its own group.
                    var definition = current.Patches.Single(r => r.Role == UsageRole.Definition);
                    var scene = SceneManager.GetSceneByPath(definition.Context.AssetPath);
                    var objects = ObjectAuthoring.ReadGameplayObjects(scene, workspace.Game);
                    originalNode = ObjectGraphNode.Build(workspace, definition.Context.SceneGuid, objects, reconcile: false)
                        .SingleOrDefault(node => node.LayoutId == definition.Raw);
                    if (originalNode == null)
                        return Error(CommandStatus.Rejected, "Cannot resolve the original object layout.");
                }
                foreach (var (owner, _) in owners) originals.Add(owner, EditorJsonUtility.ToJson(owner));
                originals.Add(workspace, EditorJsonUtility.ToJson(workspace));
                var errors = Errors(workspace.Game);
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
                Undo.SetCurrentGroupName(plan.Rename ? "Rename Adventure ID" : "Retarget Adventure References");
                int ordinal = 0;
                foreach (var (owner, rows) in owners)
                {
                    checkpoint?.Invoke(ordinal++);
                    using var data = new SerializedObject(owner);
                    var fields = rows.Select(r => Resolve(data, r)).ToArray();
                    if (fields.Select(f => f.propertyPath).Distinct().Count() != rows.Length)
                        throw new InvalidOperationException("Conflicting fields.");
                    foreach (var field in fields) field.stringValue = plan.After.Id;
                    changed.Add(rows[0].Context.AssetPath);
                    if (!data.ApplyModifiedProperties()) throw new InvalidOperationException("Could not write " + owner.name);
                    if (owner is ScriptableObject) Protect(owner);
                    if (PrefabUtility.IsPartOfPrefabInstance(owner)) PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
                }
                if (originalNode != null)
                {
                    workspace.RenameLayout(originalNode, plan.After.Id);
                    Protect(workspace);
                    changed.Add(AssetDatabase.GetAssetPath(workspace));
                }
                Undo.FlushUndoRecordObjects();
                checkpoint?.Invoke(-1);
                var after = ReferenceChangePlan.Scan(workspace);
                if (!after.Complete || plan.Rename && after.Find(plan.Before).Any(r => r.Role != UsageRole.History))
                    throw new InvalidOperationException("Incomplete update: " + after.Status);
                foreach (var row in current.Patches)
                    if (!after.Find(plan.After).Any(r => SameField(row, r) && r.Raw == plan.After.Id))
                        throw new InvalidOperationException("Failed to verify " + row.Location.Field);
                var introduced = Errors(workspace.Game).Except(errors).FirstOrDefault();
                if (introduced != null) throw new InvalidOperationException(introduced);
                Undo.CollapseUndoOperations(group);
                keepOpen = true;
                return new(CommandStatus.Success, plan.After.Id, changes: changed);
            }
            catch (Exception ex)
            {
                if (group < 0) return Error(CommandStatus.Rejected, ex.Message);
                try
                {
                    Undo.RevertAllDownToGroup(group);
                    var restored = ReferenceChangePlan.Scan(workspace);
                    if (restored.Complete && restored.Find(plan.Before).SequenceEqual(plan.Index.Find(plan.Before)) &&
                        originals.All(p => p.Key && EditorJsonUtility.ToJson(p.Key) == p.Value) &&
                        (verifyRecovery == null || verifyRecovery()))
                        return Error(CommandStatus.Failed, ex.Message + " · Changes reverted.");
                }
                catch (Exception recovery)
                {
                    changed.Add(recovery.Message);
                }
                keepOpen = true;
                return Error(CommandStatus.PartialSuccess, ex.Message + " · Check recovery: " + string.Join(", ", changed));
            }
            finally
            {
                if (group >= 0) Undo.IncrementCurrentGroup();
                plan.Index.Invalidate();
                if (active.isLoaded && SceneManager.GetActiveScene() != active) SceneManager.SetActiveScene(active);
                if (!keepOpen)
                    foreach (var scene in opened)
                        if (scene.isLoaded && !scene.isDirty) EditorSceneManager.CloseScene(scene, true);
            }
        }

        static string[] Errors(GameConfig game) => GameValidator.Validate(game).Diagnostics
            .Where(d => d.Severity == AdventureSeverity.Error).Select(d => d.Code + " " + d.Message).ToArray();

        static bool SameField(UsageRow before, UsageRow after)
        {
            var a = before.Location;
            var b = after.Location;
            // A successful edit changes a content fingerprint, but not the logical member or its owner.
            a.RowKey = b.RowKey = null;
            return a.Equals(b) && before.Role == after.Role;
        }

        static SerializedProperty Unique(SerializedProperty array, Func<SerializedProperty, bool> matches)
        {
            SerializedProperty found = null;
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                if (!matches(item)) continue;
                if (found != null) throw new InvalidOperationException("Duplicate " + array.propertyPath);
                found = item;
            }
            return found ?? throw new InvalidOperationException("Missing " + array.propertyPath);
        }

        internal static SerializedProperty Resolve(SerializedObject data, UsageRow row)
        {
            var loc = row.Location;
            SerializedProperty ById(SerializedProperty array, string name, string value) =>
                Unique(array, r => r.FindPropertyRelative(name).stringValue == value);
            SerializedProperty field;
            if (loc.Trigger.HasValue || loc.NodeId != null)
            {
                bool condition = loc.Field.StartsWith("condition.", StringComparison.Ordinal);
                SerializedProperty parent;
                if (loc.Trigger.HasValue)
                {
                    var trigger = Unique(data.FindProperty("triggerBindings"),
                        r => r.FindPropertyRelative("trigger").intValue == (int)loc.Trigger.Value);
                    parent = ById(trigger.FindPropertyRelative("rules"), "ruleId", loc.RuleId);
                }
                else
                {
                    var node = ById(data.FindProperty("nodes"), "nodeId", loc.NodeId);
                    parent = ById(node.FindPropertyRelative("choices"), "choiceId", loc.ChoiceId);
                }
                var members = parent.FindPropertyRelative(condition ? "conditions" : loc.Trigger.HasValue ? "actions" : "effects");
                var member = ById(members, condition ? "conditionId" : "actionId", loc.MemberId);
                int kind = member.FindPropertyRelative("kind").intValue;
                if ((condition ? ((ConditionKind)kind).ToString() : ((ActionKind)kind).ToString()) != loc.ExpectedKind)
                    throw new InvalidOperationException("Member kind changed.");
                field = member.FindPropertyRelative(loc.Field.Substring(loc.Field.IndexOf('.') + 1));
            }
            else if (loc.RowKey != null)
            {
                int dot = loc.Field.IndexOf('.');
                var collection = loc.Field.Substring(0, dot);
                var item = Unique(data.FindProperty(collection), p => collection == "scenes"
                    ? p.FindPropertyRelative("unityGuid").stringValue == loc.RowKey
                    : JsonUtility.ToJson(p.boxedValue) == loc.RowKey);
                field = item.FindPropertyRelative(loc.Field.Substring(dot + 1));
            }
            else field = data.FindProperty(loc.Field);
            if (field == null || !field.editable || field.stringValue != row.Raw)
                throw new InvalidOperationException("Changed or read-only " + loc.Field);
            return field;
        }
    }
}
