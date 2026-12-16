using VapePet.Core;

namespace VapePet.Simulation;

public sealed record IkTarget(string ChainId, RigPoint Target, bool Plant = false);
public sealed record IkResult(string ChainId, RigPoint RequestedTarget, RigPoint AppliedTarget,
    RigPoint EffectorPosition, bool Reached, bool Clamped, float Error)
{
    public bool Finite => RequestedTarget.Finite && AppliedTarget.Finite && EffectorPosition.Finite && float.IsFinite(Error);
}

public sealed class InverseKinematics
{
    private static readonly Dictionary<string, (string Upper, string Lower, string Effector)> Chains = new(StringComparer.Ordinal)
    {
        ["front_left"] = (RigBones.FrontLeftUpper, RigBones.FrontLeftLower, RigBones.FrontLeftPaw),
        ["front_right"] = (RigBones.FrontRightUpper, RigBones.FrontRightLower, RigBones.FrontRightPaw),
        ["back_left"] = (RigBones.BackLeftUpper, RigBones.BackLeftLower, RigBones.BackLeftPaw),
        ["back_right"] = (RigBones.BackRightUpper, RigBones.BackRightLower, RigBones.BackRightPaw)
    };

    public IkResult SolveTwoBone(CharacterRig rig, string chainId, RigPoint target, bool positiveBend = true)
    {
        if (!Chains.TryGetValue(chainId, out var chain)) throw new InvalidDataException("Unknown IK chain " + chainId);
        if (!target.Finite) throw new InvalidDataException("IK target must be finite");
        var display = rig.Evaluate(); var initial = rig.Evaluate(CharacterView.Front);
        float viewScale = display.View switch { CharacterView.Side => .78f, CharacterView.ThreeQuarter => .9f, CharacterView.Back => -1, _ => 1 };
        var rawTarget = new RigPoint(rig.RootPosition.X + (target.X - rig.RootPosition.X) / viewScale, target.Y);
        var upper = initial.Bone(chain.Upper); var lower = initial.Bone(chain.Lower); var effector = initial.Bone(chain.Effector);
        float firstLength = RigPoint.Distance(upper.WorldPosition, lower.WorldPosition);
        float secondLength = RigPoint.Distance(lower.WorldPosition, effector.WorldPosition);
        if (firstLength <= .001f || secondLength <= .001f) throw new InvalidDataException("IK chain has zero length");
        var delta = rawTarget - upper.WorldPosition; float distance = delta.Length;
        float minimum = Math.Abs(firstLength - secondLength) + .001f;
        float maximum = firstLength + secondLength - .001f;
        float clampedDistance = Math.Clamp(distance, minimum, maximum);
        var direction = distance < .0001f ? new RigPoint(0, 1) : delta / distance;
        var appliedRaw = upper.WorldPosition + direction * clampedDistance;
        bool clamped = Math.Abs(clampedDistance - distance) > .0001f;
        float cosine = Math.Clamp((clampedDistance * clampedDistance - firstLength * firstLength - secondLength * secondLength) /
            (2 * firstLength * secondLength), -1, 1);
        float relative = MathF.Acos(cosine) * 180 / MathF.PI * (positiveBend ? 1 : -1);
        float targetAngle = Orientation(direction);
        float correction = MathF.Atan2(secondLength * MathF.Sin(relative * MathF.PI / 180),
            firstLength + secondLength * MathF.Cos(relative * MathF.PI / 180)) * 180 / MathF.PI;
        rig.SetWorldAngle(chain.Upper, targetAngle - correction, initial);
        var afterUpper = rig.Evaluate(CharacterView.Front);
        rig.SetWorldAngle(chain.Lower, targetAngle - correction + relative, afterUpper);
        var afterLower = rig.Evaluate(CharacterView.Front);
        rig.SetWorldAngle(chain.Effector, afterLower.Bone(chain.Lower).WorldAngle - 8, afterLower);
        var final = rig.Evaluate(display.View); var actual = final.Point(chain.Effector);
        var applied = new RigPoint(rig.RootPosition.X + (appliedRaw.X - rig.RootPosition.X) * viewScale, appliedRaw.Y);
        float error = RigPoint.Distance(applied, actual);
        return new(chainId, target, applied, actual, !clamped && error <= .75f, clamped, error);
    }

    public IkResult PlantPaw(CharacterRig rig, string chainId, float worldX, float surfaceY)
    {
        if (!float.IsFinite(worldX) || !float.IsFinite(surfaceY)) throw new InvalidDataException("Plant coordinates invalid");
        return SolveTwoBone(rig, chainId, new(worldX, surfaceY));
    }

    public IkResult HoldTarget(CharacterRig rig, string chainId, RigPoint target, AttachmentEngine attachments,
        string instanceId, float rotation = 0, int depth = 36)
    {
        var result = SolveTwoBone(rig, chainId, target);
        if (!attachments.Active.ContainsKey(instanceId)) throw new InvalidDataException("Attachment instance missing");
        string effector = Chains[chainId].Effector;
        var placement = attachments.SetPlacement(instanceId, effector, RigPoint.Zero, rotation, depth);
        if (!placement.Success) throw new InvalidDataException(placement.Error);
        return result;
    }

    public float LookAt(CharacterRig rig, RigPoint target)
    {
        if (!target.Finite) throw new InvalidDataException("Look target must be finite");
        var pose = rig.Evaluate(); var head = pose.Bone(RigBones.Head);
        var direction = target - head.WorldPosition; if (direction.Length < .001f) return head.WorldAngle;
        float desired = Orientation(direction);
        rig.SetWorldAngle(RigBones.Head, desired, pose);
        return rig.LocalAngle(RigBones.Head);
    }

    public RigPose ApplyBodyPosture(CharacterRig rig, string posture, float amount = 1)
    {
        if (!float.IsFinite(amount) || amount is < 0 or > 1) throw new InvalidDataException("Posture amount invalid");
        var original = rig.RootPosition;
        switch (posture)
        {
            case "crouch":
                rig.SetLocalAngle(RigBones.Body, 12 * amount); rig.SetLocalAngle(RigBones.FrontLeftLower, 70 * amount);
                rig.SetLocalAngle(RigBones.FrontRightLower, 70 * amount); rig.RootPosition += new RigPoint(0, 16 * amount); break;
            case "stretch":
                rig.SetLocalAngle(RigBones.Spine, -22 * amount); rig.SetLocalAngle(RigBones.FrontLeftUpper, -55 * amount);
                rig.SetLocalAngle(RigBones.FrontRightUpper, -55 * amount); break;
            case "jump":
                rig.SetLocalAngle(RigBones.Body, -8 * amount); rig.SetLocalAngle(RigBones.FrontLeftLower, 65 * amount);
                rig.SetLocalAngle(RigBones.FrontRightLower, 65 * amount); rig.RootPosition += new RigPoint(0, -45 * amount); break;
            case "land":
                rig.SetLocalAngle(RigBones.Body, 10 * amount); rig.SetLocalAngle(RigBones.FrontLeftLower, 80 * amount);
                rig.SetLocalAngle(RigBones.FrontRightLower, 80 * amount); rig.RootPosition += new RigPoint(0, 12 * amount); break;
            default: throw new InvalidDataException("Unknown body posture " + posture);
        }
        var pose = rig.Evaluate(); rig.RootPosition = new(Math.Clamp(rig.RootPosition.X, original.X - 100, original.X + 100),
            Math.Clamp(rig.RootPosition.Y, original.Y - 100, original.Y + 100)); return pose;
    }

    public static float Orientation(RigPoint direction) => MathF.Atan2(-direction.X, direction.Y) * 180 / MathF.PI;
}
