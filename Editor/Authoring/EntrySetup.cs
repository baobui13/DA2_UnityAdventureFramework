using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    internal static class EntrySetup
    {
        internal static void Populate(SceneId id, Setup2DMode mode)
        {
            var root = new GameObject("Gameplay");
            root.SetActive(false);
            var entry = new GameObject("Adventure Scene Entry").AddComponent<AdventureSceneEntry>();
            entry.InitializeTemplate(id, root);
            if (mode != Setup2DMode.Minimal)
                return;

            var device = new GameObject("Main Camera");
            device.transform.SetParent(root.transform, false);
            device.transform.localPosition = Vector3.back * 10;
            var camera = device.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 5;
            var listener = device.AddComponent<AudioListener>();

            using var serialized = new SerializedObject(entry);
            var bindings = serialized.FindProperty("bindings");
            bindings.arraySize = 2;
            bindings.GetArrayElementAtIndex(0).objectReferenceValue = camera;
            bindings.GetArrayElementAtIndex(1).objectReferenceValue = listener;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AdventureSceneContent.GetStagedCamera(entry);
        }
    }
}
