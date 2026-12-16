using VapePet.Core;

namespace VapePet.Intelligence;

public enum PersonalityPreset { Balanced, Curious, Calm, Playful, Sleepy, Adventurous }

public readonly record struct PersonalityVector(float Curiosity, float Activity, float Sociability,
    float Calm, float Playfulness, float Caution, float Persistence, float Independence,
    float Exploration, float Musicality)
{
    public static PersonalityVector For(PersonalityPreset preset) => preset switch
    {
        PersonalityPreset.Curious => new(.86f,.58f,.55f,.46f,.63f,.38f,.57f,.64f,.88f,.48f),
        PersonalityPreset.Calm => new(.38f,.30f,.42f,.88f,.32f,.67f,.45f,.58f,.31f,.35f),
        PersonalityPreset.Playful => new(.69f,.79f,.72f,.35f,.93f,.29f,.61f,.44f,.65f,.72f),
        PersonalityPreset.Sleepy => new(.31f,.19f,.36f,.81f,.28f,.63f,.34f,.52f,.25f,.28f),
        PersonalityPreset.Adventurous => new(.90f,.88f,.58f,.28f,.75f,.18f,.77f,.79f,.94f,.59f),
        _ => new(.55f,.52f,.52f,.58f,.55f,.48f,.53f,.52f,.54f,.50f)
    };

    public PersonalityVector ClampTo(PersonalityVector origin) => new(
        Clamp(Curiosity,origin.Curiosity),Clamp(Activity,origin.Activity),Clamp(Sociability,origin.Sociability),
        Clamp(Calm,origin.Calm),Clamp(Playfulness,origin.Playfulness),Clamp(Caution,origin.Caution),
        Clamp(Persistence,origin.Persistence),Clamp(Independence,origin.Independence),
        Clamp(Exploration,origin.Exploration),Clamp(Musicality,origin.Musicality));
    private static float Clamp(float value, float origin) => Math.Clamp(value, Math.Max(0,origin-.2f), Math.Min(1,origin+.2f));
}

public sealed class PersonalityModel
{
    private PersonalityVector origin;
    public PersonalityModel(PersonalityPreset preset) { Preset = preset; origin = Value = PersonalityVector.For(preset); }
    public PersonalityPreset Preset { get; private set; }
    public PersonalityVector Value { get; private set; }
    public PersonalityVector Origin => origin;
    public bool Locked { get; private set; }
    public OperationResult Restore(PersonalityPreset preset,PersonalityVector savedOrigin,PersonalityVector savedValue,bool locked)
    {
        float[] values=[savedOrigin.Curiosity,savedOrigin.Activity,savedOrigin.Sociability,savedOrigin.Calm,savedOrigin.Playfulness,
            savedOrigin.Caution,savedOrigin.Persistence,savedOrigin.Independence,savedOrigin.Exploration,savedOrigin.Musicality,
            savedValue.Curiosity,savedValue.Activity,savedValue.Sociability,savedValue.Calm,savedValue.Playfulness,
            savedValue.Caution,savedValue.Persistence,savedValue.Independence,savedValue.Exploration,savedValue.Musicality];
        if(values.Any(x=>!float.IsFinite(x)||x<0||x>1)||!savedValue.ClampTo(savedOrigin).Equals(savedValue))
            return new(false,"Invalid personality state");
        Preset=preset;origin=savedOrigin;Value=savedValue;Locked=locked;return new(true);
    }
    public void SetLocked(bool value) => Locked = value;
    public void Set(PersonalityPreset preset) { Preset = preset; origin = Value = PersonalityVector.For(preset); }
    public void Reset() { origin = Value = PersonalityVector.For(Preset); }
    public bool Evolve(string trait, float delta)
    {
        if (Locked || Math.Abs(delta) > .02f) return false;
        float Step(float value) => value + Math.Clamp(delta, -.02f, .02f);
        PersonalityVector changed = trait switch
        {
            nameof(Value.Curiosity) => Value with { Curiosity = Step(Value.Curiosity) },
            nameof(Value.Activity) => Value with { Activity = Step(Value.Activity) },
            nameof(Value.Sociability) => Value with { Sociability = Step(Value.Sociability) },
            nameof(Value.Calm) => Value with { Calm = Step(Value.Calm) },
            nameof(Value.Playfulness) => Value with { Playfulness = Step(Value.Playfulness) },
            nameof(Value.Caution) => Value with { Caution = Step(Value.Caution) },
            nameof(Value.Persistence) => Value with { Persistence = Step(Value.Persistence) },
            nameof(Value.Independence) => Value with { Independence = Step(Value.Independence) },
            nameof(Value.Exploration) => Value with { Exploration = Step(Value.Exploration) },
            nameof(Value.Musicality) => Value with { Musicality = Step(Value.Musicality) },
            _ => Value
        };
        bool known = trait is nameof(Value.Curiosity) or nameof(Value.Activity) or nameof(Value.Sociability)
            or nameof(Value.Calm) or nameof(Value.Playfulness) or nameof(Value.Caution) or nameof(Value.Persistence)
            or nameof(Value.Independence) or nameof(Value.Exploration) or nameof(Value.Musicality);
        if (!known || delta == 0) return false;
        Value = changed.ClampTo(origin);
        return true;
    }
}

public readonly record struct EmotionVector(float Joy, float Energy, float Curiosity, float Calm,
    float Excitement, float Boredom, float Confidence, float Sleepiness)
{
    public static EmotionVector Baseline => new(.58f,.78f,.52f,.64f,.25f,.18f,.60f,.18f);
    public EmotionVector Clamp() => new(C(Joy),C(Energy),C(Curiosity),C(Calm),C(Excitement),C(Boredom),C(Confidence),C(Sleepiness));
    private static float C(float value) => Math.Clamp(value,0,1);
    public EmotionVector Update(bool night, bool working, bool music, bool userPresent, string? action)
    {
        float sleep = night ? .82f : action == "sleep" ? .65f : .16f;
        float energy = night ? .88f : action is "play" or "explore" ? .38f : .74f;
        float joy = music ? .76f : userPresent ? .61f : .55f;
        float calm = working ? .78f : music ? .43f : .64f;
        float excitement = music ? .73f : action == "play" ? .66f : .24f;
        float boredom = userPresent ? .16f : .34f;
        float curiosity = action == "explore" ? .76f : .50f;
        return new EmotionVector(A(Joy,joy),A(Energy,energy),A(Curiosity,curiosity),A(Calm,calm),
            A(Excitement,excitement),A(Boredom,boredom),A(Confidence,.62f),A(Sleepiness,sleep)).Clamp();
    }
    private static float A(float from, float to) => from + (to-from)*.04f;
}
