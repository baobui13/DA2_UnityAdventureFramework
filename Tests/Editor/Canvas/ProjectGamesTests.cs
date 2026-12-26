using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Editor.Tests.Canvas
{
    public sealed class ProjectGamesTests
    {
        private static string Key => "DA2.AdventureWorkspace." + Application.dataPath;
        private string folder;
        private readonly Dictionary<string, string> saved = new();
        private readonly List<string> views = new();
        private GameSetupWindow setup;
        private AdventureCanvasWindow canvas;

        [SetUp]
        public void Prepare()
        {
            folder = "Assets/DA2Games_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", folder.Substring(7));
            foreach (var key in new[] { Key, Key + ".History" })
            {
                saved[key] = EditorPrefs.HasKey(key) ? EditorPrefs.GetString(key) : null;
                EditorPrefs.DeleteKey(key);
            }
        }

        [TearDown]
        public void Cleanup()
        {
            try
            {
                if (setup) setup.Close();
                if (canvas) canvas.Close();
                AssetDatabase.DeleteAsset(folder);
            }
            finally
            {
                foreach (var prefix in views)
                    foreach (var suffix in new[] { ".X", ".Y", ".Zoom", ".Snap" })
                        EditorPrefs.DeleteKey(prefix + suffix);
                views.Clear();
                foreach (var pair in saved)
                    if (pair.Value == null) EditorPrefs.DeleteKey(pair.Key);
                    else EditorPrefs.SetString(pair.Key, pair.Value);
            }
        }

        private static string Id(UnityEngine.Object asset) =>
            AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));

        private CanvasWorkspace Make(string parent)
        {
            AssetDatabase.CreateFolder(folder, parent);
            var result = GameSetup.Create(folder + "/" + parent, "Same");
            Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
            var workspace = GameSetup.Open(result.Value).Value;
            views.Add(Key + "." + Id(workspace) + ".View");
            return workspace;
        }

        [UnityTest]
        public IEnumerator ResetAfterLayoutPreservesOtherWorkspace()
        {
            RequireWindow();
            string path = AssetDatabase.GetAssetPath(Make("A"));
            Make("B");
            var a = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            EditorPrefs.SetFloat(views[1] + ".Zoom", .5f);
            EditorPrefs.SetFloat(views[0] + ".Zoom", 2f);
            EditorPrefs.SetBool(views[0] + ".Snap", true);
            Assert.AreEqual(CommandStatus.Success, AdventureCanvasWindow.OpenFor(a).Status);
            canvas = EditorWindow.GetWindow<AdventureCanvasWindow>();
            yield return null;
            var viewport = canvas.rootVisualElement.Q<CanvasViewport>();
            Assert.IsTrue(viewport.Snap);
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 2 }))
            {
                down.target = viewport;
                viewport.SendEvent(down);
            }
            Assert.IsTrue(viewport.IsGesturing);
            CanvasPreferences.Reset(() => a, (_, _, _, _) =>
            {
                Assert.Fail("Reset must reject active gestures before confirmation.");
                return false;
            });
            viewport.CancelGesture();
            Assert.IsTrue(viewport.Snap);
            var bytes = System.IO.File.ReadAllBytes(path);
            var dirty = EditorUtility.IsDirty(a);
            CanvasPreferences.Reset(() => a, (_, _, _, _) => false);
            Assert.IsTrue(EditorPrefs.HasKey(Key));
            Assert.IsTrue(viewport.Snap);
            for (int i = 0; i < 2; i++)
            {
                CanvasPreferences.Reset(() => a, (_, _, _, _) => true);
                yield return null;
                yield return null;
                Assert.IsFalse(viewport.Snap);
                Assert.IsFalse(EditorPrefs.HasKey(views[0] + ".Zoom"));
                Assert.IsFalse(EditorPrefs.HasKey(Key));
                Assert.IsFalse(EditorPrefs.HasKey(Key + ".History"));
                Assert.AreEqual(.5f, EditorPrefs.GetFloat(views[1] + ".Zoom"));
                Assert.AreEqual(dirty, EditorUtility.IsDirty(a));
                CollectionAssert.AreEqual(bytes, System.IO.File.ReadAllBytes(path));
            }
        }

        [UnityTest]
        public IEnumerator EmptyWorkspaceResetsToIdentityWithoutUndo()
        {
            RequireWindow();
            var empty = ScriptableObject.CreateInstance<CanvasWorkspace>();
            empty.Initialize(null, folder);
            AssetDatabase.CreateAsset(empty, folder + "/Empty.asset");
            var prefix = CanvasPreferences.ViewKey(empty);
            views.Add(prefix);
            EditorPrefs.SetFloat(prefix + ".Zoom", 1.75f);
            EditorPrefs.SetFloat(prefix + ".X", 31);
            canvas = EditorWindow.GetWindow<AdventureCanvasWindow>();
            canvas.Bind(empty, SceneCatalog.Reader);
            yield return null;
            var viewport = canvas.rootVisualElement.Q<CanvasViewport>();
            Assert.IsEmpty(empty.Nodes);
            int group = Undo.GetCurrentGroup();
            CanvasPreferences.Reset(() => empty, (_, _, _, _) => true);
            Assert.AreEqual(group, Undo.GetCurrentGroup());
            yield return null;
            Assert.AreEqual(Vector2.zero, viewport.GraphToView(Vector2.zero));
            Assert.AreEqual(Vector2.one, viewport.GraphToView(Vector2.one));
            Assert.IsFalse(EditorPrefs.HasKey(prefix + ".Zoom"));
        }

        [Test]
        public void ControlOpenChoosesFirstWorkspaceWithoutRecordingHistory()
        {
            var a = Make("A");
            Assert.IsTrue(AssetDatabase.CopyAsset(AssetDatabase.GetAssetPath(a), folder + "/0.asset"));
            Assert.AreEqual(folder + "/0.asset", AssetDatabase.GetAssetPath(GameSetup.Open(a.Game).Value));
            Assert.IsFalse(EditorPrefs.HasKey(Key));
            Assert.IsFalse(EditorPrefs.HasKey(Key + ".History"));
        }

        [Test]
        public void DuplicateIdsAndQueryBudget()
        {
            var filters = new List<string>();
            string[] Find(string filter)
            {
                filters.Add(filter);
                return AssetDatabase.FindAssets(filter, new[] { folder });
            }
            GameRow[] Read(int expected)
            {
                filters.Clear();
                int opened = 0;
                void OnOpen(UnityEngine.SceneManagement.Scene scene, OpenSceneMode mode) => opened++;
                EditorSceneManager.sceneOpened += OnOpen;
                GameRow[] rows;
                try { rows = ProjectGames.Query(Find); }
                finally { EditorSceneManager.sceneOpened -= OnOpen; }
                Assert.Zero(opened);
                CollectionAssert.AreEquivalent(new[] { "t:GameConfig", "t:CanvasWorkspace" }, filters);
                Assert.AreEqual(expected, rows.Length);
                Assert.AreEqual(expected, rows.Select(row => row.ConfigGuid).Distinct().Count());
                return rows;
            }

            Read(0);
            var a = Make("A");
            var path = AssetDatabase.GetAssetPath(a.Game);
            var guid = Id(a.Game);
            Assert.IsTrue(AssetDatabase.CopyAsset(path, folder + "/Copy.asset"));
            var pair = Read(2);
            Assert.IsTrue(pair.All(row => row.DuplicateId && !row.LastOpened.HasValue));
            Assert.IsFalse(pair[0].NeedsRepair);
            Assert.IsTrue(pair[1].NeedsRepair);
            Assert.IsNull(pair[1].WorkspacePath);
            Assert.AreEqual(AssetDatabase.GetAssetPath(a), pair[0].WorkspacePath);
            for (int i = 0; i < 18; i++)
                Assert.IsTrue(AssetDatabase.CopyAsset(path, folder + $"/Copy{i}.asset"));
            var all = Read(20);
            CollectionAssert.IsOrdered(all.Select(row => row.Path).ToArray(), StringComparer.Ordinal);
            CanvasPreferences.RecordOpen(a);
            Assert.IsEmpty(AssetDatabase.MoveAsset(path, folder + "/Z.asset"));
            Assert.IsEmpty(AssetDatabase.MoveAsset(all[0].EntryPath, folder + "/Garden.unity"));
            var moved = Read(20)[0];
            Assert.AreEqual(guid, moved.ConfigGuid);
            Assert.AreEqual(folder + "/Z.asset", moved.Path);
            Assert.AreEqual(folder + "/Garden.unity", moved.EntryPath);
            Assert.IsNotNull(moved.LastOpened);
            Assert.IsTrue(AssetDatabase.DeleteAsset(moved.EntryPath));
            Assert.IsTrue(Read(20).All(row => row.EntryPath == null && row.NeedsRepair));
            Assert.IsTrue(AssetDatabase.DeleteAsset(moved.Path));
            Assert.IsTrue(Read(19).All(row => row.ConfigGuid != guid));
            Assert.IsEmpty(CanvasPreferences.ReadHistory());
        }

        private static void RequireWindow()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Use a graphics device for attached Editor windows.");
            if (EditorWindow.HasOpenInstances<AdventureCanvasWindow>())
                Assert.Ignore("Close the existing Adventure Canvas before running the isolated window fixture.");
        }

        private static void Submit(Button button)
        {
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }

        [UnityTest]
        public IEnumerator ProjectChangedRefreshesOnceAndRepaintDoesNotScan()
        {
            RequireWindow();
            int queries = 0;
            setup = ScriptableObject.CreateInstance<GameSetupWindow>();
            setup.FindAssets = filter =>
            {
                queries++;
                return AssetDatabase.FindAssets(filter, new[] { folder });
            };
            setup.ShowUtility();
            var root = setup.rootVisualElement;
            var list = root.Q<ScrollView>("project-games");
            Assert.That(list.Q<Label>().text, Does.Contain("Create"));
            Assert.IsNotNull(root.Query<ObjectField>().ToList().Find(field => field.objectType == typeof(GameConfig)));
            yield return null;
            queries = 0;
            for (int i = 0; i < 20; i++)
            {
                var game = ScriptableObject.CreateInstance<GameConfig>();
                game.Initialize("");
                AssetDatabase.CreateAsset(game, folder + $"/Title{i}.asset");
            }
            for (int i = 0; i < 10 && queries == 0; i++) yield return null;
            Assert.AreEqual(2, queries);
            Assert.AreEqual(20, list.childCount);
            Assert.That(list.Q<Button>().text, Does.Contain("Title0  ·  Never opened"));
            Assert.That(list.Q<Button>().text, Does.Contain("Broken Entry"));
            queries = 0;
            for (int i = 0; i < 30; i++)
            {
                setup.Repaint();
                yield return null;
            }
            Assert.Zero(queries);
            Submit(root.Q<Button>("refresh-games"));
            Assert.AreEqual(2, queries);
        }

        [UnityTest]
        public IEnumerator SelectionAndOpenUseGuidAndPreserveIndependentViews()
        {
            RequireWindow();
            var path = AssetDatabase.GetAssetPath(Make("A"));
            var b = Make("B");
            var a = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            var copy = new SerializedObject(b.Game);
            copy.FindProperty("gameId").FindPropertyRelative("value").stringValue = a.Game.GameId.ToString();
            copy.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(b.Game);
            var profile = UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile();
            var scenes = EditorSceneManager.GetSceneManagerSetup().Select(scene => scene.path).ToArray();
            var start = EditorSceneManager.playModeStartScene;
            EditorPrefs.SetFloat(views[0] + ".X", 21);
            EditorPrefs.SetFloat(views[0] + ".Zoom", 1.5f);
            EditorPrefs.SetBool(views[0] + ".Snap", true);
            EditorPrefs.SetFloat(views[1] + ".X", -14);
            EditorPrefs.SetFloat(views[1] + ".Zoom", 0.5f);
            EditorPrefs.SetString(Key + ".History", "not-json");

            setup = ScriptableObject.CreateInstance<GameSetupWindow>();
            setup.FindAssets = filter => AssetDatabase.FindAssets(filter, new[] { folder });
            setup.ShowUtility();
            canvas = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            canvas.ShowUtility();
            var root = setup.rootVisualElement;
            var field = root.Query<ObjectField>().ToList().Single(f => f.objectType == typeof(GameConfig));
            var open = root.Q<Button>("open-existing");
            var list = root.Q<ScrollView>("project-games");
            Assert.That(list.Q<Button>(Id(a.Game)).text, Does.Contain("Duplicate GameId"));
            Submit(list.Q<Button>(Id(a.Game)));
            Assert.AreEqual(a.Game, field.value);
            Assert.IsFalse(EditorPrefs.HasKey(Key));
            Assert.AreEqual("not-json", EditorPrefs.GetString(Key + ".History"));
            Submit(open);
            yield return null;
            Check(a, 21, 1.5f, true);
            var first = CanvasPreferences.ReadHistory()[Id(a.Game)];
            var history = EditorPrefs.GetString(Key + ".History");
            canvas.CreateGUI();
            Assert.AreEqual(history, EditorPrefs.GetString(Key + ".History"));
            field.value = b.Game;
            Assert.AreEqual(AssetDatabase.GetAssetPath(b), root.Q<Label>("workspace-path").text);
            Check(a, 21, 1.5f, true);

            var viewport = canvas.rootVisualElement.Q<CanvasViewport>();
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 2 }))
            {
                down.target = viewport;
                viewport.SendEvent(down);
            }
            Assert.IsTrue(viewport.IsGesturing);
            Assert.AreEqual(CommandStatus.Rejected, AdventureCanvasWindow.OpenFor(b).Status);
            viewport.CancelGesture();
            Assert.AreEqual(history, EditorPrefs.GetString(Key + ".History"));

            FieldInfo Field(string name) => typeof(AdventureCanvasWindow).GetField(name,
                BindingFlags.Instance | BindingFlags.NonPublic);
            Field("selectedGuid").SetValue(canvas, a.Nodes[0].SceneGuid);
            Field("activeRulePort").SetValue(canvas, new GameplayPort());
            Submit(open);
            yield return null;
            Check(b, -14, 0.5f, false);
            Assert.IsNull(Field("selectedGuid").GetValue(canvas));
            Assert.IsNull(Field("activeRulePort").GetValue(canvas));
            Assert.AreEqual(Id(b.Game), list.Q<Button>().name);
            Submit(list.Q<Button>(Id(a.Game)));
            Submit(open);
            yield return null;
            Check(a, 21, 1.5f, true);
            var dates = CanvasPreferences.ReadHistory();
            Assert.AreEqual(2, dates.Count);
            Assert.Greater(dates[Id(a.Game)], dates[Id(b.Game)]);
            Assert.Greater(dates[Id(b.Game)], first);
            Assert.AreEqual(Id(a.Game), list.Q<Button>().name);
            Submit(open);
            Assert.Greater(CanvasPreferences.ReadHistory()[Id(a.Game)], dates[Id(a.Game)]);
            history = EditorPrefs.GetString(Key + ".History");
            field.value = b.Game;
            Assert.IsTrue(AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(b)));
            Submit(open);
            Check(a, 21, 1.5f, true);
            Assert.AreEqual(history, EditorPrefs.GetString(Key + ".History"));
            Assert.IsTrue(root.Query<HelpBox>().ToList().Any(box => box.text.Contains("Repair Setup")));
            Assert.AreEqual(start, EditorSceneManager.playModeStartScene);
            Assert.AreEqual(profile, UnityEditor.Build.Profile.BuildProfile.GetActiveBuildProfile());
            CollectionAssert.AreEqual(scenes, EditorSceneManager.GetSceneManagerSetup().Select(scene => scene.path));

            void Check(CanvasWorkspace expected, float pan, float zoom, bool snap)
            {
                Assert.AreEqual(expected, new SerializedObject(canvas).FindProperty("workspace").objectReferenceValue);
                Assert.AreEqual(Id(expected), EditorPrefs.GetString(Key));
                var view = canvas.rootVisualElement.Q<CanvasViewport>();
                Assert.AreEqual(new Vector2(pan + zoom, zoom), view.GraphToView(Vector2.one));
                Assert.AreEqual(snap, view.Snap);
            }
        }

        [Test]
        public void RefreshUpdatesSelectedConfigWhenEntryOrContentDisappears()
        {
            RequireWindow();
            var a = Make("A");
            setup = ScriptableObject.CreateInstance<GameSetupWindow>();
            setup.FindAssets = filter => AssetDatabase.FindAssets(filter, new[] { folder });
            setup.ShowUtility();
            var root = setup.rootVisualElement;
            Submit(root.Q<Button>(Id(a.Game)));
            var entry = root.Query<Button>().ToList().Single(button => button.text == "Open Entry");
            Assert.IsTrue(entry.enabledSelf);
            Assert.NotNull(root.Q<Button>("create-audio"));

            Assert.IsTrue(AssetDatabase.DeleteAsset(GameSetup.ResolveEntry(a.Game)));
            a.Game.AssignContent(null);
            Submit(root.Q<Button>("refresh-games"));
            Assert.That(root.Q<Button>(Id(a.Game)).text, Does.Contain("Broken Entry"));
            Assert.IsFalse(entry.enabledSelf);
            Assert.IsNull(root.Q<Button>("create-audio"));
            Assert.IsFalse(EditorPrefs.HasKey(Key));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedBindKeepsWorkspaceAndRecent(bool failDuringProjection)
        {
            RequireWindow();
            var path = AssetDatabase.GetAssetPath(Make("A"));
            var b = Make("B");
            var a = AssetDatabase.LoadAssetAtPath<CanvasWorkspace>(path);
            Assert.IsNotEmpty(Id(a));
            if (failDuringProjection)
                b.Reconcile(b.Folder);
            var data = new SerializedObject(b);
            if (failDuringProjection)
            {
                // Two collapsed nodes for the same scene break the projection after the workspace switch.
                var nodes = data.FindProperty("nodes");
                Assert.AreEqual(1, nodes.arraySize);
                nodes.InsertArrayElementAtIndex(0);
            }
            else
                data.FindProperty("schemaVersion").intValue = CanvasWorkspace.CurrentSchemaVersion + 1;
            data.ApplyModifiedPropertiesWithoutUndo();
            canvas = ScriptableObject.CreateInstance<AdventureCanvasWindow>();
            canvas.ShowUtility();
            AdventureCanvasWindow.OpenFor(a);
            Assert.AreEqual(Id(a), EditorPrefs.GetString(Key));
            var history = EditorPrefs.GetString(Key + ".History");
            var selected = typeof(AdventureCanvasWindow).GetField("selectedGuid", BindingFlags.Instance | BindingFlags.NonPublic);
            var selection = a.Nodes[0].SceneGuid;
            selected.SetValue(canvas, selection);
            canvas.rootVisualElement.Q<CanvasViewport>().SetSelection(selection);
            Assert.AreEqual(CommandStatus.Failed, AdventureCanvasWindow.OpenFor(b).Status);
            Assert.AreEqual(Id(a), EditorPrefs.GetString(Key));
            Assert.AreEqual(a, new SerializedObject(canvas).FindProperty("workspace").objectReferenceValue);
            Assert.AreEqual(history, EditorPrefs.GetString(Key + ".History"));
            Assert.AreEqual(selection, selected.GetValue(canvas));
            Assert.IsTrue(canvas.rootVisualElement.Q<CanvasViewport>().Selection.Contains(selection));
        }

        [Test]
        public void MissingRecentFallsBackWithoutUsingBrokenHistory()
        {
            var a = Make("A");
            EditorPrefs.SetString(Key, Guid.NewGuid().ToString("N"));
            EditorPrefs.SetString(Key + ".History", "{bad");
            var legacy = ScriptableObject.CreateInstance<CanvasWorkspace>();
            legacy.SetFolder(folder);
            AssetDatabase.CreateAsset(legacy, folder + "/Legacy.asset");
            Assert.AreEqual(legacy, CanvasPreferences.ResolveRecent(AssetDatabase.GetAssetPath(legacy)));
            Assert.AreEqual("{bad", EditorPrefs.GetString(Key + ".History"));
            Assert.IsNull(CanvasPreferences.ResolveRecent(folder + "/missing.asset"));
            Assert.IsEmpty(CanvasPreferences.ReadHistory());
            EditorPrefs.SetString(Key, Id(a));
            Assert.AreEqual(a, CanvasPreferences.ResolveRecent());
            Assert.AreEqual(views[0], CanvasPreferences.ViewKey(a));
            CanvasPreferences.RecordOpen(a);
            Assert.IsTrue(CanvasPreferences.ReadHistory().ContainsKey(Id(a.Game)));
            EditorPrefs.SetString(Key + ".History", "{\"visits\":[{\"configGuid\":\"" + Id(a.Game) + "\",\"utc\":\"bad\"}]}");
            Assert.IsEmpty(CanvasPreferences.ReadHistory());
        }
    }
}
