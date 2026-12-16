using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class PhysicsBody
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "ball";
    public RigPoint Position { get; set; }
    public RigPoint Velocity { get; set; }
    public RigPoint Acceleration { get; set; }
    public float Radius { get; set; } = 16;
    public float Mass { get; set; } = 1;
    public float Restitution { get; set; } = .45f;
    public float Friction { get; set; } = .8f;
    public bool Static { get; set; }
    public bool Grounded { get; internal set; }
    public PhysicsBody Clone() => (PhysicsBody)MemberwiseClone();
}

public sealed record PhysicsSpring(string Id, string BodyA, string BodyB, float RestLength, float Stiffness, float Damping);
public readonly record struct PhysicsBounds(float Left, float Top, float Right, float Bottom)
{
    public bool Valid => float.IsFinite(Left) && float.IsFinite(Top) && float.IsFinite(Right) && float.IsFinite(Bottom) &&
        Right > Left && Bottom > Top && Right - Left <= 10000 && Bottom - Top <= 10000;
}
public sealed record PhysicsStepInfo(int Substeps, int CollisionCount, float ConsumedSeconds, float DroppedSeconds,
    int BodyCount, double KineticEnergy, int SafetyClamps);
public sealed record PhysicsReplayBody(string Id, float X, float Y, float VX, float VY, bool Grounded);

public sealed class PhysicsEngine
{
    public const float FixedStep = 1f / 120f;
    public const int MaxSubsteps = 8;
    public const int MaxBodies = 32;
    private readonly Dictionary<string, PhysicsBody> bodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PhysicsSpring> springs = new(StringComparer.Ordinal);
    private float accumulator;
    public PhysicsBounds Bounds { get; set; } = new(0, 0, 1280, 720);
    public RigPoint Gravity { get; set; } = new(0, 980);
    public float MaxSpeed { get; set; } = 1800;
    public long TotalSubsteps { get; private set; }
    public long TotalCollisions { get; private set; }
    public long SafetyClamps { get; private set; }
    public IReadOnlyDictionary<string, PhysicsBody> Bodies => bodies;
    public IReadOnlyDictionary<string, PhysicsSpring> Springs => springs;

    public OperationResult AddBody(PhysicsBody body)
    {
        if (bodies.Count >= MaxBodies || string.IsNullOrWhiteSpace(body.Id) || body.Id.Length > 64 || bodies.ContainsKey(body.Id) ||
            string.IsNullOrWhiteSpace(body.Kind) || !body.Position.Finite || !body.Velocity.Finite || !body.Acceleration.Finite ||
            !float.IsFinite(body.Radius) || body.Radius is <= 0 or > 256 || !float.IsFinite(body.Mass) || body.Mass is <= 0 or > 1000 ||
            !float.IsFinite(body.Restitution) || body.Restitution is < 0 or > .95f || !float.IsFinite(body.Friction) || body.Friction is < 0 or > 30)
            return OperationResult.Fail("Physics body invalid or capacity reached");
        bodies.Add(body.Id, body.Clone()); return OperationResult.Ok();
    }

    public bool RemoveBody(string id)
    {
        bool removed = bodies.Remove(id);
        foreach (string spring in springs.Values.Where(x => x.BodyA == id || x.BodyB == id).Select(x => x.Id).ToArray()) springs.Remove(spring);
        return removed;
    }

    public OperationResult AddSpring(PhysicsSpring spring)
    {
        if (springs.Count >= 64 || string.IsNullOrWhiteSpace(spring.Id) || springs.ContainsKey(spring.Id) ||
            !bodies.ContainsKey(spring.BodyA) || !bodies.ContainsKey(spring.BodyB) || spring.BodyA == spring.BodyB ||
            !float.IsFinite(spring.RestLength) || spring.RestLength is < 0 or > 5000 || !float.IsFinite(spring.Stiffness) || spring.Stiffness is < 0 or > 10000 ||
            !float.IsFinite(spring.Damping) || spring.Damping is < 0 or > 1000) return OperationResult.Fail("Physics spring invalid or capacity reached");
        springs.Add(spring.Id, spring); return OperationResult.Ok();
    }

    public PhysicsStepInfo Step(float elapsedSeconds)
    {
        if (!float.IsFinite(elapsedSeconds) || elapsedSeconds < 0 || !Bounds.Valid || !Gravity.Finite || Gravity.Length > 3000 ||
            !float.IsFinite(MaxSpeed) || MaxSpeed is < 1 or > 10000) throw new InvalidDataException("Physics configuration invalid");
        float accepted = Math.Min(elapsedSeconds, FixedStep * MaxSubsteps);
        float dropped = elapsedSeconds - accepted; accumulator += accepted;
        int steps = 0, collisions = 0; long clampsBefore = SafetyClamps;
        while (accumulator + 1e-9f >= FixedStep && steps < MaxSubsteps)
        {
            collisions += Simulate(FixedStep); accumulator -= FixedStep; steps++; TotalSubsteps++;
        }
        if (accumulator < 0) accumulator = 0;
        double energy = bodies.Values.Sum(x => x.Static ? 0 : .5 * x.Mass * (x.Velocity.X * x.Velocity.X + x.Velocity.Y * x.Velocity.Y));
        return new(steps, collisions, steps * FixedStep, dropped + Math.Max(0, accumulator - FixedStep * MaxSubsteps), bodies.Count, energy, (int)(SafetyClamps - clampsBefore));
    }

    private int Simulate(float dt)
    {
        foreach (var body in bodies.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            body.Grounded = false; if (body.Static) { body.Velocity = RigPoint.Zero; continue; }
            var acceleration = Gravity + body.Acceleration;
            body.Velocity += acceleration * dt;
            body.Velocity *= Math.Max(0, 1 - body.Friction * dt * .05f);
            LimitSpeed(body);
        }
        foreach (var spring in springs.Values.OrderBy(x => x.Id, StringComparer.Ordinal)) ApplySpring(spring, dt);
        foreach (var body in bodies.Values.Where(x => !x.Static).OrderBy(x => x.Id, StringComparer.Ordinal))
        { body.Position += body.Velocity * dt; LimitSpeed(body); }
        int collisions = 0;
        var ordered = bodies.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray();
        for (int i = 0; i < ordered.Length; i++) for (int j = i + 1; j < ordered.Length; j++) if (ResolvePair(ordered[i], ordered[j])) collisions++;
        foreach (var body in ordered) collisions += ResolveBounds(body) ? 1 : 0;
        TotalCollisions += collisions; return collisions;
    }

    private void ApplySpring(PhysicsSpring spring, float dt)
    {
        var a = bodies[spring.BodyA]; var b = bodies[spring.BodyB]; var delta = b.Position - a.Position;
        float distance = delta.Length; if (distance < .0001f) return;
        var direction = delta / distance; var relative = b.Velocity - a.Velocity;
        float along = relative.X * direction.X + relative.Y * direction.Y;
        float force = Math.Clamp((distance - spring.RestLength) * spring.Stiffness + along * spring.Damping, -50000, 50000);
        var impulse = direction * (force * dt);
        if (!a.Static) a.Velocity += impulse / a.Mass;
        if (!b.Static) b.Velocity -= impulse / b.Mass;
        LimitSpeed(a); LimitSpeed(b);
    }

    private bool ResolvePair(PhysicsBody a, PhysicsBody b)
    {
        var delta = b.Position - a.Position; float distance = delta.Length, minimum = a.Radius + b.Radius;
        if (distance >= minimum) return false;
        var normal = distance < .0001f ? new RigPoint(1, 0) : delta / distance;
        float inverseA = a.Static ? 0 : 1 / a.Mass, inverseB = b.Static ? 0 : 1 / b.Mass, sum = inverseA + inverseB;
        if (sum == 0) return false;
        float penetration = minimum - distance;
        if (!a.Static) a.Position -= normal * (penetration * inverseA / sum + .001f);
        if (!b.Static) b.Position += normal * (penetration * inverseB / sum + .001f);
        var relative = b.Velocity - a.Velocity; float speed = relative.X * normal.X + relative.Y * normal.Y;
        if (speed < 0)
        {
            float restitution = Math.Min(a.Restitution, b.Restitution);
            float impulseSize = -(1 + restitution) * speed / sum; var impulse = normal * impulseSize;
            if (!a.Static) a.Velocity -= impulse * inverseA;
            if (!b.Static) b.Velocity += impulse * inverseB;
            var tangentVelocity = relative - normal * speed; var tangent = tangentVelocity.Length > .0001f ? tangentVelocity / tangentVelocity.Length : RigPoint.Zero;
            float frictionImpulse = Math.Clamp(-(relative.X * tangent.X + relative.Y * tangent.Y) / sum,
                -impulseSize * MathF.Sqrt(a.Friction * b.Friction) * .1f, impulseSize * MathF.Sqrt(a.Friction * b.Friction) * .1f);
            if (!a.Static) a.Velocity -= tangent * (frictionImpulse * inverseA);
            if (!b.Static) b.Velocity += tangent * (frictionImpulse * inverseB);
        }
        LimitSpeed(a); LimitSpeed(b); return true;
    }

    private bool ResolveBounds(PhysicsBody body)
    {
        if (body.Static) return false; bool hit = false; float x = body.Position.X, y = body.Position.Y, vx = body.Velocity.X, vy = body.Velocity.Y;
        if (x - body.Radius < Bounds.Left) { x = Bounds.Left + body.Radius; vx = Math.Abs(vx) * body.Restitution; hit = true; }
        if (x + body.Radius > Bounds.Right) { x = Bounds.Right - body.Radius; vx = -Math.Abs(vx) * body.Restitution; hit = true; }
        if (y - body.Radius < Bounds.Top) { y = Bounds.Top + body.Radius; vy = Math.Abs(vy) * body.Restitution; hit = true; }
        if (y + body.Radius > Bounds.Bottom)
        {
            y = Bounds.Bottom - body.Radius; vy = -Math.Abs(vy) * body.Restitution; vx *= Math.Max(0, 1 - body.Friction * FixedStep);
            if (Math.Abs(vy) < 4) vy = 0; body.Grounded = true; hit = true;
        }
        body.Position = new(x, y); body.Velocity = new(vx, vy); return hit;
    }

    private void LimitSpeed(PhysicsBody body)
    {
        if (!body.Position.Finite || !body.Velocity.Finite || Math.Abs(body.Position.X) > 1e7f || Math.Abs(body.Position.Y) > 1e7f)
        {
            body.Position = new(Math.Clamp(Bounds.Left + body.Radius, Bounds.Left, Bounds.Right), Math.Clamp(Bounds.Bottom - body.Radius, Bounds.Top, Bounds.Bottom));
            if (!body.Position.Finite) body.Position = RigPoint.Zero;
            body.Velocity = RigPoint.Zero; SafetyClamps++; return;
        }
        float speed = body.Velocity.Length; if (speed > MaxSpeed) { body.Velocity *= MaxSpeed / speed; SafetyClamps++; }
    }

    public string ReplayHash()
    {
        var state = bodies.Values.OrderBy(x => x.Id, StringComparer.Ordinal).Select(x => new PhysicsReplayBody(x.Id, x.Position.X, x.Position.Y,
            x.Velocity.X, x.Velocity.Y, x.Grounded)).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state)))).ToLowerInvariant();
    }

    public void Clear() { bodies.Clear(); springs.Clear(); accumulator = 0; TotalSubsteps = TotalCollisions = SafetyClamps = 0; }

    public static PhysicsEngine CreateTestScene()
    {
        var engine = new PhysicsEngine { Bounds = new(0, 0, 800, 450) };
        engine.AddBody(new PhysicsBody { Id = "yarn", Kind = "yarn", Position = new(160, 100), Velocity = new(210, 0), Radius = 22, Restitution = .55f, Friction = 1.8f });
        engine.AddBody(new PhysicsBody { Id = "ball", Kind = "ball", Position = new(250, 80), Velocity = new(-80, 0), Radius = 18, Restitution = .82f, Friction = .4f });
        engine.AddBody(new PhysicsBody { Id = "skateboard", Kind = "skateboard", Position = new(360, 400), Velocity = new(90, 0), Radius = 32, Mass = 4, Restitution = .12f, Friction = 2.5f });
        engine.AddBody(new PhysicsBody { Id = "box", Kind = "box", Position = new(520, 150), Radius = 28, Mass = 8, Restitution = .1f, Friction = 4 });
        return engine;
    }
}
