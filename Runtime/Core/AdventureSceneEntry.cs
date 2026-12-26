using System;
using System.Collections.Generic;
using UnityEngine;

namespace DA2.AdventureFramework
{
    [Serializable]
    public sealed class DestinationPoint
    {
        [SerializeField] private string id;
        [SerializeField] private string label;
        [SerializeField] private Transform cameraAnchor;
        [SerializeField] private Transform spawnAnchor;

        public string Id => id;
        public string Label => label;
        public Transform CameraAnchor => cameraAnchor;
        public Transform SpawnAnchor => spawnAnchor;
    }

    [DisallowMultipleComponent]
    public sealed class AdventureSceneEntry : MonoBehaviour
    {
        [SerializeField] private SceneId sceneId;
        [SerializeField] private GameObject gameplayRoot;

        [SerializeField] private Component[] bindings = Array.Empty<Component>();

        [SerializeField] private Transform playerRoot;
        [SerializeField] private DestinationPoint[] points = Array.Empty<DestinationPoint>();

        public Transform PlayerRoot => playerRoot;
        public IReadOnlyList<DestinationPoint> Points => points ?? Array.Empty<DestinationPoint>();

        internal string PlayerError(Transform camera)
        {
            if (!playerRoot) return null;
            return !BelowRoot(playerRoot) || (camera && playerRoot.IsChildOf(camera))
                ? "playerRoot must be below Gameplay Root and outside the camera hierarchy." : null;
        }

        private bool BelowRoot(Transform item) => item && gameplayRoot && item.gameObject.scene == gameObject.scene &&
            item != gameplayRoot.transform && item.IsChildOf(gameplayRoot.transform);

        internal string PointError(int index, Transform camera)
        {
            var point = Points[index];
            if (string.IsNullOrWhiteSpace(point?.Id)) return "id is required.";
            for (int i = 0; i < Points.Count; i++)
                if (i != index && Points[i]?.Id == point.Id) return "id is duplicated.";

            bool Valid(Transform anchor) => BelowRoot(anchor) && camera && !anchor.IsChildOf(camera) &&
                (!playerRoot || !anchor.IsChildOf(playerRoot));
            if (!Valid(point.CameraAnchor)) return "cameraAnchor must be under Gameplay Root, outside camera and player.";
            if ((playerRoot || point.SpawnAnchor) && !Valid(point.SpawnAnchor))
                return "spawnAnchor must be under Gameplay Root, outside camera and player.";
            return null;
        }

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
