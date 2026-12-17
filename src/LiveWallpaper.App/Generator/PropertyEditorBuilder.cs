using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LiveWallpaper.App.Windows;

namespace LiveWallpaper.App.Generator;

/// <summary>Builds the settings panel of a template from its template.json: one control per setting.</summary>
/// <param name="changed">Called with the id and new value whenever the user changes something.</param>
/// <param name="pickImage">Asks for a picture. Returns the value to store, or null if the user cancelled.</param>
internal sealed class PropertyEditorBuilder(Action<string, JsonNode> changed, Func<string?> pickImage)
{
    public UIElement Build(WallpaperTemplate template, JsonObject values)
    {
        var panel = new StackPanel();
        foreach (var property in template.Properties)
        {
            var editor = Build(property, values[property.Id]!);
            editor.Margin = new Thickness(0, 4, 0, 0);
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            if (property.Type != PropertyType.Boolean) // a check box carries its own label
                group.Children.Add(new TextBlock { Text = property.Label });
            group.Children.Add(editor);
            if (property.Hint is { Length: > 0 })
                group.Children.Add(new TextBlock { Text = property.Hint, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            panel.Children.Add(group);
        }
        return panel;
    }

    private FrameworkElement Build(TemplateProperty property, JsonNode value)
    {
        var (editor, named) = property.Type switch
        {
            PropertyType.Number => BuildNumber(property, value.GetValue<double>()),
            PropertyType.Color => BuildColor(property, value.GetValue<string>()),
            PropertyType.Boolean => BuildBoolean(property, value.GetValue<bool>()),
            PropertyType.Choice => BuildChoice(property, value.GetValue<string>()),
            PropertyType.Image => BuildImage(property, value.GetValue<string>()),
            _ => BuildText(property, value.GetValue<string>()),
        };
        AutomationProperties.SetName(named, property.Label); // for screen readers
        return editor;
    }

    /// <summary>A slider, with a box to type an exact value.</summary>
    private (FrameworkElement, FrameworkElement) BuildNumber(TemplateProperty property, double value)
    {
        var slider = new Slider
        {
            Minimum = property.Min, Maximum = property.Max, Value = value, VerticalAlignment = VerticalAlignment.Center,
            SmallChange = property.Step, LargeChange = Math.Max(property.Step, (property.Max - property.Min) / 10),
        };
        var box = new TextBox { Width = 64, Margin = new Thickness(8, 0, 0, 0), Text = Format(value) };
        AutomationProperties.SetName(box, $"{property.Label}: value");
        DockPanel.SetDock(box, Dock.Right);

        double current = value;
        void Set(double wanted)
        {
            double snapped = WallpaperTemplate.Snap(property, wanted);
            bool isNew = snapped != current;
            current = snapped;
            slider.Value = snapped;
            box.Text = Format(snapped);
            if (isNew)
                changed(property.Id, snapped);
        }
        void UseText()
        {
            bool isNumber = double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double typed) && double.IsFinite(typed);
            Set(isNumber ? typed : current);
        }
        slider.ValueChanged += (_, e) => Set(e.NewValue);
        box.LostKeyboardFocus += (_, _) => UseText();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                UseText();
        };
        return (new DockPanel { Children = { box, slider } }, slider);

        static string Format(double number) => number.ToString("0.######", CultureInfo.CurrentCulture);
    }

    private (FrameworkElement, FrameworkElement) BuildColor(TemplateProperty property, string value)
    {
        var picker = new ColorPicker(property.Label);
        picker.Show(value);
        picker.ColorChanged += color => changed(property.Id, color);
        return (picker, picker);
    }

    private (FrameworkElement, FrameworkElement) BuildBoolean(TemplateProperty property, bool value)
    {
        var box = new CheckBox { Content = property.Label, IsChecked = value };
        box.Checked += (_, _) => changed(property.Id, true);
        box.Unchecked += (_, _) => changed(property.Id, false);
        return (box, box);
    }

    private (FrameworkElement, FrameworkElement) BuildChoice(TemplateProperty property, string value)
    {
        var list = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = property.Options, DisplayMemberPath = nameof(PropertyOption.Label), SelectedValuePath = nameof(PropertyOption.Value),
            SelectedValue = value,
        };
        list.SelectionChanged += (_, _) => changed(property.Id, (string)list.SelectedValue);
        return (list, list);
    }

    private (FrameworkElement, FrameworkElement) BuildText(TemplateProperty property, string value)
    {
        var box = new TextBox { Text = value };
        box.TextChanged += (_, _) => changed(property.Id, box.Text);
        return (box, box);
    }

    private (FrameworkElement, FrameworkElement) BuildImage(TemplateProperty property, string value)
    {
        var choose = new Button { Content = "Choose picture..." };
        var clear = new Button { Content = "Clear", Margin = new Thickness(8, 0, 0, 0), IsEnabled = value.Length > 0 };
        AutomationProperties.SetName(clear, $"{property.Label}: clear");
        choose.Click += (_, _) =>
        {
            if (pickImage() is not { } image)
                return;
            clear.IsEnabled = true;
            changed(property.Id, image);
        };
        clear.Click += (_, _) =>
        {
            clear.IsEnabled = false;
            changed(property.Id, "");
        };
        return (new StackPanel { Orientation = Orientation.Horizontal, Children = { choose, clear } }, choose);
    }
}
