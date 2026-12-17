using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace LiveWallpaper.App.Generator;

internal enum PropertyType { Number, Color, Boolean, Choice, Text, Image }

internal sealed record PropertyOption(string Value, string Label);

/// <summary>One adjustable setting, as described in template.json.</summary>
internal sealed record TemplateProperty
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";
    public PropertyType Type { get; init; }
    public JsonNode? Default { get; init; }
    public double Min { get; init; }
    public double Max { get; init; } = 100;
    public double Step { get; init; } = 1;
    public IReadOnlyList<PropertyOption> Options { get; init; } = [];

    /// <summary>An optional extra line of explanation.</summary>
    public string? Hint { get; init; }

    /// <summary>
    /// How "Randomize" treats it: false leaves it alone, [min, max] narrows a number to sensible values, and
    /// "dark" keeps a color dark. Optional.
    /// </summary>
    public JsonNode? Random { get; init; }
}

/// <summary>A wallpaper design with adjustable settings: a folder with an index.html and a template.json.</summary>
internal sealed partial record WallpaperTemplate
{
    public const string FileName = "template.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<TemplateProperty> Properties { get; init; } = [];

    [JsonIgnore] public string Folder { get; private init; } = "";

    /// <summary>The folder's name.</summary>
    [JsonIgnore] public string Id => Path.GetFileName(Folder);

    /// <exception cref="InvalidOperationException">With a message that says what is wrong with the template.</exception>
    public static WallpaperTemplate Load(string folder)
    {
        var file = Path.Combine(folder, FileName);
        if (!File.Exists(file) || !File.Exists(Path.Combine(folder, "index.html")))
            throw new InvalidOperationException($"it needs both an index.html and a {FileName}.");

        WallpaperTemplate template;
        try
        {
            template = JsonSerializer.Deserialize<WallpaperTemplate>(File.ReadAllText(file), Json)
                       ?? throw new InvalidOperationException($"{FileName} is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{FileName} can't be read: {ex.Message}");
        }

        var ids = new HashSet<string>();
        foreach (var property in template.Properties)
        {
            if (property.Id.Length == 0 || !ids.Add(property.Id))
                throw new InvalidOperationException($"every setting needs its own id, but \"{property.Id}\" is empty or used twice.");
            if (property.Type == PropertyType.Number && (property.Min >= property.Max || property.Step <= 0))
                throw new InvalidOperationException($"\"{property.Id}\" needs a min below its max, and a step above 0.");
            if (property.Type == PropertyType.Choice && property.Options.Count == 0)
                throw new InvalidOperationException($"\"{property.Id}\" is a choice without options.");
        }
        return template with { Folder = folder, Name = template.Name.Length > 0 ? template.Name : Path.GetFileName(folder) };
    }

    public JsonObject GetDefaults() => Clean(null);

    /// <summary>
    /// A complete set of valid values: what is missing or makes no sense is replaced by the default. Saved files can
    /// be edited by hand or come from someone else.
    /// </summary>
    public JsonObject Clean(JsonObject? values)
    {
        var result = new JsonObject();
        foreach (var property in Properties)
            result[property.Id] = Clean(property, values?[property.Id]) ?? Clean(property, property.Default) ?? Fallback(property);
        return result;
    }

    private static JsonNode? Clean(TemplateProperty property, JsonNode? node)
    {
        if (node is not JsonValue value)
            return null;
        switch (property.Type)
        {
            case PropertyType.Number:
                return value.TryGetValue(out double number) && double.IsFinite(number) ? Snap(property, number) : null;
            case PropertyType.Boolean:
                return value.TryGetValue(out bool flag) ? flag : null;
        }
        if (!value.TryGetValue(out string? text) || text is null)
            return null;
        return property.Type switch
        {
            PropertyType.Color => HexColor().IsMatch(text) ? text.ToLowerInvariant() : null,
            PropertyType.Choice => property.Options.Any(o => o.Value == text) ? text : null,
            _ => text,
        };
    }

    private static JsonNode Fallback(TemplateProperty property) => property.Type switch
    {
        PropertyType.Number => property.Min,
        PropertyType.Boolean => false,
        PropertyType.Color => "#ffffff",
        PropertyType.Choice => property.Options[0].Value,
        _ => "",
    };

    /// <summary>Keeps a number between min and max, and on a step.</summary>
    public static double Snap(TemplateProperty property, double value)
    {
        var steps = Math.Round((value - property.Min) / property.Step);
        // Rounding once more turns 0.30000000000000004 back into 0.3.
        return Math.Clamp(Math.Round(property.Min + steps * property.Step, 6), property.Min, property.Max);
    }

    /// <summary>Random values that still look reasonable. Text, images, and settings that opt out are kept.</summary>
    public JsonObject Randomize(JsonObject current)
    {
        var random = Random.Shared;
        var result = Clean(current);
        foreach (var property in Properties)
        {
            if (property.Random is JsonValue off && off.TryGetValue(out bool wanted) && !wanted)
                continue;
            switch (property.Type)
            {
                case PropertyType.Number:
                    var (min, max) = (property.Min, property.Max);
                    if (property.Random is JsonArray { Count: 2 } range)
                        (min, max) = (range[0]!.GetValue<double>(), range[1]!.GetValue<double>());
                    result[property.Id] = Snap(property, min + random.NextDouble() * (max - min));
                    break;
                case PropertyType.Color:
                    bool dark = property.Random is JsonValue kind && kind.TryGetValue(out string? word) && word == "dark";
                    result[property.Id] = dark
                        ? ToHex(random.Next(360), 0.3 + random.NextDouble() * 0.5, 0.04 + random.NextDouble() * 0.14)
                        : ToHex(random.Next(360), 0.4 + random.NextDouble() * 0.5, 0.75 + random.NextDouble() * 0.25);
                    break;
                case PropertyType.Boolean:
                    result[property.Id] = random.Next(2) == 0;
                    break;
                case PropertyType.Choice:
                    result[property.Id] = property.Options[random.Next(property.Options.Count)].Value;
                    break;
            }
        }
        return result;
    }

    /// <param name="hue">0 to 360.</param>
    /// <param name="saturation">0 to 1.</param>
    /// <param name="brightness">0 to 1.</param>
    public static string ToHex(double hue, double saturation, double brightness)
    {
        int Channel(int n)
        {
            double k = (n + hue / 60) % 6;
            return (int)Math.Round(255 * brightness * (1 - saturation * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))));
        }
        return string.Create(CultureInfo.InvariantCulture, $"#{Channel(5):x2}{Channel(3):x2}{Channel(1):x2}");
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    public static partial Regex HexColor();
}
