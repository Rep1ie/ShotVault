using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ShotVault.Services
{
    /// <summary>
    /// Resolves Steam appIDs (found in screenshot paths) into readable game names.
    /// Lookup order: memory cache -> persisted cache -> local appmanifest -> Steam Store API.
    /// Resolved names are cached to disk so uninstalled games are named too.
    /// </summary>
    public class SteamGameResolver
    {
        private static readonly Regex AppIdInPath =
            new(@"[\\/]760[\\/]remote[\\/](\d+)[\\/]", RegexOptions.Compiled);
        private static readonly Regex NameInManifest =
            new("\"name\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);
        private static readonly Regex PathInLibraryFolders =
            new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.Compiled);

        private static readonly HttpClient Http = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            // Bigger timeout because the full app-list download is a few MB.
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            // A real User-Agent avoids some Steam edge-cases; the age-gate cookies let appdetails
            // answer for mature/violent titles (Witcher 3, R6 Siege, DMC 5, ...) instead of
            // returning success:false.
            http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ShotVault/1.0");
            http.DefaultRequestHeaders.TryAddWithoutValidation("Cookie",
                "birthtime=0; mature_content=1; wants_mature_content=1");
            return http;
        }

        private readonly Dictionary<string, string> _nameCache = new();
        private readonly Dictionary<string, string> _persisted;
        private readonly string? _cachePath;
        private readonly object _saveLock = new();

        private List<string>? _libraryPaths;
        private string? _steamPath;

        // Full Steam catalog (appId -> name). Downloaded once and cached to disk. Unlike the
        // per-app store API, it has no age gate and covers uninstalled and most delisted apps.
        private Dictionary<string, string>? _appList;
        private readonly string? _appListPath;

        public SteamGameResolver(string? cachePath = null)
        {
            _cachePath = cachePath;
            _persisted = LoadCache();
            _appListPath = cachePath == null
                ? null
                : Path.Combine(Path.GetDirectoryName(cachePath)!, "steam_applist.json");
        }

        /// <summary>Extracts the numeric Steam appID embedded in a screenshot path, if any.</summary>
        public string? ExtractAppId(string path)
        {
            var m = AppIdInPath.Match(path);
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>Offline resolution only: memory cache, persisted cache, then local appmanifest.</summary>
        public string? ResolveName(string appId)
        {
            if (_nameCache.TryGetValue(appId, out var cached)) return cached;
            if (_persisted.TryGetValue(appId, out var p)) { _nameCache[appId] = p; return p; }

            var local = LookupName(appId);
            if (local != null) { Cache(appId, local); return local; }
            return null;
        }

        /// <summary>
        /// Full resolution incl. the Steam Store API. Call from a background thread only
        /// (performs a blocking HTTP request). Result is cached to disk.
        /// </summary>
        public string? ResolveNameOnline(string appId)
        {
            var offline = ResolveName(appId);
            if (offline != null) return offline;

            // Prefer the full catalog: one download resolves every appId (incl. mature and most
            // delisted titles) with no age gate and no per-app rate limiting.
            var fromList = LookupInAppList(appId);
            if (fromList != null) { Cache(appId, fromList); return fromList; }

            var online = FetchFromStore(appId);
            if (online != null) { Cache(appId, online); return online; }
            return null;
        }

        // ---------- full app-list catalog ----------

        /// <summary>Resolves an appId from the cached Steam catalog, downloading it once if needed.</summary>
        private string? LookupInAppList(string appId)
        {
            var list = GetAppList();
            if (list != null && list.TryGetValue(appId, out var name)
                && !string.IsNullOrWhiteSpace(name))
                return name;
            return null;
        }

        private Dictionary<string, string>? GetAppList()
        {
            if (_appList != null) return _appList;

            // Reuse a recent disk copy if present (refresh monthly so new releases appear).
            try
            {
                if (_appListPath != null && File.Exists(_appListPath)
                    && (DateTime.UtcNow - File.GetLastWriteTimeUtc(_appListPath)).TotalDays < 30)
                {
                    var cached = JsonSerializer.Deserialize<Dictionary<string, string>>(
                        File.ReadAllText(_appListPath));
                    if (cached is { Count: > 0 }) { _appList = cached; return _appList; }
                }
            }
            catch { /* ignore corrupt/locked cache and fall through to download */ }

            var downloaded = DownloadAppList();
            if (downloaded is { Count: > 0 })
            {
                _appList = downloaded;
                SaveAppList(downloaded);
            }
            return _appList;
        }

        private Dictionary<string, string>? DownloadAppList()
        {
            try
            {
                const string url = "https://api.steampowered.com/ISteamApps/GetAppList/v2/";
                var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("applist", out var applist)
                    || !applist.TryGetProperty("apps", out var apps)
                    || apps.ValueKind != JsonValueKind.Array)
                    return null;

                var map = new Dictionary<string, string>();
                foreach (var app in apps.EnumerateArray())
                {
                    if (!app.TryGetProperty("appid", out var idEl)
                        || !app.TryGetProperty("name", out var nameEl)) continue;
                    var name = nameEl.GetString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    map[idEl.GetInt64().ToString()] = name;
                }
                return map;
            }
            catch { return null; }
        }

        private void SaveAppList(Dictionary<string, string> list)
        {
            try
            {
                if (_appListPath == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_appListPath)!);
                File.WriteAllText(_appListPath, JsonSerializer.Serialize(list));
            }
            catch { /* non-fatal */ }
        }

        /// <summary>
        /// Returns each &lt;steam&gt;/userdata/&lt;user&gt;/760/remote root found locally (one per Steam
        /// account). This single folder holds every game's screenshots, so scanning it
        /// recursively covers all games with just one source entry instead of one per game.
        /// </summary>
        public IEnumerable<string> GetScreenshotFolders()
        {
            var steam = GetSteamPath();
            if (steam == null) yield break;
            var userdata = Path.Combine(steam, "userdata");
            if (!Directory.Exists(userdata)) yield break;

            string[] users;
            try { users = Directory.GetDirectories(userdata); } catch { yield break; }
            foreach (var user in users)
            {
                var remote = Path.Combine(user, "760", "remote");
                if (Directory.Exists(remote)) yield return remote;
            }
        }

        // ---------- name lookup backends ----------

        private string? FetchFromStore(string appId)
        {
            try
            {
                var url = "https://store.steampowered.com/api/appdetails?appids="
                          + appId + "&filters=basic&l=english&cc=us";
                var json = Http.GetStringAsync(url).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty(appId, out var app)
                    && app.TryGetProperty("success", out var ok) && ok.GetBoolean()
                    && app.TryGetProperty("data", out var data)
                    && data.TryGetProperty("name", out var name))
                {
                    var value = name.GetString();
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
            catch { /* offline / rate-limited / unknown app */ }
            return null;
        }

        private string? LookupName(string appId)
        {
            try
            {
                foreach (var lib in GetLibraryPaths())
                {
                    var manifest = Path.Combine(lib, "steamapps", "appmanifest_" + appId + ".acf");
                    if (!File.Exists(manifest)) continue;
                    var text = File.ReadAllText(manifest);
                    var m = NameInManifest.Match(text);
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { /* ignore and fall through */ }
            return null;
        }

        // ---------- cache ----------

        private void Cache(string appId, string name)
        {
            _nameCache[appId] = name;
            lock (_saveLock)
            {
                _persisted[appId] = name;
                SaveCache();
            }
        }

        private Dictionary<string, string> LoadCache()
        {
            try
            {
                if (_cachePath != null && File.Exists(_cachePath))
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_cachePath));
                    if (dict != null) return dict;
                }
            }
            catch { /* ignore corrupt cache */ }
            return new Dictionary<string, string>();
        }

        private void SaveCache()
        {
            try
            {
                if (_cachePath == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
                File.WriteAllText(_cachePath, JsonSerializer.Serialize(_persisted));
            }
            catch { /* non-fatal */ }
        }

        // ---------- steam paths ----------

        private List<string> GetLibraryPaths()
        {
            if (_libraryPaths != null) return _libraryPaths;
            var paths = new List<string>();
            var steam = GetSteamPath();
            if (steam != null)
            {
                paths.Add(steam);
                try
                {
                    var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                    if (File.Exists(vdf))
                    {
                        foreach (Match m in PathInLibraryFolders.Matches(File.ReadAllText(vdf)))
                        {
                            var p = m.Groups[1].Value.Replace("\\\\", "\\");
                            if (Directory.Exists(p)) paths.Add(p);
                        }
                    }
                }
                catch { /* ignore */ }
            }
            _libraryPaths = paths;
            return paths;
        }

        private string? GetSteamPath()
        {
            if (_steamPath != null) return _steamPath;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                var p = key?.GetValue("SteamPath") as string;
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) { _steamPath = p; return p; }
            }
            catch { /* ignore */ }

            foreach (var candidate in new[]
            {
                @"C:\Program Files (x86)\Steam",
                @"C:\Program Files\Steam"
            })
            {
                if (Directory.Exists(candidate)) { _steamPath = candidate; return candidate; }
            }
            return null;
        }
    }
}
