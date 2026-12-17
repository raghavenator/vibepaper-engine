using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace LiveWallpaper.App.Windows;

/// <summary>Asks for the name of a new wallpaper.</summary>
internal static class NameDialog
{
    /// <returns>The name, or null if the user cancelled.</returns>
    public static string? Ask(Window owner, string suggestion)
    {
        var box = new TextBox { Text = suggestion, MaxLength = 80, Margin = new Thickness(0, 8, 0, 16) };
        AutomationProperties.SetName(box, "Name");
        var save = new Button { Content = "Save", IsDefault = true, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        var dialog = new Window
        {
            Title = "Save as wallpaper", Owner = owner, ThemeMode = owner.ThemeMode, Width = 400, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Children =
                {
                    new TextBlock { Text = "Name" },
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { save, cancel } },
                },
            },
        };
        save.SetResourceReference(FrameworkElement.StyleProperty, "AccentButtonStyle");
        save.Click += (_, _) => dialog.DialogResult = true;
        box.TextChanged += (_, _) => save.IsEnabled = box.Text.Trim().Length > 0;
        dialog.Loaded += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        return dialog.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
