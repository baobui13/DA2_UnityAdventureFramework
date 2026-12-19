using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

namespace DA2.AdventureFramework
{
    public enum AudioCategory { Music, Ambience, Sfx }

    [Serializable]
    public sealed class AudioCue
    {
        [SerializeField] private string cueId;
        [SerializeField] private AudioCategory category;
        [SerializeField] private AudioClip clip;
        [SerializeField, Range(0, 1)] private float gain = 1;
        [SerializeField] private int priority;
        [SerializeField] private bool loop;
        [SerializeField] private bool optional;
        [SerializeField] private bool spatial;

        public string CueId => cueId;
        public AudioCategory Category => category;
        public AudioClip Clip => clip;
        public float Gain => gain;
        public int Priority => priority;
        public bool Loop => loop;
        public bool Optional => optional;
        public bool Spatial => spatial;

        public AudioCue(string cueId, AudioCategory category, AudioClip clip, float gain = 1,
            int priority = 0, bool loop = false, bool optional = false, bool spatial = false)
        {
            this.cueId = cueId;
            this.category = category;
            this.clip = clip;
            this.gain = gain;
            this.priority = priority;
            this.loop = loop;
            this.optional = optional;
            this.spatial = spatial;
        }
    }

    [Serializable]
    public sealed class SceneAudioProfile
    {
        [SerializeField] private SceneId sceneId;
        [SerializeField] private string music;
        [SerializeField] private string ambience;
        [SerializeField, Range(0, 1)] private float ambienceGain = 1;
        [SerializeField, Range(-1, 1)] private float ambiencePan;

        public SceneId SceneId => sceneId;
        public string Music => music;
        public string Ambience => ambience;
        public float AmbienceGain => ambienceGain;
        public float AmbiencePan => ambiencePan;

        public SceneAudioProfile(SceneId sceneId, string music, string ambience = null,
            float ambienceGain = 1, float ambiencePan = 0)
        {
            this.sceneId = sceneId;
            this.music = music;
            this.ambience = ambience;
            this.ambienceGain = ambienceGain;
            this.ambiencePan = ambiencePan;
        }
    }

    [CreateAssetMenu(menuName = "Adventure Framework/Audio Library")]
    public sealed class AudioLibrary : ScriptableObject
    {
        [SerializeField] private AudioCue[] cues = Array.Empty<AudioCue>();
        [SerializeField] private SceneAudioProfile[] profiles = Array.Empty<SceneAudioProfile>();
        [SerializeField] private MixerRoute musicMixer;
        [SerializeField] private MixerRoute ambienceMixer;
        [SerializeField] private MixerRoute sfxMixer;

        public IReadOnlyList<AudioCue> Cues => Array.AsReadOnly(cues);
        public IReadOnlyList<SceneAudioProfile> Profiles => Array.AsReadOnly(profiles);

        internal MixerRoute Route(AudioCategory category) => category switch
        {
            AudioCategory.Music => musicMixer,
            AudioCategory.Ambience => ambienceMixer,
            AudioCategory.Sfx => sfxMixer,
            _ => throw new ArgumentOutOfRangeException(nameof(category))
        };

        [Serializable]
        internal struct MixerRoute
        {
            [SerializeField] internal AudioMixerGroup group;
            [SerializeField] internal string volumeParameter;
        }
    }
}
