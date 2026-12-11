using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace StudyDesk
{
    internal sealed partial class StudyWindow
    {
        private string[] AskForFields(string title, string[] labels, string[] defaults, int multiLineIndex,
            Func<string[], string> validate)
        {
            var paper = new SolidColorBrush(Color.FromRgb(250, 247, 242));
            var ink = new SolidColorBrush(Color.FromRgb(41, 36, 32));
            var accent = new SolidColorBrush(Color.FromRgb(161, 67, 44));
            var dialog = new Window
            {
                Title = title,
                Owner = window,
                Width = 560,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = paper,
                Foreground = ink,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 14
            };
            var content = new StackPanel { Margin = new Thickness(28, 23, 28, 25) };
            dialog.Content = content;
            content.Children.Add(new TextBlock
            {
                Text = title, FontSize = 25, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 13)
            });
            var fields = new TextBox[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                bool multiline = i == multiLineIndex;
                var box = new TextBox
                {
                    Text = defaults[i] ?? "",
                    Padding = new Thickness(8, 6, 8, 6),
                    MinHeight = 35,
                    Height = multiline ? 178 : 35,
                    AcceptsReturn = multiline,
                    TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
                };
                fields[i] = box;
                content.Children.Add(new Label
                {
                    Content = labels[i], Target = box, Margin = new Thickness(0, 8, 0, 3),
                    Padding = new Thickness(0), Foreground = ink, FontWeight = FontWeights.SemiBold
                });
                content.Children.Add(box);
            }

            var feedback = new TextBlock
            {
                Foreground = accent, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
                Visibility = Visibility.Collapsed
            };
            content.Children.Add(feedback);
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 21, 0, 0)
            };
            content.Children.Add(actions);
            actions.Children.Add(new Button
            {
                Content = "Cancel", IsCancel = true, MinHeight = 35, MinWidth = 82, Margin = new Thickness(0, 0, 8, 0)
            });
            var save = new Button
            {
                Content = "Save", IsDefault = true, MinHeight = 35, MinWidth = 88,
                Background = accent, BorderBrush = accent, Foreground = Brushes.White
            };
            actions.Children.Add(save);
            string[] values = null;
            save.Click += delegate
            {
                var candidate = fields.Select(box => box.Text.Trim()).ToArray();
                string error = validate(candidate);
                if (error != null)
                {
                    feedback.Text = error;
                    feedback.Visibility = Visibility.Visible;
                    return;
                }
                values = candidate;
                dialog.DialogResult = true;
            };
            dialog.Loaded += delegate { fields[0].Focus(); };
            return dialog.ShowDialog() == true ? values : null;
        }
    }
}
