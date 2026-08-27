using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ShotVault.Views
{
    /// <summary>
    /// A small modal dialog to pick an existing category (game) for a media item, or type a new
    /// one. Built in code and styled to match the dark theme, mirroring PromptDialog.
    /// Returns the chosen category name (trimmed), or null if the user cancelled / left it empty.
    /// </summary>
    public static class CategoryPickerDialog
    {
        public static string? Show(Window? owner, IEnumerable<string> categories, string? currentCategory)
        {
            var bg      = Parse("#12141A");
            var surface = Parse("#1B1E27");
            var card    = Parse("#232734");
            var border  = Parse("#2E3342");
            var text    = Parse("#E6E8EF");
            var muted   = Parse("#9AA0B4");
            var accent  = Parse("#7C5CFF");

            var items = (categories ?? Enumerable.Empty<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var win = new Window
            {
                Title = "Move to category",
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
                Text = "Choose a category, or type a new name:",
                Foreground = new SolidColorBrush(muted),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 8)
            });

            // Editable combo box: pick an existing category or type a brand-new one.
            var combo = new ComboBox
            {
                IsEditable = true,
                Background = new SolidColorBrush(card),
                Foreground = new SolidColorBrush(text),
                BorderBrush = new SolidColorBrush(border),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                FontSize = 13
            };
            foreach (var c in items) combo.Items.Add(c);
            combo.Text = string.IsNullOrWhiteSpace(currentCategory) ? string.Empty : currentCategory;
            root.Children.Add(combo);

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
                Content = "Move",
                Width = 84,
                Height = 30,
                Background = new SolidColorBrush(accent),
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                IsDefault = true
            };

            string? result = null;
            ok.Click += (_, _) =>
            {
                // Prefer the typed/edited text; fall back to the selected item.
                var typed = combo.Text?.Trim();
                result = !string.IsNullOrWhiteSpace(typed)
                    ? typed
                    : combo.SelectedItem as string;
                win.DialogResult = true;
            };

            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);

            win.Content = root;
            combo.Loaded += (_, _) => combo.Focus();

            var dr = win.ShowDialog();
            if (dr == true && !string.IsNullOrWhiteSpace(result))
                return result.Trim();
            return null;
        }

        private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    }
}
