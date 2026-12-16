using System.Text.Json;
using System.Text.Json.Serialization;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class ScenarioDocument
{
    public int Version { get;set;}=1;public string Id { get;set;}="";public string Title { get;set;}="";
    public int Repeat { get;set;}=1;public List<ScenarioStep> Steps { get;set;}=[];
    public string CancelEvent { get;set;}="";
}
public sealed class ScenarioStep
{
    public string Id { get;set;}="";public string Type { get;set;}="";public string AnimationId { get;set;}="";
    public int DurationMs { get;set;}=900;public string WaitEvent { get;set;}="";public int TimeoutMs { get;set;}=5000;
    public List<string> ParallelWith { get;set;}=[];public string ObjectId { get;set;}="";public string ObjectKind { get;set;}="";
}
public sealed record ScenarioRunResult(bool Success,string ScenarioId,int StepsExecuted,int Repetitions,string StateHash,string? Error=null,string Outcome="Completed");
public static class ScenarioLoader
{
    private static readonly JsonSerializerOptions Json=new(){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,WriteIndented=true};
    public static ScenarioDocument Parse(string json)
    {
        if(string.IsNullOrWhiteSpace(json)||System.Text.Encoding.UTF8.GetByteCount(json)>131072)throw new InvalidDataException("Scenario size invalid");
        try
        {
            var document=JsonSerializer.Deserialize<ScenarioDocument>(json,Json)??throw new InvalidDataException("Empty scenario");
            var result=Validate(document);if(!result.Success)throw new InvalidDataException(result.Error);return document;
        }
        catch(Exception ex)when(ex is JsonException or NotSupportedException){throw new InvalidDataException("Scenario JSON invalid",ex);}
    }
    public static OperationResult Validate(ScenarioDocument document)
    {
        if(document.Version!=1||string.IsNullOrWhiteSpace(document.Id)||document.Repeat<1||document.Repeat>FoundationBudgets.MaxScenarioRepeat||
            document.Steps.Count==0||document.Steps.Count>FoundationBudgets.MaxPlanSteps)return OperationResult.Fail("Scenario limits or version invalid");
        if(document.CancelEvent.Length>0&&!Enum.TryParse<EventKind>(document.CancelEvent,true,out _))
            return OperationResult.Fail("Invalid cancellation event");
        foreach(var step in document.Steps)
        {
            if(string.IsNullOrWhiteSpace(step.Id)||step.DurationMs<100||step.DurationMs>30000||step.TimeoutMs<100||step.TimeoutMs>60000||
                step.ParallelWith.Count>3)return OperationResult.Fail("Invalid scenario step "+step.Id);
            bool valid=step.Type switch{
                "animation"=>AnimationCatalog.All.ContainsKey(step.AnimationId)&&step.ParallelWith.All(AnimationCatalog.All.ContainsKey),
                "wait_event"=>Enum.TryParse<EventKind>(step.WaitEvent,true,out _),"spawn_object"=>!string.IsNullOrWhiteSpace(step.ObjectId)&&!string.IsNullOrWhiteSpace(step.ObjectKind),
                "remove_object"=>!string.IsNullOrWhiteSpace(step.ObjectId),_=>false};
            if(!valid)return OperationResult.Fail("Unsupported scenario operation "+step.Id);
        }
        return OperationResult.Ok();
    }
    public static string Serialize(ScenarioDocument document)=>JsonSerializer.Serialize(document,Json);
}

public sealed class DeclarativeScenarioRunner
{
    public ScenarioRunResult Run(ScenarioDocument scenario,ISet<string>? observedEvents=null)
    {
        observedEvents??=new HashSet<string>();var world=new VirtualWorld();long time=0,run=0;int executed=0;
        try
        {
            for(int repetition=0;repetition<scenario.Repeat;repetition++)
            foreach(var step in scenario.Steps)
            {
                if(scenario.CancelEvent.Length>0&&observedEvents.Contains(scenario.CancelEvent))
                {
                    string cancelledHash=StableHash.OfState(new{scenario.Id,executed,Repetitions=repetition,Cancelled=true,Time=time});
                    return new(true,scenario.Id,executed,repetition,cancelledHash,Outcome:"Cancelled");
                }
                switch(step.Type)
                {
                    case "wait_event":
                        if(!observedEvents.Contains(step.WaitEvent))return Fail(scenario,executed,repetition+1,"Event timeout: "+step.WaitEvent);
                        time+=step.TimeoutMs;break;
                    case "spawn_object":
                        var spawned=world.Spawn(step.ObjectId,step.ObjectKind,new(700,450),new(40,40),["play"],time+60000);
                        if(!spawned.Success)return Fail(scenario,executed,repetition+1,spawned.Error);break;
                    case "remove_object":
                        var existing=world.Objects.FirstOrDefault(x=>x.Id==step.ObjectId);
                        if(existing is null)return Fail(scenario,executed,repetition+1,"Object not found");
                        if(existing.State==WorldObjectState.Available){var begin=world.BeginInteraction(step.ObjectId,"play",scenario.Id);if(!begin.Success)return Fail(scenario,executed,repetition+1,begin.Error);}
                        var removed=world.CancelInteraction(step.ObjectId,scenario.Id);if(!removed.Success)return Fail(scenario,executed,repetition+1,removed.Error);break;
                    case "animation":
                        var ids=new[]{step.AnimationId}.Concat(step.ParallelWith).ToArray();var directors=ids.Select(x=>new AnimationDirector()).ToArray();
                        for(int i=0;i<ids.Length;i++)
                        {var result=directors[i].Start(new(++run,1,ids[i],scenario.Id,executed,step.DurationMs,30,true,EventSource.Manual),time);
                            if(!result.Success)return Fail(scenario,executed,repetition+1,result.Error);}
                        bool[] done=new bool[ids.Length];long deadline=time+step.TimeoutMs;
                        while(done.Any(x=>!x)&&time<=deadline)
                        {
                            time+=100;
                            for(int i=0;i<directors.Length;i++)if(!done[i])
                                foreach(var receipt in directors[i].Tick(time))if(receipt.Reason is not null)
                                {if(receipt.Reason!="Completed")return Fail(scenario,executed,repetition+1,receipt.Reason);done[i]=true;}
                        }
                        if(done.Any(x=>!x))return Fail(scenario,executed,repetition+1,"Animation timeout");break;
                    default:return Fail(scenario,executed,repetition+1,"Unsupported operation");
                }
                executed++;world.Tick(time);
            }
            string hash=StableHash.OfState(new{scenario.Id,executed,scenario.Repeat,Objects=world.Objects.Select(x=>x.Id).Order().ToArray(),Time=time});
            return new(true,scenario.Id,executed,scenario.Repeat,hash);
        }
        catch(Exception ex){return Fail(scenario,executed,repetition:1,ex.Message);}
    }
    private static ScenarioRunResult Fail(ScenarioDocument scenario,int steps,int repetition,string? error)=>
        new(false,scenario.Id,steps,repetition,"",error,"Failed");
}
