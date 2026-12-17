using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LiveWallpaper.App.Desktop;

namespace LiveWallpaper.App.Windows;

/// <param name="Number">The number also shown by Identify.</param>
internal sealed record MonitorTile(MonitorDescriptor Monitor, int Number, string? WallpaperName, object? Preview)
{
    public string Size => $"{Monitor.Bounds.Width} x {Monitor.Bounds.Height}{(Monitor.IsPrimary ? ", main" : "")}";
    public string Showing => WallpaperName ?? "Windows wallpaper";
}

/// <summary>A small map of the monitors, arranged as they are on the desk. One is always selected.</summary>
internal sealed class MonitorMap : Canvas
{
    private IReadOnlyList<MonitorTile> _tiles = [];

    /// <summary>Style for the tiles. They are RadioButtons, so the arrow keys work too.</summary>
    public Style? TileStyle { get; set; }

    public event Action? SelectionChanged;

    public MonitorTile? Selected { get; private set; }

    public MonitorMap() => SizeChanged += (_, _) => Arrange();

    public void Show(IReadOnlyList<MonitorTile> tiles)
    {
        _tiles = tiles;
        Selected = tiles.FirstOrDefault(t => t.Monitor.Id == Selected?.Monitor.Id)
                   ?? tiles.FirstOrDefault(t => t.Monitor.IsPrimary) ?? tiles.FirstOrDefault();

        Children.Clear();
        foreach (var tile in tiles)
        {
            var button = new RadioButton { Content = tile, Style = TileStyle, GroupName = "Monitors", IsChecked = tile == Selected };
            AutomationProperties.SetName(button, $"Monitor {tile.Number}, {tile.Size}, showing {tile.Showing}");
            button.Checked += (_, _) =>
            {
                Selected = tile;
                SelectionChanged?.Invoke();
            };
            Children.Add(button);
        }
        Arrange();
    }

    private void Arrange()
    {
        if (_tiles.Count == 0 || ActualWidth < 1 || ActualHeight < 1)
            return;

        // Scale the whole desktop (which can start at negative coordinates) to fit, and center it.
        double left = _tiles.Min(t => t.Monitor.Bounds.Left), right = _tiles.Max(t => t.Monitor.Bounds.Right);
        double top = _tiles.Min(t => t.Monitor.Bounds.Top), bottom = _tiles.Max(t => t.Monitor.Bounds.Bottom);
        double scale = Math.Min(ActualWidth / (right - left), ActualHeight / (bottom - top));
        double offsetX = (ActualWidth - (right - left) * scale) / 2, offsetY = (ActualHeight - (bottom - top) * scale) / 2;

        const double gap = 3;
        for (int i = 0; i < _tiles.Count; i++)
        {
            var bounds = _tiles[i].Monitor.Bounds;
            var button = (FrameworkElement)Children[i];
            SetLeft(button, offsetX + (bounds.Left - left) * scale + gap);
            SetTop(button, offsetY + (bounds.Top - top) * scale + gap);
            button.Width = Math.Max(1, bounds.Width * scale - 2 * gap);
            button.Height = Math.Max(1, bounds.Height * scale - 2 * gap);
        }
    }
}
