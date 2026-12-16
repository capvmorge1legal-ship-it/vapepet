using System.Text.Json;
using VapePet.Core;
using VapePet.Intelligence;
using VapePet.Memory;

namespace VapePet.Simulation;

public sealed record SimulationInput(long AtMs,string Type,string Payload="");
public sealed record SimulationReport(int Seed,int Steps,long VirtualTimeMs,string FinalStateHash,
    int Decisions,int CompletedPlans,int CancelledPlans,int ConfirmedSteps,int AnimationStarted,int AnimationCompleted,
    int AnimationCancelled,int ManualStarts,int AutonomousStarts,int MemoryEpisodes,int Habits,int WorldObjects,
    EventQueueSnapshot Events,IReadOnlyList<string> Errors);
public sealed record DeveloperSnapshot(long TimeMs,string Goal,string Plan,string Step,long RunId,
    BrainDecision? Decision,EmotionVector Emotions,PersonalityVector Personality,WorldSnapshot World,
    EventQueueSnapshot Events,int Episodes,IReadOnlyList<HabitEntry> Habits,bool QuietMode);

public sealed class LifeSimulation
{
    public const int InputStorageCapacity=4096;
    public const int InputStorageBytes=1_048_576;
    public const int MaximumInputBytes=65_536;
    private readonly List<SimulationInput> inputs=[];
    private readonly PriorityQueue<SimulationInput,(long AtMs,long Sequence)> scheduled=new();
    private long inputSequence;
    private int inputBytes,pendingBytes;
    private long eventId,externalCorrelation=1_000_000,announcedRun,nextAutonomousDecisionMs;
    private string? worldObjectId,worldObjectOwner;
    private readonly SeededRandom activityRandom;
    public DeterministicClock Clock { get; }
    private EventEnvelope? trustedReceiptEvent;
    private HashSet<long>? committedInputs;
    internal (long EventId, long Correlation) EventSequence => (eventId, externalCorrelation);
    internal void RestoreEventSequence(long lastEventId, long lastCorrelation)
    {
        eventId = lastEventId;
        externalCorrelation = lastCorrelation;
    }
    public EventBus Bus { get; }
    public CapabilityBroker Capabilities { get; }
    public MemoryBank Memory { get; }=new();
    public AdaptiveLearning Learning { get; }=new();
    public PersonalityModel Personality { get; }
    public EmotionVector Emotions { get; private set; }=EmotionVector.Baseline;
    public UtilityBrain Brain { get; }
    public IExecutionDirector Director { get; }
    public PlanScheduler Scheduler { get; }
    public AgentOrchestrator? Orchestrator { get; }
    public OrchestrationResult? LastOrchestration { get; private set; }
    public VirtualWorld World { get; }=new();
    public CompanionEngine Companion { get; }=new();
    public SkillEngine Skills { get; }
    public bool MusicPlaying { get; private set; }
    public bool Hidden { get; private set; }
    public bool UserPresent { get; private set; }=true;
    public bool Working { get; private set; }
    public int IdleSeconds { get; private set; }
    public int Decisions { get; private set; }
    public int ManualStarts { get; private set; }
    public int AutonomousStarts { get; private set; }
    public int Seed { get; }
    public IReadOnlyList<SimulationInput> InputLog=>inputs.AsReadOnly();
    public bool ReplayComplete { get; private set; }=true;
    public int ReplayBytes=>inputBytes;
    public int PendingInputCount=>scheduled.Count;
    public int PendingInputBytes=>pendingBytes;
    internal SimulationInput[] CapturePendingInputs()=>scheduled.UnorderedItems
        .OrderBy(item=>item.Priority).Select(item=>item.Element).ToArray();
    private readonly HashSet<string> observedEvents=new(StringComparer.Ordinal);
    private readonly HashSet<string> capabilities=new(StringComparer.Ordinal)
    {"animation.wake","animation.sleep","animation.rest","animation.groom","world.toy","world.navigate","music.dance","companion.timer"};

    public LifeSimulation(int seed=4187,PersonalityPreset preset=PersonalityPreset.Balanced,
        IExecutionDirector? director=null,AgentOrchestrator? orchestrator=null,long startMs=0,CapabilityBroker? capabilityBroker=null)
    {
        Seed=seed;Clock=new(startMs);Brain=new(new SeededRandom(seed));Personality=new(preset);Director=director??new AnimationDirector();
        Orchestrator=orchestrator;activityRandom=new SeededRandom(seed+17);Scheduler=new(Director);
        Capabilities=capabilityBroker??new CapabilityBroker(()=>Clock.NowMs);
        Skills=new(Companion,new AuthorizedSkillHost(this),()=>Clock.NowMs,Capabilities);
        Bus=new(item=>item.Kind switch
        {
            EventKind.AnimationCompleted or EventKind.AnimationCancelled=>ReferenceEquals(item,trustedReceiptEvent),
            EventKind.ScenarioRequested=>false,
            _=>true
        });
        Bus.Subscribe(EventKind.AnimationCompleted,(e,_)=>{var parts=e.Payload.Split('|');
            var evidence=parts.Length>3?Enum.Parse<ExecutionEvidence>(parts[3]):ExecutionEvidence.Simulated;
            var signal=Scheduler.Complete(long.Parse(parts[0]),long.Parse(parts[1]),int.Parse(parts[2]),evidence);if(signal is not null)HandlePlanSignal(signal,e);return true;});
        Bus.Subscribe(EventKind.AnimationCancelled,(e,_)=>
        {
            Memory.Remember("animation",e.Payload,"cancelled",Clock.NowMs,.35f,e.EventId);
            if(long.TryParse(e.Payload.Split('|',2)[0],out long runId)&&runId==Scheduler.ActiveRunId&&e.CorrelationId==Scheduler.CorrelationId)
                CancelPlan("executor cancelled",e);
            return true;
        });
        Bus.Subscribe(EventKind.MusicStarted,(e,_)=>{MusicPlaying=true;observedEvents.Add(e.Kind.ToString());
            if(Scheduler.Current is not null&&Scheduler.Current.Goal!=GoalKind.Music)CancelPlan("music started",e);return true;});
        Bus.Subscribe(EventKind.MusicStopped,(e,_)=>{MusicPlaying=false;observedEvents.Add(e.Kind.ToString());if(Scheduler.Current?.Goal==GoalKind.Music)CancelPlan("music stopped",e);return true;});
        Bus.Subscribe(EventKind.UserInteraction,(e,_)=>{StartManual(e);return true;});
        Bus.Subscribe(EventKind.PetHidden,(e,_)=>{Hidden=true;CancelPlan("pet hidden",e);return true;});
        Bus.Subscribe(EventKind.PetShown,(e,_)=>{Hidden=false;observedEvents.Add(e.Kind.ToString());return true;});
        Bus.Subscribe(EventKind.QuietModeChanged,(e,_)=>{bool quiet=e.Payload=="true";Companion.SetQuiet(quiet,Clock.NowMs);if(quiet)CancelPlan("quiet mode",e);return true;});
        Bus.Subscribe(EventKind.TimerCompleted,(e,_)=>{var habit=Memory.ObserveHabit("focus_completed",Clock.NowMs);
            if(Companion.State.QuietMode){if(Companion.State.DeferredReminders.Count<32)Companion.State.DeferredReminders.Add(e.Payload);}
            else StartPlan(PlanLibrary.For(GoalKind.Work),EventSource.System,"focus reminder");return true;});
        Bus.Subscribe(EventKind.WorkStarted,(e,_)=>{Working=true;Companion.StartWork(Clock.NowMs);observedEvents.Add(e.Kind.ToString());return true;});
        Bus.Subscribe(EventKind.WorkStopped,(e,_)=>{Working=false;Companion.StopWork(Clock.NowMs);observedEvents.Add(e.Kind.ToString());return true;});
        Bus.Subscribe(EventKind.UserReturned,(e,_)=>{UserPresent=true;IdleSeconds=0;Memory.ObserveHabit("user_returned",Clock.NowMs);observedEvents.Add(e.Kind.ToString());return true;});
    }

    public void Enqueue(SimulationInput input,bool record=true)
    {
        int bytes=InputWeight(input);
        if(input.AtMs<Clock.NowMs)throw new ArgumentOutOfRangeException(nameof(input));
        if(scheduled.Count>=InputStorageCapacity||pendingBytes+bytes>InputStorageBytes)
            throw new InvalidOperationException("Pending simulation input capacity reached");
        scheduled.Enqueue(input,(input.AtMs,++inputSequence));
        pendingBytes+=bytes;
        RecordInput(input,bytes,record);
    }

    private void RecordInput(SimulationInput input,int bytes,bool record)
    {
        if(!ReplayComplete)return;
        if(!record||inputs.Count>=InputStorageCapacity||inputBytes+bytes>InputStorageBytes)
        {
            ReplayComplete=false;
            return;
        }
        inputs.Add(input);
        inputBytes+=bytes;
    }

    // Budget for the retained entry and two UTF-16 strings, independent of JSON escaping.
    private static int InputWeight(SimulationInput input)
    {
        if(input?.Type is null||input.Payload is null||input.AtMs<0)
            throw new InvalidDataException("Invalid simulation input");
        long bytes=128+2L*(input.Type.Length+(long)input.Payload.Length);
        if(bytes>MaximumInputBytes)throw new InvalidDataException("Simulation input exceeds individual size limit");
        return (int)bytes;
    }
    public void Step(long deltaMs=100,CancellationToken cancellationToken=default)
    {
        if(deltaMs<=0)throw new ArgumentOutOfRangeException(nameof(deltaMs));
        if(cancellationToken.IsCancellationRequested)return;
        Clock.Advance(deltaMs);
        Capabilities.PruneExpired(Clock.NowMs);

        // Each Apply emits at most one event. Dispatch is the tighter limit than queue capacity.
        // Leave the overdue tail in the scheduled queue so checkpoint and live execution agree.
        int slots=FoundationBudgets.EventsPerTick-Bus.Count;
        HashSet<long>? committed=null;
        if(slots>0&&scheduled.TryPeek(out _,out var head)&&head.AtMs<=Clock.NowMs)
        {
            committedInputs=committed=[];
            try
            {
                while(slots-->0&&scheduled.TryPeek(out var input,out var priority)&&priority.AtMs<=Clock.NowMs)
                {
                    Apply(input);
                    scheduled.Dequeue();
                    pendingBytes-=InputWeight(input);
                }
            }
            finally { committedInputs=null; }
        }
        IdleSeconds=(int)Math.Min(int.MaxValue,IdleSeconds+deltaMs/1000);
        foreach(var item in Companion.Tick(Clock.NowMs))Emit(item.Kind,item.Priority,++externalCorrelation,EventSource.System,item.Payload);
        World.Tick(Clock.NowMs);
        foreach(var receipt in Director.Tick(Clock.NowMs,!Hidden))PublishReceipt(receipt);
        Bus.Dispatch(FoundationBudgets.EventsPerTick,committed is null?cancellationToken:default,committed);
        PlanSignal? planSignal=Scheduler.Current is null?null:Scheduler.Tick(Context(),Clock.NowMs);if(planSignal is not null)HandlePlanSignal(planSignal,null);
        Emotions=Emotions.Update(IsNight(),Working,MusicPlaying,UserPresent,Scheduler.CurrentStep?.AnimationId);
        if(Scheduler.Current is null&&Director.Current is null&&!Hidden&&!Companion.State.QuietMode)Decide();
        if(Clock.NowMs%60_000==0)Memory.Decay(Clock.NowMs);
    }
    public SimulationReport Run(int steps,long deltaMs=100,CancellationToken cancellationToken=default)
    {
        for(int i=0;i<steps&&!cancellationToken.IsCancellationRequested;i++)Step(deltaMs,cancellationToken);
        return Report(steps);
    }
    private IReadOnlyDictionary<string,float> DecisionPreferences()
    {
        var preferences=new Dictionary<string,float>(Memory.Preferences,StringComparer.Ordinal);
        foreach(var item in Learning.Preferences)preferences[item.Key]=Math.Clamp(preferences.GetValueOrDefault(item.Key)+item.Value,-.5f,.5f);
        return preferences;
    }
    private bool autonomyEnabled=true;
    private int autonomyPausePercent=100, manualQuietMs;
    private long lastManualInteractionMs=-60_000;

    public void ConfigureAutonomy(bool enabled,int pausePercent,int manualPauseMs)
    {
        if(pausePercent is <25 or >400||manualPauseMs is <0 or >60_000)
            throw new ArgumentOutOfRangeException(nameof(pausePercent));
        if(autonomyPausePercent!=pausePercent && nextAutonomousDecisionMs>Clock.NowMs)
            nextAutonomousDecisionMs=Clock.NowMs+
                (nextAutonomousDecisionMs-Clock.NowMs)*pausePercent/autonomyPausePercent;
        autonomyEnabled=enabled;
        autonomyPausePercent=pausePercent;
        manualQuietMs=manualPauseMs;
        if(!enabled&&Scheduler.Current!=null&&Scheduler.Source==EventSource.Autonomous)
            CancelPlan("Autonomy disabled",null);
    }

    private void Decide()
    {
        if(!autonomyEnabled||Clock.NowMs<nextAutonomousDecisionMs||
            Clock.NowMs-lastManualInteractionMs<manualQuietMs)return;
        int hour=(int)(8+Clock.NowMs/3_600_000)%24;
        var context=new DecisionContext(Clock.NowMs,hour,Emotions,Personality.Value,Working,MusicPlaying,UserPresent,IdleSeconds,
            World.Objects.Any(x=>x.State==WorldObjectState.Available&&x.Kind is "yarn" or "ball" or "box"),capabilities,DecisionPreferences(),
            Memory.Episodes.TakeLast(6).Select(x=>x.Subject).ToArray(),Scheduler.CancelledPlans,Bus.Snapshot().Errors.Count);
        BrainDecision? decision;
        if(Orchestrator is null)decision=Brain.Decide(context,UtilityBrain.DefaultOptions());
        else{LastOrchestration=Orchestrator.Decide(Brain,context);decision=LastOrchestration?.Decision;}
        if(decision is null)return;
        Decisions++;StartPlan(PlanLibrary.For(decision.Goal),EventSource.Autonomous,decision.ActionId,decision);
    }
    private void StartPlan(PlanDefinition plan,EventSource source,string reason,BrainDecision? decision=null)
    {
        var result=Scheduler.Start(plan,source,Clock.NowMs);if(!result.Success)return;
        if(source==EventSource.Manual)ManualStarts++;else if(source==EventSource.Autonomous)AutonomousStarts++;
        Memory.Working.CurrentGoal=plan.Goal.ToString();Memory.Working.ActivePlan=plan.Id;Memory.Working.Context=reason;
        if(plan.Goal==GoalKind.Play)
        {
            var item=World.Objects.Where(x=>x.State==WorldObjectState.Available&&x.Interactions.Contains("play"))
                .OrderByDescending(x=>x.Id.StartsWith("temp-",StringComparison.Ordinal)).ThenBy(x=>x.Id,StringComparer.Ordinal).FirstOrDefault();
            if(item is not null&&World.BeginInteraction(item.Id,"play",plan.Id).Success){worldObjectId=item.Id;worldObjectOwner=plan.Id;}
        }
        Emit(EventKind.GoalSelected,50,Scheduler.CorrelationId,source,StableHash.OfState(new{plan.Id,reason,decision}));
    }
    private void StartManual(EventEnvelope parent)
    {
        lastManualInteractionMs=Clock.NowMs;
        CancelPlan("manual interaction",parent);IdleSeconds=0;Memory.Relationship.Observe(null);
        StartPlan(PlanLibrary.ManualInteraction(),EventSource.Manual,parent.Payload);
        Emit(EventKind.Diagnostic,90,Scheduler.CorrelationId,EventSource.Manual,"interaction acknowledged",parent);
    }
    private void CancelPlan(string reason,EventEnvelope? parent)
    {
        var signal=Scheduler.Cancel(Clock.NowMs,reason,true);if(signal is not null)HandlePlanSignal(signal,parent);
        ReleaseWorldObject(false);
    }
    private void HandlePlanSignal(PlanSignal signal,EventEnvelope? parent)
    {
        switch(signal.Kind)
        {
            case "StepRequested":Emit(EventKind.AnimationRequested,40,Scheduler.CorrelationId,Scheduler.Source,StableHash.OfState(signal),parent);break;
            case "StepCompleted":Memory.Remember("step",signal.StepId,"completed",Clock.NowMs,.45f);break;
            case "PlanCompleted":
                Memory.Remember("scenario",signal.PlanId,"completed",Clock.NowMs,.65f);Memory.Working.CurrentGoal="none";Memory.Working.ActivePlan="none";
                int pauseSeconds=Scheduler.Source!=EventSource.Autonomous?activityRandom.Next(60,181):
                    signal.PlanId=="rest_sequence"?activityRandom.Next(1800,7201):activityRandom.Next(300,1201);
                nextAutonomousDecisionMs=Clock.NowMs+pauseSeconds*10L*autonomyPausePercent;
                ReleaseWorldObject(true);Emit(EventKind.MemoryUpdated,20,Scheduler.CorrelationId,Scheduler.Source,signal.PlanId,parent);break;
            case "PlanCancelled":
                Memory.Remember("scenario",signal.PlanId,"cancelled",Clock.NowMs,.5f);Memory.Working.CurrentGoal="none";Memory.Working.ActivePlan="none";
                nextAutonomousDecisionMs=Clock.NowMs+(Scheduler.Source==EventSource.Autonomous?5000:1000);
                ReleaseWorldObject(false);Emit(EventKind.GoalAbandoned,60,Scheduler.CorrelationId,Scheduler.Source,signal.Reason,parent);break;
        }
    }
    private void ReleaseWorldObject(bool completed)
    {
        if(worldObjectId is null||worldObjectOwner is null)return;string id=worldObjectId,owner=worldObjectOwner;
        worldObjectId=null;worldObjectOwner=null;
        bool temporary=id.StartsWith("temp-",StringComparison.Ordinal);
        var released=completed?World.CompleteInteraction(id,owner,temporary):World.CancelInteraction(id,owner,temporary);
        if(released.Success&&temporary)Emit(EventKind.ObjectRemoved,50,Scheduler.CorrelationId,Scheduler.Source,id);
    }
    private void PublishReceipt(ExecutionReceipt receipt)
    {
        if(receipt.State==ExecutionState.Prepare&&announcedRun!=receipt.RunId)
        {announcedRun=receipt.RunId;Emit(EventKind.AnimationStarted,40,receipt.CorrelationId,Scheduler.Source,StableHash.OfState(receipt));}
        if(receipt.State==ExecutionState.Perform)Emit(EventKind.FramePresented,30,receipt.CorrelationId,Scheduler.Source,
            $"{receipt.RunId}|{receipt.PresentedFrames}|{receipt.Evidence}");
        if(receipt.Reason=="Completed")Emit(EventKind.AnimationCompleted,70,receipt.CorrelationId,Scheduler.Source,
            $"{receipt.RunId}|{receipt.CorrelationId}|{receipt.PresentedFrames}|{receipt.Evidence}");
        else if(receipt.Reason?.StartsWith("Cancelled",StringComparison.Ordinal)==true)Emit(EventKind.AnimationCancelled,70,
            receipt.CorrelationId,Scheduler.Source,$"{receipt.RunId}|{receipt.Reason}");
    }
    private PlanContext Context()=>new(Emotions.Energy,MusicPlaying,Working,capabilities,
        World.Objects.Where(x=>x.State==WorldObjectState.Available).Select(x=>x.Kind).ToHashSet(),observedEvents);
    private bool IsNight(){int hour=(int)(8+Clock.NowMs/3_600_000)%24;return hour>=23||hour<6;}
    private void Emit(EventKind kind,int priority,long correlation,EventSource source,string payload="",EventEnvelope? parent=null)
    {
        long id;
        do { id=++eventId; } while(Bus.HasSeen(id));
        Memory.Working.RememberEvent(id);
        var item=Bus.Create(id,Clock.NowMs,kind,priority,correlation,source,payload,parent);
        if(kind is EventKind.AnimationCompleted or EventKind.AnimationCancelled)
        {
            trustedReceiptEvent=item;
            try{Bus.Publish(item);}
            finally{trustedReceiptEvent=null;}
        }
        else if(Bus.Publish(item))committedInputs?.Add(id);
    }

    private void RememberFeedback(bool positive)
    {
        string action=Brain.LastDecision?.ActionId??"unknown";Memory.Feedback(action,positive);Memory.Relationship.Observe(positive);
        int hour=(int)(8+Clock.NowMs/3_600_000)%24;
        Learning.Observe(action,positive,++externalCorrelation,Clock.NowMs,hour,
            action=="music_dance"?Scheduler.CurrentStep?.AnimationId:null);
    }
    private void Apply(SimulationInput input)
    {
        switch(input.Type)
        {
            case "music_start":Emit(EventKind.MusicStarted,80,++externalCorrelation,EventSource.Music,input.Payload);break;
            case "music_stop":Emit(EventKind.MusicStopped,80,++externalCorrelation,EventSource.Music,input.Payload);break;
            case "interact":Emit(EventKind.UserInteraction,90,++externalCorrelation,EventSource.Manual,input.Payload);break;
            case "hide":Emit(EventKind.PetHidden,100,++externalCorrelation,EventSource.System);break;
            case "show":Emit(EventKind.PetShown,100,++externalCorrelation,EventSource.System);break;
            case "quiet":Emit(EventKind.QuietModeChanged,100,++externalCorrelation,EventSource.Manual,input.Payload);break;
            case "work_start":Emit(EventKind.WorkStarted,80,++externalCorrelation,EventSource.Manual);break;
            case "work_stop":Emit(EventKind.WorkStopped,80,++externalCorrelation,EventSource.Manual);break;
            case "return":Emit(EventKind.UserReturned,80,++externalCorrelation,EventSource.Manual);break;
            case "focus":
                if(int.TryParse(input.Payload,out int seconds))
                    ReportInputFailure(Companion.StartTimer("focus",Math.Max(1,seconds),Clock.NowMs),input);
                else ReportInputFailure(OperationResult.Fail("Invalid timer duration"),input);
                break;
            case "feedback_positive":RememberFeedback(true);break;
            case "feedback_negative":RememberFeedback(false);break;
            case "spawn_temp":
                var spawned=World.Spawn(input.Payload,"yarn",new(650,420),new(35,35),["play"],Clock.NowMs+60000);
                if(spawned.Success)Emit(EventKind.ObjectCreated,50,++externalCorrelation,EventSource.System,input.Payload);
                else ReportInputFailure(OperationResult.Fail(spawned.Error??"Spawn failed"),input);
                break;
            case "note":
                var noted=Companion.AddNote(input.Payload,Clock.NowMs);
                if(noted.Success)Emit(EventKind.NoteCreated,50,++externalCorrelation,EventSource.Manual,input.Payload);
                else ReportInputFailure(noted,input);
                break;
            case "diagnostic":Emit(EventKind.Diagnostic,10,++externalCorrelation,EventSource.System,input.Payload);break;
            default:ReportInputFailure(OperationResult.Fail("Unknown simulation input"),input);break;
        }
    }

    private void ReportInputFailure(OperationResult result,SimulationInput input)
    {
        if(!result.Success)
            Emit(EventKind.Diagnostic,10,++externalCorrelation,EventSource.System,
                $"Input {input.Type} at {input.AtMs} rejected: {result.Error}");
    }

    public DeveloperSnapshot Snapshot()=>new(Clock.NowMs,Memory.Working.CurrentGoal,Scheduler.Current?.Id??"none",
        Scheduler.CurrentStep?.Id??"none",Scheduler.ActiveRunId,Brain.LastDecision,Emotions,Personality.Value,World.Snapshot(),Bus.Snapshot(),
        Memory.Episodes.Count,Memory.Habits.ToArray(),Companion.State.QuietMode);
    public SimulationReport Report(int steps)=>new(Seed,steps,Clock.NowMs,StateHash(),Decisions,Scheduler.CompletedPlans,Scheduler.CancelledPlans,
        Scheduler.ConfirmedSteps,Director.Started,Director.Completed,Director.Cancelled,ManualStarts,AutonomousStarts,Memory.Episodes.Count,
        Memory.Habits.Count,World.Objects.Count,Bus.Snapshot(),Bus.Snapshot().Errors);
    public string StateHash()=>StableHash.OfState(new{Clock.NowMs,Emotions,Personality.Value,Memory=Memory.Capture(Clock.NowMs),
        Plan=Scheduler.Current?.Id,Step=Scheduler.StepIndex,Director.Completed,Director.Cancelled,World=World.Objects.Select(x=>new{x.Id,x.State,x.ScenarioOwner}).OrderBy(x=>x.Id).ToArray(),
        MusicPlaying,Hidden,Working,Companion.State,Events=Bus.Snapshot().Journal});
    public OperationResult RecoverToIdle(string reason)
    {
        CancelPlan("self recovery: "+reason,null);ReleaseWorldObject(false);
        foreach(var item in World.Objects.Where(x=>x.State==WorldObjectState.InUse&&x.ScenarioOwner is not null).ToArray())
            World.CancelInteraction(item.Id,item.ScenarioOwner!,item.Id.StartsWith("temp-",StringComparison.Ordinal));
        Memory.Working.CurrentGoal="none";Memory.Working.ActivePlan="none";return OperationResult.Ok();
    }
    public TwinStateData CaptureTwinState()=>new(Clock.NowMs,Seed,Personality.Preset,Emotions,Personality.Value,
        Personality.Origin,Personality.Locked,Memory.Capture(Clock.NowMs),Learning.Capture(),Companion.State,MusicPlaying,Hidden,UserPresent,Working,
        IdleSeconds,nextAutonomousDecisionMs,World.PetPosition,World.Objects.OrderBy(x=>x.Id,StringComparer.Ordinal).ToArray());
    public OperationResult RestoreTwinState(TwinStateData state)
    {
        if(state.TimeMs!=Clock.NowMs||state.IdleSeconds<0||state.NextAutonomousMs<0||state.Objects.Any(x=>x.State==WorldObjectState.InUse))
            return OperationResult.Fail("Twin time or active object state invalid");
        float[] emotions=[state.Emotions.Joy,state.Emotions.Energy,state.Emotions.Curiosity,state.Emotions.Calm,
            state.Emotions.Excitement,state.Emotions.Boredom,state.Emotions.Confidence,state.Emotions.Sleepiness];
        if(emotions.Any(x=>!float.IsFinite(x)||x<0||x>1))return OperationResult.Fail("Invalid twin emotions");
        var personality=Personality.Restore(state.Preset,state.PersonalityOrigin,state.Personality,state.PersonalityLocked);
        var memory=Memory.Restore(state.Memory);var learning=Learning.Restore(state.Learning);
        var companion=Companion.Restore(state.Companion);var world=World.Restore(state.Objects,state.PetPosition);
        if(!personality.Success||!memory.Success||!learning.Success||!companion.Success||!world.Success)
            return OperationResult.Fail(personality.Error??memory.Error??learning.Error??companion.Error??world.Error??"Twin restore failed");
        Emotions=state.Emotions;MusicPlaying=state.MusicPlaying;Hidden=state.Hidden;UserPresent=state.UserPresent;
        Working=state.Working;IdleSeconds=state.IdleSeconds;nextAutonomousDecisionMs=state.NextAutonomousMs;return OperationResult.Ok();
    }
    public void RestoreInputLog(IEnumerable<SimulationInput> saved)=>RestoreInputLog(saved,null,true);

    internal void RestoreInputLog(IEnumerable<SimulationInput> saved,SimulationInput[]? pending,bool replayComplete,bool strictReplay=false)
    {
        var replay=new List<SimulationInput>();
        var next=new PriorityQueue<SimulationInput,(long AtMs,long Sequence)>();
        int replaySize=0,pendingSize=0;
        long sequence=0;
        void StagePending(SimulationInput input,int bytes)
        {
            if(next.Count>=InputStorageCapacity||pendingSize+bytes>InputStorageBytes)
                throw new InvalidDataException("Checkpoint pending inputs exceed time or storage bounds");
            next.Enqueue(input,(input.AtMs,++sequence));
            pendingSize+=bytes;
        }

        bool prefixFits=true;
        foreach(var input in saved)
        {
            int bytes=InputWeight(input);
            if(pending is null&&input.AtMs>Clock.NowMs)StagePending(input,bytes);
            if(replay.Count>=InputStorageCapacity||replaySize+bytes>InputStorageBytes)prefixFits=false;
            if(prefixFits){replay.Add(input);replaySize+=bytes;}
        }
        if(pending is not null)
            foreach(var input in pending)StagePending(input,InputWeight(input));

        if(strictReplay&&!prefixFits)throw new InvalidDataException("Checkpoint replay exceeds storage bounds");
        inputs.Clear();
        inputs.AddRange(replay);
        scheduled.Clear();
        scheduled.EnqueueRange(next.UnorderedItems);
        inputSequence=sequence;
        inputBytes=replaySize;
        pendingBytes=pendingSize;
        ReplayComplete=replayComplete&&prefixFits;
    }
    public OperationResult RunScenario(string id,EventSource source,IReadOnlyDictionary<string,string>? grants=null) =>
        Capabilities.AuthorizeAll(["scenario.builtin"],grants,Clock.NowMs)
            ? StartAuthorizedScenario(id,source) : OperationResult.Fail("Unauthorized scenario");

    internal OperationResult StartAuthorizedScenario(string id,EventSource source)
    {
        var goal=id switch{"wake"=>GoalKind.Wake,"play"=>GoalKind.Play,"music"=>GoalKind.Music,"work"=>GoalKind.Work,
            "explore"=>GoalKind.Explore,"rest"=>GoalKind.Rest,"groom"=>GoalKind.Groom,_=>(GoalKind?)null};
        if(goal is null)return OperationResult.Fail("Unknown built-in scenario");CancelPlan("scenario skill",null);StartPlan(PlanLibrary.For(goal.Value),source,"skill");return OperationResult.Ok();
    }
    private OperationResult SetActivity(int level){if(level<0||level>4)return OperationResult.Fail("Activity out of range");Companion.State.Activity=level;return OperationResult.Ok();}
    private OperationResult SetMode(string mode){if(mode is not("quiet" or "true" or "false" or "normal"))return OperationResult.Fail("Unknown mode");
        Emit(EventKind.QuietModeChanged,100,++externalCorrelation,EventSource.Skill,(mode=="quiet"||mode=="true").ToString().ToLowerInvariant());return OperationResult.Ok();}
    private OperationResult FinishRest(){if(Scheduler.Current?.Goal==GoalKind.Rest)CancelPlan("rest finished",null);return OperationResult.Ok();}
    internal OperationResult StartWorkSession(){if(Working)return OperationResult.Fail("Work already started");Emit(EventKind.WorkStarted,80,++externalCorrelation,EventSource.Skill);return OperationResult.Ok();}
    internal OperationResult StopWorkSession(){if(!Working)return OperationResult.Fail("Work is not active");Emit(EventKind.WorkStopped,80,++externalCorrelation,EventSource.Skill);return OperationResult.Ok();}
    private string RunDiagnosticSimulation(int events)=>SimulationRunner.Run(9182,Math.Clamp(events,1,100000),[]).FinalStateHash;
    private sealed class AuthorizedSkillHost(LifeSimulation simulation):ISkillHost
    {
        public OperationResult RunScenario(string id,EventSource source)=>simulation.StartAuthorizedScenario(id,source);
        public OperationResult SetActivity(int level)=>simulation.SetActivity(level);
        public OperationResult SetMode(string mode)=>simulation.SetMode(mode);
        public OperationResult FinishRest()=>simulation.FinishRest();
        public string RunDiagnosticSimulation(int events)=>simulation.RunDiagnosticSimulation(events);
    }
}

public static class SimulationRunner
{
    public static SimulationReport Run(int seed,int steps,IEnumerable<SimulationInput> inputs,PersonalityPreset preset=PersonalityPreset.Balanced)
    {
        var simulation=new LifeSimulation(seed,preset);foreach(var input in inputs.OrderBy(x=>x.AtMs))simulation.Enqueue(input);
        return simulation.Run(steps);
    }
    public static string Replay(int seed,int steps,IEnumerable<SimulationInput> inputs)=>SimulationRunner.Run(seed,steps,inputs).FinalStateHash;
}
