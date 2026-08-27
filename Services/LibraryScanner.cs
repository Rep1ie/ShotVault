using System;
using System.Collections.Generic;
using System.IO;
using ShotVault.Data;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>Walks source folders, classifies files and inserts new media into the database.</summary>
    public class LibraryScanner
    {
        private readonly Database _db;
        private readonly SteamGameResolver _steam;

        public LibraryScanner(Database db, SteamGameResolver steam)
        {
            _db = db;
            _steam = steam;
        }

        public int ScanSource(MediaSourceDefinition src)
        {
            if (!Directory.Exists(src.FolderPath)) return 0;
            int added = 0;
            foreach (var file in SafeEnumerateFiles(src.FolderPath, src.Recursive))
            {
                if (!MediaClassifier.IsSupported(file)) continue;
                // Steam keeps a low-res copy of every screenshot in a "thumbnails" subfolder.
                // Skip those so each screenshot appears once (the full-size file is the source of truth).
                if (src.Kind == SourceKind.Steam && IsSteamThumbnail(file)) continue;
                if (_db.MediaExists(file)) continue;
                _db.InsertMedia(BuildItem(file, src));
                added++;
            }
            return added;
        }

        /// <summary>Builds a MediaItem from a file, resolving game name based on the source kind.</summary>
        public MediaItem BuildItem(string path, MediaSourceDefinition src)
        {
            var fi = new FileInfo(path);
            var item = new MediaItem
            {
                FilePath = path,
                FileName = fi.Name,
                Kind = MediaClassifier.KindOf(path),
                Source = src.Kind,
                FileSize = fi.Exists ? fi.Length : 0,
                CreatedAt = fi.Exists ? fi.LastWriteTime : DateTime.Now,
                // "" means analyzed but no editor found; null would mean not-yet-analyzed.
                EditingSoftware = EditingSoftwareDetector.Detect(path) ?? ""
            };
            ResolveGame(item, src);
            return item;
        }

        private void ResolveGame(MediaItem item, MediaSourceDefinition src)
        {
            switch (src.Kind)
            {
                case SourceKind.Steam:
                    var appId = _steam.ExtractAppId(item.FilePath);
                    if (appId != null)
                    {
                        item.SteamAppId = appId;
                        item.GameName = _steam.ResolveNameOnline(appId) ?? $"App {appId}";
                    }
                    break;
                case SourceKind.Nvidia:
                    item.GameName = FirstSubfolder(src.FolderPath, item.FilePath);
                    break;
                case SourceKind.Sims:
                    item.GameName = "The Sims 4";
                    break;
            }
        }

        /// <summary>True when the file lives in a Steam "screenshots\thumbnails" folder.</summary>
        public static bool IsSteamThumbnail(string path)
        {
            var dir = Path.GetDirectoryName(path);
            return dir != null
                && string.Equals(Path.GetFileName(dir), "thumbnails", StringComparison.OrdinalIgnoreCase);
        }

        private static string? FirstSubfolder(string root, string filePath)
        {
            try
            {
                var rel = Path.GetRelativePath(root, filePath);
                var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return parts.Length > 1 ? parts[0] : null;
            }
            catch { return null; }
        }

        /// <summary>Enumerates files while skipping folders that throw (access denied, etc.).</summary>
        public static IEnumerable<string> SafeEnumerateFiles(string root, bool recursive)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                string[] files;
                try { files = Directory.GetFiles(dir); }
                catch { continue; }
                foreach (var f in files) yield return f;

                if (!recursive) continue;
                string[] subs;
                try { subs = Directory.GetDirectories(dir); }
                catch { continue; }
                foreach (var s in subs)
                {
                    // Skip large non-screenshot folders that some games keep next to their shots
                    // (e.g. The Sims 4 \Mods and \Tray), so we do not index mod preview images.
                    var name = Path.GetFileName(s);
                    if (string.Equals(name, "Mods", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "Tray", StringComparison.OrdinalIgnoreCase))
                        continue;
                    stack.Push(s);
                }
            }
        }
    }
}
