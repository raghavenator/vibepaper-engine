using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using LiveWallpaper.App.Native;
using LiveWallpaper.App.Services;

namespace LiveWallpaper.App.Desktop;

internal enum DesktopLayout
{
    Unknown,

    /// <summary>
    /// Windows 10 up to Windows 11 23H2. Both of these are top-level windows:
    ///   WorkerW A  -> SHELLDLL_DefView (the icons)
    ///   WorkerW B  -> empty, directly behind A. We go inside this one.
    /// </summary>
    Classic,

    /// <summary>
    /// Windows 11 24H2 and later ("raised desktop"). Everything lives inside Progman:
    ///   Progman -> SHELLDLL_DefView (the icons, see-through)
    ///           -> WorkerW          (the normal wallpaper)
    /// Here we become a SIBLING of the WorkerW: a child of Progman, between the icons and the WorkerW.
    /// Explorer recreates this WorkerW whenever the wallpaper is refreshed (seen on build 26300), and
    /// destroying a window destroys its children, so living inside it would be fragile.
    /// The window must also be layered, or it is positioned correctly but never drawn. See Attach.
    /// </summary>
    Raised,
}

/// <summary>
/// Finds the window layer between the wallpaper and the desktop icons, and puts our windows in it.
/// All coordinates are physical pixels.
///
/// Caveat worth knowing: our windows become children of a window owned by explorer.exe, which makes
/// Windows link the input queues of both threads. If our UI thread hangs, the desktop can feel stuck too,
/// so never block the UI thread.
/// </summary>
internal sealed class DesktopHost
{
    private IntPtr _progman;
    private IntPtr _workerW;

    /// <summary>The window ours become children of: the WorkerW (Classic) or Progman (Raised).</summary>
    private IntPtr _parent;

    /// <summary>The sibling we must sit directly behind: the icons (Raised), or "top of the WorkerW" (Classic).</summary>
    private IntPtr _insertAfter;

    public DesktopLayout Layout { get; private set; }

    /// <summary>Finds the WorkerW, asking Explorer to create it if needed. Safe to call repeatedly.</summary>
    public bool Discover()
    {
        Log.Write($"Windows build {Environment.OSVersion.Version}, 64-bit process: {Environment.Is64BitProcess}");

        _workerW = _parent = _insertAfter = IntPtr.Zero;
        Layout = DesktopLayout.Unknown;

        // Progman ("Program Manager") is Explorer's desktop window. It has kept its name since Windows 3.
        _progman = NativeMethods.FindWindow("Progman", null);
        if (_progman == IntPtr.Zero)
        {
            Log.Write("Progman not found. Is explorer.exe running?");
            return false;
        }

        long exStyle = NativeMethods.GetWindowLongPtr(_progman, NativeMethods.GWL_EXSTYLE);
        bool raisedFlag = (exStyle & NativeMethods.WS_EX_NOREDIRECTIONBITMAP) != 0;
        Log.Write($"Progman {Describe(_progman)}, raised-desktop flag: {raisedFlag}");

        // 0x052C is undocumented. It asks Progman to split the wallpaper onto its own WorkerW layer, and does
        // nothing if that already happened. (0, 0) is the well-known form; (0xD, 1) is what newer builds use.
        // Explorer may create the window slightly after replying, hence the short retry loop.
        foreach (var (wParam, lParam) in new[] { (0, 0), (0xD, 1) })
        {
            var sent = NativeMethods.SendMessageTimeout(_progman, NativeMethods.WM_SPAWN_WORKERW,
                wParam, lParam, NativeMethods.SMTO_NORMAL, 1000, out _);
            Log.Write($"Sent 0x052C ({wParam:X}, {lParam:X}) to Progman: {(sent != IntPtr.Zero ? "ok" : "no reply")}");

            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (FindClassic() || FindRaised())
                {
                    Log.Write($"Layout: {Layout}, WorkerW {Describe(_workerW)}, parent 0x{_parent:X}, behind 0x{_insertAfter:X}");
                    return true;
                }
                Thread.Sleep(50);
            }
        }

        Log.Write("No usable WorkerW found. Desktop windows that exist:");
        LogDesktopWindows();
        return false;
    }

    private bool FindClassic()
    {
        IntPtr found = IntPtr.Zero;
        NativeMethods.EnumWindows((top, _) =>
        {
            if (NativeMethods.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) == IntPtr.Zero)
                return true; // doesn't hold the icons, keep looking

            // FindWindowEx with a null parent walks top-level windows in z-order starting AFTER `top`,
            // so this is the first WorkerW behind the icons.
            found = NativeMethods.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return found == IntPtr.Zero;
        }, IntPtr.Zero);

        // Explorer also owns many small hidden WorkerW helper windows. On the raised layout the search above
        // can land on one of those, so insist on a visible one.
        if (found == IntPtr.Zero || !NativeMethods.IsWindowVisible(found))
            return false;

        _workerW = found;
        _parent = found;
        _insertAfter = NativeMethods.HWND_TOP;
        Layout = DesktopLayout.Classic;
        return true;
    }

    private bool FindRaised()
    {
        var found = NativeMethods.FindWindowEx(_progman, IntPtr.Zero, "WorkerW", null);
        var icons = NativeMethods.FindWindowEx(_progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (found == IntPtr.Zero || icons == IntPtr.Zero)
            return false;

        _workerW = found;
        _parent = _progman;
        _insertAfter = icons;
        Layout = DesktopLayout.Raised;
        return true;
    }

    /// <summary>Moves a borderless window into the desktop layer and sizes it to the given monitor.</summary>
    public bool Attach(IntPtr hwnd, NativeMethods.RECT monitorBounds)
    {
        if (!NativeMethods.IsWindow(_parent))
        {
            Log.Write("Attach failed: the desktop window is gone (did Explorer restart?).");
            return false;
        }

        // SetParent does not fix up styles. A window with a parent must be WS_CHILD and not WS_POPUP,
        // otherwise its coordinates are treated as screen coordinates. Change this BEFORE SetParent.
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        style = (style & ~NativeMethods.WS_POPUP) | NativeMethods.WS_CHILD;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, (IntPtr)style);

        // Keep it out of Alt+Tab and stop it from ever taking focus.
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        // The raised Progman has no drawing surface of its own (that is what WS_EX_NOREDIRECTIONBITMAP means),
        // so a plain child has nothing to draw onto. WS_EX_LAYERED gives our window its own surface.
        if (Layout == DesktopLayout.Raised)
        {
            NativeMethods.SetWindowSubclass(hwnd, KeepLayeredProc, UIntPtr.Zero, IntPtr.Zero);
            exStyle |= NativeMethods.WS_EX_LAYERED;
        }
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, (IntPtr)exStyle);

        // A layered window stays invisible until its opacity is set. 255 = fully opaque.
        if (Layout == DesktopLayout.Raised)
            NativeMethods.SetLayeredWindowAttributes(hwnd, 0, 255, NativeMethods.LWA_ALPHA);

        NativeMethods.SetParent(hwnd, _parent);
        int error = Marshal.GetLastWin32Error();

        // SetParent's return value is the OLD parent, which can legitimately be null. Check the result instead.
        if (NativeMethods.GetAncestor(hwnd, NativeMethods.GA_PARENT) != _parent)
        {
            Log.Write($"SetParent failed: {new Win32Exception(error).Message} ({error})");
            return false;
        }
        return Position(hwnd, monitorBounds);
    }

    /// <summary>Places an attached window over a monitor and checks that it really ended up there.</summary>
    public bool Position(IntPtr hwnd, NativeMethods.RECT monitorBounds)
    {
        // A child's position is relative to its parent. WorkerW and Progman both start at the top-left of the
        // virtual screen, which is negative when a monitor sits left of or above the primary one. Example:
        // with the parent at (0,-541), the primary monitor at (0,0) becomes (0,541).
        if (!NativeMethods.GetWindowRect(_parent, out var origin))
            return false;
        int x = monitorBounds.Left - origin.Left;
        int y = monitorBounds.Top - origin.Top;

        NativeMethods.SetWindowPos(hwnd, _insertAfter, x, y, monitorBounds.Width, monitorBounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        NativeMethods.GetWindowRect(hwnd, out var actual);
        long exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        bool layered = (exStyle & NativeMethods.WS_EX_LAYERED) != 0;
        // Without the layered style the window exists on the raised desktop but is invisible: call that a failure.
        bool ok = actual.Equals(monitorBounds) && (layered || Layout != DesktopLayout.Raised);
        Log.Write($"Window 0x{hwnd:X}: wanted {monitorBounds}, relative ({x},{y}), got {actual}, layered={layered} -> {(ok ? "ok" : "MISMATCH")}");
        return ok;
    }

    // Held in a static field because native code keeps the pointer: a collected delegate would crash the app.
    private static readonly NativeMethods.SubclassProc KeepLayeredProc = KeepLayered;

    /// <summary>
    /// WPF watches WM_STYLECHANGING and silently removes WS_EX_LAYERED from any window that doesn't use
    /// AllowsTransparency. (AllowsTransparency itself is no option: it would hide WebView2 and video, which
    /// are separate child windows.) So we sit in front of WPF, let it edit the new style, then put the flag back.
    /// </summary>
    private static IntPtr KeepLayered(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, IntPtr refData)
    {
        var result = NativeMethods.DefSubclassProc(hwnd, msg, wParam, lParam);
        if (msg == NativeMethods.WM_STYLECHANGING && (int)wParam == NativeMethods.GWL_EXSTYLE)
        {
            var styles = Marshal.PtrToStructure<NativeMethods.STYLESTRUCT>(lParam);
            styles.StyleNew |= (uint)NativeMethods.WS_EX_LAYERED;
            Marshal.StructureToPtr(styles, lParam, false);
        }
        return result;
    }

    /// <summary>False while Explorer is (re)starting.</summary>
    public bool IsDesktopAvailable => NativeMethods.FindWindow("Progman", null) != IntPtr.Zero;

    /// <summary>
    /// Makes sure the desktop layer is known and still alive. Explorer may have restarted since last time.
    /// </summary>
    public bool EnsureReady() =>
        (NativeMethods.IsWindow(_parent) && (_insertAfter == IntPtr.Zero || NativeMethods.IsWindow(_insertAfter)))
        || Discover();

    /// <summary>Makes Windows repaint the normal wallpaper. Call after the last wallpaper window has closed.</summary>
    public void RestoreWallpaper()
    {
        // Raised layout: the real wallpaper was untouched behind our window all along, so closing the window
        // is enough. Skipping the refresh below also keeps a different picture per monitor, and slideshows.
        if (Layout != DesktopLayout.Classic)
            return;

        NativeMethods.RedrawWindow(_workerW, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.RDW_INVALIDATE | NativeMethods.RDW_ERASE | NativeMethods.RDW_ALLCHILDREN);

        // Classic layout: the WorkerW can keep showing our last frame. Setting the wallpaper to what it already
        // is forces a full refresh. winIni = 0 means "don't save". Note: this applies ONE picture everywhere.
        var path = new StringBuilder(1024);
        bool ok = NativeMethods.SystemParametersInfo(
                      NativeMethods.SPI_GETDESKWALLPAPER, (uint)path.Capacity, path, 0)
                  && NativeMethods.SystemParametersInfo(
                      NativeMethods.SPI_SETDESKWALLPAPER, 0, path.ToString(), 0);
        Log.Write($"Wallpaper refresh: {(ok ? "ok" : $"failed ({Marshal.GetLastWin32Error()})")}");
    }

    private static string Describe(IntPtr hwnd)
    {
        NativeMethods.GetWindowRect(hwnd, out var rect);
        return $"0x{hwnd:X} {rect} visible={NativeMethods.IsWindowVisible(hwnd)}";
    }

    private static void LogDesktopWindows()
    {
        NativeMethods.EnumWindows((top, _) =>
        {
            if (NativeMethods.GetClassName(top) is "Progman" or "WorkerW")
            {
                Log.Write($"  {NativeMethods.GetClassName(top)} {Describe(top)}");
                IntPtr child = IntPtr.Zero;
                while ((child = NativeMethods.FindWindowEx(top, child, null, null)) != IntPtr.Zero)
                    Log.Write($"    child {NativeMethods.GetClassName(child)} {Describe(child)}");
            }
            return true;
        }, IntPtr.Zero);
    }
}
