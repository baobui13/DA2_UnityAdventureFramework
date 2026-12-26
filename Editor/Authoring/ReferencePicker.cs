using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    internal static class ReferencePicker
    {
        internal static bool Supported(UsageRow row) => row.Role == UsageRole.Direct &&
            row.Key.Kind is not (ReferenceKind.Object or ReferenceKind.Scene) &&
            (row.Location.ChoiceId == null || row.Key.Kind is ReferenceKind.Item or ReferenceKind.Flag);

        internal static string[] Options(UsageRow row, ContentConfig content, UsageIndex index)
        {
            if (!Supported(row) || !content) return Array.Empty<string>();
            var fields = new ReferenceFields(row.Key.Game);
            IEnumerable<UsageRow> rows = fields.Rows;
            switch (row.Key.Kind)
            {
                case ReferenceKind.AnimationCue:
                    if (index == null || !index.Complete) return Array.Empty<string>();
                    var scenes = index.Rows.Where(r => r.Location.Equals(row.Location))
                        .Select(r => r.Context.SceneGuid).Distinct().ToArray();
                    if (scenes.Length != 1) return Array.Empty<string>();
                    rows = index.Rows.Where(r => r.Context.SceneGuid == scenes[0]);
                    break;
                case ReferenceKind.Dialogue:
                    // Match DialogueSession: a broken graph or duplicate ID cannot be opened.
                    return DialogueGraph.Index(content.Dialogues).Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();
                case ReferenceKind.AudioCue:
                    if (content.Audio) fields.Read(content.Audio);
                    break;
                default:
                    if (content.StateDefinitions) fields.Read(content.StateDefinitions);
                    break;
            }
            return rows.Where(r => r.Role == UsageRole.Definition && r.Key.Kind == row.Key.Kind &&
                    r.Key.Scope == row.Key.Scope && r.Error == null)
                .GroupBy(r => r.Key.Id).Where(g => g.Count() == 1 &&
                    ReferenceChangePlan.Compatibility(row, content, index, row.Key, g.First().Key) == null)
                .Select(g => g.Key).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        }

        static UsageRow Current(ScriptableObject source, FieldLocator locator)
        {
            var fields = new ReferenceFields(default);
            fields.Read(source, new UsageContext { OwnerId = (source as ObjectRuleSet)?.OwnerObjectId });
            return fields.Rows.Single(r => r.Location.Equals(locator));
        }

        internal static bool Apply(ScriptableObject source, UsageRow row, ContentConfig content,
            UsageIndex index, string id)
        {
            if (!source || id == null || EditorApplication.isPlayingOrWillChangePlaymode) return false;
            var current = Current(source, row.Location);
            if (current.Context.MemberSnapshot != row.Context.MemberSnapshot ||
                !Options(current, content, index).Contains(id)) return false;
            using var data = new SerializedObject(source);
            ReferenceChangeCommand.Resolve(data, current).stringValue = id;
            return data.ApplyModifiedProperties();
        }

        internal static void Add(VisualElement host, ScriptableObject source, UsageRow row,
            Func<ContentConfig> content, UsageIndex index, Action refresh, Action scan = null,
            Action<UsageRow> relations = null)
        {
            if (!Supported(row)) return;
            var status = new Label { style = { whiteSpace = WhiteSpace.Normal } };
            var choices = new VisualElement();
            void Guard(Action action)
            {
                try { status.text = ""; action(); }
                catch (InvalidOperationException e) { status.text = e.Message + " Refresh and retry."; }
            }
            host.Add(new Button(() => Guard(() =>
            {
                choices.Clear();
                var current = Current(source, row.Location);
                if (row.Key.Kind == ReferenceKind.AnimationCue && index?.Complete != true)
                {
                    if (index?.Running != true) scan?.Invoke();
                    status.text = "Scan required. Retry when Find Usages is complete.";
                    return;
                }
                var config = content();
                var options = Options(current, config, index);
                if (options.Length == 0) { status.text = "No compatible IDs in this content."; return; }
                choices.Add(new Button(choices.Clear) { name = "cancel-picker", text = "Cancel" });
                var list = new ScrollView { style = { maxHeight = 170 } };
                choices.Add(list);
                foreach (var id in options)
                    list.Add(new Button(() => Guard(() =>
                    {
                        choices.Clear();
                        if (config == content() && Apply(source, current, config, index, id)) refresh();
                        else status.text = "Unchanged. Check the source and try again.";
                    })) { name = "pick-option", text = id, tooltip = id });
            })) { name = "pick-reference", text = "Pick " + row.Key.Kind, userData = row.Location });
            host.Add(choices);
            if (relations != null)
                host.Add(new Button(() => Guard(() => relations(Current(source, row.Location))))
                    { text = "Relations", name = "reference-relations" });
            host.Add(status);
        }
    }
}
