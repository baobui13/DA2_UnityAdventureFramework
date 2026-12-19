using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [CreateAssetMenu(menuName = "Adventure Framework/Object Rules")]
    public class ObjectRuleSet : ScriptableObject
    {
        [SerializeField] private string ruleSetId;
        [SerializeField] private string ownerObjectId;
        [SerializeField] private TriggerBinding[] triggerBindings = Array.Empty<TriggerBinding>();

        public string RuleSetId => ruleSetId;
        public string OwnerObjectId => ownerObjectId;
        public IReadOnlyList<TriggerBinding> TriggerBindings => Array.AsReadOnly(triggerBindings);
    }
}
