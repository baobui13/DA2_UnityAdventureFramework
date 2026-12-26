using System;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace DA2.AdventureFramework.Editor
{
    [CustomEditor(typeof(AudioLibrary))]
    internal sealed class AudioLibraryInspector : UnityEditor.Editor
    {
        private static readonly Type PreviewType = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
        private static readonly MethodInfo Play = PreviewType?.GetMethod("PlayPreviewClip",
            new[] { typeof(AudioClip), typeof(int), typeof(bool) });
        private static readonly MethodInfo Stop = PreviewType?.GetMethod("StopAllPreviewClips", Type.EmptyTypes);
        private static AudioLibraryInspector owner;
        internal bool OwnsPreview => owner == this;

        internal static void SelectProfile(AudioLibrary library, SceneId id)
        {
            using var data = new SerializedObject(library);
            var profiles = data.FindProperty("profiles");
            profiles.isExpanded = true;
            for (int i = 0; i < library.Profiles.Count; i++)
                profiles.GetArrayElementAtIndex(i).isExpanded = id.IsValid && library.Profiles[i]?.SceneId == id;
            Selection.activeObject = library;
            EditorGUIUtility.PingObject(library);
        }

        private void OnEnable()
        {
            AssemblyReloadEvents.beforeAssemblyReload += StopPreview;
            EditorApplication.playModeStateChanged += OnPlayModeChange;
            Selection.selectionChanged += StopPreview;
        }

        private void OnDisable()
        {
            StopPreview();
            AssemblyReloadEvents.beforeAssemblyReload -= StopPreview;
            EditorApplication.playModeStateChanged -= OnPlayModeChange;
            Selection.selectionChanged -= StopPreview;
        }

        public override void OnInspectorGUI()
        {
            EditorGUI.BeginChangeCheck();
            DrawDefaultInspector();
            if (EditorGUI.EndChangeCheck())
                StopPreview();

            if (Play == null || Stop == null)
            {
                EditorGUILayout.HelpBox("Preview via the AudioClip Inspector in this Unity version.", MessageType.Info);
                return;
            }

            foreach (var cue in ((AudioLibrary)target).Cues)
            {
                if (cue == null)
                    continue;
                using (new EditorGUI.DisabledScope(!cue.Clip || EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button($"Preview {cue.CueId}"))
                        StartPreview(cue.Clip);
            }
            using (new EditorGUI.DisabledScope(!OwnsPreview))
                if (GUILayout.Button("Stop Preview"))
                    StopPreview();
        }

        internal void StartPreview(AudioClip clip)
        {
            if (!clip || Play == null || Stop == null || EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (owner)
                owner.StopPreview();
            try
            {
                Play.Invoke(null, new object[] { clip, 0, false });
                owner = this;
            }
            catch (TargetInvocationException error)
            {
                Debug.LogWarning($"[AUDIO_PREVIEW_UNAVAILABLE] {error.InnerException?.Message ?? error.Message}", target);
            }
        }

        internal void StopPreview()
        {
            if (!OwnsPreview)
                return;
            owner = null;
            try { Stop.Invoke(null, null); }
            catch (TargetInvocationException error)
            {
                Debug.LogWarning($"[AUDIO_PREVIEW_UNAVAILABLE] {error.InnerException?.Message ?? error.Message}", target);
            }
        }

        private void OnPlayModeChange(PlayModeStateChange _) => StopPreview();
    }
}
