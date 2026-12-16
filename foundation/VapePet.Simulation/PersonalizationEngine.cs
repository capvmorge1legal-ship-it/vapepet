using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VapePet.Core;
using VapePet.Intelligence;

namespace VapePet.Simulation;

public enum PersonalizationCategory { Pet, Personality, Activity, Music, Appearance, Widgets, Modes, Notifications, QuickCommands }

public sealed class NotificationPreferences
{
    public bool DoNotDisturb { get; set; }
    public int QuietStartHour { get; set; } = 23;
    public int QuietEndHour { get; set; } = 7;
    public int MinimumIntervalMs { get; set; } = 1000;
    public bool GroupByCategory { get; set; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public sealed class PersonalizationSettings
{
    public string PetName { get; set; } = "VapePet";
    public string Personality { get; set; } = "Balanced";
    public double ActivityIntensity { get; set; } = .5;
    public List<string> FavoriteActivities { get; set; } = [];
    public List<string> DisabledActivities { get; set; } = [];
    public List<string> MusicPreferences { get; set; } = [];
    public string ThemeId { get; set; } = "minimal-dark";
    public string Language { get; set; } = "ru";
    public List<string> Widgets { get; set; } = ["clock", "alive-monitor"];
    public string WorkMode { get; set; } = "normal";
    public NotificationPreferences Notifications { get; set; } = new();
    public List<string> QuickCommands { get; set; } = ["Кот, поставь таймер на 15 минут"];
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
    public PersonalizationSettings Clone() => JsonSerializer.Deserialize<PersonalizationSettings>(JsonSerializer.Serialize(this))!;
}

public sealed class PersonalizationDocument
{
    public int Version { get; set; } = 1;
    public string ActiveProfile { get; set; } = "work";
    public Dictionary<string, PersonalizationSettings> Profiles { get; set; } = new(StringComparer.Ordinal);
    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

public sealed record SettingChange(string Path, string Before, string After);
public sealed record PersonalizationPreview(string Profile, IReadOnlyList<SettingChange> Changes, PersonalizationSettings Proposed);
public sealed record PersonalizationValidation(bool Success, IReadOnlyList<string> Errors);

public sealed class PersonalizationEngine
{
    private readonly Dictionary<string, PersonalizationSettings> profiles = new(StringComparer.Ordinal);
    public string ActiveProfile { get; private set; } = "work";
    public Dictionary<string, JsonElement>? Unknown { get; private set; }
    public PersonalizationSettings Current => profiles[ActiveProfile];
    public IReadOnlyDictionary<string, PersonalizationSettings> Profiles => profiles;
    public PersonalizationEngine()
    {
        profiles["work"] = new() { ActivityIntensity = .25, FavoriteActivities = ["rest", "groom"], WorkMode = "work", QuickCommands = ["Кот, включи тихий режим"] };
        profiles["rest"] = new() { ActivityIntensity = .35, FavoriteActivities = ["rest", "explore"], WorkMode = "rest", ThemeId = "cozy" };
        profiles["games"] = new() { ActivityIntensity = .9, FavoriteActivities = ["play", "explore"], WorkMode = "games", ThemeId = "korean-street-art" };
        profiles["music"] = new() { ActivityIntensity = .65, FavoriteActivities = ["music"], MusicPreferences = ["synthetic.chill", "synthetic.neutral"], WorkMode = "music", ThemeId = "neon" };
        profiles["night"] = new() { ActivityIntensity = .1, FavoriteActivities = ["rest"], WorkMode = "quiet", ThemeId = "graphite", Notifications = new() { DoNotDisturb = true, QuietStartHour = 22, QuietEndHour = 8 } };
        profiles["minimal"] = new() { ActivityIntensity = .3, Widgets = ["clock"], ThemeId = "minimal-light", WorkMode = "minimal" };
        profiles["custom"] = new();
    }
    public OperationResult Switch(string profile)
    { if (!profiles.ContainsKey(profile)) return OperationResult.Fail("Unknown personalization profile " + profile); ActiveProfile = profile; return OperationResult.Ok(); }
    public PersonalizationPreview Preview(Action<PersonalizationSettings> change)
    {
        var proposed = Current.Clone(); change(proposed); var validation = Validate(proposed); if (!validation.Success) throw new InvalidDataException(string.Join("; ", validation.Errors));
        return new(ActiveProfile, Compare(Current, proposed), proposed);
    }
    public OperationResult Apply(PersonalizationPreview preview)
    {
        if (preview.Profile != ActiveProfile) return OperationResult.Fail("Preview profile is no longer active");
        var validation = Validate(preview.Proposed); if (!validation.Success) return OperationResult.Fail(string.Join("; ", validation.Errors));
        profiles[ActiveProfile] = preview.Proposed.Clone(); return OperationResult.Ok();
    }
    public OperationResult Update(Action<PersonalizationSettings> change) => Apply(Preview(change));
    public OperationResult ResetCategory(PersonalizationCategory category)
    {
        var defaults = new PersonalizationSettings(); return Update(current =>
        {
            switch (category)
            {
                case PersonalizationCategory.Pet: current.PetName = defaults.PetName; break;
                case PersonalizationCategory.Personality: current.Personality = defaults.Personality; break;
                case PersonalizationCategory.Activity: current.ActivityIntensity = defaults.ActivityIntensity; current.FavoriteActivities = []; current.DisabledActivities = []; break;
                case PersonalizationCategory.Music: current.MusicPreferences = []; break;
                case PersonalizationCategory.Appearance: current.ThemeId = defaults.ThemeId; current.Language = defaults.Language; break;
                case PersonalizationCategory.Widgets: current.Widgets = defaults.Widgets; break;
                case PersonalizationCategory.Modes: current.WorkMode = defaults.WorkMode; break;
                case PersonalizationCategory.Notifications: current.Notifications = defaults.Notifications; break;
                case PersonalizationCategory.QuickCommands: current.QuickCommands = defaults.QuickCommands; break;
            }
        });
    }
    public PersonalizationValidation Validate(PersonalizationSettings value)
    {
        var errors = new List<string>();
        if (value.PetName.Trim().Length is 0 or > 80 || value.PetName.Any(char.IsControl)) errors.Add("Pet name invalid");
        if (!Enum.TryParse<PersonalityPreset>(value.Personality, true, out _)) errors.Add("Unknown personality");
        if (!double.IsFinite(value.ActivityIntensity) || value.ActivityIntensity < 0 || value.ActivityIntensity > 1) errors.Add("Activity intensity invalid");
        ValidateList(value.FavoriteActivities, 64, 100, "Favorite activities", errors); ValidateList(value.DisabledActivities, 64, 100, "Disabled activities", errors);
        ValidateList(value.MusicPreferences, 32, 120, "Music preferences", errors); ValidateList(value.QuickCommands, 32, 300, "Quick commands", errors);
        if (value.FavoriteActivities.Intersect(value.DisabledActivities, StringComparer.Ordinal).Any()) errors.Add("Activity cannot be favorite and disabled");
        try { var theme = new ThemeEngine().Resolve(value.ThemeId); var valid = new ThemeEngine().Validate(theme); if (!valid.Success) errors.AddRange(valid.Errors); } catch (InvalidDataException) { errors.Add("Unknown theme"); }
        if (value.Language is not ("ru" or "en")) errors.Add("Unsupported language");
        if (value.Widgets.Count > 20 || value.Widgets.Distinct(StringComparer.Ordinal).Count() != value.Widgets.Count || value.Widgets.Any(x => !WidgetEngine.Catalog().Any(w => w.Id == x))) errors.Add("Widget selection invalid");
        if (value.WorkMode is not ("normal" or "work" or "rest" or "games" or "music" or "quiet" or "minimal")) errors.Add("Work mode invalid");
        if (value.Notifications.QuietStartHour is < 0 or > 23 || value.Notifications.QuietEndHour is < 0 or > 23 || value.Notifications.MinimumIntervalMs is < 0 or > 86_400_000) errors.Add("Notification preferences invalid");
        return new(errors.Count == 0, errors);
    }
    public PersonalizationDocument Capture() => new() { Version = 1, ActiveProfile = ActiveProfile,
        Profiles = profiles.ToDictionary(x => x.Key, x => x.Value.Clone(), StringComparer.Ordinal),
        Unknown = Unknown?.ToDictionary(x => x.Key, x => x.Value.Clone(), StringComparer.Ordinal) };
    public string Export() => JsonSerializer.Serialize(Capture(), new JsonSerializerOptions { WriteIndented = true });
    public static PersonalizationEngine Import(string json)
    {
        if (json.Length > 2_097_152) throw new InvalidDataException("Personalization file too large");
        var document = JsonSerializer.Deserialize<PersonalizationDocument>(json) ?? throw new InvalidDataException("Empty personalization document");
        if (document.Version != 1 || document.Profiles.Count != 7 || !document.Profiles.ContainsKey(document.ActiveProfile)) throw new InvalidDataException("Personalization version or profiles invalid");
        var engine = new PersonalizationEngine();
        foreach (var required in engine.profiles.Keys) if (!document.Profiles.ContainsKey(required)) throw new InvalidDataException("Missing profile " + required);
        foreach (var pair in document.Profiles) { var validation = engine.Validate(pair.Value); if (!validation.Success) throw new InvalidDataException(pair.Key + ": " + string.Join("; ", validation.Errors)); }
        foreach (var pair in document.Profiles) engine.profiles[pair.Key] = pair.Value;
        engine.Unknown = document.Unknown?.ToDictionary(x => x.Key, x => x.Value.Clone(), StringComparer.Ordinal);
        engine.ActiveProfile = document.ActiveProfile; return engine;
    }
    private static void ValidateList(List<string> values, int count, int length, string name, List<string> errors)
    { if (values.Count > count || values.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > length || x.Any(char.IsControl)) || values.Distinct(StringComparer.Ordinal).Count() != values.Count) errors.Add(name + " invalid"); }
    private static IReadOnlyList<SettingChange> Compare(PersonalizationSettings before, PersonalizationSettings after)
    {
        var left = JsonSerializer.SerializeToNode(before)!.AsObject(); var right = JsonSerializer.SerializeToNode(after)!.AsObject(); var changes = new List<SettingChange>();
        foreach (string key in left.Select(x => x.Key).Union(right.Select(x => x.Key), StringComparer.Ordinal).Order())
        { string a = left[key]?.ToJsonString() ?? "null", b = right[key]?.ToJsonString() ?? "null"; if (a != b) changes.Add(new(key, a, b)); }
        return changes;
    }
}

public sealed class PersonalizationStore
{
    private readonly string path;
    public string Status { get; private set; } = "Empty";
    public bool CanSave { get; private set; } = true;
    public PersonalizationStore(string path) => this.path = Path.GetFullPath(path);
    public OperationResult Save(PersonalizationEngine engine)
    {
        if (!CanSave) return OperationResult.Fail("Refusing to overwrite a newer personalization schema");
        try
        {
            string json = engine.Export(); if (System.Text.Encoding.UTF8.GetByteCount(json) > 2_097_152) return OperationResult.Fail("Personalization file too large");
            string? directory = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            { using (var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, 1024, true)) { writer.Write(json); writer.Flush(); } stream.Flush(true); }
            File.Move(path + ".tmp", path, true); Status = "Saved"; return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OperationResult.Fail(ex.Message); }
    }
    public PersonalizationEngine? Load()
    {
        try
        {
            if (!File.Exists(path)) { Status = "Empty"; return null; }
            var engine = Read(path); if (engine is not null) { Status = "Loaded"; return engine; }
            if (Status == "UnsupportedVersion") return null;
            engine = File.Exists(path + ".bak") ? Read(path + ".bak") : null; Status = engine is null ? "Invalid" : "Recovered"; return engine;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "IOError"; return null; }
    }
    private PersonalizationEngine? Read(string candidate)
    {
        try
        {
            if (new FileInfo(candidate).Length > 2_097_152) return null; string json = File.ReadAllText(candidate);
            using var document = JsonDocument.Parse(json); if (document.RootElement.TryGetProperty("Version", out var version) && version.GetInt32() > 1) { Status = "UnsupportedVersion"; CanSave = false; return null; }
            return PersonalizationEngine.Import(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException) { return null; }
    }
}
