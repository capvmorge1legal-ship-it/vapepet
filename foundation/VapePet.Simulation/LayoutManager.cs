using System.Text.Json;

namespace VapePet.Simulation;

public readonly record struct UiPoint(float X, float Y);
public readonly record struct UiSize(float Width, float Height);
public readonly record struct UiRect(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public UiPoint Center => new(X + Width / 2, Y + Height / 2);
    public bool Contains(UiPoint point) => Width > 0 && Height > 0 && point.X >= X && point.Y >= Y && point.X < Right && point.Y < Bottom;
    public bool Intersects(UiRect other) => X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
    public UiRect Intersect(UiRect other)
    {
        float x = Math.Max(X, other.X), y = Math.Max(Y, other.Y), right = Math.Min(Right, other.Right), bottom = Math.Min(Bottom, other.Bottom);
        return new(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }
    public UiRect Scale(float scale) => new(X * scale, Y * scale, Width * scale, Height * scale);
    public override string ToString() => $"{X:0.##},{Y:0.##},{Width:0.##},{Height:0.##}";
}

public sealed record MonitorGeometry(string Id, UiRect Bounds, bool Primary, float Dpi = 1);
public sealed record VirtualDesktop(IReadOnlyList<MonitorGeometry> Monitors)
{
    public static VirtualDesktop Single(int width = 1920, int height = 1080, float dpi = 1) => new([new("synthetic-primary", new(0, 0, width, height), true, dpi)]);
    public UiRect Primary => Monitors.FirstOrDefault(x => x.Primary)?.Bounds ?? Monitors.FirstOrDefault()?.Bounds ?? new(0, 0, 1920, 1080);
    public MonitorGeometry MonitorAt(UiPoint point) => Monitors.FirstOrDefault(x => x.Bounds.Contains(point)) ??
        Monitors.OrderBy(x => DistanceSquared(x.Bounds, point)).First();
    public UiRect Constrain(UiRect requested)
    {
        var monitor = MonitorAt(requested.Center).Bounds;
        float width = Math.Min(requested.Width, monitor.Width), height = Math.Min(requested.Height, monitor.Height);
        float x = Math.Clamp(requested.X, monitor.X, monitor.Right - width), y = Math.Clamp(requested.Y, monitor.Y, monitor.Bottom - height);
        return new(x, y, width, height);
    }
    private static float DistanceSquared(UiRect rect, UiPoint point)
    {
        float x = Math.Clamp(point.X, rect.X, rect.Right), y = Math.Clamp(point.Y, rect.Y, rect.Bottom);
        return (point.X - x) * (point.X - x) + (point.Y - y) * (point.Y - y);
    }
}

public enum DpiLevel { Dpi100 = 100, Dpi125 = 125, Dpi150 = 150, Dpi175 = 175, Dpi200 = 200 }
public static class DpiScale
{
    public static float Of(DpiLevel level) => (float)level / 100f;
    public static readonly DpiLevel[] All = [DpiLevel.Dpi100, DpiLevel.Dpi125, DpiLevel.Dpi150, DpiLevel.Dpi175, DpiLevel.Dpi200];
}

public sealed record WidgetLayoutEntry(string Id, UiRect Bounds, bool Visible, bool Pinned);
public sealed record LayoutDocument(int Version, IReadOnlyList<MonitorGeometry> Monitors, IReadOnlyList<WidgetLayoutEntry> Widgets);

public sealed class LayoutManager
{
    public VirtualDesktop Desktop { get; private set; }
    private readonly Dictionary<string, WidgetLayoutEntry> widgets = new(StringComparer.Ordinal);
    public LayoutManager(VirtualDesktop? desktop = null) => Desktop = desktop ?? VirtualDesktop.Single();
    public IReadOnlyCollection<WidgetLayoutEntry> Widgets => widgets.Values;

    public void Arrange(UiComponent root, UiRect available)
    {
        root.X = available.X; root.Y = available.Y;
        root.Width = Math.Clamp(available.Width, root.MinWidth, root.MaxWidth);
        root.Height = Math.Clamp(available.Height, root.MinHeight, root.MaxHeight);
        if (root.Children.Count == 0) return;
        var inner = new UiRect(root.X + root.Padding, root.Y + root.Padding, Math.Max(0, root.Width - 2 * root.Padding), Math.Max(0, root.Height - 2 * root.Padding));
        switch (root.Kind)
        {
            case UiComponentKind.Horizontal:
            {
                float width = (inner.Width - root.Gap * (root.Children.Count - 1)) / root.Children.Count;
                for (int i = 0; i < root.Children.Count; i++) Arrange(root.Children[i], new(inner.X + i * (width + root.Gap), inner.Y, width, inner.Height));
                break;
            }
            case UiComponentKind.Vertical:
            {
                float height = (inner.Height - root.Gap * (root.Children.Count - 1)) / root.Children.Count;
                for (int i = 0; i < root.Children.Count; i++) Arrange(root.Children[i], new(inner.X, inner.Y + i * (height + root.Gap), inner.Width, height));
                break;
            }
            case UiComponentKind.Grid:
            {
                int columns = Math.Min(root.GridColumns, root.Children.Count), rows = (root.Children.Count + columns - 1) / columns;
                float width = (inner.Width - root.Gap * (columns - 1)) / columns, height = (inner.Height - root.Gap * (rows - 1)) / rows;
                for (int i = 0; i < root.Children.Count; i++)
                {
                    int row = i / columns, column = i % columns;
                    Arrange(root.Children[i], new(inner.X + column * (width + root.Gap), inner.Y + row * (height + root.Gap), width, height));
                }
                break;
            }
            default:
                foreach (var child in root.Children)
                {
                    var requested = new UiRect(root.X + child.X, root.Y + child.Y, Math.Clamp(child.Width, child.MinWidth, child.MaxWidth), Math.Clamp(child.Height, child.MinHeight, child.MaxHeight));
                    child.X = requested.X; child.Y = requested.Y; child.Width = requested.Width; child.Height = requested.Height;
                    if (child.Children.Count > 0) ArrangeChildrenAbsolute(child);
                }
                break;
        }
    }

    private static void ArrangeChildrenAbsolute(UiComponent root)
    {
        foreach (var child in root.Children)
        {
            child.X += root.X; child.Y += root.Y;
            if (child.Children.Count > 0) ArrangeChildrenAbsolute(child);
        }
    }

    public void Register(string id, UiRect requested, bool visible = true, bool pinned = false) => widgets[id] = new(id, Desktop.Constrain(requested), visible, pinned);
    public UiRect Move(string id, UiPoint origin, bool honorPinned = true)
    {
        if (!widgets.TryGetValue(id, out var item)) throw new InvalidDataException("Unknown widget layout " + id);
        var updated = item with { Bounds = honorPinned && item.Pinned ? item.Bounds : Desktop.Constrain(item.Bounds with { X = origin.X, Y = origin.Y }) };
        widgets[id] = updated; return updated.Bounds;
    }
    public UiRect Resize(string id, UiSize size)
    {
        if (!widgets.TryGetValue(id, out var item)) throw new InvalidDataException("Unknown widget layout " + id);
        var updated = item with { Bounds = Desktop.Constrain(item.Bounds with { Width = Math.Max(80, size.Width), Height = Math.Max(48, size.Height) }) };
        widgets[id] = updated; return updated.Bounds;
    }
    public void Unregister(string id) => widgets.Remove(id);
    public void SetPinned(string id, bool pinned) { if (widgets.TryGetValue(id, out var item)) widgets[id] = item with { Pinned = pinned }; }
    public void SetVisible(string id, bool visible) { if (widgets.TryGetValue(id, out var item)) widgets[id] = item with { Visible = visible }; }
    public void UpdateDesktop(VirtualDesktop desktop)
    {
        if (desktop.Monitors.Count == 0 || desktop.Monitors.Any(x => x.Bounds.Width <= 0 || x.Bounds.Height <= 0)) throw new InvalidDataException("Invalid synthetic monitor geometry");
        Desktop = desktop;
        foreach (var pair in widgets.ToArray()) widgets[pair.Key] = pair.Value with { Bounds = Desktop.Constrain(pair.Value.Bounds) };
    }
    public LayoutDocument Capture() => new(1, Desktop.Monitors, widgets.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray());
    public string Export() => JsonSerializer.Serialize(Capture(), new JsonSerializerOptions { WriteIndented = true });
    public void Restore(LayoutDocument document)
    {
        if (document.Version != 1 || document.Monitors.Count == 0 || document.Widgets.Count > 256 || document.Widgets.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != document.Widgets.Count) throw new InvalidDataException("Layout document invalid");
        UpdateDesktop(new VirtualDesktop(document.Monitors));
        widgets.Clear();
        foreach (var item in document.Widgets)
        {
            if (item.Id.Length is 0 or > 100 || !float.IsFinite(item.Bounds.Width) || !float.IsFinite(item.Bounds.Height) || item.Bounds.Width <= 0 || item.Bounds.Height <= 0) throw new InvalidDataException("Widget layout invalid");
            widgets[item.Id] = item with { Bounds = Desktop.Constrain(item.Bounds) };
        }
    }
    public void Restore(string json)
    {
        if (json.Length > 1_048_576) throw new InvalidDataException("Layout file too large");
        Restore(JsonSerializer.Deserialize<LayoutDocument>(json) ?? throw new InvalidDataException("Empty layout"));
    }
}
