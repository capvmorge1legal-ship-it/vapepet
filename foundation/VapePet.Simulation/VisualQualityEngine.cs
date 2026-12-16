using VapePet.Core;

namespace VapePet.Simulation;

public sealed record VisualIssue(string Code, string Subject, string Detail);
public sealed record VisualQualityReport(bool Success, IReadOnlyList<VisualIssue> Issues, int CheckedPoses,
    int CheckedAttachments, int CheckedClips, double MaximumJointDelta, double MaximumRootStep, double MaximumAcceleration)
{
    public static VisualQualityReport Empty => new(true, [], 0, 0, 0, 0, 0, 0);
}

public sealed class VisualQualityEngine
{
    public float MaximumJointStep { get; set; } = 110;
    public float MaximumRootStep { get; set; } = 150;
    public float MaximumAcceleration { get; set; } = 7000;
    public float MaximumAttachmentError { get; set; } = .1f;
    public float MaximumStanceSlip { get; set; } = 2;

    public VisualQualityReport InspectClip(AnimationClip clip)
    {
        var issues = new List<VisualIssue>(); var validation = clip.Validate();
        if (!validation.Success) return new(false, [new("corrupt_clip", clip.Id, validation.Error ?? "Invalid clip")], 0, 0, 1, 0, 0, 0);
        double maximumJoint = 0, maximumRoot = 0;
        for (int i = 1; i < clip.Keys.Count; i++)
        {
            var a = clip.Keys[i - 1]; var b = clip.Keys[i];
            maximumRoot = Math.Max(maximumRoot, RigPoint.Distance(a.RootOffset, b.RootOffset));
            foreach (string name in a.Angles.Keys.Concat(b.Angles.Keys).Distinct(StringComparer.Ordinal))
                maximumJoint = Math.Max(maximumJoint, Math.Abs(CharacterRig.AngleDelta(a.Angles.GetValueOrDefault(name), b.Angles.GetValueOrDefault(name))));
        }
        if (clip.Loop)
        {
            var first = clip.Keys[0]; var last = clip.Keys[^1];
            double seam = RigPoint.Distance(first.RootOffset, last.RootOffset);
            foreach (string name in first.Angles.Keys.Concat(last.Angles.Keys).Distinct(StringComparer.Ordinal))
                seam = Math.Max(seam, Math.Abs(CharacterRig.AngleDelta(first.Angles.GetValueOrDefault(name), last.Angles.GetValueOrDefault(name))));
            if (seam > .001) issues.Add(new("loop_seam", clip.Id, "Endpoint difference " + seam));
        }
        if (maximumJoint > 180) issues.Add(new("key_pose_jump", clip.Id, "Joint key delta " + maximumJoint));
        if (maximumRoot > 250) issues.Add(new("key_root_jump", clip.Id, "Root key delta " + maximumRoot));
        return new(issues.Count == 0, issues, clip.Keys.Count, 0, 1, maximumJoint, maximumRoot, 0);
    }

    public VisualQualityReport InspectPose(CharacterRig rig, RigPose pose, RigPose? previous = null, float deltaSeconds = 1f / 60,
        IReadOnlyList<AttachmentFrame>? attachments = null, PhysicsBounds? worldBounds = null, RigPoint? previousVelocity = null,
        RigPoint? velocity = null, LocomotionFrame? locomotion = null)
    {
        var issues = new List<VisualIssue>(); attachments ??= []; double maxJoint = 0, maxRoot = 0, maxAcceleration = 0;
        if (!pose.RootPosition.Finite || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0) issues.Add(new("non_finite", rig.Id, "Root or timestep invalid"));
        foreach (var definition in rig.Definitions)
        {
            if (!pose.Bones.TryGetValue(definition.Id, out var bone) || !bone.WorldPosition.Finite || !float.IsFinite(bone.WorldAngle) ||
                !pose.LocalAngles.TryGetValue(definition.Id, out float angle) || !float.IsFinite(angle))
            { issues.Add(new("non_finite", definition.Id, "Missing or invalid transform")); continue; }
            if (angle < definition.MinAngle - .001f || angle > definition.MaxAngle + .001f) issues.Add(new("joint_limit", definition.Id, "Local angle " + angle));
            if (previous is not null && previous.LocalAngles.TryGetValue(definition.Id, out float old))
            {
                double delta = Math.Abs(CharacterRig.AngleDelta(old, angle)); maxJoint = Math.Max(maxJoint, delta);
                if (delta > MaximumJointStep) issues.Add(new("pose_jump", definition.Id, "Angle delta " + delta));
            }
        }
        if (previous is not null)
        {
            maxRoot = RigPoint.Distance(previous.RootPosition, pose.RootPosition);
            if (maxRoot > MaximumRootStep) issues.Add(new("root_jump", rig.Id, "Root delta " + maxRoot));
        }
        if (previousVelocity is RigPoint previousSpeed && velocity is RigPoint currentSpeed && previousSpeed.Finite && currentSpeed.Finite)
        {
            maxAcceleration = (currentSpeed - previousSpeed).Length / deltaSeconds;
            if (maxAcceleration > MaximumAcceleration) issues.Add(new("acceleration", rig.Id, "Acceleration " + maxAcceleration));
        }
        if (worldBounds is PhysicsBounds bounds)
        {
            if (!bounds.Valid || pose.RootPosition.X < bounds.Left || pose.RootPosition.X > bounds.Right || pose.RootPosition.Y < bounds.Top || pose.RootPosition.Y > bounds.Bottom)
                issues.Add(new("world_bounds", rig.Id, "Root outside virtual world"));
        }
        int checkedAttachments = 0;
        foreach (var item in attachments)
        {
            checkedAttachments++; if (!item.Bounds.Finite || !item.WorldPosition.Finite || !item.Anchor.Finite) { issues.Add(new("attachment_non_finite", item.InstanceId, "Invalid transform")); continue; }
            var definition = rig.Definitions.FirstOrDefault(x => x.Id == item.BoneId);
            if (definition is null) { issues.Add(new("attachment_anchor", item.InstanceId, "Unknown bone")); continue; }
            var bone = pose.Bone(item.BoneId); float viewScale = pose.View switch { CharacterView.Side => .78f, CharacterView.ThreeQuarter => .9f, _ => 1 };
            var source = AttachmentEngine.BuiltIn().GetValueOrDefault(item.AttachmentId);
            if (source is not null)
            {
                var local = new RigPoint(source.LocalOffset.X * viewScale, source.LocalOffset.Y) * bone.Scale;
                var expected = bone.WorldPosition + local.Rotate(bone.WorldAngle);
                float error = RigPoint.Distance(expected, item.WorldPosition);
                if (error > MaximumAttachmentError) issues.Add(new("attachment_drift", item.InstanceId, "Transform error " + error));
            }
            if (pose.View == CharacterView.Back && source?.Kind == "handheld" && item.Depth >= 0) issues.Add(new("depth_order", item.InstanceId, "Handheld prop is in front of back view"));
            if (item.AttachmentId == "guitar" && item.Visible)
            {
                var head = pose.Bone(RigBones.Head); var face = new OrientedRect(head.WorldPosition, 58 * head.Scale, 58 * head.Scale, head.WorldAngle);
                if (item.Bounds.Intersects(face)) issues.Add(new("prop_intersection", item.InstanceId, "Guitar intersects head bounds"));
            }
        }
        if (locomotion is not null)
            foreach (var foot in locomotion.Feet.Where(x => x.Stance && Math.Abs(locomotion.Velocity.X) >= 2))
                if (foot.Slip > MaximumStanceSlip) issues.Add(new("stance_slide", foot.ChainId, "Support slip " + foot.Slip));
        return new(issues.Count == 0, issues, 1, checkedAttachments, 0, maxJoint, maxRoot, maxAcceleration);
    }

    public VisualQualityReport CatalogReport()
    {
        var reports = Dev4AnimationCatalog.All.Values.Select(InspectClip).ToArray(); var issues = reports.SelectMany(x => x.Issues).ToArray();
        return new(issues.Length == 0, issues, reports.Sum(x => x.CheckedPoses), 0, reports.Length,
            reports.Max(x => x.MaximumJointDelta), reports.Max(x => x.MaximumRootStep), 0);
    }

    public VisualQualityReport OfflineRenderReport()
    {
        var renderer = new CharacterRenderer(); var issues = new List<VisualIssue>(); int poses = 0;
        foreach (var clip in Dev4AnimationCatalog.All.Values)
        {
            var rig = CharacterRigFactory.Create(); var engine = new SkeletalAnimationEngine(rig); engine.Play(clip, 0, transitionMs: 0);
            var frame = renderer.Render(engine.Sample(clip.DurationMs / 2).Pose, width: 160, height: 120);
            // The full-size character is intentionally cropped in this small smoke render; only finite output and timing are checked here.
            if (frame.RenderNanos <= 0 || frame.Width != 160 || frame.Height != 120) issues.Add(new("offline_render", clip.Id, "Render did not produce a frame")); poses++;
        }
        return new(issues.Count == 0, issues, poses, 0, Dev4AnimationCatalog.All.Count, 0, 0, 0);
    }
}
