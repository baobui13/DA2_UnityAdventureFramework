using System;
using System.IO;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    [CustomEditor(typeof(ContentConfig))]
    internal sealed class ContentConfigInspector : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI() => Fields((ContentConfig)target, () => target);

        internal static VisualElement Fields(ContentConfig content, Func<bool> current, string[] initialOwners = null)
        {
            var root = new VisualElement();
            var rows = new VisualElement();
            var message = new Label();
            message.style.whiteSpace = WhiteSpace.Normal;
            root.Add(new Label("Content"));
            root.Add(new Button(() =>
            {
                if (!content || !current()) return;
                AssetDatabase.SaveAssetIfDirty(content);
                Refresh();
            }) { text = "Save Content" });
            root.Add(rows);
            root.Add(message);
            void Refresh()
            {
                rows.Clear();
                if (!content || !current()) return;
                var data = new SerializedObject(content);
                bool Confirm(string[] games) => EditorUtility.DisplayDialog("Shared ContentConfig",
                    string.Join("\n", games), "Assign", "Cancel");
                var snapshot = new ContentAssignment(content, "audio", current: current, confirm: Confirm,
                    initialOwners: initialOwners);
                initialOwners = null;
                Row("stateDefinitions", typeof(StateDefinitionsAsset), "StateDefinitions");
                Row("audio", typeof(AudioLibrary), "AudioLibrary");
                for (int i = 0; i < content.Dialogues.Count; i++)
                    Row("dialogues", typeof(DialogueDefinition), "Dialogue", i);
                Row("dialogues", typeof(DialogueDefinition), "Dialogue");

                void Row(string field, Type type, string title, int index = -1)
                {
                    var property = data.FindProperty(field);
                    bool append = field == "dialogues" && index < 0;
                    if (index >= 0) property = property.GetArrayElementAtIndex(index);
                    var existing = append ? null : property.objectReferenceValue;
                    var row = new VisualElement { name = field + "-" + index };
                    rows.Add(row);
                    var picker = new ObjectField(append ? "Add Dialogue" : index >= 0 ? $"Dialogue {index}" : title)
                        { objectType = type, allowSceneObjects = false, value = existing };
                    row.Add(picker);
                    var request = snapshot.ForSlot(field, index);
                    void Show(CommandResult<UnityEngine.Object> result)
                    {
                        message.text = result.Status == CommandStatus.Success
                            ? "Check Setup → Open Validate Game" : result.Status + " " + result.Step;
                        if (result.Value) EditorGUIUtility.PingObject(result.Value);
                        Refresh();
                    }
                    bool missing = !existing && !append && property.objectReferenceInstanceIDValue != 0;
                    if (existing || missing)
                    {
                        if (existing)
                            row.Add(new Button(() => AssetDatabase.OpenAsset(existing)) { text = "Open" });
                        else row.Add(new Label("Missing · Clear before assigning"));
                        picker.SetEnabled(false);
                    }
                    else
                    {
                        picker.RegisterValueChangedCallback(e => Show(request.Assign(e.newValue)));
                        row.Add(new Button(() =>
                        {
                            string folder = Path.GetDirectoryName(AssetDatabase.GetAssetPath(content));
                            Show(request.Create(EditorUtility.SaveFilePanelInProject("Create & Assign", title,
                                "asset", "Choose a new asset.", folder)));
                        }) { name = "create-" + field, text = append ? "Add Dialogue" : "Create & Assign" });
                    }
                    if (!append && (existing || missing || index >= 0))
                        row.Add(new Button(() =>
                        {
                            if (!ConfirmClear()) return;
                            if (!request.CanRemove())
                            {
                                message.text = "Removal cancelled. Check shared games and save pending changes.";
                                Refresh();
                                return;
                            }
                            data.Update();
                            if (index >= 0) data.FindProperty(field).DeleteArrayElementAtIndex(index);
                            else data.FindProperty(field).objectReferenceValue = null;
                            data.ApplyModifiedProperties();
                            AssetDatabase.SaveAssetIfDirty(content);
                            Refresh();
                        }) { text = index >= 0 ? "Remove" : "Clear" });

                    bool ConfirmClear() => EditorUtility.DisplayDialog("Remove reference", "Update " +
                        AssetDatabase.GetAssetPath(content) + "?", "Remove", "Cancel");
                }
            }
            Refresh();
            root.TrackSerializedObjectValue(new SerializedObject(content), _ => Refresh());
            root.RegisterCallback<AttachToPanelEvent>(_ => Undo.undoRedoPerformed += Refresh);
            root.RegisterCallback<DetachFromPanelEvent>(_ => Undo.undoRedoPerformed -= Refresh);
            return root;
        }
    }
}
