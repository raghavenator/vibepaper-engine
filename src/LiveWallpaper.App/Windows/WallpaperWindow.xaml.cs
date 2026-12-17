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
    private IntPtr _hwnd;

    public MonitorDescriptor Monitor { get; private set; }

    /// <summary>True once the window is gone, including when Explorer restarted and took it along.</summary>
    public bool IsClosed { get; private set; }

    public WallpaperWindow(DesktopHost host, MonitorDescriptor monitor)
    {
        _host = host;
        Monitor = monitor;
        InitializeComponent();
        Closed += (_, _) => IsClosed = true;
    }

    /// <summary>Shows the window behind the icons. Returns false if the desktop layer refused it.</summary>
    public bool ShowOnDesktop()
    {
        // EnsureHandle creates the HWND without showing it, so it is already parented when it first
        // appears and never flashes up as a normal window.
        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!_host.Attach(_hwnd, Monitor.Bounds))
            return false;

        Show();

        // Show() makes WPF re-apply its own idea of position and size, so set ours again afterwards.
        return _host.Position(_hwnd, Monitor.Bounds);
    }

    /// <summary>Puts the window in the right place again after monitors changed.</summary>
    public bool MoveTo(MonitorDescriptor monitor)
    {
        Monitor = monitor;
        return _host.Position(_hwnd, monitor.Bounds);
    }
}
