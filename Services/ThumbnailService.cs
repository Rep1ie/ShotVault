using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ShotVault.Services
{
    /// <summary>
    /// Provides thumbnails. Images are decoded directly by the UI, so this mainly
    /// generates and caches a single JPEG frame for video clips using ffmpeg.
    /// If ffmpeg is not on PATH, video thumbnails are simply skipped (placeholder shown).
    /// </summary>
    public class ThumbnailService
    {
        private readonly string _cacheDir;
        private readonly string _ffmpegPath;

        public ThumbnailService(string cacheDir, string? ffmpegPath = null)
        {
            _cacheDir = cacheDir;
            _ffmpegPath = ResolveFfmpeg(ffmpegPath);
            Directory.CreateDirectory(cacheDir);
        }

        /// <summary>
        /// Finds ffmpeg. Priority: explicit path -> ffmpeg.exe next to the app ->
        /// .\ffmpeg\ffmpeg.exe next to the app -> "ffmpeg" on the system PATH.
        /// </summary>
        private static string ResolveFfmpeg(string? explicitPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
                return explicitPath;

            var baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "ffmpeg.exe"),
                Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe")
            };
            foreach (var c in candidates)
                if (File.Exists(c)) return c;

            return "ffmpeg"; // rely on PATH as a last resort
        }

        public string? GetVideoThumbnail(string videoPath)
        {
            try
            {
                var outPath = Path.Combine(_cacheDir, Hash(videoPath) + ".jpg");
                if (File.Exists(outPath)) return outPath;

                var psi = new ProcessStartInfo
                {
                    FileName = _ffmpegPath,
                    Arguments = $"-y -ss 1 -i \"{videoPath}\" -frames:v 1 -vf scale=480:-2 \"{outPath}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using var p = Process.Start(psi);
                if (p == null) return null;
                p.WaitForExit(8000);
                return File.Exists(outPath) ? outPath : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Deletes the cached thumbnail for a specific video path (if any).</summary>
        public void DeleteThumbnail(string videoPath)
        {
            try
            {
                var outPath = Path.Combine(_cacheDir, Hash(videoPath) + ".jpg");
                if (File.Exists(outPath)) File.Delete(outPath);
            }
            catch { /* non-fatal */ }
        }

        /// <summary>
        /// Removes cached thumbnails that no longer belong to any known video. Thumbnails are
        /// keyed by a hash of the file path, so moving a video used to leave orphaned copies
        /// behind; this reclaims them.
        /// </summary>
        public int PruneOrphans(IEnumerable<string> validVideoPaths)
        {
            int removed = 0;
            try
            {
                var keep = new HashSet<string>(
                    validVideoPaths.Select(p => Hash(p) + ".jpg"),
                    StringComparer.OrdinalIgnoreCase);

                foreach (var file in Directory.GetFiles(_cacheDir, "*.jpg"))
                {
                    if (keep.Contains(Path.GetFileName(file))) continue;
                    try { File.Delete(file); removed++; } catch { /* skip locked file */ }
                }
            }
            catch { /* cache dir unreadable */ }
            return removed;
        }

        private static string Hash(string s)
        {
            var bytes = MD5.HashData(Encoding.UTF8.GetBytes(s));
            return Convert.ToHexString(bytes);
        }
    }
}
