using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [DisallowMultipleComponent]
    public sealed class AdventureSceneEntry : MonoBehaviour
    {
        [SerializeField] private SceneId sceneId;
        [SerializeField] private GameObject gameplayRoot;

        [SerializeField] private Component[] bindings = Array.Empty<Component>();

        public SceneId SceneId => sceneId;
        public GameObject GameplayRoot => gameplayRoot;
        public IReadOnlyList<Component> Bindings => Array.AsReadOnly(bindings ?? Array.Empty<Component>());

        public void InitializeTemplate(SceneId id, GameObject root)
        {
            if (sceneId.IsValid || !id.IsValid || !root || root == gameObject || root.scene != gameObject.scene)
                throw new System.InvalidOperationException("Initialize a new entry with a scene ID and a separate root in the same scene.");

            sceneId = id;
            gameplayRoot = root;
        }
    }
}
