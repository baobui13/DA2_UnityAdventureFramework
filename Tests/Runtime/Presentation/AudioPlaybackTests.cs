using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class AudioPlaybackTests
    {
        private AudioLibrary library;
        private AudioClip first;
        private AudioClip second;
        private GameObject owner;
        private AdventureAudio audio;
        private GameId game;
        private readonly SceneId kitchen = SceneId.New();
        private readonly SceneId garden = SceneId.New();
        private readonly SceneId shed = SceneId.New();

        [SetUp]
        public void SetUp()
        {
            owner = new GameObject("Audio test", typeof(AudioListener));
            game = GameId.New();
            library = ScriptableObject.CreateInstance<AudioLibrary>();
            first = AudioClip.Create("First", 16000 * 5, 1, 16000, false);
            second = AudioClip.Create("Second", 16000 * 5, 1, 16000, false);
            Set("cues", new[]
            {
                new AudioCue("first", AudioCategory.Music, first, loop: true),
                new AudioCue("second", AudioCategory.Music, second, loop: true),
                new AudioCue("firstAmbience", AudioCategory.Ambience, first, loop: true),
                new AudioCue("secondAmbience", AudioCategory.Ambience, second, loop: true),
                new AudioCue("low", AudioCategory.Sfx, first, priority: 2),
                new AudioCue("lowest", AudioCategory.Sfx, second, priority: 1),
                new AudioCue("tied", AudioCategory.Sfx, second, priority: 2),
                new AudioCue("high", AudioCategory.Sfx, second, priority: 3),
                new AudioCue("optional", AudioCategory.Sfx, null, optional: true)
            });
            Set("profiles", new[]
            {
                new SceneAudioProfile(kitchen, "first"),
                new SceneAudioProfile(garden, "first"),
                new SceneAudioProfile(shed, "second")
            });
            audio = new AdventureAudio(owner.transform, game, library);
        }

        [TearDown]
        public void TearDown()
        {
            audio?.Dispose();
            foreach (AudioVolume control in Enum.GetValues(typeof(AudioVolume)))
                PlayerPrefs.DeleteKey($"da2.audio.{game}.{control}");
            PlayerPrefs.Save();
            Object.Destroy(owner);
            Object.Destroy(library);
            Object.Destroy(first);
            Object.Destroy(second);
        }

        [UnityTest]
        public IEnumerator SameMusicKeepsPlayheadAndDifferentMusicCrossfadesThenStops()
        {
            audio.Bind(kitchen, 10);
            audio.Tick(AdventureAudio.FadeSeconds);
            var original = Sources().Single(source => source.clip == first);
            yield return null;
            original.timeSamples = 12000;

            audio.Bind(garden, 11);
            Assert.That(original.isPlaying, Is.True);
            Assert.That(original.timeSamples, Is.GreaterThanOrEqualTo(12000));
            Assert.That(Sources().Count(source => source.clip), Is.EqualTo(1));

            audio.Bind(shed, 12);
            audio.Tick(AdventureAudio.FadeSeconds / 2);
            var incoming = Sources().Single(source => source.clip == second);
            Assert.That(original.volume, Is.EqualTo(.5f).Within(.001f));
            Assert.That(incoming.volume, Is.EqualTo(.5f).Within(.001f));
            Assert.That(incoming.loop, Is.True);

            audio.Bind(kitchen, 13);
            audio.Tick(AdventureAudio.FadeSeconds);
            Assert.That(original.clip, Is.EqualTo(first));
            Assert.That(original.volume, Is.EqualTo(1));
            Assert.That(incoming.clip, Is.Null);

            audio.Bind(SceneId.New(), 14);
            audio.Tick(AdventureAudio.FadeSeconds);
            Assert.That(Sources().All(source => source.clip == null), Is.True);
        }

        [Test]
        public void AmbienceFadesOutBeforeTheNextLoopAndAppliesProfilePan()
        {
            audio.Dispose();
            Set("profiles", new[]
            {
                new SceneAudioProfile(kitchen, null, "firstAmbience", .5f, -.3f),
                new SceneAudioProfile(garden, null, "secondAmbience", .8f, .25f)
            });
            audio = new AdventureAudio(owner.transform, game, library);
            audio.Bind(kitchen, 10);
            audio.Tick(AdventureAudio.FadeSeconds);
            var original = Sources().Single(source => source.clip == first);
            Assert.That(original.volume, Is.EqualTo(.5f));
            Assert.That(original.panStereo, Is.EqualTo(-.3f));

            audio.Bind(garden, 11);
            audio.Tick(AdventureAudio.FadeSeconds / 4);
            Assert.That(original.volume, Is.EqualTo(.25f).Within(.001f));
            Assert.That(Sources().Any(source => source.clip == second), Is.False);
            audio.Tick(AdventureAudio.FadeSeconds / 2);
            var incoming = Sources().Single(source => source.clip == second);
            Assert.That(original.clip, Is.Null);
            Assert.That(incoming.volume, Is.EqualTo(.4f).Within(.001f));
            Assert.That(incoming.panStereo, Is.EqualTo(.25f));
        }

        [UnityTest]
        public IEnumerator PoolDropsLowerPriorityAndReplacesOldestTieThenClearsByEpoch()
        {
            audio.Bind(kitchen, 10);
            for (int i = 0; i < AdventureAudio.VoiceCapacity; i++)
                audio.Emit("low", 10, global: i == 1, target: null);

            var pool = Sources().Where(source => source.name.StartsWith("SFX", StringComparison.Ordinal)).ToArray();
            Assert.That(pool, Has.Length.EqualTo(16));
            Assert.That(pool.All(source => source.clip == first && !source.loop), Is.True);
            audio.Emit("lowest", 10, global: false, target: null);
            Assert.That(pool.All(source => source.clip == first), Is.True);

            audio.Emit("tied", 10, global: false, target: null);
            Assert.That(pool[0].clip, Is.EqualTo(second));
            Assert.That(pool.Skip(1).All(source => source.clip == first), Is.True);
            audio.Emit("high", 10, global: true, target: null);
            Assert.That(pool[1].clip, Is.EqualTo(second));
            Assert.That(pool.Skip(2).All(source => source.clip == first), Is.True);

            LogAssert.Expect(LogType.Warning, "[AUDIO_CUE_UNAVAILABLE] Scene '" + kitchen + "', Sfx cue 'optional' has no playable clip.");
            audio.Emit("optional", 10, global: false, target: null);
            audio.Emit("optional", 10, global: false, target: null);

            audio.Bind(garden, 11);
            audio.Emit("high", 10, global: true, target: null);
            Assert.That(pool.Count(source => source.clip), Is.EqualTo(1));
            audio.Bind(garden, 11, resetOneShots: true);
            Assert.That(pool.All(source => source.clip == null), Is.True);
            yield return null;
        }

        [UnityTest]
        public IEnumerator GainsAreBoundedAndReloadFromPlayerSettings()
        {
            audio.Bind(kitchen, 10);
            audio.SetVolume(AudioVolume.Master, .5f);
            audio.SetVolume(AudioVolume.Music, .4f);
            audio.SetVolume(AudioVolume.Sfx, 9);
            audio.SetVolume(AudioVolume.Ambience, float.NaN);
            audio.Tick(AdventureAudio.FadeSeconds);
            Assert.That(Sources().Single(source => source.clip == first).volume, Is.EqualTo(.2f).Within(.001f));
            audio.SaveSettings();
            audio.Dispose();
            yield return null;

            audio = new AdventureAudio(owner.transform, game, library);
            Assert.That(audio.GetVolume(AudioVolume.Master), Is.EqualTo(.5f));
            Assert.That(audio.GetVolume(AudioVolume.Music), Is.EqualTo(.4f));
            Assert.That(audio.GetVolume(AudioVolume.Sfx), Is.EqualTo(1));
            Assert.That(audio.GetVolume(AudioVolume.Ambience), Is.Zero);
        }

        private AudioSource[] Sources() => owner.GetComponentsInChildren<AudioSource>();

        private void Set(string field, object value) => typeof(AudioLibrary)
            .GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(library, value);
    }
}
