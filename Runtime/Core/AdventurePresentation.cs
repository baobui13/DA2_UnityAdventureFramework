using System;
using System.Collections.Generic;

namespace DA2.AdventureFramework
{
    internal sealed class AdventurePresentation
    {
        private readonly AdventureSessionState state;
        private readonly InventoryHud hud;
        private readonly AdventureAudio audio;
        private readonly AnimationPresentation animation = new();
        private SceneObjectRegistry registry;
        private long boundEpoch = -1;
        private long bindingVersion;

        internal AdventurePresentation(AdventureSessionState state, InventoryHud hud, AdventureAudio audio)
        {
            this.state = state;
            this.hud = hud;
            this.audio = audio;
        }

        internal void Stage(SceneObjectRegistry candidate)
        {
            if (registry == candidate)
                return;
            registry = candidate;
            bindingVersion++;
        }

        internal void StateChanged(SessionSnapshot snapshot, SessionSelection selection) =>
            Bind(snapshot, selection, deferStable: true);

        internal void Rerender(bool rebuildAnimation = false)
        {
            if (rebuildAnimation)
                ReleaseAnimation();
            Bind(state.Snapshot, state.Selection, rebuildHud: true);
        }

        private void Bind(SessionSnapshot snapshot, SessionSelection selection, bool deferStable = false,
            bool rebuildHud = false)
        {
            long epoch = state.Gate.Read().SceneEpoch;
            bool activeScene = registry?.IsActive == true && registry.SceneId == snapshot.SceneId;
            bool newEpoch = activeScene && boundEpoch != epoch;
            hud?.Render(snapshot, selection, rebuildHud || newEpoch);
            if (!activeScene)
            {
                animation.Clear();
                return;
            }

            if (newEpoch)
            {
                boundEpoch = epoch;
                hud?.ShowFeedback(null);
                audio?.Bind(snapshot.SceneId, epoch, resetOneShots: state.Gate.IsResettingPresentation);
            }

            registry.ApplyPresentation(snapshot);
            // Same-epoch commits let the cue claim its target before updating the stable pose.
            if (!deferStable || !animation.IsBoundTo(registry, epoch))
                animation.Bind(registry, snapshot, epoch);
        }

        internal string Dispatch(PresentationBatch batch, Action<RuleAction, long> observers)
        {
            long version = bindingVersion;
            bool IsBound() => version == bindingVersion && registry?.IsActive == true &&
                registry.SceneId == state.Snapshot.SceneId;

            if (!batch.IsCurrent(state.Gate) || !IsBound())
                return null;
            Bind(state.Snapshot, state.Selection, deferStable: true);
            var diagnostic = batch.Dispatch(state.Gate,
                (cue, target) => Emit(cue, target, batch, observers, IsBound), IsBound);
            if (batch.IsCurrent(state.Gate) && IsBound())
                animation.Bind(registry, state.Snapshot, batch.Epoch);
            return diagnostic;
        }

        private void Emit(RuleAction cue, string targetId, PresentationBatch batch, Action<RuleAction, long> observers,
            Func<bool> isBound)
        {
            switch (cue.Kind)
            {
                case ActionKind.PlayAnimation:
                    animation.Emit(cue.Args.Operand, cue.Args.Text, batch.Epoch, state.Snapshot);
                    break;
                case ActionKind.PlayAudio:
                    var target = registry != null && registry.TryGet(targetId, out var identity) ? identity.transform : null;
                    audio?.Emit(cue.Args.Operand, batch.Epoch, cue.Args.GlobalAfterTransition, target);
                    break;
                case ActionKind.ShowFeedback:
                    hud?.ShowFeedback(cue.Args.Text);
                    break;
            }

            if (observers == null)
                return;
            List<string> failures = null;
            foreach (Action<RuleAction, long> observer in observers.GetInvocationList())
            {
                if (!batch.IsCurrent(state.Gate) || !isBound())
                    break;
                try { observer(cue, batch.Epoch); }
                catch (Exception error) { (failures ??= new List<string>()).Add(error.Message); }
            }
            if (failures != null)
                throw new InvalidOperationException(string.Join("; ", failures));
        }

        internal void ReleaseAnimation()
        {
            bindingVersion++;
            animation.Clear();
        }

        internal void ClearScene()
        {
            registry = null;
            boundEpoch = -1;
            ReleaseAnimation();
            hud?.ShowFeedback(null);
            audio?.ClearScene();
        }

        internal void Tick(float unscaledDelta)
        {
            var view = state.Gate.Read();
            if (view.Status is SessionStatus.Ready or SessionStatus.Busy)
            {
                if (view.SceneEpoch != boundEpoch)
                    Bind(state.Snapshot, state.Selection);
                else
                    animation.Bind(registry, state.Snapshot, view.SceneEpoch);
                animation.Tick();
            }
            else if (boundEpoch != -1)
                ClearScene();

            audio?.Tick(unscaledDelta);
        }
    }
}
