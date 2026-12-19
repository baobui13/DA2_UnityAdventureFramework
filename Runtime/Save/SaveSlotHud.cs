using System;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework
{
    internal sealed class SaveSlotHud
    {
        private readonly AdventureBootstrap bootstrap;
        private readonly SceneCoordinator scenes;
        private readonly Action loadAccepted;
        private readonly VisualElement control = new() { name = "adventure-slots" };
        private readonly Label message = new() { name = "adventure-save-message" };
        private readonly VisualElement confirmation = new() { name = "adventure-slot-confirmation" };
        private readonly Label prompt = new();
        private readonly Button confirm;
        private readonly Button refresh;
        private readonly SlotRow[] rows = new SlotRow[3];
        private Action pending;
        private long confirmationEpoch;

        internal SaveSlotHud(AdventureBootstrap bootstrap, SceneCoordinator scenes, VisualElement parent, Action loadAccepted)
        {
            this.bootstrap = bootstrap;
            this.scenes = scenes;
            this.loadAccepted = loadAccepted;
            message.style.whiteSpace = WhiteSpace.Normal;
            prompt.style.whiteSpace = WhiteSpace.Normal;
            refresh = new Button(() =>
            {
                Cancel();
                Refresh(bootstrap.Session.Read().Status, true);
            }) { text = "Refresh slots", name = "adventure-refresh-slots" };
            control.Add(refresh);
            for (int index = 0; index < rows.Length; index++)
            {
                int slot = index + 1;
                rows[index] = new SlotRow(slot, () => Save(slot), () => Load(slot));
                control.Add(rows[index].Element);
            }

            confirm = new Button(() =>
            {
                var action = pending;
                bool sameSceneEpoch = bootstrap.Session.Read().SceneEpoch == confirmationEpoch;
                Cancel();
                if (sameSceneEpoch)
                    action?.Invoke();
                else
                    Refresh(bootstrap.Session.Read().Status, true);
            }) { name = "adventure-confirm-slot" };
            confirmation.Add(prompt);
            confirmation.Add(confirm);
            confirmation.Add(new Button(() =>
            {
                Cancel();
                Refresh(bootstrap.Session.Read().Status, true);
            }) { text = "Cancel", name = "adventure-cancel-slot" });
            control.Add(message);
            control.Add(confirmation);
            parent.Add(control);
            Cancel();
        }

        internal void Refresh(SessionStatus status, bool visible)
        {
            bool available = visible && status is (SessionStatus.Menu or SessionStatus.Ready);
            control.style.display = available || visible && status == SessionStatus.Busy
                ? DisplayStyle.Flex : DisplayStyle.None;
            refresh.SetEnabled(available);
            if (!available || bootstrap.Session.Read().SceneEpoch != confirmationEpoch)
                Cancel();
            foreach (var row in rows)
            {
                var inspected = available ? bootstrap.Saves.Inspect(row.Id) : default;
                if (available)
                    row.Render(inspected, scenes);
                row.Save.SetEnabled(available && status == SessionStatus.Ready && pending == null &&
                    inspected.Status is not (SaveStatus.WrongGame or SaveStatus.UnsupportedVersion or
                        SaveStatus.Busy or SaveStatus.StorageUnavailable));
                row.Load.SetEnabled(available && pending == null &&
                    inspected.Status is (SaveStatus.Loaded or SaveStatus.RecoveryRequired));
            }
        }

        internal void Report(SaveResult result)
        {
            message.text = result.Status switch
            {
                SaveStatus.Saved => $"Saved to Slot {result.Slot.SlotId}.",
                SaveStatus.Accepted => $"Loading Slot {result.Slot.SlotId}…",
                SaveStatus.Loaded => $"Loaded Slot {result.Slot.SlotId}.",
                SaveStatus.LoadedBackup => $"Loaded backup for Slot {result.Slot.SlotId}.",
                SaveStatus.SceneLoadFailed => $"Could not load the saved scene. {result.Diagnostic}",
                SaveStatus.SlotChanged => "The slot has changed. Review it and try again.",
                _ => $"{StatusLabel(result.Status)}. {result.Diagnostic}".TrimEnd()
            };
        }

        internal void Cancel()
        {
            pending = null;
            confirmation.style.display = DisplayStyle.None;
        }

        private void Ask(string text, string verb, Action action)
        {
            prompt.text = text;
            confirm.text = verb;
            pending = action;
            confirmationEpoch = bootstrap.Session.Read().SceneEpoch;
            confirmation.style.display = DisplayStyle.Flex;
            Refresh(bootstrap.Session.Read().Status, true);
        }

        private void Save(int slot, SlotConfirmation expected = null)
        {
            var result = bootstrap.Saves.TrySave(slot, allowOverwrite: expected != null, expected: expected);
            if (result.Status == SaveStatus.OverwriteRequired)
            {
                Ask($"Overwrite Slot {slot}?", "Overwrite", () => Save(slot, result.Confirmation));
                return;
            }
            Report(result);
            Refresh(bootstrap.Session.Read().Status, true);
        }

        private void Load(int slot, SlotConfirmation expected = null)
        {
            var result = bootstrap.Saves.TryLoad(slot, useBackup: expected != null, expected: expected);
            if (result.Status == SaveStatus.RecoveryRequired)
            {
                Ask($"Load the backup for Slot {slot}?", "Load backup", () => Load(slot, result.Confirmation));
                return;
            }
            if (result.Status == SaveStatus.Accepted)
                loadAccepted();
            Report(result);
            Refresh(bootstrap.Session.Read().Status, true);
        }

        private static string StatusLabel(SaveStatus status) => status switch
        {
            SaveStatus.SlotEmpty => "Empty",
            SaveStatus.Loaded => "Valid",
            SaveStatus.RecoveryRequired => "Recoverable",
            SaveStatus.Busy => "Busy",
            SaveStatus.WriteFailed => "Save failed",
            _ => "Unavailable"
        };

        private sealed class SlotRow
        {
            private readonly Label metadata = new();
            internal VisualElement Element { get; }
            internal Button Save { get; }
            internal Button Load { get; }
            internal int Id { get; }

            internal SlotRow(int slotId, Action save, Action load)
            {
                Id = slotId;
                Element = new VisualElement { name = $"adventure-slot-{slotId}" };
                Element.style.marginTop = 5;
                metadata.name = $"adventure-slot-{slotId}-metadata";
                metadata.style.whiteSpace = WhiteSpace.Normal;
                Element.Add(metadata);
                var actions = new VisualElement();
                actions.style.flexDirection = FlexDirection.Row;
                Save = new Button(save) { text = "Save", name = $"adventure-save-{slotId}" };
                Load = new Button(load) { text = "Load", name = $"adventure-load-{slotId}" };
                actions.Add(Save);
                actions.Add(Load);
                Element.Add(actions);
            }

            internal void Render(SaveResult result, SceneCoordinator scenes)
            {
                string details = result.Slot.Metadata is SaveMetadata info
                    ? $" · {scenes.SceneLabel(info.SceneId)} · {info.SavedAtUtc:yyyy-MM-dd HH:mm:ss} UTC"
                    : string.Empty;
                metadata.text = $"Slot {Id} · {StatusLabel(result.Status)}{details}";
                if (!string.IsNullOrEmpty(result.Diagnostic) && result.Status != SaveStatus.RecoveryRequired)
                    metadata.text += $" · {result.Diagnostic}";
            }
        }
    }
}
