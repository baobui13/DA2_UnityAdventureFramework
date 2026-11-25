using UnityEngine;

namespace DA2.AdventureFramework
{
    [DisallowMultipleComponent]
    [AddComponentMenu("")]
    public sealed class AdventureObjectIdentity : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string instanceId = string.Empty;

        public string InstanceId => instanceId;
    }
}
