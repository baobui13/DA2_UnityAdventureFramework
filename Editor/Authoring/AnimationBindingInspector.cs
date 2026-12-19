using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor
{
    [CustomEditor(typeof(AnimationBinding))]
    internal sealed class AnimationBindingInspector : UnityEditor.Editor
    {
        private AnimationModeDriver driver;
        private AnimationClip clip;
        private Slider scrubber;
        private DropdownField choices;
        private Button stop;
        private HelpBox notice;

        public override VisualElement CreateInspectorGUI()
        {
            var binding = (AnimationBinding)target;
            var root = new VisualElement();
            root.Add(new Label($"Target ID  {binding.TargetId}"));
            foreach (string property in new[] { "animator", "layer", "stateMap", "cueMap", "timeoutSeconds" })
                root.Add(new PropertyField(serializedObject.FindProperty(property)));

            var diagnostics = new VisualElement();
            choices = new DropdownField("Preview clip");
            scrubber = new Slider("Time (seconds)", 0, 0);
            scrubber.SetEnabled(false);
            stop = new Button(StopPreview) { text = "Stop Preview" };
            stop.SetEnabled(false);
            notice = new HelpBox("Preview samples the selected clip in the Scene view.", HelpBoxMessageType.Info);
            root.Add(diagnostics);
            root.Add(choices);
            root.Add(scrubber);
            root.Add(stop);
            root.Add(notice);

            void Refresh()
            {
                StopPreview();
                diagnostics.Clear();
                var identity = binding.GetComponent<AdventureObjectIdentity>();
                var visual = binding.transform.root.GetComponentsInChildren<ObjectStateBinding>(true)
                    .FirstOrDefault(candidate => string.Equals(candidate.TargetId, binding.TargetId,
                        StringComparison.OrdinalIgnoreCase));
                var definition = identity && ObjectAuthoring.IsValidId(identity.InstanceId) && identity.AuthoredDefaults.State.IsValid
                    ? new ObjectStateDefinition(identity.InstanceId, identity.AuthoredDefaults.State,
                        visual ? visual.PresentationMap.Select(entry => entry.State).Where(key => key.IsValid).Distinct()
                            : Array.Empty<ObjectStateKey>())
                    : null;
                AnimationBindingValidation.Check(binding, definition, (_, severity, message) =>
                    diagnostics.Add(new HelpBox(message, severity == AdventureSeverity.Warning
                        ? HelpBoxMessageType.Warning : HelpBoxMessageType.Error)));

                var states = AnimationBindingValidation.ReadStates(binding, out _);
                var paths = binding.StateMap.Select(entry => entry.StatePath)
                    .Concat(binding.CueMap.Select(entry => entry.StatePath))
                    .Where(path => !string.IsNullOrEmpty(path) && states.TryGetValue(path, out var motion) && motion is AnimationClip)
                    .Distinct().ToList();
                choices.choices = paths;
                choices.SetValueWithoutNotify(string.Empty);
                choices.SetEnabled(paths.Count > 0 && binding.OwnsAnimator && !EditorUtility.IsPersistent(binding));
            }

            choices.RegisterValueChangedCallback(evt =>
            {
                if (string.IsNullOrEmpty(evt.newValue))
                {
                    StopPreview();
                    return;
                }
                var states = AnimationBindingValidation.ReadStates(binding, out _);
                if (!states.TryGetValue(evt.newValue, out var motion) || motion is not AnimationClip selected)
                    return;
                if (BeginPreview(selected))
                    choices.SetValueWithoutNotify(evt.newValue);
            });
            scrubber.RegisterValueChangedCallback(evt => Sample(evt.newValue));
            root.TrackSerializedObjectValue(serializedObject, _ => Refresh());
            root.RegisterCallback<DetachFromPanelEvent>(_ => StopPreview());
            Refresh();
            return root;
        }

        internal bool BeginPreview(AnimationClip selected)
        {
            StopPreview();
            if (!selected || target is not AnimationBinding binding || !binding.OwnsAnimator ||
                EditorUtility.IsPersistent(binding) || !binding.Animator.runtimeAnimatorController)
                return false;
            if (AnimationMode.InAnimationMode() || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                notice.text = "Exit the current animation preview or Play Mode before previewing this clip.";
                return false;
            }
            if (!binding.Animator.gameObject.activeInHierarchy)
            {
                notice.text = "Activate the Object and its parents to see the sampled pose in the Scene view.";
                return false;
            }

            notice.text = "Scrub the clip in the Scene view. Stop Preview restores the scene pose.";
            driver = CreateInstance<AnimationModeDriver>();
            driver.hideFlags = HideFlags.HideAndDontSave;
            clip = selected;
            scrubber.highValue = clip.length;
            scrubber.SetValueWithoutNotify(0);
            try
            {
                AnimationMode.StartAnimationMode(driver);
                scrubber.SetEnabled(true);
                stop.SetEnabled(true);
                Sample(0);
                return true;
            }
            catch
            {
                StopPreview();
                throw;
            }
        }

        internal void Sample(float time)
        {
            if (!driver || !AnimationMode.InAnimationMode(driver) || !clip ||
                target is not AnimationBinding binding || !binding || !binding.OwnsAnimator ||
                !binding.Animator.runtimeAnimatorController)
            {
                StopPreview();
                return;
            }

            try
            {
                AnimationMode.BeginSampling();
                try { AnimationMode.SampleAnimationClip(binding.Animator.gameObject, clip, time); }
                finally { AnimationMode.EndSampling(); }
                SceneView.RepaintAll();
            }
            catch
            {
                StopPreview();
                throw;
            }
        }

        private void OnEnable()
        {
            AssemblyReloadEvents.beforeAssemblyReload += StopPreview;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneClosing += OnSceneClosing;
            PrefabStage.prefabSaving += OnPrefabSaving;
            Selection.selectionChanged += StopPreview;
        }

        private void OnDisable()
        {
            StopPreview();
            AssemblyReloadEvents.beforeAssemblyReload -= StopPreview;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            EditorSceneManager.sceneClosing -= OnSceneClosing;
            PrefabStage.prefabSaving -= OnPrefabSaving;
            Selection.selectionChanged -= StopPreview;
        }

        private void OnPlayModeChanged(PlayModeStateChange _) => StopPreview();
        private void OnSceneSaving(Scene _, string path) => StopPreview();
        private void OnSceneClosing(Scene _, bool removingScene) => StopPreview();
        private void OnPrefabSaving(GameObject _) => StopPreview();

        private void StopPreview()
        {
            if (driver)
            {
                AnimationMode.StopAnimationMode(driver);
                DestroyImmediate(driver);
                driver = null;
                SceneView.RepaintAll();
            }
            clip = null;
            choices?.SetValueWithoutNotify(string.Empty);
            scrubber?.SetEnabled(false);
            stop?.SetEnabled(false);
            if (notice != null)
                notice.text = "Preview samples the selected clip in the Scene view.";
        }
    }
}
