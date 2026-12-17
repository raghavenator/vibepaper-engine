using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LiveWallpaper.App.Generator;

namespace LiveWallpaper.App.Windows;

/// <summary>A color button with a code box next to it. The button opens a palette (WPF doesn't come with one).</summary>
internal sealed class ColorPicker : DockPanel
{
    private const double PaletteWidth = 220, PaletteHeight = 150;

    private readonly Border _swatch = new() { Width = 40, Height = 18, CornerRadius = new CornerRadius(3) };
    private readonly TextBox _code = new() { MaxLength = 7, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Popup _popup = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom };
    private readonly GradientStop _hueStop = new(Colors.Red, 1);
    private readonly Ellipse _dot = new() { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Slider _hueSlider = new() { Maximum = 359, Margin = new Thickness(0, 10, 0, 0) };

    private double _hue, _saturation, _brightness;
    private bool _updating;

    /// <summary>The user chose another color, as "#rrggbb".</summary>
    public event Action<string>? ColorChanged;

    public string Color { get; private set; } = "#ffffff";

    public ColorPicker(string label)
    {
        var button = new Button { Content = _swatch, Padding = new Thickness(6, 5, 6, 5) };
        AutomationProperties.SetName(button, $"{label}: open palette");
        AutomationProperties.SetName(_code, $"{label}: color code");
        AutomationProperties.SetName(_hueSlider, "Hue");
        SetDock(button, Dock.Left);
        Children.Add(button);
        Children.Add(_popup); // takes no space, but makes it follow the app's light or dark look
        Children.Add(_code);

        _popup.PlacementTarget = button;
        _popup.Child = BuildPalette();
        button.Click += (_, _) => _popup.IsOpen = true;

        _code.LostKeyboardFocus += (_, _) => UseCode();
        _code.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                UseCode();
        };
    }

    /// <summary>Shows a color without raising <see cref="ColorChanged"/>.</summary>
    public void Show(string color)
    {
        Color = color;
        (_hue, _saturation, _brightness) = ToHsv((Color)ColorConverter.ConvertFromString(color), _hue);
        Refresh();
    }

    private void UseCode()
    {
        var text = _code.Text.Trim();
        if (!text.StartsWith('#'))
            text = "#" + text;
        if (!WallpaperTemplate.HexColor().IsMatch(text))
            _code.Text = Color; // not a color: go back
        else if (!text.Equals(Color, StringComparison.OrdinalIgnoreCase))
        {
            Show(text.ToLowerInvariant());
            ColorChanged?.Invoke(Color);
        }
    }

    private Border BuildPalette()
    {
        // From white to the hue, with black fading in towards the bottom.
        var square = new Canvas { Width = PaletteWidth, Height = PaletteHeight, ClipToBounds = true, Cursor = Cursors.Cross };
        square.Background = new LinearGradientBrush([new GradientStop(Colors.White, 0), _hueStop], new Point(0, 0), new Point(1, 0));
        square.Children.Add(new Rectangle
        {
            Width = PaletteWidth, Height = PaletteHeight, IsHitTestVisible = false,
            Fill = new LinearGradientBrush(System.Windows.Media.Color.FromArgb(0, 0, 0, 0), Colors.Black, 90),
        });
        square.Children.Add(_dot);
        square.MouseLeftButtonDown += (_, e) =>
        {
            square.CaptureMouse();
            Pick(e.GetPosition(square));
        };
        square.MouseMove += (_, e) =>
        {
            if (square.IsMouseCaptured)
                Pick(e.GetPosition(square));
        };
        square.MouseLeftButtonUp += (_, _) => square.ReleaseMouseCapture();

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 6; i++)
            rainbow.GradientStops.Add(new GradientStop(ParseHsv(i * 60 % 360, 1, 1), i / 6.0));
        _hueSlider.ValueChanged += (_, _) =>
        {
            if (_updating)
                return;
            _hue = _hueSlider.Value;
            UseHsv();
        };

        var border = new Border
        {
            Padding = new Thickness(12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(4),
            Child = new StackPanel
            {
                Width = PaletteWidth,
                Children = { square, _hueSlider, new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = rainbow } },
            },
        };
        border.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        return border;
    }

    private void Pick(Point point)
    {
        _saturation = Math.Clamp(point.X / PaletteWidth, 0, 1);
        _brightness = 1 - Math.Clamp(point.Y / PaletteHeight, 0, 1);
        UseHsv();
    }

    private void UseHsv()
    {
        var color = WallpaperTemplate.ToHex(_hue, _saturation, _brightness);
        bool changed = color != Color;
        Color = color;
        Refresh();
        if (changed)
            ColorChanged?.Invoke(color);
    }

    private void Refresh()
    {
        _updating = true;
        _swatch.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Color));
        _code.Text = Color;
        _hueSlider.Value = _hue;
        _hueStop.Color = ParseHsv(_hue, 1, 1);
        Canvas.SetLeft(_dot, _saturation * PaletteWidth - _dot.Width / 2);
        Canvas.SetTop(_dot, (1 - _brightness) * PaletteHeight - _dot.Height / 2);
        _updating = false;
    }

    private static Color ParseHsv(double hue, double saturation, double brightness) =>
        (Color)ColorConverter.ConvertFromString(WallpaperTemplate.ToHex(hue, saturation, brightness));

    /// <param name="hueIfGray">Grays have no hue. Keeping the old one stops the palette from jumping to red.</param>
    private static (double Hue, double Saturation, double Brightness) ToHsv(Color color, double hueIfGray)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), range = max - Math.Min(r, Math.Min(g, b));
        if (range == 0)
            return (hueIfGray, 0, max);
        double hue = max == r ? (g - b) / range : max == g ? 2 + (b - r) / range : 4 + (r - g) / range;
        return ((hue * 60 + 360) % 360, range / max, max);
    }
}
