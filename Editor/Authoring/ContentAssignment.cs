using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Editor
{
    internal sealed class ContentAssignment
    {
        private readonly ContentConfig content;
        private readonly string path;
        private readonly string guid;
        private readonly string snapshot;
        private readonly string field;
        private readonly int index;
        private readonly string[] owners;
        private readonly Func<bool> current;
        private readonly Func<string[], bool> confirm;
        private bool used;

        internal ContentAssignment(ContentConfig content, string field, int index = -1,
            Func<bool> current = null, Func<string[], bool> confirm = null, string[] initialOwners = null)
        {
            this.content = content;
            this.field = field;
            this.index = index;
            this.current = current;
            this.confirm = confirm;
            path = AssetDatabase.GetAssetPath(content);
            guid = AssetDatabase.AssetPathToGUID(path);
            snapshot = EditorJsonUtility.ToJson(content);
            // Setup already discovered owners for the list. Valid still rechecks them before every write.
            owners = initialOwners ?? Owners();
        }

        private ContentAssignment(ContentAssignment source, string field, int index)
        {
            content = source.content;
            path = source.path;
            guid = source.guid;
            snapshot = source.snapshot;
            owners = source.owners;
            current = source.current;
            confirm = source.confirm;
            this.field = field;
            this.index = index;
        }

        internal ContentAssignment ForSlot(string name, int position) => new(this, name, position);

        private string[] Owners() => AssetDatabase.FindAssets("t:GameConfig", new[] { "Assets" })
            .Select(AssetDatabase.GUIDToAssetPath)
            .Where(p => AssetDatabase.LoadAssetAtPath<GameConfig>(p)?.ContentConfig == content)
            .OrderBy(p => p, StringComparer.Ordinal).ToArray();

        private Type AssetType => field switch
        {
            "audio" => typeof(AudioLibrary),
            "stateDefinitions" => typeof(StateDefinitionsAsset),
            "dialogues" => typeof(DialogueDefinition),
            _ => null
        };

        internal bool IsCurrent() => content && current?.Invoke() != false && snapshot == EditorJsonUtility.ToJson(content);

        internal bool CanRemove() => Valid(false) && (owners.Length <= 1 || confirm?.Invoke(owners) == true) && Valid(false);

        private bool Valid(bool requireEmpty = true)
        {
            if (!content || AssetType == null || GameSetup.CheckEditMode(null, path) != null ||
                AssetDatabase.GUIDToAssetPath(guid) != path || AssetDatabase.LoadAssetAtPath<ContentConfig>(path) != content ||
                !GameSetup.CanSave(content) || !IsCurrent() || !owners.SequenceEqual(Owners()))
                return false;
            var property = new SerializedObject(content).FindProperty(field);
            if (field == "dialogues")
            {
                if (index == -1) return requireEmpty;
                if (index < 0 || index >= property.arraySize) return false;
                property = property.GetArrayElementAtIndex(index);
            }
            return !requireEmpty || property.objectReferenceValue == null && property.objectReferenceInstanceIDValue == 0;
        }

        internal CommandResult<Object> Create(string destination, Action afterCreate = null) =>
            Execute(destination, null, afterCreate);

        internal CommandResult<Object> Assign(Object existing) => Execute(null, existing, null);

        private CommandResult<Object> Execute(string destination, Object asset, Action afterCreate)
        {
            var changes = new List<string>();
            string locator = field == "dialogues" ? $"dialogues[{(index < 0 ? content.Dialogues.Count : index)}]" : field;
            CommandResult<Object> Reject(string reason) => new(CommandStatus.Rejected, step: reason);
            try
            {
                if (destination == "") return new(CommandStatus.Cancelled);
                if (used || !Valid()) return Reject("Use Save Content and retry. Relink or clear Missing references first.");
                used = true;
                if (destination != null)
                {
                    string folder = Path.GetDirectoryName(destination);
                    if (string.IsNullOrEmpty(folder) || !destination.EndsWith(".asset", StringComparison.Ordinal) ||
                        string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(destination)) ||
                        destination.IndexOfAny("<>:\\|?*\"".ToCharArray()) >= 0 ||
                        !GameSetup.IsWritableFolder(folder) || !GameSetup.IsRuntimeFolder(folder))
                        return Reject("Choose a writable runtime folder under Assets and a new .asset name.");
                    GameSetup.EnsureAvailable(destination);
                    asset = ScriptableObject.CreateInstance(AssetType);
                    if (asset is DialogueDefinition dialogue)
                        dialogue.Configure(Guid.NewGuid().ToString("N"), "start",
                            new DialogueNode("start", "", "Hello!", DialogueDefinition.End, true));
                }
                else if (!asset || !AssetType.IsInstanceOfType(asset) || !AssetDatabase.Contains(asset) ||
                    EditorUtility.IsDirty(asset) || !AssetDatabase.GetAssetPath(asset).StartsWith("Assets/", StringComparison.Ordinal) ||
                    !GameSetup.IsRuntimeFolder(AssetDatabase.GetAssetPath(asset)))
                    return Reject("Choose a saved asset of the expected type.");

                if (asset is DialogueDefinition definition)
                {
                    _ = new DialogueGraph(definition);
                    var ids = new HashSet<string>(StringComparer.Ordinal) { definition.DialogueId };
                    foreach (var other in content.Dialogues)
                        if (other && !ids.Add(other.DialogueId)) return Reject("Duplicate dialogue ID.");
                }
                if (owners.Length > 1 && confirm?.Invoke(owners) != true)
                    return new(CommandStatus.Cancelled);
                if (!Valid()) return Reject("Content changed. Refresh and retry.");
                if (destination == null && (!asset || !AssetDatabase.Contains(asset) || EditorUtility.IsDirty(asset)))
                    return Reject("The selected asset changed. Refresh and retry.");
                if (destination != null)
                {
                    GameSetup.CreateAsset(asset, destination, changes);
                    afterCreate?.Invoke();
                    if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(destination)) ||
                        AssetDatabase.LoadMainAssetAtPath(destination) != asset || !Valid())
                        throw new InvalidOperationException("Check import and refresh Content.");
                }
                Undo.IncrementCurrentGroup();
                var data = new SerializedObject(content);
                var slot = data.FindProperty(field);
                if (field == "dialogues")
                {
                    int position = index;
                    if (position < 0)
                    {
                        position = slot.arraySize;
                        slot.arraySize++;
                    }
                    slot = slot.GetArrayElementAtIndex(position);
                }
                slot.objectReferenceValue = asset;
                data.ApplyModifiedProperties();
                Undo.SetCurrentGroupName("Assign " + field);
                Undo.IncrementCurrentGroup();
                AssetDatabase.SaveAssetIfDirty(content);
                data.Update();
                if (EditorUtility.IsDirty(content) || data.FindProperty(slot.propertyPath).objectReferenceValue != asset)
                    throw new InvalidOperationException("Check the saved reference.");
                changes.Add(path + " · " + locator);
                return new(CommandStatus.Success, asset, changes: changes);
            }
            catch (Exception error)
            {
                if (changes.Count == 0) return Reject(error.Message);
                return new(CommandStatus.PartialSuccess, asset, step:
                    $"{error.Message} Assign Existing {destination} to {path} · {locator}", changes: changes);
            }
            finally
            {
                if (destination != null && asset && !AssetDatabase.Contains(asset))
                    Object.DestroyImmediate(asset);
            }
        }
    }
}
