using System;
using System.Collections.Generic;
using System.IO;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>Finds the well-known folders where games and Windows drop screenshots and clips.</summary>
    public class SourceDetectionService
    {
        private readonly SteamGameResolver _steam;

        public SourceDetectionService(SteamGameResolver steam) => _steam = steam;

        public List<MediaSourceDefinition> DetectDefaults()
        {
            var list = new List<MediaSourceDefinition>();
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            var videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            var progX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var prog = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            AddIfExists(list, SourceKind.Windows, "Windows Screenshots", Path.Combine(pictures, "Screenshots"), true, true);
            AddIfExists(list, SourceKind.Xbox, "Xbox Game Bar", Path.Combine(videos, "Captures"), true, true);
            // NVIDIA/ShadowPlay typically writes to Videos\<Game>. Enabled off by default because it is broad.
            AddIfExists(list, SourceKind.Nvidia, "NVIDIA (ShadowPlay)", videos, true, false);
            // AMD Radeon ReLive saves captures to Videos\Radeon ReLive by default.
            AddIfExists(list, SourceKind.AmdReLive, "AMD ReLive", Path.Combine(videos, "Radeon ReLive"), true, true);
            // Ubisoft Connect (Uplay) overlay screenshots live under the launcher's screenshots folder.
            AddIfExists(list, SourceKind.Ubisoft, "Ubisoft Connect", Path.Combine(progX86, "Ubisoft", "Ubisoft Game Launcher", "screenshots"), true, true);
            AddIfExists(list, SourceKind.Ubisoft, "Ubisoft Connect", Path.Combine(prog, "Ubisoft", "Ubisoft Game Launcher", "screenshots"), true, true);
            // The Sims 4 saves to Documents (not Pictures/Videos), and its screenshot subfolder is
            // LOCALIZED ("Screenshots", "Снимки экрана", ...). Watch the game root recursively so the
            // folder name does not matter; the scanner skips the Mods/Tray noise folders.
            AddIfExists(list, SourceKind.Sims, "The Sims 4", Path.Combine(documents, "Electronic Arts", "The Sims 4"), true, true);

            foreach (var folder in _steam.GetScreenshotFolders())
            {
                list.Add(new MediaSourceDefinition
                {
                    Kind = SourceKind.Steam,
                    DisplayName = "Steam Screenshots",
                    FolderPath = folder,
                    Recursive = true,
                    Enabled = true
                });
            }

            return list;
        }

        private static void AddIfExists(List<MediaSourceDefinition> list, SourceKind kind,
            string name, string path, bool recursive, bool enabled)
        {
            if (Directory.Exists(path))
            {
                list.Add(new MediaSourceDefinition
                {
                    Kind = kind,
                    DisplayName = name,
                    FolderPath = path,
                    Recursive = recursive,
                    Enabled = enabled
                });
            }
        }
    }
}
