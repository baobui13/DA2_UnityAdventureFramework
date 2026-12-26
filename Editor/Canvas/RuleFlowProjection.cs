using System;
using System.Collections.Generic;
using System.Linq;

namespace DA2.AdventureFramework.Editor
{
    // A static diagram. Conditions and draft mutations are evaluated only by InteractionRunner.
    internal static class RuleFlowProjection
    {
        internal enum Role { Rule, Condition, Gate, Action, Prepare, Commit, Dialogue, Cues, End }

        internal readonly struct Step
        {
            internal readonly Role Kind;
            internal readonly string Label, Outcome;
            internal readonly FieldLocator Source;
            internal readonly InteractionStatus? Status;

            internal Step(Role kind, string label, string outcome, FieldLocator source, InteractionStatus? status = null)
            {
                Kind = kind;
                Label = label;
                Outcome = outcome;
                Source = source;
                Status = status;
            }
        }

        // These errors are independent of the session snapshot and catalog.
        static bool HasRequiredArguments(RuleAction action)
        {
            var args = action.Args;
            return action.Kind switch
            {
                ActionKind.GiveItem or ActionKind.ConsumeItem => !string.IsNullOrWhiteSpace(args.Operand) && args.Quantity > 0,
                ActionKind.PlayAudio or ActionKind.StartDialogue or ActionKind.SetFlag => !string.IsNullOrWhiteSpace(args.Operand),
                ActionKind.ShowFeedback or ActionKind.PlayAnimation => !string.IsNullOrWhiteSpace(args.Text),
                ActionKind.SetObjectState => args.ObjectState.IsValid,
                ActionKind.LoadScene => args.Scene.IsValid,
                _ => false
            };
        }

        internal static IEnumerable<Step> Read(ObjectRuleSet set, InteractionTrigger trigger, SceneId scene)
        {
            var bindings = set.TriggerBindings.Where(t => t != null && t.Trigger == trigger).ToArray();
            var loc = new FieldLocator { Source = ReferenceFields.Source(set), SetId = set.RuleSetId, Trigger = trigger };
            Step Fail(string reason) => new(Role.End, "Failed", reason + " · discard draft", loc, InteractionStatus.Failed);
            if (string.IsNullOrWhiteSpace(set.RuleSetId) || bindings.Length > 1)
            {
                yield return Fail("Invalid ruleset ID or duplicate trigger");
                yield break;
            }
            var binding = bindings.SingleOrDefault();
            var rules = binding?.Rules.Select((r, i) => (rule: r, number: i + 1))
                .Where(p => p.rule == null || p.rule.Enabled).ToArray() ?? Array.Empty<(InteractionRule rule, int number)>();
            for (int i = 0; i < rules.Length; i++)
            {
                var (rule, number) = rules[i];
                loc.RuleId = rule?.RuleId;
                loc.MemberId = loc.ExpectedKind = null;
                loc.Field = "enabled";
                if (string.IsNullOrWhiteSpace(loc.RuleId)) { yield return Fail("Missing rule or ID"); yield break; }
                yield return new Step(Role.Rule, $"Rule {number} · {loc.RuleId}", "↓ Evaluate all conditions", loc);
                int order = 0;
                foreach (var condition in rule.Conditions)
                {
                    loc.MemberId = condition?.ConditionId;
                    loc.ExpectedKind = condition?.Kind.ToString();
                    loc.Field = "condition.operand";
                    if (condition == null) { yield return Fail("Missing condition"); yield break; }
                    yield return new Step(Role.Condition, $"{++order} · {condition.Kind} {condition.Operand}",
                        "True / False → continue AND   ·   Invalid → Failed", loc);
                }
                loc.MemberId = loc.ExpectedKind = null;
                loc.Field = "enabled";
                var next = i + 1 < rules.Length ? $"Rule {rules[i + 1].number}" : "NoMatch";
                yield return new Step(Role.Gate, "AND", order == 0 ? "True ↓ unconditional" :
                    $"True ↓ plan actions    ·    False → {next}", loc);
                bool terminal = order == 0;
                if (rule.Actions.Count == 0) yield return Fail("Empty action list");
                else
                {
                    var ids = new HashSet<string>();
                    var cues = new List<RuleAction>();
                    bool failed = false;
                    for (int j = 0; j < rule.Actions.Count; j++)
                    {
                        var action = rule.Actions[j];
                        loc.MemberId = action?.ActionId;
                        loc.ExpectedKind = action?.Kind.ToString();
                        loc.Field = action?.Kind switch
                        {
                            ActionKind.LoadScene => "action.args.scene.value",
                            ActionKind.PlayAnimation or ActionKind.ShowFeedback => "action.args.text",
                            _ => "action.args.operand"
                        };
                        if (string.IsNullOrWhiteSpace(loc.MemberId) || !ids.Add(loc.MemberId))
                        {
                            yield return Fail("Missing or duplicate action ID");
                            failed = true;
                            break;
                        }
                        bool end = action.Kind is ActionKind.StartDialogue or ActionKind.LoadScene;
                        if (!end && !action.IsStateMutation) cues.Add(action);
                        string phase = end ? "Prepare" : action.IsStateMutation ? "Draft" : "Queue";
                        yield return new Step(Role.Action, $"{j + 1} · {phase} {action.Kind}",
                            "OK ↓   ·   Error → Failed, discard draft", loc);
                        if (!HasRequiredArguments(action))
                        {
                            yield return Fail("Invalid arguments for " + action.Kind);
                            failed = true;
                            break;
                        }
                        if (end && j + 1 != rule.Actions.Count)
                        {
                            yield return Fail(action.Kind + " must be last");
                            failed = true;
                            break;
                        }
                    }
                    var last = rule.Actions[^1];
                    bool transition = !failed && last.Kind == ActionKind.LoadScene && last.Args.Scene != scene;
                    if (transition && !scene.IsValid)
                    {
                        yield return new Step(Role.Prepare, "Source scene unknown",
                            "Wait only when the destination differs from the current scene", loc);
                        transition = false;
                    }
                    if (transition)
                    {
                        var forbidden = cues.FirstOrDefault(c => c.Kind != ActionKind.PlayAudio || !c.Args.GlobalAfterTransition);
                        if (forbidden != null)
                        {
                            loc.MemberId = forbidden.ActionId;
                            loc.ExpectedKind = forbidden.Kind.ToString();
                            loc.Field = forbidden.Kind == ActionKind.PlayAudio ? "action.args.operand" : "action.args.text";
                            yield return Fail("Only global audio may cross scenes");
                            failed = true;
                        }
                        else yield return new Step(Role.Prepare, "Accepted · wait for scene preparation",
                            "CompleteTransition(true) ↓   ·   false → Failed, discard draft", loc, InteractionStatus.Accepted);
                    }
                    if (!failed)
                    {
                        yield return new Step(Role.Commit, "Publish draft", "Rejected → Failed", default);
                        if (last.Kind == ActionKind.StartDialogue)
                            yield return new Step(Role.Dialogue, "Open dialogue", last.Args.Operand, loc);
                        if (cues.Count != 0)
                            yield return new Step(Role.Cues, "Present cues", string.Join(" → ", cues.Select(c => c.ActionId)), default);
                        yield return new Step(Role.End, "Committed", "Stop", default, InteractionStatus.Committed);
                    }
                }
                if (terminal) yield break;
            }
            loc.RuleId = loc.MemberId = loc.ExpectedKind = null;
            loc.Field = "fallback";
            yield return new Step(Role.End, "NoMatch", string.IsNullOrWhiteSpace(binding?.Fallback)
                ? "Stop" : "Feedback → " + binding.Fallback, loc, InteractionStatus.NoMatch);
        }
    }
}
