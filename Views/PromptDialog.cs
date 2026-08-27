using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShotVault.Views
{
    /// <summary>
    /// A small modal text-input dialog built in code and styled to match the dark theme.
    /// Returns the trimmed text, or null if the user cancelled / left it empty.
    /// </summary>
    public static class PromptDialog
    {
        public static string? Show(Window? owner, string title, string prompt, string defaultText = "")
        {
            var bg      = Parse("#12141A");
            var surface = Parse("#1B1E27");
            var card    = Parse("#232734");
            var border  = Parse("#2E3342");
            var text    = Parse("#E6E8EF");
            var muted   = Parse("#9AA0B4");
            var accent  = Parse("#7C5CFF");

            var win = new Window
            {
                Title = title,
                Width = 360,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = owner == null
                    ? WindowStartupLocation.CenterScreen
                    : WindowStartupLocation.CenterOwner,
                Owner = owner,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                Background = new SolidColorBrush(bg),
                Foreground = new SolidColorBrush(text),
                FontFamily = new FontFamily("Segoe UI")
            };

            var root = new StackPanel { Margin = new Thickness(20) };

            root.Children.Add(new TextBlock
            {
                Text = prompt,
                Foreground = new SolidColorBrush(muted),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var input = new TextBox
            {
                Text = defaultText,
                Background = new SolidColorBrush(card),
                Foreground = new SolidColorBrush(text),
                BorderBrush = new SolidColorBrush(border),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 13,
                CaretBrush = new SolidColorBrush(text)
            };
            root.Children.Add(input);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0)
            };

            var cancel = new Button
            {
                Content = "Cancel",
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

            var ok = new Button
            {
                Content = "OK",
                Width = 84,
                Height = 30,
                Background = new SolidColorBrush(accent),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                IsDefault = true
            };

            string? result = null;
            ok.Click += (_, _) => { result = input.Text?.Trim(); win.DialogResult = true; };

            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            win.Content = root;
            input.Loaded += (_, _) => { input.SelectAll(); input.Focus(); };

            var dr = win.ShowDialog();
            if (dr == true && !string.IsNullOrWhiteSpace(result))
                return result;
            return null;
        }

        private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    }
}
