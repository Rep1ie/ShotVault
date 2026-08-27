using System;
using System.IO;
using System.Text;

namespace ShotVault.Services
{
    /// <summary>
    /// Best-effort detection of whether a screenshot/clip passed through an image or
    /// video editor. Works by scanning the embedded metadata that editors leave behind:
    ///   - EXIF "Software" tag (JPEG/TIFF)
    ///   - XMP packets: xmp:CreatorTool and the xmpMM:History software agents
    ///   - Photoshop "8BIM" image-resource blocks (JPEG APP13)
    ///   - MP4/MOV: the Adobe XMP "uuid" box and the QuickTime "\u00a9too" encoder atom
    /// We read only the head and tail of the file (metadata almost always lives there),
    /// decode it as Latin-1 so ASCII vendor strings survive the binary noise, and look
    /// for known vendor signatures.
    /// </summary>
    public static class EditingSoftwareDetector
    {
        // Most specific first. Matched case-insensitively as ASCII substrings.
        private static readonly (string needle, string label)[] Signatures =
        {
            ("Adobe After Effects", "After Effects"),
            ("Adobe Premiere Pro",  "Premiere Pro"),
            ("Adobe Premiere",      "Premiere Pro"),
            ("Adobe Media Encoder", "Media Encoder"),
            ("Adobe Photoshop",     "Photoshop"),
            ("Adobe Illustrator",   "Illustrator"),
            ("Adobe Lightroom",     "Lightroom"),
            ("Adobe InDesign",      "InDesign"),
            ("DaVinci Resolve",     "DaVinci Resolve"),
            ("VEGAS Pro",           "VEGAS Pro"),
            ("Vegas Pro",           "VEGAS Pro"),
            ("Sony Vegas",          "VEGAS Pro"),
            ("Final Cut",           "Final Cut Pro"),
            ("Shotcut",             "Shotcut"),
            ("Camtasia",            "Camtasia"),
            ("HitFilm",             "HitFilm"),
            ("GIMP",                "GIMP"),
            ("Paint.NET",           "Paint.NET"),
            ("Affinity Photo",      "Affinity Photo"),
            ("Affinity Designer",   "Affinity Designer"),
        };

        private const int HeadBytes = 512 * 1024;
        private const int TailBytes = 512 * 1024;

        /// <summary>Returns the detected editor label, or null if none was found.</summary>
        public static string? Detect(string path)
        {
            try
            {
                var bytes = ReadHeadAndTail(path);
                if (bytes.Length == 0) return null;

                // Latin-1 maps every byte 1:1 to a char, so ASCII signatures always match.
                var text = Encoding.Latin1.GetString(bytes);
                foreach (var (needle, label) in Signatures)
                    if (text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        return label;
            }
            catch { /* file locked / unreadable */ }
            return null;
        }

        private static byte[] ReadHeadAndTail(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long len = fs.Length;

            if (len <= HeadBytes + TailBytes)
            {
                var all = new byte[len];
                ReadFull(fs, all, 0, (int)len);
                return all;
            }

            var buffer = new byte[HeadBytes + TailBytes];
            ReadFull(fs, buffer, 0, HeadBytes);
            fs.Seek(-TailBytes, SeekOrigin.End);
            ReadFull(fs, buffer, HeadBytes, TailBytes);
            return buffer;
        }

        private static void ReadFull(Stream s, byte[] buf, int offset, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = s.Read(buf, offset + read, count - read);
                if (n <= 0) break;
                read += n;
            }
        }
    }
}
