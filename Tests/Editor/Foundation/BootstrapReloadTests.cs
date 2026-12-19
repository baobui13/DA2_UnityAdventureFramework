using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;


namespace DA2.AdventureFramework.Editor.Tests.Foundation
{
    // Run with -executeMethod DA2.AdventureFramework.Editor.Tests.Foundation.BootstrapReloadTests.Run.
    // Test Framework 1.6 can abort on the domain reload at ExitPlayMode, so the matrix owns the
    // Editor's play-mode transitions and uses SessionState to resume after each reload.
    [InitializeOnLoad]
    internal static class BootstrapReloadTests
    {
        private const string FolderKey = "DA2.Foundation.ReloadFixture";
        private const string OptionsKey = FolderKey + ".Options";
        private const string EnabledKey = FolderKey + ".Enabled";
        private const string EntryKey = FolderKey + ".Entry";
        private const string StartSceneKey = FolderKey + ".StartScene";
        private const string ProgressKey = FolderKey + ".Progress";
        private const string FailedKey = FolderKey + ".Failed";

        private static readonly EnterPlayModeOptions[] ReloadOptions =
        {
            EnterPlayModeOptions.None,
            EnterPlayModeOptions.DisableDomainReload,
            EnterPlayModeOptions.DisableSceneReload,
            EnterPlayModeOptions.DisableDomainReload | EnterPlayModeOptions.DisableSceneReload
        };

        private static Stack<IEnumerator> checks;

        static BootstrapReloadTests()
        {
            if (IsRunning)
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static bool IsRunning => !string.IsNullOrEmpty(SessionState.GetString(FolderKey, ""));
        private static int Progress => SessionState.GetInt(ProgressKey, 0);

        public static void Run()
        {
            if (!Application.isBatchMode || IsRunning || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Start the reload matrix in a fresh batch-mode Editor.");
            try
            {
                PrepareFixture();
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                EnterNext();
            }
            catch (Exception error)
            {
                Abort(error);
            }
        }

        private static void EnterNext()
        {
            try
            {
                var options = ReloadOptions[Progress / 2];
                EditorSettings.enterPlayModeOptions = options;
                EditorSettings.enterPlayModeOptionsEnabled = options != EnterPlayModeOptions.None;
                EditorApplication.isPlaying = true;
            }
            catch (Exception error)
            {
                Abort(error);
            }
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            try
            {
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    checks = new Stack<IEnumerator>();
                    checks.Push(VerifyPlaySession());
                    EditorApplication.update += AdvanceChecks;
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    if (SessionState.GetBool(FailedKey, false))
                    {
                        Finish(1);
                        return;
                    }

                    Assert.That(AdventureBootstrap.Current == null, Is.True);
                    Debug.Log($"DA2_RELOAD_PASS: {ReloadOptions[Progress / 2]}, pass {Progress % 2 + 1}. " +
                        "One bootstrap, one input callback, one scene-loaded callback, coordinator New Game and restart.");
                    int next = Progress + 1;
                    SessionState.SetInt(ProgressKey, next);
                    if (next == ReloadOptions.Length * 2)
                        Finish(0);
                    else
                        EditorApplication.delayCall += EnterNext;
                }
            }
            catch (Exception error)
            {
                Abort(error);
            }
        }

        private static void AdvanceChecks()
        {
            try
            {
                while (checks.Count > 0)
                {
                    var check = checks.Peek();
                    if (!check.MoveNext())
                    {
                        checks.Pop();
                        continue;
                    }
                    if (check.Current is IEnumerator nested)
                    {
                        checks.Push(nested);
                        continue;
                    }
                    if (check.Current is AsyncOperation operation)
                        checks.Push(WaitFor(operation));
                    return;
                }

                EditorApplication.update -= AdvanceChecks;
                EditorApplication.isPlaying = false;
            }
            catch (Exception error)
            {
                Abort(error);
            }
        }

        private static IEnumerator WaitFor(AsyncOperation operation)
        {
            while (!operation.isDone)
                yield return null;
        }

        private static void Abort(Exception error)
        {
            Debug.LogException(error);
            EditorApplication.update -= AdvanceChecks;
            while (checks?.Count > 0)
                (checks.Pop() as IDisposable)?.Dispose();
            if (EditorApplication.isPlaying)
            {
                SessionState.SetBool(FailedKey, true);
                EditorApplication.isPlaying = false;
            }
            else
                Finish(1);
        }

        private static IEnumerator VerifyPlaySession()
        {
            // Allow game-view input and the bootstrap actions to initialize in the new Play session.
            yield return null;
            var bootstrap = AdventureBootstrap.Current;
            Assert.That(bootstrap != null, Is.True, "The bootstrap initialized this Play session.");
            Assert.That(UnityEngine.Object.FindObjectsByType<AdventureBootstrap>(FindObjectsSortMode.None), Has.Length.EqualTo(1));
            Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Menu));
            int input = 0;
            int loaded = 0;
            bootstrap.GameplayPressed += _ => input++;
            string entry = SessionState.GetString(EntryKey, "");
            bootstrap.SceneLoaded += scene =>
            {
                if (scene.path == entry)
                    loaded++;
            };

            var mouse = InputSystem.AddDevice<Mouse>();
            bool runInBackground = Application.runInBackground;
            Application.runInBackground = true;
            try
            {
                yield return Press(mouse);
                Assert.That(input, Is.Zero);
                Assert.That(bootstrap.Session.TryBeginNewGame(out var operation), Is.True);
                yield return Press(mouse);
                Assert.That(input, Is.Zero);
                Assert.That(bootstrap.Session.TryCommit(operation), Is.True);
                yield return Press(mouse);
                Assert.That(input, Is.EqualTo(1));
            }
            finally
            {
                InputSystem.RemoveDevice(mouse);
                Application.runInBackground = runInBackground;
            }

            int unityLoaded = 0;
            void CountUnityEvent(Scene scene, LoadSceneMode mode)
            {
                if (scene.path == entry)
                    unityLoaded++;
            }

            SceneManager.sceneLoaded += CountUnityEvent;
            try
            {
                yield return EditorSceneManager.LoadSceneAsyncInPlayMode(entry, new LoadSceneParameters(LoadSceneMode.Additive));
                for (int frame = 0; frame < 30 && loaded == 0; frame++)
                    yield return null;

                Assert.That(unityLoaded, Is.EqualTo(1), "Unity's sceneLoaded callback should run once.");
                Assert.That(loaded, Is.EqualTo(1), "The bootstrap should forward Unity's sceneLoaded callback once.");
            }
            finally
            {
                SceneManager.sceneLoaded -= CountUnityEvent;
            }

            var scene = SceneManager.GetSceneByPath(entry);
            var marker = scene.GetRootGameObjects().Select(root => root.GetComponent<AdventureSceneEntry>())
                .Single(component => component);
            Assert.That(marker.SceneId.IsValid, Is.True);
            Assert.That(marker.GameplayRoot.activeInHierarchy, Is.False);
            var id = marker.SceneId;
            yield return SceneManager.UnloadSceneAsync(scene);

            bootstrap.ConfigureInteractions(new StateCatalog(Array.Empty<ItemDefinition>(), Array.Empty<StateDefinition>(),
                Array.Empty<ObjectStateDefinition>(), new[] { id }));
            var coordinator = bootstrap.ConfigureScenes(id, new Dictionary<SceneId, string> { [id] = entry }, ~0,
                EditorSceneManager.LoadSceneAsyncInPlayMode);
            long epoch = bootstrap.Session.Read().SceneEpoch;
            for (int restart = 0; restart < 2; restart++)
            {
                Assert.That(coordinator.TryNewGame(), Is.True);
                Assert.That(coordinator.TryNewGame(), Is.False);
                for (int frame = 0; frame < 240 && bootstrap.Session.Read().Status == SessionStatus.Busy; frame++)
                    yield return null;
                Assert.That(bootstrap.Session.Read().Status, Is.EqualTo(SessionStatus.Ready), coordinator.LastError);
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.GreaterThan(epoch));
                Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(entry));
                Assert.That(coordinator.CurrentRegistry.SceneId, Is.EqualTo(id));
                epoch = bootstrap.Session.Read().SceneEpoch;
            }
        }

        private static void Finish(int exitCode)
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            string folder = SessionState.GetString(FolderKey, "");
            if (string.IsNullOrEmpty(folder))
            {
                EditorApplication.Exit(exitCode);
                return;
            }

            EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)SessionState.GetInt(OptionsKey, 0);
            EditorSettings.enterPlayModeOptionsEnabled = SessionState.GetBool(EnabledKey, false);
            var previousStart = SessionState.GetString(StartSceneKey, "");
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(previousStart)
                ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(previousStart);
            if (SceneManager.GetActiveScene().path.StartsWith(folder + "/", StringComparison.Ordinal))
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(folder);
            SessionState.EraseString(FolderKey);
            SessionState.EraseString(EntryKey);
            SessionState.EraseString(StartSceneKey);
            SessionState.EraseInt(OptionsKey);
            SessionState.EraseBool(EnabledKey);
            SessionState.EraseInt(ProgressKey);
            SessionState.EraseBool(FailedKey);
            EditorApplication.Exit(exitCode);
        }

        private static void PrepareFixture()
        {
            SessionState.SetInt(OptionsKey, (int)EditorSettings.enterPlayModeOptions);
            SessionState.SetBool(EnabledKey, EditorSettings.enterPlayModeOptionsEnabled);
            SessionState.SetString(StartSceneKey, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            var name = "DA2Reload_" + Guid.NewGuid().ToString("N");
            SessionState.SetString(FolderKey, "Assets/" + name);
            var setup = GameSetup.Create("Assets", name);
            Assert.That(setup.Status, Is.EqualTo(CommandStatus.Success), setup.Diagnostic?.Message);
            var game = setup.Value;
            string bootstrap = AssetDatabase.GetAssetPath(game.BootstrapScene);
            string entryPath = AssetDatabase.GUIDToAssetPath(game.Scenes.Single().UnityGuid);
            SessionState.SetString(EntryKey, entryPath);
            var entryScene = EditorSceneManager.OpenScene(entryPath, OpenSceneMode.Single);
            var root = entryScene.GetRootGameObjects().Select(item => item.GetComponent<AdventureSceneEntry>())
                .Single(component => component).GameplayRoot;
            var camera = new GameObject("Gameplay Camera", typeof(Camera), typeof(AudioListener));
            camera.transform.SetParent(root.transform);
            Assert.That(EditorSceneManager.SaveScene(entryScene), Is.True);
            EditorSceneManager.OpenScene(bootstrap, OpenSceneMode.Single);
            EditorSceneManager.playModeStartScene = null;
        }

        private static IEnumerator Press(Mouse mouse)
        {
            int updateCount = 0;
            void SendInPlayerUpdate()
            {
                if (InputState.currentUpdateType != InputUpdateType.Dynamic || updateCount >= 2)
                    return;

                var state = new MouseState();
                if (updateCount == 0)
                    state = state.WithButton(MouseButton.Left);
                updateCount++;
                InputState.Change(mouse, state, InputUpdateType.Dynamic);
            }

            // The Edit Mode runner resumes on Editor updates, which InputAction ignores.
            InputSystem.onAfterUpdate += SendInPlayerUpdate;
            try
            {
                for (int frame = 0; frame < 60 && updateCount < 2; frame++)
                    yield return null;

                Assert.That(updateCount, Is.EqualTo(2), "The player input loop did not advance.");
            }
            finally
            {
                InputSystem.onAfterUpdate -= SendInPlayerUpdate;
            }
        }
    }
}
