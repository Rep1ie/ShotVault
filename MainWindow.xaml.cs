using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ShotVault.ViewModels;

namespace ShotVault
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _vm = new();

        public MainWindow()
        {
            InitializeComponent();
            DataContext = _vm;
            Loaded += async (_, _) => await _vm.InitializeAsync();
            Closed += (_, _) => _vm.Dispose();

            // Restore the window mode saved during the previous session.
            WindowState = _vm.IsMaximized ? WindowState.Maximized : WindowState.Normal;
            UpdateMaximizeButton();
            StateChanged += (_, _) =>
            {
                // Minimized is temporary taskbar state, so do not overwrite the saved
                // maximized/normal preference while the window is minimized.
                if (WindowState != WindowState.Minimized)
                    _vm.IsMaximized = WindowState == WindowState.Maximized;

                UpdateMaximizeButton();
            };

            // Borderless (WindowStyle="None" + WindowChrome) windows overflow the screen
            // by the invisible resize frame when maximized, pushing edge content off-screen.
            // Instead of compensating with padding (fragile, DPI/theme dependent), constrain
            // the maximized bounds to the monitor work area via WM_GETMINMAXINFO.
            SourceInitialized += (_, _) =>
            {
                var handle = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(handle)?.AddHook(WindowProc);
            };
        }

        private void UpdateMaximizeButton()
        {
            if (MaximizeRestoreButton == null) return;

            bool isMaximized = WindowState == WindowState.Maximized;
            MaximizeRestoreButton.Content = isMaximized ? "\u25A3" : "\u25A1";
            MaximizeRestoreButton.ToolTip = isMaximized ? "Restore" : "Maximize";
        }

        private static IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            if (msg == WM_GETMINMAXINFO)
            {
                WmGetMinMaxInfo(hwnd, lParam);
            }
            return IntPtr.Zero;
        }

        /// <summary>
        /// Fits the maximized window exactly into the work area of the monitor it is on
        /// (respects the taskbar and multiple monitors, works per-monitor DPI aware).
        /// </summary>
        private static void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return;

            var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

            var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            RECT work = monitorInfo.rcWork;
            RECT area = monitorInfo.rcMonitor;

            mmi.ptMaxPosition.X = work.Left - area.Left;
            mmi.ptMaxPosition.Y = work.Top - area.Top;
            mmi.ptMaxSize.X = work.Right - work.Left;
            mmi.ptMaxSize.Y = work.Bottom - work.Top;

            Marshal.StructureToPtr(mmi, lParam, true);
        }

        #region Win32 interop (WM_GETMINMAXINFO)

        private const int MONITOR_DEFAULTTONEAREST = 0x00000002;

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        // DllImport is intentional here (SYSLIB1054 is suppressed below on purpose):
        // - GetMonitorInfo takes a `ref struct` parameter. LibraryImport's source generator
        //   marshals ref parameters through pointers, which requires <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
        //   in the .csproj - that previously broke the build with CS0227/SYSLIB1062.
        // - "GetMonitorInfo" is not itself an exported symbol (only GetMonitorInfoA/W are). DllImport's
        //   CharSet.Unicode lets the CLR auto-resolve it to GetMonitorInfoW. LibraryImport does NOT do
        //   this automatic A/W resolution - without an explicit EntryPoint it would fail at runtime with
        //   EntryPointNotFoundException. StringMarshalling has no effect here since there is no string
        //   parameter to marshal, so it would not fix that.
#pragma warning disable SYSLIB1054 // Intentionally kept as DllImport - see comment above.
        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr handle, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
#pragma warning restore SYSLIB1054

        #endregion

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            var win = new Views.SettingsWindow(_vm) { Owner = this };
            win.ShowDialog();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Share_Click(object sender, RoutedEventArgs e)
        {
            if (_vm.SelectedItem == null) return;
            var dlg = new Views.ShareDialog(_vm, _vm.SelectedItem) { Owner = this };
            dlg.ShowDialog();
        }

        private void SortButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button b && b.ContextMenu != null)
            {
                b.ContextMenu.PlacementTarget = b;
                b.ContextMenu.IsOpen = true;
            }
        }

        private void Gallery_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_vm.SelectedItem != null && _vm.OpenFileCommand.CanExecute(_vm.SelectedItem))
                _vm.OpenFileCommand.Execute(_vm.SelectedItem);
        }

        private void PathText_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe
                && fe.DataContext is MediaCardViewModel card
                && _vm.CopyPathCommand.CanExecute(card))
            {
                _vm.CopyPathCommand.Execute(card);
            }
        }

        /// <summary>"+" tile in the GAMES header: create a new custom category via a modal prompt.</summary>
        private void AddCategory_Click(object sender, RoutedEventArgs e)
        {
            var name = Views.PromptDialog.Show(this, "New category", "Category / game name:");
            if (name != null) _vm.AddCategory(name);
        }

        /// <summary>Deletes a user-created category after confirmation.</summary>
        private void DeleteCategory_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement element
                || element.DataContext is not GameFilter category
                || !category.IsCustom)
            {
                return;
            }

            string message = category.Count > 0
                ? $"Delete \"{category.Name}\"? {category.Count} item(s) will be moved to \"Unknown\"."
                : $"Delete \"{category.Name}\"?";

            if (Views.ConfirmDialog.Show(this, "Delete category", message))
                _vm.DeleteCategory(category);
        }

        /// <summary>Card context menu: move this screenshot/clip into another category.</summary>
        private void MoveTo_Click(object sender, RoutedEventArgs e)
        {
            // A ContextMenu inherits the DataContext of the element it is attached to (the card).
            if (sender is FrameworkElement fe && fe.DataContext is MediaCardViewModel card)
            {
                var target = Views.CategoryPickerDialog.Show(this, _vm.CategoryNames, card.GameName);
                if (target != null) _vm.MoveToCategory(card, target);
            }
        }

        /// <summary>Card context menu: opens the selected screenshot or clip.</summary>
        private void OpenItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element
                && element.DataContext is MediaCardViewModel card
                && _vm.OpenFileCommand.CanExecute(card))
            {
                _vm.OpenFileCommand.Execute(card);
            }
        }

        /// <summary>Card context menu: reveals the selected screenshot or clip in Explorer.</summary>
        private void ShowInFolder_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element
                && element.DataContext is MediaCardViewModel card
                && _vm.OpenInExplorerCommand.CanExecute(card))
            {
                _vm.OpenInExplorerCommand.Execute(card);
            }
        }

        /// <summary>Card context menu: removes the item from ShotVault without deleting its file.</summary>
        private void RemoveItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element
                && element.DataContext is MediaCardViewModel card
                && _vm.RemoveFromLibraryCommand.CanExecute(card))
            {
                _vm.RemoveFromLibraryCommand.Execute(card);
            }
        }
    }
}
