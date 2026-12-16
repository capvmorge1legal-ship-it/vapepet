using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed record SkillParameter(string Type,bool Required,double Minimum=-1_000_000,double Maximum=1_000_000);
public sealed record SkillDescriptor(string Id,int Version,string Description,IReadOnlyList<string> Capabilities,
    Dictionary<string,SkillParameter> InputSchema,bool SupportsCancellation,IReadOnlyList<string> Events);
public sealed record SkillInvocation(string Id,Dictionary<string,JsonElement> Parameters,CancellationToken CancellationToken,IReadOnlyDictionary<string,string>? Grants=null);
public sealed record SkillResult(bool Success,string? Error,Dictionary<string,string> Output)
{
    public bool Unauthorized { get; init; }
}
public interface ISkillHost
{
    OperationResult RunScenario(string id,EventSource source);OperationResult SetActivity(int level);OperationResult SetMode(string mode);
    OperationResult FinishRest();string RunDiagnosticSimulation(int events);
}
public sealed class SkillEngine
{
    private sealed record Entry(SkillDescriptor Descriptor,Func<SkillInvocation,SkillResult> Handler);
    private readonly Dictionary<string,Entry> entries=new(StringComparer.Ordinal);
    private readonly CapabilityBroker broker;
    private readonly Func<long> clock;
    public IReadOnlyCollection<SkillDescriptor> Registry=>entries.Values.Select(x=>Copy(x.Descriptor)).ToArray();
    public IReadOnlyCollection<SkillDescriptor> Catalog=>Registry;
    public SkillEngine(CompanionEngine companion,ISkillHost host,Func<long> clock,CapabilityBroker? broker=null)
    {
        this.clock=clock;
        this.broker=broker??new CapabilityBroker();
        Register(new("timer.start",1,"Запустить локальный таймер",["companion.timer"],new(){["kind"]=new("string",true),["minutes"]=new("number",true,1,240)},false,[EventKind.TimerCompleted.ToString()]),call=>
        {string kind=String(call,"kind");int minutes=Integer(call,"minutes");var result=companion.StartTimer(kind,minutes,clock());return Result(result,new(){["kind"]=kind,["minutes"]=minutes.ToString()});});
        Register(new("reminder.show",1,"Показать локальное напоминание",["companion.reminder"],new(){["text"]=new("string",true)},false,[EventKind.ReminderRequested.ToString()]),call=>
            companion.State.QuietMode?Result(OperationResult.Ok(),new(){["deferred"]="true"}):Result(OperationResult.Ok(),new(){["text"]=String(call,"text")}));
        Register(new("scenario.start",1,"Запустить встроенный сценарий",["scenario.builtin"],new(){["id"]=new("string",true)},true,[EventKind.ScenarioRequested.ToString()]),call=>Result(host.RunScenario(String(call,"id"),EventSource.Skill)));
        Register(new("activity.set",1,"Изменить уровень активности",["settings.activity"],new(){["level"]=new("number",true,0,4)},false,[]),call=>Result(host.SetActivity(Integer(call,"level"))));
        Register(new("mode.set",1,"Переключить режим",["settings.mode"],new(){["mode"]=new("string",true)},true,[EventKind.QuietModeChanged.ToString()]),call=>Result(host.SetMode(String(call,"mode"))));
        Register(new("note.create",1,"Создать локальную заметку",["companion.note"],new(){["text"]=new("string",true)},false,[EventKind.NoteCreated.ToString()]),call=>Result(companion.AddNote(String(call,"text"),clock())));
        Register(new("rest.finish",1,"Завершить отдых",["animation.rest"],new(),true,[]),call=>Result(host.FinishRest()));
        Register(new("diagnostics.simulate",1,"Запустить безопасную диагностическую симуляцию",["diagnostics.local"],new(){["events"]=new("number",true,1,100000)},false,[EventKind.Diagnostic.ToString()]),call=>
            Result(OperationResult.Ok(),new(){["reportHash"]=host.RunDiagnosticSimulation(Integer(call,"events"))}));
    }
    internal void Register(SkillDescriptor descriptor,Func<SkillInvocation,SkillResult> handler)
    {
        if(descriptor.Capabilities.Count==0||descriptor.Capabilities.Any(string.IsNullOrWhiteSpace)||descriptor.Version<1||string.IsNullOrWhiteSpace(descriptor.Id)||entries.ContainsKey(descriptor.Id))throw new ArgumentException("Invalid skill");
        entries.Add(descriptor.Id,new(Copy(descriptor),handler));
    }
    internal bool Unregister(string id)=>entries.Remove(id);
    public bool Contains(string id)=>entries.ContainsKey(id);
    public SkillResult Invoke(string id,Dictionary<string,JsonElement>? parameters,CancellationToken cancellationToken=default,
        IReadOnlyDictionary<string,string>? grants=null)
    {
        if(!entries.TryGetValue(id,out var entry))return new SkillResult(false,"Unknown or untrusted skill",new()){Unauthorized=true};
        parameters??=new Dictionary<string,JsonElement>();
        foreach(var schema in entry.Descriptor.InputSchema)
        {
            if(!parameters.TryGetValue(schema.Key,out var value)){if(schema.Value.Required)return new(false,"Missing parameter "+schema.Key,new Dictionary<string,string>());continue;}
            bool valid=schema.Value.Type switch{"string"=>value.ValueKind==JsonValueKind.String&&value.GetString()!.Length<=2000,
                "number"=>value.ValueKind==JsonValueKind.Number&&value.TryGetDouble(out double n)&&n>=schema.Value.Minimum&&n<=schema.Value.Maximum,
                "boolean"=>value.ValueKind is JsonValueKind.True or JsonValueKind.False,_=>false};
            if(!valid)return new(false,"Invalid parameter "+schema.Key,new Dictionary<string,string>());
        }
        if(parameters.Keys.Any(x=>!entry.Descriptor.InputSchema.ContainsKey(x)))return new(false,"Unexpected parameter",new Dictionary<string,string>());
        if(cancellationToken.IsCancellationRequested)return new(false,"Cancelled",new Dictionary<string,string>());
        if(!broker.AuthorizeAll(entry.Descriptor.Capabilities,grants,clock()))
            return new SkillResult(false,"Unauthorized capability",new()){Unauthorized=true};
        try{return entry.Handler(new(id,parameters,cancellationToken,grants));}catch(OperationCanceledException){return new(false,"Cancelled",new Dictionary<string,string>());}
        catch(Exception ex){return new(false,ex.GetType().Name+": "+ex.Message,new Dictionary<string,string>());}
    }
    private static SkillDescriptor Copy(SkillDescriptor descriptor) => descriptor with
    {
        Capabilities=descriptor.Capabilities.ToArray(),
        InputSchema=new(descriptor.InputSchema,StringComparer.Ordinal),
        Events=descriptor.Events.ToArray()
    };
    private static SkillResult Result(OperationResult result,Dictionary<string,string>? output=null)=>new(result.Success,result.Error,output??new Dictionary<string,string>());
    private static string String(SkillInvocation call,string key)=>call.Parameters[key].GetString()??"";
    private static int Integer(SkillInvocation call,string key)=>call.Parameters[key].GetInt32();
}
