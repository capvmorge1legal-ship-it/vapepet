using System.Diagnostics;

namespace VapePet.Simulation;

public sealed record Dev4Timing(string Operation, int Iterations, double ElapsedMs, double MicrosecondsPerOperation,
    long AllocatedBytes, double BytesPerOperation);
public sealed record Dev4FrameWorkload(int TargetFrameInterval, double FrameIntervalMs, int Frames, double VirtualSeconds,
    long PhysicsSubsteps, double OfflineElapsedMs, long AllocatedBytes, bool RealInteractiveFpsMeasured);
public sealed record Dev4PerformanceReport(string MeasurementKind, IReadOnlyList<Dev4Timing> Operations,
    IReadOnlyList<Dev4FrameWorkload> FrameWorkloads, long RetainedManagedBytes, string Disclaimer);

public static class Dev4Performance
{
    public static Dev4PerformanceReport Measure(int renderFrames = 40)
    {
        renderFrames = Math.Clamp(renderFrames, 4, 200); var operations = new List<Dev4Timing>();
        var rig = CharacterRigFactory.Create(); var pose = rig.Evaluate(); rig.Evaluate();
        operations.Add(Measure("skeleton.evaluate", 20000, i => rig.Evaluate()));
        var animation = new SkeletalAnimationEngine(rig); animation.Play(Dev4AnimationCatalog.All["walk"], 0, transitionMs: 0); animation.Sample(0);
        operations.Add(Measure("animation.sample", 20000, i => animation.Sample(i % 1200)));
        var ik = new InverseKinematics(); var ikRig = CharacterRigFactory.Create(); var start = ikRig.Evaluate().Bone(RigBones.FrontLeftUpper).WorldPosition;
        var target = start + new RigPoint(16, 32); ik.SolveTwoBone(ikRig, "front_left", target);
        operations.Add(Measure("ik.two_bone", 10000, i => ik.SolveTwoBone(ikRig, "front_left", target)));
        var physics = PhysicsEngine.CreateTestScene(); physics.Step(PhysicsEngine.FixedStep);
        operations.Add(Measure("physics.fixed_step", 100000, i => physics.Step(PhysicsEngine.FixedStep)));
        var renderer = new CharacterRenderer(); var attachments = new AttachmentEngine(); attachments.Attach("headphones"); attachments.Attach("guitar");
        var renderPose = CharacterRigFactory.Create().Evaluate(); var attached = attachments.Evaluate(renderPose); renderer.Render(renderPose, attached, width: 640, height: 480);
        operations.Add(Measure("render.rgba_640x480", renderFrames, i => renderer.Render(renderPose, attached, width: 640, height: 480)));
        var workloads = new List<Dev4FrameWorkload>(); foreach (int fps in new[] { 30, 60, 120 }) workloads.Add(FrameWorkload(fps, 600));
        long retained = GC.GetTotalMemory(true);
        return new("Offline synthetic workloads", operations, workloads, retained,
            "Offline computation timings only; no interactive window, presentation loop or real FPS was measured. 30/60/120 are virtual frame intervals.");
    }

    private static Dev4Timing Measure(string name, int iterations, Action<int> action)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++) action(i); watch.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return new(name, iterations, watch.Elapsed.TotalMilliseconds, watch.Elapsed.TotalMilliseconds * 1000 / iterations, allocated, allocated / (double)iterations);
    }

    private static Dev4FrameWorkload FrameWorkload(int fps, int frames)
    {
        var locomotion = new LocomotionEngine(CharacterRigFactory.Create()); locomotion.Start(LocomotionMode.Walk);
        var physics = PhysicsEngine.CreateTestScene(); float delta = 1f / fps; long allocated = GC.GetAllocatedBytesForCurrentThread(); var watch = Stopwatch.StartNew();
        for (int i = 0; i < frames; i++) { locomotion.Step(delta); physics.Step(delta); }
        watch.Stop(); allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        return new(fps, delta * 1000, frames, frames * delta, physics.TotalSubsteps, watch.Elapsed.TotalMilliseconds, allocated, false);
    }
}
