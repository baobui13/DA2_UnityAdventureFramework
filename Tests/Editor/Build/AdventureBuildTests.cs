using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class AdventureBuildTests
    {
        private const BuildTarget Target = BuildTarget.StandaloneLinux64;
        private string folder;
        private string output;
        private string gamePath;
        private string previousProfile;
        private string previousLocation;
        private EditorBuildSettingsScene[] previousGlobal;
        private string[] scenes;

        [SetUp]
        public void SetUp()
        {
            if (EditorUserBuildSettings.activeBuildTarget != Target ||
                !BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, Target))
                Assert.Ignore("Run with Linux Standalone active and Linux Build Support installed.");

            previousProfile = AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile());
            previousGlobal = EditorBuildSettings.globalScenes;
            previousLocation = EditorUserBuildSettings.GetBuildLocation(Target);
            string name = "DA2BuildAcceptance_" + Guid.NewGuid().ToString("N");
            folder = "Assets/" + name;
            output = Path.Combine(Path.GetTempPath(), name);
            Directory.CreateDirectory(output);

            var game = KitchenGardenFixture.Create(folder);
            gamePath = AssetDatabase.GetAssetPath(game);
            scenes = new[] { folder + "/Bootstrap.unity", folder + "/Kitchen.unity", folder + "/Garden.unity" };
            EditorBuildSettings.globalScenes = scenes.Select(path => new EditorBuildSettingsScene(path, true)).ToArray();
            AssertPassed(GameCatalogCompiler.Generate(game));
        }

        [TearDown]
        public void TearDown()
        {
            if (folder == null)
                return;

            BuildProfile.SetActiveBuildProfile(LoadProfile(previousProfile));
            EditorBuildSettings.globalScenes = previousGlobal;
            EditorUserBuildSettings.SetBuildLocation(Target, previousLocation ?? "");
            AssetDatabase.DeleteAsset(folder);
            Directory.Delete(output, recursive: true);
            folder = null;
        }

        [Test]
        public void WrapperBuildsWithRequestedProfilesAndExplicitOrder()
        {
            string inherited = CreateProfile("Inherited");
            string complete = CreateProfile("Complete", Override(gardenEnabled: true));
            string disabled = CreateProfile("Disabled", Override(gardenEnabled: false));
            string[] reordered = { scenes[0], scenes[2], scenes[1] };

            BuildProfile.SetActiveBuildProfile(LoadProfile(disabled));
            string globalOutput = Player("Global");
            AssertPassed(AdventurePlayerBuild.Build(Game(), LoadProfile(inherited), globalOutput));
            AssertEvidence(globalOutput, "Succeeded", inherited, scenes);
            Assert.That(AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile()), Is.EqualTo(disabled));

            BuildProfile.SetActiveBuildProfile(LoadProfile(inherited));
            string overrideOutput = Player("Override");
            AssertPassed(AdventurePlayerBuild.Build(Game(), LoadProfile(complete), overrideOutput));
            AssertEvidence(overrideOutput, "Succeeded", complete, reordered);
            Assert.That(AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile()), Is.EqualTo(inherited));

            BuildProfile.SetActiveBuildProfile(LoadProfile(disabled));
            string explicitOutput = Player("Explicit");
            string[] callerScenes = reordered.Select(path => path.Replace('/', '\\')).ToArray();
            string[] originalPaths = callerScenes.ToArray();
            Assert.That(AdventurePlayerBuild.BuildFromOptions(gamePath, new BuildPlayerOptions
            {
                scenes = callerScenes,
                target = Target,
                locationPathName = explicitOutput
            }), Is.True);
            Assert.That(callerScenes, Is.EqualTo(originalPaths));
            AssertEvidence(explicitOutput, "Succeeded", "", reordered);
            Assert.That(AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile()), Is.EqualTo(disabled));
        }

        [Test]
        public void WrapperRejectsMissingDisabledDirtyStaleAndStagedScenes()
        {
            string missing = CreateProfile("Missing", Override(false).Where(scene => scene.enabled).ToArray());
            string disabled = CreateProfile("Disabled", Override(false));
            foreach (string profile in new[] { missing, disabled })
            {
                string path = Player(Path.GetFileNameWithoutExtension(profile));
                AssertError(AdventurePlayerBuild.Build(Game(), LoadProfile(profile), path), "SCENE_PROFILE_EXCLUDED", scenes[2]);
                AssertEvidence(path, "ValidationFailed", profile, scenes.Take(2).ToArray());
            }

            var garden = EditorSceneManager.OpenScene(scenes[2], OpenSceneMode.Additive);
            try
            {
                EditorSceneManager.MarkSceneDirty(garden);
                AssertError(AdventurePlayerBuild.Build(Game(), null, Player("Dirty")), "SCENE_DIRTY", scenes[2]);

                var gameplay = garden.GetRootGameObjects().Single(root => root.name == "Gameplay");
                gameplay.SetActive(true);
                Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
                AssertError(AdventurePlayerBuild.Build(Game(), null, Player("Staging")), "SCENE_ROOT_ACTIVE", scenes[2]);

                gameplay.SetActive(false);
                Assert.That(EditorSceneManager.SaveScene(garden), Is.True);
                using var gameData = new SerializedObject(Game());
                gameData.FindProperty("contentVersion").intValue++;
                gameData.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(Game());
                AssertError(AdventurePlayerBuild.Build(Game(), null, Player("Stale")), "CATALOG_STALE", folder + "/KitchenGarden.Catalog.asset");
            }
            finally
            {
                EditorSceneManager.CloseScene(garden, true);
            }
        }

        [Test]
        public void WrapperRejectsMissingOutputWithoutWritingAnUnrelatedReport()
        {
            string incidentalReport = Path.GetFullPath(" .adventure-build.json");
            Assert.That(File.Exists(incidentalReport), Is.False, "The test requires an unused report path.");
            try
            {
                var report = AdventurePlayerBuild.Build(Game(), null, " ");
                Assert.That(report.Diagnostics.Any(item => item.Code == "BUILD_OUTPUT_REQUIRED"), Is.True);
                Assert.That(File.Exists(incidentalReport), Is.False);
            }
            finally
            {
                if (File.Exists(incidentalReport))
                    File.Delete(incidentalReport);
            }
        }

        [Test]
        public void NativeBuildWindowPassesEffectiveScenesToPrepareForBuild()
        {
            // Build Profile's Build button calls this same entrypoint. Reuse the output path so no picker opens.
            var build = typeof(BuildPlayerWindow).GetMethod("CallBuildMethods", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(build, Is.Not.Null);

            string disabled = CreateProfile("NativeDisabled", Override(false));
            BuildProfile.SetActiveBuildProfile(LoadProfile(disabled));
            string rejected = Player("NativeRejected");
            EditorUserBuildSettings.SetBuildLocation(Target, rejected);
            var message = new Regex(@"\[SCENE_PROFILE_EXCLUDED\] " + Regex.Escape(scenes[2]));
            LogAssert.Expect(LogType.Exception, message);
            build.Invoke(null, new object[] { false, BuildOptions.None });
            Assert.That(File.Exists(rejected), Is.False);

            var draft = UnityEngine.Object.Instantiate(Game());
            draft.Initialize("Alternative game configuration");
            AssetDatabase.CreateAsset(draft, folder + "/Draft.asset");

            string complete = CreateProfile("NativeComplete", Override(true));
            BuildProfile.SetActiveBuildProfile(LoadProfile(complete));
            string native = Player("Native");
            EditorUserBuildSettings.SetBuildLocation(Target, native);
            Spikes.BuildOptionsProbe.Options = null;
            Spikes.BuildOptionsProbe.Capture = true;
            try
            {
                build.Invoke(null, new object[] { false, BuildOptions.None });
                Assert.That(File.Exists(native), Is.True);
                Assert.That(Spikes.BuildOptionsProbe.Options.HasValue, Is.True);
                Assert.That(Spikes.BuildOptionsProbe.Options.Value.scenes,
                    Is.EqualTo(new[] { scenes[0], scenes[2], scenes[1] }));
                TestContext.WriteLine("Native Build Profiles rejected the disabled Garden and built the current catalog despite a draft config sharing Bootstrap.");
            }
            finally
            {
                Spikes.BuildOptionsProbe.Capture = false;
            }
        }

        [Test]
        public void WrapperReportsAUnityBuildFailureAfterValidationPassed()
        {
            string path = Player("UnityRejected");
            Spikes.BuildOptionsProbe.RejectOutputPath = path;
            LogAssert.Expect(LogType.Exception, new Regex("V23 fixture stopped the Unity build"));
            try
            {
                var report = AdventurePlayerBuild.Build(Game(), null, path);
                AssertError(report, "PLAYER_BUILD_FAILED", path);
                var evidence = JsonUtility.FromJson<Evidence>(File.ReadAllText(path + ".adventure-build.json"));
                Assert.That(evidence.result, Is.Not.EqualTo("ValidationFailed"));
                Assert.That(evidence.result, Is.Not.EqualTo("Succeeded"));
                Assert.That(evidence.fingerprint, Is.Not.Empty);
                Assert.That(File.Exists(path), Is.False);
                TestContext.WriteLine($"Unity build result after successful validation: {evidence.result}");
            }
            finally
            {
                Spikes.BuildOptionsProbe.RejectOutputPath = null;
            }
        }

        private GameConfig Game() => AssetDatabase.LoadAssetAtPath<GameConfig>(gamePath);
        private string Player(string name) => Path.Combine(output, name + ".x86_64");

        private static BuildProfile LoadProfile(string path) =>
            string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<BuildProfile>(path);

        private EditorBuildSettingsScene[] Override(bool gardenEnabled) => new[]
        {
            new EditorBuildSettingsScene(scenes[0], true),
            new EditorBuildSettingsScene(scenes[2], gardenEnabled),
            new EditorBuildSettingsScene(scenes[1], true)
        };

        private string CreateProfile(string name, EditorBuildSettingsScene[] list = null)
        {
            var profile = Spikes.BuildContextSpikeTests.CreateLinuxProfile(folder, name);
            if (list != null)
            {
                profile.overrideGlobalScenes = true;
                profile.scenes = list;
                EditorUtility.SetDirty(profile);
                AssetDatabase.SaveAssetIfDirty(profile);
            }
            return AssetDatabase.GetAssetPath(profile);
        }

        private static void AssertPassed(ValidationReport report) =>
            Assert.That(report.HasErrors, Is.False,
                string.Join("\n", report.Diagnostics.Select(item => $"[{item.Code}] {item.SourceLocator} {item.Message}")));

        private static void AssertError(ValidationReport report, string code, string path)
        {
            var diagnostic = report.Diagnostics.Single(item => item.Code == code);
            Assert.That(diagnostic.Severity, Is.EqualTo(AdventureSeverity.Error));
            Assert.That(diagnostic.SourceLocator, Does.StartWith(path));
            TestContext.WriteLine($"[{code}] {diagnostic.SourceLocator}");
        }

        private static void AssertEvidence(string path, string result, string profile, string[] expected)
        {
            var data = JsonUtility.FromJson<Evidence>(File.ReadAllText(path + ".adventure-build.json"));
            Assert.That(data.result, Is.EqualTo(result));
            Assert.That(data.profile, Is.EqualTo(profile));
            Assert.That(data.scenes, Is.EqualTo(expected));
            Assert.That(File.Exists(path), Is.EqualTo(result == "Succeeded"));
            if (result == "Succeeded")
            {
                Assert.That(data.target, Is.EqualTo(Target.ToString()));
                Assert.That(data.fingerprint, Is.Not.Empty);
            }
            TestContext.WriteLine($"{Path.GetFileName(path)} {data.result}: {string.Join(", ", data.scenes)}");
        }

        [Serializable]
        private sealed class Evidence
        {
            public string target;
            public string result;
            public string profile;
            public string fingerprint;
            public string[] scenes;
        }
    }
}
