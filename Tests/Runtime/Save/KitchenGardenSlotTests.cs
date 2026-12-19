using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed partial class KitchenGardenPuzzleTests
    {
        [UnityTest]
        public IEnumerator SlotMenuConfirmsOverwriteAndRecoversFromBackup()
        {
            string folder = UseIsolatedSlots();
            try
            {
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Busy));
                Assert.That(bootstrap.TryLoad(4).Status, Is.EqualTo(SaveStatus.InvalidSlot));
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.SlotEmpty));
                yield return NewGame();
                Submit("adventure-slot-toggle");
                Assert.That(SlotLabel(1), Does.Contain("Empty"));
                Submit("adventure-save-1");
                Assert.That(SlotLabel(1), Does.Contain("Valid").And.Contain("Kitchen").And.Contain("UTC"));
                Assert.That(SlotMessage(), Is.EqualTo("Saved to Slot 1."));
                string path = bootstrap.Saves.Inspect(1).Slot.Path;
                byte[] original = File.ReadAllBytes(path);

                Submit("adventure-save-1");
                Assert.That(Control<Button>("adventure-confirm-slot").text, Is.EqualTo("Overwrite"));
                Assert.That(Control<Button>("adventure-save-1").enabledInHierarchy, Is.False);
                Submit("adventure-cancel-slot");
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));

                Submit("adventure-slot-toggle");
                yield return Click(FindObject("BrassKey"));
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.EqualTo(1));
                Submit("adventure-slot-toggle");
                Submit("adventure-save-1");
                Submit("adventure-confirm-slot");
                Assert.That(File.ReadAllBytes(Path.ChangeExtension(path, ".bak")), Is.EqualTo(original));

                File.WriteAllText(path, "{damaged");
                Submit("adventure-slot-toggle");
                Submit("adventure-slot-toggle");
                Assert.That(SlotLabel(1), Does.Contain("Recoverable"));
                Submit("adventure-load-1");
                Assert.That(Ready(), Is.True);
                Assert.That(Control<Button>("adventure-confirm-slot").text, Is.EqualTo("Load backup"));

                var registry = coordinator.CurrentRegistry;
                long epoch = bootstrap.Session.Read().SceneEpoch;
                var outcomes = new List<SaveResult>();
                bootstrap.LoadFinished += outcomes.Add;
                Submit("adventure-confirm-slot");
                Assert.That(bootstrap.TrySave(2).Status, Is.EqualTo(SaveStatus.Busy));
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Busy));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(coordinator.CurrentRegistry, Is.SameAs(registry));
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.Zero);
                Assert.That(outcomes.Single().Status, Is.EqualTo(SaveStatus.LoadedBackup));
                Assert.That(SlotMessage(), Is.EqualTo("Loaded backup for Slot 1."));
                Assert.That(File.ReadAllText(path), Is.EqualTo("{damaged"));
                File.WriteAllBytes(path, original);
                Assert.That(bootstrap.TryLoad(1, useBackup: true).Status, Is.EqualTo(SaveStatus.SlotChanged));
                Assert.That(outcomes, Has.Count.EqualTo(1));
                File.Delete(path);
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.OverwriteRequired));
                Assert.That(File.Exists(path), Is.False);
                Assert.That(File.ReadAllBytes(Path.ChangeExtension(path, ".bak")), Is.EqualTo(original));
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        [UnityTest]
        public IEnumerator SlotConfirmationRejectsFilesChangedByAnotherWriter()
        {
            string folder = UseIsolatedSlots();
            try
            {
                yield return NewGame();
                var first = bootstrap.TrySave(1);
                Assert.That(first.Status, Is.EqualTo(SaveStatus.Saved));
                string primary = first.Slot.Path;
                string backup = Path.ChangeExtension(primary, ".bak");
                byte[] original = File.ReadAllBytes(primary);
                Submit("adventure-slot-toggle");
                Submit("adventure-save-1");
                var otherWriter = new SaveStorage(new SavePreflight(bootstrap.Catalog, bootstrap.State.Catalog), folder);
                Assert.That(otherWriter.Save(1, bootstrap.State.Snapshot, DateTimeOffset.UtcNow.AddMinutes(1)).Status,
                    Is.EqualTo(SaveStatus.Saved));
                byte[] replacement = File.ReadAllBytes(primary);
                Submit("adventure-confirm-slot");
                Assert.That(SlotMessage(), Does.Contain("slot has changed"));
                Assert.That(File.ReadAllBytes(primary), Is.EqualTo(replacement));
                Assert.That(File.ReadAllBytes(backup), Is.EqualTo(original));

                File.WriteAllText(primary, "{damaged");
                Submit("adventure-slot-toggle");
                Submit("adventure-slot-toggle");
                Submit("adventure-load-1");
                Assert.That(Control<Button>("adventure-confirm-slot").text, Is.EqualTo("Load backup"));
                File.WriteAllBytes(backup, replacement);
                long epoch = bootstrap.Session.Read().SceneEpoch;
                Submit("adventure-confirm-slot");
                Assert.That(SlotMessage(), Does.Contain("slot has changed"));
                Assert.That(Ready(), Is.True);
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        [UnityTest]
        public IEnumerator MenuRefreshEnablesLoadAfterAnotherPlayerReleasesSlot()
        {
            string folder = UseIsolatedSlots();
            try
            {
                var saved = new SessionSnapshot(bootstrap.State.Catalog, bootstrap.Catalog.EntrySceneId, 0);
                var result = bootstrap.Saves.Storage.Save(1, saved, DateTimeOffset.UtcNow);
                Assert.That(result.Status, Is.EqualTo(SaveStatus.Saved));
                Assert.That(LinuxSaveFiles.TryLock(Path.ChangeExtension(result.Slot.Path, ".lock"), out var slotLock), Is.True);
                using (slotLock)
                {
                    Submit("adventure-refresh-slots");
                    Assert.That(SlotLabel(1), Does.Contain("Busy"));
                    Assert.That(Control<Button>("adventure-load-1").enabledInHierarchy, Is.False);
                }
                Submit("adventure-refresh-slots");
                Assert.That(SlotLabel(1), Does.Contain("Valid"));
                long epoch = bootstrap.Session.Read().SceneEpoch;
                Submit("adventure-load-1");
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        [UnityTest]
        public IEnumerator FileRestoreClearsSelectionFeedbackAndSoundWithoutReplayingCues()
        {
            string folder = UseIsolatedSlots();
            try
            {
                yield return NewGame();
                var door = FindObject("BackDoor");
                yield return PickUpAndUnlock();
                yield return Until(() => IsIn(door.GetComponent<AnimationBinding>().Animator, "UnlockedIdle"));
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Saved));
                yield return NewGame();
                door = FindObject("BackDoor");
                var registry = coordinator.CurrentRegistry;
                yield return Click(door);
                Assert.That(FeedbackLabel().text, Is.Not.Empty);
                yield return Click(FindObject("BrassKey"));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                long epoch = bootstrap.Session.Read().SceneEpoch;
                bootstrap.Audio.Emit("doorLocked", epoch, global: true, target: door.transform);
                var music = AudioSources().Single(source => source.clip && source.clip.name == "KitchenMusic");
                var clip = music.clip;
                bootstrap.SetInteractionModal(true);
                Assert.That(bootstrap.TrySave(2).Status, Is.EqualTo(SaveStatus.Busy));

                int cues = 0;
                int publications = 0;
                bootstrap.CueEmitted += (_, _) => cues++;
                bootstrap.State.Changed += (_, _) => publications++;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(publications, Is.EqualTo(1));
                Assert.That(coordinator.CurrentRegistry, Is.SameAs(registry));
                Assert.That(IsIn(door.GetComponent<AnimationBinding>().Animator, "UnlockedIdle"), Is.True);
                Assert.That(FeedbackLabel().text, Is.Empty);
                Assert.That(bootstrap.State.IsInteractionModal, Is.False);
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
                Assert.That(AudioSources().Any(source => source.name.StartsWith("SFX") && source.clip), Is.False);
                Assert.That(music.clip, Is.SameAs(clip));
                Assert.That(cues, Is.Zero);
            }
            finally { Directory.Delete(folder, recursive: true); }
        }

        [UnityTest]
        public IEnumerator FilePreflightAndSceneFailureKeepTheSourceSession()
        {
            string folder = UseIsolatedSlots();
            try
            {
                yield return NewGame();
                yield return PickUpAndUnlock();
                long epoch = bootstrap.Session.Read().SceneEpoch;
                yield return Click(FindObject("BackDoor"));
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
                Assert.That(bootstrap.TrySave(1).Status, Is.EqualTo(SaveStatus.Saved));
                string path = bootstrap.Saves.Inspect(1).Slot.Path;
                string json = File.ReadAllText(path);
                yield return NewGame();
                yield return Click(FindObject("BrassKey"));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                var snapshot = bootstrap.State.Snapshot;
                var registry = coordinator.CurrentRegistry;
                epoch = bootstrap.Session.Read().SceneEpoch;
                var results = new List<SaveResult>();
                bootstrap.LoadFinished += results.Add;

                CheckPreflight("{bad", SaveStatus.Corrupt);
                CheckPreflight(json.Replace(bootstrap.Catalog.GameId.ToString(), GameId.New().ToString()), SaveStatus.WrongGame);
                CheckPreflight(json.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"), SaveStatus.UnsupportedVersion);
                CheckPreflight(json.Replace(FileSceneId(), SceneId.New().ToString()), SaveStatus.MissingContent);
                CheckPreflight(new string(' ', SaveEnvelopeCodec.MaxBytes + 1), SaveStatus.Corrupt);
                Assert.That(results, Is.Empty);
                File.WriteAllText(path, json);

                var preflight = new SavePreflight(bootstrap.Catalog, bootstrap.State.Catalog);
                bootstrap.Saves.Storage = new SaveStorage(preflight, folder, checkpoint =>
                {
                    if (checkpoint != SaveWritePhase.BeforePromote)
                        return;
                    Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Busy));
                    throw new IOException("Injected slot commit fault.");
                });
                Assert.That(bootstrap.TrySave(1, allowOverwrite: true).Status, Is.EqualTo(SaveStatus.WriteFailed));
                Assert.That(File.ReadAllText(path), Is.EqualTo(json));
                AssertSource();

                coordinator.CheckReadiness = _ => false;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return Until(Ready);
                Assert.That(results.Single().Status, Is.EqualTo(SaveStatus.SceneLoadFailed));
                AssertSource();
                Assert.That(Loaded(AdditiveSceneLoadingTests.GardenPath), Is.False);
                coordinator.CheckReadiness = null;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
                Assert.That(results.Last().Status, Is.EqualTo(SaveStatus.Loaded));

                string FileSceneId() => bootstrap.Catalog.Scenes.Single(item => item.Path == AdditiveSceneLoadingTests.GardenPath)
                    .SceneId.ToString();

                void CheckPreflight(string contents, SaveStatus expected)
                {
                    File.WriteAllText(path, contents);
                    Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(expected));
                    AssertSource();
                }

                void AssertSource()
                {
                    Assert.That(Ready(), Is.True);
                    Assert.That(bootstrap.State.Snapshot, Is.SameAs(snapshot));
                    Assert.That(bootstrap.State.Selection.CurrentItemId, Is.EqualTo("brassKey"));
                    Assert.That(coordinator.CurrentRegistry, Is.SameAs(registry));
                    Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                    Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(AdditiveSceneLoadingTests.KitchenPath));
                }
            }
            finally
            {
                coordinator.CheckReadiness = null;
                Directory.Delete(folder, recursive: true);
            }
        }

        [UnityTest]
        public IEnumerator FailedFileHandoffReturnsToMenuAndAllowsRetry()
        {
            string folder = UseIsolatedSlots();
            try
            {
                var initial = bootstrap.State.Snapshot;
                var destination = new SessionSnapshot(bootstrap.State.Catalog, bootstrap.Catalog.EntrySceneId, 0);
                Assert.That(bootstrap.Saves.Storage.Save(1, destination, DateTimeOffset.UtcNow).Status,
                    Is.EqualTo(SaveStatus.Saved));
                long epoch = bootstrap.Session.Read().SceneEpoch;
                var outcomes = new List<SaveResult>();
                bootstrap.LoadFinished += outcomes.Add;
                coordinator.CheckReadiness = _ => false;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return Until(() => bootstrap.Session.Read().Status == SessionStatus.Menu);
                Assert.That(outcomes.Single().Status, Is.EqualTo(SaveStatus.SceneLoadFailed));
                Assert.That(bootstrap.State.Snapshot, Is.SameAs(initial));
                Assert.That(bootstrap.Session.Read().SceneEpoch, Is.EqualTo(epoch));
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(bootstrapScene));
                Assert.That(coordinator.CurrentRegistry, Is.Null);
                coordinator.CheckReadiness = null;
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(AdditiveSceneLoadingTests.KitchenPath, epoch);
                Assert.That(outcomes.Last().Status, Is.EqualTo(SaveStatus.Loaded));
            }
            finally
            {
                coordinator.CheckReadiness = null;
                Directory.Delete(folder, recursive: true);
            }
        }

        // CI runs this test in separate StandaloneLinux64 processes against one isolated Unity profile.
        [UnityTest]
        public IEnumerator SaveRestartPlayerKeepsThreeSlotsAcrossProcesses()
        {
            string phase = Environment.GetEnvironmentVariable("DA2_SAVE_RESTART_PHASE");
            if (Application.isEditor || string.IsNullOrEmpty(phase))
                Assert.Ignore("Run the Linux restart fixture with an isolated Unity profile and an explicit phase.");
            Assert.That(Application.platform, Is.EqualTo(RuntimePlatform.LinuxPlayer));

            string fixture = Environment.GetEnvironmentVariable("DA2_SAVE_RESTART_ROOT");
            Assert.That(string.IsNullOrWhiteSpace(fixture), Is.False);
            string path = Path.GetFullPath(Application.persistentDataPath);
            Assert.That(path, Does.StartWith(Path.Combine(fixture, "unity3d") + Path.DirectorySeparatorChar));
            string gameDir = Path.Combine(path, "AdventureFramework", bootstrap.Catalog.GameId.ToString());
            string processFile = Path.Combine(fixture, "write-process.txt");
            using var process = Process.GetCurrentProcess();

            if (phase == "write")
            {
                yield return NewGame();
                var first = bootstrap.TrySave(1);
                Assert.That(first.Status, Is.EqualTo(SaveStatus.Saved));
                yield return Click(FindObject("BrassKey"));
                SetSaveFixtureFlag(true);
                var second = bootstrap.TrySave(2);
                Assert.That(second.Status, Is.EqualTo(SaveStatus.Saved));
                Assert.That(bootstrap.State.TrySelect("brassKey"), Is.True);
                var door = FindObject("BackDoor");
                string savedDoorId = door.InstanceId;
                yield return Click(door);
                long epoch = bootstrap.Session.Read().SceneEpoch;
                yield return Click(door);
                yield return AwaitScene(AdditiveSceneLoadingTests.GardenPath, epoch);
                var third = bootstrap.TrySave(3);
                Assert.That(third.Status, Is.EqualTo(SaveStatus.Saved));
                File.WriteAllLines(processFile, new[] { process.Id.ToString(CultureInfo.InvariantCulture),
                    Application.companyName, Application.productName, path,
                    SaveTimestamp(first), SaveTimestamp(second), SaveTimestamp(third), savedDoorId });
                yield break;
            }

            if (phase == "hold")
            {
                Assert.That(LinuxSaveFiles.TryLock(Path.Combine(gameDir, "slot-1.lock"), out var slotLock), Is.True);
                using (slotLock)
                {
                    File.WriteAllText(Path.Combine(fixture, "lock-ready"), process.Id.ToString(CultureInfo.InvariantCulture));
                    float expiry = Time.realtimeSinceStartup + 180;
                    while (!File.Exists(Path.Combine(fixture, "lock-release")) && Time.realtimeSinceStartup < expiry)
                        yield return null;
                    Assert.That(File.Exists(Path.Combine(fixture, "lock-release")), Is.True);
                }
                yield break;
            }

            if (phase == "contend")
            {
                yield return Until(() => File.Exists(Path.Combine(fixture, "lock-ready")));
                try
                {
                    Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.Busy));
                    yield return NewGame();
                    Assert.That(bootstrap.TrySave(1, allowOverwrite: true).Status, Is.EqualTo(SaveStatus.Busy));
                    Assert.That(bootstrap.Saves.Inspect(2).Status, Is.EqualTo(SaveStatus.Loaded));
                }
                finally { File.WriteAllText(Path.Combine(fixture, "lock-release"), string.Empty); }
                yield break;
            }

            var writer = File.ReadAllLines(processFile);
            Assert.That(process.Id.ToString(CultureInfo.InvariantCulture), Is.Not.EqualTo(writer[0]));
            if (phase == "identity")
            {
                Assert.That(Application.productName, Is.Not.EqualTo(writer[2]));
                Assert.That(path, Is.Not.EqualTo(writer[3]));
                Assert.That(bootstrap.TryLoad(1).Status, Is.EqualTo(SaveStatus.SlotEmpty));
                yield break;
            }

            Assert.That(phase, Is.EqualTo("read"));
            Assert.That(new[] { Application.companyName, Application.productName, path }, Is.EqualTo(writer.Skip(1).Take(3)));

            int cues = 0;
            bootstrap.CueEmitted += (_, _) => cues++;
            string doorId = writer[7];
            for (int slot = 3; slot >= 1; slot--)
            {
                bool garden = slot == 3;
                string scene = garden ? AdditiveSceneLoadingTests.GardenPath : AdditiveSceneLoadingTests.KitchenPath;
                var info = bootstrap.Saves.Inspect(slot);
                Assert.That(info.Slot.Path, Is.EqualTo(Path.Combine(gameDir, $"slot-{slot}.json")));
                Assert.That(info.Slot.Metadata.Value.SceneId,
                    Is.EqualTo(bootstrap.Catalog.Scenes.Single(location => location.Path == scene).SceneId));
                Assert.That(info.Slot.Metadata.Value.SavedAtUtc.Offset, Is.EqualTo(TimeSpan.Zero));
                Assert.That(SaveTimestamp(info), Is.EqualTo(writer[slot + 3]));
                long epoch = bootstrap.Session.Read().SceneEpoch;
                Assert.That(bootstrap.TryLoad(slot).Status, Is.EqualTo(SaveStatus.Accepted));
                yield return AwaitScene(scene, epoch);
                Assert.That(State(doorId), Is.EqualTo(garden ? "Unlocked" : "Locked"));
                Assert.That(bootstrap.State.Snapshot.Quantity("brassKey"), Is.EqualTo(slot == 2 ? 1 : 0));
                Assert.That(bootstrap.State.Snapshot.TryGetFlag("heardHint", out var flag), Is.True);
                Assert.That(flag, Is.EqualTo(new StateValue(slot != 1)));
                Assert.That(bootstrap.State.Selection.CurrentItemId, Is.Null);
            }
            Assert.That(cues, Is.Zero);
        }

        private static string SaveTimestamp(SaveResult result) =>
            result.Slot.Metadata.Value.SavedAtUtc.ToString("O", CultureInfo.InvariantCulture);

        private string UseIsolatedSlots()
        {
            if (Application.platform is not (RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxEditor))
                Assert.Ignore("Save storage is implemented for Linux.");
            string root = Environment.GetEnvironmentVariable("DA2_SAVE_FIXTURE_ROOT");
            string folder = Path.Combine(string.IsNullOrEmpty(root) ? Path.GetTempPath() : root, "da2-slot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            bootstrap.Saves.Storage = new SaveStorage(new SavePreflight(bootstrap.Catalog, bootstrap.State.Catalog), folder);
            return folder;
        }

        private void SetSaveFixtureFlag(bool value)
        {
            var gate = bootstrap.Session;
            Assert.That(gate.TryBeginGameplay(gate.Read().SceneEpoch, out var operation), Is.True);
            var draft = bootstrap.State.BeginDraft(operation);
            Assert.That(draft.SetFlag("heardHint", new StateValue(value)), Is.EqualTo(StateMutation.Success));
            Assert.That(bootstrap.State.TryPublish(draft), Is.True);
            Assert.That(gate.TryCommit(operation), Is.True);
        }

        private T Control<T>(string name) where T : VisualElement =>
            bootstrap.GetComponent<UIDocument>().rootVisualElement.Q<T>(name);

        private string SlotLabel(int id) => Control<Label>($"adventure-slot-{id}-metadata").text;
        private string SlotMessage() => Control<Label>("adventure-save-message").text;

        private void Submit(string name)
        {
            var button = Control<Button>(name);
            Assert.That(button.enabledInHierarchy, Is.True, name);
            Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), name);
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }
    }
}
