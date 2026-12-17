using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiveWallpaper.App.Desktop;
using LiveWallpaper.App.Native;

namespace LiveWallpaper.App.Windows;

/// <summary>Shows a big number on one monitor for a few seconds.</summary>
internal sealed class IdentifyWindow : Window
{
    private const int Size = 320; // physical pixels

    public static void ShowOn(MonitorDescriptor monitor, int number)
    {
        var window = new IdentifyWindow(number);
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        window.Show();
        // WPF positions windows in units that depend on the monitor's scaling, so use real pixels instead.
        NativeMethods.SetWindowPos(hwnd, NativeMethods.HWND_TOPMOST,
            monitor.Bounds.Left + (monitor.Bounds.Width - Size) / 2, monitor.Bounds.Top + (monitor.Bounds.Height - Size) / 2,
            Size, Size, NativeMethods.SWP_NOACTIVATE);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.Close();
        };
        timer.Start();
    }

    private IdentifyWindow(int number)
    {
        Title = $"Monitor {number}";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AllowsTransparency = true;
        IsHitTestVisible = false;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -32000;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE0, 0x14, 0x18, 0x22)),
            CornerRadius = new CornerRadius(24),
            Child = new Viewbox
            {
                Margin = new Thickness(40),
                Child = new TextBlock { Text = number.ToString(), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold },
            },
        };
    }
}
