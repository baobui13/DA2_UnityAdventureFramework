using System;
using System.Collections.Generic;
using UnityEditor;

namespace DA2.AdventureFramework.Editor
{
    internal static class AudioValidation
    {
        internal static IReadOnlyDictionary<string, AudioCue> Check(AudioLibrary library, HashSet<SceneId> scenes,
            ValidationReport report)
        {
            var cues = new Dictionary<string, AudioCue>(StringComparer.Ordinal);
            if (!library)
                return cues;

            string path = AssetDatabase.GetAssetPath(library);
            foreach (var cue in library.Cues)
            {
                string id = cue?.CueId;
                if (string.IsNullOrWhiteSpace(id) || !cues.TryAdd(id, cue))
                {
                    report.Error("AUDIO_CUE_ID", "Audio", id, path, "Give each cue a unique nonempty ID.");
                    continue;
                }

                if (!Enum.IsDefined(typeof(AudioCategory), cue.Category) || !InRange(cue.Gain, 0, 1) ||
                    (cue.Category == AudioCategory.Sfx ? cue.Loop : cue.Spatial))
                    report.Error("AUDIO_CUE_INVALID", "Audio", id, path, "Use a valid category and gain. Only SFX can be spatial, and only Music and Ambience can loop.");

                if (!cue.Clip)
                    report.Add(new AdventureDiagnostic("AUDIO_CLIP_MISSING", cue.Optional ? AdventureSeverity.Warning : AdventureSeverity.Error,
                        $"Assign an AudioClip to '{id}'.", report.GameId, "Audio", id, path, "Select the cue in the Audio Library and assign a clip."));
                else if (!EditorUtility.IsPersistent(cue.Clip) || cue.Clip.samples <= 0 || cue.Clip.channels <= 0)
                    report.Error("AUDIO_CLIP_INVALID", "Audio", id, path, "Use an imported, nonempty AudioClip.");
            }

            var seen = new HashSet<SceneId>();
            foreach (var profile in library.Profiles)
            {
                if (profile == null || !scenes.Contains(profile.SceneId) || !seen.Add(profile.SceneId))
                {
                    report.Error("AUDIO_PROFILE_SCENE", "Audio", profile?.SceneId.ToString(), path,
                        "Use one audio profile per registered Scene ID.");
                    continue;
                }

                CheckChannel(profile.Music, AudioCategory.Music, profile.SceneId);
                CheckChannel(profile.Ambience, AudioCategory.Ambience, profile.SceneId);
                if (!InRange(profile.AmbienceGain, 0, 1) || !InRange(profile.AmbiencePan, -1, 1))
                    report.Error("AUDIO_PROFILE_GAIN", "Audio", profile.SceneId.ToString(), path,
                        "Use an ambience gain from 0 to 1 and pan from -1 to 1.");
            }

            var parameters = new HashSet<(UnityEngine.Audio.AudioMixer, string)>();
            foreach (AudioCategory category in Enum.GetValues(typeof(AudioCategory)))
            {
                var route = library.Route(category);
                if (!route.group)
                    continue;
                var mixer = route.group.audioMixer;
                string parameter = route.volumeParameter;
                if (string.IsNullOrWhiteSpace(parameter) || !mixer.GetFloat(parameter, out _))
                    report.Add(new AdventureDiagnostic("AUDIO_MIXER_PARAMETER", AdventureSeverity.Warning,
                        $"{category} will use source gain. Expose the assigned group's volume and enter its parameter name.",
                        report.GameId, "Audio", category.ToString(), AssetDatabase.GetAssetPath(mixer),
                        "Expose the routed volume in the Audio Mixer and enter its name in the Audio Library."));
                else if (!parameters.Add((mixer, parameter)))
                    report.Error("AUDIO_MIXER_PARAMETER_SHARED", "Audio", category.ToString(), path,
                        "Assign a separate exposed volume parameter to each routed category.");
            }
            return cues;

            void CheckChannel(string id, AudioCategory category, SceneId scene)
            {
                if (!string.IsNullOrEmpty(id) && (!cues.TryGetValue(id, out var cue) || cue.Category != category))
                    report.Error("AUDIO_PROFILE_CUE", "Audio", scene.ToString(), path,
                        $"'{id}' must identify a {category} cue in this library.");
            }
        }

        private static bool InRange(float value, float min, float max) => value >= min && value <= max;
    }
}
