using UnityEngine;

namespace DA2.AdventureFramework
{
    [DisallowMultipleComponent]
    public sealed class ObjectBinding : MonoBehaviour
    {
        [SerializeField] private string targetId;
        [SerializeField] private ObjectRuleSet ruleSet;
        [SerializeField] private ObjectStateBinding visualBinding;

        [SerializeField] private int interactionPriority;
        [SerializeField] private int sortingOrder;

        public int InteractionPriority => interactionPriority;
        public int SortingOrder => sortingOrder;
        public string TargetId => targetId;
        public ObjectRuleSet RuleSet => ruleSet;
        public ObjectStateBinding VisualBinding => visualBinding;
    }
}
