using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using LiveWallpaper.App.Native;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>
/// A plain black native window inside WPF for VLC to draw into.
/// LibVLCSharp.WPF's own VideoView is avoided on purpose: it adds a second, transparent TOP-LEVEL window over
/// the video for overlay controls. For a wallpaper that would sit on top of the desktop icons.
/// </summary>
internal sealed class VideoSurface : HwndHost
{
    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        var hwnd = NativeMethods.CreateWindowEx(0, "static", null,
            (uint)NativeMethods.WS_CHILD | NativeMethods.WS_VISIBLE | NativeMethods.WS_CLIPCHILDREN | NativeMethods.WS_CLIPSIBLINGS,
            0, 0, 1, 1, parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
            throw new Win32Exception();
        return new HandleRef(this, hwnd);
    }

    /// <summary>Puts this surface in front of its siblings. Safe from any thread, and never waits for the UI thread.</summary>
    public static void BringToFront(IntPtr hwnd) =>
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOP, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);

    /// <summary>Paints black until VLC covers us with the first frame. The control would paint light gray.</summary>
    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_PAINT)
            return base.WndProc(hwnd, msg, wParam, lParam, ref handled);

        var dc = NativeMethods.GetDC(hwnd);
        NativeMethods.GetClientRect(hwnd, out var area);
        NativeMethods.FillRect(dc, ref area, NativeMethods.GetStockObject(NativeMethods.BLACK_BRUSH));
        NativeMethods.ReleaseDC(hwnd, dc);
        NativeMethods.ValidateRect(hwnd, IntPtr.Zero);
        handled = true;
        return IntPtr.Zero;
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => NativeMethods.DestroyWindow(hwnd.Handle);
}
