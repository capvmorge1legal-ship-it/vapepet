namespace VapePet.Core;

public interface IClock { long NowMs { get; } }
public interface IRandomSource { int Next(int minInclusive, int maxExclusive); double NextDouble(); }

public sealed class DeterministicClock(long startMs = 0) : IClock
{
    public long NowMs { get; private set; } = startMs >= 0 ? startMs : throw new ArgumentOutOfRangeException(nameof(startMs));
    public void Advance(long milliseconds)
    {
        if (milliseconds < 0 || NowMs > long.MaxValue - milliseconds) throw new ArgumentOutOfRangeException(nameof(milliseconds));
        NowMs += milliseconds;
    }
}

public sealed class SeededRandom(int seed) : IRandomSource
{
    private readonly Random random = new(seed);
    public int Next(int minInclusive, int maxExclusive) => random.Next(minInclusive, maxExclusive);
    public double NextDouble() => random.NextDouble();
}

public enum EventSource { Autonomous, Manual, Music, System, Skill }
public enum EventKind
{
    AnimationRequested, AnimationStarted, FramePresented, AnimationCompleted, AnimationCancelled,
    GoalSelected, GoalAbandoned, UserInteraction, MusicStarted, MusicStopped, TimerCompleted,
    ObjectCreated, ObjectRemoved, MemoryUpdated, PersonalityChanged, QuietModeChanged,
    PetHidden, PetShown, WorkStarted, WorkStopped, UserReturned, ScenarioRequested,
    ReminderRequested, NoteCreated, SkillCompleted, Diagnostic
}

public static class FoundationBudgets
{
    public const int EventQueueCapacity = 1024;
    public const int EventJournalCapacity = 2048;
    public const int EventDedupCapacity = 4096;
    public const int EventChainDepth = 24;
    public const int EventsPerTick = 96;
    public const int EpisodicCapacity = 256;
    public const int SemanticCapacity = 64;
    public const int HabitCapacity = 64;
    public const int WorldObjectCapacity = 64;
    public const int MaxPlanSteps = 32;
    public const int MaxScenarioRepeat = 8;
    public const int MaxDecisionComponents = 24;
    public const int MaxBrainDecisionsPerSecond = 2;
    public const int MemoryFileBytes = 1_048_576;
}

public readonly record struct OperationResult(bool Success, string? Error = null)
{
    public static OperationResult Ok() => new(true);
    public static OperationResult Fail(string error) => new(false, string.IsNullOrWhiteSpace(error) ? "Unknown error" : error);
}
