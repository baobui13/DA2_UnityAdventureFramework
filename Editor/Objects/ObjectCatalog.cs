using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    // A closed scene retains its last observed projection until Unity can read it again.
    internal sealed class ObjectCatalog
    {
        public IEnumerable<ObjectGraphNode> KnownNodes => observed.Values.SelectMany(group => group);

        private readonly Dictionary<string, IReadOnlyList<GameObject>> loaded = new();
        private readonly Dictionary<string, IReadOnlyList<ObjectGraphNode>> observed = new();

        internal static IEnumerable<IGrouping<string, ObjectBinding>> Bindings(Scene scene) =>
            scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<ObjectBinding>(true))
                .Where(binding => !string.IsNullOrEmpty(binding.TargetId))
                .GroupBy(binding => binding.TargetId, System.StringComparer.OrdinalIgnoreCase);

        public void Invalidate() => loaded.Clear();

        public void Invalidate(Scene scene)
        {
            if (scene.IsValid())
                loaded.Remove(AssetDatabase.AssetPathToGUID(scene.path));
        }

        public void Clear()
        {
            loaded.Clear();
            observed.Clear();
        }

        public IReadOnlyDictionary<string, IReadOnlyList<ObjectGraphNode>> Project(CanvasWorkspace workspace)
        {
            var previous = observed.Values.SelectMany(nodes => nodes)
                .Where(node => node.Target).GroupBy(node => node.Target)
                .ToDictionary(group => group.Key, group => group.First());
            var visible = new Dictionary<string, IReadOnlyList<ObjectGraphNode>>();
            var live = new HashSet<string>();
            var moved = new HashSet<ObjectGraphNode>();
            var closed = new List<SceneNode>();
            var current = new Dictionary<SceneNode, GameObject[]>();

            foreach (var node in workspace.Nodes)
            {
                if (node.Status != SceneStatus.Available)
                    continue;
                var scene = SceneManager.GetSceneByPath(node.AssetPath);
                if (!SceneCatalog.IsLoadedScene(scene))
                {
                    loaded.Remove(node.SceneGuid);
                    closed.Add(node);
                    continue;
                }

                if (!loaded.TryGetValue(node.SceneGuid, out var objects))
                {
                    objects = ObjectAuthoring.ReadGameplayObjects(scene, workspace.Game);
                    loaded[node.SceneGuid] = objects;
                }
                current.Add(node, objects.Where(item => item && item.scene == scene).ToArray());
            }

            var conflicts = workspace.Game
                ? ObjectAuthoring.ListLoadedIdentities(workspace.Game)
                    .GroupBy(identity => identity.InstanceId, System.StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1).Select(group => group.Key)
                    .ToHashSet(System.StringComparer.OrdinalIgnoreCase)
                : null;
            foreach (var (node, objects) in current)
            {
                var projection = ObjectGraphNode.Build(workspace, node.SceneGuid, objects, conflicts, previous);
                observed[node.SceneGuid] = projection;
                foreach (var child in projection)
                {
                    if (!string.IsNullOrEmpty(child.NodeId))
                        live.Add(child.NodeId);
                    if (previous.TryGetValue(child.Target, out var prior) && prior.SceneGuid != child.SceneGuid)
                        moved.Add(prior);
                }
                if (!node.Collapsed && !workspace.IsHidden(node.SceneGuid))
                    visible.Add(node.SceneGuid, projection);
            }

            foreach (var node in closed)
            {
                if (observed.TryGetValue(node.SceneGuid, out var cached) &&
                    cached.Any(moved.Contains))
                {
                    cached = cached.Where(child => !moved.Contains(child)).ToArray();
                    observed[node.SceneGuid] = cached;
                }
                if (!node.Collapsed && !workspace.IsHidden(node.SceneGuid))
                    visible.Add(node.SceneGuid, cached?.Where(child => !live.Contains(child.NodeId))
                        .Select(child => child.AsUnloaded(workspace)).ToArray()
                        ?? System.Array.Empty<ObjectGraphNode>());
            }
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
                AssetDatabase.SaveAssetIfDirty(workspace);

            return visible;
        }
    }
}
