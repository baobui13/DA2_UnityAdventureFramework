using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DA2.AdventureFramework.Runtime.Tests
{
    public sealed class SaveTests
    {
        private const string Game = "10000000000000000000000000000001";
        private const string Kitchen = "20000000000000000000000000000001";
        private const string Garden = "20000000000000000000000000000002";
        private const string LegacyGarden = "20000000000000000000000000000003";
        private const string CurrentJson = "{\"schemaVersion\":1,\"gameId\":\"" + Game +
            "\",\"contentVersion\":3,\"savedAtUtc\":\"2026-12-20T08:30:00Z\",\"sceneId\":\"" + Garden +
            "\",\"inventory\":[{\"id\":\"brass-key\",\"quantity\":2}],\"flags\":[]," +
            "\"objectStates\":[],\"dialogueProgress\":[]}";
        private const string OldJson = "{\"schemaVersion\":1,\"gameId\":\"" + Game +
            "\",\"contentVersion\":1,\"savedAtUtc\":\"2026-12-20T08:30:00.123Z\",\"sceneId\":\"" + LegacyGarden +
            "\",\"inventory\":[{\"id\":\"old-key\",\"quantity\":2}],\"flags\":[{\"id\":\"old-count\"," +
            "\"type\":\"Int32\",\"value\":5}],\"objectStates\":[]}";
        private static readonly DateTimeOffset Timestamp = new(2026, 12, 20, 8, 30, 0, TimeSpan.Zero);

        private GameCatalog game;
        private StateCatalog state;
        private SavePreflight preflight;
        private ContentMigration firstMigration;
        private ContentMigration secondMigration;
        private SceneId kitchen;
        private SceneId garden;
        private string root;
        private string slotPath;

        [SetUp]
        public void SetUp()
        {
            Assert.That(GameId.TryParse(Game, out var gameId), Is.True);
            Assert.That(SceneId.TryParse(Kitchen, out kitchen), Is.True);
            Assert.That(SceneId.TryParse(Garden, out garden), Is.True);
            game = ScriptableObject.CreateInstance<GameCatalog>();
            firstMigration = ScriptableObject.CreateInstance<ContentMigration>();
            secondMigration = ScriptableObject.CreateInstance<ContentMigration>();
            JsonUtility.FromJsonOverwrite("{\"scenes\":[{\"fromId\":\"" + LegacyGarden + "\",\"toId\":\"" + Garden +
                "\"}],\"items\":[{\"fromId\":\"old-key\",\"toId\":\"middle-key\"}]," +
                "\"flags\":[{\"fromId\":\"old-count\",\"toId\":\"count\"},{\"fromId\":\"old-switch\",\"toId\":\"switch\"}]," +
                "\"objects\":[{\"fromId\":\"old-door\",\"toId\":\"Door\"}]," +
                "\"previousFlagDefaults\":[{\"id\":\"old-count\",\"value\":{\"type\":1,\"intValue\":1}}," +
                "{\"id\":\"old-switch\",\"value\":{\"boolValue\":false}}]," +
                "\"previousObjectDefaults\":[{\"id\":\"old-door\",\"state\":{\"value\":\"Locked\"}}]}", firstMigration);
            JsonUtility.FromJsonOverwrite("{\"items\":[{\"fromId\":\"middle-key\",\"toId\":\"brass-key\"}]}",
                secondMigration);

            game.SetSnapshot(gameId, 3, "save-fixture", kitchen, Array.Empty<GameCatalog.SceneLocation>(), null,
                migrationSteps: new[] { new ContentMigrationStep(1, 2, firstMigration), new ContentMigrationStep(2, 3, secondMigration) });
            state = new StateCatalog(new[] { new ItemDefinition("z", "Z", 1), new ItemDefinition("brass-key", "Key", 3) },
                new[] { new StateDefinition("count", new StateValue(0)), new StateDefinition("switch", new StateValue(true)),
                    new StateDefinition("label", new StateValue("")) },
                new[] { new ObjectStateDefinition("Door", new ObjectStateKey("Unlocked"), new[] { new ObjectStateKey("Locked") }) },
                new[] { kitchen, garden });
            preflight = new SavePreflight(game, state);
            string fixtureRoot = Environment.GetEnvironmentVariable("DA2_SAVE_FIXTURE_ROOT");
            root = Path.Combine(string.IsNullOrEmpty(fixtureRoot) ? Path.GetTempPath() : fixtureRoot,
                "da2-save-tests-" + Guid.NewGuid().ToString("N"));
            slotPath = Path.Combine(root, "AdventureFramework", Game, "slot-1.json");
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(firstMigration);
            Object.DestroyImmediate(secondMigration);
            Object.DestroyImmediate(game);
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }

        [Test]
        public void CurrentEnvelopeRoundTripsTypedStateAndStableOrder()
        {
            var snapshot = Snapshot(garden, "line\n\"雪\"");
            Assert.That(preflight.Write(snapshot, Timestamp, out var bytes, out var diagnostic), Is.EqualTo(SaveStatus.Saved), diagnostic);
            var json = Encoding.UTF8.GetString(bytes);
            Assert.That(json.IndexOf("brass-key", StringComparison.Ordinal), Is.LessThan(json.IndexOf("\"z\"", StringComparison.Ordinal)));
            Assert.That(preflight.Read(bytes, out var metadata, out var restored, out diagnostic), Is.EqualTo(SaveStatus.Loaded), diagnostic);
            Assert.That(metadata.Value.SchemaVersion, Is.EqualTo(SaveEnvelope.CurrentSchema));
            Assert.That(metadata.Value.ContentVersion, Is.EqualTo(3));
            Assert.That(metadata.Value.GameId, Is.EqualTo(game.GameId));
            Assert.That(metadata.Value.SavedAtUtc, Is.EqualTo(Timestamp));
            Assert.That(metadata.Value.SceneId, Is.EqualTo(garden));
            Assert.That(restored.BelongsTo(state), Is.True);
            Assert.That(restored.Inventory, Is.EqualTo(snapshot.Inventory));
            Assert.That(restored.Flags, Is.EqualTo(snapshot.Flags));
            Assert.That(restored.Objects, Is.EqualTo(snapshot.Objects));
        }

        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":3", "UnsupportedVersion", "SAVE_SCHEMA_VERSION")]
        [TestCase("\"contentVersion\":3", "\"contentVersion\":4", "UnsupportedVersion", "SAVE_CONTENT_VERSION")]
        [TestCase(Game, "10000000000000000000000000000002", "WrongGame", "SAVE_WRONG_GAME")]
        [TestCase(Garden, LegacyGarden, "MissingContent", "SAVE_SCENE_MISSING")]
        [TestCase("brass-key", "no-such-item", "MissingContent", "SAVE_ITEM_INVALID")]
        [TestCase("\"quantity\":2", "\"quantity\":4", "Corrupt", "SAVE_ITEM_INVALID")]
        [TestCase("\"quantity\":2", "\"quantity\":2,\"quantity\":3", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"quantity\":\"2\"", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"quantity\":02", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"quantity\":2,", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"quantity\":2 /* comment */", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"quantity\":2147483648", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"quantity\":2", "\"QUANTITY\":2", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"flags\":[]", "\"flags\":[{\"id\":\"count\",\"type\":\"Int32\",\"value\":true}]", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"flags\":[]", "\"flags\":[{\"id\":\"count\",\"type\":\"NotAType\",\"value\":4}]", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"flags\":[]", "\"flags\":[{\"id\":\"count\",\"type\":\"Bool\",\"value\":true}]", "MissingContent", "SAVE_FLAG_INVALID")]
        [TestCase("\"objectStates\":[]", "\"objectStates\":[{\"id\":\"Door\",\"state\":\"Broken\"}]", "MissingContent", "SAVE_OBJECT_STATE_INVALID")]
        [TestCase("\"objectStates\":[]", "\"objectStates\":[{\"id\":\"door\",\"state\":\"Locked\"},{\"id\":\"Door\",\"state\":\"Unlocked\"}]", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"inventory\":[{\"id\":\"brass-key\",\"quantity\":2}],", "", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("08:30:00Z", "08:30:00+07:00", "Corrupt", "SAVE_CORRUPT")]
        [TestCase("\"dialogueProgress\":[]", "\"dialogueProgress\":[{}]", "Corrupt", "SAVE_CORRUPT")]
        public void InvalidEnvelopeHasSpecificOutcome(string from, string to, string expected, string reason)
        {
            var status = preflight.Read(Bytes(CurrentJson.Replace(from, to)), out var metadata, out var snapshot, out string diagnostic);
            Assert.That(status.ToString(), Is.EqualTo(expected), diagnostic);
            Assert.That(diagnostic, Does.StartWith(reason));
            Assert.That(metadata, Is.Null);
            Assert.That(snapshot, Is.Null);
        }

        [TestCase(@"\uD800")]
        [TestCase(@"\uDC00")]
        [TestCase(@"\uD800\u0041")]
        public void ReaderRejectsUnpairedUnicodeEscapes(string escape)
        {
            var json = CurrentJson.Replace("\"flags\":[]",
                "\"flags\":[{\"id\":\"label\",\"type\":\"String\",\"value\":\"" + escape + "\"}]");
            Assert.That(preflight.Read(Bytes(json), out _, out var snapshot, out var diagnostic),
                Is.EqualTo(SaveStatus.Corrupt), diagnostic);
            Assert.That(snapshot, Is.Null);
        }

        [Test]
        public void ReaderPreservesSupplementaryUnicodeEscape()
        {
            var json = CurrentJson.Replace("\"flags\":[]",
                "\"flags\":[{\"id\":\"label\",\"type\":\"String\",\"value\":\"\\uD83D\\uDD11\"}]");
            Assert.That(preflight.Read(Bytes(json), out _, out var snapshot, out var diagnostic),
                Is.EqualTo(SaveStatus.Loaded), diagnostic);
            Assert.That(snapshot.Flags["label"], Is.EqualTo(new StateValue("\U0001F511")));
        }

        [Test]
        public void MigratedInventoryAboveCurrentStackLimitReportsMissingContent()
        {
            var json = OldJson.Replace("\"quantity\":2", "\"quantity\":4");
            Assert.That(preflight.Read(Bytes(json), out _, out var snapshot, out var diagnostic),
                Is.EqualTo(SaveStatus.MissingContent), diagnostic);
            Assert.That(snapshot, Is.Null);
        }

        [Test]
        public void ReaderChecksDepthUtf8AndExactByteLimit()
        {
            var exact = Bytes(CurrentJson.PadRight(SaveEnvelopeCodec.MaxBytes));
            Assert.That(preflight.Read(exact, out _, out _, out string diagnostic), Is.EqualTo(SaveStatus.Loaded), diagnostic);
            Assert.That(preflight.Read(new byte[exact.Length + 1], out _, out _, out diagnostic), Is.EqualTo(SaveStatus.Corrupt));
            Assert.That(diagnostic, Is.EqualTo("SAVE_TOO_LARGE"));
            Assert.That(preflight.Read(new byte[] { 0xff }, out _, out _, out _), Is.EqualTo(SaveStatus.Corrupt));
            var tooDeep = CurrentJson.Insert(1, "\"deep\":" + new string('[', 18) + "0" + new string(']', 18) + ",");
            Assert.That(preflight.Read(Bytes(tooDeep), out _, out _, out _), Is.EqualTo(SaveStatus.Corrupt));
        }

        [Test]
        public void HistoricalFixtureResolvesSceneInventoryAndOldSparseDefaults()
        {
            var bytes = Bytes(OldJson);
            Assert.That(preflight.Read(bytes, out var metadata, out var restored, out var diagnostic), Is.EqualTo(SaveStatus.Loaded), diagnostic);
            Assert.That(metadata.Value.ContentVersion, Is.EqualTo(1));
            Assert.That(metadata.Value.SavedAtUtc, Is.EqualTo(Timestamp.AddMilliseconds(123)));
            Assert.That(metadata.Value.SceneId, Is.EqualTo(garden));
            Assert.That(restored.SceneId, Is.EqualTo(garden));
            Assert.That(restored.Inventory.Keys, Is.EqualTo(new[] { "brass-key" }));
            Assert.That(restored.Quantity("brass-key"), Is.EqualTo(2));
            Assert.That(restored.Flags["count"], Is.EqualTo(new StateValue(5)));
            Assert.That(restored.Flags["switch"], Is.EqualTo(new StateValue(false)));
            Assert.That(restored.Objects["Door"], Is.EqualTo(new ObjectStateKey("Locked")));
            Assert.That(Encoding.UTF8.GetString(bytes), Is.EqualTo(OldJson));
        }

        [Test]
        public void MigrationGapCollisionAndFutureContentFailBeforeApplyingState()
        {
            var live = Snapshot(kitchen);
            var gap = OldJson.Replace("\"contentVersion\":1", "\"contentVersion\":4");
            Assert.That(preflight.Read(Bytes(gap), out _, out _, out var diagnostic), Is.EqualTo(SaveStatus.UnsupportedVersion), diagnostic);
            var collision = OldJson.Replace("\"quantity\":2}", "\"quantity\":2},{\"id\":\"middle-key\",\"quantity\":1}");
            Assert.That(preflight.Read(Bytes(collision), out _, out _, out diagnostic), Is.EqualTo(SaveStatus.MissingContent));
            Assert.That(diagnostic, Is.EqualTo("SAVE_MIGRATION_COLLISION"));
            game.SetSnapshot(game.GameId, 3, "", kitchen, Array.Empty<GameCatalog.SceneLocation>(), null);
            var withoutMigrations = new SavePreflight(game, state);
            Assert.That(withoutMigrations.Read(Bytes(OldJson), out _, out _, out diagnostic), Is.EqualTo(SaveStatus.MissingContent));
            Assert.That(diagnostic, Is.EqualTo("SAVE_MIGRATION_MISSING"));
            Assert.That(live.SceneId, Is.EqualTo(kitchen));
            Assert.That(live.Quantity("brass-key"), Is.EqualTo(2));
        }

        [Test]
        public void SlotPathsMetadataAndOversizedSavePreserveCurrentFile()
        {
            RequireLinux();
            var storage = Store();
            Assert.That(storage.Load(0).Status, Is.EqualTo(SaveStatus.InvalidSlot));
            Assert.That(storage.Save(4, Snapshot(kitchen), Timestamp).Status, Is.EqualTo(SaveStatus.InvalidSlot));
            Assert.That(new SaveStorage(preflight, "").Load(1).Status, Is.EqualTo(SaveStatus.StorageUnavailable));
            Assert.That(storage.Load(1).Status, Is.EqualTo(SaveStatus.SlotEmpty));
            for (int slot = 1; slot <= 3; slot++)
            {
                var saved = storage.Save(slot, Snapshot(kitchen), Timestamp.AddMinutes(slot));
                Assert.That(saved.Status, Is.EqualTo(SaveStatus.Saved), saved.Diagnostic);
                Assert.That(saved.Slot.SlotId, Is.EqualTo(slot));
                Assert.That(saved.Slot.Path, Is.EqualTo(Path.Combine(Path.GetDirectoryName(slotPath), $"slot-{slot}.json")));
                Assert.That(Store().Load(slot).Slot.Metadata.Value.SavedAtUtc, Is.EqualTo(Timestamp.AddMinutes(slot)));
            }
            byte[] before = File.ReadAllBytes(slotPath);
            var failed = storage.Save(1, Snapshot(garden, new string('雪', SaveEnvelopeCodec.MaxBytes / 3)), Timestamp);
            Assert.That(failed.Status, Is.EqualTo(SaveStatus.WriteFailed));
            Assert.That(failed.Diagnostic, Is.EqualTo("SAVE_TOO_LARGE"));
            Assert.That(File.ReadAllBytes(slotPath), Is.EqualTo(before));
            using (var file = File.OpenWrite(slotPath))
                file.SetLength(SaveEnvelopeCodec.MaxBytes + 1L);
            Assert.That(Store().Load(1).Diagnostic, Is.EqualTo("SAVE_TOO_LARGE"));
        }

        [Test]
        public void ExplicitBackupReadKeepsPrimaryAndReportsMetadata()
        {
            RequireLinux();
            SaveTwoVersions();
            File.WriteAllText(slotPath, "{partial");
            var storage = Store();
            var recovery = storage.Load(1);
            Assert.That(recovery.Status, Is.EqualTo(SaveStatus.RecoveryRequired));
            Assert.That(recovery.Snapshot, Is.Null);
            Assert.That(recovery.Slot.Metadata.Value.SceneId, Is.EqualTo(kitchen));
            var restored = storage.Load(1, useBackup: true);
            Assert.That(restored.Status, Is.EqualTo(SaveStatus.LoadedBackup));
            Assert.That(restored.Snapshot.SceneId, Is.EqualTo(kitchen));
            Assert.That(File.ReadAllText(slotPath), Is.EqualTo("{partial"));
            File.Delete(slotPath);
            Assert.That(storage.Load(1).Status, Is.EqualTo(SaveStatus.RecoveryRequired));
        }

        [TestCase(Game, "10000000000000000000000000000002", "WrongGame")]
        [TestCase("\"contentVersion\":3", "\"contentVersion\":4", "UnsupportedVersion")]
        [TestCase("\"schemaVersion\":1", "\"schemaVersion\":3", "UnsupportedVersion")]
        [TestCase(Garden, LegacyGarden, "MissingContent")]
        public void IncompatiblePrimaryKeepsDiagnosticEvenWithValidBackup(string from, string to, string expected)
        {
            RequireLinux();
            SaveTwoVersions();
            var incompatible = CurrentJson.Replace(from, to);
            File.WriteAllText(slotPath, incompatible);
            var storage = Store();
            Assert.That(storage.Load(1, useBackup: true).Status.ToString(), Is.EqualTo(expected));
            var written = storage.Save(1, Snapshot(garden), Timestamp);
            if (expected == "MissingContent")
            {
                Assert.That(written.Status, Is.EqualTo(SaveStatus.Saved));
                Assert.That(LoadBackupAfterDeletingPrimary().Snapshot.SceneId, Is.EqualTo(kitchen));
            }
            else
            {
                Assert.That(written.Status.ToString(), Is.EqualTo(expected));
                Assert.That(File.ReadAllText(slotPath), Is.EqualTo(incompatible));
            }
        }

        [TestCase("{\"schemaVersion\":3,\"futureBody\":{}}", "UnsupportedVersion")]
        [TestCase("{\"schemaVersion\":3147483648,\"futureBody\":{}}", "UnsupportedVersion")]
        [TestCase("{\"schemaVersion\":1,\"gameId\":\"" + Game + "\",\"contentVersion\":4,\"dialogueProgress\":[{}]}", "UnsupportedVersion")]
        [TestCase("{\"schemaVersion\":1,\"gameId\":\"" + Game + "\",\"contentVersion\":2147483648}", "UnsupportedVersion")]
        [TestCase("{\"schemaVersion\":1,\"gameId\":\"10000000000000000000000000000002\",\"contentVersion\":3}", "WrongGame")]
        public void IncompatibleHeaderProtectsPrimaryEvenWhenBodyCannotBeRead(string json, string expected)
        {
            RequireLinux();
            SaveTwoVersions();
            string backup = Path.ChangeExtension(slotPath, ".bak");
            byte[] backupBefore = File.ReadAllBytes(backup);
            File.WriteAllText(slotPath, json);

            var storage = Store();
            Assert.That(storage.Load(1, useBackup: true).Status.ToString(), Is.EqualTo(expected));
            var written = storage.Save(1, Snapshot(garden), Timestamp);
            Assert.That(written.Status.ToString(), Is.EqualTo(expected), written.Diagnostic);
            Assert.That(File.ReadAllText(slotPath), Is.EqualTo(json));
            Assert.That(File.ReadAllBytes(backup), Is.EqualTo(backupBefore));
        }

        [Test]
        public void WriteFailureDoesNotOfferBackupWhenPrimaryKeepsMissingContentDiagnostic()
        {
            RequireLinux();
            SaveTwoVersions();
            File.WriteAllText(slotPath, CurrentJson.Replace(Garden, LegacyGarden));
            var storage = Store(phase =>
            {
                if (phase == SaveWritePhase.BeforePromote)
                    throw new IOException("injected failure before publish");
            });

            var result = storage.Save(1, Snapshot(garden), Timestamp);
            Assert.That(result.Status, Is.EqualTo(SaveStatus.WriteFailed), result.Diagnostic);
            Assert.That(storage.Load(1, useBackup: true).Status, Is.EqualTo(SaveStatus.MissingContent));
            Assert.That(LoadBackupAfterDeletingPrimary().Snapshot.SceneId, Is.EqualTo(kitchen));
        }

        [TestCase("BeforeTempFlush", false)]
        [TestCase("AfterTempFlush", false)]
        [TestCase("BeforeBackup", false)]
        [TestCase("AfterBackup", false)]
        [TestCase("BeforePromote", false)]
        [TestCase("AfterPromote", true)]
        public void InjectedWriteFaultReadsLastPublishedVersionAfterReopen(string checkpoint, bool committed)
        {
            RequireLinux();
            SaveTwoVersions();
            var storage = Store(phase =>
            {
                if (phase.ToString() == checkpoint)
                    throw new IOException("injected " + checkpoint);
            });
            var attempted = storage.Save(1, Snapshot(kitchen, "third"), Timestamp.AddMinutes(2));
            Assert.That(attempted.Status, Is.EqualTo(committed ? SaveStatus.Saved : SaveStatus.WriteFailed), attempted.Diagnostic);
            var reopened = Store().Load(1);
            Assert.That(reopened.Status, Is.EqualTo(SaveStatus.Loaded));
            Assert.That(reopened.Snapshot.SceneId, Is.EqualTo(committed ? kitchen : garden));
            Assert.That(reopened.Slot.Metadata.Value.SavedAtUtc, Is.EqualTo(Timestamp.AddMinutes(committed ? 2 : 1)));
            Assert.That(Directory.GetFiles(Path.GetDirectoryName(slotPath), "*.stage*"), Is.Empty);
        }

        [Test]
        public void MissingPrimaryAfterPromoteErrorRecoversBackup()
        {
            RequireLinux();
            SaveTwoVersions();
            var storage = Store(phase =>
            {
                if (phase != SaveWritePhase.BeforePromote)
                    return;
                File.Delete(slotPath);
                throw new IOException("injected loss of primary");
            });
            var result = storage.Save(1, Snapshot(kitchen), Timestamp);
            Assert.That(result.Status, Is.EqualTo(SaveStatus.RecoveryRequired), result.Diagnostic);
            Assert.That(result.Slot.Metadata.Value.SceneId, Is.EqualTo(garden));
            Assert.That(Store().Load(1, useBackup: true).Snapshot.SceneId, Is.EqualTo(garden));
        }

        [Test]
        public void LinuxProcessContentionAndKillLeaveCommittedPrimaryReadable()
        {
            RequireLinux();
            Assert.That(File.Exists("/usr/bin/flock"), Is.True, "Linux process fixture needs util-linux flock.");
            SaveTwoVersions();
            string stage = slotPath + ".123456789012345678901234567890ab.stage";
            using var child = Process.Start(new ProcessStartInfo
            {
                FileName = "/usr/bin/flock",
                Arguments = $"-n -F \"{Path.ChangeExtension(slotPath, ".lock")}\" /bin/sh -c " +
                    $"\"touch '{stage}'; echo acquired; exec /bin/sleep 30\"",
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            try
            {
                var acquired = child.StandardOutput.ReadLineAsync();
                Assert.That(acquired.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(acquired.Result, Is.EqualTo("acquired"));
                Assert.That(Store().Load(1).Status, Is.EqualTo(SaveStatus.Busy));
                Assert.That(Store().Save(1, Snapshot(kitchen), Timestamp).Status, Is.EqualTo(SaveStatus.Busy));
                Assert.That(Store().Save(2, Snapshot(garden), Timestamp).Status, Is.EqualTo(SaveStatus.Saved));
            }
            finally
            {
                if (!child.HasExited)
                    child.Kill();
                Assert.That(child.WaitForExit(5000), Is.True);
            }
            Assert.That(File.Exists(stage), Is.True);
            Assert.That(Store().Load(1).Snapshot.SceneId, Is.EqualTo(garden));
            Assert.That(Store().Save(1, Snapshot(kitchen), Timestamp).Status, Is.EqualTo(SaveStatus.Saved));
            Assert.That(File.Exists(stage), Is.False);
        }

        private void SaveTwoVersions()
        {
            var first = Store().Save(1, Snapshot(kitchen), Timestamp);
            Assert.That(first.Status, Is.EqualTo(SaveStatus.Saved), first.Diagnostic);
            var second = Store().Save(1, Snapshot(garden), Timestamp.AddMinutes(1));
            Assert.That(second.Status, Is.EqualTo(SaveStatus.Saved), second.Diagnostic);
        }

        private SaveResult LoadBackupAfterDeletingPrimary()
        {
            File.Delete(slotPath);
            var restored = Store().Load(1, useBackup: true);
            Assert.That(restored.Status, Is.EqualTo(SaveStatus.LoadedBackup), restored.Diagnostic);
            return restored;
        }

        private SaveStorage Store(Action<SaveWritePhase> fault = null) => new(preflight, root, fault);

        private SessionSnapshot Snapshot(SceneId scene, string label = "") => new(state, scene, 12,
            new Dictionary<string, int> { ["z"] = 1, ["brass-key"] = 2 },
            new Dictionary<string, StateValue> { ["switch"] = new(false), ["label"] = new(label), ["count"] = new(3) },
            new Dictionary<string, ObjectStateKey> { ["Door"] = new("Locked") });

        private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

        private static void RequireLinux()
        {
            if (Application.platform is not (RuntimePlatform.LinuxEditor or RuntimePlatform.LinuxPlayer))
                Assert.Ignore("Linux storage fixture.");
        }
    }
}
