using VapePet.Core;

namespace VapePet.Intelligence;

public enum ConditionKind { EnergyAtLeast, EnergyAtMost, MusicPlaying, UserWorking, HasCapability, ObjectAvailable, EventObserved }
public enum CompletionCriteria { PresentedFrames, DomainEvent, Timeout }
public sealed record StepCondition(ConditionKind Kind, string Key="", float Value=0);
public sealed record PlanStep(string Id, string AnimationId, int DurationMs, int Priority, bool Interruptible,
    int CooldownMs, IReadOnlyList<string> RequiredCapabilities, CompletionCriteria Completion,
    IReadOnlyList<StepCondition> Preconditions, IReadOnlyDictionary<string,string> Effects, int RequiredFrames=3);
public sealed record PlanDefinition(string Id, GoalKind Goal, IReadOnlyList<PlanStep> Steps)
{
    public OperationResult Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Steps.Count==0 || Steps.Count>FoundationBudgets.MaxPlanSteps ||
            Steps.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=Steps.Count) return OperationResult.Fail("Invalid plan "+Id);
        foreach(var step in Steps)
            if (string.IsNullOrWhiteSpace(step.Id)||string.IsNullOrWhiteSpace(step.AnimationId)||step.DurationMs<100||
                step.CooldownMs<0||step.RequiredFrames<1||step.RequiredFrames>1000) return OperationResult.Fail("Invalid step "+Id+"/"+step.Id);
        return OperationResult.Ok();
    }
}
public sealed record PlanContext(float Energy, bool MusicPlaying, bool Working, IReadOnlySet<string> Capabilities,
    IReadOnlySet<string> AvailableObjects, IReadOnlySet<string> ObservedEvents);
public sealed record PlanSignal(string Kind, string PlanId, string StepId, long RunId, string Reason="");

public sealed class PlanScheduler
{
    private readonly IExecutionDirector director;
    private long nextRunId, correlation;
    private long stepStartedMs;
    public PlanScheduler(IExecutionDirector director) => this.director=director;
    public PlanDefinition? Current { get; private set; }
    public int StepIndex { get; private set; }
    public long ActiveRunId { get; private set; }
    public long CorrelationId => correlation;
    public int CompletedPlans { get; private set; }
    public int CancelledPlans { get; private set; }
    public int ConfirmedSteps { get; private set; }
    public EventSource Source { get; private set; }
    public string? LastReason { get; private set; }
    public PlanStep? CurrentStep => Current is null||StepIndex>=Current.Steps.Count?null:Current.Steps[StepIndex];

    public OperationResult Start(PlanDefinition plan, EventSource source, long timeMs)
    {
        var valid=plan.Validate(); if(!valid.Success)return valid;
        if(Current is not null) Cancel(timeMs,"replaced",true);
        Current=plan;StepIndex=0;ActiveRunId=0;Source=source;correlation=++correlation;LastReason=null;
        return OperationResult.Ok();
    }

    public PlanSignal? Tick(PlanContext context,long timeMs)
    {
        if(Current is null)return null;
        if(CurrentStep is null)
        {
            string id=Current.Id;Current=null;CompletedPlans++;return new("PlanCompleted",id,"",0);
        }
        if(ActiveRunId!=0)
        {
            if(timeMs-stepStartedMs>CurrentStep.DurationMs+2000)
            {
                director.Cancel(ActiveRunId,timeMs,"step timeout",true);
                return Fail(timeMs,"step timeout");
            }
            return null;
        }
        var step=CurrentStep;
        if(step.Preconditions.Any(c=>!Matches(c,context)))return Fail(timeMs,"precondition failed: "+step.Id);
        long run=++nextRunId;
        var result=director.Start(new(run,correlation,step.AnimationId,Current.Id,StepIndex,step.DurationMs,
            step.Priority,step.Interruptible,Source,step.RequiredFrames),timeMs);
        if(!result.Success)return Fail(timeMs,result.Error??"execution rejected");
        ActiveRunId=run;stepStartedMs=timeMs;return new("StepRequested",Current.Id,step.Id,run);
    }

    public PlanSignal? Complete(long runId,long correlationId,int presentedFrames,ExecutionEvidence evidence)
    {
        if(Current is null||CurrentStep is null||runId!=ActiveRunId||correlationId!=correlation)return null;
        if(presentedFrames<CurrentStep.RequiredFrames)return Fail(stepStartedMs,"insufficient execution evidence");
        var step=CurrentStep;ConfirmedSteps++;ActiveRunId=0;StepIndex++;
        return new("StepCompleted",Current.Id,step.Id,runId,evidence.ToString());
    }

    public PlanSignal? Cancel(long timeMs,string reason,bool immediate=false)
    {
        if(Current is null)return null;
        if(ActiveRunId!=0)director.Cancel(ActiveRunId,timeMs,reason,immediate);
        return Fail(timeMs,reason);
    }
    private PlanSignal Fail(long timeMs,string reason)
    {
        string id=Current?.Id??"";string step=CurrentStep?.Id??"";long run=ActiveRunId;
        Current=null;ActiveRunId=0;CancelledPlans++;LastReason=reason;
        return new("PlanCancelled",id,step,run,reason);
    }
    private static bool Matches(StepCondition c,PlanContext ctx)=>c.Kind switch
    {
        ConditionKind.EnergyAtLeast=>ctx.Energy>=c.Value,ConditionKind.EnergyAtMost=>ctx.Energy<=c.Value,
        ConditionKind.MusicPlaying=>ctx.MusicPlaying,ConditionKind.UserWorking=>ctx.Working,
        ConditionKind.HasCapability=>ctx.Capabilities.Contains(c.Key),ConditionKind.ObjectAvailable=>ctx.AvailableObjects.Contains(c.Key),
        ConditionKind.EventObserved=>ctx.ObservedEvents.Contains(c.Key),_=>false
    };
}

public static class PlanLibrary
{
    private static PlanStep S(string id,string animation,int ms=900,int priority=30,bool interrupt=true,params string[] capabilities)=>
        new(id,animation,ms,priority,interrupt,500,capabilities,CompletionCriteria.PresentedFrames,
            [],new Dictionary<string,string>(),3);
    private static PlanDefinition P(string id,GoalKind goal,params PlanStep[] steps)=>new(id,goal,steps);
    public static PlanDefinition For(GoalKind goal)=>goal switch
    {
        GoalKind.Wake=>P("wake_sequence",goal,S("sleep","curl_up",700),S("yawn","yawn"),S("stretch","full_stretch"),S("look","look_around"),S("walk","walk")),
        GoalKind.Play=>P("toy_sequence",goal,S("notice","curious",600),S("stalk","stalk"),S("play","yarn",1200),S("rest","curl_up",900)),
        GoalKind.Music=>P("music_sequence",goal,S("prepare","curious",500),S("dance","dance_neutral",1400,60),S("recover","purr",700)),
        GoalKind.Work=>P("work_sequence",goal,S("quiet","book",1100),S("reminder","look_around",500),S("wait","knead",700),S("rest","purr",700)),
        GoalKind.Explore=>P("explore_sequence",goal,S("look","look_around",500),S("walk","walk"),S("observe","binoculars"),S("rest","knead",700)),
        GoalKind.Groom=>P("groom_sequence",goal,S("face","groom_face"),S("ear","ear_scratch"),S("paw","paw_lick")),
        _=>P("rest_sequence",goal,S("settle","sleepy",700),S("sleep","curl_up",1300),S("recover","purr",600))
    };
    public static PlanDefinition ManualInteraction()=>P("manual_interaction",GoalKind.Groom,S("acknowledge","curious",400,80),S("purr","purr",900,80));
}
