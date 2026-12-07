using System;
using System.Collections.Generic;

namespace VapePetApp.Alive;

internal enum AliveMode { Autonomous, Calm, Working, Musical, Active, DoNotDisturb, Manual }
internal enum AlivePersonality { Balanced, Curious, Calm }
internal enum AliveAction { Rest, Walk, Explore, Stretch, Sleep, Groom }
internal enum AlivePriority { Autonomous, Music, Scene, Menu, Drag, System }
internal enum AliveSignal { None, Positive, Negative }
internal enum AliveContext { Quiet, Away, Working, Music, Night, Interrupted }

internal readonly record struct AliveWorld(int Hour, int IdleSeconds, bool Working, bool Music,
    bool SystemHold, bool Drag, bool Menu, bool Scene)
{
    public AlivePriority Priority => SystemHold ? AlivePriority.System : Drag ? AlivePriority.Drag :
        Menu ? AlivePriority.Menu : Scene ? AlivePriority.Scene : Music ? AlivePriority.Music : AlivePriority.Autonomous;

    public AliveContext Context => Priority > AlivePriority.Music ? AliveContext.Interrupted :
        Music ? AliveContext.Music : Working ? AliveContext.Working : IdleSeconds >= 180 ? AliveContext.Away :
        Hour >= 23 || Hour < 6 ? AliveContext.Night : AliveContext.Quiet;
}

internal readonly record struct AliveDecision(AliveAction Action, AliveAction Goal, AliveAction? Next,
    AlivePriority Priority, AliveContext Context, int Remaining, string Reason);
internal readonly record struct AliveEmotion(float Energy, float Joy, float Curiosity, float Calm);
internal readonly record struct AliveEvent(long Step, string Kind, AliveAction Action, AlivePriority Priority);

// Adapts the ALIVE RC1 context, utility scores, recency penalty, and goal planner.
// The existing pet owns the physical state, rendering and all user actions.
internal sealed class AliveBrain
{
    const int ActionCount = 6;
    const int HistoryLimit = 64;
    readonly Random random;
    readonly Queue<AliveAction> recent = new(4);
    readonly Queue<AliveEvent> history = new(HistoryLimit);
    readonly float[] preferences = new float[ActionCount];
    AliveDecision state = new(AliveAction.Rest, AliveAction.Rest, null, AlivePriority.Autonomous,
        AliveContext.Quiet, 0, "Пробуждение");
    AliveEmotion emotion = new(.80f, .52f, .54f, .65f);
    AliveAction? lastCompleted;
    bool suppressed;

    public AliveBrain(int seed) => random = new(seed);

    public AliveDecision State => state;
    public AliveEmotion Emotion => emotion;
    public long Steps { get; private set; }
    public long Completed { get; private set; }
    public long Cancelled { get; private set; }
    public long Feedback { get; private set; }
    public int Revision { get; private set; }
    public AliveEvent[] History() => history.ToArray();

    public void Advance(AliveWorld world, AliveMode mode, AlivePersonality personality, bool learning,
        AliveSignal signal = AliveSignal.None, AliveAction? observedEnd = null, bool visualHold = false)
    {
        Steps++;
        if (signal != AliveSignal.None) ApplyFeedback(signal, learning);
        AlivePriority priority = world.Priority;
        UpdateEmotion(world.Context, priority == AlivePriority.Autonomous ? state.Action : AliveAction.Rest);
        if (learning && Steps % 3600 == 0)
            for (int i = 0; i < preferences.Length; i++) preferences[i] *= .97f;

        if (priority != AlivePriority.Autonomous || mode is AliveMode.Manual or AliveMode.DoNotDisturb)
        {
            Interrupt(priority, world.Context, priority == AlivePriority.Autonomous ? "Ограничение режима" : Why(priority));
            return;
        }

        suppressed = false;
        bool completedVisually = observedEnd == state.Action;
        if (visualHold && state.Remaining > 0 && !completedVisually)
        {
            state = state with { Context = world.Context, Remaining = Math.Max(1, state.Remaining - 1) };
            return;
        }
        int remaining = completedVisually ? 0 : state.Remaining - 1;
        if (remaining > 0)
        {
            state = state with { Context = world.Context, Remaining = remaining };
            return;
        }

        if (state.Remaining > 0)
        {
            Completed++;
            lastCompleted = state.Action;
            Record("Completed", state.Action, AlivePriority.Autonomous);
        }
        if (state.Next is AliveAction next)
        {
            Start(next, state.Goal, null, world.Context, state.Reason);
            return;
        }

        AliveAction goal = Choose(world, mode, personality, learning);
        if (goal == AliveAction.Sleep && lastCompleted != AliveAction.Stretch)
            Start(AliveAction.Stretch, goal, goal, world.Context, "Короткая разминка перед отдыхом");
        else
            Start(goal, goal, null, world.Context, Why(goal));
    }

    public void Interrupt(AlivePriority priority, AliveContext context, string reason = null)
    {
        if (!suppressed && state.Remaining > 0)
        {
            Cancelled++;
            Record("Cancelled", state.Action, priority);
        }
        if (!suppressed || state.Priority != priority) Revision++;
        suppressed = true;
        state = new(AliveAction.Rest, AliveAction.Rest, null, priority, context, 0, reason ?? Why(priority));
    }

    void ApplyFeedback(AliveSignal signal, bool learning)
    {
        Feedback++;
        bool positive = signal == AliveSignal.Positive;
        emotion = emotion with { Joy = Math.Clamp(emotion.Joy + (positive ? .055f : -.055f), 0, 1) };
        if (learning && lastCompleted is AliveAction action)
            preferences[(int)action] = Math.Clamp(preferences[(int)action] * .92f + (positive ? .045f : -.045f), -.25f, .25f);
        Record(signal.ToString(), lastCompleted ?? state.Action, state.Priority);
    }

    void UpdateEmotion(AliveContext context, AliveAction action)
    {
        bool moving = action is AliveAction.Walk or AliveAction.Explore;
        float targetEnergy = action == AliveAction.Sleep ? .98f : moving ? .36f : .76f;
        float targetJoy = context == AliveContext.Music ? .78f : .52f;
        float targetCuriosity = action == AliveAction.Explore ? .70f : context == AliveContext.Away ? .62f : .53f;
        float targetCalm = context is AliveContext.Working or AliveContext.Night ? .81f : moving ? .4f : .66f;
        emotion = new(Approach(emotion.Energy, targetEnergy, moving ? .009f : .014f),
            Approach(emotion.Joy, targetJoy, .035f), Approach(emotion.Curiosity, targetCuriosity, .03f),
            Approach(emotion.Calm, targetCalm, .026f));
    }

    static float Approach(float value, float target, float blend) => value + (target - value) * blend;

    AliveAction Choose(AliveWorld world, AliveMode mode, AlivePersonality personality, bool learning)
    {
        bool quiet = mode is AliveMode.Calm or AliveMode.Working or AliveMode.Musical || world.Working;
        bool night = world.Hour >= 23 || world.Hour < 6;
        float idle = Math.Min(1, world.IdleSeconds / 360f);
        float curiosity = personality == AlivePersonality.Curious ? .22f : personality == AlivePersonality.Calm ? -.16f : 0f;
        float vigor = mode == AliveMode.Active ? .15f : quiet ? -.25f : 0f;
        Span<float> scores = stackalloc float[ActionCount]
        {
            .44f + emotion.Calm * .17f - curiosity * .6f - vigor,
            .35f + emotion.Energy * .35f + vigor + curiosity * .45f,
            .36f + emotion.Curiosity * .24f + vigor + curiosity + idle * .09f,
            .33f + (1 - emotion.Energy) * .28f,
            .18f + (1 - emotion.Energy) * .27f + idle * .33f + (night ? .16f : 0f),
            .37f + emotion.Calm * .23f - vigor * .4f
        };
        foreach (AliveAction action in recent) scores[(int)action] -= .16f;
        int best = 0;
        for (int i = 0; i < scores.Length; i++)
        {
            scores[i] += (learning ? preferences[i] : 0) + (float)random.NextDouble() * .095f;
            if (scores[i] > scores[best]) best = i;
        }
        return (AliveAction)best;
    }

    void Start(AliveAction action, AliveAction goal, AliveAction? next, AliveContext context, string reason)
    {
        int duration = action switch
        {
            AliveAction.Walk => random.Next(4, 8),
            AliveAction.Explore => random.Next(6, 12),
            AliveAction.Sleep => random.Next(17, 26),
            AliveAction.Stretch => 3,
            AliveAction.Groom => 4,
            _ => random.Next(5, 10)
        };
        state = new(action, goal, next, AlivePriority.Autonomous, context, duration, reason);
        if (recent.Count == 4) recent.Dequeue();
        recent.Enqueue(action);
        Record("Started", action, AlivePriority.Autonomous);
        Revision++;
    }

    void Record(string kind, AliveAction action, AlivePriority priority)
    {
        if (history.Count == HistoryLimit) history.Dequeue();
        history.Enqueue(new(Steps, kind, action, priority));
    }

    public AliveMemoryData CaptureMemory() => new()
    {
        Energy = emotion.Energy, Joy = emotion.Joy, Curiosity = emotion.Curiosity, Calm = emotion.Calm,
        Completed = Completed, Feedback = Feedback, Preferences = (float[])preferences.Clone()
    };

    public void Restore(AliveMemoryData data)
    {
        emotion = new(data.Energy, data.Joy, data.Curiosity, data.Calm);
        Completed = data.Completed;
        Feedback = data.Feedback;
        Array.Copy(data.Preferences, preferences, preferences.Length);
    }

    static string Why(AlivePriority priority) => priority switch
    {
        AlivePriority.System => "Системная пауза",
        AlivePriority.Drag => "Перетаскивание",
        AlivePriority.Menu => "Открыто меню",
        AlivePriority.Scene => "Активное взаимодействие или сцена",
        AlivePriority.Music => "Музыкальное поведение",
        _ => "Свободный режим"
    };

    static string Why(AliveAction action) => action switch
    {
        AliveAction.Walk => "Энергия и потребность в движении",
        AliveAction.Explore => "Любопытство и разнообразие",
        AliveAction.Stretch => "Короткая разминка",
        AliveAction.Sleep => "Отдых, время суток или бездействие",
        AliveAction.Groom => "Спокойное занятие",
        _ => "Спокойный отдых"
    };
}
