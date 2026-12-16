using System.IO.Compression;
using System.Text;

namespace VapePet.Simulation;

public sealed record RenderOperation(string ComponentId, UiComponentKind Kind, UiRect Bounds, UiRect HitArea,
    bool Interactive, bool Enabled, bool TextClipped, string Role);

public sealed class RenderFrame
{
    private readonly byte[] pixels;
    public int Width { get; }
    public int Height { get; }
    public UiColor Background { get; }
    public IReadOnlyList<RenderOperation> Operations { get; }
    public long RenderNanos { get; internal set; }
    public int VisibleOperations => Operations.Count;
    internal RenderFrame(int width, int height, UiColor background, byte[] pixels, IReadOnlyList<RenderOperation> operations)
    { Width = width; Height = height; Background = background; this.pixels = pixels; Operations = operations; }
    public RenderOperation? HitTest(UiPoint point) => Operations.LastOrDefault(x => x.Interactive && x.Enabled && x.HitArea.Contains(point));
    public UiColor Pixel(int x, int y)
    {
        if (x < 0 || y < 0 || x >= Width || y >= Height) throw new ArgumentOutOfRangeException();
        int offset = (y * Width + x) * 4; return new(pixels[offset], pixels[offset + 1], pixels[offset + 2], pixels[offset + 3]);
    }
    public int CountNonBackgroundPixels()
    {
        int count = 0; for (int i = 0; i < pixels.Length; i += 4) if (pixels[i] != Background.R || pixels[i + 1] != Background.G || pixels[i + 2] != Background.B) count++; return count;
    }
    public void SavePng(string path) => PngEncoder.Write(path, Width, Height, pixels);
}

public sealed class OfflineRenderer
{
    private sealed class Canvas
    {
        public readonly int Width, Height; public readonly byte[] Pixels; public readonly UiColor Background;
        public Canvas(int width, int height, UiColor background)
        { Width = width; Height = height; Background = background; Pixels = new byte[width * height * 4]; Fill(new(0, 0, width, height), background); }
        public void Fill(UiRect rect, UiColor color, UiRect? clip = null)
        {
            var area = rect.Intersect(clip ?? new(0, 0, Width, Height)); if (area.Width <= 0 || area.Height <= 0) return;
            int x0 = Math.Max(0, (int)Math.Floor(area.X)), y0 = Math.Max(0, (int)Math.Floor(area.Y));
            int x1 = Math.Min(Width, (int)Math.Ceiling(area.Right)), y1 = Math.Min(Height, (int)Math.Ceiling(area.Bottom));
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) Blend(x, y, color);
        }
        public void Border(UiRect rect, UiColor color, int thickness = 1, UiRect? clip = null)
        { Fill(new(rect.X, rect.Y, rect.Width, thickness), color, clip); Fill(new(rect.X, rect.Bottom - thickness, rect.Width, thickness), color, clip); Fill(new(rect.X, rect.Y, thickness, rect.Height), color, clip); Fill(new(rect.Right - thickness, rect.Y, thickness, rect.Height), color, clip); }
        public void Text(string text, UiRect rect, UiColor color, float scale, out bool clipped, UiRect? clip = null)
        {
            int fontScale = Math.Max(1, (int)Math.Round(scale)); int glyphWidth = 6 * fontScale, maxGlyphs = Math.Max(0, (int)(rect.Width / glyphWidth));
            string upper = text.ToUpperInvariant(); clipped = upper.Length > maxGlyphs;
            var target = rect.Intersect(clip ?? new(0, 0, Width, Height)); float y = rect.Y + Math.Max(0, (rect.Height - 7 * fontScale) / 2);
            for (int index = 0; index < Math.Min(upper.Length, maxGlyphs); index++) Glyph(upper[index], rect.X + index * glyphWidth, y, fontScale, color, target);
        }
        private void Glyph(char value, float x, float y, int scale, UiColor color, UiRect clip)
        {
            var rows = BitmapFont.Get(value);
            for (int row = 0; row < 7; row++) for (int column = 0; column < 5; column++) if ((rows[row] & (1 << (4 - column))) != 0)
                Fill(new(x + column * scale, y + row * scale, scale, scale), color, clip);
        }
        private void Blend(int x, int y, UiColor color)
        {
            int offset = (y * Width + x) * 4; if (color.A == 255) { Pixels[offset] = color.R; Pixels[offset + 1] = color.G; Pixels[offset + 2] = color.B; Pixels[offset + 3] = 255; return; }
            int alpha = color.A, inverse = 255 - alpha; Pixels[offset] = (byte)((color.R * alpha + Pixels[offset] * inverse) / 255);
            Pixels[offset + 1] = (byte)((color.G * alpha + Pixels[offset + 1] * inverse) / 255); Pixels[offset + 2] = (byte)((color.B * alpha + Pixels[offset + 2] * inverse) / 255); Pixels[offset + 3] = 255;
        }
    }

    public RenderFrame Render(UiDocument source, UiTheme theme, DpiLevel dpi = DpiLevel.Dpi100, Func<string, string>? translate = null)
    {
        var validation = new ThemeEngine().Validate(theme); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors));
        float scale = DpiScale.Of(dpi); int width = Math.Max(1, (int)Math.Round(source.Width * scale)), height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var background = UiColor.Hex(theme.Background); var canvas = new Canvas(width, height, background); var operations = new List<RenderOperation>();
        var document = new UiDocument { Id = source.Id, Width = source.Width, Height = source.Height, Roots = source.Roots.Select(x => x.Clone()).ToList() };
        var layout = new LayoutManager();
        foreach (var root in document.Roots) layout.Arrange(root, new(root.X, root.Y, root.Width, root.Height));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var root in document.Roots.OrderBy(x => x.ZIndex)) Draw(root, canvas, operations, theme, scale, translate ?? (x => x), new(0, 0, width, height));
        watch.Stop(); return new RenderFrame(width, height, background, canvas.Pixels, operations) { RenderNanos = watch.ElapsedTicks * 100 };
    }

    private static void Draw(UiComponent component, Canvas canvas, List<RenderOperation> operations, UiTheme theme, float scale,
        Func<string, string> translate, UiRect viewport)
    {
        if (!component.Visible) return;
        var bounds = new UiRect(component.X * scale, component.Y * scale, component.Width * scale, component.Height * scale);
        if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Intersects(viewport)) return;
        viewport = bounds.Intersect(viewport); var background = UiColor.Hex(theme.Background).Over(canvas.Background); var surface = UiColor.Hex(theme.Surface).Over(background);
        var alt = UiColor.Hex(theme.SurfaceAlt).Over(background); var text = UiColor.Hex(theme.Text).Over(surface); var muted = UiColor.Hex(theme.MutedText).Over(surface);
        var accent = UiColor.Hex(theme.Accent).Over(surface); var border = UiColor.Hex(theme.Border).Over(surface); var selected = UiColor.Hex(theme.Selected).Over(surface);
        bool interactive = component.Interactive || component.Kind is UiComponentKind.Button or UiComponentKind.Toggle or UiComponentKind.Tabs or UiComponentKind.Input or
            UiComponentKind.Slider or UiComponentKind.Dropdown or UiComponentKind.ContextMenu or UiComponentKind.Search;
        string label = component.TextKey.Length > 0 ? translate(component.TextKey) : component.Value;
        string secondary = component.SecondaryTextKey.Length > 0 ? translate(component.SecondaryTextKey) : "";
        float padding = Math.Min(theme.Padding * scale, bounds.Width / 4), fontScale = scale * theme.FontSize / 14f;
        bool clipped = false;
        switch (component.Kind)
        {
            case UiComponentKind.Card:
            case UiComponentKind.FloatingPanel:
                canvas.Fill(bounds, new(surface.R, surface.G, surface.B, (byte)(255 * theme.WidgetOpacity)), viewport); canvas.Border(bounds, border, Math.Max(1, (int)scale), viewport);
                if (label.Length > 0) canvas.Text(label, new(bounds.X + padding, bounds.Y + 3 * scale, Math.Max(0, bounds.Width - 2 * padding), Math.Min(24 * scale, bounds.Height / 3)), text, fontScale, out clipped, viewport);
                if (secondary.Length > 0) { canvas.Text(secondary, new(bounds.X + padding, bounds.Y + 24 * scale, Math.Max(0, bounds.Width - 2 * padding), 18 * scale), muted, fontScale * .85f, out bool secondaryClip, viewport); clipped |= secondaryClip; }
                break;
            case UiComponentKind.Button:
                canvas.Fill(bounds, component.Selected ? selected : alt, viewport); canvas.Border(bounds, component.Enabled ? accent : border, Math.Max(1, (int)scale), viewport);
                canvas.Text(label, Inset(bounds, padding), component.Enabled ? text : muted, fontScale, out clipped, viewport); break;
            case UiComponentKind.Toggle:
                canvas.Fill(new(bounds.X, bounds.Y + bounds.Height * .25f, bounds.Height * .8f, bounds.Height * .5f), component.Selected ? accent : alt, viewport);
                canvas.Fill(new(bounds.X + (component.Selected ? bounds.Height * .43f : 2 * scale), bounds.Y + bounds.Height * .31f, bounds.Height * .36f, bounds.Height * .36f), text, viewport);
                canvas.Text(label, new(bounds.X + bounds.Height, bounds.Y, Math.Max(0, bounds.Width - bounds.Height), bounds.Height), text, fontScale, out clipped, viewport); break;
            case UiComponentKind.Slider:
                canvas.Fill(new(bounds.X, bounds.Y + bounds.Height * .45f, bounds.Width, Math.Max(2, 4 * scale)), alt, viewport);
                double ratio = component.Maximum == component.Minimum ? 0 : Math.Clamp((component.Number - component.Minimum) / (component.Maximum - component.Minimum), 0, 1);
                canvas.Fill(new(bounds.X, bounds.Y + bounds.Height * .45f, (float)(bounds.Width * ratio), Math.Max(2, 4 * scale)), accent, viewport);
                canvas.Fill(new(bounds.X + (float)(bounds.Width * ratio) - 3 * scale, bounds.Y + bounds.Height * .25f, 6 * scale, bounds.Height * .5f), text, viewport); break;
            case UiComponentKind.Indicator:
                canvas.Fill(bounds, alt, viewport); canvas.Fill(new(bounds.X, bounds.Bottom - Math.Max(2, bounds.Height * (float)Math.Clamp(component.Number / Math.Max(1, component.Maximum), 0, 1)), bounds.Width, Math.Max(2, bounds.Height * (float)Math.Clamp(component.Number / Math.Max(1, component.Maximum), 0, 1))), component.Selected ? accent : border, viewport);
                if (label.Length > 0) canvas.Text(label, Inset(bounds, padding / 2), text, fontScale * .8f, out clipped, viewport); break;
            case UiComponentKind.Chart:
                canvas.Fill(bounds, surface, viewport); canvas.Border(bounds, border, 1, viewport); DrawChart(canvas, bounds, component, accent, alt, viewport); break;
            case UiComponentKind.Tabs:
            {
                int count = Math.Max(1, component.Items.Count); float tabWidth = bounds.Width / count;
                for (int i = 0; i < component.Items.Count; i++) { var tab = new UiRect(bounds.X + i * tabWidth, bounds.Y, tabWidth, bounds.Height); canvas.Fill(tab, i == (int)component.Number ? selected : alt, viewport); canvas.Text(translate(component.Items[i]), Inset(tab, 3 * scale), text, fontScale * .85f, out bool tabClip, viewport); clipped |= tabClip; }
                break;
            }
            case UiComponentKind.List:
            case UiComponentKind.Table:
            case UiComponentKind.Dropdown:
            case UiComponentKind.ContextMenu:
                canvas.Fill(bounds, surface, viewport); canvas.Border(bounds, border, 1, viewport);
                var items = component.Items.Count > 0 ? component.Items : label.Length > 0 ? [label] : [secondary];
                float rowHeight = Math.Min(24 * scale, Math.Max(18 * scale, bounds.Height / Math.Max(1, items.Count)));
                for (int i = 0; i < items.Count && (i + 1) * rowHeight <= bounds.Height + .001f; i++)
                { var row = new UiRect(bounds.X, bounds.Y + i * rowHeight, bounds.Width, rowHeight); if (i == (int)component.Number) canvas.Fill(row, selected, viewport); canvas.Text(translate(items[i]), Inset(row, padding / 2), text, fontScale * .85f, out bool itemClip, viewport); clipped |= itemClip; if (component.Kind == UiComponentKind.Table) canvas.Border(row, border, 1, viewport); }
                break;
            case UiComponentKind.Scroll:
                canvas.Fill(bounds, surface, viewport); canvas.Fill(new(bounds.Right - 6 * scale, bounds.Y, 6 * scale, bounds.Height), alt, viewport); canvas.Fill(new(bounds.Right - 6 * scale, bounds.Y + (float)(component.Number / Math.Max(1, component.Maximum) * bounds.Height * .6f), 6 * scale, bounds.Height * .4f), accent, viewport);
                canvas.Text(label, Inset(bounds, padding), text, fontScale, out clipped, viewport); break;
            case UiComponentKind.Input:
            case UiComponentKind.Search:
                canvas.Fill(bounds, alt, viewport); canvas.Border(bounds, accent, Math.Max(1, (int)scale), viewport); canvas.Text(label.Length > 0 ? label : secondary, Inset(bounds, padding), label.Length > 0 ? text : muted, fontScale, out clipped, viewport); break;
            case UiComponentKind.Label:
                canvas.Text(label, bounds, text, fontScale, out clipped, viewport); break;
            case UiComponentKind.Image:
                canvas.Fill(bounds, alt, viewport); canvas.Border(bounds, border, 1, viewport); canvas.Fill(new(bounds.X + bounds.Width * .2f, bounds.Y + bounds.Height * .2f, bounds.Width * .6f, bounds.Height * .6f), accent, viewport); break;
            case UiComponentKind.Horizontal:
            case UiComponentKind.Vertical:
            case UiComponentKind.Grid:
                break;
        }
        operations.Add(new(component.Id, component.Kind, viewport, viewport, interactive && component.Enabled, component.Enabled, clipped, component.Role));
        foreach (var child in component.Children.OrderBy(x => x.ZIndex)) Draw(child, canvas, operations, theme, scale, translate, viewport);
    }

    private static UiRect Inset(UiRect rect, float padding) => new(rect.X + padding, rect.Y, Math.Max(0, rect.Width - 2 * padding), rect.Height);
    private static void DrawChart(Canvas canvas, UiRect bounds, UiComponent component, UiColor accent, UiColor alt, UiRect viewport)
    {
        var values = component.Items.Select(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double value) ? value : 0).ToArray();
        if (values.Length == 0) values = [component.Number, component.Number * .7, component.Number * .9, component.Number * .4];
        float width = bounds.Width / values.Length;
        for (int i = 0; i < values.Length; i++) { float height = bounds.Height * (float)Math.Clamp(values[i] / Math.Max(1, component.Maximum), .03, 1); canvas.Fill(new(bounds.X + i * width + 2, bounds.Bottom - height, Math.Max(1, width - 4), height), i % 2 == 0 ? accent : alt, viewport); }
    }
}

internal static class BitmapFont
{
    private static readonly Dictionary<char, byte[]> Glyphs = new();
    static BitmapFont()
    {
        Add("ABCDEFGHIJKLMNOPQRSTUVWXYZ", new[]
        {
            "01110 10001 10001 11111 10001 10001 10001", "11110 10001 10001 11110 10001 10001 11110", "01111 10000 10000 10000 10000 10000 01111",
            "11110 10001 10001 10001 10001 10001 11110", "11111 10000 10000 11110 10000 10000 11111", "11111 10000 10000 11110 10000 10000 10000",
            "01111 10000 10000 10111 10001 10001 01111", "10001 10001 10001 11111 10001 10001 10001", "11111 00100 00100 00100 00100 00100 11111",
            "00111 00010 00010 00010 10010 10010 01100", "10001 10010 10100 11000 10100 10010 10001", "10000 10000 10000 10000 10000 10000 11111",
            "10001 11011 10101 10101 10001 10001 10001", "10001 11001 10101 10011 10001 10001 10001", "01110 10001 10001 10001 10001 10001 01110",
            "11110 10001 10001 11110 10000 10000 10000", "01110 10001 10001 10001 10101 10010 01101", "11110 10001 10001 11110 10100 10010 10001",
            "01111 10000 10000 01110 00001 00001 11110", "11111 00100 00100 00100 00100 00100 00100", "10001 10001 10001 10001 10001 10001 01110",
            "10001 10001 10001 10001 10001 01010 00100", "10001 10001 10001 10101 10101 10101 01010", "10001 10001 01010 00100 01010 10001 10001",
            "10001 10001 01010 00100 00100 00100 00100", "11111 00001 00010 00100 01000 10000 11111"
        });
        Add("0123456789", new[]
        {
            "01110 10001 10011 10101 11001 10001 01110", "00100 01100 00100 00100 00100 00100 01110", "01110 10001 00001 00010 00100 01000 11111",
            "11110 00001 00001 01110 00001 00001 11110", "00010 00110 01010 10010 11111 00010 00010", "11111 10000 10000 11110 00001 00001 11110",
            "01110 10000 10000 11110 10001 10001 01110", "11111 00001 00010 00100 01000 01000 01000", "01110 10001 10001 01110 10001 10001 01110",
            "01110 10001 10001 01111 00001 00001 01110"
        });
        Add("АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯ", new[]
        {
            "01110 10001 10001 11111 10001 10001 10001", "11111 10000 10000 11110 10001 10001 11110", "11110 10001 10001 11110 10001 10001 11110",
            "11111 10000 10000 10000 10000 10000 10000", "01110 10001 10001 10001 10001 11011 10001", "11111 10000 10000 11110 10000 10000 11111",
            "11111 10000 10000 11110 10000 10000 11111", "10101 10101 01110 00100 01110 10101 10101", "01110 00001 00001 01110 00001 00001 11110",
            "10001 10011 10101 11001 10001 10001 10001", "10001 10011 10101 11001 10001 10001 10001", "10001 10010 10100 11000 10100 10010 10001",
            "00110 01001 10001 10001 10001 10001 10001", "10001 11011 10101 10101 10001 10001 10001", "10001 10001 10001 11111 10001 10001 10001",
            "01110 10001 10001 10001 10001 10001 01110", "11111 10001 10001 10001 10001 10001 10001", "11110 10001 10001 11110 10000 10000 10000",
            "01111 10000 10000 10000 10000 10000 01111", "11111 00100 00100 00100 00100 00100 00100", "10001 10001 01010 00100 00100 00100 00100",
            "01110 10101 10101 10101 01110 00100 00100", "10001 10001 01010 00100 01010 10001 10001", "10001 10001 10001 10001 10001 11111 00001",
            "10001 10001 10001 01111 00001 00001 00001", "10001 10001 10001 10001 10001 10001 11111", "10001 10001 10001 10001 10001 10001 11111 00001 00001",
            "11000 01000 01000 01110 01001 01001 01110", "10001 10001 10001 11101 10011 10011 11101", "10000 10000 10000 11110 10001 10001 11110",
            "11110 00001 00001 01111 00001 00001 11110", "10010 10101 10101 11101 10101 10101 10010", "11110 10001 10001 01110 00100 01010 10001"
        });
        Add(" -_:./%+!?()[]#=,*", new[]
        {
            "00000 00000 00000 00000 00000 00000 00000", "00000 00000 00000 00000 00000 11111 00000", "00000 00000 11111 00000 11111 00000 00000", "00100 00100 00100 00100 00100 00000 00100",
            "00001 00010 00010 00100 01000 01000 10000", "01110 10001 10001 10001 10001 10001 01110", "11001 11010 00010 00100 01000 01011 10011", "01010 01010 11111 01010 11111 01010 01010",
            "00100 00100 00100 00100 00100 00000 00100", "01110 10001 00001 00010 00100 00000 00100", "00010 00100 01000 01000 01000 00100 00010", "01000 00100 00010 00010 00010 00100 01000",
            "01110 10000 10000 10000 10000 10000 01110", "01110 00001 00001 00001 00001 00001 01110", "10101 01110 11111 01110 10101 00100 00100", "00000 00000 00000 11111 00000 11111 00000",
            "00000 00000 00000 00000 00000 00100 01000", "00000 00000 00000 00000 00000 00100 00100"
        });
    }
    public static byte[] Get(char value) => Glyphs.TryGetValue(value, out var glyph) ? glyph : Glyphs['?'];
    private static void Add(string chars, IReadOnlyList<string> rows)
    {
        if (rows.Count != chars.Length) throw new InvalidOperationException($"Font mismatch {chars.Length} != {rows.Count}");
        for (int i = 0; i < chars.Length; i++) Glyphs[chars[i]] = rows[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => Convert.ToByte(x, 2)).ToArray();
    }
}
