using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework
{
    public enum AudioVolume { Music, Ambience, Sfx, Master }

    public sealed class AdventureAudio
    {
        internal const int VoiceCapacity = 16;
        internal const float FadeSeconds = .35f;
        private readonly GameObject root;
        private readonly AudioLibrary library;
        private readonly string preferencePrefix;
        private readonly Dictionary<string, AudioCue> cues = new(StringComparer.Ordinal);
        private readonly Dictionary<SceneId, SceneAudioProfile> profiles = new();
        private readonly HashSet<(SceneId, string, AudioCategory)> missing = new();
        private readonly Voice[] voices = new Voice[VoiceCapacity];
        private readonly Track music;
        private readonly Track ambience;
        private readonly float[] volumes = new float[4];
        private readonly float[] sourceGains = new float[3];
        private readonly bool[] mixerWarnings = new bool[3];
        private readonly (AudioMixer Mixer, string Parameter)[] mixerOverrides = new (AudioMixer, string)[3];
        private bool gainsDirty = true;
        private bool settingsDirty;
        private bool disposed;
        private SceneId sceneId;
        private long epoch = -1;
        private long sequence;

        internal AdventureAudio(Transform owner, GameId gameId, AudioLibrary library)
        {
            this.library = library;
            preferencePrefix = $"da2.audio.{gameId}.";
            foreach (var cue in library.Cues)
                if (cue != null && !string.IsNullOrWhiteSpace(cue.CueId))
                    cues.TryAdd(cue.CueId, cue);
            foreach (var profile in library.Profiles)
                if (profile != null && profile.SceneId.IsValid)
                    profiles.TryAdd(profile.SceneId, profile);

            for (int i = 0; i < volumes.Length; i++)
                volumes[i] = Unit(PlayerPrefs.GetFloat(Key((AudioVolume)i), 1));
            for (int i = 0; i < sourceGains.Length; i++)
                sourceGains[i] = volumes[i] * volumes[(int)AudioVolume.Master];

            root = new GameObject("Adventure Audio");
            root.transform.SetParent(owner, false);
            music = new Track(Source("Music A", AudioCategory.Music), Source("Music B", AudioCategory.Music));
            ambience = new Track(Source("Ambience A", AudioCategory.Ambience), Source("Ambience B", AudioCategory.Ambience),
                fadeSequentially: true);
            for (int i = 0; i < voices.Length; i++)
                voices[i] = new Voice(Source($"SFX {i + 1}", AudioCategory.Sfx));
        }

        public float GetVolume(AudioVolume control) => volumes[VolumeIndex(control)];

        public void SetVolume(AudioVolume control, float value)
        {
            int index = VolumeIndex(control);
            value = Unit(value);
            if (disposed || volumes[index] == value)
                return;
            volumes[index] = value;
            PlayerPrefs.SetFloat(Key(control), value);
            gainsDirty = settingsDirty = true;
        }

        private static int VolumeIndex(AudioVolume control) => control is >= AudioVolume.Music and <= AudioVolume.Master
            ? (int)control : throw new ArgumentOutOfRangeException(nameof(control));

        private string Key(AudioVolume control) => preferencePrefix + control;
        private static float Unit(float value) => float.IsNaN(value) ? 0 : Mathf.Clamp01(value);

        private AudioSource Source(string name, AudioCategory category)
        {
            var child = new GameObject(name);
            child.transform.SetParent(root.transform, false);
            var source = child.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.dopplerLevel = 0;
            source.outputAudioMixerGroup = library.Route(category).group;
            return source;
        }

        internal void Bind(SceneId scene, long sceneEpoch, bool resetOneShots = false)
        {
            if (resetOneShots || sceneEpoch != epoch)
                ClearVoices(includeGlobal: resetOneShots);
            if (sceneEpoch == epoch && scene == sceneId)
                return;

            sceneId = scene;
            epoch = sceneEpoch;
            profiles.TryGetValue(scene, out var profile);
            music.Select(Resolve(profile?.Music, AudioCategory.Music), 1, 0);
            ambience.Select(Resolve(profile?.Ambience, AudioCategory.Ambience),
                Unit(profile?.AmbienceGain ?? 1), profile?.AmbiencePan ?? 0);
        }

        internal void ClearScene()
        {
            ClearVoices(includeGlobal: true);
            Bind(default, -1);
        }

        internal void Emit(string id, long sceneEpoch, bool global, Transform target)
        {
            if (sceneEpoch != epoch)
                return;
            var cue = Resolve(id, AudioCategory.Sfx);
            if (cue == null)
                return;

            Voice idle = null;
            Voice weakest = null;
            foreach (var voice in voices)
            {
                voice.Reap();
                if (voice.Cue == null)
                {
                    idle = voice;
                    break;
                }
                if (weakest == null || voice.Cue.Priority < weakest.Cue.Priority ||
                    (voice.Cue.Priority == weakest.Cue.Priority && voice.Sequence < weakest.Sequence))
                    weakest = voice;
            }

            if (idle == null && cue.Priority < weakest.Cue.Priority)
            {
                if (Debug.isDebugBuild)
                    Debug.Log($"[AUDIO_POOL_FULL] Scene '{sceneId}', cue '{id}' dropped.", root);
                return;
            }

            var selected = idle ?? weakest;
            var source = selected.Source;
            selected.Stop();
            selected.Cue = cue;
            selected.Global = global;
            selected.Sequence = ++sequence;
            selected.StartFrame = Time.frameCount;
            source.clip = cue.Clip;
            source.loop = false;
            source.spatialBlend = cue.Spatial && !global && target ? 1 : 0;
            source.transform.position = source.spatialBlend > 0 ? target.position : root.transform.position;
            source.volume = Unit(cue.Gain) * sourceGains[(int)AudioCategory.Sfx];
            source.Play();
        }

        private AudioCue Resolve(string id, AudioCategory category)
        {
            if (string.IsNullOrWhiteSpace(id))
                return null;
            if (cues.TryGetValue(id, out var cue) && cue.Category == category && cue.Clip &&
                cue.Clip.loadState != AudioDataLoadState.Failed)
                return cue;
            if (missing.Add((sceneId, id, category)))
                Debug.LogWarning($"[AUDIO_CUE_UNAVAILABLE] Scene '{sceneId}', {category} cue '{id}' has no playable clip.", root);
            return null;
        }

        internal void Tick(float unscaledDelta)
        {
            if (gainsDirty)
                ApplyGains();
            music.Tick(unscaledDelta, sourceGains[(int)AudioCategory.Music]);
            ambience.Tick(unscaledDelta, sourceGains[(int)AudioCategory.Ambience]);
            foreach (var voice in voices)
            {
                voice.Reap();
                if (voice.Cue != null)
                    voice.Source.volume = Unit(voice.Cue.Gain) * sourceGains[(int)AudioCategory.Sfx];
            }
        }

        // Called from the owner's LateUpdate, after Unity has initialized the mixer.
        private void ApplyGains()
        {
            for (int i = 0; i < sourceGains.Length; i++)
            {
                float gain = volumes[i] * volumes[(int)AudioVolume.Master];
                var route = library.Route((AudioCategory)i);
                var mixer = route.group ? route.group.audioMixer : null;
                bool applied = mixer && !string.IsNullOrWhiteSpace(route.volumeParameter) &&
                    mixer.SetFloat(route.volumeParameter, gain <= .0001f ? -80f : 20f * Mathf.Log10(gain));
                sourceGains[i] = applied && gain > 0 ? 1f : gain;
                if (applied)
                    mixerOverrides[i] = (mixer, route.volumeParameter);
                if (mixer && !applied && !mixerWarnings[i])
                {
                    mixerWarnings[i] = true;
                    Debug.LogWarning($"[AUDIO_MIXER_PARAMETER] {(AudioCategory)i}: '{route.volumeParameter}' is unavailable. Using source gain.", root);
                }
            }
            gainsDirty = false;
        }

        private void ClearVoices(bool includeGlobal)
        {
            foreach (var voice in voices)
                if (voice.Cue != null && (includeGlobal || !voice.Global))
                    voice.Stop();
        }

        internal void SaveSettings()
        {
            if (!settingsDirty)
                return;
            PlayerPrefs.Save();
            settingsDirty = false;
        }

        internal void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            SaveSettings();
            if (root)
            {
                root.SetActive(false);
                Object.Destroy(root);
            }
            foreach (var (mixer, parameter) in mixerOverrides)
                if (mixer && !mixer.ClearFloat(parameter))
                    Debug.LogWarning($"[AUDIO_MIXER_PARAMETER] Could not restore '{parameter}' to its snapshot value.", mixer);
        }

        private sealed class Voice
        {
            internal readonly AudioSource Source;
            internal AudioCue Cue;
            internal long Sequence;
            internal bool Global;
            internal int StartFrame;

            internal Voice(AudioSource source) => Source = source;

            internal void Reap()
            {
                if (Cue != null && Time.frameCount > StartFrame && !Source.isPlaying && !AudioListener.pause &&
                    (!Source.clip || Source.clip.loadState != AudioDataLoadState.Loading))
                    Stop();
            }

            internal void Stop()
            {
                Source.Stop();
                Source.clip = null;
                Cue = null;
            }
        }

        private sealed class Track
        {
            private readonly Slot[] slots;
            private readonly bool fadeSequentially;
            private Slot selected;
            private bool splitFade;
            private float elapsed = FadeSeconds;

            internal Track(AudioSource first, AudioSource second, bool fadeSequentially = false)
            {
                slots = new[] { new Slot(first), new Slot(second) };
                this.fadeSequentially = fadeSequentially;
            }

            internal void Select(AudioCue cue, float profileGain, float pan)
            {
                if (selected?.Cue == cue && cue == null)
                    return;
                if (selected?.Cue.CueId != cue?.CueId)
                {
                    Slot next = null;
                    if (cue != null)
                    {
                        foreach (var slot in slots)
                            if (slot.Cue?.CueId == cue.CueId)
                                next = slot;
                        next ??= slots[0].Weight <= slots[1].Weight ? slots[0] : slots[1];
                        if (next.Cue?.CueId != cue.CueId)
                        {
                            next.Stop();
                            next.Cue = cue;
                            if (!fadeSequentially)
                                next.Play();
                        }
                    }
                    selected = next;
                    elapsed = 0;
                    splitFade = false;
                    foreach (var slot in slots)
                    {
                        slot.Start = slot.Weight;
                        if (fadeSequentially && selected != null && slot != selected && slot.Weight > 0)
                            splitFade = true;
                    }
                }

                if (selected != null)
                {
                    selected.ProfileGain = profileGain;
                    selected.Source.panStereo = float.IsNaN(pan) ? 0 : Mathf.Clamp(pan, -1, 1);
                }
            }

            internal void Tick(float delta, float gain)
            {
                elapsed = Mathf.Min(elapsed + delta, FadeSeconds);
                float t = elapsed / FadeSeconds;
                foreach (var slot in slots)
                {
                    if (slot.Cue == null)
                        continue;
                    bool entering = slot == selected;
                    float phase = splitFade ? Mathf.Clamp01(entering ? 2 * t - 1 : 2 * t) : t;
                    if (!entering && phase >= 1)
                    {
                        slot.Stop();
                        continue;
                    }

                    if (entering && phase > 0 && !slot.Source.clip)
                        slot.Play();
                    slot.Weight = Mathf.Lerp(slot.Start, entering ? 1 : 0, phase);
                    slot.Source.volume = slot.Weight * Unit(slot.Cue.Gain) * slot.ProfileGain * gain;
                }
            }

            private sealed class Slot
            {
                internal readonly AudioSource Source;
                internal AudioCue Cue;
                internal float ProfileGain = 1;
                internal float Weight;
                internal float Start;

                internal Slot(AudioSource source) => Source = source;

                internal void Play()
                {
                    Source.clip = Cue.Clip;
                    Source.loop = Cue.Loop;
                    Source.volume = 0;
                    Source.Play();
                }

                internal void Stop()
                {
                    Source.Stop();
                    Source.clip = null;
                    Cue = null;
                    Weight = Start = 0;
                }
            }
        }
    }
}
