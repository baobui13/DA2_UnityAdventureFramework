using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    public enum InteractionTrigger { Click, UseItem }
    public enum ConditionKind { HasItem, SelectedItemIs, FlagEquals, ObjectStateEquals }
    public enum RuleComparison { Equals, AtLeast }
    public enum ActionKind { GiveItem, ConsumeItem, SetFlag, SetObjectState, ShowFeedback, PlayAudio, PlayAnimation, LoadScene, StartDialogue }

    [Serializable]
    public sealed class RuleCondition
    {
        [SerializeField] private string conditionId;
        [SerializeField] private ConditionKind kind;
        [SerializeField] private string operand;
        [SerializeField] private RuleComparison comparison;
        [SerializeField] private StateValue value;
        [SerializeField] private int quantity = 1;
        [SerializeField] private ObjectStateKey objectState;

        public string ConditionId => conditionId;
        public ConditionKind Kind => kind;
        public string Operand => operand;
        public RuleComparison Comparison => comparison;
        public StateValue Value => value;
        public int Quantity => quantity;
        public ObjectStateKey ObjectState => objectState;

        public RuleCondition(ConditionKind kind, string operand = null, StateValue value = default,
            int quantity = 1, ObjectStateKey objectState = default)
        {
            conditionId = Guid.NewGuid().ToString("N");
            this.kind = kind;
            this.operand = operand;
            comparison = kind == ConditionKind.HasItem ? RuleComparison.AtLeast : RuleComparison.Equals;
            this.value = value;
            this.quantity = quantity;
            this.objectState = objectState;
        }
    }

    [Serializable]
    public struct ActionArgs
    {
        [SerializeField] private string operand;
        [SerializeField] private int quantity;
        [SerializeField] private StateValue value;
        [SerializeField] private ObjectStateKey objectState;
        [SerializeField] private string text;
        [SerializeField] private SceneId scene;
        [SerializeField] private string destinationPointId;
        [SerializeField] private bool globalAfterTransition;

        public string Operand => operand;
        public int Quantity => quantity;
        public StateValue Value => value;
        public ObjectStateKey ObjectState => objectState;
        public string Text => text;
        public SceneId Scene => scene;
        public string DestinationPointId => destinationPointId ?? string.Empty;
        public bool GlobalAfterTransition => globalAfterTransition;

        public ActionArgs(string operand = null, int quantity = 1, StateValue value = default,
            ObjectStateKey objectState = default, string text = null, SceneId scene = default,
            bool globalAfterTransition = false, string destinationPointId = null)
        {
            this.operand = operand;
            this.quantity = quantity;
            this.value = value;
            this.objectState = objectState;
            this.text = text;
            this.scene = scene;
            this.destinationPointId = destinationPointId;
            this.globalAfterTransition = globalAfterTransition;
        }
    }

    [Serializable]
    public sealed class RuleAction
    {
        [SerializeField] private string actionId;
        [SerializeField] private ActionKind kind;
        [SerializeField] private ActionArgs args;

        public string ActionId => actionId;
        public ActionKind Kind => kind;
        public ActionArgs Args => args;
        internal bool IsStateMutation => kind is ActionKind.GiveItem or ActionKind.ConsumeItem
            or ActionKind.SetFlag or ActionKind.SetObjectState;

        public RuleAction(string actionId, ActionKind kind, ActionArgs args)
        {
            this.actionId = actionId;
            this.kind = kind;
            this.args = args;
        }
    }

    [Serializable]
    public sealed class InteractionRule
    {
        [SerializeField] private string ruleId;
        [SerializeField] private bool enabled = true;
        [SerializeField] private RuleCondition[] conditions = Array.Empty<RuleCondition>();
        [SerializeField] private RuleAction[] actions = Array.Empty<RuleAction>();

        public string RuleId => ruleId;
        public bool Enabled => enabled;
        public IReadOnlyList<RuleCondition> Conditions => Array.AsReadOnly(conditions);
        public IReadOnlyList<RuleAction> Actions => Array.AsReadOnly(actions);

        public InteractionRule(string ruleId, bool enabled, IEnumerable<RuleCondition> conditions, IEnumerable<RuleAction> actions)
        {
            this.ruleId = ruleId;
            this.enabled = enabled;
            this.conditions = new List<RuleCondition>(conditions).ToArray();
            this.actions = new List<RuleAction>(actions).ToArray();
        }
    }

    [Serializable]
    public sealed class TriggerBinding
    {
        [SerializeField] private InteractionTrigger trigger;
        [SerializeField] private string fallback;
        [SerializeField] private InteractionRule[] rules = Array.Empty<InteractionRule>();

        public InteractionTrigger Trigger => trigger;
        public string Fallback => fallback;
        public IReadOnlyList<InteractionRule> Rules => Array.AsReadOnly(rules);

        public TriggerBinding(InteractionTrigger trigger, string fallback, params InteractionRule[] rules)
        {
            this.trigger = trigger;
            this.fallback = fallback;
            this.rules = (InteractionRule[])rules.Clone();
        }
    }
}
