using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DA2.AdventureFramework
{
    internal static class LinuxSaveFiles
    {
        private const int LockExclusive = 2;
        private const int LockNonBlocking = 4;
        private const int TryAgain = 11;
        private const int Interrupted = 4;

        public static bool TryLock(string path, out FileStream slotLock)
        {
            slotLock = null;
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                throw new PlatformNotSupportedException("Save storage requires Linux slot locks.");

            // Keep the lock file in place. Removing it would allow two processes to lock different inodes.
            var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            try
            {
                int error;
                do
                {
                    if (Flock(file.SafeFileHandle, LockExclusive | LockNonBlocking) == 0)
                    {
                        slotLock = file;
                        return true;
                    }
                    error = Marshal.GetLastWin32Error();
                } while (error == Interrupted);

                if (error == TryAgain)
                    return false;
                throw new IOException($"Slot lock failed (errno {error}).");
            }
            finally
            {
                if (slotLock == null)
                    file.Dispose();
            }
        }

        public static void Promote(string staging, string destination)
        {
            if (Rename(staging, destination) != 0)
                throw new IOException($"Save rename failed (errno {Marshal.GetLastWin32Error()}).");
        }

        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        private static extern int Flock(SafeFileHandle descriptor, int operation);

        [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
        private static extern int Rename([MarshalAs(UnmanagedType.LPUTF8Str)] string source,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string destination);
    }
}
