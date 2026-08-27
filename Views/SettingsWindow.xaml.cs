using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ShotVault.ViewModels;

namespace ShotVault.Views
{
    /// <summary>Settings window: manage tracked sources and general preferences.</summary>
    public partial class SettingsWindow : Window
    {
        private readonly MainViewModel _vm;

        public SettingsWindow(MainViewModel vm)
        {
            InitializeComponent();
            _vm = vm;
            DataContext = vm;
        }

        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private async void AddSource_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog { Title = "Select a folder to watch" };
            if (dialog.ShowDialog() != true) return;

            var path = dialog.FolderName;
            var suggested = Path.GetFileName(path.TrimEnd('\\', '/'));
            var name = PromptDialog.Show(this, "Add source", "Name for this source:",
                string.IsNullOrEmpty(suggested) ? path : suggested);
            if (name == null) return; // cancelled

            await _vm.AddCustomFolder(path, name);
        }

        private void SourceName_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is SourceToggle st)
            {
                if (st.IsProtected) return; // default sources cannot be renamed
                var name = PromptDialog.Show(this, "Rename source", "Source name:", st.Name);
                if (!string.IsNullOrWhiteSpace(name))
                    _vm.RenameSource(st, name);
            }
        }

        private void OpenData_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dir = Path.Combine(AppContext.BaseDirectory, "Data");
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
            }
            catch { /* non-fatal */ }
        }
    }
}
