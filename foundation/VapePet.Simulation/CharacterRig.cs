using System.Globalization;

namespace VapePet.Simulation;

public enum CharacterView { Front, Side, Back, ThreeQuarter }
public enum CharacterSpecies { Cat, RedPanda, Fox, Sloth, Dragon }

public readonly record struct RigPoint(float X, float Y)
{
    public static readonly RigPoint Zero = new();
    public float Length => MathF.Sqrt(X * X + Y * Y);
    public bool Finite => float.IsFinite(X) && float.IsFinite(Y);
    public static RigPoint operator +(RigPoint a, RigPoint b) => new(a.X + b.X, a.Y + b.Y);
    public static RigPoint operator -(RigPoint a, RigPoint b) => new(a.X - b.X, a.Y - b.Y);
    public static RigPoint operator *(RigPoint a, float value) => new(a.X * value, a.Y * value);
    public static RigPoint operator /(RigPoint a, float value) => new(a.X / value, a.Y / value);
    public RigPoint Rotate(float degrees) { float r = degrees * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r); return new(X * c - Y * s, X * s + Y * c); }
    public static float Distance(RigPoint a, RigPoint b) => (a - b).Length;
    public static RigPoint Lerp(RigPoint a, RigPoint b, float t) => a + (b - a) * t;
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{X:0.###},{Y:0.###}");
}

public sealed record BoneDefinition(string Id, string ParentId, RigPoint LocalOffset, float Length,
    float RestAngle = 0, float MinAngle = -180, float MaxAngle = 180, string Role = "structure");

public sealed record BoneTransform(string Id, string ParentId, RigPoint WorldPosition, float WorldAngle,
    float Length, float Scale, string Role)
{
    public RigPoint End => WorldPosition + new RigPoint(0, Length).Rotate(WorldAngle);
}

public sealed class RigPose
{
    public RigPoint RootPosition { get; init; }
    public CharacterView View { get; init; }
    public IReadOnlyDictionary<string, BoneTransform> Bones { get; init; } = new Dictionary<string, BoneTransform>();
    public IReadOnlyDictionary<string, float> LocalAngles { get; init; } = new Dictionary<string, float>();
    public BoneTransform Bone(string id) => Bones.TryGetValue(id, out var value) ? value : throw new InvalidDataException("Unknown evaluated bone " + id);
    public RigPoint Point(string id) => Bone(id).WorldPosition;
    public RigPose Clone() => new() { RootPosition = RootPosition, View = View, Bones = new Dictionary<string, BoneTransform>(Bones), LocalAngles = new Dictionary<string, float>(LocalAngles) };
    public double Difference(RigPose other)
    {
        double maximum = RigPoint.Distance(RootPosition, other.RootPosition);
        foreach (var pair in LocalAngles) if (other.LocalAngles.TryGetValue(pair.Key, out float value)) maximum = Math.Max(maximum, Math.Abs(CharacterRig.AngleDelta(pair.Value, value)));
        return maximum;
    }
    public static RigPose Blend(RigPose from, RigPose to, float amount)
    {
        amount = Math.Clamp(amount, 0, 1); var angles = from.LocalAngles.ToDictionary(x => x.Key, x => CharacterRig.LerpAngle(x.Value, to.LocalAngles.GetValueOrDefault(x.Key, x.Value), amount));
        var bones = to.Bones.Values.ToDictionary(x => x.Id, x => x with { WorldPosition = RigPoint.Lerp(from.Bones.GetValueOrDefault(x.Id, x).WorldPosition, x.WorldPosition, amount), WorldAngle = CharacterRig.LerpAngle(from.Bones.GetValueOrDefault(x.Id, x).WorldAngle, x.WorldAngle, amount) });
        return new() { RootPosition = RigPoint.Lerp(from.RootPosition, to.RootPosition, amount), View = to.View, Bones = bones, LocalAngles = angles };
    }
}

public sealed class CharacterRig
{
    private readonly Dictionary<string, BoneDefinition> definitions;
    private readonly Dictionary<string, float> localAngles;
    private readonly List<string> order = [];
    public string Id { get; }
    public CharacterSpecies Species { get; }
    public RigPoint RootPosition { get; set; } = new(320, 300);
    public float Scale { get; set; } = 1;
    public IReadOnlyList<BoneDefinition> Definitions => order.Select(x => definitions[x]).ToArray();
    public CharacterRig(string id, CharacterSpecies species, IEnumerable<BoneDefinition> bones)
    {
        Id = string.IsNullOrWhiteSpace(id) ? throw new InvalidDataException("Rig ID required") : id; Species = species;
        definitions = new(StringComparer.Ordinal); localAngles = new(StringComparer.Ordinal);
        foreach (var bone in bones)
        {
            if (definitions.Count >= 64 || string.IsNullOrWhiteSpace(bone.Id) || !definitions.TryAdd(bone.Id, bone)) throw new InvalidDataException("Duplicate/excess bone " + bone.Id);
            if (!bone.LocalOffset.Finite || !float.IsFinite(bone.Length) || bone.Length < 0 || bone.MinAngle > bone.MaxAngle) throw new InvalidDataException("Invalid bone " + bone.Id);
            if (bone.ParentId.Length > 0 && !definitions.ContainsKey(bone.ParentId)) throw new InvalidDataException("Parent must precede child " + bone.Id);
            if (bone.ParentId.Length == 0 && order.Count != 0) throw new InvalidDataException("Only one root bone allowed");
            order.Add(bone.Id); localAngles.Add(bone.Id, bone.RestAngle);
        }
        if (order.Count == 0) throw new InvalidDataException("Empty rig");
    }
    public float LocalAngle(string id) => localAngles.TryGetValue(id, out var value) ? value : throw new InvalidDataException("Unknown bone " + id);
    public float SetLocalAngle(string id, float angle)
    {
        if (!definitions.TryGetValue(id, out var bone)) throw new InvalidDataException("Unknown bone " + id);
        if (!float.IsFinite(angle)) throw new InvalidDataException("Non-finite joint angle"); return localAngles[id] = Math.Clamp(angle, bone.MinAngle, bone.MaxAngle);
    }
    public void SetWorldAngle(string id, float worldAngle, RigPose evaluated)
    {
        var bone = definitions[id] ?? throw new InvalidDataException("Unknown bone " + id);
        float viewScale = evaluated.View switch { CharacterView.Side => .78f, CharacterView.ThreeQuarter => .9f, CharacterView.Back => -1, _ => 1 };
        var direction = new RigPoint(0, 1).Rotate(worldAngle); direction = new(direction.X / viewScale, direction.Y);
        float rawWorld = MathF.Atan2(-direction.X, direction.Y) * 180 / MathF.PI;
        float parent = bone.ParentId.Length == 0 ? 0 : RawWorldAngle(bone.ParentId);
        SetLocalAngle(id, rawWorld - parent);
    }
    private float RawWorldAngle(string id)
    {
        float angle = 0; string current = id;
        while (current.Length > 0) { var bone = definitions[current]; angle += localAngles[current]; current = bone.ParentId; }
        return angle;
    }
    public void RestorePose(RigPose pose) { RootPosition = pose.RootPosition; foreach (var pair in pose.LocalAngles) SetLocalAngle(pair.Key, pair.Value); }
    public RigPose Evaluate(CharacterView view = CharacterView.Side)
    {
        if (!RootPosition.Finite || !float.IsFinite(Scale) || Scale is < .5f or > 2) throw new InvalidDataException("Invalid root transform");
        var raw = new Dictionary<string, BoneTransform>(order.Count, StringComparer.Ordinal);
        foreach (string id in order)
        {
            var bone = definitions[id]; float angle = localAngles[id]; RigPoint position; float worldAngle;
            if (bone.ParentId.Length == 0) { position = RootPosition + bone.LocalOffset * Scale; worldAngle = angle; }
            else { var parent = raw[bone.ParentId]; position = parent.WorldPosition + (bone.LocalOffset * Scale).Rotate(parent.WorldAngle); worldAngle = parent.WorldAngle + angle; }
            raw.Add(id, new(id, bone.ParentId, position, worldAngle, bone.Length * Scale, Scale, bone.Role));
        }
        float viewScale = view switch { CharacterView.Side => .78f, CharacterView.ThreeQuarter => .9f, CharacterView.Back => -1, _ => 1 };
        RigPoint Project(RigPoint point) => new(RootPosition.X + (point.X - RootPosition.X) * viewScale, point.Y);
        var transforms = raw.Values.ToDictionary(x => x.Id, x =>
        {
            var start = Project(x.WorldPosition); var end = Project(x.End); var direction = end - start;
            float angle = MathF.Atan2(-direction.X, direction.Y) * 180 / MathF.PI;
            return x with { WorldPosition = start, WorldAngle = angle, Length = direction.Length };
        }, StringComparer.Ordinal);
        return new() { RootPosition = RootPosition, View = view, Bones = transforms, LocalAngles = new Dictionary<string, float>(localAngles) };
    }
    public static float AngleDelta(float from, float to) { float delta = (to - from) % 360; if (delta > 180) delta -= 360; if (delta < -180) delta += 360; return delta; }
    public static float LerpAngle(float from, float to, float amount) => from + AngleDelta(from, to) * amount;
}

public static class RigBones
{
    public const string Body = "body", Spine = "spine", Neck = "neck", Head = "head", Mouth = "mouth";
    public const string FrontLeftUpper = "front_left_upper", FrontLeftLower = "front_left_lower", FrontLeftPaw = "front_left_paw";
    public const string FrontRightUpper = "front_right_upper", FrontRightLower = "front_right_lower", FrontRightPaw = "front_right_paw";
    public const string BackLeftUpper = "back_left_upper", BackLeftLower = "back_left_lower", BackLeftPaw = "back_left_paw";
    public const string BackRightUpper = "back_right_upper", BackRightLower = "back_right_lower", BackRightPaw = "back_right_paw";
    public const string TailBase = "tail_base", TailMid = "tail_mid", TailTip = "tail_tip";
}

public static class CharacterRigFactory
{
    public static CharacterRig Create(CharacterSpecies species = CharacterSpecies.Cat, string? id = null, float bodyScale = 1, float limbScale = 1,
        string earShape = "pointed", string tailShape = "segmented")
    {
        if (!float.IsFinite(bodyScale) || bodyScale is < .75f or > 1.25f || !float.IsFinite(limbScale) || limbScale is < .8f or > 1.2f) throw new InvalidDataException("Character proportions invalid");
        if (earShape is not ("pointed" or "round" or "long" or "fin") || tailShape is not ("segmented" or "bushy" or "short" or "spade")) throw new InvalidDataException("Character shape invalid");
        float speciesTail = species switch { CharacterSpecies.RedPanda => 1.3f, CharacterSpecies.Fox => 1.4f, CharacterSpecies.Sloth => .55f, CharacterSpecies.Dragon => 1.5f, _ => 1 };
        float shapeTail = tailShape switch { "bushy" => 1.25f, "short" => .6f, "spade" => 1.1f, _ => 1 };
        float tail = speciesTail * shapeTail; float earLength = earShape switch { "round" => 19, "long" => 33, "fin" => 28, _ => 24 };
        float limb = (species == CharacterSpecies.Sloth ? 1.3f : 1) * limbScale; var b = new List<BoneDefinition>
        {
            new(RigBones.Body, "", RigPoint.Zero, 80, 0, -25, 25, "torso"),
            new(RigBones.Spine, RigBones.Body, new(0,-28), 38, 0, -45, 45, "spine"),
            new(RigBones.Neck, RigBones.Spine, new(0,-31), 18, 0, -60, 60, "neck"),
            new(RigBones.Head, RigBones.Neck, new(0,-20), 48, 0, -75, 75, "head"),
            new(RigBones.Mouth, RigBones.Head, new(0,17), 10, 0, -30, 30, "mouth"),
            new("eye_left", RigBones.Head, new(-16,-8), 5, 0, -20, 20, "eye"), new("eye_right", RigBones.Head, new(16,-8), 5, 0, -20, 20, "eye"),
            new("eyelid_left", "eye_left", RigPoint.Zero, 5, 0, 0, 80, "eyelid"), new("eyelid_right", "eye_right", RigPoint.Zero, 5, 0, 0, 80, "eyelid"),
            new("ear_left", RigBones.Head, new(-22,-29), earLength, -15, -70, 50, "ear"), new("ear_right", RigBones.Head, new(22,-29), earLength, 15, -50, 70, "ear"),
            new(RigBones.TailBase, RigBones.Body, new(40,12), 34*tail, 70, -20, 160, "tail"),
            new(RigBones.TailMid, RigBones.TailBase, new(30*tail,0), 31*tail, 10, -110, 110, "tail"),
            new(RigBones.TailTip, RigBones.TailMid, new(28*tail,0), 27*tail, 5, -110, 110, "tail")
        };
        AddLeg(b, RigBones.FrontLeftUpper, RigBones.FrontLeftLower, RigBones.FrontLeftPaw, -23, limb);
        AddLeg(b, RigBones.FrontRightUpper, RigBones.FrontRightLower, RigBones.FrontRightPaw, 18, limb);
        AddLeg(b, RigBones.BackLeftUpper, RigBones.BackLeftLower, RigBones.BackLeftPaw, 25, limb);
        AddLeg(b, RigBones.BackRightUpper, RigBones.BackRightLower, RigBones.BackRightPaw, -15, limb);
        return new(id ?? species.ToString().ToLowerInvariant(), species, b) { Scale = bodyScale };
    }
    private static void AddLeg(List<BoneDefinition> b, string upper, string lower, string paw, float x, float scale)
    {
        b.Add(new(upper, RigBones.Body, new(x,20), 31*scale, 0, -95, 95, "upper_limb"));
        b.Add(new(lower, upper, new(0,28*scale), 29*scale, 8, -15, 125, "lower_limb"));
        b.Add(new(paw, lower, new(0,26*scale), 12*scale, -8, -70, 70, "paw"));
    }
}
