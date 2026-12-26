using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    public sealed class SceneAuthoringTests
    {
        private string folder;
        private string scope;
        private string kitchen;
        private string garden;
        private GameConfig game;
        private Scene activeBefore;

        [SetUp]
        public void SetUp()
        {
            activeBefore = SceneManager.GetActiveScene();
            folder = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder("Assets", "__DA2Scenes_" + Guid.NewGuid().ToString("N")));
            scope = AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Scenes"));
            kitchen = SceneAssetCommands.Create(scope, "Kitchen");
            garden = SceneAssetCommands.Create(scope, "Garden");
            game = ScriptableObject.CreateInstance<GameConfig>();
            game.Initialize("Kitchen Garden");
            AssetDatabase.CreateAsset(game, folder + "/GameConfig.asset");
        }

        [TearDown]
        public void TearDown()
        {
            if (activeBefore.IsValid() && activeBefore.isLoaded)
                SceneManager.SetActiveScene(activeBefore);
            for (int index = SceneManager.sceneCount - 1; index >= 0; index--)
            {
                var scene = SceneManager.GetSceneAt(index);
                if (scene.path.StartsWith(folder + "/", StringComparison.Ordinal))
                    EditorSceneManager.CloseScene(scene, true);
            }
            foreach (var path in AssetDatabase.FindAssets("t:GameConfig t:CanvasWorkspace", new[] { folder }))
            {
                var value = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(path));
                if (value) Undo.ClearUndo(value);
            }
            if (game)
                Undo.ClearUndo(game);
            if (!string.IsNullOrEmpty(folder))
                AssetDatabase.DeleteAsset(folder);
        }

        private static CanvasWorkspace CreateSceneWorkspace(string path)
        {
            var config = KitchenGardenFixture.Create(path, sceneManagement: true);
            var canvas = ScriptableObject.CreateInstance<CanvasWorkspace>();
            AssetDatabase.CreateAsset(canvas, path + "/SceneWorkspace.asset");
            canvas.Initialize(config, path);
            canvas.Reconcile(path);
            return canvas;
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator SceneDetailsCanvasTracksRenameMissingAndRelink()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "RelinkDetails")));
            var registration = canvas.Game.Scenes.Last();
            string guid = registration.UnityGuid;
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            string Text() => string.Join(" ", window.rootVisualElement.Query<Label>().ToList().Select(l => l.text));
            System.Collections.IEnumerator Expect(string value)
            {
                double until = EditorApplication.timeSinceStartup + 4;
                while (EditorApplication.timeSinceStartup < until)
                {
                    yield return null;
                    if (window.rootVisualElement.Q<Button>("details-game") != null && Text().Contains(value)) yield break;
                }
                Assert.Fail(value + " not found in " + Text());
            }
            try
            {
                window.ShowUtility();
                window.Bind(canvas, SceneCatalog.Reader);
                window.Select(guid);
                yield return Expect("gardenAmbience");
                var rename = SceneAssetCommands.Rename(guid, "Courtyard");
                Assert.That(rename.Status, Is.EqualTo(CommandStatus.Success));
                yield return Expect("Courtyard.unity");
                string path = AssetDatabase.GUIDToAssetPath(guid);
                string replacement = canvas.Folder + "/NewGarden.unity";
                Assert.That(AssetDatabase.CopyAsset(path, replacement), Is.True);
                Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                yield return Expect("Missing scene asset");
                Assert.That(window.rootVisualElement.Q<Button>("details-audio"), Is.Not.Null);
                string next = AssetDatabase.AssetPathToGUID(replacement);
                var relink = GameplaySceneCommands.Relink(canvas.Game, registration.SceneId, next, (_, _) => true);
                Assert.That(relink.Status, Is.EqualTo(CommandStatus.Success));
                window.ShowSceneResult(relink);
                yield return Expect("No unique registration");
                window.Select(next);
                yield return Expect("gardenAmbience");
                Assert.That(Text(), Does.Contain(registration.SceneId.ToString()));
            }
            finally { window.Close(); }
        }

        [UnityEngine.TestTools.UnityTest]
        public System.Collections.IEnumerator SceneDetailsCanvasFollowsSelectionEditsAndReopen()
        {
            var first = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "First")));
            var second = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Second")));
            var target = second.Game.Scenes.Last();
            var guid = target.UnityGuid;
            var audio = second.Game.ContentConfig.Audio;
            var previous = Selection.activeObject;
            var window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            var root = window.rootVisualElement;
            void Click(string name)
            {
                var button = root.Q<Button>(name);
                Assert.That(button, Is.Not.Null, name);
                using var evt = NavigationSubmitEvent.GetPooled();
                evt.target = button;
                button.SendEvent(evt);
            }
            System.Collections.IEnumerator WaitForDetails(string expected = null)
            {
                double until = EditorApplication.timeSinceStartup + 4;
                while (EditorApplication.timeSinceStartup < until)
                {
                    yield return null;
                    if (root.Q<Button>("details-game") != null && (expected == null || Text().Contains(expected))) yield break;
                }
                Assert.Fail("Scene Details pending · " + string.Join(" ", root.Query<Label>().ToList().Select(l => l.text)));
            }
            string Text() => string.Join(" ", root.Q("scene-details").Query<Label>().ToList().Select(l => l.text));
            try
            {
                window.ShowUtility();
                window.Bind(first, SceneCatalog.Reader);
                window.Select(first.Game.Scenes.Last().UnityGuid);
                window.Bind(second, SceneCatalog.Reader);
                window.Select(second.Game.Scenes.First().UnityGuid);
                window.Select(guid);
                yield return WaitForDetails();
                Assert.That(Text(), Does.Contain(target.SceneId.ToString()).And.Not.Contain(first.Game.Scenes.Last().SceneId.ToString()));
                Assert.That(Text(), Does.Contain("gardenMusic"));
                Click("details-game");
                Assert.That(Selection.activeObject, Is.EqualTo(second.Game));
                Click("details-audio");
                Assert.That(Selection.activeObject, Is.EqualTo(audio));
                using (var data = new SerializedObject(audio))
                {
                    var profiles = data.FindProperty("profiles");
                    Assert.That(profiles.GetArrayElementAtIndex(1).isExpanded, Is.True);
                    Assert.That(profiles.GetArrayElementAtIndex(0).isExpanded, Is.False);
                }
                Undo.IncrementCurrentGroup();
                using (var data = new SerializedObject(audio))
                {
                    data.FindProperty("profiles").GetArrayElementAtIndex(1).FindPropertyRelative("music").stringValue = "changedMusic";
                    data.ApplyModifiedProperties();
                }
                Undo.FlushUndoRecordObjects();
                yield return WaitForDetails("changedMusic");
                Undo.PerformUndo();
                yield return WaitForDetails("gardenMusic");
                var profile = Spikes.BuildContextSpikeTests.CreateLinuxProfile(folder, "Other");
                profile.overrideGlobalScenes = true;
                profile.scenes = Array.Empty<EditorBuildSettingsScene>();
                root.Q<EnumField>("details-list").value = SceneBuildContext.Profile;
                root.Q<UnityEditor.UIElements.ObjectField>("details-profile").value = profile;
                Assert.That(Text(), Does.Contain("Absent"));
                Click("details-build");
                Assert.That(Selection.activeObject, Is.EqualTo(profile));
                window.SetSceneBuildContext(SceneBuildContext.Explicit, null, new[] { AssetDatabase.GUIDToAssetPath(guid) });
                Assert.That(Text(), Does.Contain("Included [0]"));
                var active = SceneManager.GetActiveScene();
                Click("details-Camera");
                Assert.That(Selection.activeObject, Is.TypeOf<Camera>());
                Assert.That(((Camera)Selection.activeObject).gameObject.scene.path, Is.EqualTo(AssetDatabase.GUIDToAssetPath(guid)));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
                window.Select(guid);
                window.Close();
                window = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
                window.ShowUtility();
                root = window.rootVisualElement;
                window.Bind(second, SceneCatalog.Reader);
                window.Select(guid);
                yield return WaitForDetails();
                Assert.That(root.Query("scene-details").ToList().Count, Is.EqualTo(1));
                foreach (var kind in new[] { "Listener", "Gameplay root", "Scene Entry" })
                {
                    window.Select(guid);
                    yield return WaitForDetails();
                    Click("details-" + kind);
                    Assert.That(Selection.activeObject.GetType(), Is.EqualTo(kind == "Listener" ? typeof(AudioListener) :
                        kind == "Gameplay root" ? typeof(Transform) : typeof(AdventureSceneEntry)));
                }
            }
            finally
            {
                if (window) window.Close();
                Selection.activeObject = previous;
                Undo.ClearUndo(audio);
            }
        }

        [Test]
        public void SceneDetailsUsesSelectedListWithoutActivatingProfileOrKeepingPreview()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Details")));
            var target = canvas.Game.Scenes.Last();
            var path = AssetDatabase.GUIDToAssetPath(target.UnityGuid);
            var active = SceneManager.GetActiveScene();
            int count = SceneManager.sceneCount, previews = EditorSceneManager.previewSceneCount;
            var details = SceneDetails.Read(canvas, target.UnityGuid);
            Assert.That(details.Source, Is.EqualTo("Saved"));
            Assert.That(details.Devices.Single(d => d.Kind == "Camera").Status, Is.EqualTo("Enabled"));
            Assert.That(details.Audio, Does.Contain("gardenMusic").And.Contain("gardenAmbience"));
            Assert.That(details.Error, Is.Null);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(active));
            Assert.That(SceneManager.sceneCount, Is.EqualTo(count));
            Assert.That(EditorSceneManager.previewSceneCount, Is.EqualTo(previews));
            var global = EditorBuildSettings.globalScenes;
            var current = UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile();
            try
            {
                var paths = canvas.Game.Scenes.Select(r => AssetDatabase.GUIDToAssetPath(r.UnityGuid)).ToArray();
                EditorBuildSettings.globalScenes = paths.Select(p => new EditorBuildSettingsScene(p, true)).ToArray();
                var profile = Spikes.BuildContextSpikeTests.CreateLinuxProfile(folder, "OverrideMissingGarden");
                profile.overrideGlobalScenes = true;
                profile.scenes = new[] { new EditorBuildSettingsScene(paths[0], true) };
                Assert.That(details.Build(SceneBuildContext.None), Does.Contain("No context"));
                Assert.That(details.Build(SceneBuildContext.Global), Does.Contain("Included [1]"));
                Assert.That(details.Build(SceneBuildContext.Profile, profile), Does.Contain("Absent"));
                profile.scenes = new[] { new EditorBuildSettingsScene(path, false) };
                Assert.That(details.Build(SceneBuildContext.Profile, profile), Does.Contain("Disabled"));
                Assert.That(details.Build(SceneBuildContext.Explicit, null, paths), Does.Contain("Included [1]"));
                Assert.That(details.Build(SceneBuildContext.Explicit, null, new[] { path, path.Replace('/', (char)92) }),
                    Does.Contain("Duplicate [0, 1]"));
                Assert.That(UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile(), Is.EqualTo(current));
            }
            finally { EditorBuildSettings.globalScenes = global; }
        }

        [Test]
        public void SceneDetailsKeepsLiveDirtyStateAndAudioWhenRootIsInvalidOrSceneMissing()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Broken")));
            string guid = canvas.Game.Scenes.Last().UnityGuid;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var entry = scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
            entry.GameplayRoot.SetActive(true);
            EditorSceneManager.MarkSceneDirty(scene);
            var details = SceneDetails.Read(canvas, guid);
            Assert.That(details.Source, Does.Contain("Unsaved"));
            Assert.That(details.Error, Does.Contain("inactive"));
            Assert.That(details.Audio, Does.Contain("gardenMusic"));
            Assert.That(scene.isDirty, Is.True);
            EditorSceneManager.CloseScene(scene, true);
            Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
            details = SceneDetails.Read(canvas, guid);
            Assert.That(details.Source, Is.EqualTo("Missing"));
            Assert.That(details.Audio, Does.Contain("gardenMusic"));
        }

        [Test]
        public void RelinkTransfersOwnershipAndCleanOnlyRemovesTheOldNode()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Relink")));
            var config = canvas.Game;
            var target = config.Scenes.Last();
            string guid = target.UnityGuid;
            string original = AssetDatabase.GUIDToAssetPath(guid);
            string replacement = canvas.Folder + "/Relinked.unity";
            Assert.That(AssetDatabase.CopyAsset(original, replacement), Is.True);
            string next = AssetDatabase.AssetPathToGUID(replacement);
            canvas.RecordSceneIdentities(ReferenceChangePlan.Scan(canvas));
            Assert.That(canvas.Find(guid).IdentitiesVerified, Is.True);
            Assert.That(AssetDatabase.DeleteAsset(original), Is.True);
            canvas.Reconcile(canvas.Folder);
            var before = SceneImpact.Read(canvas, guid);
            Assert.That(before.Blockers, Is.Not.Empty);
            var result = GameplaySceneCommands.Relink(config, target.SceneId, next, (_, _) => true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            var after = SceneImpact.Read(canvas, guid);
            Assert.That(after.Blockers, Is.Empty);
            var clean = GameplaySceneCommands.Clean(canvas, after, _ => true);
            Assert.That(clean.Status, Is.EqualTo(CommandStatus.Success), clean.Diagnostic?.Message);
            Assert.That(config.Scenes.Single(scene => scene.SceneId == target.SceneId).UnityGuid, Is.EqualTo(next));
            Assert.That(canvas.Find(guid), Is.Null);
            Assert.That(AssetDatabase.LoadAssetAtPath<SceneAsset>(replacement), Is.Not.Null);
        }

        [Test]
        public void LegacyMissingSceneBlocksEachRemainingReferenceUntilRepaired()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Legacy")));
            var config = canvas.Game;
            var target = config.Scenes.Last();
            string guid = target.UnityGuid;
            Assert.That(AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(guid)), Is.True);
            canvas.Reconcile(canvas.Folder);
            void Trim(UnityEngine.Object asset, string field, int count)
            {
                using var data = new SerializedObject(asset);
                data.FindProperty(field).arraySize = count;
                data.ApplyModifiedPropertiesWithoutUndo();
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            var old = SceneImpact.Read(canvas, guid);
            Assert.That(old.Verified, Is.False);
            Assert.That(old.Blockers.Any(value => value.Contains("SetObjectState")), Is.True);
            Assert.That(old.Blockers.Any(value => value.Contains("LoadScene")), Is.True);
            Trim(AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(canvas.Folder + "/DoorEast.asset"), "triggerBindings", 0);
            var door = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(canvas.Folder + "/BackDoor.asset");
            Trim(door, "triggerBindings.Array.data[0].rules.Array.data[0].actions", 1);
            Assert.That(SceneImpact.Read(canvas, guid).Blockers.Length, Is.EqualTo(2));
            Trim(config.ContentConfig.Audio, "profiles", 1);
            Assert.That(SceneImpact.Read(canvas, guid).Blockers.Single(), Does.Contain("SetObjectState"));
            Assert.That(GameplaySceneCommands.Unregister(config, target.SceneId).Status, Is.EqualTo(CommandStatus.Rejected));
            Trim(door, "triggerBindings", 0);
            config.SetEntry(target.SceneId);
            Assert.That(SceneImpact.Read(canvas, guid).Blockers.Single(), Does.Contain("Entry"));
            config.SetEntry(config.Scenes.First().SceneId);
            Assert.That(SceneImpact.Read(canvas, guid).Blockers, Is.Empty);
        }

        [Test]
        public void TrashChecksFreshRuleAndGameAndKeepsNodeOnFailure()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Review")));
            var target = canvas.Game.Scenes.Last();
            var id = target.UnityGuid;
            var plan = SceneImpact.Read(canvas, id);
            string before = EditorJsonUtility.ToJson(canvas);
            Assert.That(plan.Trash(canvas, _ => false).Status, Is.EqualTo(CommandStatus.Cancelled));
            var failure = plan.Trash(canvas, _ => true, _ => false);
            Assert.That(failure.Status, Is.EqualTo(CommandStatus.Failed), failure.Diagnostic?.Message);
            Assert.That(failure.Diagnostic.Message, Does.Contain("trash"));
            Assert.That(EditorJsonUtility.ToJson(canvas), Is.EqualTo(before));
            var rules = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(canvas.Folder + "/BackDoor.asset");
            using (var data = new SerializedObject(rules))
            {
                data.FindProperty("triggerBindings").GetArrayElementAtIndex(0).FindPropertyRelative("rules")
                    .GetArrayElementAtIndex(0).FindPropertyRelative("enabled").boolValue = false;
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(rules);
            Assert.That(plan.Trash(canvas, _ => true).Status, Is.Not.EqualTo(CommandStatus.Success));
            Assert.That(AssetDatabase.GUIDToAssetPath(id), Is.EqualTo(plan.Path));
            plan = SceneImpact.Read(canvas, id);
            canvas.Initialize(game, scope);
            Assert.That(plan.Trash(canvas, _ => true).Status, Is.Not.EqualTo(CommandStatus.Success));
            Assert.That(AssetDatabase.GUIDToAssetPath(id), Is.EqualTo(plan.Path));
        }

        [Test]
        public void TrashAndRestoreKeepVerifiedIdentitiesAndNode()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Restore")));
            var target = canvas.Game.Scenes.Last();
            var guid = target.UnityGuid;
            var plan = SceneImpact.Read(canvas, guid);
            var path = plan.Path;
            var assetBytes = System.IO.File.ReadAllBytes(path);
            var meta = System.IO.File.ReadAllBytes(path + ".meta");
            var node = canvas.Find(guid).NodeId;
            var before = EditorJsonUtility.ToJson(canvas.Game);
            var result = plan.Trash(canvas, _ => true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(canvas.Find(guid).Status, Is.EqualTo(SceneStatus.Missing));
            Assert.That(canvas.Find(guid).LastObjectIds, Is.EquivalentTo(plan.Objects));
            var missing = SceneImpact.Read(canvas, guid);
            Assert.That(missing.Verified, Is.True);
            Assert.That(missing.Blockers.Length, Is.GreaterThanOrEqualTo(4));
            Assert.That(GameplaySceneCommands.Unregister(canvas.Game, target.SceneId).Status, Is.EqualTo(CommandStatus.Rejected));
            System.IO.File.WriteAllBytes(path, assetBytes);
            System.IO.File.WriteAllBytes(path + ".meta", meta);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            canvas.Reconcile(canvas.Folder);
            Assert.That(canvas.Find(guid).NodeId, Is.EqualTo(node));
            Assert.That(canvas.Find(guid).Status, Is.EqualTo(SceneStatus.Available));
            Assert.That(EditorJsonUtility.ToJson(canvas.Game), Is.EqualTo(before));
            Assert.That(GameplaySceneCommands.Clean(canvas, missing, _ => true).Status, Is.EqualTo(CommandStatus.Rejected));
        }

        [Test]
        public void EntryCanLeaveMissingSceneAndOnlyEntryFieldChanges()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Entry")));
            var config = canvas.Game;
            var previous = config.EntrySceneId;
            var target = config.Scenes.Last();
            Assert.That(AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(config.Scenes.First().UnityGuid)), Is.True);
            var before = EditorJsonUtility.ToJson(config);
            var result = GameplaySceneCommands.SetEntry(config, target.UnityGuid);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            var expected = before.Replace("\"entrySceneId\":{\"value\":\"" + previous + "\"}",
                "\"entrySceneId\":{\"value\":\"" + target.SceneId + "\"}");
            Assert.That(EditorJsonUtility.ToJson(config), Is.EqualTo(expected));
            Assert.That(config.Scenes.First().SceneId, Is.EqualTo(previous));
            Assert.That(config.EntrySceneId, Is.EqualTo(target.SceneId));
            Undo.PerformUndo();
            Assert.That(EditorJsonUtility.ToJson(config), Is.EqualTo(before));
            Undo.PerformRedo();
            Assert.That(config.EntrySceneId, Is.EqualTo(target.SceneId));
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssetIfDirty(config);
            Assert.That(System.IO.File.ReadAllText(AssetDatabase.GetAssetPath(config)), Does.Contain("entrySceneId:"));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GetAssetPath(config)).EntrySceneId,
                Is.EqualTo(target.SceneId));
        }

        [Test]
        public void ClosedScenesReportBothRulesAndAudioWithoutOpeningScenes()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Impact")));
            var target = canvas.Game.Scenes.Last();
            canvas.SetHidden(canvas.Game.Scenes.First().UnityGuid, true);
            var sameName = SceneImpact.Read(canvas, garden);
            Assert.That(sameName.References, Is.Empty);
            Assert.That(sameName.Registration, Is.Null);
            var snapshot = EditorJsonUtility.ToJson(canvas);
            Assert.Throws<OperationCanceledException>(() => SceneImpact.Read(canvas, target.UnityGuid, () => true));
            var impact = SceneImpact.Read(canvas, target.UnityGuid);
            var loads = impact.References.Where(row => row.Location.Field == "action.args.scene.value").ToArray();
            Assert.That(loads.Length, Is.EqualTo(2));
            Assert.That(loads.Select(row => row.Context.Disabled), Is.EquivalentTo(new[] { true, false }));
            Assert.That(loads.All(row => !string.IsNullOrEmpty(row.Location.RuleId) &&
                !string.IsNullOrEmpty(row.Location.MemberId) && row.Context.SceneGuid == canvas.Game.Scenes[0].UnityGuid), Is.True);
            Assert.That(impact.References.Count(row => row.Location.Field.StartsWith("profiles.")), Is.EqualTo(1));
            Assert.That(impact.Links, Is.Empty);
            Assert.That(impact.Objects.Length, Is.EqualTo(2));
            Assert.That(impact.Profiles.Single(), Does.Contain("gardenAmbience"));
            Assert.That(loads.Any(row => row.Context.Hierarchy.Contains("DoorWest")), Is.True);
            Assert.That(loads.Any(row => row.Context.Hierarchy.Contains("DoorEast")), Is.True);
            Assert.That(EditorJsonUtility.ToJson(canvas), Is.EqualTo(snapshot));
            impact.Verify(canvas);
            canvas.ConnectPresentation(canvas.Find(target.UnityGuid), canvas.Find(canvas.Game.Scenes[0].UnityGuid));
            Assert.Throws<InvalidOperationException>(() => impact.Verify(canvas));
        }

        [Test]
        public void SceneManagementFixtureHasNoDrawnLinksAndUsesClosedScenes()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Fixture")));
            var config = canvas.Game;
            var before = EditorJsonUtility.ToJson(config);
            Assert.That(config.Scenes.Count, Is.EqualTo(2));
            Assert.That(canvas.PresentationEdges, Is.Empty);
            Assert.That(config.ContentConfig.Audio.Profiles.Count, Is.EqualTo(2));
            foreach (var scene in config.Scenes)
                Assert.That(SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(scene.UnityGuid)).isLoaded, Is.False);
            Assert.That(EditorJsonUtility.ToJson(config), Is.EqualTo(before));
        }

        [Test]
        public void EntryRejectsUnsavedInvalidDuplicateAndFailedWrites()
        {
            Assert.That(GameplaySceneCommands.SetEntry(game, kitchen).Status, Is.EqualTo(CommandStatus.Rejected));
            var target = GameplaySceneCommands.Register(game, garden).Value;
            var scene = Open(garden);
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Gameplay");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Camera", typeof(Camera), typeof(AudioListener));
            Assert.That(GameplaySceneCommands.Setup(game, garden, root).Status, Is.EqualTo(CommandStatus.Success));
            void Rejected()
            {
                Assert.That(GameplaySceneCommands.SetEntry(game, garden).Status, Is.EqualTo(CommandStatus.Rejected));
                Assert.That(game.EntrySceneId.IsValid, Is.False);
            }
            Rejected();
            root.SetActive(true);
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            Rejected();
            root.SetActive(false);
            camera.GetComponent<Camera>().enabled = false;
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            Rejected();
            camera.GetComponent<Camera>().enabled = true;
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            game.AddScene(target);
            Rejected();
            game.RemoveScene(target);
            string before = EditorJsonUtility.ToJson(game);
            var failure = GameplaySceneCommands.SetEntry(game, garden, _ => throw new System.IO.IOException("Write failed"));
            Assert.That(failure.Status, Is.EqualTo(CommandStatus.Failed), failure.Diagnostic?.Message);
            Assert.That(EditorJsonUtility.ToJson(game), Is.EqualTo(before));
        }

        [Test]
        public void DirtySceneAndDirtyRuleBlockTrashUntilSavedAndRescanned()
        {
            var canvas = CreateSceneWorkspace(AssetDatabase.GUIDToAssetPath(AssetDatabase.CreateFolder(folder, "Dirty")));
            var guid = canvas.Game.Scenes.Last().UnityGuid;
            var scene = Open(guid);
            EditorSceneManager.MarkSceneDirty(scene);
            var dirty = SceneImpact.Read(canvas, guid);
            Assert.That(dirty.DirtySources, Does.Contain(scene.path));
            Assert.That(dirty.Trash(canvas, _ => true).Status, Is.Not.EqualTo(CommandStatus.Success));
            Assert.That(scene.isDirty, Is.True);
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            var rules = AssetDatabase.LoadAssetAtPath<ObjectRuleSet>(canvas.Folder + "/BackDoor.asset");
            EditorUtility.SetDirty(rules);
            Assert.That(SceneImpact.Read(canvas, guid).DirtySources, Does.Contain(AssetDatabase.GetAssetPath(rules)));
            AssetDatabase.SaveAssetIfDirty(rules);
            var saved = SceneImpact.Read(canvas, guid);
            var result = saved.Trash(canvas, _ => true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
        }

        [Test]
        public void SetEntryRequiresSavedGameplayBindingsAndPreservesRegistration()
        {
            var registration = GameplaySceneCommands.Register(game, garden).Value;
            Assert.That(GameplaySceneCommands.SetEntry(game, garden).Status, Is.EqualTo(CommandStatus.Rejected));
            var scene = Open(garden);
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Gameplay");
            ObjectFactory.CreateGameObject(scene, HideFlags.None, "Camera", typeof(Camera), typeof(AudioListener));
            Assert.That(GameplaySceneCommands.Setup(game, garden, root).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            var result = GameplaySceneCommands.SetEntry(game, garden);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(GameplaySceneCommands.SetEntry(game, garden).Revision, Is.EqualTo(result.Revision));
            Assert.That(game.EntrySceneId, Is.EqualTo(registration.SceneId));
            Assert.That(game.Scenes.Count, Is.EqualTo(1));
            Undo.PerformUndo();
            Assert.That(game.EntrySceneId.IsValid, Is.False);
        }

        [Test]
        public void CatalogResolvesRegisteredScenesOutsideScopeAndRecentlyDeletedAssets()
        {
            var registered = GameplaySceneCommands.Register(game, garden);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            Assert.That(registered.Value.SceneId.IsValid, Is.True);
            Assert.That(registered.Value.UnityGuid, Is.EqualTo(garden));
            Assert.That(registered.Value.DisplayName, Is.EqualTo("Garden"));
            Assert.That(GameplaySceneCommands.Register(game, garden).Value.SceneId, Is.EqualTo(registered.Value.SceneId));

            var map = new SceneRegistrationMap(game.Scenes);
            Assert.That(map.Find(registered.Value.SceneId), Is.SameAs(map.Find(garden.ToUpperInvariant())));
            Assert.Throws<InvalidOperationException>(() => new SceneRegistrationMap(new[] { registered.Value, registered.Value }));
            var initial = map.Read(scope, new[] { garden, garden.ToUpperInvariant() });
            Assert.That(initial.Scenes.Count, Is.EqualTo(2));
            Assert.That(initial.Scenes.All(info => info.ScopeStatus == SceneStatus.Available &&
                info.OpenStatus == SceneOpenStatus.Unloaded), Is.True);

            Assert.That(SceneAssetCommands.Move(garden, folder).Status, Is.EqualTo(CommandStatus.Success));
            var moved = map.Read(scope, null);
            var gardenInfo = moved.Scenes.Single(info => info.UnityGuid == garden);
            Assert.That(gardenInfo.ScopeStatus, Is.EqualTo(SceneStatus.OutsideScope));
            Assert.That(moved.Revision, Is.GreaterThan(initial.Revision));
            Assert.That(AssetDatabase.DeleteAsset(gardenInfo.Path), Is.True);
            Assert.That(AssetDatabase.AssetPathToGUID(gardenInfo.Path), Is.EqualTo(garden));
            Assert.That(AssetDatabase.AssetPathToGUID(gardenInfo.Path, AssetPathToGUIDOptions.OnlyExistingAssets), Is.Empty);
            var deleted = map.Read(scope, null).Scenes.Single(info => info.UnityGuid == garden);
            Assert.That(deleted.ScopeStatus, Is.EqualTo(SceneStatus.Missing));
            Assert.That(deleted.OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));
        }

        [Test]
        public void CreatePreservesDirtyUntitledScene()
        {
            var previous = SceneManager.GetActiveScene();
            var untitled = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                .FirstOrDefault(scene => string.IsNullOrEmpty(scene.path));
            bool reuseDirty = untitled.IsValid() && untitled.isDirty;
            bool replaceScratch = untitled.IsValid() && !reuseDirty && SceneManager.sceneCount == 1;
            var previousSetup = previous.rootCount == 0 ? NewSceneSetup.EmptyScene : NewSceneSetup.DefaultGameObjects;
            Assume.That(reuseDirty || replaceScratch || !untitled.IsValid(),
                "Run with saved scenes or an Untitled scratch scene.");

            if (!reuseDirty)
                untitled = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,
                    replaceScratch ? NewSceneMode.Single : NewSceneMode.Additive);
            try
            {
                Assert.That(SceneManager.GetActiveScene() == untitled || SceneManager.SetActiveScene(untitled), Is.True);
                if (!reuseDirty)
                {
                    ObjectFactory.CreateGameObject(untitled, HideFlags.None, "Unsaved");
                    EditorSceneManager.MarkSceneDirty(untitled);
                }
                var roots = untitled.GetRootGameObjects();
                int openCount = SceneManager.sceneCount;

                var result = SceneAssetCommands.CreateScene(scope, "Pantry");
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
                Assert.That(SceneCatalog.Resolve(result.Value, scope).OpenStatus, Is.EqualTo(SceneOpenStatus.Unloaded));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(untitled));
                Assert.That(SceneManager.sceneCount, Is.EqualTo(openCount));
                Assert.That(untitled.GetRootGameObjects(), Is.EqualTo(roots));
                Assert.That(untitled.path, Is.Empty);
                Assert.That(untitled.isDirty, Is.True);
            }
            finally
            {
                if (reuseDirty)
                    SceneManager.SetActiveScene(previous);
                else if (replaceScratch)
                {
                    // Save only the test's discarded scratch contents to avoid Unity's unsaved-scene dialog.
                    EditorSceneManager.SaveScene(untitled, folder + "/DiscardedScratch.unity");
                    EditorSceneManager.NewScene(previousSetup, NewSceneMode.Single);
                }
                else
                {
                    SceneManager.SetActiveScene(previous);
                    EditorSceneManager.CloseScene(untitled, true);
                }
            }
        }

        [Test]
        public void OpenAdditiveTwicePreservesActiveSceneUntilRequested()
        {
            var before = SceneManager.GetActiveScene();
            int count = SceneManager.sceneCount;
            Open(kitchen);
            var first = SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(kitchen));
            Open(kitchen);
            Assert.That(SceneManager.sceneCount, Is.EqualTo(count + 1));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(before));
            Assert.That(SceneCatalog.Resolve(kitchen, scope).OpenStatus, Is.EqualTo(SceneOpenStatus.Loaded));

            var result = SceneAssetCommands.OpenAdditive(kitchen, makeActive: true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(first));
        }

        [Test]
        public void RenameAndMoveRequireAnActuallySavedSceneAndKeepGuid()
        {
            var scene = Open(kitchen);
            string original = scene.path;
            ObjectFactory.CreateGameObject(scene, HideFlags.None, "Unsaved change");
            EditorSceneManager.MarkSceneDirty(scene);
            Assert.That(SceneAssetCommands.Rename(kitchen, "Pantry", _ => DirtySceneChoice.Cancel).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(SceneAssetCommands.Rename(kitchen, "Pantry", _ => DirtySceneChoice.DontSave).Status,
                Is.EqualTo(CommandStatus.Rejected));
            Assert.That(SceneAssetCommands.Move(kitchen, folder, _ => DirtySceneChoice.Save, _ => false).Status,
                Is.EqualTo(CommandStatus.Failed));
            Assert.That(SceneAssetCommands.Move(kitchen, folder, _ => DirtySceneChoice.Save, _ => true).Status,
                Is.EqualTo(CommandStatus.Rejected));
            Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(original));
            Assert.That(scene.isDirty, Is.True);

            Assert.That(SceneAssetCommands.Rename(kitchen, "Garden").Status, Is.EqualTo(CommandStatus.Rejected));
            var rename = SceneAssetCommands.Rename(kitchen, "Pantry.unity", _ => DirtySceneChoice.Save);
            Assert.That(rename.Status, Is.EqualTo(CommandStatus.Success), rename.Diagnostic?.Message);
            Assert.That(scene.isDirty, Is.False);
            var move = SceneAssetCommands.Move(kitchen, folder);
            Assert.That(move.Status, Is.EqualTo(CommandStatus.Success), move.Diagnostic?.Message);
            Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(folder + "/Pantry.unity"));
        }

        [Test]
        public void TrashCancellationAndFailureAfterCommitHaveDifferentResults()
        {
            var scene = Open(garden);
            EditorSceneManager.MarkSceneDirty(scene);
            Assert.That(SceneAssetCommands.Trash(garden, _ => false).Status, Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(SceneAssetCommands.Trash(garden, _ => true, _ => DirtySceneChoice.Cancel).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(scene.isLoaded && scene.isDirty, Is.True);
            var partial = SceneAssetCommands.Trash(garden, _ => true, _ => DirtySceneChoice.DontSave,
                afterTrash: () => throw new InvalidOperationException("Injected reconciliation failure"));
            Assert.That(partial.Status, Is.EqualTo(CommandStatus.PartialSuccess), partial.Diagnostic?.Message);
            Assert.That(partial.Value, Is.EqualTo(garden));
            Assert.That(partial.Diagnostic.FixAction, Is.EqualTo("Refresh"));
            Assert.That(SceneCatalog.Resolve(garden, scope).ScopeStatus, Is.EqualTo(SceneStatus.Missing));
        }

        [Test]
        public void TrashKeepsReplacementAssetWhenSceneCloseChangesItsPath()
        {
            var scene = Open(garden);
            string confirmedPath = scene.path;
            string movedPath = folder + "/Garden.unity";
            string kitchenPath = AssetDatabase.GUIDToAssetPath(kitchen);
            void ReplaceAfterClose(Scene closed)
            {
                if (closed != scene)
                    return;

                Assert.That(AssetDatabase.MoveAsset(confirmedPath, movedPath), Is.Empty);
                Assert.That(AssetDatabase.MoveAsset(kitchenPath, confirmedPath), Is.Empty);
            }

            EditorSceneManager.sceneClosed += ReplaceAfterClose;
            try
            {
                var result = SceneAssetCommands.Trash(garden, _ => true);
                Assert.That(result.Status, Is.EqualTo(CommandStatus.Failed), result.Diagnostic?.Message);
                Assert.That(AssetDatabase.GUIDToAssetPath(kitchen), Is.EqualTo(confirmedPath));
                Assert.That(AssetDatabase.GUIDToAssetPath(garden), Is.EqualTo(movedPath));
                Assert.That(SceneManager.GetSceneByPath(movedPath).isLoaded, Is.True);
            }
            finally
            {
                EditorSceneManager.sceneClosed -= ReplaceAfterClose;
            }
        }

        [Test]
        public void RelinkPreservesEntryIdAndUnregisterProtectsEntry()
        {
            var registered = GameplaySceneCommands.Register(game, kitchen);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            // Model Kitchen as entry without adding another membership.
            using (var data = new SerializedObject(game))
            {
                data.FindProperty("entrySceneId").FindPropertyRelative("value").stringValue = registered.Value.SceneId.ToString();
                data.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssetIfDirty(game);

            var id = registered.Value.SceneId;
            Assert.That(GameplaySceneCommands.Unregister(game, id).Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(AssetDatabase.DeleteAsset(AssetDatabase.GUIDToAssetPath(kitchen)), Is.True);
            Assert.That(GameplaySceneCommands.Relink(game, id, garden, (_, _) => false).Status,
                Is.EqualTo(CommandStatus.Cancelled));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(kitchen));

            var stale = GameplaySceneCommands.Relink(game, id, garden, (_, _) =>
            {
                Assert.That(SceneAssetCommands.Move(garden, folder).Status, Is.EqualTo(CommandStatus.Success));
                return true;
            });
            Assert.That(stale.Status, Is.EqualTo(CommandStatus.Rejected));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(kitchen));

            var result = GameplaySceneCommands.Relink(game, id, garden, (_, _) => true);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            Assert.That(game.Scenes.Single().SceneId, Is.EqualTo(id));
            Assert.That(game.Scenes.Single().UnityGuid, Is.EqualTo(garden));
            Assert.That(game.Scenes.Single().DisplayName, Is.EqualTo("Kitchen"));
            Assert.That(game.EntrySceneId, Is.EqualTo(id));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameConfig>(AssetDatabase.GetAssetPath(game)).Scenes.Single().UnityGuid,
                Is.EqualTo(garden));
        }

        [Test]
        public void DestinationPointsKeepIdentityAndRejectInvalidAnchors()
        {
            GameplaySceneCommands.Register(game, kitchen);
            var scene = Open(kitchen);
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Root");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Camera", typeof(Camera), typeof(AudioListener));
            var anchor = ObjectFactory.CreateGameObject(scene, HideFlags.None, "West").transform;
            anchor.SetParent(root.transform);
            GameplaySceneCommands.Setup(game, kitchen, root);
            var entry = scene.GetRootGameObjects().Select(o => o.GetComponent<AdventureSceneEntry>()).Single(e => e);
            Assert.That(entry.Points, Is.Empty);
            Assert.That(JsonUtility.FromJson<ActionArgs>("{}").DestinationPointId, Is.Empty);
            using var data = new SerializedObject(entry);
            var points = data.FindProperty("points");
            var west = SceneEntryInspector.AddPoint(points);
            string id = west.FindPropertyRelative("id").stringValue;
            west.FindPropertyRelative("cameraAnchor").objectReferenceValue = anchor;
            SceneEntryInspector.AddPoint(points);
            data.ApplyModifiedProperties();
            Assert.That(entry.PointError(1, camera.transform), Does.Contain("cameraAnchor"));
            Undo.IncrementCurrentGroup();
            points.GetArrayElementAtIndex(0).FindPropertyRelative("label").stringValue = "Renamed";
            points.MoveArrayElement(0, 1);
            data.ApplyModifiedProperties();
            Assert.That(entry.Points[1].Id, Is.EqualTo(id));
            Assert.That(entry.PointError(1, camera.transform), Is.Null);
            Undo.PerformUndo();
            Assert.That(entry.Points[0].Id, Is.EqualTo(id));
            data.Update();
            points.GetArrayElementAtIndex(1).FindPropertyRelative("id").stringValue = id;
            data.ApplyModifiedProperties();
            Assert.That(entry.PointError(0, camera.transform), Does.Contain("id"));
            points.arraySize = 1;
            data.FindProperty("playerRoot").objectReferenceValue = camera.transform;
            data.ApplyModifiedProperties();
            Assert.That(entry.PlayerError(camera.transform), Is.Not.Null);
            data.FindProperty("playerRoot").objectReferenceValue = anchor;
            data.ApplyModifiedProperties();
            Assert.That(entry.PointError(0, camera.transform), Is.Not.Null);
            data.FindProperty("playerRoot").objectReferenceValue = null;
            data.ApplyModifiedProperties();
            anchor.SetParent(null);
            SceneManager.MoveGameObjectToScene(anchor.gameObject, Open(garden));
            Assert.That(entry.PointError(0, camera.transform), Does.Contain("cameraAnchor"));
        }

        [Test]
        public void SetupGroupsBindingsAndPersistsInactiveRootWithUndoableArtMode()
        {
            var registered = GameplaySceneCommands.Register(game, kitchen);
            Assert.That(registered.Status, Is.EqualTo(CommandStatus.Success), registered.Diagnostic?.Message);
            var scene = Open(kitchen);
            var root = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Selected Gameplay Root");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Kitchen Camera", typeof(Camera), typeof(AudioListener));
            var collider = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Kitchen Collider", typeof(BoxCollider2D));
            var setup = GameplaySceneCommands.Setup(game, kitchen, root);
            Assert.That(setup.Status, Is.EqualTo(CommandStatus.Success), setup.Diagnostic?.Message);
            var entry = scene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>()).Single(item => item);
            Assert.That(entry.SceneId, Is.EqualTo(registered.Value.SceneId));
            Assert.That(entry.GameplayRoot, Is.SameAs(root));
            Assert.That(entry.Bindings, Is.EquivalentTo(new Component[]
                { camera.GetComponent<Camera>(), camera.GetComponent<AudioListener>(), collider.GetComponent<BoxCollider2D>() }));
            Assert.That(root.activeSelf, Is.False);

            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, true).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(root.activeSelf, Is.True);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(root.activeSelf, Is.False);
            Undo.PerformRedo();
            Assert.That(root.activeSelf, Is.True);
            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, false).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(EditorSceneManager.SaveScene(scene), Is.True);
            Assert.That(EditorSceneManager.CloseScene(scene, true), Is.True);
            scene = Open(kitchen);
            entry = scene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>()).Single(item => item);
            Assert.That(entry.GameplayRoot.activeSelf, Is.False);
            Assert.That(entry.Bindings.Count, Is.EqualTo(3));

            Assert.That(GameplaySceneCommands.Unregister(game, registered.Value.SceneId).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(game.Scenes, Is.Empty);
            Assert.That(GameplaySceneCommands.Register(game, kitchen).Value.SceneId, Is.EqualTo(entry.SceneId));
        }

        [Test]
        public void ReplacingGameplayRootKeepsExistingBindingsVisibleInArtMode()
        {
            Assert.That(GameplaySceneCommands.Register(game, kitchen).Status, Is.EqualTo(CommandStatus.Success));
            var scene = Open(kitchen);
            var before = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Original root");
            var camera = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Camera", typeof(Camera));
            Assert.That(GameplaySceneCommands.Setup(game, kitchen, before).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(before.activeSelf, Is.False);

            var replacement = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Replacement root");
            Assert.That(GameplaySceneCommands.Setup(game, kitchen, replacement).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(replacement.activeSelf, Is.False);
            Assert.That(before.transform.parent, Is.EqualTo(replacement.transform));
            Assert.That(GameplaySceneCommands.SetArtMode(game, kitchen, true).Status, Is.EqualTo(CommandStatus.Success));
            Assert.That(camera.activeInHierarchy, Is.True);
        }

        private static Scene Open(string guid)
        {
            var result = SceneAssetCommands.OpenAdditive(guid);
            Assert.That(result.Status, Is.EqualTo(CommandStatus.Success), result.Diagnostic?.Message);
            return SceneManager.GetSceneByPath(AssetDatabase.GUIDToAssetPath(guid));
        }
    }
}
