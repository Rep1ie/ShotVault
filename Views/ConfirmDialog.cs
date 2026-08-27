using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShotVault.Views
{
    /// <summary>A small dark-themed confirmation dialog.</summary>
    public static class ConfirmDialog
    {
        public static bool Show(
            Window? owner,
            string title,
            string message,
            string confirmText = "Delete",
            string cancelText = "Cancel")
        {
            var background = Parse("#12141A");
            var surface = Parse("#1B1E27");
            var border = Parse("#2E3342");
            var text = Parse("#E6E8EF");
            var muted = Parse("#9AA0B4");
            var danger = Parse("#E5484D");

            var window = new Window
            {
                Title = title,
                Width = 380,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner == null
                    ? WindowStartupLocation.CenterScreen
                    : WindowStartupLocation.CenterOwner,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                Background = new SolidColorBrush(background),
                Foreground = new SolidColorBrush(text),
                FontFamily = new FontFamily("Segoe UI")
            };

            var root = new StackPanel { Margin = new Thickness(20) };
            root.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = new SolidColorBrush(muted),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            });

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            var cancel = new Button
            {
                Content = cancelText,
                Width = 84,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(surface),
                Foreground = new SolidColorBrush(text),
                BorderBrush = new SolidColorBrush(border),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                IsCancel = true
            };

            var confirm = new Button
            {
                Content = confirmText,
                Width = 84,
                Height = 30,
                Background = new SolidColorBrush(danger),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                IsDefault = true
            };

            bool confirmed = false;
            confirm.Click += (_, _) =>
            {
                confirmed = true;
                window.DialogResult = true;
            };

            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            root.Children.Add(buttons);
            window.Content = root;

            window.ShowDialog();
            return confirmed;
        }

        private static Color Parse(string value)
            => (Color)ColorConverter.ConvertFromString(value);
    }
}
