using System;
using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed partial class KitchenGardenPuzzleTests
    {
        [UnityTest]
        public IEnumerator FailedRestoreKeepsTheDialogueAndNewGameInvalidatesItsRequests()
        {
            if (!bootstrap.Catalog.Dialogues.Any(item => item.DialogueId == "caretaker"))
                Assert.Ignore("Import and generate the Kitchen and Garden sample with Caretaker to run V26.");

            string folder = UseIsolatedSlots();
            try
            {
                yield return NewGame();
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Saved));
                yield return Click(FindObject("BrassKey"));
                var caretaker = FindObject("Caretaker");
                yield return Click(caretaker);
                var view = bootstrap.Dialogue.View;
                var snapshot = bootstrap.State.Snapshot;
                long epoch = bootstrap.Session.Read().SceneEpoch;

                Assert.That(bootstrap.TryLoad(2).Status, Is.EqualTo(SaveStatus.SlotEmpty));
                Assert.That(bootstrap.Dialogue.View, Is.SameAs(view));
                SaveResult? result = null;
                bootstrap.LoadFinished += outcome => result = outcome;
                coordinator.CheckReadiness = _ => false;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                Assert.That(bootstrap.Dialogue.TryChoose(view, "ask-hint"), Is.EqualTo(DialogueStatus.Busy));
                yield return Until(() => result.HasValue);
                Assert.That(result.Value.Status, Is.EqualTo(SaveStatus.SceneLoadFailed));
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                Assert.That(bootstrap.Dialogue.View.Node.NodeId, Is.EqualTo("greeting"));
                Assert.That(bootstrap.TrySave(3).Status, Is.EqualTo(SaveStatus.Busy));

                coordinator.CheckReadiness = null;
                yield return NewGame();
                Assert.That(bootstrap.Dialogue.View, Is.Null);
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
                yield return Click(FindObject("Caretaker"));
                Assert.That(bootstrap.Dialogue.TryChoose(view, "ask-hint"), Is.EqualTo(DialogueStatus.Stale));
                Assert.That(bootstrap.Dialogue.TryChoose(bootstrap.Dialogue.View, "goodbye"), Is.EqualTo(DialogueStatus.Ended));
            }
            finally
            {
                coordinator.CheckReadiness = null;
                Directory.Delete(folder, recursive: true);
            }
        }

        [UnityTest]
        public IEnumerator CaretakerHintCommitsOnceAndSurvivesBootstrapRestartAndV1Upgrade()
        {
            if (!bootstrap.Catalog.Dialogues.Any(item => item.DialogueId == "caretaker"))
                Assert.Ignore("Import and generate the Kitchen and Garden sample with Caretaker to run V26.");

            string folder = UseIsolatedSlots();
            try
            {
                yield return NewGame();
                var caretaker = FindObject("Caretaker");
                yield return Click(caretaker);
                var view = bootstrap.Dialogue.View;
                Assert.That(view.Node.NodeId, Is.EqualTo("greeting"));
                Assert.That(view.Choices.Select(choice => choice.ChoiceId), Is.EqualTo(new[] { "ask-hint", "goodbye" }));
                var overlay = bootstrap.GetComponent<UIDocument>().rootVisualElement.Q("adventure-dialogue");
                Assert.That(overlay.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(bootstrap.Dialogue.TryChoose(view, "ask-reminder"), Is.EqualTo(DialogueStatus.Unavailable));
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Busy));
                yield return Click(FindObject("BrassKey"));
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);

                var before = bootstrap.State.Snapshot;
                var ask = overlay.Query<Button>().ToList().Single(button => button.text == "Where is the key?");
                using (var submit = NavigationSubmitEvent.GetPooled())
                {
                    submit.target = ask;
                    ask.SendEvent(submit);
                }
                yield return null;
                Assert.That(bootstrap.Dialogue.TryChoose(view, "ask-hint"), Is.EqualTo(DialogueStatus.Stale));
                Assert.That(bootstrap.Dialogue.View.Node.NodeId, Is.EqualTo("hint"));
                Assert.That(bootstrap.State.Snapshot.Revision, Is.EqualTo(before.Revision + 1));
                Assert.That(bootstrap.State.Snapshot.TryGetFlag("heardHint", out var flag) && flag.Equals(new StateValue(true)),
                    Is.True);
                Assert.That(bootstrap.State.Snapshot.DialogueProgress["caretaker"], Is.EqualTo("hint-heard"));
                Assert.That(bootstrap.Dialogue.TryContinue(bootstrap.Dialogue.View), Is.EqualTo(DialogueStatus.Ended));

                var save = bootstrap.TrySave(1);
                Assert.That(save.Status, Is.EqualTo(SaveStatus.Saved));
                Assert.That(save.Slot.Metadata.Value.SchemaVersion, Is.EqualTo(2));
                string path = save.Slot.Path;
                string legacy = Environment.GetEnvironmentVariable("DA2_DIALOGUE_V1_SLOT");
                string json = !string.IsNullOrEmpty(legacy) ? File.ReadAllText(legacy) :
                    $"{{\"schemaVersion\":1,\"gameId\":\"{bootstrap.Catalog.GameId}\",\"contentVersion\":1," +
                    $"\"savedAtUtc\":\"2026-12-19T23:52:24Z\",\"sceneId\":\"{bootstrap.Catalog.EntrySceneId}\"," +
                    "\"inventory\":[],\"flags\":[],\"objectStates\":[]}";
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(path), "slot-2.json"), json);

                yield return Click(caretaker);
                Assert.That(bootstrap.Dialogue.View, Is.Not.Null);
                var previousDialogue = bootstrap.Dialogue;
                SceneManager.SetActiveScene(previous);
                yield return SceneManager.UnloadSceneAsync(bootstrapScene);
                yield return Until(() => !Loaded(AdditiveSceneLoadingTests.KitchenPath));
                Assert.That(previousDialogue.View, Is.Null);

                yield return SceneManager.LoadSceneAsync(AdditiveSceneLoadingTests.BootstrapPath, LoadSceneMode.Additive);
                bootstrapScene = SceneManager.GetSceneByPath(AdditiveSceneLoadingTests.BootstrapPath);
                yield return Until(() => AdventureBootstrap.Current && AdventureBootstrap.Current.Scenes != null);
                bootstrap = AdventureBootstrap.Current;
                coordinator = bootstrap.Scenes;
                bootstrap.Saves.Storage = new SaveStorage(new SavePreflight(bootstrap.Catalog, bootstrap.State.Catalog), folder);

                long epoch = bootstrap.Session.Read().SceneEpoch;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(bootstrap.Dialogue.View, Is.Null);
                Assert.That(bootstrap.State.Snapshot.DialogueProgress["caretaker"], Is.EqualTo("hint-heard"));
                yield return Click(FindObject("Caretaker"));
                view = bootstrap.Dialogue.View;
                Assert.That(view.Choices.Select(choice => choice.ChoiceId), Is.EqualTo(new[] { "ask-reminder", "goodbye" }));

                epoch = bootstrap.Session.Read().SceneEpoch;
                Assert.That(bootstrap.Saves.Inspect(2).Slot.Metadata.Value.SchemaVersion, Is.EqualTo(1));
                Assert.That(bootstrap.TryLoad(2).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(bootstrap.Dialogue.View, Is.Null);
                Assert.That(bootstrap.State.Snapshot.DialogueProgress, Is.Empty);
                yield return Click(FindObject("Caretaker"));
                view = bootstrap.Dialogue.View;
                Assert.That(view.Choices.Select(choice => choice.ChoiceId), Is.EqualTo(new[] { "ask-hint", "goodbye" }));
                Assert.That(bootstrap.Dialogue.TryChoose(view, "goodbye"), Is.EqualTo(DialogueStatus.Ended));
            }
            finally { Directory.Delete(folder, recursive: true); }
        }
    }
}
