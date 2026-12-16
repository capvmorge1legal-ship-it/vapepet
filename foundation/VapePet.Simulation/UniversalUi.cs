using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VapePet.Core;

namespace VapePet.Simulation;

public enum UiComponentKind
{
    Button, Toggle, Tabs, List, Card, Input, Slider, Dropdown, Chart, Indicator, Table, ContextMenu, Scroll, Search,
    Horizontal, Vertical, Grid, FloatingPanel, Label, Image
}

public enum UiValueKind { String, Number, Boolean, Strings }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UiCommandType { None, SkillInvoke, NaturalCommand, WidgetToggle, WidgetMove, WidgetResize, SelectSection, SetTheme, SetLanguage, NotificationRead, NotificationDelete, QuickAction }

public sealed record UiCommand(string Id, UiCommandType Type, string Argument = "", Dictionary<string, string>? Parameters = null)
{
    public bool Validate() => Id.Length is > 0 and <= 100 && Enum.IsDefined(Type) && Argument.Length <= 500 &&
        (Parameters is null || Parameters.Count <= 16 && Parameters.All(x => x.Key.Length <= 80 && x.Value.Length <= 2000));
}

public sealed class UiComponent
{
    public string Id { get; set; } = "";
    public UiComponentKind Kind { get; set; } = UiComponentKind.Card;
    public string TextKey { get; set; } = "";
    public string SecondaryTextKey { get; set; } = "";
    public string Binding { get; set; } = "";
    public string Value { get; set; } = "";
    public UiValueKind ValueKind { get; set; } = UiValueKind.String;
    public List<string> Items { get; set; } = [];
    public double Number { get; set; }
    public double Minimum { get; set; }
    public double Maximum { get; set; } = 100;
    public bool Selected { get; set; }
    public bool Visible { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool Interactive { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; } = 160;
    public float Height { get; set; } = 40;
    public float MinWidth { get; set; } = 24;
    public float MinHeight { get; set; } = 20;
    public float MaxWidth { get; set; } = 4096;
    public float MaxHeight { get; set; } = 4096;
    public float Padding { get; set; } = 8;
    public float Gap { get; set; } = 8;
    public int GridColumns { get; set; } = 2;
    public int ZIndex { get; set; }
    public string Role { get; set; } = "";
    public UiCommand? Command { get; set; }
    public List<UiComponent> Children { get; set; } = [];
    [JsonIgnore] public long Revision { get; internal set; } = 1;

    public UiComponent Clone() => JsonSerializer.Deserialize<UiComponent>(JsonSerializer.Serialize(this)) ?? throw new InvalidDataException("UI clone failed");
}

public sealed class UiStateStore
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UiValueKind> kinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> revisions = new(StringComparer.Ordinal);
    public long Revision { get; private set; }
    public IReadOnlyDictionary<string, long> Revisions => revisions;

    public void Set(string key, string value, UiValueKind kind = UiValueKind.String)
    {
        ValidateKey(key);
        if (values.TryGetValue(key, out var old) && old == value && kinds[key] == kind) return;
        values[key] = value; kinds[key] = kind; revisions[key] = ++Revision;
    }
    public void Set(string key, double value) => Set(key, value.ToString("R", CultureInfo.InvariantCulture), UiValueKind.Number);
    public void Set(string key, bool value) => Set(key, value ? "true" : "false", UiValueKind.Boolean);
    public void Set(string key, IEnumerable<string> value) => Set(key, JsonSerializer.Serialize(value), UiValueKind.Strings);
    public string Get(string key) => values.TryGetValue(key, out var value) ? value : "";
    public double Number(string key) => double.TryParse(Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    public bool Boolean(string key) => Get(key) == "true";
    public IReadOnlyList<string> Strings(string key) => values.ContainsKey(key) ? JsonSerializer.Deserialize<string[]>(Get(key)) ?? [] : [];
    public bool Contains(string key) => values.ContainsKey(key);
    public long VersionOf(string key) => revisions.GetValueOrDefault(key);
    public UiStateStore Clone() { var copy = new UiStateStore(); foreach (var pair in values) copy.Set(pair.Key, pair.Value, kinds[pair.Key]); return copy; }
    private static void ValidateKey(string key) { if (key.Length is < 1 or > 160) throw new ArgumentOutOfRangeException(nameof(key)); }
}

public sealed record UiValidation(IReadOnlyList<string> Errors)
{
    public bool Success => Errors.Count == 0;
}

public sealed class UiDocument
{
    public string Id { get; set; } = "document";
    public int Version { get; set; } = 1;
    public float Width { get; set; } = 960;
    public float Height { get; set; } = 640;
    public string ThemeId { get; set; } = "minimal-dark";
    public string Language { get; set; } = "ru";
    public List<UiComponent> Roots { get; set; } = [];
    public UiStateStore State { get; set; } = new();
    [JsonIgnore] public long Revision { get; internal set; } = 1;

    public IEnumerable<UiComponent> Flatten() => Roots.SelectMany(Flatten);
    public static IEnumerable<UiComponent> Flatten(UiComponent root)
    {
        yield return root;
        foreach (var child in root.Children.SelectMany(Flatten)) yield return child;
    }
    public UiComponent Find(string id) => Flatten().FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException("Unknown UI component " + id);
}

public sealed record UiUpdate(long Revision, IReadOnlyList<string> ChangedComponents, IReadOnlyDictionary<string, long> ChangedBindings);

public sealed class UiEngine
{
    private readonly Dictionary<UiCommandType, Func<UiCommand, OperationResult>> handlers = new();
    public UiValidation Validate(UiDocument document)
    {
        var errors = new List<string>();
        if (document.Version != 1 || document.Id.Length is 0 or > 100 || document.Roots.Count == 0 || document.Roots.Count > 256) errors.Add("Document identity or root limits invalid");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in document.Flatten())
        {
            if (component.Id.Length is 0 or > 100 || !ids.Add(component.Id)) errors.Add("Duplicate or empty component ID: " + component.Id);
            if (!float.IsFinite(component.X) || !float.IsFinite(component.Y) || !float.IsFinite(component.Width) || !float.IsFinite(component.Height) || component.Width <= 0 || component.Height <= 0) errors.Add("Invalid bounds: " + component.Id);
            if (component.Children.Count > 256 || component.Items.Count > 512 || component.GridColumns is < 1 or > 24) errors.Add("Component limits invalid: " + component.Id);
            if (component.Binding.Length > 0 && !document.State.Contains(component.Binding)) errors.Add("Missing binding: " + component.Id + " -> " + component.Binding);
            if (component.Command is not null && !component.Command.Validate()) errors.Add("Invalid command: " + component.Id);
            if (component.MinWidth > component.MaxWidth || component.MinHeight > component.MaxHeight) errors.Add("Invalid size limits: " + component.Id);
        }
        return new(errors);
    }

    public void Bind(UiDocument document, UiComponent component)
    {
        if (component.Binding.Length == 0) return;
        if (!document.State.Contains(component.Binding)) throw new InvalidDataException("Missing binding " + component.Binding);
        component.Value = document.State.Get(component.Binding);
        if (component.ValueKind == UiValueKind.Strings) component.Items = document.State.Strings(component.Binding).ToList();
        if (component.ValueKind == UiValueKind.Number) component.Number = document.State.Number(component.Binding);
        if (component.ValueKind == UiValueKind.Boolean) component.Selected = document.State.Boolean(component.Binding);
        Touch(document, component);
    }

    public UiUpdate Update(UiDocument document, Action<UiStateStore> update)
    {
        long before = document.State.Revision;
        update(document.State);
        var changedBindings = document.State.Revisions.Where(x => x.Value > before).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        var changed = new List<string>();
        foreach (var component in document.Flatten())
            if (component.Binding.Length > 0 && changedBindings.ContainsKey(component.Binding)) { Bind(document, component); changed.Add(component.Id); }
        document.Revision++;
        return new(document.Revision, changed, changedBindings);
    }

    public UiUpdate ChangesSince(UiDocument document, long revision) => new(document.Revision,
        document.Flatten().Where(x => x.Revision > revision).Select(x => x.Id).ToArray(),
        document.State.Revisions.Where(x => x.Value > revision).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal));

    public void Register(UiCommandType type, Func<UiCommand, OperationResult> handler)
    {
        if (type == UiCommandType.None) throw new ArgumentOutOfRangeException(nameof(type));
        handlers[type] = handler;
    }
    public bool CanExecute(UiCommand command) => command.Validate() && handlers.ContainsKey(command.Type);
    public OperationResult Execute(UiCommand command)
    {
        if (!command.Validate()) return OperationResult.Fail("Invalid typed UI command");
        return handlers.TryGetValue(command.Type, out var handler) ? handler(command) : OperationResult.Fail("UI command unavailable: " + command.Type);
    }
    private static void Touch(UiDocument document, UiComponent component) { component.Revision = ++document.Revision; }
}
