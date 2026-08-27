using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ShotVault.Data;
using ShotVault.Models;
using ShotVault.Services;

namespace ShotVault.ViewModels
{
    public partial class MainViewModel : ObservableObject, IDisposable
    {
        private readonly Database _db;
        private readonly SteamGameResolver _steam;
        private readonly SourceDetectionService _detection;
        private readonly LibraryScanner _scanner;
        private readonly FolderWatcherService _watcher;
        private readonly ScreenshotSaveWatcherService _saveWatcher;
        private readonly ThumbnailService _thumbs;
        private readonly string _settingsPath;
        private readonly AppSettings _settings;
        private readonly MoveTrackingService _tracker;

        private readonly List<MediaCardViewModel> _all = new();

        public ObservableCollection<MediaCardViewModel> Items { get; } = new();
        public ObservableCollection<GameFilter> Games { get; } = new();
        public ObservableCollection<SourceToggle> Sources { get; } = new();

        [ObservableProperty] private string _searchText = "";
        [ObservableProperty] private GameFilter? _selectedGame;
        [ObservableProperty] private int _kindFilter;      // 0 = all, 1 = screenshots, 2 = clips
        [ObservableProperty] private bool _favoritesOnly;
        [ObservableProperty] private bool _hideEdited;
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private string _statusText = "Ready";
        [ObservableProperty] private MediaCardViewModel? _selectedItem;
        [ObservableProperty] private int _sortMode;   // 0 = game, 1 = date, 2 = type
        [ObservableProperty] private bool _captureOnPrintScreen;
        [ObservableProperty] private bool _isMaximized;

        public MainViewModel()
        {
            // Store everything next to the executable (portable), not in AppData.
            var dataDir = Path.Combine(AppContext.BaseDirectory, "Data");
            _settingsPath = Path.Combine(dataDir, "settings.json");
            _settings = AppSettings.Load(_settingsPath);
            _sortMode = _settings.SortMode;
            _isMaximized = _settings.IsMaximized;
            _db = new Database(Path.Combine(dataDir, "shotvault.db"));
            _thumbs = new ThumbnailService(Path.Combine(dataDir, "thumbs"));
            _steam = new SteamGameResolver(Path.Combine(dataDir, "steam_names.json"));
            _detection = new SourceDetectionService(_steam);
            _scanner = new LibraryScanner(_db, _steam);
            _watcher = new FolderWatcherService(_db, _scanner);
            _watcher.MediaAdded += OnMediaAdded;
            _watcher.MediaRemoved += OnMediaRemoved;
            _watcher.MediaRenamed += OnMediaRenamed;
            _saveWatcher = new ScreenshotSaveWatcherService(_db, _scanner, _settings.PrintScreenWindowSeconds);
            _saveWatcher.MediaAdded += OnMediaAdded;
            _captureOnPrintScreen = _settings.CaptureOnPrintScreen;

            // Follows files that move on disk. Detection is layered and event-driven so it stays
            // light in the background: NTFS File ID (primary) -> USN journal (optional) -> fingerprint.
            _tracker = new MoveTrackingService(
                Path.Combine(dataDir, "movetracking.db"),
                () => _db.GetSources().Select(s => s.FolderPath),
                _settings.UseUsnJournal);
            _tracker.Moved += (oldPath, newPath) =>
                Application.Current?.Dispatcher.Invoke(() => ApplyMove(oldPath, newPath));
            _tracker.Missing += path =>
                Application.Current?.Dispatcher.Invoke(() => MarkMissing(path));
        }

        public async Task InitializeAsync()
        {
            IsBusy = true;
            StatusText = "Detecting sources...";
            await Task.Run(MigrateSteamSources);
            await Task.Run(SyncDefaultSources);
            StatusText = "Scanning library...";
            int added = await Task.Run(ScanAll);
            LoadFromDb();
            _watcher.Start(GetEnabledSourceDefs());
            StatusText = $"{_all.Count} items \u00b7 {added} new";
            IsBusy = false;

            // Capture manual/LightShot screenshots saved to any folder after a PrintScreen press.
            _saveWatcher.Enabled = CaptureOnPrintScreen;
            _saveWatcher.Start();

            // Upgrade any leftover "App <id>" names via the Steam Store API in the background.
            _ = UpgradeSteamNamesAsync();
            // Analyze edit-provenance for rows imported before this feature existed.
            _ = UpgradeProvenanceAsync();

            // One-time (throttled) identity capture + follow any moves that happened while the app
            // was closed. Only files missing at their stored path are probed, so this stays cheap.
            _ = Task.Run(async () =>
            {
                await _tracker.EnsureIdentitiesAsync(_db.GetAllMedia());
                await _tracker.ReconcileAsync(_db.GetAllMedia());
            });
        }

        /// <summary>Scans metadata of not-yet-analyzed items to detect editing software.</summary>
        private async Task UpgradeProvenanceAsync()
        {
            var pending = _all.Where(c => c.Model.EditingSoftware == null).ToList();
            if (pending.Count == 0) return;

            var resolved = await Task.Run(() =>
            {
                var map = new Dictionary<long, string>();
                foreach (var card in pending)
                {
                    var sw = EditingSoftwareDetector.Detect(card.Model.FilePath) ?? "";
                    map[card.Model.Id] = sw;
                }
                return map;
            });

            foreach (var card in pending)
            {
                if (resolved.TryGetValue(card.Model.Id, out var sw))
                {
                    card.Model.EditingSoftware = sw;
                    card.NotifyEditedChanged();
                    _db.UpdateEditingSoftware(card.Model.Id, sw);
                }
            }
            if (HideEdited) ApplyFilter();
        }

        /// <summary>Re-resolves Steam titles still shown as "App &lt;id&gt;" using the online API.</summary>
        private async Task UpgradeSteamNamesAsync()
        {
            var pending = _all
                .Where(c => c.Model.Source == SourceKind.Steam
                            && !string.IsNullOrEmpty(c.Model.SteamAppId)
                            && (string.IsNullOrWhiteSpace(c.Model.GameName)
                                || c.Model.GameName!.StartsWith("App ", StringComparison.Ordinal)))
                .Select(c => c.Model.SteamAppId!)
                .Distinct()
                .ToList();
            if (pending.Count == 0) return;

            var resolved = await Task.Run(() =>
            {
                var map = new Dictionary<string, string>();
                foreach (var id in pending)
                {
                    var name = _steam.ResolveNameOnline(id);
                    if (name != null) map[id] = name;
                }
                return map;
            });
            if (resolved.Count == 0) return;

            foreach (var card in _all)
            {
                if (card.Model.SteamAppId != null
                    && resolved.TryGetValue(card.Model.SteamAppId, out var name)
                    && card.Model.GameName != name)
                {
                    card.Model.GameName = name;
                    card.NotifyGameNameChanged();
                    _db.UpdateGameName(card.Model.Id, name);
                }
            }
            RebuildGames();
            ApplyFilter();
            StatusText = $"{_all.Count} items \u00b7 names updated";
        }

        /// <summary>
        /// Ensures all detected default (platform) sources exist. Adds any that are missing by
        /// folder path without disturbing existing ones, so newly supported defaults (e.g. Ubisoft
        /// Connect, AMD ReLive) also appear for users who already have a library.
        /// </summary>
        private void SyncDefaultSources()
        {
            var existing = _db.GetSources()
                .Select(s => s.FolderPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var def in _detection.DetectDefaults())
            {
                if (existing.Add(def.FolderPath))
                    _db.UpsertSource(def);
            }
        }

        /// <summary>
        /// Older versions added one Steam source per game (…/760/remote/&lt;id&gt;/screenshots).
        /// Collapse those into a single per-account …/760/remote source. Existing media rows
        /// are kept (they are re-matched by path on the next scan).
        /// </summary>
        private void MigrateSteamSources()
        {
            var steamSources = _db.GetSources().Where(s => s.Kind == SourceKind.Steam).ToList();
            if (steamSources.Count == 0) return;

            var desired = _steam.GetScreenshotFolders()
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (desired.Count == 0) return;

            var current = steamSources.Select(s => s.FolderPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (current.SetEquals(desired)) return; // already consolidated

            bool enabled = steamSources.Any(s => s.Enabled);
            foreach (var s in steamSources) _db.DeleteSource(s.Id);
            foreach (var folder in desired)
            {
                _db.UpsertSource(new MediaSourceDefinition
                {
                    Kind = SourceKind.Steam,
                    DisplayName = "Steam Screenshots",
                    FolderPath = folder,
                    Recursive = true,
                    Enabled = enabled
                });
            }
        }

        private int ScanAll()
        {
            // Drop rows whose files were deleted from disk, remove stale Steam thumbnail
            // duplicates, then pick up new files.
            PruneMissing();
            PruneSteamThumbnails();
            int added = 0;
            foreach (var s in _db.GetSources().Where(x => x.Enabled))
                added += _scanner.ScanSource(s);
            return added;
        }

        /// <summary>Removes previously-imported Steam thumbnail duplicates (the low-res copies).</summary>
        private int PruneSteamThumbnails()
        {
            int removed = 0;
            foreach (var m in _db.GetAllMedia())
            {
                if (m.Source == SourceKind.Steam && LibraryScanner.IsSteamThumbnail(m.FilePath))
                {
                    _db.DeleteMedia(m.Id);
                    removed++;
                }
            }
            return removed;
        }

        /// <summary>
        /// Reconciles rows whose file is not at the stored path. We do NOT delete them: we first try
        /// to follow the move (File ID, then fingerprint) and update the path; otherwise the row is
        /// kept and shown as "missing" after load. Runs during an explicit (re)scan only.
        /// </summary>
        private int PruneMissing()
        {
            int relocated = 0;
            foreach (var m in _db.GetAllMedia())
            {
                try
                {
                    if (File.Exists(m.FilePath)) continue;
                    if (_tracker.TryResolveMoved(m.FilePath, out var np))
                    {
                        _db.UpdatePath(m.Id, np);
                        _tracker.Register(m.Id, np);
                        relocated++;
                    }
                    // else: leave the row; LoadFromDb will flag it as missing (never auto-deleted).
                }
                catch { /* skip inaccessible paths */ }
            }
            return relocated;
        }

        private void LoadFromDb()
        {
            _all.Clear();
            foreach (var m in _db.GetAllMedia())
            {
                try { m.IsMissing = !File.Exists(m.FilePath); } catch { m.IsMissing = true; }
                _all.Add(new MediaCardViewModel(m, _thumbs));
            }
            RebuildGames();
            RebuildSources();
            ApplyFilter();
        }

        private void RebuildGames()
        {
            var current = SelectedGame?.Name;
            Games.Clear();
            Games.Add(new GameFilter("All games", _all.Count) { IsAll = true });

            // Count media per category (GameName)...
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in _all)
                counts[c.GameName] = counts.TryGetValue(c.GameName, out var n) ? n + 1 : 1;

            // ...then merge in user-created categories so they show even with zero items yet.
            var customSet = new HashSet<string>(_settings.CustomCategories, StringComparer.OrdinalIgnoreCase);
            foreach (var custom in customSet)
                if (!counts.ContainsKey(custom)) counts[custom] = 0;

            foreach (var kv in counts.OrderByDescending(kv => kv.Value)
                                     .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                Games.Add(new GameFilter(kv.Key, kv.Value, customSet.Contains(kv.Key)));
            }
            SelectedGame = Games.FirstOrDefault(g => g.Name == current) ?? Games[0];
        }

        /// <summary>Category names offered as "move to" targets (all sidebar games except the "All" entry).</summary>
        public IReadOnlyList<string> CategoryNames =>
            Games.Where(g => !g.IsAll).Select(g => g.Name).ToList();

        /// <summary>
        /// Creates a user-defined category. It persists in settings so it stays in the sidebar
        /// even while empty, ready to receive screenshots moved into it.
        /// </summary>
        public void AddCategory(string? name)
        {
            var trimmed = name?.Trim();
            if (string.IsNullOrEmpty(trimmed)) return;

            if (!_settings.CustomCategories.Any(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.CustomCategories.Add(trimmed);
                AppSettings.Save(_settingsPath, _settings);
                RebuildGames();
            }
            SelectedGame = Games.FirstOrDefault(g => string.Equals(g.Name, trimmed, StringComparison.OrdinalIgnoreCase))
                           ?? SelectedGame;
            StatusText = $"Category \"{trimmed}\" ready";
        }

        /// <summary>
        /// Moves a screenshot/clip into another game/category by overriding its GameName.
        /// The override is stored in the database and survives rescans (the scanner skips files
        /// already indexed, so it never re-resolves the name from the source folder again).
        /// </summary>
        public void MoveToCategory(MediaCardViewModel? card, string? category)
        {
            if (card == null) return;
            var target = category?.Trim();
            if (string.IsNullOrEmpty(target)) return;
            if (string.Equals(card.GameName, target, StringComparison.Ordinal)) return;

            card.Model.GameName = target;
            _db.UpdateGameName(card.Model.Id, target);
            card.NotifyGameNameChanged();

            // Remember the target so the category does not vanish if it later becomes empty.
            if (!_settings.CustomCategories.Any(c => string.Equals(c, target, StringComparison.OrdinalIgnoreCase)))
            {
                _settings.CustomCategories.Add(target);
                AppSettings.Save(_settingsPath, _settings);
            }

            RebuildGames();
            ApplyFilter();
            StatusText = $"Moved to \"{target}\"";
        }

        /// <summary>
        /// Deletes a user-created category. Only categories created via "+" (or auto-added when
        /// moving a card into a new name) can be deleted - auto-detected game names cannot.
        /// Any screenshots/clips still filed under it are NEVER deleted: they fall back to
        /// "Unknown" (same as any item with no resolved game), same as items imported with no name.
        /// </summary>
        public void DeleteCategory(GameFilter? category)
        {
            if (category == null || category.IsAll || !category.IsCustom) return;
            var name = category.Name;

            var affected = _all.Where(c => string.Equals(c.GameName, name, StringComparison.Ordinal)).ToList();
            foreach (var card in affected)
            {
                card.Model.GameName = null;
                _db.UpdateGameName(card.Model.Id, null);
                card.NotifyGameNameChanged();
            }

            _settings.CustomCategories.RemoveAll(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            AppSettings.Save(_settingsPath, _settings);

            if (SelectedGame?.Name == name) SelectedGame = null; // RebuildGames falls back to "All games"
            RebuildGames();
            ApplyFilter();
            StatusText = affected.Count > 0
                ? $"Deleted \"{name}\" \u00b7 {affected.Count} moved to Unknown"
                : $"Deleted \"{name}\"";
        }

        private void RebuildSources()
        {
            Sources.Clear();
            foreach (var s in _db.GetSources())
                Sources.Add(new SourceToggle(s, OnSourceToggled, OnSourceRenamed));
        }

        private void ApplyFilter()
        {
            IEnumerable<MediaCardViewModel> q = _all;

            if (SelectedGame is { IsAll: false } sg)
                q = q.Where(c => c.GameName == sg.Name);
            if (KindFilter == 1) q = q.Where(c => !c.IsClip);
            else if (KindFilter == 2) q = q.Where(c => c.IsClip);
            if (FavoritesOnly) q = q.Where(c => c.IsFavorite);
            if (HideEdited) q = q.Where(c => !c.IsEdited);

            // Hide media whose only source is currently disabled (unchecked in the sidebar).
            var disabledFolders = Sources.Where(s => !s.Enabled).Select(s => s.FolderPath).ToList();
            if (disabledFolders.Count > 0)
            {
                var enabledFolders = Sources.Where(s => s.Enabled).Select(s => s.FolderPath).ToList();
                q = q.Where(c => !(disabledFolders.Any(f => IsUnder(c.FilePath, f))
                                   && !enabledFolders.Any(f => IsUnder(c.FilePath, f))));
            }

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var t = SearchText.Trim();
                q = q.Where(c =>
                    c.FileName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                    c.GameName.Contains(t, StringComparison.OrdinalIgnoreCase));
            }

            // Remember the current selection so filtering/refresh doesn't close the detail panel.
            var selectedId = SelectedItem?.Model.Id;

            // Ordering depends on the chosen sort mode.
            var ordered = SortMode switch
            {
                1 => q.OrderByDescending(c => c.CreatedAt),
                2 => q.OrderBy(c => c.IsClip).ThenByDescending(c => c.CreatedAt),
                _ => q.OrderBy(c => c.GameName, StringComparer.OrdinalIgnoreCase)
                      .ThenBy(c => c.IsClip)
                      .ThenByDescending(c => c.CreatedAt),
            };

            Items.Clear();
            foreach (var c in ordered)
                Items.Add(c);

            // Re-select the same item if it is still visible (keeps the side panel open).
            if (selectedId is long id)
            {
                var again = Items.FirstOrDefault(c => c.Model.Id == id);
                if (again != null) SelectedItem = again;
            }

            StatusText = $"{Items.Count} shown \u00b7 {_all.Count} total";
            _ = LoadThumbnailsAsync();
        }

        private async Task LoadThumbnailsAsync()
        {
            foreach (var c in Items.ToList())
                await c.LoadThumbnailAsync();
        }

        private List<MediaSourceDefinition> GetEnabledSourceDefs() =>
            _db.GetSources().Where(s => s.Enabled).ToList();

        // ---------- reactive filters ----------
        partial void OnSearchTextChanged(string value) => ApplyFilter();
        partial void OnSelectedGameChanged(GameFilter? value) => ApplyFilter();
        partial void OnKindFilterChanged(int value) => ApplyFilter();
        partial void OnFavoritesOnlyChanged(bool value) => ApplyFilter();
        partial void OnHideEditedChanged(bool value) => ApplyFilter();
        partial void OnSortModeChanged(int value)
        {
            _settings.SortMode = value;
            AppSettings.Save(_settingsPath, _settings);
            OnPropertyChanged(nameof(SortLabel));
            ApplyFilter();
        }

        partial void OnCaptureOnPrintScreenChanged(bool value)
        {
            _settings.CaptureOnPrintScreen = value;
            AppSettings.Save(_settingsPath, _settings);
            _saveWatcher.Enabled = value;
        }

        /// <summary>Persists whether the window is maximized so it reopens the same way next launch.</summary>
        partial void OnIsMaximizedChanged(bool value)
        {
            _settings.IsMaximized = value;
            AppSettings.Save(_settingsPath, _settings);
        }

        /// <summary>Short label for the toolbar sort button.</summary>
        public string SortLabel => "Sort: " + SortMode switch
        {
            1 => "Date",
            2 => "Type",
            _ => "Game",
        };

        [RelayCommand]
        private void SetSort(string? mode)
        {
            if (int.TryParse(mode, out var m)) SortMode = m;
        }

        // ---------- events ----------
        private void OnMediaAdded(MediaItem item)
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                // Two watchers (folder + PrintScreen) can report the same file; keep one card per path.
                if (_all.Any(c => string.Equals(c.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase)))
                    return;
                _all.Insert(0, new MediaCardViewModel(item, _thumbs));
                // Cache identity off the UI thread so future moves of this file can be followed.
                _ = Task.Run(() => _tracker.Register(item.Id, item.FilePath));
                RebuildGames();
                ApplyFilter();
                StatusText = $"Added {item.FileName}";
            });
        }

        // The watcher raises this on a background thread when a file disappears from a watched
        // folder. We NEVER hard-delete: first try to follow the move (preserving favorites, notes
        // and category); if it cannot be located, keep the row and flag it as missing.
        // Resolution runs here (background) so any fingerprint search never blocks the UI.
        private void OnMediaRemoved(string path)
        {
            if (_tracker.TryResolveMoved(path, out var newPath))
                Application.Current?.Dispatcher.Invoke(() => ApplyMove(path, newPath));
            else
                Application.Current?.Dispatcher.Invoke(() => MarkMissing(path));
        }

        // A rename/move inside a watched tree - the new path is already known, so just follow it.
        private void OnMediaRenamed(string oldPath, string newPath)
            => Application.Current?.Dispatcher.Invoke(() => ApplyMove(oldPath, newPath));

        /// <summary>Follows a tracked file to its new path, keeping the same DB row and all metadata.</summary>
        private void ApplyMove(string oldPath, string newPath)
        {
            var card = _all.FirstOrDefault(c =>
                string.Equals(c.FilePath, oldPath, StringComparison.OrdinalIgnoreCase));
            if (card == null) return;
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;

            card.Model.FilePath = newPath;
            card.Model.FileName = Path.GetFileName(newPath);
            card.Model.IsMissing = false;
            _db.UpdatePath(card.Model.Id, newPath);
            _ = Task.Run(() => _tracker.Register(card.Model.Id, newPath));
            card.NotifyPathChanged();
            card.NotifyMissingChanged();
            StatusText = $"Followed move: {card.FileName}";
        }

        /// <summary>Keeps a vanished file in the library but flags it as missing (no data loss).</summary>
        private void MarkMissing(string path)
        {
            var card = _all.FirstOrDefault(c =>
                string.Equals(c.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (card == null) return;
            card.Model.IsMissing = true;
            card.NotifyMissingChanged();
            StatusText = $"{card.FileName} is missing (moved out or deleted)";
        }

        /// <summary>User-driven relink: point a missing item at the file the user selected.</summary>
        public void RelinkFile(MediaCardViewModel? card, string? newPath)
        {
            if (card == null || string.IsNullOrEmpty(newPath) || !File.Exists(newPath)) return;
            card.Model.FilePath = newPath;
            card.Model.FileName = Path.GetFileName(newPath);
            card.Model.IsMissing = false;
            _db.UpdatePath(card.Model.Id, newPath);
            _ = Task.Run(() => _tracker.Register(card.Model.Id, newPath));
            card.NotifyPathChanged();
            card.NotifyMissingChanged();
            card.Thumbnail = null;
            _ = card.LoadThumbnailAsync();
            StatusText = "File relinked";
        }

        private void OnSourceToggled(SourceToggle st)
        {
            _db.SetSourceEnabled(st.Def.Id, st.Enabled);
            if (st.Enabled)
            {
                // May contain files that were never scanned while disabled -> rescan.
                _ = RefreshAsync();
            }
            else
            {
                // Non-destructive: just hide its media and stop watching the folder.
                _watcher.Start(GetEnabledSourceDefs());
                ApplyFilter();
            }
        }

        private void OnSourceRenamed(SourceToggle st)
        {
            _db.UpdateSourceName(st.Def.Id, st.Def.DisplayName);
            RebuildSources();
        }

        [RelayCommand]
        private void DeleteSource(SourceToggle? st)
        {
            if (st == null || st.IsProtected) return;
            _db.DeleteSource(st.Def.Id);
            Sources.Remove(st);

            // Drop media that belonged only to this source (kept if still under another one).
            var remaining = Sources.Select(s => s.FolderPath).ToList();
            var toRemove = _all
                .Where(c => IsUnder(c.FilePath, st.FolderPath)
                            && !remaining.Any(f => IsUnder(c.FilePath, f)))
                .ToList();
            foreach (var c in toRemove)
            {
                _db.DeleteMedia(c.Model.Id);
                if (c.IsClip) _thumbs.DeleteThumbnail(c.FilePath);
                _all.Remove(c);
            }

            _watcher.Start(GetEnabledSourceDefs());
            RebuildGames();
            ApplyFilter();
            StatusText = $"Source removed \u00b7 {toRemove.Count} items dropped";
        }

        /// <summary>True if <paramref name="path"/> lives inside <paramref name="folder"/>.</summary>
        private static bool IsUnder(string path, string folder)
        {
            if (string.IsNullOrEmpty(folder)) return false;
            var f = folder.TrimEnd('\\', '/');
            return path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(f + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, f, StringComparison.OrdinalIgnoreCase);
        }

        // ---------- commands ----------
        [RelayCommand]
        private async Task RefreshAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            StatusText = "Rescanning...";
            int added = await Task.Run(ScanAll);
            LoadFromDb();
            _watcher.Start(GetEnabledSourceDefs());
            StatusText = $"{_all.Count} items \u00b7 {added} new";
            IsBusy = false;
        }

        [RelayCommand]
        private void ToggleFavorite(MediaCardViewModel? card)
        {
            if (card == null) return;
            card.IsFavorite = !card.IsFavorite;
            card.Model.IsFavorite = card.IsFavorite;
            _db.SetFavorite(card.Model.Id, card.IsFavorite);
            if (FavoritesOnly) ApplyFilter();
        }

        [RelayCommand]
        private void OpenFile(MediaCardViewModel? card)
        {
            if (card == null) return;
            TryStart(new ProcessStartInfo(card.FilePath) { UseShellExecute = true });
        }

        [RelayCommand]
        private void OpenInExplorer(MediaCardViewModel? card)
        {
            if (card == null) return;
            var path = card.FilePath;
            if (File.Exists(path))
            {
                // explorer.exe needs backslashes and the path glued directly to
                // "/select," (no space). UseShellExecute=true avoids .NET arg escaping
                // that otherwise makes explorer fall back to opening C:.
                var full = Path.GetFullPath(path);
                TryStart(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + full + "\"",
                    UseShellExecute = true
                });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    TryStart(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
                else
                    StatusText = "File and folder no longer exist";
            }
        }

        [RelayCommand]
        private void CopyPath(MediaCardViewModel? card)
        {
            if (card == null) return;
            try { Clipboard.SetText(card.FilePath); StatusText = "Path copied"; }
            catch { /* clipboard busy */ }
        }

        [RelayCommand]
        private void RemoveFromLibrary(MediaCardViewModel? card)
        {
            if (card == null) return;
            _db.DeleteMedia(card.Model.Id);
            _all.Remove(card);
            Items.Remove(card);
            if (SelectedItem == card) SelectedItem = null;
            RebuildGames();
            StatusText = "Removed from library (file kept on disk)";
        }

        [RelayCommand]
        private void SaveNotes(MediaCardViewModel? card)
        {
            if (card == null) return;
            card.Model.Notes = card.Notes;
            _db.UpdateNotes(card.Model.Id, card.Notes);
            StatusText = "Note saved";
        }

        // ---------- quick share ----------
        [RelayCommand]
        private void ShareCopy(MediaCardViewModel? card)
        {
            if (card == null) return;
            StatusText = ShareService.CopyToClipboard(card.Model)
                ? "Copied to clipboard \u00b7 paste anywhere (Ctrl+V)"
                : "Could not copy this file";
        }

        [RelayCommand]
        private void ShareTelegram(MediaCardViewModel? card)
        {
            if (card == null) return;
            ShareService.CopyToClipboard(card.Model);
            ShareService.OpenExternal("tg://");
            StatusText = "Copied \u00b7 paste into Telegram (Ctrl+V)";
        }

        [RelayCommand]
        private void ShareDiscord(MediaCardViewModel? card)
        {
            if (card == null) return;
            ShareService.CopyToClipboard(card.Model);
            ShareService.OpenExternal("discord://");
            StatusText = "Copied \u00b7 paste into Discord (Ctrl+V)";
        }

        public async Task AddCustomFolder(string path, string? name = null)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
            var display = string.IsNullOrWhiteSpace(name)
                ? Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : name.Trim();
            if (string.IsNullOrEmpty(display)) display = path;
            _db.UpsertSource(new MediaSourceDefinition
            {
                Kind = SourceKind.Custom,
                DisplayName = display,
                FolderPath = path,
                Recursive = true,
                Enabled = true
            });
            await RefreshAsync();
        }

        /// <summary>Renames a source (called by the rename dialog).</summary>
        public void RenameSource(SourceToggle st, string newName)
        {
            if (st == null || st.IsProtected || string.IsNullOrWhiteSpace(newName)) return;
            st.Name = newName.Trim(); // triggers persist + sidebar refresh via OnSourceRenamed
        }

        private static void TryStart(ProcessStartInfo psi)
        {
            try { Process.Start(psi); }
            catch { /* ignore */ }
        }

        public void Dispose()
        {
            _watcher.Dispose();
            _saveWatcher.Dispose();
            _tracker.Dispose();
        }
    }
}
