using UnityEngine;

namespace DA2.AdventureFramework.Runtime.Tests.Spikes
{
    public sealed class StagingLifecycleProbe : MonoBehaviour
    {
        public int AwakeCount { get; private set; }
        public int EnableCount { get; private set; }

        private void Awake() => AwakeCount++;
        private void OnEnable() => EnableCount++;
    }
}
