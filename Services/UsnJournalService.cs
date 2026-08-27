using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ShotVault.Services
{
    /// <summary>
    /// Optional, best-effort reader of the NTFS USN Change Journal for a single fixed volume.
    ///
    /// Role in ShotVault: at startup we read ONLY the delta since the last saved checkpoint to learn
    /// which file reference numbers were renamed/moved while the app was closed. We then resolve
    /// their new paths through <see cref="FileIdentityProvider.TryResolvePath"/>. This avoids probing
    /// every library item and keeps startup cheap on large libraries.
    ///
    /// Notes / limitations (handled gracefully - any failure returns an empty set):
    ///   * Opening a raw volume handle for journal reads generally requires elevation (admin). If it
    ///     fails, USN is silently skipped and the File ID + fingerprint layers still do the job.
    ///   * NTFS only. FAT/exFAT/network volumes have no journal.
    ///   * We never create/enable a journal; we only read an existing one.
    /// </summary>
    public static class UsnJournalService
    {
        /// <summary>
        /// Reads renamed/moved file reference numbers since (journalId, nextUsn). On the first run for
        /// a volume, pass journalId = 0 to start from "now" (we skip historical records to stay light).
        /// The checkpoint (journalId, nextUsn) is advanced in place so the next run reads only new data.
        /// </summary>
        public static HashSet<ulong> ReadRenamedRefs(char driveLetter, ref long journalId, ref long nextUsn)
        {
            var result = new HashSet<ulong>();
            SafeFileHandle? vol = null;
            try
            {
                vol = CreateFileW($@"\\.\{driveLetter}:", GENERIC_READ,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (vol.IsInvalid) return result; // no permission / not NTFS

                if (!QueryJournal(vol, out var data)) return result;

                // If the journal was recreated (different id) or this is our first run, start at the
                // current end so we only track future changes - cheap and avoids replaying history.
                if (journalId == 0 || (ulong)journalId != data.UsnJournalID)
                {
                    journalId = unchecked((long)data.UsnJournalID);
                    nextUsn = data.NextUsn;
                    return result;
                }

                long start = nextUsn;
                const int bufSize = 64 * 1024;
                var buffer = Marshal.AllocHGlobal(bufSize);
                try
                {
                    while (true)
                    {
                        var read = new READ_USN_JOURNAL_DATA_V0
                        {
                            StartUsn = start,
                            ReasonMask = USN_REASON_RENAME_NEW_NAME | USN_REASON_RENAME_OLD_NAME,
                            ReturnOnlyOnClose = 0,
                            Timeout = 0,
                            BytesToWaitFor = 0,
                            UsnJournalID = data.UsnJournalID
                        };

                        int inSize = Marshal.SizeOf<READ_USN_JOURNAL_DATA_V0>();
                        var inBuf = Marshal.AllocHGlobal(inSize);
                        try
                        {
                            Marshal.StructureToPtr(read, inBuf, false);
                            if (!DeviceIoControl(vol, FSCTL_READ_USN_JOURNAL, inBuf, (uint)inSize,
                                    buffer, bufSize, out uint bytesReturned, IntPtr.Zero))
                                break;

                            if (bytesReturned <= sizeof(long)) break; // only the trailing next-USN, no records

                            long newNext = Marshal.ReadInt64(buffer);
                            int offset = sizeof(long);
                            while (offset < bytesReturned)
                            {
                                var recPtr = IntPtr.Add(buffer, offset);
                                int recordLength = Marshal.ReadInt32(recPtr, 0);
                                if (recordLength <= 0) break;

                                // USN_RECORD_V2 layout: FileReferenceNumber @ 8, Reason @ 40.
                                ulong fileRef = unchecked((ulong)Marshal.ReadInt64(recPtr, 8));
                                uint reason = unchecked((uint)Marshal.ReadInt32(recPtr, 40));
                                if ((reason & (USN_REASON_RENAME_NEW_NAME | USN_REASON_RENAME_OLD_NAME)) != 0)
                                    result.Add(fileRef);

                                offset += recordLength;
                            }

                            if (newNext <= start) break;
                            start = newNext;
                        }
                        finally { Marshal.FreeHGlobal(inBuf); }
                    }
                }
                finally { Marshal.FreeHGlobal(buffer); }

                nextUsn = start;
            }
            catch { /* best-effort: fall back to the other layers */ }
            finally { vol?.Dispose(); }
            return result;
        }

        private static bool QueryJournal(SafeFileHandle vol, out USN_JOURNAL_DATA_V0 data)
        {
            data = default;
            int size = Marshal.SizeOf<USN_JOURNAL_DATA_V0>();
            var outBuf = Marshal.AllocHGlobal(size);
            try
            {
                if (!DeviceIoControl(vol, FSCTL_QUERY_USN_JOURNAL, IntPtr.Zero, 0,
                        outBuf, (uint)size, out _, IntPtr.Zero))
                    return false;
                data = Marshal.PtrToStructure<USN_JOURNAL_DATA_V0>(outBuf);
                return true;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(outBuf); }
        }

        // ---------- Win32 interop ----------

        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2;
        private const uint OPEN_EXISTING = 3;
        private const uint FSCTL_QUERY_USN_JOURNAL = 0x000900f4;
        private const uint FSCTL_READ_USN_JOURNAL = 0x000900bb;
        private const uint USN_REASON_RENAME_OLD_NAME = 0x00001000;
        private const uint USN_REASON_RENAME_NEW_NAME = 0x00002000;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize,
            IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

        [StructLayout(LayoutKind.Sequential)]
        private struct USN_JOURNAL_DATA_V0
        {
            public ulong UsnJournalID;
            public long FirstUsn;
            public long NextUsn;
            public long LowestValidUsn;
            public long MaxUsn;
            public ulong MaximumSize;
            public ulong AllocationDelta;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct READ_USN_JOURNAL_DATA_V0
        {
            public long StartUsn;
            public uint ReasonMask;
            public uint ReturnOnlyOnClose;
            public ulong Timeout;
            public ulong BytesToWaitFor;
            public ulong UsnJournalID;
        }
    }
}
