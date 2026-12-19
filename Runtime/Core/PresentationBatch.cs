using System;
using System.Collections.Generic;

namespace DA2.AdventureFramework
{
    internal sealed class PresentationBatch
    {
        private readonly SessionOperation operation;
        private readonly string targetId;
        private readonly IReadOnlyList<RuleAction> cues;
        private bool dispatched;

        internal long Epoch { get; }

        internal PresentationBatch(SessionOperation operation, long epoch, string targetId, IReadOnlyList<RuleAction> cues)
        {
            this.operation = operation;
            Epoch = epoch;
            this.targetId = targetId;
            this.cues = cues;
        }

        internal bool IsCurrent(SessionGate gate) => gate.Owns(operation) && gate.Read().SceneEpoch == Epoch;

        internal string Dispatch(SessionGate gate, Action<RuleAction, string> emit, Func<bool> isBound = null)
        {
            if (dispatched || !CanContinue())
                return null;
            dispatched = true;

            List<string> diagnostics = null;
            if (cues != null)
                foreach (var cue in cues)
                {
                    if (!CanContinue())
                        break;
                    try { emit(cue, targetId); }
                    catch (Exception error)
                    {
                        (diagnostics ??= new List<string>()).Add($"{cue.ActionId}: {error.Message}");
                    }
                }

            return diagnostics == null ? null : string.Join("\n", diagnostics);

            bool CanContinue() => IsCurrent(gate) && (isBound == null || isBound());
        }
    }
}
