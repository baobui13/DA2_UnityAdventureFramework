namespace DA2.AdventureFramework
{
    public enum SessionStatus { Menu, Ready, Busy, Faulted, Closed }

    public readonly struct SessionView
    {
        public SessionStatus Status { get; }
        public long SceneEpoch { get; }
        public long Revision { get; }

        internal SessionView(SessionStatus status, long sceneEpoch, long revision)
        {
            Status = status;
            SceneEpoch = sceneEpoch;
            Revision = revision;
        }
    }

    public interface IAdventureStateReader
    {
        SessionView Read();
    }

    public sealed class SessionOperation
    {
        public long SceneEpoch { get; }
        internal SessionStatus PreviousStatus { get; }
        internal bool StartsNewGame { get; }
        internal bool RestoresSnapshot { get; }
        internal bool ResetsPresentation => StartsNewGame || RestoresSnapshot;

        internal SessionOperation(long sceneEpoch, SessionStatus previousStatus, bool startsNewGame, bool restoresSnapshot)
        {
            SceneEpoch = sceneEpoch;
            PreviousStatus = previousStatus;
            StartsNewGame = startsNewGame;
            RestoresSnapshot = restoresSnapshot;
        }
    }

    // The coordinator holds one operation while it prepares, commits or recovers on Unity's main thread.
    public sealed class SessionGate : IAdventureStateReader
    {
        private static long lastEpoch;
        private SessionStatus status = SessionStatus.Menu;
        private long epoch = ++lastEpoch;
        private long revision;
        private SessionOperation active;
        private object dialogueModal;

        internal bool HasDialogueModal => dialogueModal != null;

        internal bool OwnsDialogue(object token) => token != null && ReferenceEquals(dialogueModal, token);

        internal bool TryOpenDialogue(SessionOperation operation, object token)
        {
            if (!Owns(operation) || HasDialogueModal || token == null)
                return false;
            dialogueModal = token;
            return true;
        }

        internal void CloseDialogue(object token)
        {
            if (OwnsDialogue(token))
                dialogueModal = null;
        }

        internal bool IsResettingPresentation => active?.ResetsPresentation == true;

        public SessionView Read() => new(status, epoch, revision);

        public bool TryBeginNewGame(out SessionOperation operation)
        {
            operation = null;
            if (status is SessionStatus.Busy or SessionStatus.Closed)
                return false;

            return Begin(true, out operation);
        }

        internal bool TryBeginRestore(out SessionOperation operation)
        {
            operation = null;
            return (status is SessionStatus.Menu or SessionStatus.Ready) &&
                Begin(false, out operation, restoresSnapshot: true);
        }

        public bool TryBeginGameplay(long sceneEpoch, out SessionOperation operation) =>
            TryBeginGameplay(sceneEpoch, null, out operation);

        internal bool TryBeginGameplay(long sceneEpoch, object token, out SessionOperation operation)
        {
            operation = null;
            if (status != SessionStatus.Ready || sceneEpoch != epoch || !ReferenceEquals(dialogueModal, token))
                return false;

            return Begin(false, out operation);
        }

        public bool TryCommit(SessionOperation operation, bool sceneChanged = false)
        {
            if (!Owns(operation))
                return false;

            if (operation.ResetsPresentation || sceneChanged)
                AdvanceSceneEpoch(operation);
            Finish(SessionStatus.Ready);
            return true;
        }

        public bool TryRollback(SessionOperation operation)
        {
            if (!Owns(operation))
                return false;

            Finish(operation.PreviousStatus);
            return true;
        }

        public bool TryFault(SessionOperation operation)
        {
            if (!Owns(operation))
                return false;

            AdvanceSceneEpoch(operation);
            Finish(SessionStatus.Faulted);
            return true;
        }

        internal void Close()
        {
            if (status == SessionStatus.Closed)
                return;

            dialogueModal = null;
            epoch = ++lastEpoch;
            Finish(SessionStatus.Closed);
        }

        private bool Begin(bool startsNewGame, out SessionOperation operation, bool restoresSnapshot = false)
        {
            active = operation = new SessionOperation(epoch, status, startsNewGame, restoresSnapshot);
            status = SessionStatus.Busy;
            revision++;
            return true;
        }

        internal long AdvanceSceneEpoch(SessionOperation operation)
        {
            if (Owns(operation))
            {
                dialogueModal = null;
                epoch = ++lastEpoch;
            }
            return epoch;
        }

        internal bool Owns(SessionOperation operation) => operation != null && ReferenceEquals(active, operation);

        internal bool TryCommitPublishedScene(SessionOperation operation)
        {
            if (!Owns(operation))
                return false;

            Finish(SessionStatus.Ready);
            return true;
        }

        internal bool TryReturnToMenu(SessionOperation operation)
        {
            if (!Owns(operation))
                return false;

            AdvanceSceneEpoch(operation);
            Finish(SessionStatus.Menu);
            return true;
        }

        private void Finish(SessionStatus next)
        {
            active = null;
            status = next;
            revision++;
        }
    }
}
