using System.Windows;
using System.Windows.Interop;
using LiveWallpaper.App.Desktop;

namespace LiveWallpaper.App.Windows;

/// <summary>
/// Borderless window that covers one monitor behind the desktop icons. It knows nothing about what it
/// shows: set <see cref="System.Windows.Controls.ContentControl.Content"/> from outside.
/// </summary>
internal partial class WallpaperWindow : Window
{
    private readonly DesktopHost _host;

    public MonitorDescriptor Monitor { get; }

    public WallpaperWindow(DesktopHost host, MonitorDescriptor monitor)
    {
        _host = host;
        Monitor = monitor;
        InitializeComponent();
    }

    /// <summary>Shows the window behind the icons. Returns false if the desktop layer refused it.</summary>
    public bool ShowOnDesktop()
    {
        // EnsureHandle creates the HWND without showing it, so it is already parented when it first
        // appears and never flashes up as a normal window.
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!_host.Attach(hwnd, Monitor.Bounds))
            return false;

        Show();

        // Show() makes WPF re-apply its own idea of position and size, so set ours again afterwards.
        return _host.Position(hwnd, Monitor.Bounds);
    }
}
