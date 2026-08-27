using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ShotVault.Models;
using ShotVault.Services;

namespace ShotVault.ViewModels
{
    /// <summary>Presentation wrapper around a MediaItem, with lazy thumbnail loading.</summary>
    public partial class MediaCardViewModel : ObservableObject
    {
        private readonly ThumbnailService _thumbs;

        public MediaItem Model { get; }

        [ObservableProperty]
        private ImageSource? _thumbnail;

        [ObservableProperty]
        private bool _isFavorite;

        [ObservableProperty]
        private string? _notes;

        public MediaCardViewModel(MediaItem model, ThumbnailService thumbs)
        {
            Model = model;
            _thumbs = thumbs;
            _isFavorite = model.IsFavorite;
            _notes = model.Notes;
        }

        public string FileName => Model.FileName;
        public string GameName => Model.DisplayGame;

        /// <summary>Raises change notification for GameName after the model is re-resolved.</summary>
        public void NotifyGameNameChanged() => OnPropertyChanged(nameof(GameName));

        /// <summary>True when the underlying file is not present at FilePath (moved out / deleted).</summary>
        public bool IsMissing => Model.IsMissing;
        public void NotifyMissingChanged() => OnPropertyChanged(nameof(IsMissing));

        /// <summary>Raises change notification after the file was relocated to a new path.</summary>
        public void NotifyPathChanged()
        {
            OnPropertyChanged(nameof(FilePath));
            OnPropertyChanged(nameof(FileName));
        }

        public bool IsEdited => Model.IsEdited;
        public string EditedText => Model.EditingSoftware ?? "";

        /// <summary>Raises change notification for edit-provenance after background analysis.</summary>
        public void NotifyEditedChanged()
        {
            OnPropertyChanged(nameof(IsEdited));
            OnPropertyChanged(nameof(EditedText));
        }
        public bool IsClip => Model.IsClip;
        public string FilePath => Model.FilePath;
        public DateTime CreatedAt => Model.CreatedAt;
        public string CreatedAtText => Model.CreatedAt.ToString("g");
        public string SizeText => FormatSize(Model.FileSize);
        public string KindText => Model.IsClip ? "CLIP" : "SHOT";
        public string SourceText => Model.Source.ToString();

        public async Task LoadThumbnailAsync()
        {
            if (Thumbnail != null) return;
            try
            {
                // Everything heavy (ffmpeg for clips + image decode) runs on a background
                // thread so the UI never blocks - this is what caused the freeze on file moves.
                var bitmap = await Task.Run<BitmapImage?>(() =>
                {
                    string? imagePath = Model.IsClip
                        ? _thumbs.GetVideoThumbnail(Model.FilePath)
                        : Model.FilePath;

                    if (imagePath == null || !File.Exists(imagePath)) return null;
                    return LoadBitmap(imagePath);
                });

                if (bitmap != null) Thumbnail = bitmap;
            }
            catch { /* leave placeholder */ }
        }

        private static BitmapImage LoadBitmap(string path)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = 360;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }

        private static string FormatSize(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            double value = bytes;
            int i = 0;
            while (value >= 1024 && i < units.Length - 1)
            {
                value /= 1024;
                i++;
            }
            return $"{value:0.#} {units[i]}";
        }
    }
}
