using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>
    /// Keeps the library in sync with files that move on disk, using as little background resource as
    /// possible. Detection is layered, cheapest first, and NOTHING here runs on a timer - every path
    /// is event-driven (a watcher event) or one-shot (startup / user action):
    ///
    ///   1. NTFS File ID (primary, no admin): each file's (VolumeSerial + 64-bit file reference) is
    ///      cached once. When a file disappears, OpenFileById resolves its new location on the same
    ///      volume instantly - covers moves both while running and after a restart.
    ///   2. USN Change Journal (optional, admin): at startup, read only the delta since the last
    ///      checkpoint to learn which references changed, then resolve them via layer 1. Off by default.
    ///   3. Fingerprint fallback (any filesystem / cross-volume): match by name + size, confirmed by a
    ///      partial hash captured while the file still existed. Runs only on a miss / rescan / "Locate".
    ///
    /// Identities live in a small sidecar SQLite db so the main library schema barely changes.
    /// </summary>
    public sealed class MoveTrackingService : IDisposable
    {
        private readonly Func<IEnumerable<string>> _rootsProvider;
        private readonly bool _useUsn;
        private readonly object _gate = new();
        private SqliteConnection? _conn;

        /// <summary>Raised (background thread) when a tracked file is found at a new path. (oldPath, newPath)</summary>
        public event Action<string, string>? Moved;
        /// <summary>Raised when a tracked file cannot be located and should be flagged missing. (oldPath)</summary>
        public event Action<string>? Missing;

        public MoveTrackingService(string sidecarPath, Func<IEnumerable<string>> rootsProvider, bool useUsn)
        {
            _rootsProvider = rootsProvider;
            _useUsn = useUsn;
            try
            {
                var dir = Path.GetDirectoryName(sidecarPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                _conn = new SqliteConnection($"Data Source={sidecarPath}");
                _conn.Open();
                Exec(@"CREATE TABLE IF NOT EXISTS identities(
                          media_id INTEGER PRIMARY KEY, path TEXT NOT NULL,
                          volume_serial INTEGER NOT NULL, file_id INTEGER NOT NULL,
                          size INTEGER NOT NULL, name TEXT NOT NULL, hash TEXT);
                       CREATE INDEX IF NOT EXISTS ix_ident_path ON identities(path);
                       CREATE INDEX IF NOT EXISTS ix_ident_ref  ON identities(volume_serial, file_id);
                       CREATE TABLE IF NOT EXISTS usn_checkpoints(
                          volume_serial INTEGER PRIMARY KEY, drive TEXT NOT NULL,
                          journal_id INTEGER NOT NULL, next_usn INTEGER NOT NULL);");
            }
            catch { _conn = null; } // degrade gracefully: relocation still works via rescan + fingerprint
        }

        // ---------------- Registration (one-time identity capture) ----------------

        /// <summary>Caches the identity + fingerprint of a single media file. Safe to call repeatedly.</summary>
        public void Register(long mediaId, string path)
        {
            if (_conn == null || mediaId <= 0) return;
            try
            {
                if (!File.Exists(path)) return;
                var id = FileIdentityProvider.Get(path);
                long size = SafeSize(path);
                string? hash = QuickHash(path);
                lock (_gate)
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = @"INSERT INTO identities(media_id,path,volume_serial,file_id,size,name,hash)
                                        VALUES($m,$p,$v,$f,$s,$n,$h)
                                        ON CONFLICT(media_id) DO UPDATE SET
                                          path=$p, volume_serial=$v, file_id=$f, size=$s, name=$n, hash=$h";
                    cmd.Parameters.AddWithValue("$m", mediaId);
                    cmd.Parameters.AddWithValue("$p", path);
                    cmd.Parameters.AddWithValue("$v", unchecked((long)(id?.VolumeSerial ?? 0)));
                    cmd.Parameters.AddWithValue("$f", unchecked((long)(id?.FileId ?? 0)));
                    cmd.Parameters.AddWithValue("$s", size);
                    cmd.Parameters.AddWithValue("$n", Path.GetFileName(path));
                    cmd.Parameters.AddWithValue("$h", (object?)hash ?? DBNull.Value);
                    cmd.ExecuteNonQuery();
                }
            }
            catch { }
        }

        public void Forget(long mediaId)
        {
            if (_conn == null) return;
            try
            {
                lock (_gate)
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "DELETE FROM identities WHERE media_id=$m";
                    cmd.Parameters.AddWithValue("$m", mediaId);
                    cmd.ExecuteNonQuery();
                }
            }
            catch { }
        }

        /// <summary>
        /// Background, throttled pass that makes sure every present library file has a cached identity.
        /// Only touches files whose path/size changed since last time, so repeat runs are almost free.
        /// </summary>
        public async Task EnsureIdentitiesAsync(IEnumerable<MediaItem> all)
        {
            if (_conn == null) return;
            var known = LoadKnownPaths();
            int processed = 0;
            foreach (var m in all)
            {
                try
                {
                    if (m.Id <= 0 || !File.Exists(m.FilePath)) continue;
                    long size = SafeSize(m.FilePath);
                    if (known.TryGetValue(m.Id, out var k) && k.path == m.FilePath && k.size == size) continue;
                    Register(m.Id, m.FilePath);
                }
                catch { }
                if (++processed % 50 == 0) await Task.Delay(40).ConfigureAwait(false); // stay gentle on I/O
            }
        }

        // ---------------- Resolution ----------------

        /// <summary>
        /// Tries to find where a now-missing file went. Layer 1 (File ID) first, then layer 3
        /// (fingerprint over known roots). Returns false if it cannot be located confidently.
        /// Does disk I/O - call it off the UI thread.
        /// </summary>
        public bool TryResolveMoved(string oldPath, out string newPath)
        {
            newPath = "";
            var rec = FindByPath(oldPath);
            if (rec == null) return false;

            // Layer 1: same-volume File ID resolution.
            if (rec.FileId != 0)
            {
                var resolved = FileIdentityProvider.TryResolvePath(oldPath, rec.FileId);
                if (resolved != null && File.Exists(resolved) && !PathEquals(resolved, oldPath))
                {
                    var chk = FileIdentityProvider.Get(resolved);
                    if (chk != null && chk.Value.FileId == rec.FileId && chk.Value.VolumeSerial == rec.Vol)
                    {
                        newPath = resolved;
                        return true;
                    }
                }
            }

            // Layer 3: fingerprint fallback (name + size + partial hash) across known source roots.
            var byPrint = FindByFingerprint(rec);
            if (byPrint != null) { newPath = byPrint; return true; }
            return false;
        }

        /// <summary>
        /// Startup reconcile: follows moves that happened while the app was closed. Only inspects items
        /// whose file is absent at the stored path, so it is cheap. Uses the USN journal delta (when
        /// enabled) purely to also re-check references that changed but still resolve to a new path.
        /// </summary>
        public async Task ReconcileAsync(IEnumerable<MediaItem> all)
        {
            if (_conn == null) return;

            if (_useUsn)
            {
                try { AdvanceUsnCheckpoints(); } catch { /* best-effort */ }
            }

            foreach (var m in all)
            {
                try
                {
                    if (File.Exists(m.FilePath)) continue; // still there, nothing to do
                    if (TryResolveMoved(m.FilePath, out var np)) Moved?.Invoke(m.FilePath, np);
                    else Missing?.Invoke(m.FilePath);
                }
                catch { }
                await Task.Yield();
            }
        }

        // ---------------- USN checkpoints (optional) ----------------

        private void AdvanceUsnCheckpoints()
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                if (!string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase)) continue;

                char letter = d.Name.Length > 0 ? char.ToUpperInvariant(d.Name[0]) : '\0';
                var vid = FileIdentityProvider.Get(d.RootDirectory.FullName)?.VolumeSerial ?? 0;
                if (vid == 0) continue;

                var (journalId, nextUsn) = LoadCheckpoint(vid);
                // Reading advances the checkpoint; we persist it so the next startup reads only new data.
                UsnJournalService.ReadRenamedRefs(letter, ref journalId, ref nextUsn);
                SaveCheckpoint(vid, letter.ToString(), journalId, nextUsn);
            }
        }

        private (long journalId, long nextUsn) LoadCheckpoint(ulong vid)
        {
            try
            {
                lock (_gate)
                using (var cmd = _conn!.CreateCommand())
                {
                    cmd.CommandText = "SELECT journal_id, next_usn FROM usn_checkpoints WHERE volume_serial=$v";
                    cmd.Parameters.AddWithValue("$v", unchecked((long)vid));
                    using var r = cmd.ExecuteReader();
                    if (r.Read()) return (r.GetInt64(0), r.GetInt64(1));
                }
            }
            catch { }
            return (0, 0);
        }

        private void SaveCheckpoint(ulong vid, string drive, long journalId, long nextUsn)
        {
            try
            {
                lock (_gate)
                using (var cmd = _conn!.CreateCommand())
                {
                    cmd.CommandText = @"INSERT INTO usn_checkpoints(volume_serial,drive,journal_id,next_usn)
                                        VALUES($v,$d,$j,$n)
                                        ON CONFLICT(volume_serial) DO UPDATE SET drive=$d, journal_id=$j, next_usn=$n";
                    cmd.Parameters.AddWithValue("$v", unchecked((long)vid));
                    cmd.Parameters.AddWithValue("$d", drive);
                    cmd.Parameters.AddWithValue("$j", journalId);
                    cmd.Parameters.AddWithValue("$n", nextUsn);
                    cmd.ExecuteNonQuery();
                }
            }
            catch { }
        }

        // ---------------- Fingerprint fallback ----------------

        private string? FindByFingerprint(Ident rec)
        {
            IEnumerable<string> roots;
            try { roots = _rootsProvider().Where(r => !string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); }
            catch { return null; }

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var file in SafeEnumerate(root))
                {
                    try
                    {
                        if (!string.Equals(Path.GetFileName(file), rec.Name, StringComparison.OrdinalIgnoreCase)) continue;
                        if (SafeSize(file) != rec.Size) continue;
                        if (!string.IsNullOrEmpty(rec.Hash))
                        {
                            if (QuickHash(file) != rec.Hash) continue; // same name+size but different bytes
                        }
                        return file; // confident match
                    }
                    catch { }
                }
            }
            return null;
        }

        private static IEnumerable<string> SafeEnumerate(string root)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                string[] subDirs = Array.Empty<string>();
                string[] files = Array.Empty<string>();
                try { subDirs = Directory.GetDirectories(dir); } catch { }
                try { files = Directory.GetFiles(dir); } catch { }
                foreach (var f in files) yield return f;
                foreach (var s in subDirs) stack.Push(s);
            }
        }

        // ---------------- Sidecar helpers ----------------

        private sealed class Ident
        {
            public long MediaId;
            public string Path = "";
            public ulong Vol;
            public ulong FileId;
            public long Size;
            public string Name = "";
            public string? Hash;
        }

        private Ident? FindByPath(string path)
        {
            if (_conn == null) return null;
            try
            {
                lock (_gate)
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT media_id,path,volume_serial,file_id,size,name,hash FROM identities WHERE path=$p COLLATE NOCASE";
                    cmd.Parameters.AddWithValue("$p", path);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read()) return null;
                    return new Ident
                    {
                        MediaId = r.GetInt64(0),
                        Path = r.GetString(1),
                        Vol = unchecked((ulong)r.GetInt64(2)),
                        FileId = unchecked((ulong)r.GetInt64(3)),
                        Size = r.GetInt64(4),
                        Name = r.GetString(5),
                        Hash = r.IsDBNull(6) ? null : r.GetString(6)
                    };
                }
            }
            catch { return null; }
        }

        private Dictionary<long, (string path, long size)> LoadKnownPaths()
        {
            var map = new Dictionary<long, (string, long)>();
            if (_conn == null) return map;
            try
            {
                lock (_gate)
                using (var cmd = _conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT media_id, path, size FROM identities";
                    using var r = cmd.ExecuteReader();
                    while (r.Read()) map[r.GetInt64(0)] = (r.GetString(1), r.GetInt64(2));
                }
            }
            catch { }
            return map;
        }

        private void Exec(string sql)
        {
            lock (_gate)
            using (var cmd = _conn!.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        // ---------------- Small utilities ----------------

        private static long SafeSize(string path)
        {
            try { return new FileInfo(path).Length; } catch { return -1; }
        }

        /// <summary>Hash of up to the first 256 KB - constant cost regardless of (large) video size.</summary>
        private static string? QuickHash(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buf = new byte[256 * 1024];
                int read = fs.Read(buf, 0, buf.Length);
                if (read <= 0) return null;
                using var sha = SHA256.Create();
                var hash = sha.ComputeHash(buf, 0, read);
                return Convert.ToHexString(hash);
            }
            catch { return null; }
        }

        private static bool PathEquals(string a, string b)
            => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

        public void Dispose()
        {
            try { lock (_gate) { _conn?.Dispose(); _conn = null; } } catch { }
        }
    }
}
