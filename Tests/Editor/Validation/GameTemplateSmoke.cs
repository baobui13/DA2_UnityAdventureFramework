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
    internal static class GameTemplateSmoke
    {
        private const string FolderKey = "DA2.TemplateSmoke.Folder";
        private const string PreviousKey = FolderKey + ".PreviousStartScene";
        private const string FailedKey = FolderKey + ".Failed";
        private static IEnumerator checks;
        private static double deadline;

        static GameTemplateSmoke()
        {
            if (!string.IsNullOrEmpty(SessionState.GetString(FolderKey, "")))
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        public static void Puzzle() => Begin(GameTemplate.PuzzleRoom);
        public static void Dialogue() => Begin(GameTemplate.NpcDialogue);

        private static void Begin(GameTemplate template)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Run in a fresh batch-mode Editor.");
            string folder = "Assets/__DA2_Template_" + Guid.NewGuid().ToString("N");
            SessionState.SetString(FolderKey, folder);
            SessionState.SetString(PreviousKey, AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
            try
            {
                var result = GameTemplates.Create("Assets", folder.Substring(7), template);
                Assert.AreEqual(CommandStatus.Success, result.Status, result.Diagnostic?.Message);
                AssertValid(GameCatalogCompiler.Generate(result.Value));
                AssertValid(AdventurePreview.Start(result.Value));
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
            }
            catch (Exception error) { Fail(error); }
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                deadline = EditorApplication.timeSinceStartup + 45;
                checks = VerifyTemplate();
                EditorApplication.update += Advance;
            }
            else if (state == PlayModeStateChange.EnteredEditMode)
            {
                // Allow all listeners to restore the Editor configuration before checking it.
                EditorApplication.delayCall += () =>
                {
                    try
                    {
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

        private static IEnumerator VerifyTemplate()
        {
            while (!AdventureBootstrap.Current || AdventureBootstrap.Current.Scenes == null)
                yield return null;
            var boot = AdventureBootstrap.Current;
            var feedback = new System.Collections.Generic.List<string>();
            boot.CueEmitted += (action, _) =>
            {
                if (action.Kind == ActionKind.ShowFeedback)
                    feedback.Add(action.Args.Text);
            };
            for (int round = 1; round <= 2; round++)
            {
                Assert.IsTrue(boot.Scenes.TryNewGame());
                while (boot.Session.Read().Status != SessionStatus.Ready)
                    yield return null;
                if (boot.Catalog.Dialogues.Count == 0)
                {
                    feedback.Clear();
                    foreach (string name in new[] { "Door", "Switch", "Door" })
                    {
                        Assert.AreEqual(InteractionStatus.Committed, Interact(boot, name));
                        yield return null;
                    }
                    CollectionAssert.AreEqual(new[] { "Locked", "Power on", "Open" }, feedback);
                    Debug.Log($"T082 Puzzle {round}: {string.Join(", ", feedback)}");
                }
                else
                {
                    for (int click = 0; click < 2; click++)
                    {
                        Assert.AreEqual(InteractionStatus.Committed, Interact(boot, "Guide"));
                        yield return null;
                        var view = boot.Dialogue.View;
                        Assert.AreEqual("Guide", view.Node.Speaker);
                        Assert.IsNotEmpty(view.Node.Text);
                        Assert.AreEqual(DialogueStatus.Ended, boot.Dialogue.TryClose(view));
                        yield return null;
                        Assert.IsNull(boot.Dialogue.View);
                        Assert.AreEqual(SessionStatus.Ready, boot.Session.Read().Status);
                        Debug.Log($"T082 NPC {round}.{click}: {view.Node.Speaker} {view.Node.Text} Ready");
                    }
                }
            }
        }

        private static InteractionStatus Interact(AdventureBootstrap boot, string name)
        {
            var target = boot.Scenes.CurrentScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<AdventureObjectIdentity>(true))
                .Single(identity => identity.name == name);
            var camera = boot.Scenes.CurrentScene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Camera>()).Single();
            var screen = camera.WorldToScreenPoint(target.transform.position);
            Assert.IsTrue(camera.pixelRect.Contains(screen));
            Physics2D.SyncTransforms();
            var router = typeof(AdventureBootstrap)
                .GetField("router", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                .GetValue(boot);
            var results = new System.Collections.Generic.List<InteractionStatus>();
            void Track(InteractionResult result) => results.Add(result.Status);
            boot.InteractionResolved += Track;
            try
            {
                router.GetType().GetMethod("Press").Invoke(router, new object[] { (Vector2)screen });
                router.GetType().GetMethod("Release").Invoke(router, new object[] { (Vector2)screen });
                router.GetType().GetMethod("Dispatch").Invoke(router, null);
                return results.Single();
            }
            finally { boot.InteractionResolved -= Track; }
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
            SessionState.EraseString(FolderKey);
            if (folder.StartsWith("Assets/__DA2_Template_", StringComparison.Ordinal) && AssetDatabase.IsValidFolder(folder))
                AssetDatabase.DeleteAsset(folder);
            EditorApplication.Exit(exitCode);
        }
    }
}
