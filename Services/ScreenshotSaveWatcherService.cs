using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Interop;
using ShotVault.Data;
using ShotVault.Models;

namespace ShotVault.Services
{
    /// <summary>
    /// Captures manual / third-party (e.g. LightShot) screenshots that are SAVED to a file,
    /// without requiring a fixed watch folder.
    ///
    /// How it works:
    ///   1. The PrintScreen key is observed via the Raw Input API (WM_INPUT + RIDEV_INPUTSINK).
    ///      This is NOT a keyboard hook: we do not intercept or read the general keystream, so
    ///      LightShot still receives PrintScreen normally, and antivirus heuristics treat it far
    ///      more benignly than SetWindowsHookEx (the classic key-logger signature).
    ///   2. Pressing PrintScreen "arms" a short time window (the capture window).
    ///   3. While armed, the FIRST brand-new image file that appears anywhere on the fixed drives
    ///      is treated as "PrintScreen -> Save to a folder", imported, and the window is closed
    ///      immediately so nothing else saved in the same window is picked up by mistake.
    ///
    /// Clipboard-only captures are ignored on purpose: a plain PrintScreen (or LightShot
    /// "Copy to clipboard") writes to the clipboard and creates NO file, so nothing is imported.
    /// Only when the user actually SAVES the shot to some folder does a file appear.
    /// </summary>
    public sealed class ScreenshotSaveWatcherService : IDisposable
    {
        private readonly Database _db;
        private readonly LibraryScanner _scanner;
        private readonly TimeSpan _window;
        private readonly List<string> _roots;

        private readonly List<FileSystemWatcher> _watchers = new();
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new();

        private DateTime _armedUntilUtc = DateTime.MinValue;
        private bool _started;

        // A message-only window that receives WM_INPUT for the keyboard.
        private HwndSource? _messageWindow;

        /// <summary>Live on/off switch. When false, PrintScreen presses are ignored.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Raised (on a background thread) when a saved screenshot has been indexed.</summary>
        public event Action<MediaItem>? MediaAdded;

        /// <param name="windowSeconds">How long after a PrintScreen press a saved file still counts.</param>
        /// <param name="roots">Folders to watch. When null/empty, every ready fixed drive is watched
        /// so the shot is caught no matter which folder the user saves it to.</param>
        public ScreenshotSaveWatcherService(Database db, LibraryScanner scanner,
            int windowSeconds = 90, IEnumerable<string>? roots = null)
        {
            _db = db;
            _scanner = scanner;
            _window = TimeSpan.FromSeconds(Math.Clamp(windowSeconds, 5, 600));
            _roots = new List<string>(roots ?? GetFixedDriveRoots());
        }

        /// <summary>Must be called on the UI thread (it creates a window that needs a message loop).</summary>
        public void Start()
        {
            if (_started) return;
            _started = true;
            StartWatchers();
            RegisterRawInput();
        }

        // ---------- file watching ----------

        private void StartWatchers()
        {
            foreach (var root in _roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    var w = new FileSystemWatcher(root)
                    {
                        IncludeSubdirectories = true,
                        // A bigger buffer lowers the odds of missing the one event we care about.
                        InternalBufferSize = 64 * 1024,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    w.Created += (_, e) => OnCandidate(e.FullPath);
                    w.Renamed += (_, e) => OnCandidate(e.FullPath); // some tools write temp then rename
                    w.Error += (_, _) => { /* buffer overflow / access denied: ignore */ };
                    _watchers.Add(w);
                }
                catch { /* cannot watch this root (permissions, removed drive, ...) */ }
            }
        }

        private void OnCandidate(string path)
        {
            // Screenshots are images; ignore videos and everything else. Done first so a non-image
            // file created during the window does not "use up" the one-shot capture.
            if (!MediaClassifier.IsImage(path)) return;

            lock (_gate)
            {
                if (DateTime.UtcNow > _armedUntilUtc) return; // not armed / window already closed
                if (!_seen.Add(path)) return;                 // watchers can double-fire
                // One shot per PrintScreen: close the window right away so any further files
                // saved within the same 90s are NOT captured.
                _armedUntilUtc = DateTime.MinValue;
            }

            _ = Task.Run(async () =>
            {
                await WaitForFileReady(path);
                if (!File.Exists(path) || _db.MediaExists(path)) return;

                var src = new MediaSourceDefinition
                {
                    Kind = SourceKind.Lightshot,
                    DisplayName = "Saved screenshots",
                    FolderPath = Path.GetDirectoryName(path) ?? "",
                    Recursive = false,
                    Enabled = true
                };

                var item = _scanner.BuildItem(path, src);
                // These shots carry no game context, so group them under a clear label.
                item.GameName = "Saved screenshots";
                item.Id = _db.InsertMedia(item);
                MediaAdded?.Invoke(item);
            });
        }

        private static async Task WaitForFileReady(string path)
        {
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    return;
                }
                catch
                {
                    await Task.Delay(500);
                }
            }
        }

        private static IEnumerable<string> GetFixedDriveRoots()
        {
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch { yield break; }
            foreach (var d in drives)
            {
                bool ok;
                try { ok = d.DriveType == DriveType.Fixed && d.IsReady; }
                catch { ok = false; }
                if (ok) yield return d.RootDirectory.FullName;
            }
        }

        // ---------- PrintScreen detection via Raw Input (no keyboard hook) ----------

        private void RegisterRawInput()
        {
            try
            {
                // A message-only window (HWND_MESSAGE) receives WM_INPUT without showing any UI
                // and keeps working even when the main window is minimized or hidden.
                var parameters = new HwndSourceParameters("ShotVaultRawInput")
                {
                    ParentWindow = HwndMessage,
                    WindowStyle = 0
                };
                _messageWindow = new HwndSource(parameters);
                _messageWindow.AddHook(WndProc);

                var device = new RAWINPUTDEVICE
                {
                    usUsagePage = 0x01, // generic desktop controls
                    usUsage = 0x06,     // keyboard
                    dwFlags = RIDEV_INPUTSINK, // receive input even when not focused; do NOT consume it
                    hwndTarget = _messageWindow.Handle
                };
                RegisterRawInputDevices(new[] { device }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
            }
            catch { _messageWindow = null; /* detection unavailable; folder watching still runs */ }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_INPUT)
            {
                try
                {
                    uint size = 0;
                    uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
                    GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
                    if (size > 0)
                    {
                        IntPtr buffer = Marshal.AllocHGlobal((int)size);
                        try
                        {
                            if (GetRawInputData(lParam, RID_INPUT, buffer, ref size, headerSize) == size)
                            {
                                var raw = Marshal.PtrToStructure<RAWINPUTKEYBOARD>(buffer);
                                if (raw.header.dwType == RIM_TYPEKEYBOARD
                                    && raw.keyboard.VKey == VK_SNAPSHOT)
                                {
                                    Arm();
                                }
                            }
                        }
                        finally { Marshal.FreeHGlobal(buffer); }
                    }
                }
                catch { /* ignore malformed input packets */ }
            }
            return IntPtr.Zero;
        }

        private void Arm()
        {
            if (!Enabled) return;
            lock (_gate)
            {
                _armedUntilUtc = DateTime.UtcNow + _window;
                // Forget old paths so a later save with a reused name is still captured, but keep
                // the set from growing without bound between presses.
                if (_seen.Count > 512) _seen.Clear();
            }
        }

        public void Dispose()
        {
            foreach (var w in _watchers)
            {
                try { w.Dispose(); } catch { /* ignore */ }
            }
            _watchers.Clear();

            if (_messageWindow != null)
            {
                try
                {
                    // Unregister the raw input device, then tear down the message window.
                    var remove = new RAWINPUTDEVICE
                    {
                        usUsagePage = 0x01,
                        usUsage = 0x06,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    };
                    RegisterRawInputDevices(new[] { remove }, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
                }
                catch { /* ignore */ }
                try { _messageWindow.RemoveHook(WndProc); } catch { /* ignore */ }
                try { _messageWindow.Dispose(); } catch { /* ignore */ }
                _messageWindow = null;
            }
        }

        // ---------- Win32 interop ----------

        private static readonly IntPtr HwndMessage = new(-3); // HWND_MESSAGE

        private const int WM_INPUT = 0x00FF;
        private const uint RID_INPUT = 0x10000003;
        private const uint RIM_TYPEKEYBOARD = 1;
        private const uint RIDEV_INPUTSINK = 0x00000100;
        private const uint RIDEV_REMOVE = 0x00000001;
        private const ushort VK_SNAPSHOT = 0x2C; // PrintScreen

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWKEYBOARD
        {
            public ushort MakeCode;
            public ushort Flags;
            public ushort Reserved;
            public ushort VKey;
            public uint Message;
            public uint ExtraInformation;
        }

        // We only ever read keyboard packets, so this fixed layout (header + keyboard) is enough.
        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTKEYBOARD
        {
            public RAWINPUTHEADER header;
            public RAWKEYBOARD keyboard;
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterRawInputDevices(
            RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputData(
            IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);
    }
}
