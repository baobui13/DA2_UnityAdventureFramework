using System.Collections.Generic;

namespace DA2.AdventureFramework.Editor
{
    // Retain the existing enum values because Canvas scene nodes serialize them.
    internal enum SceneStatus { Available, OutsideScope, Missing }
    internal enum SceneOpenStatus { Unloaded, Loaded }

    internal readonly struct SceneInfo
    {
        public string UnityGuid { get; }
        public string Path { get; }
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public SceneStatus ScopeStatus { get; }
        public SceneOpenStatus OpenStatus { get; }
        public string Guid => UnityGuid;
        public SceneStatus Status => ScopeStatus;

        public SceneInfo(string unityGuid, string path, SceneStatus scopeStatus, SceneOpenStatus openStatus)
        {
            UnityGuid = unityGuid;
            Path = path;
            ScopeStatus = scopeStatus;
            OpenStatus = openStatus;
        }
    }

    internal interface ISceneCatalog
    {
        SceneInfo Resolve(string unityGuid, string scope);
        SceneCatalogSnapshot Read(string scope, IEnumerable<string> includeGuids);
    }

    internal sealed class SceneCatalogSnapshot
    {
        public int Revision { get; }
        public IReadOnlyList<SceneInfo> Scenes { get; }

        public SceneCatalogSnapshot(int revision, IReadOnlyList<SceneInfo> scenes)
        {
            Revision = revision;
            Scenes = scenes;
        }
    }
}
