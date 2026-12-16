using VapePet.Core;

namespace VapePet.Simulation;

[Flags] public enum CharacterViews { None = 0, Front = 1, Side = 2, Back = 4, ThreeQuarter = 8, All = Front | Side | Back | ThreeQuarter }
public sealed record AttachmentDefinition(string Id, string BoneId, RigPoint LocalOffset, float LocalRotation,
    float Width, float Height, int Depth, CharacterViews Views = CharacterViews.All, string Kind = "prop")
{
    public OperationResult Validate() => string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(BoneId) || !LocalOffset.Finite ||
        !float.IsFinite(LocalRotation) || !float.IsFinite(Width) || !float.IsFinite(Height) || Width <= 0 || Height <= 0 || Width > 500 || Height > 500
        ? OperationResult.Fail("Invalid attachment " + Id) : OperationResult.Ok();
}

public readonly record struct OrientedRect(RigPoint Center, float Width, float Height, float Angle)
{
    public RigPoint[] Corners()
    {
        var result = new RigPoint[4]; float x = Width / 2, y = Height / 2; result[0] = Center + new RigPoint(-x,-y).Rotate(Angle); result[1] = Center + new RigPoint(x,-y).Rotate(Angle);
        result[2] = Center + new RigPoint(x,y).Rotate(Angle); result[3] = Center + new RigPoint(-x,y).Rotate(Angle); return result;
    }
    public bool Intersects(OrientedRect other)
    {
        var a = Corners(); var b = other.Corners();
        foreach (var edge in new[] { a[1]-a[0], a[3]-a[0], b[1]-b[0], b[3]-b[0] })
        {
            var axis = new RigPoint(-edge.Y, edge.X); if (axis.Length < .0001f) continue; axis = axis / axis.Length;
            float minA = float.MaxValue, maxA = float.MinValue, minB = float.MaxValue, maxB = float.MinValue;
            foreach (var p in a) { float d = p.X*axis.X+p.Y*axis.Y; minA=Math.Min(minA,d);maxA=Math.Max(maxA,d); }
            foreach (var p in b) { float d = p.X*axis.X+p.Y*axis.Y; minB=Math.Min(minB,d);maxB=Math.Max(maxB,d); }
            if (maxA < minB || maxB < minA) return false;
        }
        return true;
    }
    public bool Finite => Center.Finite && float.IsFinite(Width) && float.IsFinite(Height) && float.IsFinite(Angle);
}

public sealed record AttachmentInstance(string InstanceId, AttachmentDefinition Definition, bool Visible = true, long? RunId = null);
public sealed record AttachmentFrame(string InstanceId, string AttachmentId, string BoneId, RigPoint Anchor,
    RigPoint WorldPosition, float WorldAngle, OrientedRect Bounds, int Depth, bool Visible)
{
    public float AttachmentError => RigPoint.Distance(Anchor, WorldPosition - (Bounds.Center - WorldPosition));
}

public sealed class AttachmentEngine
{
    private readonly Dictionary<string, AttachmentInstance> active = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, AttachmentDefinition> Catalog { get; }
    public IReadOnlyDictionary<string, AttachmentInstance> Active => active;
    public AttachmentEngine(IReadOnlyDictionary<string, AttachmentDefinition>? catalog = null) => Catalog = catalog ?? BuiltIn();
    public OperationResult Attach(string attachmentId, string? instanceId = null, long? runId = null)
    {
        if (!Catalog.TryGetValue(attachmentId, out var definition)) return OperationResult.Fail("Unknown attachment " + attachmentId);
        string id = instanceId ?? attachmentId; if (active.Count >= 24 || !active.TryAdd(id, new(id, definition, RunId: runId))) return OperationResult.Fail("Duplicate/excess attachment instance"); return OperationResult.Ok();
    }
    public OperationResult SetPlacement(string instanceId, string boneId, RigPoint offset, float rotation, int depth)
    {
        if (!active.TryGetValue(instanceId, out var instance) || !offset.Finite || !float.IsFinite(rotation) || Math.Abs(rotation) > 720) return OperationResult.Fail("Attachment placement invalid");
        active[instanceId] = instance with { Definition = instance.Definition with { BoneId = boneId, LocalOffset = offset, LocalRotation = rotation, Depth = depth } }; return OperationResult.Ok();
    }
    public bool Detach(string instanceId) => active.Remove(instanceId);
    internal void DetachRun(long runId)
    {
        foreach (string id in active.Values.Where(item => item.RunId == runId).Select(item => item.InstanceId).ToArray())
            active.Remove(id);
    }
    public void Clear() => active.Clear();
    public IReadOnlyList<AttachmentFrame> Evaluate(RigPose pose)
    {
        var result = new List<AttachmentFrame>(active.Count); float viewScale = pose.View switch { CharacterView.Side => .78f, CharacterView.ThreeQuarter => .9f, _ => 1 };
        foreach (var instance in active.Values.OrderBy(x => x.InstanceId, StringComparer.Ordinal))
        {
            var d = instance.Definition; if (!pose.Bones.ContainsKey(d.BoneId)) throw new InvalidDataException("Attachment bone missing: " + d.Id);
            var bone = pose.Bone(d.BoneId); var offset = new RigPoint(d.LocalOffset.X * viewScale, d.LocalOffset.Y) * bone.Scale;
            var position = bone.WorldPosition + offset.Rotate(bone.WorldAngle); float angle = bone.WorldAngle + d.LocalRotation;
            bool visible = instance.Visible && ViewVisible(d.Views, pose.View); int depth = pose.View == CharacterView.Back && d.Kind == "handheld" ? -30 : d.Depth;
            result.Add(new(instance.InstanceId,d.Id,d.BoneId,bone.WorldPosition,position,angle,new(position,d.Width*bone.Scale,d.Height*bone.Scale,angle),depth,visible));
        }
        return result.OrderBy(x => x.Depth).ThenBy(x => x.InstanceId, StringComparer.Ordinal).ToArray();
    }
    public static IReadOnlyDictionary<string, AttachmentDefinition> BuiltIn()
    {
        var all = new[]
        {
            new AttachmentDefinition("headphones",RigBones.Head,new(0,-20),0,64,30,45,Kind:"accessory"),
            new AttachmentDefinition("glasses",RigBones.Head,new(0,-5),0,52,18,46,Kind:"accessory"),
            new AttachmentDefinition("hat",RigBones.Head,new(0,-40),0,58,34,44,Kind:"accessory"),
            new AttachmentDefinition("hoodie",RigBones.Body,new(0,-12),0,88,76,8,Kind:"clothing"),
            new AttachmentDefinition("leather_jacket",RigBones.Body,new(0,-10),0,91,72,9,Kind:"clothing"),
            new AttachmentDefinition("guitar",RigBones.Body,new(28,12),-18,82,35,35,Kind:"handheld"),
            new AttachmentDefinition("cup",RigBones.FrontRightPaw,new(0,8),0,22,28,36,Kind:"handheld"),
            new AttachmentDefinition("book",RigBones.FrontLeftPaw,new(8,4),-8,44,32,36,Kind:"handheld"),
            new AttachmentDefinition("pencil",RigBones.FrontRightPaw,new(4,5),70,5,45,37,Kind:"handheld"),
            new AttachmentDefinition("fishing_rod",RigBones.FrontRightPaw,new(0,-35),55,5,130,34,Kind:"handheld"),
            new AttachmentDefinition("binoculars",RigBones.Head,new(0,2),0,48,22,47,Kind:"accessory"),
            new AttachmentDefinition("pillow",RigBones.Body,new(0,55),0,110,30,-20,Kind:"support"),
            new AttachmentDefinition("game_controller",RigBones.FrontLeftPaw,new(12,6),0,48,25,36,Kind:"handheld")
        };
        return all.ToDictionary(x => x.Id, StringComparer.Ordinal);
    }
    private static bool ViewVisible(CharacterViews views, CharacterView view) => views.HasFlag(view switch { CharacterView.Front => CharacterViews.Front, CharacterView.Side => CharacterViews.Side, CharacterView.Back => CharacterViews.Back, _ => CharacterViews.ThreeQuarter });
}
