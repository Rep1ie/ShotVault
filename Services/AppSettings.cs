using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace ShotVault.Services
{
    /// <summary>Small persisted user-preferences blob stored next to the database.</summary>
    public class AppSettings
    {
        public int SortMode { get; set; } = 0; // 0 = game, 1 = date, 2 = type

        /// <summary>Capture third-party screenshots (LightShot etc.) saved to any folder after PrintScreen.</summary>
        public bool CaptureOnPrintScreen { get; set; } = true;

        /// <summary>How long after a PrintScreen press a newly saved file still counts (seconds).</summary>
        public int PrintScreenWindowSeconds { get; set; } = 90;

        /// <summary>User-created categories that persist in the sidebar even when they contain no media yet.</summary>
        public List<string> CustomCategories { get; set; } = new();

        /// <summary>Read the NTFS USN change journal at startup (needs admin). Off by default -
        /// File ID + fingerprint relocation work without it and without elevation.</summary>
        public bool UseUsnJournal { get; set; } = false;

        /// <summary>Whether the window was maximized (fullscreen) last time the app was closed.</summary>
        public bool IsMaximized { get; set; } = false;

        public static AppSettings Load(string path)
        {
            try
            {
                if (File.Exists(path))
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
            }
            catch { /* fall back to defaults */ }
            return new AppSettings();
        }

        public static void Save(string path, AppSettings settings)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonSerializer.Serialize(settings));
            }
            catch { /* non-fatal */ }
        }
    }
}
