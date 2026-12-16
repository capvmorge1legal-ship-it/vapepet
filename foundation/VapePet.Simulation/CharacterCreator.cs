using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class AppearanceDocument
{
    public int Version { get; set; } = 1;
    public string Schema { get; set; } = "vapepet.appearance/1";
    public string Id { get; set; } = "cat-demo";
    public string Name { get; set; } = "Test Cat";
    public CharacterSpecies Species { get; set; } = CharacterSpecies.Cat;
    public string FurColor { get; set; } = "#8B8F98";
    public string FurDarkColor { get; set; } = "#555B64";
    public string EyeColor { get; set; } = "#62C9B7";
    public string EarShape { get; set; } = "pointed";
    public string TailShape { get; set; } = "segmented";
    public float BodyScale { get; set; } = 1;
    public float LimbScale { get; set; } = 1;
    public List<string> Outfits { get; set; } = [];
    public List<string> Accessories { get; set; } = [];

    public OperationResult Validate()
    {
        if (Version != 1 || Schema != "vapepet.appearance/1" || string.IsNullOrWhiteSpace(Id) || Id.Length > 64 ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 100 || !Enum.IsDefined(Species) || !ValidColor(FurColor) ||
            !ValidColor(FurDarkColor) || !ValidColor(EyeColor) || !float.IsFinite(BodyScale) || BodyScale is < .75f or > 1.25f ||
            !float.IsFinite(LimbScale) || LimbScale is < .8f or > 1.2f || Outfits.Count > 8 || Accessories.Count > 8 ||
            Outfits.Distinct(StringComparer.Ordinal).Count() != Outfits.Count || Accessories.Distinct(StringComparer.Ordinal).Count() != Accessories.Count)
            return OperationResult.Fail("Appearance identity, colors, proportions or limits invalid");
        string[] ears = ["pointed", "round", "long", "fin"], tails = ["segmented", "bushy", "short", "spade"];
        if (!ears.Contains(EarShape, StringComparer.Ordinal) || !tails.Contains(TailShape, StringComparer.Ordinal)) return OperationResult.Fail("Unknown ear/tail shape");
        var catalog = AttachmentEngine.BuiltIn();
        if (Outfits.Any(x => !catalog.TryGetValue(x, out var item) || item.Kind != "clothing") ||
            Accessories.Any(x => !catalog.TryGetValue(x, out var item) || item.Kind != "accessory")) return OperationResult.Fail("Unknown or wrongly categorized appearance item");
        return OperationResult.Ok();
    }

    public AppearanceDocument Clone() => JsonSerializer.Deserialize<AppearanceDocument>(JsonSerializer.Serialize(this)) ?? throw new InvalidDataException("Appearance clone failed");
    private static bool ValidColor(string value) { try { CharacterRenderStyle.Parse(value); return true; } catch (InvalidDataException) { return false; } }
}

public sealed record AppearanceLoadResult(AppearanceDocument? Document, string Status, string? Error = null);

public sealed class CharacterCreator
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public CharacterRenderStyle Style(AppearanceDocument appearance)
    {
        if (!appearance.Validate().Success) throw new InvalidDataException("Invalid appearance");
        return new(appearance.FurColor, appearance.FurDarkColor, appearance.EyeColor);
    }

    public CharacterRig CreateRig(AppearanceDocument appearance)
    {
        if (!appearance.Validate().Success) throw new InvalidDataException("Invalid appearance");
        var rig = CharacterRigFactory.Create(appearance.Species, appearance.Id, appearance.BodyScale, appearance.LimbScale, appearance.EarShape, appearance.TailShape);
        return rig;
    }

    public OperationResult ApplyItems(AppearanceDocument appearance, AttachmentEngine attachments)
    {
        var validation = appearance.Validate(); if (!validation.Success) return validation;
        attachments.Clear(); foreach (string id in appearance.Outfits.Concat(appearance.Accessories))
        { var result = attachments.Attach(id); if (!result.Success) return result; }
        return OperationResult.Ok();
    }

    public string Export(AppearanceDocument appearance)
    {
        if (!appearance.Validate().Success) throw new InvalidDataException("Cannot export invalid appearance"); return JsonSerializer.Serialize(appearance, Json);
    }

    public AppearanceLoadResult Import(string json)
    {
        if (json is null || Encoding.UTF8.GetByteCount(json) > 262144) return new(null, "Invalid", "Appearance input empty or too large");
        try
        {
            using (var document = JsonDocument.Parse(json))
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object) return new(null, "Invalid", "Appearance root must be an object");
                var allowed = new HashSet<string>(["Version", "Schema", "Id", "Name", "Species", "FurColor", "FurDarkColor", "EyeColor", "EarShape", "TailShape", "BodyScale", "LimbScale", "Outfits", "Accessories"], StringComparer.Ordinal);
                if (document.RootElement.EnumerateObject().Any(x => !allowed.Contains(x.Name))) return new(null, "Invalid", "Unknown appearance field");
                if (document.RootElement.TryGetProperty("Version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out int number) && number > 1)
                    return new(null, "UnsupportedVersion");
            }
            var appearance = JsonSerializer.Deserialize<AppearanceDocument>(json); if (appearance is null) return new(null, "Invalid", "Empty appearance");
            if (appearance.Version > 1 || appearance.Schema != "vapepet.appearance/1") return new(null, "UnsupportedVersion");
            var validation = appearance.Validate(); return validation.Success ? new(appearance, "Loaded") : new(null, "Invalid", validation.Error);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { return new(null, "Invalid", ex.Message); }
    }

    public static IReadOnlyList<AppearanceDocument> DemoAppearances() =>
    [
        new(),
        new() { Id="red-panda-demo",Name="Test Red Panda",Species=CharacterSpecies.RedPanda,FurColor="#B86443",FurDarkColor="#563B36",EyeColor="#F2C14E",EarShape="round",TailShape="bushy",Accessories=["glasses"] },
        new() { Id="fox-demo",Name="Test Fox",Species=CharacterSpecies.Fox,FurColor="#D97941",FurDarkColor="#763E35",EyeColor="#91C788",TailShape="bushy",Outfits=["hoodie"] },
        new() { Id="sloth-demo",Name="Test Sloth",Species=CharacterSpecies.Sloth,FurColor="#9B866C",FurDarkColor="#61564B",EyeColor="#A9D3C1",EarShape="round",TailShape="short",BodyScale=1.1f,LimbScale=1.15f },
        new() { Id="dragon-demo",Name="Test Dragon",Species=CharacterSpecies.Dragon,FurColor="#668D78",FurDarkColor="#355548",EyeColor="#E7B85C",EarShape="fin",TailShape="spade",Accessories=["hat"] }
    ];
}

public sealed class AppearanceStore
{
    private readonly string path;
    private readonly CharacterCreator creator = new();
    public string Status { get; private set; } = "Empty";
    public bool CanSave => Status != "UnsupportedVersion";
    public AppearanceStore(string value) => path = Path.GetFullPath(value ?? throw new ArgumentNullException(nameof(value)));

    public AppearanceLoadResult Load()
    {
        try
        {
            if (!File.Exists(path)) { Status = "Empty"; return new(null, Status); }
            var result = creator.Import(File.ReadAllText(path));
            if (result.Document is not null) { Status = "Loaded"; return result with { Status = Status }; }
            if (result.Status == "UnsupportedVersion") { Status = result.Status; return result; }
            if (File.Exists(path + ".bak"))
            {
                var recovered = creator.Import(File.ReadAllText(path + ".bak"));
                if (recovered.Document is not null) { Status = "Recovered"; return recovered with { Status = Status }; }
            }
            Status = "Invalid"; return new(null, Status, result.Error);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "IOError"; return new(null, Status, ex.Message); }
    }

    public OperationResult Save(AppearanceDocument appearance)
    {
        if (!CanSave) return OperationResult.Fail("Refusing to overwrite a newer appearance schema");
        var validation = appearance.Validate(); if (!validation.Success) return validation;
        try
        {
            string? directory = Path.GetDirectoryName(path); if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            string json = creator.Export(appearance), temp = path + ".tmp";
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            { using var writer = new StreamWriter(stream); writer.Write(json); writer.Flush(); stream.Flush(true); }
            File.Move(temp, path, true); Status = "Saved"; return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "IOError"; return OperationResult.Fail(ex.Message); }
        finally { if (File.Exists(path + ".tmp")) try { File.Delete(path + ".tmp"); } catch (IOException) { } }
    }
}
