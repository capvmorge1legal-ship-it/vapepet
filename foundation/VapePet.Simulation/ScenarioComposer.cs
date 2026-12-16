using System.Text.Json;
using System.Text.Json.Serialization;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class ComposerDocument
{
    public int Version { get;set;}=2;public string Id { get;set;}="";public string Title { get;set;}="";
    public string StartStep { get;set;}="";public List<ComposerStep> Steps { get;set;}=[];
}
public sealed class ComposerStep
{
    public string Id { get;set;}="";public string Type { get;set;}="sequence";public string Next { get;set;}="";public string OnFalse { get;set;}="";
    public string AnimationId { get;set;}="";public List<string> ParallelWith { get;set;}=[];
    public string ObjectId { get;set;}="";public string ObjectKind { get;set;}="";public string WaitEvent { get;set;}="";
    public string ConditionKey { get;set;}="";public string Emotion { get;set;}="";public float Delta { get;set;}
    public float PetX { get;set;}=100;public float PetY { get;set;}=300;public int DurationMs { get;set;}=900;
    public int TimeoutMs { get;set;}=5000;public int MaxIterations { get;set;}=1;
}
public sealed record ComposerValidation(bool Success,IReadOnlyList<string> Errors);
public sealed record ComposerResult(bool Success,string ScenarioId,string Outcome,int Transitions,int Animations,int Repetitions,
    IReadOnlyList<string> OwnedObjects,IReadOnlyList<string> RemainingObjects,IReadOnlyDictionary<string,float> Emotions,string StateHash,string? Error=null);

public static class ScenarioComposer
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private static readonly HashSet<string> Types=new(StringComparer.Ordinal)
    {"sequence","animation","parallel","spawn_object","remove_object","wait_event","condition","loop","emotion","world_state","recovery"};
    public static ComposerDocument Import(string json)
    {
        if(string.IsNullOrWhiteSpace(json)||System.Text.Encoding.UTF8.GetByteCount(json)>262144)throw new InvalidDataException("Composer document size invalid");
        try{var document=JsonSerializer.Deserialize<ComposerDocument>(json,Json)??throw new InvalidDataException("Empty composer document");
            var validation=Validate(document);if(!validation.Success)throw new InvalidDataException(string.Join("; ",validation.Errors));return document;}
        catch(Exception ex)when(ex is JsonException or NotSupportedException){throw new InvalidDataException("Composer JSON invalid",ex);}
    }
    public static string Export(ComposerDocument document)
    {var validation=Validate(document);if(!validation.Success)throw new InvalidDataException(string.Join("; ",validation.Errors));return JsonSerializer.Serialize(document,Json);}
    public static ComposerValidation Validate(ComposerDocument document)
    {
        var errors=new List<string>();if(document.Version!=2)errors.Add("Only composer schema version 2 is supported");
        if(string.IsNullOrWhiteSpace(document.Id)||document.Id.Length>100)errors.Add("Invalid scenario ID");
        if(document.Steps.Count==0||document.Steps.Count>128)errors.Add("Step count must be 1..128");
        var steps=document.Steps.Where(x=>!string.IsNullOrWhiteSpace(x.Id)).GroupBy(x=>x.Id,StringComparer.Ordinal).ToDictionary(x=>x.Key,x=>x.First(),StringComparer.Ordinal);
        if(steps.Count!=document.Steps.Count)errors.Add("Step IDs must be non-empty and unique");if(!steps.ContainsKey(document.StartStep))errors.Add("Missing start step reference");
        foreach(var step in document.Steps)
        {
            if(!Types.Contains(step.Type))errors.Add($"Unsupported operation {step.Id}:{step.Type}");
            if(step.Id.Length>80||step.DurationMs<100||step.DurationMs>30000||step.TimeoutMs<100||step.TimeoutMs>60000||step.MaxIterations<1||step.MaxIterations>32||step.ParallelWith.Count>3)
                errors.Add("Limits invalid at "+step.Id);
            foreach(var next in new[]{step.Next,step.OnFalse})if(next.Length>0&&!steps.ContainsKey(next))errors.Add($"Missing reference {step.Id}->{next}");
            if(step.Type is "animation" or "parallel"&&(!AnimationCatalog.All.ContainsKey(step.AnimationId)||step.ParallelWith.Any(x=>!AnimationCatalog.All.ContainsKey(x))))errors.Add("Unknown animation at "+step.Id);
            if(step.Type is "spawn_object" or "remove_object"&&(step.ObjectId.Length==0||step.ObjectId.Length>80))errors.Add("Object ID required at "+step.Id);
            if(step.Type=="spawn_object"&&(step.ObjectKind.Length==0||step.ObjectKind.Length>40))errors.Add("Object kind required at "+step.Id);
            if(step.Type=="wait_event"&&!Enum.TryParse<EventKind>(step.WaitEvent,true,out _))errors.Add("Unknown wait event at "+step.Id);
            if(step.Type=="condition"&&step.ConditionKey.Length==0)errors.Add("Condition key required at "+step.Id);
            if(step.Type=="loop"&&step.OnFalse.Length==0)errors.Add("Bounded loop requires an exit reference at "+step.Id);
            if(step.Type=="emotion"&&(step.Emotion is not("joy" or "energy" or "curiosity" or "calm")||!float.IsFinite(step.Delta)||Math.Abs(step.Delta)>1))errors.Add("Invalid emotion operation at "+step.Id);
            if(step.Type=="world_state"&&(!float.IsFinite(step.PetX)||!float.IsFinite(step.PetY)||step.PetX<0||step.PetX>1000||step.PetY<0||step.PetY>600))errors.Add("Invalid world position at "+step.Id);
        }
        if(steps.Count>0){var colors=new Dictionary<string,int>(StringComparer.Ordinal);foreach(var id in steps.Keys)Visit(id,steps,colors,0,errors);}
        return new(errors.Count==0,errors);
    }
    private static void Visit(string id,Dictionary<string,ComposerStep> steps,Dictionary<string,int> colors,int depth,List<string> errors)
    {
        if(!steps.ContainsKey(id))return;if(depth>128){errors.Add("Composer graph depth exceeded");return;}if(colors.GetValueOrDefault(id)==2)return;
        if(colors.GetValueOrDefault(id)==1){if(steps[id].Type!="loop")errors.Add("Unbounded cycle detected at "+id);return;}
        colors[id]=1;var step=steps[id];foreach(var next in new[]{step.Next,step.OnFalse})if(next.Length>0)Visit(next,steps,colors,depth+1,errors);colors[id]=2;
    }
}

public sealed class ScenarioComposerRunner
{
    public ComposerResult Run(ComposerDocument document,ISet<string>? observedEvents=null)
    {
        observedEvents??=new HashSet<string>(StringComparer.Ordinal);var valid=ScenarioComposer.Validate(document);
        if(!valid.Success)return new(false,document.Id,"Invalid",0,0,0,[],[],new Dictionary<string,float>(),"",string.Join("; ",valid.Errors));
        var steps=document.Steps.ToDictionary(x=>x.Id,StringComparer.Ordinal);var world=new VirtualWorld();var owned=new HashSet<string>(StringComparer.Ordinal);
        var emotions=new Dictionary<string,float>(StringComparer.Ordinal){{"joy",.6f},{"energy",.7f},{"curiosity",.6f},{"calm",.5f}};
        var iterations=new Dictionary<string,int>(StringComparer.Ordinal);string? current=document.StartStep;int transitions=0,animations=0,repetitions=0;long time=0,run=0;bool recovered=false;
        try
        {
            while(current?.Length>0)
            {
                if(++transitions>512)throw new InvalidDataException("Runtime transition limit exceeded");var step=steps[current];
                switch(step.Type)
                {
                    case "sequence":current=step.Next;break;
                    case "condition":current=observedEvents.Contains(step.ConditionKey)?step.Next:step.OnFalse;break;
                    case "loop":
                        int count=iterations.GetValueOrDefault(step.Id)+1;iterations[step.Id]=count;
                        if(count>step.MaxIterations){current=step.OnFalse;}else{repetitions++;current=step.Next;}break;
                    case "animation":case "parallel":
                        string[] ids=new[]{step.AnimationId}.Concat(step.ParallelWith).ToArray();var directors=ids.Select(_=>new AnimationDirector()).ToArray();bool[] done=new bool[ids.Length];
                        for(int i=0;i<ids.Length;i++){var result=directors[i].Start(new(++run,1,ids[i],document.Id,0,step.DurationMs,30,true,EventSource.Manual),time);if(!result.Success)throw new InvalidDataException(result.Error);}
                        long deadline=time+step.TimeoutMs;while(done.Any(x=>!x)&&time<=deadline){time+=100;for(int i=0;i<ids.Length;i++)if(!done[i])foreach(var receipt in directors[i].Tick(time))if(receipt.Reason is not null){if(receipt.Reason!="Completed")throw new InvalidDataException(receipt.Reason);done[i]=true;}}
                        if(done.Any(x=>!x))throw new TimeoutException("Animation timeout at "+step.Id);animations+=ids.Length;current=step.Next;break;
                    case "spawn_object":
                        var spawned=world.Spawn(step.ObjectId,step.ObjectKind,new(700,450),new(40,40),["play","investigate","rest"],0);if(!spawned.Success)throw new InvalidDataException(spawned.Error);owned.Add(step.ObjectId);current=step.Next;break;
                    case "remove_object":
                        Remove(world,step.ObjectId,document.Id);owned.Remove(step.ObjectId);current=step.Next;break;
                    case "wait_event":
                        if(!observedEvents.Contains(step.WaitEvent))throw new TimeoutException("Event timeout: "+step.WaitEvent);time+=step.TimeoutMs;current=step.Next;break;
                    case "emotion":emotions[step.Emotion]=Math.Clamp(emotions[step.Emotion]+step.Delta,0,1);current=step.Next;break;
                    case "world_state":if(world.PlanRoute(new(step.PetX,step.PetY)).Count==0)throw new InvalidDataException("World destination blocked");world.Tick(time);current=step.Next;break;
                    case "recovery":Cleanup(world,owned,document.Id);recovered=true;current=step.Next;break;
                    default:throw new InvalidDataException("Unsupported composer operation");
                }
                world.Tick(time);
            }
            Cleanup(world,owned,document.Id);string hash=StableHash.OfState(new{document.Id,transitions,animations,repetitions,emotions,World=world.Objects.Select(x=>x.Id).Order().ToArray(),time,recovered});
            return new(true,document.Id,recovered?"Recovered":"Completed",transitions,animations,repetitions,owned.Order().ToArray(),world.Objects.Select(x=>x.Id).Order().ToArray(),emotions,hash);
        }
        catch(Exception ex)when(ex is InvalidDataException or TimeoutException or InvalidOperationException)
        {Cleanup(world,owned,document.Id);return new(false,document.Id,"RecoveredAfterFailure",transitions,animations,repetitions,owned.Order().ToArray(),world.Objects.Select(x=>x.Id).Order().ToArray(),emotions,"",ex.Message);}
    }
    private static void Cleanup(VirtualWorld world,HashSet<string> owned,string owner){foreach(var id in owned.ToArray()){Remove(world,id,owner);owned.Remove(id);}}
    private static void Remove(VirtualWorld world,string id,string owner)
    {
        var item=world.Objects.FirstOrDefault(x=>x.Id==id)??throw new InvalidDataException("Object not found: "+id);
        if(item.State==WorldObjectState.Available){var begun=world.BeginInteraction(id,"play",owner);if(!begun.Success)throw new InvalidDataException(begun.Error);}
        var removed=world.CancelInteraction(id,owner);if(!removed.Success)throw new InvalidDataException(removed.Error);
    }
}
