using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ShotVault.Data;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>Watches enabled source folders and raises MediaAdded for newly created files.</summary>
    public class FolderWatcherService : IDisposable
    {
        private readonly Database _db;
        private readonly LibraryScanner _scanner;
        private readonly List<FileSystemWatcher> _watchers = new();

        public event Action<MediaItem>? MediaAdded;
        public event Action<string>? MediaRemoved;
        /// <summary>Raised when a tracked file is renamed/moved within a watched tree. (oldPath, newPath)</summary>
        public event Action<string, string>? MediaRenamed;

        public FolderWatcherService(Database db, LibraryScanner scanner)
        {
            _db = db;
            _scanner = scanner;
        }

        public void Start(IEnumerable<MediaSourceDefinition> sources)
        {
            Stop();
            foreach (var src in sources)
            {
                if (!src.Enabled || !Directory.Exists(src.FolderPath)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(src.FolderPath)
                    {
                        IncludeSubdirectories = src.Recursive,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    var captured = src;
                    watcher.Created += (_, e) => OnFile(e.FullPath, captured);
                    watcher.Deleted += (_, e) => OnRemoved(e.FullPath);
                    watcher.Renamed += (_, e) =>
                    {
                        // A same-tree move/rename. If the old path was already indexed, report it as
                        // a path change so the view-model keeps the row + its metadata (favorites,
                        // notes, category). We never delete-then-reinsert here. If the old path was
                        // NOT indexed, this is a new file arriving via rename -> index it normally.
                        bool wasTracked = MediaClassifier.IsSupported(e.OldFullPath) && _db.MediaExists(e.OldFullPath);
                        if (wasTracked)
                        {
                            if (MediaClassifier.IsSupported(e.FullPath))
                                MediaRenamed?.Invoke(e.OldFullPath, e.FullPath);
                            else
                                OnRemoved(e.OldFullPath); // renamed to an unsupported extension
                        }
                        else
                        {
                            OnFile(e.FullPath, captured);
                        }
                    };
                    _watchers.Add(watcher);
                }
                catch { /* ignore folders we cannot watch */ }
            }
        }

        private void OnFile(string path, MediaSourceDefinition src)
        {
            if (!MediaClassifier.IsSupported(path)) return;
            _ = Task.Run(async () =>
            {
                await WaitForFileReady(path);
                if (!File.Exists(path) || _db.MediaExists(path)) return;
                var item = _scanner.BuildItem(path, src);
                item.Id = _db.InsertMedia(item);
                MediaAdded?.Invoke(item);
            });
        }

        private void OnRemoved(string path)
        {
            if (!MediaClassifier.IsSupported(path)) return;
            _ = Task.Run(() =>
            {
                // Only prune when the file is really gone (ignore transient writes).
                if (File.Exists(path)) return;
                MediaRemoved?.Invoke(path);
            });
        }

        private static async Task WaitForFileReady(string path)
        {
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        }

        public void Stop()
        {
            foreach (var w in _watchers)
            {
                try { w.Dispose(); } catch { /* ignore */ }
            }
            _watchers.Clear();
        }

        public void Dispose() => Stop();
    }
}
