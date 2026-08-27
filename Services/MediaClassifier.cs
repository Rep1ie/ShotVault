using System.IO;
using System.Linq;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>Decides whether a file is media and whether it is a screenshot or a clip.</summary>
    public static class MediaClassifier
    {
        public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };
        public static readonly string[] VideoExtensions = { ".mp4", ".mkv", ".mov", ".avi", ".webm" };

        public static bool IsImage(string path) =>
            ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        public static bool IsVideo(string path) =>
            VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        public static bool IsSupported(string path) => IsImage(path) || IsVideo(path);

        public static MediaKind KindOf(string path) =>
            IsVideo(path) ? MediaKind.Clip : MediaKind.Screenshot;
    }
}
