using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Native;

namespace LiveWallpaper.App.Services;

/// <summary>Works out which monitors are completely covered by a fullscreen app or game. Call it regularly.</summary>
internal sealed class FullscreenWatcher
{
    /// <summary>
    /// The fullscreen window last seen on each monitor. It is remembered because clicking on a second monitor
    /// moves the focus away from a game, while the game still covers the first one.
    /// </summary>
    private readonly Dictionary<string, IntPtr> _fullscreen = [];

    /// <returns>Ids of the covered monitors.</returns>
    public HashSet<string> Check(IReadOnlyList<MonitorDescriptor> monitors)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (IsRealApp(foreground))
        {
            foreach (var monitor in monitors)
            {
                if (Covers(foreground, monitor.Bounds))
                    _fullscreen[monitor.Id] = foreground;
            }
        }

        foreach (var (id, window) in _fullscreen.ToList())
        {
            var monitor = monitors.FirstOrDefault(m => m.Id == id);
            if (monitor is null || !Covers(window, monitor.Bounds))
                _fullscreen.Remove(id);
        }
        return [.. _fullscreen.Keys];
    }

    private static bool Covers(IntPtr window, NativeMethods.RECT monitor) =>
        NativeMethods.IsWindowVisible(window) // also false for a window that no longer exists
        && !NativeMethods.IsIconic(window)
        && !IsCloaked(window)
        && NativeMethods.GetWindowRect(window, out var rect)
        && rect.Left <= monitor.Left && rect.Top <= monitor.Top && rect.Right >= monitor.Right && rect.Bottom >= monitor.Bottom;

    /// <summary>The desktop itself covers everything too, and so do some see-through overlays.</summary>
    private static bool IsRealApp(IntPtr window)
    {
        if (window == IntPtr.Zero || NativeMethods.GetClassName(window) is "Progman" or "WorkerW")
            return false;
        long style = NativeMethods.GetWindowLongPtr(window, NativeMethods.GWL_EXSTYLE);
        return (style & (NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE)) == 0;
    }

    /// <summary>"Cloaked" means it exists but isn't drawn, for example because it is on another virtual desktop.</summary>
    private static bool IsCloaked(IntPtr window) =>
        NativeMethods.DwmGetWindowAttribute(window, NativeMethods.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
}
