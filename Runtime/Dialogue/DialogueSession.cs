using System;
using System.Collections.Generic;

namespace DA2.AdventureFramework
{
    public enum DialogueStatus { Advanced, Ended, Unavailable, Stale, Busy, Failed }

    public sealed class DialogueView
    {
        internal object Token { get; }
        internal long Step { get; }
        internal long Revision { get; }
        public string DialogueId { get; }
        public DialogueNode Node { get; }
        public IReadOnlyList<DialogueChoice> Choices { get; }
        public bool CanAct { get; }

        internal DialogueView(object token, long step, long revision, string id, DialogueNode node,
            DialogueChoice[] choices, bool canAct)
        {
            Token = token;
            Step = step;
            Revision = revision;
            DialogueId = id;
            Node = node;
            Choices = Array.AsReadOnly(choices);
            CanAct = canAct;
        }
    }

    public sealed class DialogueSession
    {
        private readonly AdventureSessionState state;
        private readonly Func<string, bool> targetAvailable;
        internal IReadOnlyDictionary<string, DialogueGraph> Graphs { get; }
        private InteractionRequest request;
        private DialogueGraph graph;
        private DialogueNode node;
        private object token;
        private long step;
        private DialogueView displayed;

        internal DialogueSession(AdventureSessionState state, IEnumerable<DialogueDefinition> definitions,
            Func<string, bool> targetAvailable = null)
        {
            this.state = state;
            this.targetAvailable = targetAvailable;
            Graphs = DialogueGraph.Index(definitions);
        }

        internal bool TryPrepare(string id, out DialogueGraph candidate)
        {
            candidate = null;
            return id != null && Graphs.TryGetValue(id, out candidate);
        }

        internal void Open(DialogueGraph prepared, InteractionRequest origin, SessionOperation operation)
        {
            var modal = new object();
            if (!state.Gate.TryOpenDialogue(operation, modal))
                return;
            token = modal;
            graph = prepared;
            request = origin;
            node = graph.Entry;
            step = 0;
            displayed = null;
        }

        public DialogueView View
        {
            get
            {
                if (!IsCurrent())
                    return null;

                var snapshot = state.Snapshot;
                bool canAct = state.Gate.Read().Status == SessionStatus.Ready;
                if (displayed != null && displayed.Step == step && displayed.Revision == snapshot.Revision &&
                    displayed.CanAct == canAct)
                    return displayed;

                var choices = new List<DialogueChoice>();
                foreach (var choice in node.Choices)
                    if (Available(choice, snapshot))
                        choices.Add(choice);

                displayed = new DialogueView(token, step, snapshot.Revision, graph.Id, node, choices.ToArray(), canAct);
                return displayed;
            }
        }

        public DialogueStatus TryChoose(DialogueView view, string choiceId)
        {
            var status = CheckRequest(view);
            if (status != DialogueStatus.Advanced)
                return status;

            foreach (var choice in node.Choices)
                if (string.Equals(choice.ChoiceId, choiceId, StringComparison.Ordinal))
                    return Available(choice, state.Snapshot) ? CommitChoice(choice) : DialogueStatus.Unavailable;
            return DialogueStatus.Unavailable;
        }

        public DialogueStatus TryContinue(DialogueView view)
        {
            var status = CheckRequest(view);
            if (status != DialogueStatus.Advanced)
                return status;
            return node.Choices.Count == 0 ? Move(node.Next) : DialogueStatus.Unavailable;
        }

        public DialogueStatus TryClose(DialogueView view)
        {
            var status = CheckRequest(view);
            if (status != DialogueStatus.Advanced)
                return status;
            return node.CanClose ? Move(DialogueDefinition.End) : DialogueStatus.Unavailable;
        }

        private DialogueStatus CheckRequest(DialogueView view)
        {
            if (!IsCurrent() || view == null || !ReferenceEquals(view.Token, token) ||
                view.Step != step || view.Revision != state.Snapshot.Revision)
                return DialogueStatus.Stale;
            return view.CanAct && state.Gate.Read().Status == SessionStatus.Ready
                ? DialogueStatus.Advanced : DialogueStatus.Busy;
        }

        private bool Available(DialogueChoice choice, SessionSnapshot snapshot)
        {
            foreach (var condition in choice.Conditions)
                if (!InteractionRunner.TryEvaluate(state.Catalog, condition, request, snapshot, out bool matches) || !matches)
                    return false;
            return true;
        }

        private DialogueStatus CommitChoice(DialogueChoice choice)
        {
            var gate = state.Gate;
            if (!gate.TryBeginGameplay(request.SceneEpoch, token, out var operation))
                return DialogueStatus.Busy;

            try
            {
                var draft = state.BeginDraft(operation);
                if (draft == null)
                    return DialogueStatus.Busy;
                foreach (var effect in choice.Effects)
                    if (effect == null || InteractionRunner.ApplyMutation(draft, request.TargetId, effect) != StateMutation.Success)
                        return DialogueStatus.Failed;
                if (!string.IsNullOrEmpty(choice.ProgressId))
                    draft.RecordDialogueProgress(graph.Id, choice.ProgressId);
                if (!state.TryPublish(draft))
                    return DialogueStatus.Failed;

                gate.TryCommit(operation);
                // A snapshot observer can remove the target or close the session during publication.
                return IsCurrent() ? Move(choice.Next) : DialogueStatus.Ended;
            }
            finally { gate.TryRollback(operation); }
        }

        private DialogueStatus Move(string next)
        {
            if (next == DialogueDefinition.End)
            {
                Close();
                return DialogueStatus.Ended;
            }
            node = graph.Find(next);
            step++;
            return DialogueStatus.Advanced;
        }

        private bool IsCurrent()
        {
            if (token == null)
                return false;
            var view = state.Gate.Read();
            if (state.Gate.OwnsDialogue(token) && view.SceneEpoch == request.SceneEpoch &&
                (view.Status == SessionStatus.Busy || targetAvailable?.Invoke(request.TargetId) != false))
                return true;
            Close();
            return false;
        }

        internal void Close()
        {
            state.Gate.CloseDialogue(token);
            token = null;
            graph = null;
            node = null;
            displayed = null;
        }
    }
}
