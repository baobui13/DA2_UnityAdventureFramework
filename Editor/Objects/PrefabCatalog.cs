using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal readonly struct PrefabRef
    {
        public string AssetGuid { get; }

        public PrefabRef(string assetGuid) => AssetGuid = assetGuid;
    }

    internal static class PrefabCatalog
    {
        public static IReadOnlyList<(PrefabRef Reference, string Path)> Read(string folder = "Assets")
        {
            if (!SceneCatalog.IsValidFolder(folder))
                return Array.Empty<(PrefabRef, string)>();

            return AssetDatabase.FindAssets("t:Prefab", new[] { folder }).Distinct(StringComparer.Ordinal)
                .Select(guid => new PrefabRef(guid))
                .Select(reference => (Reference: reference, Path: GetPath(reference)))
                .Where(item => !string.IsNullOrEmpty(item.Path) && Resolve(item.Reference))
                .OrderBy(item => item.Path, StringComparer.Ordinal).ToArray();
        }

        public static PrefabRef GetReference(GameObject asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            var reference = new PrefabRef(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets));
            if (!asset || Resolve(reference) != asset)
                throw new InvalidOperationException("Choose a prefab asset from the Project window.");

            return reference;
        }

        public static GameObject Resolve(PrefabRef reference)
        {
            string path = GetPath(reference);
            if (string.IsNullOrEmpty(path))
                return null;

            var asset = AssetDatabase.LoadMainAssetAtPath(path) as GameObject;
            return asset && PrefabUtility.GetPrefabAssetType(asset) is PrefabAssetType.Regular or PrefabAssetType.Variant
                ? asset : null;
        }

        private static string GetPath(PrefabRef reference)
        {
            if (!Guid.TryParseExact(reference.AssetGuid, "N", out var guid) || guid == Guid.Empty)
                return null;

            string canonical = guid.ToString("N");
            string path = AssetDatabase.GUIDToAssetPath(canonical);
            return path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
                AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == canonical ? path : null;
        }
    }
}
