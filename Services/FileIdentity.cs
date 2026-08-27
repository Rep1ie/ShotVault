using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ShotVault.Services
{
    /// <summary>A file's stable NTFS identity: the volume serial + the 64-bit file reference number.</summary>
    public readonly struct FileIdentity
    {
        public readonly ulong VolumeSerial;
        public readonly ulong FileId; // NTFS 64-bit file reference number (nFileIndex)

        public FileIdentity(ulong volumeSerial, ulong fileId)
        {
            VolumeSerial = volumeSerial;
            FileId = fileId;
        }

        public bool IsValid => FileId != 0;
    }

    /// <summary>
    /// Captures and resolves NTFS file identities. This is the cheap, admin-free core of move
    /// tracking: a file keeps the same (VolumeSerial, FileId) when it is moved or renamed anywhere
    /// on the same volume, so we can find its new location instantly with OpenFileById - no polling,
    /// no hashing, no full-disk scans. Works both while running and after a restart.
    /// </summary>
    public static class FileIdentityProvider
    {
        /// <summary>Reads the identity of an existing file. Returns null if it cannot be opened.</summary>
        public static FileIdentity? Get(string path)
        {
            try
            {
                using var h = CreateFileW(path, FILE_READ_ATTRIBUTES,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (h.IsInvalid) return null;
                if (!GetFileInformationByHandle(h, out var info)) return null;
                ulong fileId = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
                return new FileIdentity(info.VolumeSerialNumber, fileId);
            }
            catch { return null; }
        }

        /// <summary>
        /// Resolves the CURRENT full path of a file given its 64-bit file id, using any path that
        /// still points at the same volume as a hint. Returns null when the file no longer exists on
        /// that volume (deleted, or moved to a different volume). Requires no special privileges.
        /// </summary>
        public static string? TryResolvePath(string anyPathOnVolume, ulong fileId)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(anyPathOnVolume));
                if (string.IsNullOrEmpty(root)) return null;

                using var vol = CreateFileW(root, FILE_READ_ATTRIBUTES,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
                if (vol.IsInvalid) return null; // volume offline / not ready

                var desc = new FILE_ID_DESCRIPTOR
                {
                    dwSize = (uint)Marshal.SizeOf<FILE_ID_DESCRIPTOR>(),
                    Type = 0,           // FileIdType -> use the 64-bit FileId member
                    FileId = unchecked((long)fileId)
                };

                using var fh = OpenFileById(vol, ref desc, FILE_READ_ATTRIBUTES,
                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                    IntPtr.Zero, FILE_FLAG_BACKUP_SEMANTICS);
                if (fh.IsInvalid) return null; // id no longer present on this volume

                return GetFinalPath(fh);
            }
            catch { return null; }
        }

        private static string? GetFinalPath(SafeFileHandle h)
        {
            var sb = new StringBuilder(1024);
            uint res = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (res == 0) return null;
            if (res > sb.Capacity) { sb.EnsureCapacity((int)res + 1); res = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); if (res == 0) return null; }
            var p = sb.ToString();
            if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p.Substring(4);
            return p;
        }

        // ---------- Win32 interop ----------

        private const uint FILE_READ_ATTRIBUTES = 0x0080;
        private const uint FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2, FILE_SHARE_DELETE = 0x4;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000; // needed to open a directory/volume handle

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(
            SafeFileHandle hFile, out BY_HANDLE_FILE_INFORMATION lpFileInformation);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern SafeFileHandle OpenFileById(
            SafeFileHandle hVolumeHint, ref FILE_ID_DESCRIPTOR lpFileId,
            uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwFlagsAndAttributes);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandleW(
            SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        // Union is up to 16 bytes (FILE_ID_128); reserve the full size so marshaling is always valid.
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct FILE_ID_DESCRIPTOR
        {
            [FieldOffset(0)] public uint dwSize;
            [FieldOffset(4)] public int Type;   // FILE_ID_TYPE: 0 = FileIdType
            [FieldOffset(8)] public long FileId; // used when Type == FileIdType
        }
    }
}
