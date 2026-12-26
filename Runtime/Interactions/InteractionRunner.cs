using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    public readonly struct InteractionRequest
    {
        public string TargetId { get; }
        public InteractionTrigger Trigger { get; }
        public string ItemId { get; }
        public long SceneEpoch { get; }

        public InteractionRequest(string targetId, InteractionTrigger trigger, string itemId, long sceneEpoch)
        {
            TargetId = targetId;
            Trigger = trigger;
            ItemId = itemId;
            SceneEpoch = sceneEpoch;
        }
    }

    public enum InteractionStatus { Committed, NoMatch, Failed, Busy, StaleTarget, InvalidRequest, Accepted }

    public sealed class InteractionResult
    {
        public InteractionStatus Status { get; }
        public string RuleId { get; }
        public string ActionId { get; }
        public string Diagnostic { get; }
        public SceneId Destination { get; }
        public string DestinationPointId { get; }
        public SessionSnapshot Candidate => Draft?.Preview();
        internal string TargetId { get; }
        internal SessionDraft Draft { get; }
        internal IReadOnlyList<RuleAction> Cues { get; }
        internal DialogueGraph Dialogue { get; }
        internal InteractionRequest Request { get; }

        internal InteractionResult(InteractionStatus status, string ruleId = null, string actionId = null,
            string diagnostic = null, SessionDraft draft = null, IReadOnlyList<RuleAction> cues = null, string targetId = null, DialogueGraph dialogue = null,
            InteractionRequest request = default, string destinationPointId = "")
        {
            Status = status;
            RuleId = ruleId;
            ActionId = actionId;
            Diagnostic = diagnostic;
            Draft = draft;
            Cues = cues;
            Dialogue = dialogue;
            Request = request;
            TargetId = targetId;
            Destination = draft?.SceneId ?? default;
            DestinationPointId = destinationPointId;
        }
    }

    public sealed class InteractionRunner
    {
        private readonly AdventureSessionState state;
        private readonly Func<PresentationBatch, string> present;
        private readonly DialogueSession dialogue;
        private InteractionResult pending;

        public InteractionRunner(AdventureSessionState state, Action<RuleAction, long> emit = null)
            : this(state, emit == null ? null : batch => batch.Dispatch(state.Gate, (cue, _) => emit(cue, batch.Epoch))) { }

        internal InteractionRunner(AdventureSessionState state, Func<PresentationBatch, string> present, DialogueSession dialogue = null)
        {
            this.state = state ?? throw new ArgumentNullException(nameof(state));
            this.present = present;
            this.dialogue = dialogue;
        }

        public InteractionResult TryInteract(InteractionRequest request, ObjectRuleSet ruleSet)
        {
            var gate = state.Gate;
            var view = gate.Read();
            if (request.SceneEpoch != view.SceneEpoch)
                return new InteractionResult(InteractionStatus.StaleTarget);
            if (view.Status != SessionStatus.Ready || state.IsInteractionModal)
                return new InteractionResult(InteractionStatus.Busy);

            var snapshot = state.Snapshot;
            bool validTrigger = request.Trigger switch
            {
                InteractionTrigger.Click => request.ItemId == null && state.Selection.CurrentItemId == null,
                InteractionTrigger.UseItem => request.ItemId != null && request.ItemId == state.Selection.CurrentItemId &&
                    snapshot.Quantity(request.ItemId) > 0,
                _ => false
            };
            if (!validTrigger || string.IsNullOrWhiteSpace(request.TargetId))
                return new InteractionResult(InteractionStatus.InvalidRequest);

            if (ruleSet && !string.Equals(ruleSet.OwnerObjectId, request.TargetId, StringComparison.OrdinalIgnoreCase))
                return new InteractionResult(InteractionStatus.InvalidRequest, diagnostic: "The ruleset belongs to another object.");

            if (!gate.TryBeginGameplay(request.SceneEpoch, out var operation))
                return new InteractionResult(InteractionStatus.Busy);

            var draft = state.BeginDraft(operation);
            if (draft == null)
            {
                gate.TryRollback(operation);
                return new InteractionResult(InteractionStatus.Busy);
            }
            var result = Plan(request, ruleSet, snapshot, draft);
            if (result.Status == InteractionStatus.Accepted)
            {
                pending = result;
                return result;
            }
            return Finish(result, operation);
        }

        // Call after the destination has been prepared and its registry is ready to bind.
        public InteractionResult CompleteTransition(InteractionResult plan, bool prepared) =>
            CompleteTransition(plan, prepared, holdGate: false);

        internal InteractionResult CompleteTransition(InteractionResult plan, bool prepared, bool holdGate)
        {
            if (plan == null || !ReferenceEquals(plan, pending))
                return new InteractionResult(InteractionStatus.InvalidRequest);
            pending = null;
            return Finish(prepared ? plan : Error(plan.RuleId, null, "Scene preparation failed."), plan.Draft.Operation, holdGate);
        }

        private InteractionResult Finish(InteractionResult result, SessionOperation operation, bool holdGate = false)
        {
            var gate = state.Gate;
            if (result.Status == InteractionStatus.Failed)
            {
                if (!holdGate)
                    gate.TryRollback(operation);
                return result;
            }

            bool sceneChanged = result.Draft != null && result.Draft.SceneId != state.Snapshot.SceneId;
            if (result.Draft != null && !state.TryPublish(result.Draft, clearSelection: false, advanceSceneEpoch: sceneChanged))
            {
                if (!holdGate)
                    gate.TryRollback(operation);
                return Error(result.RuleId, null, "State publication was rejected.");
            }

            if (!gate.Owns(operation))
            {
                // A snapshot observer can close the session after publication.
                return result.Draft != null
                    ? new InteractionResult(InteractionStatus.Committed, result.RuleId)
                    : Error(result.RuleId, null, "The interaction operation is no longer current.");
            }

            if (result.Dialogue != null)
                dialogue.Open(result.Dialogue, result.Request, operation);

            string diagnostic = null;
            if (present != null)
            {
                var batch = new PresentationBatch(operation, gate.Read().SceneEpoch, result.TargetId, result.Cues);
                try { diagnostic = present(batch); }
                catch (Exception error) { diagnostic = error.Message; }
            }

            if (!holdGate)
                gate.TryCommit(operation);
            return new InteractionResult(result.Status == InteractionStatus.NoMatch ? InteractionStatus.NoMatch : InteractionStatus.Committed,
                result.RuleId, diagnostic: diagnostic);
        }

        private InteractionResult Plan(InteractionRequest request, ObjectRuleSet set, SessionSnapshot snapshot, SessionDraft draft)
        {
            if (!set)
                return new InteractionResult(InteractionStatus.NoMatch);
            if (string.IsNullOrWhiteSpace(set.RuleSetId))
                return Error(null, null, "Ruleset ID is required.");

            TriggerBinding binding = null;
            foreach (var candidate in set.TriggerBindings)
                if (candidate != null && candidate.Trigger == request.Trigger)
                {
                    if (binding != null)
                        return Error(null, null, "The ruleset contains duplicate trigger bindings.");
                    binding = candidate;
                }
            if (binding == null)
                return new InteractionResult(InteractionStatus.NoMatch);

            foreach (var rule in binding.Rules)
            {
                if (rule == null)
                    return Error(null, null, "The trigger contains a missing rule.");
                if (!rule.Enabled)
                    continue;
                if (string.IsNullOrWhiteSpace(rule.RuleId))
                    return Error(null, null, "Rule ID is required.");

                bool matches = true;
                foreach (var condition in rule.Conditions)
                {
                    if (!TryEvaluate(state.Catalog, condition, request, snapshot, out bool matched))
                        return Error(rule.RuleId, null, "Invalid condition kind, comparison or operand.");
                    matches &= matched;
                }
                if (matches)
                    return PlanActions(rule, request, snapshot.SceneId, draft);
            }

            var cues = string.IsNullOrWhiteSpace(binding.Fallback) ? null : new[]
            {
                new RuleAction("fallback", ActionKind.ShowFeedback, new ActionArgs(text: binding.Fallback))
            };
            return new InteractionResult(InteractionStatus.NoMatch, cues: cues);
        }

        internal static bool TryEvaluate(StateCatalog catalog, RuleCondition condition, InteractionRequest request,
            SessionSnapshot snapshot, out bool matches)
        {
            matches = false;
            if (condition == null || condition.Comparison !=
                (condition.Kind == ConditionKind.HasItem ? RuleComparison.AtLeast : RuleComparison.Equals))
                return false;

            string operand = condition.Operand;
            switch (condition.Kind)
            {
                case ConditionKind.HasItem:
                    matches = snapshot.Quantity(operand) >= condition.Quantity;
                    return catalog.TryGetItem(operand, out _) && condition.Quantity > 0;
                case ConditionKind.SelectedItemIs:
                    matches = request.Trigger == InteractionTrigger.UseItem && operand == request.ItemId &&
                        snapshot.Quantity(operand) > 0;
                    return catalog.TryGetItem(operand, out _);
                case ConditionKind.FlagEquals:
                    if (!snapshot.TryGetFlag(operand, out var flag) || flag.Type != condition.Value.Type)
                        return false;
                    matches = flag.Equals(condition.Value);
                    return true;
                case ConditionKind.ObjectStateEquals:
                    string target = ResolveTarget(operand, request.TargetId);
                    if (!catalog.TryGetObject(target, out var definition) || !definition.Allows(condition.ObjectState) ||
                        !snapshot.TryGetObject(target, out var value))
                        return false;
                    matches = value.Equals(condition.ObjectState);
                    return true;
                default:
                    return false;
            }
        }

        private InteractionResult PlanActions(InteractionRule rule, InteractionRequest request, SceneId source, SessionDraft draft)
        {
            string owner = request.TargetId;
            DialogueGraph graph = null;
            if (rule.Actions.Count == 0)
                return Error(rule.RuleId, null, "An enabled rule requires at least one action.");

            var ids = new HashSet<string>(StringComparer.Ordinal);
            var cues = new List<RuleAction>();
            for (int index = 0; index < rule.Actions.Count; index++)
            {
                var action = rule.Actions[index];
                if (action == null || string.IsNullOrWhiteSpace(action.ActionId) || !ids.Add(action.ActionId))
                    return Error(rule.RuleId, action?.ActionId, "Action IDs must be present and unique in the rule.");

                var args = action.Args;
                if (action.Kind == ActionKind.LoadScene && args.Scene == source && args.DestinationPointId.Length != 0)
                    return Error(rule.RuleId, action.ActionId, "Same-scene actions require the default point.");
                StateMutation result = action.Kind switch
                {
                    ActionKind.StartDialogue when index == rule.Actions.Count - 1 &&
                        dialogue != null && dialogue.TryPrepare(args.Operand, out graph) => StateMutation.Success,
                    ActionKind.LoadScene when index == rule.Actions.Count - 1 => draft.SetScene(args.Scene),
                    ActionKind.ShowFeedback when !string.IsNullOrWhiteSpace(args.Text) => QueueCue(action, cues),
                    ActionKind.PlayAudio when !string.IsNullOrWhiteSpace(args.Operand) => QueueCue(action, cues),
                    ActionKind.PlayAnimation when !string.IsNullOrWhiteSpace(args.Text) =>
                        QueueCue(new RuleAction(action.ActionId, action.Kind,
                            new ActionArgs(ResolveTarget(args.Operand, owner), text: args.Text)), cues),
                    _ => ApplyMutation(draft, owner, action)
                };

                if (result != StateMutation.Success)
                    return Error(rule.RuleId, action.ActionId, $"Action {action.Kind} failed: {result}.");
            }

            bool transition = draft.SceneId != source;
            if (transition)
                foreach (var cue in cues)
                    if (cue.Kind != ActionKind.PlayAudio || !cue.Args.GlobalAfterTransition)
                        return Error(rule.RuleId, cue.ActionId, "Only global audio can accompany a scene transition.");

            return new InteractionResult(transition ? InteractionStatus.Accepted : InteractionStatus.Committed, rule.RuleId,
                draft: draft, cues: cues.AsReadOnly(), targetId: owner, dialogue: graph, request: request,
                destinationPointId: transition ? rule.Actions[rule.Actions.Count - 1].Args.DestinationPointId : "");
        }

        internal static StateMutation ApplyMutation(SessionDraft draft, string owner, RuleAction action)
        {
            var args = action.Args;
            return action.Kind switch
            {
                ActionKind.GiveItem => draft.Give(args.Operand, args.Quantity),
                ActionKind.ConsumeItem => draft.Consume(args.Operand, args.Quantity),
                ActionKind.SetFlag => draft.SetFlag(args.Operand, args.Value),
                ActionKind.SetObjectState => draft.SetObject(ResolveTarget(args.Operand, owner), args.ObjectState),
                _ => StateMutation.InvalidOperand
            };
        }

        private static string ResolveTarget(string operand, string owner) => string.IsNullOrEmpty(operand) ? owner : operand;

        private static StateMutation QueueCue(RuleAction action, List<RuleAction> cues)
        {
            cues.Add(action);
            return StateMutation.Success;
        }

        private static InteractionResult Error(string ruleId, string actionId, string message) =>
            new(InteractionStatus.Failed, ruleId, actionId, message);
    }
}
