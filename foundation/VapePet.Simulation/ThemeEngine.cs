using System.Globalization;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public readonly record struct UiColor(byte R, byte G, byte B, byte A = 255)
{
    public static UiColor Hex(string value)
    {
        string text = value.TrimStart('#');
        if (text.Length is not (6 or 8) || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed)) throw new InvalidDataException("Invalid color " + value);
        return new((byte)(parsed >> (text.Length == 8 ? 24 : 16)), (byte)(parsed >> (text.Length == 8 ? 16 : 8)), (byte)(parsed >> (text.Length == 8 ? 8 : 0)), text.Length == 8 ? (byte)parsed : (byte)255);
    }
    public string Hex() => A == 255 ? $"#{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}{A:X2}";
    public UiColor Over(UiColor background) => A == 255 ? this : new((byte)((R * A + background.R * (255 - A)) / 255), (byte)((G * A + background.G * (255 - A)) / 255), (byte)((B * A + background.B * (255 - A)) / 255));
    public double Luminance()
    {
        static double Channel(byte value) { double c = value / 255d; return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
        return .2126 * Channel(R) + .7152 * Channel(G) + .0722 * Channel(B);
    }
    public double Contrast(UiColor other) { double a = Luminance(), b = other.Luminance(); return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05); }
}

public sealed class UiTheme
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Background { get; set; } = "#101216";
    public string Surface { get; set; } = "#1B1F26";
    public string SurfaceAlt { get; set; } = "#252B34";
    public string Text { get; set; } = "#F3F5F7";
    public string MutedText { get; set; } = "#B7C0CC";
    public string Accent { get; set; } = "#65D6C4";
    public string Hover { get; set; } = "#31404A";
    public string Selected { get; set; } = "#285D59";
    public string Border { get; set; } = "#46515F";
    public string Error { get; set; } = "#FF7B86";
    public float FontSize { get; set; } = 14;
    public float SmallFontSize { get; set; } = 11;
    public float Padding { get; set; } = 12;
    public float Radius { get; set; } = 10;
    public float ControlHeight { get; set; } = 36;
    public float WidgetOpacity { get; set; } = 1;
    public string FontFamily { get; set; } = "Foundation Bitmap 5x7";
    public UiTheme Clone() => JsonSerializer.Deserialize<UiTheme>(JsonSerializer.Serialize(this))!;
}

public sealed record ThemeValidation(bool Success, IReadOnlyList<string> Errors, double TextContrast, double AccentContrast);

public sealed class ThemeEngine
{
    private readonly Dictionary<string, UiTheme> themes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UiTheme> custom = new(StringComparer.Ordinal);
    public string CurrentId { get; private set; } = "minimal-dark";
    public ThemeEngine() { foreach (var theme in BuiltIn()) themes.Add(theme.Id, theme); }
    public UiTheme Current => Resolve(CurrentId);
    public IReadOnlyCollection<UiTheme> Catalog => themes.Values.Concat(custom.Values).ToArray();
    public UiTheme Resolve(string id) => custom.TryGetValue(id, out var user) ? user : themes.TryGetValue(id, out var theme) ? theme : throw new InvalidDataException("Unknown theme " + id);
    public ThemeValidation Validate(UiTheme theme)
    {
        var errors = new List<string>();
        if (theme.Version != 1 || theme.Id.Length is 0 or > 80 || theme.Name.Length is 0 or > 120) errors.Add("Theme identity invalid");
        var colors = new List<UiColor>();
        foreach (string value in new[] { theme.Background, theme.Surface, theme.SurfaceAlt, theme.Text, theme.MutedText, theme.Accent, theme.Hover, theme.Selected, theme.Border, theme.Error })
        {
            try { colors.Add(UiColor.Hex(value)); } catch (InvalidDataException) { errors.Add("Invalid color " + value); }
        }
        if (theme.FontSize is < 8 or > 48 || theme.SmallFontSize is < 7 or > 32 || theme.Padding is < 0 or > 64 || theme.Radius is < 0 or > 48 || theme.ControlHeight is < 20 or > 96 || theme.WidgetOpacity is < .1f or > 1) errors.Add("Theme metrics invalid");
        double text = 0, accent = 0;
        if (colors.Count == 10)
        {
            text = colors[3].Over(colors[0]).Contrast(colors[0]); accent = colors[5].Over(colors[1]).Contrast(colors[1]);
            if (text < 4.5) errors.Add("Text contrast below 4.5");
            if (accent < 3) errors.Add("Accent contrast below 3");
            if (colors[4].Over(colors[1]).Contrast(colors[1]) < 3) errors.Add("Muted text contrast below 3");
        }
        return new(errors.Count == 0, errors, text, accent);
    }
    public OperationResult Select(string id) { try { var validation = Validate(Resolve(id)); if (!validation.Success) return OperationResult.Fail(string.Join("; ", validation.Errors)); CurrentId = id; return OperationResult.Ok(); } catch (InvalidDataException ex) { return OperationResult.Fail(ex.Message); } }
    public OperationResult SaveCustom(UiTheme theme)
    {
        var validation = Validate(theme); if (!validation.Success) return OperationResult.Fail(string.Join("; ", validation.Errors));
        if (themes.ContainsKey(theme.Id) || theme.Id == "custom") return OperationResult.Fail("Custom theme requires a unique non-reserved ID");
        custom[theme.Id] = theme.Clone(); return OperationResult.Ok();
    }
    public OperationResult ResetCustom(string id) { if (!custom.Remove(id)) return OperationResult.Fail("Unknown custom theme"); if (CurrentId == id) CurrentId = "minimal-dark"; return OperationResult.Ok(); }
    public static IReadOnlyList<UiTheme> BuiltIn() =>
    [
        Theme("minimal-dark", "Minimal Dark", "#101216", "#1B1F26", "#252B34", "#F3F5F7", "#B7C0CC", "#65D6C4", "#31404A", "#285D59", "#46515F", 10),
        Theme("minimal-light", "Minimal Light", "#F4F5F7", "#FFFFFF", "#E9EDF2", "#1D2530", "#526171", "#087F72", "#DCE8ED", "#BFE4DD", "#A8B4C0", 8),
        Theme("graphite", "Graphite", "#25272A", "#34373B", "#41454A", "#F5F5F2", "#C8CBCF", "#E7B85C", "#50565C", "#675832", "#626970", 6),
        Theme("korean-street-art", "Korean Street Art", "#171320", "#292038", "#38284A", "#FFF4FC", "#E3C6ED", "#FF6DB1", "#513260", "#71365D", "#95649F", 14),
        Theme("cozy", "Cozy", "#2A211C", "#403229", "#554236", "#FFF4E4", "#E6CDB6", "#F2B879", "#664D3B", "#76533B", "#8B6C56", 16),
        Theme("retro", "Retro", "#14232A", "#20363B", "#2C4B4B", "#F4E8BD", "#C9C79D", "#EFCB68", "#3D5E58", "#596443", "#71806A", 2),
        Theme("neon", "Neon", "#080B17", "#11182A", "#19233B", "#F0F6FF", "#ACBBDD", "#39F3E2", "#26365A", "#124F58", "#40568B", 12),
        Theme("high-contrast", "High Contrast", "#000000", "#000000", "#181818", "#FFFFFF", "#FFFFFF", "#FFFF00", "#333300", "#444400", "#FFFFFF", 0)
    ];
    private static UiTheme Theme(string id, string name, string bg, string surface, string alt, string text, string muted, string accent, string hover, string selected, string border, float radius) => new()
    { Id = id, Name = name, Background = bg, Surface = surface, SurfaceAlt = alt, Text = text, MutedText = muted, Accent = accent, Hover = hover, Selected = selected, Border = border, Error = "#FF7B86", Radius = radius, WidgetOpacity = .98f };
}

public sealed class ThemeStore
{
    private readonly string path;
    public ThemeStore(string path) => this.path = Path.GetFullPath(path);
    public OperationResult Save(UiTheme theme)
    {
        try
        {
            var validation = new ThemeEngine().Validate(theme); if (!validation.Success) return OperationResult.Fail(string.Join("; ", validation.Errors));
            string json = JsonSerializer.Serialize(theme, new JsonSerializerOptions { WriteIndented = true });
            string? directory = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            { using (var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, 1024, true)) { writer.Write(json); writer.Flush(); } stream.Flush(true); }
            File.Move(path + ".tmp", path, true); return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OperationResult.Fail(ex.Message); }
    }
    public UiTheme? Load()
    {
        try
        {
            if (!File.Exists(path)) return null;
            try { return Read(path); } catch (JsonException) when (File.Exists(path + ".bak")) { return Read(path + ".bak"); }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException) { return null; }
    }
    private static UiTheme Read(string candidate)
    {
        if (new FileInfo(candidate).Length > 262144) throw new InvalidDataException("Theme file too large");
        var theme = JsonSerializer.Deserialize<UiTheme>(File.ReadAllText(candidate)) ?? throw new JsonException("Empty theme");
        var validation = new ThemeEngine().Validate(theme); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors));
        return theme;
    }
}
