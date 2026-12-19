using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

namespace DA2.AdventureFramework
{
    internal enum SaveWritePhase
    {
        BeforeTempFlush, AfterTempFlush, BeforeBackup, AfterBackup, BeforePromote, AfterPromote
    }

    internal sealed class SlotConfirmation
    {
        private readonly string path;
        private readonly string primary;
        private readonly string backup;

        internal SlotConfirmation(string path, string primary, string backup)
        {
            this.path = path;
            this.primary = primary;
            this.backup = backup;
        }

        internal bool Matches(SlotConfirmation current) =>
            path == current.path && primary == current.primary && backup == current.backup;
    }

    public readonly struct SaveResult
    {
        public SaveStatus Status { get; }
        public SaveSlot Slot { get; }
        internal SessionSnapshot Snapshot { get; }
        internal SlotConfirmation Confirmation { get; }
        public string Diagnostic { get; }

        internal SaveResult(SaveStatus status, SaveSlot slot, string diagnostic = null, SessionSnapshot snapshot = null,
            SlotConfirmation confirmation = null)
        {
            Status = status;
            Slot = slot;
            Diagnostic = diagnostic;
            Snapshot = snapshot;
            Confirmation = confirmation;
        }
    }

    internal sealed class SaveStorage
    {
        private readonly SavePreflight preflight;
        private readonly string persistentRoot;
        private readonly Action<SaveWritePhase> fault;

        public SaveStorage(GameCatalog catalog, StateCatalog state)
            : this(new SavePreflight(catalog, state), Application.persistentDataPath) { }

        internal SaveStorage(SavePreflight preflight, string persistentRoot, Action<SaveWritePhase> fault = null)
        {
            this.preflight = preflight;
            this.persistentRoot = persistentRoot;
            this.fault = fault;
        }

        public SaveResult Load(int slotId, bool useBackup = false, SlotConfirmation expected = null) => WithSlot(slotId, slot =>
        {
            var primary = Read(slot, slot.Path, out var primaryBytes);
            if (useBackup && primary.Status == SaveStatus.Loaded)
                return new SaveResult(SaveStatus.SlotChanged, primary.Slot, "SAVE_PRIMARY_AVAILABLE");
            if (!CanLoadBackup(primary.Status))
                return primary;

            var backup = Read(slot, BackupPath(slot.Path), out var backupBytes);
            if (expected == null && (backup.Status != SaveStatus.Loaded || useBackup))
                return backup.Status == SaveStatus.Loaded ? WithStatus(backup, SaveStatus.LoadedBackup) : primary;
            var current = Stamp(slot, primary, primaryBytes, backup, backupBytes);
            if (expected != null && !expected.Matches(current))
                return new SaveResult(SaveStatus.SlotChanged, backup.Slot, "SAVE_SLOT_CHANGED");
            if (backup.Status != SaveStatus.Loaded)
                return primary;
            return useBackup ? WithStatus(backup, SaveStatus.LoadedBackup)
                : new SaveResult(SaveStatus.RecoveryRequired, backup.Slot, "SAVE_BACKUP_AVAILABLE", confirmation: current);
        });

        public SaveResult Save(int slotId, SessionSnapshot snapshot, DateTimeOffset savedAtUtc, bool allowOverwrite = true,
            SlotConfirmation expected = null) =>
            WithSlot(slotId, slot => Write(slot, snapshot, savedAtUtc, allowOverwrite, expected));

        internal static bool IsSlotId(int slotId) => slotId is >= 1 and <= 3;

        private SaveResult WithSlot(int slotId, Func<SaveSlot, SaveResult> operation)
        {
            var slot = new SaveSlot(slotId, null, null);
            if (!IsSlotId(slotId))
                return new SaveResult(SaveStatus.InvalidSlot, slot, "SAVE_INVALID_SLOT");
            if (string.IsNullOrWhiteSpace(persistentRoot) || !Path.IsPathRooted(persistentRoot) || !preflight.GameId.IsValid)
                return new SaveResult(SaveStatus.StorageUnavailable, slot, "SAVE_INVALID_ROOT");

            try
            {
                string directory = Path.Combine(persistentRoot, "AdventureFramework", preflight.GameId.ToString());
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"slot-{slotId}.json");
                slot = new SaveSlot(slotId, null, path);
                if (!LinuxSaveFiles.TryLock(Path.ChangeExtension(path, ".lock"), out var slotLock))
                    return new SaveResult(SaveStatus.Busy, slot, "SAVE_SLOT_BUSY");
                using (slotLock)
                    return operation(slot);
            }
            catch (Exception error) when (IsStorageError(error) || error is ArgumentException or PlatformNotSupportedException)
            {
                return new SaveResult(SaveStatus.StorageUnavailable, slot, "SAVE_STORAGE_UNAVAILABLE: " + error.Message);
            }
        }

        private SaveResult Write(SaveSlot slot, SessionSnapshot snapshot, DateTimeOffset savedAtUtc, bool allowOverwrite,
            SlotConfirmation expected)
        {
            var primary = Read(slot, slot.Path, out byte[] previousBytes);
            if (primary.Status is SaveStatus.WrongGame or SaveStatus.UnsupportedVersion)
                return primary;
            if (!allowOverwrite || expected != null)
            {
                var backup = Read(slot, BackupPath(slot.Path), out var backupBytes);
                if (expected != null)
                {
                    if (!expected.Matches(Stamp(slot, primary, previousBytes, backup, backupBytes)))
                        return new SaveResult(SaveStatus.SlotChanged, primary.Slot, "SAVE_SLOT_CHANGED");
                }
                else if (primary.Status != SaveStatus.SlotEmpty || backup.Status != SaveStatus.SlotEmpty)
                {
                    var occupied = primary.Status != SaveStatus.SlotEmpty ? primary.Slot : backup.Slot;
                    return new SaveResult(SaveStatus.OverwriteRequired, occupied, "SAVE_CONFIRM_OVERWRITE",
                        confirmation: Stamp(slot, primary, previousBytes, backup, backupBytes));
                }
            }
            if (preflight.Write(snapshot, savedAtUtc, out byte[] bytes, out string diagnostic) != SaveStatus.Saved)
                return new SaveResult(SaveStatus.WriteFailed, slot, diagnostic);

            string staging = slot.Path + "." + Guid.NewGuid().ToString("N") + ".stage";
            string backupStaging = staging + ".bak";
            byte[] digest = Digest(bytes);
            try
            {
                CleanStaging(slot.Path);
                using (var file = OpenStaging(staging))
                {
                    file.Write(bytes, 0, bytes.Length);
                    fault?.Invoke(SaveWritePhase.BeforeTempFlush);
                    file.Flush(flushToDisk: true);
                }
                fault?.Invoke(SaveWritePhase.AfterTempFlush);
                var verified = Read(slot, staging, out byte[] stagedBytes);
                if (verified.Status != SaveStatus.Loaded || !Matches(stagedBytes, digest))
                    throw new IOException("Staged save failed validation.");

                if (primary.Status == SaveStatus.Loaded)
                {
                    fault?.Invoke(SaveWritePhase.BeforeBackup);
                    using (var file = OpenStaging(backupStaging))
                    {
                        file.Write(previousBytes, 0, previousBytes.Length);
                        file.Flush(flushToDisk: true);
                    }
                    LinuxSaveFiles.Promote(backupStaging, BackupPath(slot.Path));
                    fault?.Invoke(SaveWritePhase.AfterBackup);
                }

                fault?.Invoke(SaveWritePhase.BeforePromote);
                LinuxSaveFiles.Promote(staging, slot.Path);
                fault?.Invoke(SaveWritePhase.AfterPromote);
                var published = Read(slot, slot.Path, out byte[] publishedBytes);
                if (published.Status == SaveStatus.Loaded && Matches(publishedBytes, digest))
                    return WithStatus(published, SaveStatus.Saved);

                return ResolveWriteFailure(slot, published, "SAVE_PUBLISH_VERIFY_FAILED");
            }
            catch (Exception error) when (IsStorageError(error))
            {
                string failure = "SAVE_WRITE_FAILED: " + error.Message;
                var published = TryReadAfterFailure(slot, slot.Path, out byte[] publishedBytes);
                if (published.Status == SaveStatus.Loaded && Matches(publishedBytes, digest))
                    return WithStatus(published, SaveStatus.Saved);
                return ResolveWriteFailure(slot, published, failure);
            }
            finally
            {
                DeleteStaging(staging);
                DeleteStaging(backupStaging);
            }
        }

        private SaveResult ResolveWriteFailure(SaveSlot slot, SaveResult primary, string failure)
        {
            if (!CanLoadBackup(primary.Status))
                return new SaveResult(SaveStatus.WriteFailed, primary.Slot, failure);
            var backup = TryReadAfterFailure(slot, BackupPath(slot.Path), out _);
            return backup.Status == SaveStatus.Loaded
                ? new SaveResult(SaveStatus.RecoveryRequired, backup.Slot, failure)
                : new SaveResult(SaveStatus.WriteFailed, slot, failure);
        }

        private SaveResult Read(SaveSlot slot, string path, out byte[] bytes)
        {
            bytes = null;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var data = new MemoryStream((int)Math.Min(file.Length, SaveEnvelopeCodec.MaxBytes));
                byte[] buffer = new byte[8192];
                int count;
                while ((count = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (data.Length + count > SaveEnvelopeCodec.MaxBytes)
                        return new SaveResult(SaveStatus.Corrupt, slot, "SAVE_TOO_LARGE");
                    data.Write(buffer, 0, count);
                }
                bytes = data.ToArray();
                var status = preflight.Read(bytes, out var metadata, out var snapshot, out var diagnostic);
                return new SaveResult(status, new SaveSlot(slot.SlotId, metadata, slot.Path), diagnostic, snapshot);
            }
            catch (FileNotFoundException)
            {
                return new SaveResult(SaveStatus.SlotEmpty, slot);
            }
        }

        private SaveResult TryReadAfterFailure(SaveSlot slot, string path, out byte[] bytes)
        {
            try { return Read(slot, path, out bytes); }
            catch (Exception error) when (IsStorageError(error))
            {
                bytes = null;
                return new SaveResult(SaveStatus.StorageUnavailable, slot, error.Message);
            }
        }

        private static string BackupPath(string primary) => Path.ChangeExtension(primary, ".bak");

        private static SlotConfirmation Stamp(SaveSlot slot, SaveResult primary, byte[] primaryBytes,
            SaveResult backup, byte[] backupBytes) =>
            new(slot.Path, FileStamp(slot.Path, primary, primaryBytes), FileStamp(BackupPath(slot.Path), backup, backupBytes));

        private static string FileStamp(string path, SaveResult result, byte[] bytes)
        {
            if (result.Status == SaveStatus.SlotEmpty)
                return null;
            if (bytes != null)
                return Convert.ToBase64String(Digest(bytes));

            // The reader declines to read oversized files. Track their file metadata without reading them.
            var file = new FileInfo(path);
            return $"{file.Length}/{file.LastWriteTimeUtc.Ticks}/{file.CreationTimeUtc.Ticks}";
        }

        private static bool CanLoadBackup(SaveStatus primary) => primary is SaveStatus.SlotEmpty or SaveStatus.Corrupt;

        private static FileStream OpenStaging(string path) =>
            new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        private static SaveResult WithStatus(SaveResult result, SaveStatus status) =>
            new(status, result.Slot, snapshot: status == SaveStatus.LoadedBackup ? result.Snapshot : null);

        private static byte[] Digest(byte[] bytes)
        {
            using var hash = SHA256.Create();
            return hash.ComputeHash(bytes);
        }

        private static bool Matches(byte[] bytes, byte[] digest) => bytes != null && Digest(bytes).SequenceEqual(digest);

        private static bool IsStorageError(Exception error) => error is IOException or UnauthorizedAccessException;

        private static void CleanStaging(string primary)
        {
            string prefix = Path.GetFileName(primary) + ".";
            foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(primary), prefix + "*"))
            {
                // Mono's directory pattern can also match the filename without the trailing ".*".
                string filename = Path.GetFileName(file);
                if (!filename.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                string suffix = filename.Substring(prefix.Length);
                int separator = suffix.IndexOf('.');
                if (separator == 32 && Guid.TryParseExact(suffix.Substring(0, separator), "N", out _) &&
                    suffix.Substring(separator) is ".stage" or ".stage.bak")
                    DeleteStaging(file);
            }
        }

        private static void DeleteStaging(string path)
        {
            try { File.Delete(path); }
            catch (Exception error) when (IsStorageError(error)) { }
        }
    }
}
