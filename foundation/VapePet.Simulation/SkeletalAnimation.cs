using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public enum AnimationCurve { Linear, SmoothStep, EaseIn, EaseOut }
public sealed record PhaseMarker(string Id, int TimeMs);
public sealed record AnimationKey(int TimeMs, Dictionary<string, float> Angles, RigPoint RootOffset, AnimationCurve Curve = AnimationCurve.SmoothStep);

public sealed class AnimationClip
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = "";
    public int DurationMs { get; set; }
    public bool Loop { get; set; }
    public List<AnimationKey> Keys { get; set; } = [];
    public List<PhaseMarker> Markers { get; set; } = [];
    public string DefaultLayer { get; set; } = "base";
    public AnimationClip Clone() => JsonSerializer.Deserialize<AnimationClip>(JsonSerializer.Serialize(this)) ?? throw new InvalidDataException("Clip clone failed");
    public OperationResult Validate()
    {
        if (Version != 1 || string.IsNullOrWhiteSpace(Id) || Id.Length > 80 || DurationMs is < 100 or > 60000 || Keys.Count is < 2 or > 256 || Markers.Count > 64) return OperationResult.Fail("Clip identity/count/duration invalid");
        if (Keys[0].TimeMs != 0 || Keys[^1].TimeMs != DurationMs) return OperationResult.Fail("Clip must start at zero and end at DurationMs");
        int previous = -1; var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in Keys)
        {
            if (key.TimeMs <= previous || key.TimeMs > DurationMs || key.Angles.Count > 64 || !key.RootOffset.Finite || !Enum.IsDefined(key.Curve)) return OperationResult.Fail("Invalid keyframe ordering/values");
            previous = key.TimeMs;
            foreach (var angle in key.Angles) if (string.IsNullOrWhiteSpace(angle.Key) || !float.IsFinite(angle.Value) || Math.Abs(angle.Value) > 720) return OperationResult.Fail("Invalid joint track");
        }
        foreach (var marker in Markers) if (!ids.Add(marker.Id) || marker.TimeMs < 0 || marker.TimeMs > DurationMs) return OperationResult.Fail("Invalid phase marker");
        return OperationResult.Ok();
    }
    public AnimationKey Sample(float timeMs)
    {
        if (!Validate().Success) throw new InvalidDataException("Cannot sample invalid clip " + Id);
        float time = Loop ? ((timeMs % DurationMs) + DurationMs) % DurationMs : Math.Clamp(timeMs, 0, DurationMs);
        int index = Keys.FindIndex(x => x.TimeMs > time); if (index < 0) index = Keys.Count - 1; if (index == 0) index = 1;
        var a = Keys[index - 1]; var b = Keys[index]; float t = Math.Clamp((time - a.TimeMs) / (float)(b.TimeMs - a.TimeMs), 0, 1);
        t = a.Curve switch { AnimationCurve.Linear => t, AnimationCurve.EaseIn => t * t, AnimationCurve.EaseOut => 1 - (1 - t) * (1 - t), _ => t * t * (3 - 2 * t) };
        var names = a.Angles.Keys.Concat(b.Angles.Keys).Distinct(StringComparer.Ordinal); var angles = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (string name in names) angles[name] = CharacterRig.LerpAngle(a.Angles.GetValueOrDefault(name), b.Angles.GetValueOrDefault(name), t);
        return new((int)time, angles, RigPoint.Lerp(a.RootOffset, b.RootOffset, t), a.Curve);
    }
    public string Signature() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(';', Keys.Select(k => k.TimeMs + ":" + k.RootOffset + ":" + string.Join(',', k.Angles.OrderBy(x => x.Key).Select(x => x.Key + "=" + x.Value.ToString("R")))))))).ToLowerInvariant();
}

public sealed record AnimationLayerState(string Name, AnimationClip Clip, long StartedMs, float Speed, float Weight, long? RunId = null);
public sealed record CharacterAnimationFrame(long TimeMs, RigPose Pose, string ClipId, string Phase, ExecutionEvidence Evidence = ExecutionEvidence.Simulated);

public sealed class SkeletalAnimationEngine
{
    private readonly CharacterRig rig;
    private readonly Dictionary<string, AnimationLayerState> layers = new(StringComparer.Ordinal);
    private readonly RigPose restPose;
    private RigPose? transitionFrom, lastPose;
    private long transitionStart, transitionDuration;
    public CharacterView View { get; set; } = CharacterView.Side;
    public RigPoint RootPosition { get => rig.RootPosition; set => rig.RootPosition = value; }
    public IReadOnlyDictionary<string, AnimationLayerState> Layers => layers;
    public int CompletedTransitions { get; private set; }
    public SkeletalAnimationEngine(CharacterRig value) { rig = value; restPose = rig.Evaluate(); lastPose = restPose; }
    public void Play(AnimationClip clip, long timeMs, string? layer = null, float speed = 1, int transitionMs = 180, float weight = 1, long? runId = null)
    {
        if (!clip.Validate().Success || !float.IsFinite(speed) || speed is <= 0 or > 8 || !float.IsFinite(weight) || weight is < 0 or > 1 || transitionMs is < 0 or > 5000) throw new InvalidDataException("Animation playback parameters invalid");
        CaptureTransition(timeMs, transitionMs); layers[layer ?? clip.DefaultLayer] = new(layer ?? clip.DefaultLayer, clip.Clone(), timeMs, speed, weight, runId);
    }
    public void StopLayer(string name, long timeMs, int transitionMs = 120) { CaptureTransition(timeMs, transitionMs); layers.Remove(name); }
    public void Cancel(long timeMs, AnimationClip idle, int transitionMs = 160)
    {
        CaptureTransition(timeMs, transitionMs); layers.Clear(); layers["base"] = new("base", idle.Clone(), timeMs, 1, 1);
    }
    internal void RecoverRun(long runId, long timeMs, AnimationClip idle, bool blend = true)
    {
        var owned = layers.Values.Where(layer => layer.RunId == runId).Select(layer => layer.Name).ToArray();
        if (owned.Length == 0) return;
        if (blend || layers.GetValueOrDefault("base")?.RunId == runId)
        {
            transitionFrom = lastPose?.Clone() ?? rig.Evaluate(View);
            transitionStart = timeMs;
            transitionDuration = 160;
        }
        foreach (string layer in owned) layers.Remove(layer);
        if (!layers.ContainsKey("base")) layers["base"] = new("base", idle.Clone(), timeMs, 1, 1);
    }
    public CharacterAnimationFrame Sample(long timeMs)
    {
        var target = new Dictionary<string, float>(restPose.LocalAngles, StringComparer.Ordinal); RigPoint offset = RigPoint.Zero; string clipId = "rest", phase = "None";
        foreach (var layer in layers.Values.OrderBy(x => x.Name == "base" ? 0 : 1).ThenBy(x => x.Name, StringComparer.Ordinal))
        {
            var key = layer.Clip.Sample((timeMs - layer.StartedMs) * layer.Speed);
            foreach (var angle in key.Angles) target[angle.Key] = layer.Name == "base" ? angle.Value : CharacterRig.LerpAngle(target.GetValueOrDefault(angle.Key), angle.Value, layer.Weight);
            offset += key.RootOffset * layer.Weight;
            if (layer.Name == "base") { clipId = layer.Clip.Id; phase = Phase(layer.Clip, key.TimeMs); }
        }
        foreach (var angle in target) rig.SetLocalAngle(angle.Key, angle.Value);
        rig.RootPosition = RootPosition + offset; var evaluated = rig.Evaluate(View); rig.RootPosition = RootPosition - offset;
        if (transitionFrom is not null)
        {
            float t = transitionDuration == 0 ? 1 : Math.Clamp((timeMs - transitionStart) / (float)transitionDuration, 0, 1); t = t * t * (3 - 2 * t);
            evaluated = RigPose.Blend(transitionFrom, evaluated, t); if (t >= 1) { transitionFrom = null; CompletedTransitions++; }
        }
        lastPose = evaluated.Clone(); return new(timeMs, evaluated, clipId, phase);
    }
    public RigPose CurrentPose(long timeMs) => Sample(timeMs).Pose;
    private void CaptureTransition(long timeMs, int duration)
    {
        RigPose from = lastPose is null ? rig.Evaluate(View) : Sample(timeMs).Pose;
        transitionFrom = from.Clone(); transitionStart = timeMs; transitionDuration = duration;
    }
    private static string Phase(AnimationClip clip, int time) => clip.Markers.Where(x => x.TimeMs <= time).OrderByDescending(x => x.TimeMs).FirstOrDefault()?.Id ?? clip.Markers.FirstOrDefault()?.Id ?? "Perform";
}

public static class Dev4AnimationCatalog
{
    public static IReadOnlyDictionary<string, AnimationClip> All { get; } = Build();
    private static AnimationKey K(int t, float x = 0, float y = 0, params string[] angles) => new(t, angles.Chunk(2).ToDictionary(x => x[0], x => float.Parse(x[1], System.Globalization.CultureInfo.InvariantCulture)), new(x, y));
    private static AnimationKey K(int t, string firstAngle, params string[] remaining) => K(t, 0, 0, new[] { firstAngle }.Concat(remaining).ToArray());
    private static AnimationClip Loop(string id, int duration, AnimationKey middle, params string[] phases)
    {
        var first = K(0); var last = K(duration); var mid = middle with { TimeMs = duration / 2 };
        return new() { Id = id, DurationMs = duration, Loop = true, Keys = [first, mid, last], Markers = phases.Select((x, i) => new PhaseMarker(x, i * duration / Math.Max(1, phases.Length))).ToList() };
    }
    private static AnimationClip Once(string id, int duration, AnimationKey middle, AnimationKey end, params string[] phases) => new() { Id = id, DurationMs = duration, Keys = [K(0), middle with { TimeMs = duration / 2 }, end with { TimeMs = duration }], Markers = phases.Select((x, i) => new PhaseMarker(x, i * duration / Math.Max(1, phases.Length))).ToList() };
    private static IReadOnlyDictionary<string, AnimationClip> Build()
    {
        var clips = new[]
        {
            Loop("idle",4000,K(0,0,-2,Dev4BoneNames.Spine(),"2",Dev4BoneNames.Head(),"-2"),"Prepare","Perform","Finish"),
            Loop("breathing",3200,K(0,0,-3,Dev4BoneNames.Body(),"2",Dev4BoneNames.Spine(),"-3"),"Inhale","Exhale"),
            Loop("blink",240,K(0,Dev4BoneNames.EyelidLeft(),"70",Dev4BoneNames.EyelidRight(),"70"),"Open","Closed","Reopen"),
            Loop("walk",1200,K(0,12,0,Dev4BoneNames.FrontLeftUpper(),"24",Dev4BoneNames.FrontRightUpper(),"-24",Dev4BoneNames.BackLeftUpper(),"-20",Dev4BoneNames.BackRightUpper(),"20",Dev4BoneNames.TailBase(),"82"),"Contact","Swing"),
            Loop("run",700,K(0,24,-8,Dev4BoneNames.FrontLeftUpper(),"48",Dev4BoneNames.FrontRightUpper(),"-48",Dev4BoneNames.BackLeftUpper(),"-45",Dev4BoneNames.BackRightUpper(),"45",Dev4BoneNames.Spine(),"8"),"Flight","Contact"),
            Loop("backup",1350,K(0,-10,0,Dev4BoneNames.FrontLeftUpper(),"-20",Dev4BoneNames.FrontRightUpper(),"20",Dev4BoneNames.Head(),"-8"),"Backward","Plant"),
            Loop("turn",1000,K(0,Dev4BoneNames.Body(),"18",Dev4BoneNames.Head(),"-25",Dev4BoneNames.TailBase(),"110"),"TurnLeft","TurnRight"),
            Once("jump",900,K(0,20,-105,Dev4BoneNames.FrontLeftLower(),"70",Dev4BoneNames.BackLeftLower(),"75",Dev4BoneNames.Body(),"-8"),K(0,0,0,Dev4BoneNames.FrontLeftLower(),"35",Dev4BoneNames.BackLeftLower(),"40"),"Prepare","Air","Land"),
            Once("land",550,K(0,0,18,Dev4BoneNames.Body(),"12",Dev4BoneNames.FrontLeftLower(),"85",Dev4BoneNames.BackLeftLower(),"80"),K(0),"Impact","Recover"),
            Loop("sneak",1600,K(0,7,8,Dev4BoneNames.Body(),"8",Dev4BoneNames.FrontLeftUpper(),"16",Dev4BoneNames.BackRightUpper(),"-16",Dev4BoneNames.Head(),"-6"),"Crouch","Step"),
            Once("stretch",1400,K(0,0,-12,Dev4BoneNames.Spine(),"-25",Dev4BoneNames.FrontLeftUpper(),"-65",Dev4BoneNames.FrontRightUpper(),"-65",Dev4BoneNames.TailBase(),"125"),K(0),"Reach","Hold","Release"),
            Once("yawn",1200,K(0,0,-4,Dev4BoneNames.Head(),"-12",Dev4BoneNames.Mouth(),"28",Dev4BoneNames.EyelidLeft(),"45",Dev4BoneNames.EyelidRight(),"45"),K(0),"Open","Yawn","Close"),
            Loop("groom",1500,K(0,Dev4BoneNames.Head(),"24",Dev4BoneNames.FrontRightUpper(),"-70",Dev4BoneNames.FrontRightLower(),"105",Dev4BoneNames.TailBase(),"90"),"Lick","Wipe"),
            Loop("sleep",5000,K(0,0,14,Dev4BoneNames.Body(),"18",Dev4BoneNames.Neck(),"25",Dev4BoneNames.EyelidLeft(),"75",Dev4BoneNames.EyelidRight(),"75",Dev4BoneNames.TailBase(),"145"),"Sleep","Dream"),
            Loop("yarn",950,K(0,6,0,Dev4BoneNames.FrontLeftUpper(),"-45",Dev4BoneNames.FrontRightUpper(),"35",Dev4BoneNames.Head(),"12",Dev4BoneNames.TailTip(),"-35"),"Bat","Catch"),
            Loop("ball_chase",800,K(0,28,-5,Dev4BoneNames.FrontLeftUpper(),"42",Dev4BoneNames.BackLeftUpper(),"-42",Dev4BoneNames.Head(),"-10",Dev4BoneNames.TailBase(),"105"),"Chase","Reach"),
            Loop("guitar",900,K(0,Dev4BoneNames.FrontLeftUpper(),"-55",Dev4BoneNames.FrontRightUpper(),"48",Dev4BoneNames.FrontRightLower(),"70",Dev4BoneNames.Head(),"-8",Dev4BoneNames.TailMid(),"25"),"Strum","Accent"),
            Loop("dance",1000,K(0,0,-14,Dev4BoneNames.Body(),"-12",Dev4BoneNames.Head(),"14",Dev4BoneNames.FrontLeftUpper(),"-40",Dev4BoneNames.FrontRightUpper(),"40",Dev4BoneNames.TailBase(),"120"),"Step","Sway"),
            Loop("drink",1800,K(0,Dev4BoneNames.Head(),"18",Dev4BoneNames.Mouth(),"18",Dev4BoneNames.FrontRightUpper(),"-78",Dev4BoneNames.FrontRightLower(),"100"),"Lift","Sip","Lower"),
            Loop("read",2400,K(0,Dev4BoneNames.Head(),"12",Dev4BoneNames.FrontLeftUpper(),"-52",Dev4BoneNames.FrontRightUpper(),"-52",Dev4BoneNames.EyeLeft(),"8",Dev4BoneNames.EyeRight(),"-8"),"Read","TurnPage")
        };
        var result = clips.ToDictionary(x => x.Id, StringComparer.Ordinal); foreach (var clip in clips) if (!clip.Validate().Success) throw new InvalidDataException(clip.Id);
        return result;
    }
    public static string MapRc2(string animationId) => animationId switch
    {
        "walk" => "walk", "run" => "run", "backup" => "backup", "turn" => "turn", "hop" or "startle_hop" => "jump", "sneak" or "stalk" => "sneak",
        "full_stretch" => "stretch", "yawn" => "yawn", "groom_face" or "paw_lick" => "groom", "sleepy" or "curl_up" => "sleep", "yarn" => "yarn", "ball" => "ball_chase",
        "dance_rock" or "air_guitar" => "guitar", "coffee" => "drink", "book" => "read", "dance_chill" or "dance_neutral" => "dance", _ => ""
    };
    public static IReadOnlyList<object> Rc2MigrationMap() => AnimationCatalog.All.Keys.Order().Select(id => (object)new { Rc2Id = id, Dev4Clip = MapRc2(id), Status = MapRc2(id).Length > 0 ? "procedural-equivalent" : "source-review-required", SourceTransferred = false }).ToArray();
}

public sealed class DirectorRigAdapter
{
    private readonly SkeletalAnimationEngine engine;
    private readonly AttachmentEngine? attachments;
    private long runId, correlationId, lastTimeMs, retiredThrough;
    private bool displayedRunStopped;

    public DirectorRigAdapter(SkeletalAnimationEngine value, AttachmentEngine? attachments = null)
    {
        engine = value;
        this.attachments = attachments;
    }

    public CharacterAnimationFrame Apply(ExecutionReceipt receipt, long virtualTimeMs)
    {
        if (receipt.Evidence == ExecutionEvidence.Live) throw new InvalidDataException("Offline rig adapter cannot assert Live evidence");
        lastTimeMs = Math.Max(lastTimeMs, virtualTimeMs);
        if (receipt.RunId <= 0 || (receipt.RunId == runId && receipt.CorrelationId != correlationId))
            return engine.Sample(lastTimeMs);

        bool stopped = receipt.State == ExecutionState.Cancelling ||
            (receipt.State == ExecutionState.Recovery &&
                (receipt.Reason == "Completed" || receipt.Reason?.StartsWith("Cancelled", StringComparison.Ordinal) == true));
        if (stopped)
        {
            // The producer issues monotonically increasing IDs. A terminal receipt retires
            // any undisplayed earlier run, while an older displayed run keeps its own pose.
            retiredThrough = Math.Max(retiredThrough, receipt.RunId);
            if (receipt.RunId == runId) displayedRunStopped = true;
            engine.RecoverRun(receipt.RunId, lastTimeMs, Dev4AnimationCatalog.All["idle"], receipt.RunId == runId);
            attachments?.DetachRun(receipt.RunId);
        }
        else if (receipt.RunId >= runId && (receipt.RunId > retiredThrough ||
            receipt.RunId == runId && !displayedRunStopped))
        {
            if (receipt.RunId > runId)
            {
                if (runId != 0)
                {
                    engine.RecoverRun(runId, lastTimeMs, Dev4AnimationCatalog.All["idle"]);
                    attachments?.DetachRun(runId);
                }
                runId = receipt.RunId;
                correlationId = receipt.CorrelationId;
                displayedRunStopped = false;
            }

            string mapped = Dev4AnimationCatalog.MapRc2(receipt.AnimationId);
            if (mapped.Length == 0) mapped = "idle";
            var layer = engine.Layers.GetValueOrDefault("base");
            if (layer?.RunId != runId || layer.Clip.Id != mapped)
                engine.Play(Dev4AnimationCatalog.All[mapped], lastTimeMs, runId: runId);
        }

        return engine.Sample(lastTimeMs);
    }
}

internal static class Dev4BoneNames
{
    public static string EyelidLeft() => "eyelid_left"; public static string EyelidRight() => "eyelid_right";
    public static string FrontLeftUpper() => RigBones.FrontLeftUpper; public static string FrontRightUpper() => RigBones.FrontRightUpper;
    public static string BackLeftUpper() => RigBones.BackLeftUpper; public static string BackRightUpper() => RigBones.BackRightUpper;
    public static string Head() => RigBones.Head; public static string Body() => RigBones.Body; public static string Spine() => RigBones.Spine; public static string Neck() => RigBones.Neck;
    public static string TailBase() => RigBones.TailBase; public static string TailMid() => RigBones.TailMid; public static string TailTip() => RigBones.TailTip;
    public static string Mouth() => RigBones.Mouth; public static string FrontLeftLower() => RigBones.FrontLeftLower; public static string FrontRightLower() => RigBones.FrontRightLower;
    public static string BackLeftLower() => RigBones.BackLeftLower; public static string EyeLeft() => "eye_left"; public static string EyeRight() => "eye_right";
}
