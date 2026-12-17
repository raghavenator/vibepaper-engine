using System.Windows;
using System.Windows.Controls;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Services;
using LiveWallpaper.App.Wallpapers;
using Microsoft.Win32;

namespace LiveWallpaper.App.Windows;

/// <summary>Temporary control panel. The Library and Create tabs replace it later.</summary>
internal partial class MainWindow : Window
{
    private readonly WallpaperManager _manager;

    public MainWindow(WallpaperManager manager, MonitorService monitors)
    {
        _manager = manager;
        InitializeComponent();

        var found = monitors.GetMonitors();
        MonitorBox.Items.Add(new ComboBoxItem { Content = "All monitors", Tag = found });
        foreach (var m in found)
            MonitorBox.Items.Add(new ComboBoxItem
            {
                Content = $"{m.DeviceName.TrimStart('\\', '.')}: {m.Bounds.Width} x {m.Bounds.Height}{(m.IsPrimary ? " (main)" : "")}",
                Tag = (IReadOnlyList<MonitorDescriptor>)[m],
            });
        MonitorBox.SelectedIndex = 0;

        Log.LineWritten += AppendLine;
        _manager.WallpaperFailed += ShowError;

        ChooseButton.Click += async (_, _) => await ChooseVideoAsync();
        ClearButton.Click += async (_, _) =>
        {
            foreach (var monitor in SelectedMonitors)
                await _manager.ClearAsync(monitor.Id);
        };
        PauseButton.Click += (_, _) =>
        {
            _manager.SetPaused(!_manager.IsPaused);
            UpdatePauseButton();
        };
        CopyButton.Click += (_, _) => Clipboard.SetDataObject(LogBox.Text, copy: true);
    }

    private IReadOnlyList<MonitorDescriptor> SelectedMonitors =>
        (IReadOnlyList<MonitorDescriptor>)((ComboBoxItem)MonitorBox.SelectedItem).Tag;

    public async Task ApplyAsync(string path, IReadOnlyList<MonitorDescriptor> monitors)
    {
        try
        {
            foreach (var monitor in monitors)
                await _manager.ApplyAsync(monitor, path);
        }
        catch (Exception ex)
        {
            Log.Write($"Apply failed: {ex}");
            ShowError(ex.Message);
        }
        UpdatePauseButton();
    }

    private async Task ChooseVideoAsync()
    {
        var dialog = new OpenFileDialog { Title = "Choose a video", Filter = "Videos (*.mp4;*.webm)|*.mp4;*.webm" };
        if (dialog.ShowDialog(this) == true)
            await ApplyAsync(dialog.FileName, SelectedMonitors);
    }

    private void UpdatePauseButton() => PauseButton.Content = _manager.IsPaused ? "Resume all" : "Pause all";

    private void ShowError(string message) =>
        MessageBox.Show(this, message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private void AppendLine(string line) => Dispatcher.BeginInvoke(() =>
    {
        LogBox.AppendText(line + Environment.NewLine);
        LogBox.ScrollToEnd();
    });
}
