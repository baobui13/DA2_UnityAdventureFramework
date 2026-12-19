using System;

namespace DA2.AdventureFramework
{
    internal sealed class AdventureSaveSession
    {
        private readonly AdventureSessionState state;
        private readonly SceneCoordinator scenes;
        private readonly Action<SaveResult> loadFinished;

        internal SaveStorage Storage { get; set; }

        internal AdventureSaveSession(AdventureSessionState state, SceneCoordinator scenes, SaveStorage storage,
            Action<SaveResult> loadFinished)
        {
            this.state = state;
            this.scenes = scenes;
            this.loadFinished = loadFinished;
            Storage = storage;
        }

        internal SaveResult Inspect(int slotId)
        {
            var read = Storage.Load(slotId);
            return new SaveResult(read.Status, read.Slot, read.Diagnostic);
        }

        internal SaveResult TrySave(int slotId, bool allowOverwrite, SlotConfirmation expected = null)
        {
            if (!SaveStorage.IsSlotId(slotId))
                return InvalidSlot(slotId);
            var gate = state.Gate;
            if (state.IsInteractionModal || !gate.TryBeginGameplay(gate.Read().SceneEpoch, out var operation))
                return Result(SaveStatus.Busy, slotId, "SAVE_SESSION_BUSY");

            try { return Storage.Save(slotId, state.Snapshot, DateTimeOffset.UtcNow, allowOverwrite, expected); }
            finally { gate.TryRollback(operation); }
        }

        internal SaveResult TryLoad(int slotId, bool useBackup, SlotConfirmation expected = null)
        {
            if (!SaveStorage.IsSlotId(slotId))
                return InvalidSlot(slotId);
            var gate = state.Gate;
            if (!gate.TryBeginRestore(out var operation))
                return Result(SaveStatus.Busy, slotId, "SAVE_SESSION_BUSY");

            bool submitted = false;
            try
            {
                var read = Storage.Load(slotId, useBackup, expected);
                if (read.Status is not (SaveStatus.Loaded or SaveStatus.LoadedBackup))
                    return read;

                submitted = scenes.TryRestoreSnapshot(read.Snapshot, operation, (committed, error) =>
                    loadFinished(committed
                        ? new SaveResult(read.Status, read.Slot)
                        : new SaveResult(SaveStatus.SceneLoadFailed, read.Slot, error ?? "SAVE_SCENE_LOAD_FAILED")));
                return submitted
                    ? new SaveResult(SaveStatus.Accepted, read.Slot)
                    : new SaveResult(SaveStatus.SceneLoadFailed, read.Slot, "SAVE_SCENE_LOAD_REJECTED");
            }
            finally
            {
                if (!submitted)
                    gate.TryRollback(operation);
            }
        }

        internal static SaveResult InvalidSlot(int slotId) => Result(SaveStatus.InvalidSlot, slotId, "SAVE_INVALID_SLOT");

        internal static SaveResult Result(SaveStatus status, int slotId, string diagnostic) =>
            new(status, new SaveSlot(slotId, null, null), diagnostic);
    }
}
