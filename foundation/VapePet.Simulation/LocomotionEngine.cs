using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum LocomotionMode { Idle, Walk, Run, Backup, Sneak, Brake, Turn, Jump, Land, Skateboard, Chase }
public sealed record SupportFoot(string ChainId, bool Stance, RigPoint Target, RigPoint Actual, float PlantedWorldX, float Slip);
public sealed record LocomotionFrame(long TimeMs, LocomotionMode Mode, RigPose Pose, RigPoint Velocity, int Facing,
    float CyclePhase, IReadOnlyList<SupportFoot> Feet, float MaximumStanceSlip, bool AtBoundary);
public sealed record LocomotionLimits(float Left, float Right, float SurfaceY)
{
    public bool Valid => float.IsFinite(Left) && float.IsFinite(Right) && float.IsFinite(SurfaceY) && Right - Left >= 160 && Right - Left <= 10000;
}

public sealed class LocomotionEngine
{
    private static readonly (string Id, float Offset)[] Legs =
    [("front_left", 0), ("back_right", 0), ("front_right", .5f), ("back_left", .5f)];
    private readonly CharacterRig rig;
    private readonly InverseKinematics ik = new();
    private readonly Dictionary<string, float> planted = new(StringComparer.Ordinal);
    private readonly HashSet<string> stance = new(StringComparer.Ordinal);
    private float cycleDistance, jumpTime, landTime, turnTime;
    public LocomotionLimits Limits { get; set; } = new(40, 1240, 390);
    public LocomotionMode Mode { get; private set; } = LocomotionMode.Idle;
    public RigPoint Velocity { get; private set; }
    public int Facing { get; private set; } = 1;
    public RigPoint? ChaseTarget { get; set; }
    public float MaximumStanceSlip { get; private set; }
    public long TimeMs { get; private set; }
    public float DistanceTravelled { get; private set; }

    public LocomotionEngine(CharacterRig value)
    {
        rig = value; rig.RootPosition = new((Limits.Left + Limits.Right) / 2, Limits.SurfaceY - 80);
    }

    public OperationResult Start(LocomotionMode mode)
    {
        if (!Enum.IsDefined(mode)) return OperationResult.Fail("Unknown locomotion mode");
        if (mode == LocomotionMode.Jump && Mode is LocomotionMode.Jump) return OperationResult.Fail("Jump already active");
        Mode = mode; jumpTime = landTime = turnTime = 0;
        if (mode == LocomotionMode.Turn) Facing = -Facing;
        if (mode == LocomotionMode.Land) Velocity = new(0, Velocity.Y);
        return OperationResult.Ok();
    }

    public LocomotionFrame Step(float elapsedSeconds)
    {
        if (!float.IsFinite(elapsedSeconds) || elapsedSeconds < 0 || !Limits.Valid) throw new InvalidDataException("Locomotion timing/bounds invalid");
        float remaining = Math.Min(elapsedSeconds, .1f); int guard = 0; SupportFoot[] feet = [];
        while (remaining > 1e-7f && guard++ < 12)
        {
            float dt = Math.Min(1f / 120f, remaining); feet = Simulate(dt); remaining -= dt; TimeMs++;
        }
        var pose = rig.Evaluate(); bool boundary = rig.RootPosition.X <= Limits.Left + 60.001f || rig.RootPosition.X >= Limits.Right - 60.001f;
        return new(TimeMs, Mode, pose, Velocity, Facing, cycleDistance % Stride() / Stride(), feet, MaximumStanceSlip, boundary);
    }

    private SupportFoot[] Simulate(float dt)
    {
        float speed = TargetSpeed(); int direction = Direction();
        if (Mode == LocomotionMode.Chase && ChaseTarget is RigPoint target)
        {
            float difference = target.X - rig.RootPosition.X; direction = Math.Abs(difference) < 12 ? 0 : Math.Sign(difference);
            if (direction != 0) Facing = direction;
        }
        float desired = speed * direction;
        if (Mode == LocomotionMode.Turn || Mode == LocomotionMode.Land) desired = 0;
        float acceleration = Mode == LocomotionMode.Brake ? 1800 : Mode == LocomotionMode.Run ? 1100 : 700;
        float xVelocity = MoveTowards(Velocity.X, desired, acceleration * dt);
        if (Mode == LocomotionMode.Brake && Math.Abs(xVelocity) < .5f) { xVelocity = 0; Mode = LocomotionMode.Idle; }
        float oldX = rig.RootPosition.X; float oldY = rig.RootPosition.Y; float nextX = oldX + xVelocity * dt;
        nextX = Math.Clamp(nextX, Limits.Left + 60, Limits.Right - 60); if (nextX != oldX + xVelocity * dt) xVelocity = 0;
        float dx = nextX - oldX; DistanceTravelled += Math.Abs(dx); cycleDistance += Math.Abs(dx);
        float baseY = Limits.SurfaceY - 80;
        if (Mode == LocomotionMode.Jump)
        {
            jumpTime += dt; float progress = Math.Clamp(jumpTime / .8f, 0, 1); baseY -= 4 * 105 * progress * (1 - progress);
            if (progress >= 1) { Mode = LocomotionMode.Land; landTime = 0; }
        }
        else if (Mode == LocomotionMode.Land)
        { landTime += dt; baseY += 8 * MathF.Sin(Math.Clamp(landTime / .25f, 0, 1) * MathF.PI); if (landTime >= .25f) Mode = LocomotionMode.Idle; }
        else if (Mode == LocomotionMode.Turn)
        { turnTime += dt; if (turnTime >= .4f) Mode = LocomotionMode.Idle; }
        if (Mode is not (LocomotionMode.Jump or LocomotionMode.Land)) baseY -= Math.Abs(MathF.Sin(cycleDistance / Stride() * MathF.PI * 2)) * BobAmount();
        rig.RootPosition = new(nextX, baseY); Velocity = new(xVelocity, (baseY - oldY) / dt);
        rig.SetLocalAngle(RigBones.Body, Mode == LocomotionMode.Sneak ? 8 : Mode == LocomotionMode.Run ? -5 : 0);
        rig.SetLocalAngle(RigBones.Spine, Mode == LocomotionMode.Backup ? -5 : 0);
        var feet = new List<SupportFoot>(4); float phase = cycleDistance / Stride();
        foreach (var leg in Legs)
        {
            float p = (phase + leg.Offset) % 1; if (p < 0) p += 1;
            bool isStance = Mode is not (LocomotionMode.Jump or LocomotionMode.Land or LocomotionMode.Turn) && (Math.Abs(xVelocity) < 2 || p < .6f);
            float step = StepLength(); float targetX;
            if (isStance)
            {
                if (!stance.Contains(leg.Id)) planted[leg.Id] = nextX + Facing * step / 2;
                targetX = planted[leg.Id]; stance.Add(leg.Id);
            }
            else
            {
                stance.Remove(leg.Id); float swing = Math.Clamp((p - .6f) / .4f, 0, 1); swing = swing * swing * (3 - 2 * swing);
                targetX = nextX + Facing * (-step / 2 + step * swing);
            }
            float targetY = Limits.SurfaceY - 16;
            if (!isStance) targetY -= 20 * MathF.Sin(Math.Clamp((p - .6f) / .4f, 0, 1) * MathF.PI);
            if (Mode is LocomotionMode.Jump or LocomotionMode.Land) { targetX = nextX; targetY -= Mode == LocomotionMode.Jump ? 35 : 4; }
            var result = ik.SolveTwoBone(rig, leg.Id, new(targetX, targetY), Facing > 0);
            float slip = isStance ? Math.Abs(result.EffectorPosition.X - targetX) : 0;
            if (isStance && Math.Abs(xVelocity) >= 2) MaximumStanceSlip = Math.Max(MaximumStanceSlip, slip);
            feet.Add(new(leg.Id, isStance, new(targetX, targetY), result.EffectorPosition, planted.GetValueOrDefault(leg.Id), slip));
        }
        return feet.ToArray();
    }

    private float TargetSpeed() => Mode switch
    { LocomotionMode.Walk => 72, LocomotionMode.Run => 190, LocomotionMode.Backup => 55, LocomotionMode.Sneak => 35,
        LocomotionMode.Skateboard => 145, LocomotionMode.Chase => 175, _ => 0 };
    private int Direction() => Mode == LocomotionMode.Backup ? -Facing : Facing;
    private float Stride() => Mode switch { LocomotionMode.Run or LocomotionMode.Chase => 110, LocomotionMode.Sneak => 55, LocomotionMode.Skateboard => 150, _ => 76 };
    private float StepLength() => Mode switch { LocomotionMode.Run or LocomotionMode.Chase => 42, LocomotionMode.Sneak => 20, LocomotionMode.Skateboard => 12, _ => 30 };
    private float BobAmount() => Mode switch { LocomotionMode.Run or LocomotionMode.Chase => 4, LocomotionMode.Sneak => .5f, _ => 1.5f };
    private static float MoveTowards(float value, float target, float amount) => Math.Abs(target - value) <= amount ? target : value + Math.Sign(target - value) * amount;
    public string ReplayHash() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    { TimeMs, Mode, Facing, rig.RootPosition, Velocity, DistanceTravelled, cycleDistance, MaximumStanceSlip })))).ToLowerInvariant();
}
