using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor
{
    internal static class SceneAssetCommands
    {
        private static readonly char[] PortableInvalidCharacters = "<>:\\|?*\"".ToCharArray();

        public static string CreateNumbered(string folder)
        {
            EnsureAuthoringMode();
            if (!SceneCatalog.IsValidFolder(folder))
                throw new InvalidOperationException("Choose a folder under Assets first.");

            var filenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.EnumerateFiles(folder))
                filenames.Add(Path.GetFileName(path));

            for (int index = 1; ; index++)
            {
                string name = FormattableString.Invariant($"scene{index}");
                string filename = name + ".unity";
                if (!filenames.Contains(filename) && !AssetDatabase.LoadMainAssetAtPath($"{folder}/{filename}"))
                    return Create(folder, name);
            }
        }

        public static string Create(string folder, string name)
        {
            EnsureAuthoringMode();
            if (!SceneCatalog.IsValidFolder(folder))
                throw new InvalidOperationException("Choose a folder under Assets first.");

            string path = $"{folder}/{ValidateName(name)}.unity";
            if (File.Exists(path) || AssetDatabase.LoadMainAssetAtPath(path))
                throw new InvalidOperationException($"A scene already exists at {path}.");

            Scene previous = SceneManager.GetActiveScene();
            Scene created = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                if (!EditorSceneManager.SaveScene(created, path))
                    throw new InvalidOperationException($"Unity could not save {path}.");

                string guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                if (string.IsNullOrEmpty(guid))
                {
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
                }

                if (string.IsNullOrEmpty(guid))
                    throw new InvalidOperationException($"Saved {path}, but Unity has not assigned an asset GUID yet.");

                return guid;
            }
            finally
            {
                if (previous.IsValid() && previous.isLoaded)
                    SceneManager.SetActiveScene(previous);

                if (created.IsValid() && created.isLoaded)
                    EditorSceneManager.CloseScene(created, true);
            }
        }

        public static void Rename(SceneInfo info, string name)
        {
            EnsureAuthoringMode();
            name = ValidateName(name);
            if (string.Equals(info.Name, name, StringComparison.Ordinal))
                return;

            Scene scene = SceneManager.GetSceneByPath(info.Path);
            if (scene.IsValid() && scene.isDirty)
                throw new InvalidOperationException("Save the open scene before renaming it.");

            string error = AssetDatabase.RenameAsset(info.Path, name);
            if (!string.IsNullOrEmpty(error))
                throw new InvalidOperationException(error);
        }

        public static void Open(SceneInfo info)
        {
            EnsureAuthoringMode();
            Scene scene = SceneManager.GetSceneByPath(info.Path);
            if (!scene.IsValid() || !scene.isLoaded)
                scene = EditorSceneManager.OpenScene(info.Path, OpenSceneMode.Additive);

            SceneManager.SetActiveScene(scene);
        }

        public static bool MoveToTrash(SceneInfo info)
        {
            EnsureAuthoringMode();
            Scene scene = SceneManager.GetSceneByPath(info.Path);
            if (scene.IsValid() && scene.isLoaded)
            {
                if (SceneManager.loadedSceneCount <= 1)
                    throw new InvalidOperationException("Open another scene before deleting the last loaded scene.");

                if (scene.isDirty && !EditorSceneManager.SaveModifiedScenesIfUserWantsTo(new[] { scene }))
                    return false;

                if (!EditorSceneManager.CloseScene(scene, true))
                    throw new InvalidOperationException("Unity could not close the scene.");
            }

            if (!AssetDatabase.MoveAssetToTrash(info.Path))
                throw new InvalidOperationException($"Unity could not move {info.Path} to the trash.");

            return true;
        }

        private static string ValidateName(string name)
        {
            name = name.Trim();
            if (name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                name = name[..^6].TrimEnd();

            if (name.Length == 0 || name[0] == '.' || name[^1] == '.'
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || name.IndexOfAny(PortableInvalidCharacters) >= 0)
            {
                throw new InvalidOperationException("Enter a valid scene name without a folder path.");
            }

            return name;
        }

        private static void EnsureAuthoringMode()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Scene authoring is available in Edit Mode.");
        }
    }
}
