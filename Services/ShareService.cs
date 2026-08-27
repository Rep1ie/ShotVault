using System;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>Quick-share helpers: clipboard, external apps, and anonymous cloud upload.</summary>
    public static class ShareService
    {
        /// <summary>
        /// Puts the media on the clipboard as both a file drop (works for Telegram/Discord/Explorer)
        /// and, for screenshots, as an image (works for chat inputs that accept pasted images).
        /// </summary>
        public static bool CopyToClipboard(MediaItem item)
        {
            try
            {
                if (!File.Exists(item.FilePath)) return false;

                var data = new DataObject();
                var files = new StringCollection { item.FilePath };
                data.SetFileDropList(files);

                if (!item.IsClip)
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(item.FilePath);
                    bmp.EndInit();
                    bmp.Freeze();
                    data.SetImage(bmp);
                }

                Clipboard.SetDataObject(data, true);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Launches an external target (app protocol like tg:// or a web URL).</summary>
        public static void OpenExternal(string target)
        {
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
            catch { /* app/protocol not installed */ }
        }
    }
}
