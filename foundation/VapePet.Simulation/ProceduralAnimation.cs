using VapePet.Intelligence;

namespace VapePet.Simulation;

public readonly record struct SyntheticMusicInput(float Volume, float Bpm, float Intensity, float BeatPhase)
{
    public bool Valid => float.IsFinite(Volume) && Volume is >= 0 and <= 1 && float.IsFinite(Bpm) && Bpm is >= 0 and <= 240 &&
        float.IsFinite(Intensity) && Intensity is >= 0 and <= 1 && float.IsFinite(BeatPhase) && BeatPhase is >= 0 and <= 1;
}
public sealed record ProceduralContext(long TimeMs, EmotionVector Emotions, PersonalityVector Personality, string Activity,
    ResourceMode ResourceMode, SyntheticMusicInput Music = default);
public sealed record ProceduralFrame(RigPose Pose, IReadOnlyDictionary<string, float> Deltas, bool Blinking,
    float Intensity, string ActiveEvent);

public sealed class ProceduralAnimation
{
    private string activeEvent = "";
    private long eventStart, eventDuration;
    public float LastIntensity { get; private set; }

    public bool Trigger(string eventId, long timeMs, int durationMs = 450)
    {
        if (eventId is not ("startle" or "pet" or "notification" or "toy") || timeMs < 0 || durationMs is < 50 or > 5000) return false;
        activeEvent = eventId; eventStart = timeMs; eventDuration = durationMs; return true;
    }

    public ProceduralFrame Apply(CharacterRig rig, RigPose basePose, ProceduralContext context, CharacterView view = CharacterView.Side)
    {
        if (context.TimeMs < 0 || context.Activity.Length > 80 || !context.Music.Valid || !Enum.IsDefined(context.ResourceMode)) throw new InvalidDataException("Procedural context invalid");
        rig.RestorePose(basePose); var deltas = new Dictionary<string, float>(StringComparer.Ordinal);
        float resource = context.ResourceMode switch { ResourceMode.Performance => .9f, ResourceMode.Economy => .5f, ResourceMode.Quiet => .25f, ResourceMode.Idle => .12f, _ => 1 };
        float activity = context.Activity switch { "sleep" or "rest" => .25f, "work" or "read" => .45f, "run" or "dance" or "play" => 1.15f, _ => .8f };
        float intensity = Math.Clamp(resource * activity * (.45f + context.Emotions.Energy * .55f), 0, 1.2f); LastIntensity = intensity;
        float t = context.TimeMs / 1000f; float personality = context.Personality.Playfulness;
        float breath = MathF.Sin(t * MathF.PI * 2 * (.18f + context.Emotions.Energy * .17f)) * (1.2f + context.Emotions.Calm) * intensity;
        Add(rig, deltas, RigBones.Spine, breath); Add(rig, deltas, RigBones.Body, breath * .25f);
        float tail = MathF.Sin(t * (1.1f + personality * 2.2f)) * (3 + 13 * personality + context.Emotions.Joy * 5) * intensity;
        Add(rig, deltas, RigBones.TailBase, tail); Add(rig, deltas, RigBones.TailMid, tail * .65f); Add(rig, deltas, RigBones.TailTip, -tail * .4f);
        float ears = MathF.Sin(t * 1.7f + .8f) * (2 + context.Emotions.Curiosity * 5) * intensity;
        Add(rig, deltas, "ear_left", ears); Add(rig, deltas, "ear_right", -ears * .8f);
        float look = MathF.Sin(t * .43f) * context.Emotions.Curiosity * context.Personality.Curiosity * 8 * intensity;
        Add(rig, deltas, "eye_left", look); Add(rig, deltas, "eye_right", look); Add(rig, deltas, RigBones.Head, look * .3f);
        if (context.Activity is "sleep" or "rest") { Add(rig, deltas, RigBones.Neck, 8 * context.Emotions.Sleepiness); Add(rig, deltas, Dev4BoneNames.EyelidLeft(), 70 * context.Emotions.Sleepiness); Add(rig, deltas, Dev4BoneNames.EyelidRight(), 70 * context.Emotions.Sleepiness); }
        int blinkPeriod = 2900 + (int)((1 - context.Emotions.Energy) * 1800); long blinkTime = (context.TimeMs + 733) % blinkPeriod;
        bool blinking = context.Activity != "sleep" && blinkTime < 125;
        if (blinking) { Add(rig, deltas, Dev4BoneNames.EyelidLeft(), 75); Add(rig, deltas, Dev4BoneNames.EyelidRight(), 75); }
        if (context.Music.Volume > 0 && context.Music.Bpm > 0)
        {
            float beat = MathF.Sin(context.Music.BeatPhase * MathF.PI * 2) * context.Music.Volume * context.Music.Intensity * context.Personality.Musicality;
            Add(rig, deltas, RigBones.Head, beat * 8); Add(rig, deltas, RigBones.Body, beat * 4); Add(rig, deltas, RigBones.TailMid, beat * 12);
        }
        string currentEvent = "";
        if (activeEvent.Length > 0 && context.TimeMs >= eventStart && context.TimeMs <= eventStart + eventDuration)
        {
            currentEvent = activeEvent; float p = (context.TimeMs - eventStart) / (float)eventDuration; float envelope = MathF.Sin(p * MathF.PI);
            switch (activeEvent)
            {
                case "startle": Add(rig, deltas, RigBones.Body, -12 * envelope); Add(rig, deltas, "ear_left", -25 * envelope); Add(rig, deltas, "ear_right", 25 * envelope); break;
                case "pet": Add(rig, deltas, RigBones.Head, 12 * envelope); Add(rig, deltas, RigBones.TailBase, 18 * envelope); break;
                case "notification": Add(rig, deltas, RigBones.Head, -15 * envelope); Add(rig, deltas, "eye_left", 12 * envelope); break;
                case "toy": Add(rig, deltas, RigBones.Spine, -10 * envelope); Add(rig, deltas, RigBones.FrontRightUpper, -20 * envelope); break;
            }
        }
        else if (context.TimeMs > eventStart + eventDuration) activeEvent = "";
        return new(rig.Evaluate(view), deltas, blinking, intensity, currentEvent);
    }

    private static void Add(CharacterRig rig, Dictionary<string, float> deltas, string bone, float delta)
    {
        float before = rig.LocalAngle(bone); float after = rig.SetLocalAngle(bone, before + delta); deltas[bone] = after - before;
    }
}
