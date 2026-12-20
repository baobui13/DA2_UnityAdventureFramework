using DA2.AdventureFramework.Runtime.Tests;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class LinuxTestPlayerBuildTests
    {
        private const string Bootstrap = "Assets/Fixture/Entry renamed.unity";
        private const string Kitchen = "Assets/Fixture/Kitchen.unity";
        private const string Garden = "Assets/Fixture/Garden.unity";
        private const string Runner = "Assets/InitTestScene230481e2-e5e1-4741-a07a-5bb001ed690e.unity";

        [Test]
        public void RetainsEnabledGameplayOrderAndLeavesDisabledScenesOut()
        {
            var configured = new[]
            {
                new EditorBuildSettingsScene(Bootstrap, true),
                new EditorBuildSettingsScene("Assets/Preview/Garden.unity", false),
                new EditorBuildSettingsScene(Kitchen, true),
                new EditorBuildSettingsScene(Garden, true)
            };

            var ordered = LinuxTestPlayerBuild.OrderScenes(
                new[] { Runner, Bootstrap, "Assets/Preview/Garden.unity", Kitchen, Garden },
                configured, Bootstrap, Runner);

            Assert.That(ordered, Is.EqualTo(new[] { Bootstrap, Kitchen, Garden, Runner }));
        }

        [Test]
        public void RejectsAnUnexpectedOrReorderedGameplayList()
        {
            var configured = new[]
            {
                new EditorBuildSettingsScene(Bootstrap, true),
                new EditorBuildSettingsScene(Kitchen, true),
                new EditorBuildSettingsScene(Garden, true)
            };

            Assert.That(() => LinuxTestPlayerBuild.OrderScenes(new[] { Runner, Bootstrap, Garden, Kitchen },
                configured, Bootstrap, Runner), Throws.TypeOf<BuildFailedException>());
            Assert.That(() => LinuxTestPlayerBuild.OrderScenes(new[] { Runner, Bootstrap, Kitchen, Kitchen },
                configured, Bootstrap, Runner), Throws.TypeOf<BuildFailedException>());
            Assert.That(() => LinuxTestPlayerBuild.OrderScenes(new[] { Runner, Bootstrap, Kitchen },
                configured, Bootstrap, Runner), Throws.TypeOf<BuildFailedException>());
            Assert.That(() => LinuxTestPlayerBuild.OrderScenes(new[] { Runner, Bootstrap, Kitchen, Garden },
                configured, Garden, Runner), Throws.TypeOf<BuildFailedException>());
        }

        [TestCase(Runner, true)]
        [TestCase("Assets/Fixture/InitTestScene230481e2-e5e1-4741-a07a-5bb001ed690e.unity", false)]
        [TestCase("Assets/InitTestScene230481e2-e5e1-4741-a07a-5bb001ed690x.unity", false)]
        [TestCase("Assets/InitTestScene.unity", false)]
        public void RecognizesTheGeneratedUtfScenePath(string path, bool expected)
        {
            Assert.That(LinuxTestPlayerStartup.IsUtfRunnerScene(path), Is.EqualTo(expected));
        }
    }
}
