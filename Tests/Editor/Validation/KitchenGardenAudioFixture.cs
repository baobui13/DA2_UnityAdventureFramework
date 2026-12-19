using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Audio;

namespace DA2.AdventureFramework.Editor.Tests
{
    internal static class KitchenGardenAudioFixture
    {
        internal const string MixerParameter = "AmbienceVolume";

        // Used once to extend the existing consumer fixture while preserving scene and ruleset IDs.
        public static void UpdateProjectAssets()
        {
            const string folder = "Assets/AdventurePuzzle 1";
            var game = AssetDatabase.LoadAssetAtPath<GameConfig>(folder + "/KitchenGarden.asset");
            if (!game.ContentConfig.Audio)
                AddAudio(game, folder, addMixer: true);
            var report = GameCatalogCompiler.Generate(game);
            foreach (var diagnostic in report.Diagnostics)
                Debug.Log($"[{diagnostic.Code}] {diagnostic.Message}");
            EditorApplication.Exit(report.HasErrors ? 1 : 0);
        }

        internal static void AddAudio(GameConfig game, string folder, bool addMixer = false)
        {
            if (!AssetDatabase.IsValidFolder(folder + "/Audio"))
                AssetDatabase.CreateFolder(folder, "Audio");
            string audioFolder = folder + "/Audio";
            var library = ScriptableObject.CreateInstance<AudioLibrary>();
            var kitchen = game.EntrySceneId;
            var garden = game.Scenes.Single(scene => scene.SceneId != kitchen).SceneId;
            var cues = new[]
            {
                new AudioCue("doorLocked", AudioCategory.Sfx, Tone(audioFolder, "DoorLocked", 180, .3), spatial: true),
                new AudioCue("doorUnlocked", AudioCategory.Sfx, Tone(audioFolder, "DoorUnlocked", 440, .85), priority: 10),
                new AudioCue("kitchenMusic", AudioCategory.Music, Tone(audioFolder, "KitchenMusic", 220, 2, loop: true), .55f, loop: true),
                new AudioCue("gardenMusic", AudioCategory.Music, Tone(audioFolder, "GardenMusic", 330, 2, loop: true), .55f, loop: true),
                new AudioCue("gardenAmbience", AudioCategory.Ambience, Tone(audioFolder, "GardenAmbience", 110, 2, loop: true), .3f, loop: true)
            };
            using (var serialized = new SerializedObject(library))
            {
                var cueList = serialized.FindProperty("cues");
                cueList.arraySize = cues.Length;
                for (int i = 0; i < cues.Length; i++)
                    cueList.GetArrayElementAtIndex(i).boxedValue = cues[i];

                var profiles = serialized.FindProperty("profiles");
                profiles.arraySize = 2;
                profiles.GetArrayElementAtIndex(0).boxedValue = new SceneAudioProfile(kitchen, "kitchenMusic");
                profiles.GetArrayElementAtIndex(1).boxedValue = new SceneAudioProfile(garden, "gardenMusic", "gardenAmbience", .7f, .2f);
                if (addMixer)
                {
                    var route = serialized.FindProperty("ambienceMixer");
                    route.FindPropertyRelative("group").objectReferenceValue = CreateAmbienceMixer(audioFolder);
                    route.FindPropertyRelative("volumeParameter").stringValue = MixerParameter;
                }
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.CreateAsset(library, audioFolder + "/AudioLibrary.asset");
            using (var serialized = new SerializedObject(game.ContentConfig))
            {
                serialized.FindProperty("audio").objectReferenceValue = library;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(folder + "/BackDoor.asset");
            using (var serialized = new SerializedObject(door))
            {
                var triggers = serialized.FindProperty("triggerBindings");
                var click = triggers.GetArrayElementAtIndex(0).FindPropertyRelative("rules");
                var unlock = triggers.GetArrayElementAtIndex(1).FindPropertyRelative("rules")
                    .GetArrayElementAtIndex(0).FindPropertyRelative("actions");

                click.arraySize++;
                click.GetArrayElementAtIndex(click.arraySize - 1).boxedValue = new InteractionRule(
                    Guid.NewGuid().ToString("N"), true,
                    new[] { new RuleCondition(ConditionKind.ObjectStateEquals, objectState: new ObjectStateKey("Locked")) },
                    new[]
                    {
                        new RuleAction(Guid.NewGuid().ToString("N"), ActionKind.ShowFeedback, new ActionArgs(text: "The back door is locked.")),
                        Cue("doorLocked")
                    });
                unlock.arraySize++;
                unlock.GetArrayElementAtIndex(unlock.arraySize - 1).boxedValue = Cue("doorUnlocked");
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssets();
        }

        private static RuleAction Cue(string id) => new(Guid.NewGuid().ToString("N"), ActionKind.PlayAudio, new ActionArgs(id));

        private static AudioMixerGroup CreateAmbienceMixer(string folder)
        {
            // Unity's controller creation API is Editor-internal. The fixture stores a normal .mixer asset.
            var type = typeof(AudioImporter).Assembly.GetType("UnityEditor.Audio.AudioMixerController", throwOnError: true);
            var mixer = (AudioMixer)type.GetMethod("CreateMixerControllerAtPath").Invoke(null, new object[] { folder + "/Ambience.mixer" });
            var group = (AudioMixerGroup)type.GetProperty("masterGroup").GetValue(mixer);
            object volumeId = group.GetType().GetMethod("GetGUIDForVolume").Invoke(group, null);
            var exposed = type.GetProperty("exposedParameters");
            var parameterType = exposed.PropertyType.GetElementType();
            object parameter = Activator.CreateInstance(parameterType);
            parameterType.GetField("guid").SetValue(parameter, volumeId);
            parameterType.GetField("name").SetValue(parameter, MixerParameter);
            var array = Array.CreateInstance(parameterType, 1);
            array.SetValue(parameter, 0);
            exposed.SetValue(mixer, array);
            EditorUtility.SetDirty(mixer);
            Assert.That(mixer.GetFloat(MixerParameter, out _), Is.True);
            return group;
        }

        private static AudioClip Tone(string folder, string name, double frequency, double seconds, bool loop = false)
        {
            const int rate = 16000;
            int samples = (int)(rate * seconds);
            string path = $"{folder}/{name}.wav";
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + samples * 2);
                writer.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(rate);
                writer.Write(rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(samples * 2);
                for (int i = 0; i < samples; i++)
                {
                    double time = (double)i / rate;
                    double envelope = loop ? .65 + .35 * Math.Cos(2 * Math.PI * time / seconds)
                        : Math.Min(time / .01, 1) * Math.Exp(-7 * time / seconds);
                    var wave = Math.Sin(2 * Math.PI * frequency * time) + .25 * Math.Sin(4 * Math.PI * frequency * time);
                    writer.Write((short)(4500 * envelope * wave));
                }
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return AssetDatabase.LoadAssetAtPath<AudioClip>(path);
        }
    }
}
