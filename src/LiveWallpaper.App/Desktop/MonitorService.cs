using System.Runtime.InteropServices;
using LiveWallpaper.App.Native;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Desktop;

/// <param name="Id">Stable id (device interface path). This is what settings will be keyed on.</param>
/// <param name="DeviceName">GDI name such as \\.\DISPLAY1. Can be renumbered by Windows, so display only.</param>
/// <param name="Bounds">Physical pixels in virtual-screen coordinates. Can be negative.</param>
internal sealed record MonitorDescriptor(
    string Id, string DeviceName, string FriendlyName, NativeMethods.RECT Bounds, uint Dpi, bool IsPrimary)
{
    /// <summary>The id of <see cref="Across"/>, also used in the settings. No real monitor has it.</summary>
    public const string AllScreensId = "all-screens";

    public int ScalePercent => (int)Math.Round(Dpi / 96.0 * 100);

    /// <summary>For a wallpaper that spans all screens: they are treated as one large monitor.</summary>
    public bool IsAllScreens => Id == AllScreensId;

    /// <summary>The smallest rectangle around all these monitors, as if it were a monitor.</summary>
    public static MonitorDescriptor Across(IReadOnlyList<MonitorDescriptor> monitors) => new(
        AllScreensId, "all screens", "All screens",
        new NativeMethods.RECT
        {
            Left = monitors.Min(m => m.Bounds.Left), Top = monitors.Min(m => m.Bounds.Top),
            Right = monitors.Max(m => m.Bounds.Right), Bottom = monitors.Max(m => m.Bounds.Bottom),
        },
        (monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0]).Dpi, IsPrimary: false);
}

/// <summary>Knows which monitors are connected, and tells when that changes. Use from the UI thread only.</summary>
internal sealed class MonitorService
{
    private IReadOnlyList<MonitorDescriptor> _last = [];

    /// <summary>The monitors from left to right. This is the order in which the app numbers them.</summary>
    public IReadOnlyList<MonitorDescriptor> GetInOrder() =>
        [.. GetMonitors().OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)];

    /// <summary>Monitors were added, removed or moved, or their resolution or scaling changed.</summary>
    public event Action? Changed;

    /// <summary>
    /// Compares the monitors with last time and raises <see cref="Changed"/> if anything is different. Called when
    /// Windows reports a display change, and also regularly, because it doesn't report every kind of change
    /// (scaling, for one).
    /// </summary>
    public IReadOnlyList<MonitorDescriptor> Refresh()
    {
        var current = GetMonitors();
        bool changed = _last.Count > 0 && !current.SequenceEqual(_last); // records compare by value
        _last = current;
        if (changed)
        {
            Log.Write("Monitors changed: " + string.Join(", ", current.Select(m => $"{m.DeviceName} {m.Bounds} {m.ScalePercent}%")));
            Changed?.Invoke();
        }
        return current;
    }

    public IReadOnlyList<MonitorDescriptor> GetMonitors()
    {
        var result = new List<MonitorDescriptor>();

        NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
                if (!NativeMethods.GetMonitorInfo(hMonitor, ref info))
                    return true; // monitor vanished mid-enumeration: skip it, keep going

                // Asking for the "interface name" of the monitor attached to this output gives a path like
                //   \\?\DISPLAY#DELA0F2#5&2c03a83e&0&UID262147#{e6f07b5f-...}
                // which contains the monitor model and the port it is plugged into. Unlike \\.\DISPLAYn it
                // survives reboots and rearranging. (Moving the cable to another port does change it.)
                var device = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
                bool hasDevice = NativeMethods.EnumDisplayDevices(
                    info.szDevice, 0, ref device, NativeMethods.EDD_GET_DEVICE_INTERFACE_NAME);

                bool hasId = hasDevice && !string.IsNullOrEmpty(device.DeviceID);
                if (!hasId)
                    Log.Write($"No device path for {info.szDevice}; falling back to its GDI name as the id.");

                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpi, out _) != 0)
                    dpi = 96;

                result.Add(new MonitorDescriptor(
                    Id: hasId ? device.DeviceID : info.szDevice,
                    DeviceName: info.szDevice,
                    FriendlyName: hasDevice ? device.DeviceString : "Monitor",
                    Bounds: info.rcMonitor,
                    Dpi: dpi,
                    IsPrimary: (info.dwFlags & NativeMethods.MONITORINFOF_PRIMARY) != 0));
                return true;
            }, IntPtr.Zero);

        return result;
    }
}
