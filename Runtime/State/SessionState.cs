using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using UnityEngine;

namespace DA2.AdventureFramework
{
    public sealed class SessionSnapshot
    {
        private readonly StateCatalog catalog;
        public SceneId SceneId { get; }
        public IReadOnlyDictionary<string, int> Inventory { get; }
        public IReadOnlyDictionary<string, StateValue> Flags { get; }
        public IReadOnlyDictionary<string, ObjectStateKey> Objects { get; }
        public IReadOnlyDictionary<string, string> DialogueProgress { get; }
        public long Revision { get; }

        internal SessionSnapshot(StateCatalog catalog, SceneId sceneId, long revision,
            IDictionary<string, int> inventory = null, IDictionary<string, StateValue> flags = null,
            IDictionary<string, ObjectStateKey> objects = null, IDictionary<string, string> dialogueProgress = null)
        {
            this.catalog = catalog;
            SceneId = sceneId;
            Revision = revision;
            Inventory = Freeze(inventory, StringComparer.Ordinal);
            Flags = Freeze(flags, StringComparer.Ordinal);
            Objects = Freeze(objects, StringComparer.OrdinalIgnoreCase);
            DialogueProgress = Freeze(dialogueProgress, StringComparer.Ordinal);
        }

        private static IReadOnlyDictionary<string, T> Freeze<T>(IDictionary<string, T> entries, StringComparer comparer) =>
            new ReadOnlyDictionary<string, T>(entries == null
                ? new Dictionary<string, T>(comparer) : new Dictionary<string, T>(entries, comparer));

        internal bool BelongsTo(StateCatalog candidate) => ReferenceEquals(catalog, candidate);

        public int Quantity(string id) => id != null && Inventory.TryGetValue(id, out int count) ? count : 0;

        public bool TryGetFlag(string id, out StateValue value)
        {
            if (id != null && Flags.TryGetValue(id, out value))
                return true;
            bool known = catalog.TryGetFlag(id, out var definition);
            value = known ? definition.DefaultValue : default;
            return known;
        }

        public bool TryGetObject(string id, out ObjectStateKey value)
        {
            if (id != null && Objects.TryGetValue(id, out value))
                return true;
            bool known = catalog.TryGetObject(id, out var definition);
            value = known ? definition.DefaultState : default;
            return known;
        }
    }

    public readonly struct SessionSelection
    {
        public string CurrentItemId { get; }
        internal SessionSelection(string id) => CurrentItemId = id;
    }

    public enum StateMutation { Success, InvalidOperand, InvalidQuantity, StackLimit, InsufficientQuantity, ClosedDraft }

    public sealed class SessionDraft
    {
        private readonly StateCatalog catalog;
        private readonly Dictionary<string, int> inventory;
        private readonly Dictionary<string, StateValue> flags;
        private readonly Dictionary<string, ObjectStateKey> objects;
        private readonly Dictionary<string, string> dialogueProgress;
        private bool sealedDraft;

        internal SessionOperation Operation { get; }
        internal SessionSnapshot Origin { get; }
        internal bool Failed { get; private set; }
        public SceneId SceneId { get; private set; }

        internal SessionDraft(StateCatalog catalog, SessionOperation operation, SessionSnapshot baseline,
            SessionSnapshot restored = null)
        {
            this.catalog = catalog;
            Operation = operation;
            Origin = baseline;
            var content = restored ?? (operation.StartsNewGame ? null : baseline);
            SceneId = content?.SceneId ?? default;
            inventory = content == null ? new(StringComparer.Ordinal) : new(content.Inventory, StringComparer.Ordinal);
            flags = content == null ? new(StringComparer.Ordinal) : new(content.Flags, StringComparer.Ordinal);
            objects = content == null ? new(StringComparer.OrdinalIgnoreCase) : new(content.Objects, StringComparer.OrdinalIgnoreCase);
            dialogueProgress = content == null ? new(StringComparer.Ordinal) : new(content.DialogueProgress, StringComparer.Ordinal);
        }

        public StateMutation Give(string id, int quantity) => ChangeInventory(id, quantity, true);
        public StateMutation Consume(string id, int quantity) => ChangeInventory(id, quantity, false);

        private StateMutation ChangeInventory(string id, int quantity, bool give)
        {
            if (sealedDraft)
                return StateMutation.ClosedDraft;
            if (!catalog.TryGetItem(id, out var item))
                return Reject(StateMutation.InvalidOperand);
            if (quantity <= 0)
                return Reject(StateMutation.InvalidQuantity);

            int current = inventory.GetValueOrDefault(id);
            if (give && quantity > item.MaxStack - current)
                return Reject(StateMutation.StackLimit);
            if (!give && quantity > current)
                return Reject(StateMutation.InsufficientQuantity);

            int next = checked(current + (give ? quantity : -quantity));
            if (next == 0)
                inventory.Remove(id);
            else
                inventory[id] = next;
            return StateMutation.Success;
        }

        public StateMutation SetFlag(string id, StateValue value)
        {
            if (sealedDraft)
                return StateMutation.ClosedDraft;
            if (!catalog.TryGetFlag(id, out var flag) || value.Type != flag.ValueType)
                return Reject(StateMutation.InvalidOperand);
            if (value.Equals(flag.DefaultValue))
                flags.Remove(id);
            else
                flags[id] = value;
            return StateMutation.Success;
        }

        public StateMutation SetObject(string id, ObjectStateKey value)
        {
            if (sealedDraft)
                return StateMutation.ClosedDraft;
            if (!catalog.TryGetObject(id, out var definition) || !definition.Allows(value))
                return Reject(StateMutation.InvalidOperand);
            if (value.Equals(definition.DefaultState))
                objects.Remove(id);
            else
                objects[definition.ObjectId] = value;
            return StateMutation.Success;
        }

        public StateMutation SetScene(SceneId id)
        {
            if (sealedDraft)
                return StateMutation.ClosedDraft;
            if (!catalog.ContainsScene(id))
                return Reject(StateMutation.InvalidOperand);
            SceneId = id;
            return StateMutation.Success;
        }

        internal void RecordDialogueProgress(string dialogueId, string progressId) => dialogueProgress[dialogueId] = progressId;

        private StateMutation Reject(StateMutation result)
        {
            Failed = true;
            return result;
        }

        private static bool Same<T>(IReadOnlyDictionary<string, T> baseline, Dictionary<string, T> candidate)
        {
            if (baseline.Count != candidate.Count)
                return false;
            foreach (var entry in candidate)
                if (!baseline.TryGetValue(entry.Key, out T value) || !EqualityComparer<T>.Default.Equals(entry.Value, value))
                    return false;
            return true;
        }

        internal SessionSnapshot Preview()
        {
            if (SceneId == Origin.SceneId && Same(Origin.Inventory, inventory) &&
                Same(Origin.Flags, flags) && Same(Origin.Objects, objects) && Same(Origin.DialogueProgress, dialogueProgress))
                return Origin;
            return new SessionSnapshot(catalog, SceneId, Origin.Revision + 1, inventory, flags, objects, dialogueProgress);
        }

        internal void Seal() => sealedDraft = true;
    }

    public sealed class AdventureSessionState
    {
        private SessionSnapshot snapshot;
        private SessionSelection selection;
        private bool notifying;
        private SessionOperation published;

        internal bool IsInteractionModal => BlocksWorldInput || Gate.HasDialogueModal;
        internal bool BlocksWorldInput { get; set; }
        public SessionGate Gate { get; }
        public StateCatalog Catalog { get; }
        public SessionSnapshot Snapshot => snapshot;
        public SessionSelection Selection => selection;
        public event Action<SessionSnapshot, SessionSelection> Changed;

        public AdventureSessionState(SessionGate gate, StateCatalog catalog)
        {
            Gate = gate ?? throw new ArgumentNullException(nameof(gate));
            Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            snapshot = new SessionSnapshot(catalog, default, 0);
        }

        public bool TrySelect(string itemId)
        {
            if (notifying || IsInteractionModal || Gate.Read().Status != SessionStatus.Ready ||
                (itemId != null && snapshot.Quantity(itemId) == 0))
                return false;

            if (selection.CurrentItemId != itemId)
            {
                selection = new SessionSelection(itemId);
                Notify();
            }
            return true;
        }

        public SessionDraft BeginDraft(SessionOperation operation) =>
            !notifying && Gate.Owns(operation) && published != operation && !operation.RestoresSnapshot
                ? new SessionDraft(Catalog, operation, snapshot) : null;

        internal SessionDraft BeginRestore(SessionOperation operation, SessionSnapshot restored) =>
            !notifying && Gate.Owns(operation) && published != operation && operation.RestoresSnapshot &&
                restored != null && restored.BelongsTo(Catalog) && Catalog.ContainsScene(restored.SceneId)
                ? new SessionDraft(Catalog, operation, snapshot, restored) : null;

        // The coordinator finishes the gate only after binding the committed snapshot.
        public bool TryPublish(SessionDraft draft, bool clearSelection = false) =>
            TryPublish(draft, clearSelection, advanceSceneEpoch: false);

        internal bool TryPublish(SessionDraft draft, bool clearSelection, bool advanceSceneEpoch)
        {
            if (notifying || draft == null || draft.Failed || !ReferenceEquals(draft.Origin, snapshot) ||
                published == draft.Operation || !Gate.Owns(draft.Operation))
                return false;

            var previous = snapshot;
            var previousSelection = selection.CurrentItemId;
            snapshot = draft.Preview();
            draft.Seal();
            published = draft.Operation;
            if (advanceSceneEpoch)
                Gate.AdvanceSceneEpoch(draft.Operation);
            if (clearSelection || draft.Operation.ResetsPresentation || snapshot.Quantity(selection.CurrentItemId) == 0)
                selection = default;
            if (draft.Operation.ResetsPresentation)
                BlocksWorldInput = false;
            if (advanceSceneEpoch || !ReferenceEquals(previous, snapshot) || previousSelection != selection.CurrentItemId)
                Notify();
            return true;
        }

        private void Notify()
        {
            notifying = true;
            try
            {
                if (Changed == null)
                    return;
                foreach (Action<SessionSnapshot, SessionSelection> observer in Changed.GetInvocationList())
                    try { observer(snapshot, selection); }
                    catch (Exception error) { Debug.LogException(error); }
            }
            finally { notifying = false; }
        }
    }
}
