using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests.Spikes
{
    public sealed class BuildContextSpikeTests
    {
        [Test]
        public void LocalPackageResolvesToWorkspace()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(BuildContextSpikeTests).Assembly);
            Assert.That(package, Is.Not.Null);
            Assert.That(package.name, Is.EqualTo("com.da2.adventure-framework"));
            Assert.That(package.source, Is.EqualTo(UnityEditor.PackageManager.PackageSource.Local));
            var packageRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "../../DA2_UnityAdventureFramework"));
            Assert.That(package.resolvedPath, Is.EqualTo(packageRoot));
            TestContext.WriteLine($"Unity {Application.unityVersion}; package {package.name} {package.version}; {package.resolvedPath}");
        }

        [Test]
        public void ProfileAndExplicitBuildsExposeTheirEffectiveSceneLists()
        {
            const BuildTarget target = BuildTarget.StandaloneLinux64;
            if (EditorUserBuildSettings.activeBuildTarget != target ||
                !BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, target))
                Assert.Ignore("Run this spike with Linux Standalone active and Linux Build Support installed.");

            var previousProfilePath = AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile());
            var previousGlobal = EditorBuildSettings.globalScenes;
            var name = "DA2BuildSpike_" + Guid.NewGuid().ToString("N");
            var folder = "Assets/" + name;
            var output = Path.Combine(Path.GetTempPath(), name);
            AssetDatabase.CreateFolder("Assets", name);
            Directory.CreateDirectory(output);
            try
            {
                var bootstrap = SaveScene(folder, "Bootstrap");
                var kitchen = SaveScene(folder, "Kitchen");
                var garden = SaveScene(folder, "Garden");
                var global = new[] { bootstrap, kitchen, garden };
                EditorBuildSettings.globalScenes = global.Select(path => new EditorBuildSettingsScene(path, true)).ToArray();

                var inherited = CreateLinuxProfile(folder, "InheritGlobal");
                var overridden = CreateLinuxProfile(folder, "OverrideGlobal");
                overridden.overrideGlobalScenes = true;
                overridden.scenes = new[]
                {
                    new EditorBuildSettingsScene(bootstrap, true),
                    new EditorBuildSettingsScene(garden, false),
                    new EditorBuildSettingsScene(kitchen, true)
                };
                EditorUtility.SetDirty(overridden);
                AssetDatabase.SaveAssetIfDirty(overridden);

                BuildProfile.SetActiveBuildProfile(overridden);
                Assert.That(BuildProfile.GetActiveBuildProfile(), Is.EqualTo(overridden));
                Assert.That(inherited.GetScenesForBuild().Select(scene => scene.path), Is.EqualTo(global));
                Assert.That(overridden.GetScenesForBuild().Select(scene => scene.enabled),
                    Is.EqualTo(new[] { true, false, true }));

                VerifyBuild("global profile with override active", global, () => BuildPipeline.BuildPlayer(
                    new BuildPlayerWithProfileOptions
                    {
                        buildProfile = inherited,
                        locationPathName = Path.Combine(output, "Global.x86_64")
                    }));

                Assert.That(AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile()),
                    Is.EqualTo($"{folder}/InheritGlobal.asset"));
                // A synchronous build can reimport assets and invalidate earlier Unity objects.
                var reloadedOverride = AssetDatabase.LoadAssetAtPath<BuildProfile>($"{folder}/OverrideGlobal.asset");
                Assert.That(reloadedOverride, Is.Not.Null);
                Assert.That(reloadedOverride.overrideGlobalScenes, Is.True);
                Assert.That(reloadedOverride.GetScenesForBuild().Select(scene => scene.path),
                    Is.EqualTo(new[] { bootstrap, garden, kitchen }));
                Assert.That(reloadedOverride.GetScenesForBuild().Select(scene => scene.enabled),
                    Is.EqualTo(new[] { true, false, true }));
                VerifyBuild("override profile with global profile active", new[] { bootstrap, kitchen },
                    () => BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions
                    {
                        buildProfile = reloadedOverride,
                        locationPathName = Path.Combine(output, "Override.x86_64")
                    }));

                Assert.That(AssetDatabase.GetAssetPath(BuildProfile.GetActiveBuildProfile()),
                    Is.EqualTo($"{folder}/OverrideGlobal.asset"));
                var explicitScenes = new[] { bootstrap, garden, kitchen };
                VerifyBuild("explicit scenes with override active", explicitScenes, () => BuildPipeline.BuildPlayer(
                    new BuildPlayerOptions
                    {
                        scenes = explicitScenes,
                        target = target,
                        locationPathName = Path.Combine(output, "Explicit.x86_64")
                    }));
            }
            finally
            {
                BuildProfile.SetActiveBuildProfile(string.IsNullOrEmpty(previousProfilePath)
                    ? null
                    : AssetDatabase.LoadAssetAtPath<BuildProfile>(previousProfilePath));
                EditorBuildSettings.globalScenes = previousGlobal;
                AssetDatabase.DeleteAsset(folder);
                Directory.Delete(output, recursive: true);
            }
        }

        private static void VerifyBuild(string route, string[] expectedScenes, Func<BuildReport> build)
        {
            BuildOptionsProbe.Options = null;
            BuildReportProbe.OutputPath = null;
            BuildOptionsProbe.Capture = true;
            try
            {
                var report = build();
                Assert.That(report, Is.Not.Null, route);
                Assert.That(report.summary.result, Is.EqualTo(BuildResult.Succeeded), route);
                Assert.That(BuildOptionsProbe.Options.HasValue, Is.True, route);
                var options = BuildOptionsProbe.Options.Value;
                Assert.That(options.scenes, Is.EqualTo(expectedScenes), route);
                Assert.That(options.target, Is.EqualTo(report.summary.platform), route);
                Assert.That(BuildReportProbe.IsPlayerBuild, Is.True, route);
                Assert.That(BuildReportProbe.OutputPath, Is.EqualTo(report.summary.outputPath), route);
                TestContext.WriteLine($"{route}: {report.summary.result}, {options.target}, " +
                    $"active profile at prepare: {BuildOptionsProbe.ActiveProfile}; " +
                    $"scenes: {string.Join(", ", options.scenes)}; preprocess context: player + report");
            }
            finally
            {
                BuildOptionsProbe.Capture = false;
            }
        }

        private static string SaveScene(string folder, string name)
        {
            var current = SceneManager.GetActiveScene();
            // Test Framework can start Edit Mode in a clean Untitled scene with default objects.
            var replaceEmpty = SceneManager.sceneCount == 1 && string.IsNullOrEmpty(current.path) &&
                !current.isDirty;
            var mode = replaceEmpty ? NewSceneMode.Single : NewSceneMode.Additive;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, mode);
            try
            {
                var path = $"{folder}/{name}.unity";
                Assert.That(EditorSceneManager.SaveScene(scene, path), Is.True);
                return path;
            }
            finally
            {
                if (replaceEmpty)
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                else
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static BuildProfile CreateLinuxProfile(string folder, string name)
        {
            // The 6.3 profile factory is internal. Only fixture creation depends on it.
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var activePlatform = typeof(EditorUserBuildSettings).GetProperty("activePlatformGuid", flags);
            var create = typeof(BuildProfile).GetMethod("CreateInstance", flags, null, new[] { typeof(GUID) }, null);
            Assert.That(activePlatform, Is.Not.Null);
            Assert.That(create, Is.Not.Null);
            var profile = (BuildProfile)create.Invoke(null, new[] { activePlatform.GetValue(null) });
            AssetDatabase.CreateAsset(profile, $"{folder}/{name}.asset");
            return profile;
        }
    }

    public sealed class BuildOptionsProbe : BuildPlayerProcessor
    {
        internal static bool Capture;
        internal static BuildPlayerOptions? Options;
        internal static string ActiveProfile;

        public override void PrepareForBuild(BuildPlayerContext context)
        {
            if (!Capture)
                return;
            Options = context.BuildPlayerOptions;
            ActiveProfile = BuildProfile.GetActiveBuildProfile()?.name;
        }
    }

    public sealed class BuildReportProbe : IPreprocessBuildWithContext
    {
        internal static bool IsPlayerBuild;
        internal static string OutputPath;
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildCallbackContext context)
        {
            if (!BuildOptionsProbe.Capture)
                return;
            IsPlayerBuild = context.IsPlayerBuild;
            OutputPath = context.Report.summary.outputPath;
        }
    }
}
