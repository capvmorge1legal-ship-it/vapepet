namespace VapePet.Core;

public enum AnimationCategory { Daily, Movement, Play, Emotion, Music, Special }
[Flags] public enum BodyParts { None = 0, Body = 1, Head = 2, FrontLeft = 4, FrontRight = 8, BackLeft = 16, BackRight = 32, Tail = 64, Ears = 128 }
[Flags] public enum AttachmentPoints { None = 0, FrontLeftPaw = 1, FrontRightPaw = 2, Head = 4, Body = 8, Mouth = 16, Back = 32, Front = 64, Ground = 128 }
[Flags] public enum SupportedViews { Front = 1, Side = 2, ThreeQuarter = 4, All = Front | Side | ThreeQuarter }
public enum ExecutionEvidence { Simulated, Live }
public enum ExecutionState { Idle, Prepare, Perform, Finish, Recovery, Cancelling }

public sealed record AnimationDescriptor(string Id, string Title, AnimationCategory Category, int DurationMs,
    IReadOnlyList<string> Phases, BodyParts BodyParts, AttachmentPoints Attachments, string? RequiredProp,
    SupportedViews Views, int Priority, float MinEnergy, float MaxEnergy, bool Interruptible,
    string CompletionRule, string CancellationRule, string CompatibilityGroup)
{
    public OperationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Title) || DurationMs < 100 ||
            Phases.Count < 3 || Priority < 0 || MinEnergy < 0 || MaxEnergy > 1 || MinEnergy > MaxEnergy ||
            Views == 0 || string.IsNullOrWhiteSpace(CompletionRule) || string.IsNullOrWhiteSpace(CancellationRule))
            return OperationResult.Fail("Invalid animation descriptor " + Id);
        return OperationResult.Ok();
    }
}

public sealed record ExecutionRequest(long RunId, long CorrelationId, string AnimationId, string PlanId,
    int StepIndex, int DurationMs, int Priority, bool Interruptible, EventSource Source, int RequiredFrames = 3);

public sealed record ExecutionReceipt(long RunId, long CorrelationId, string AnimationId, ExecutionState State,
    int PresentedFrames, ExecutionEvidence Evidence, long TimeMs, string? Reason = null);

public interface IExecutionDirector
{
    ExecutionReceipt? Current { get; }
    int Started { get; }
    int Completed { get; }
    int Cancelled { get; }
    OperationResult Start(ExecutionRequest request, long timeMs);
    OperationResult Cancel(long runId, long timeMs, string reason, bool immediate = false);
    IReadOnlyList<ExecutionReceipt> Tick(long timeMs, bool presentationAvailable = true);
}
