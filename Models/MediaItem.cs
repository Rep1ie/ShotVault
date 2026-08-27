using System;

namespace ShotVault.Models
{
    /// <summary>A single screenshot or clip tracked by the library.</summary>
    public class MediaItem
    {
        public long Id { get; set; }
        public string FilePath { get; set; } = "";
        public string FileName { get; set; } = "";
        public MediaKind Kind { get; set; }
        public SourceKind Source { get; set; }
        public string? GameName { get; set; }
        public string? SteamAppId { get; set; }
        public DateTime CreatedAt { get; set; }
        public long FileSize { get; set; }
        public bool IsFavorite { get; set; }
        public string? Notes { get; set; }
        public string? Tags { get; set; }

        /// <summary>Runtime flag: file is absent at FilePath (moved out, drive offline, or deleted). Not persisted.</summary>
        public bool IsMissing { get; set; }

        /// <summary>Editor detected from metadata (e.g. "After Effects"). Null = not yet analyzed, "" = analyzed, none found.</summary>
        public string? EditingSoftware { get; set; }

        public bool IsClip => Kind == MediaKind.Clip;
        public bool IsEdited => !string.IsNullOrEmpty(EditingSoftware);
        public string DisplayGame => string.IsNullOrWhiteSpace(GameName) ? "Unknown" : GameName!;
    }
}
