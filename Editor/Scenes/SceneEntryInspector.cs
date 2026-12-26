using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    [CustomEditor(typeof(AdventureSceneEntry))]
    internal sealed class SceneEntryInspector : UnityEditor.Editor
    {
        private ReorderableList list;

        internal static SerializedProperty AddPoint(SerializedProperty points)
        {
            int index = points.arraySize++;
            var point = points.GetArrayElementAtIndex(index);
            point.FindPropertyRelative("id").stringValue = RuleAuthoring.NewId();
            point.FindPropertyRelative("label").stringValue = "Point " + (index + 1);
            point.FindPropertyRelative("cameraAnchor").objectReferenceValue = null;
            point.FindPropertyRelative("spawnAnchor").objectReferenceValue = null;
            return point;
        }

        private void OnEnable()
        {
            var points = serializedObject.FindProperty("points");
            float line = EditorGUIUtility.singleLineHeight + 2;
            list = new ReorderableList(serializedObject, points)
            {
                drawHeaderCallback = rect => EditorGUI.LabelField(rect, "Destination Points"),
                elementHeight = line * 4 + 4,
                onAddCallback = view => { AddPoint(points); view.index = points.arraySize - 1; },
                drawElementCallback = (rect, index, active, focused) =>
                {
                    var point = points.GetArrayElementAtIndex(index);
                    rect.height = line - 2;
                    EditorGUI.LabelField(rect, "ID", point.FindPropertyRelative("id").stringValue);
                    foreach (var field in new[] { "label", "cameraAnchor", "spawnAnchor" })
                    {
                        rect.y += line;
                        EditorGUI.PropertyField(rect, point.FindPropertyRelative(field));
                    }
                }
            };
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, "m_Script", "points");
            list.DoLayoutList();
            serializedObject.ApplyModifiedProperties();
            var entry = (AdventureSceneEntry)target;
            var camera = entry.GameplayRoot ? entry.GameplayRoot.GetComponentsInChildren<Camera>(true)
                .FirstOrDefault(c => c.enabled) : null;
            var view = camera ? camera.transform : null;
            if (entry.PlayerError(view) is string error) EditorGUILayout.HelpBox(error, MessageType.Error);
            for (int i = 0; i < entry.Points.Count; i++)
                if (entry.PointError(i, view) is string issue)
                    EditorGUILayout.HelpBox($"Point {i + 1} · {issue}", MessageType.Error);
        }
    }
}
