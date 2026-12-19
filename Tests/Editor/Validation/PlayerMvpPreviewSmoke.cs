using System;
using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DA2.AdventureFramework.Editor.Tests
{
    // The test owns the Editor play-mode transitions so it can check restoration after domain reload.
    [InitializeOnLoad]
    internal static class PlayerMvpPreviewSmoke
    {
        private const string FolderKey = "DA2.PlayerMvpSmoke.Folder";
        private const string PreviousKey = FolderKey + ".PreviousStartScene";
        private const string DecoyKey = FolderKey + ".Decoy";
        private const string FailedKey = FolderKey + ".Failed";
        private static IEnumerator checks;
        private static double deadline;

        static PlayerMvpPreviewSmoke()
        {
            if (!string.IsNullOrEmpty(SessionState.GetString(FolderKey, "")))
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        public static void Run() => Begin(cancel: false);

        public static void RunCancellation() => Begin(cancel: true);

        private static void Begin(bool cancel)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run the smoke check in a fresh batch-mode Editor.");

            string folder = "Assets/__DA2_Preview_" + Guid.NewGuid().ToString("N");
            try
            {
                string decoy = GameValidator.EffectiveScenes(null).Single(path => path.EndsWith("/Decoy/Garden.unity"));
                SessionState.SetString(FolderKey, folder);
                SessionState.SetString(PreviousKey, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                SessionState.SetString(DecoyKey, decoy);
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(decoy);
                var game = KitchenGardenFixture.Create(folder);
                AssertValid(GameCatalogCompiler.Generate(game));
                AssertValid(AdventurePreview.Start(game));
                if (cancel)
                {
                    EditorApplication.ExitPlaymode();
                    deadline = EditorApplication.timeSinceStartup + 10;
                    EditorApplication.update += VerifyCancellation;
                }
                else
                    EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private static void VerifyCancellation()
        {
            try
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline), "Preview cancellation timed out.");
                Assert.That(EditorApplication.isPlaying, Is.False);
                if (AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene) != SessionState.GetString(DecoyKey, ""))
                    return;
                EditorApplication.update -= VerifyCancellation;
                Debug.Log("DA2_PREVIEW_CANCELLED: original playModeStartScene restored.");
                Finish(0);
            }
            catch (Exception error)
            {
                EditorApplication.update -= VerifyCancellation;
                Fail(error);
            }
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                deadline = EditorApplication.timeSinceStartup + 45;
                checks = VerifyPuzzle();
                EditorApplication.update += Advance;
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                // Allow all listeners to restore the Editor configuration before checking it.
                EditorApplication.delayCall += () =>
                {
                    try
                    {
                        Assert.That(AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene),
                            Is.EqualTo(SessionState.GetString(DecoyKey, "")));
                        Debug.Log("DA2_PREVIEW_RESTORED: original playModeStartScene restored.");
                        Finish(SessionState.GetBool(FailedKey, false) ? 1 : 0);
                    }
                    catch (Exception error)
                    {
                        Fail(error);
                    }
                };
            }
        }

        private static void Advance()
        {
            try
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline), "Preview smoke timed out.");
                if (checks.MoveNext())
                    return;

                EditorApplication.update -= Advance;
                EditorApplication.isPlaying = false;
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        private static IEnumerator VerifyPuzzle()
        {
            string folder = SessionState.GetString(FolderKey, "");
            string kitchen = folder + "/Kitchen.unity";
            string garden = folder + "/Garden.unity";
            string decoy = SessionState.GetString(DecoyKey, "");
            var buildScenes = GameValidator.EffectiveScenes(null);
            Assert.That(buildScenes, Does.Not.Contain(garden));
            Assert.That(buildScenes, Does.Contain(decoy));

            while (!AdventureBootstrap.Current || AdventureBootstrap.Current.Scenes == null)
                yield return null;

            var boot = AdventureBootstrap.Current;
            Assert.That(boot.gameObject.scene.path, Is.EqualTo(folder + "/Bootstrap.unity"));
            Assert.That(boot.Catalog, Is.Not.Null);

            var loadDecoy = SceneManager.LoadSceneAsync(decoy, LoadSceneMode.Additive);
            while (!loadDecoy.isDone)
                yield return null;
            while (boot.Session.Read().Status != SessionStatus.Ready)
                yield return null;

            AssertReady(boot, kitchen);
            // The locked-door rule commits its fallback feedback without leaving Kitchen.
            Assert.That(Interact(boot, "BackDoor"), Is.EqualTo(InteractionStatus.Committed));
            Assert.That(boot.Session.Read().Status, Is.EqualTo(SessionStatus.Ready));
            AssertReady(boot, kitchen);
            Assert.That(Interact(boot, "BrassKey"), Is.EqualTo(InteractionStatus.Committed));
            Assert.That(boot.State.TrySelect("brassKey"), Is.True);
            Assert.That(Interact(boot, "BackDoor", "brassKey"), Is.EqualTo(InteractionStatus.Committed));

            for (int round = 0; round < 5; round++)
            {
                Assert.That(Interact(boot, "BackDoor"), Is.EqualTo(InteractionStatus.Accepted));
                Assert.That(Interact(boot, "BackDoor"), Is.EqualTo(InteractionStatus.Busy));
                while (boot.Session.Read().Status != SessionStatus.Ready)
                    yield return null;
                AssertReady(boot, garden);
                Assert.That(SceneManager.GetSceneByPath(kitchen).isLoaded, Is.False);
                Assert.That(Interact(boot, "ReturnGate"), Is.EqualTo(InteractionStatus.Accepted));
                while (boot.Session.Read().Status != SessionStatus.Ready)
                    yield return null;
                AssertReady(boot, kitchen);
                Assert.That(SceneManager.GetSceneByPath(garden).isLoaded, Is.False);
            }
            Assert.That(SceneManager.GetSceneByPath(decoy).isLoaded, Is.True);
            Debug.Log("DA2_PREVIEW_PASS: five Kitchen/Garden round trips with Garden outside the build list and the same-name decoy loaded.");
        }

        private static void AssertReady(AdventureBootstrap boot, string path)
        {
            Assert.That(boot.Scenes.CurrentScene.path, Is.EqualTo(path));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(path));
            Assert.That(UnityEngine.Object.FindObjectsByType<AdventureSceneEntry>(FindObjectsSortMode.None)
                .Count(entry => entry.GameplayRoot.activeInHierarchy), Is.EqualTo(1));
        }

        private static InteractionStatus Interact(AdventureBootstrap boot, string name, string item = null)
        {
            var target = boot.Scenes.CurrentScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<AdventureObjectIdentity>(true))
                .Single(identity => identity.name == name);
            return boot.TryInteract(new InteractionRequest(target.InstanceId,
                item == null ? InteractionTrigger.Click : InteractionTrigger.UseItem, item, boot.Session.Read().SceneEpoch)).Status;
        }

        private static void AssertValid(ValidationReport report) =>
            Assert.That(report.HasErrors, Is.False, string.Join("\n", report.Diagnostics.Select(item => $"{item.Code} {item.Message}")));

        private static void Fail(Exception error)
        {
            Debug.LogException(error);
            EditorApplication.update -= Advance;
            if (EditorApplication.isPlaying)
            {
                SessionState.SetBool(FailedKey, true);
                EditorApplication.isPlaying = false;
            }
            else
                Finish(1);
        }

        private static void Finish(int exitCode)
        {
            string previous = SessionState.GetString(PreviousKey, "");
            EditorSceneManager.playModeStartScene = string.IsNullOrEmpty(previous)
                ? null : AssetDatabase.LoadAssetAtPath<SceneAsset>(previous);
            string folder = SessionState.GetString(FolderKey, "");
            if (AssetDatabase.IsValidFolder(folder))
                AssetDatabase.DeleteAsset(folder);
            EditorApplication.Exit(exitCode);
        }
    }
}
