using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal enum Setup2DMode { Legacy = 0, Manual = 1, Minimal = 2 }
    internal enum SetupUIMode { Legacy = 0, SelfManaged = 1, Default = 2 }

    internal sealed class GameConfig : ScriptableObject
    {
        [SerializeField] private Setup2DMode setup2D;
        [SerializeField] private SetupUIMode setupUI;
        [SerializeField] private GameId gameId;
        [SerializeField] private SceneId entrySceneId;
        [SerializeField] private List<SceneRegistration> scenes = new();
        [SerializeField] private string displayName;
        [SerializeField] private SceneAsset bootstrapScene;
        [SerializeField] private ContentConfig contentConfig;
        [SerializeField] private int contentVersion = 1;
        [SerializeField] private List<ContentMigrationReference> migrationRefs = new();

        public Setup2DMode Setup2D => setup2D;
        public SetupUIMode SetupUI => setupUI;
        public GameId GameId => gameId;
        public SceneId EntrySceneId => entrySceneId;
        public IReadOnlyList<SceneRegistration> Scenes => scenes.AsReadOnly();
        public string DisplayName => displayName;
        public SceneAsset BootstrapScene => bootstrapScene;
        public ContentConfig ContentConfig => contentConfig;
        public int ContentVersion => contentVersion;
        public IReadOnlyList<ContentMigrationReference> MigrationRefs => migrationRefs.AsReadOnly();

        internal void Initialize(string title, Setup2DMode devices = Setup2DMode.Legacy, SetupUIMode ui = SetupUIMode.Legacy)
        {
            gameId = GameId.New();
            displayName = title;
            setup2D = devices;
            setupUI = ui;
        }

        internal void AssignBootstrap(SceneAsset scene) => bootstrapScene = scene;
        internal void AssignContent(ContentConfig content) => contentConfig = content;

        internal void SetEntry(SceneId id) => entrySceneId = id;

        internal void AssignInitialEntry(SceneRegistration registration)
        {
            AddScene(registration);
            entrySceneId = registration.SceneId;
        }

        internal void AddScene(SceneRegistration registration) => scenes.Add(registration);
        internal void RemoveScene(SceneRegistration registration) => scenes.Remove(registration);
        internal void ReplaceScene(SceneRegistration original, SceneRegistration replacement) =>
            scenes[scenes.IndexOf(original)] = replacement;
    }

    [Serializable]
    internal sealed class SceneRegistration
    {
        [SerializeField] private SceneId sceneId;
        [SerializeField] private string unityGuid;
        [SerializeField] private string displayName;

        public SceneId SceneId => sceneId;
        public string UnityGuid => unityGuid;
        public string DisplayName => displayName;

        public SceneRegistration(SceneId sceneId, string unityGuid, string displayName)
        {
            this.sceneId = sceneId;
            this.unityGuid = unityGuid;
            this.displayName = displayName;
        }
    }

    [Serializable]
    internal sealed class ContentMigrationReference
    {
        [SerializeField] private int fromVersion;
        [SerializeField] private int toVersion;
        [SerializeField] private ScriptableObject migration;

        public int FromVersion => fromVersion;
        public int ToVersion => toVersion;
        public ScriptableObject Migration => migration;
    }
}
