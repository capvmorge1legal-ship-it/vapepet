using System.Text.Json;

namespace VapePet.Simulation;

public enum SyntheticPointerKind { Down, Move, Up, LongPress, Context }
public sealed record SyntheticPointerEvent(SyntheticPointerKind Kind, UiPoint Point, long TimeMs, int Button = 0);
public sealed record InteractionResult(string Kind, string ComponentId, UiPoint Point, UiPoint Delta, UiCommand? Command, bool Handled);

public sealed class InteractionEngine
{
    private readonly IReadOnlyDictionary<string, UiCommand> commands;
    private UiPoint down, last; private string downId = "", lastClickId = ""; private long downAt, lastClickAt = -10000; private bool dragging;
    public InteractionEngine(UiDocument document) => commands = document.Flatten().Where(x => x.Command is not null).ToDictionary(x => x.Id, x => x.Command!, StringComparer.Ordinal);
    public InteractionResult Process(RenderFrame frame, SyntheticPointerEvent input)
    {
        var hit = frame.HitTest(input.Point); string id = hit?.ComponentId ?? ""; commands.TryGetValue(id, out var command);
        switch (input.Kind)
        {
            case SyntheticPointerKind.Down:
                down = last = input.Point; downAt = input.TimeMs; downId = id; dragging = false; return new("down", id, input.Point, default, command, hit is not null);
            case SyntheticPointerKind.Move:
                var delta = new UiPoint(input.Point.X - down.X, input.Point.Y - down.Y);
                if (downId.Length > 0 && MathF.Sqrt(delta.X * delta.X + delta.Y * delta.Y) >= 4) dragging = true;
                last = input.Point; return new(dragging ? "drag" : "move", downId, input.Point, delta, null, dragging);
            case SyntheticPointerKind.Context:
                return new("context", id, input.Point, default, command, hit is not null);
            case SyntheticPointerKind.LongPress:
                return new("long_press", downId, input.Point, new(input.Point.X - down.X, input.Point.Y - down.Y), command, downId.Length > 0);
            case SyntheticPointerKind.Up:
                bool longPress = input.TimeMs - downAt >= 600, same = downId.Length > 0 && downId == id;
                if (longPress) { downId = ""; return new("long_press", id, input.Point, default, command, same); }
                if (dragging) { downId = ""; dragging = false; return new("drop", id, input.Point, new(input.Point.X - down.X, input.Point.Y - down.Y), null, true); }
                bool click = same && input.TimeMs - downAt <= 600, doubleClick = click && lastClickId == id && input.TimeMs - lastClickAt <= 350;
                if (click) { lastClickId = id; lastClickAt = input.TimeMs; }
                downId = ""; return new(doubleClick ? "double_click" : click ? "click" : "cancel", id, input.Point, default, click ? command : null, click);
            default: return new("unknown", id, input.Point, default, null, false);
        }
    }
}

public sealed record PaletteItem(string Id, string Title, string Category, UiCommand Command);
public sealed class CommandPalette
{
    private readonly IReadOnlyList<PaletteItem> items;
    public CommandPalette(SkillEngine skills, PersonalizationEngine personalization)
    {
        var list = skills.Catalog.Select(x => new PaletteItem(x.Id, x.Description, "skill", new("palette." + x.Id, UiCommandType.SkillInvoke, x.Id))).ToList();
        list.AddRange(new[]
        {
            new PaletteItem("settings.theme", "Theme / Тема", "settings", new("settings.theme", UiCommandType.SetTheme, personalization.Current.ThemeId)),
            new PaletteItem("settings.language", "Language / Язык", "settings", new("settings.language", UiCommandType.SetLanguage, personalization.Current.Language)),
            new PaletteItem("settings.mode", "Mode / Режим", "settings", new("settings.mode", UiCommandType.NaturalCommand, personalization.Current.WorkMode == "quiet" ? "Кот, включи тихий режим" : "Кот, выключи тихий режим")),
            new PaletteItem("settings.profile", "Profile / Профиль", "settings", new("settings.profile", UiCommandType.QuickAction, personalization.ActiveProfile))
        });
        items = list;
    }
    public IReadOnlyList<PaletteItem> Search(string query, int limit = 12)
    {
        if (query.Length > 300 || limit is < 1 or > 50) throw new ArgumentOutOfRangeException(nameof(query));
        string text = query.Trim(); return items.Where(x => text.Length == 0 || x.Id.Contains(text, StringComparison.OrdinalIgnoreCase) || x.Title.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Id.StartsWith(text, StringComparison.OrdinalIgnoreCase)).ThenBy(x => x.Id, StringComparer.Ordinal).Take(limit).ToArray();
    }
}

public sealed record InteractionCommandResult(bool Success, bool Unauthorized, string Message, SkillResult? Skill = null);

public sealed class SafeCommandRouter
{
    private readonly LifeSimulation simulation;
    private readonly NaturalCommandEngine natural;
    public SafeCommandRouter(LifeSimulation simulation)
    { this.simulation = simulation; natural = new NaturalCommandEngine(simulation.Skills, simulation.Companion); }
    public SafeCommandRouter(LifeSimulation simulation,CapabilityBroker broker):this(simulation)
    {
        if(!ReferenceEquals(simulation.Capabilities,broker))throw new ArgumentException("Router and simulation must use the same capability broker",nameof(broker));
    }
    public InteractionCommandResult Execute(UiCommand command, IReadOnlyDictionary<string, string>? grants = null, long nowMs = 0)
    {
        if (!command.Validate()) return new(false, false, "Invalid typed command");
        return command.Type switch
        {
            UiCommandType.SkillInvoke => ExecuteSkill(command.Argument, Convert(command.Argument, command.Parameters), grants, nowMs),
            UiCommandType.NaturalCommand => ExecuteNatural(command.Argument, grants, nowMs),
            UiCommandType.QuickAction => ExecuteNatural(command.Argument, grants, nowMs),
            _ => new(false, false, "Command requires UI host adapter")
        };
    }
    public InteractionCommandResult ExecuteSkill(string skillId, Dictionary<string, JsonElement> parameters, IReadOnlyDictionary<string, string>? grants, long nowMs)
    {
        var result = simulation.Skills.Invoke(skillId, parameters, grants: grants);
        return new(result.Success, result.Unauthorized, result.Error ?? "Skill executed", result);
    }
    public InteractionCommandResult ExecuteNatural(string text, IReadOnlyDictionary<string, string>? grants, long nowMs)
    {
        var parsed = natural.Parse(text); if (parsed.Intent is CommandIntent.None or CommandIntent.Unsafe || parsed.RequiresClarification || parsed.SkillId.Length == 0) return new(false, false, parsed.Message.Length > 0 ? parsed.Message : "Command rejected");
        return ExecuteSkill(parsed.SkillId, Convert(parsed.SkillId, parsed.Parameters), grants, nowMs);
    }
    private Dictionary<string, JsonElement> Convert(string skillId, Dictionary<string, string>? parameters)
    {
        var output = new Dictionary<string, JsonElement>(StringComparer.Ordinal); if (parameters is null) return output;
        var descriptor = simulation.Skills.Catalog.FirstOrDefault(x => x.Id == skillId);
        foreach (var pair in parameters)
        {
            string type = descriptor?.InputSchema.GetValueOrDefault(pair.Key)?.Type ?? "string";
            string json = type switch
            {
                "number" => double.TryParse(pair.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number) ? JsonSerializer.Serialize(number) : "\"invalid\"",
                "boolean" => bool.TryParse(pair.Value, out bool boolean) ? JsonSerializer.Serialize(boolean) : "\"invalid\"",
                _ => JsonSerializer.Serialize(pair.Value)
            };
            output[pair.Key] = JsonDocument.Parse(json).RootElement.Clone();
        }
        return output;
    }
}
