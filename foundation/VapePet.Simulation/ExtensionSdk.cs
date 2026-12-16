using System.Text.Json;
using VapePet.Core;
using VapePet.Intelligence;

namespace VapePet.Simulation;

public sealed record ExtensionManifest(string Id,string Name,int ApiVersion,string Version,IReadOnlyList<string> Capabilities);
public sealed record ExtensionRegistration(string Id,IReadOnlyList<string> Skills,IReadOnlyList<string> Events,IReadOnlyList<string> Scenarios,
    IReadOnlyList<string> ObjectTypes,IReadOnlyList<string> ProposalSources,IReadOnlyList<string> Diagnostics);
public sealed record ProposalSourceDefinition(string Id,string ActionId,float Adjustment,string Reason);
public interface ITrustedExtension { ExtensionManifest Manifest { get; } void Register(ExtensionContext context); }

public sealed class ExtensionContext
{
    private readonly ExtensionHost host;private readonly ExtensionManifest manifest;private readonly List<string> skills=[],events=[],scenarios=[],objects=[],proposals=[],diagnostics=[];
    internal ExtensionContext(ExtensionHost host,ExtensionManifest manifest){this.host=host;this.manifest=manifest;}
    internal LifeSimulation Simulation=>host.Simulation;
    internal string? Error { get;private set; }
    public OperationResult AddSkill(SkillDescriptor descriptor,Func<SkillInvocation,SkillResult> handler)
    {
        if(!Allowed("skill."+descriptor.Id))return Track(OperationResult.Fail("Capability is not declared: skill."+descriptor.Id));
        try{host.Skills.Register(descriptor,handler);skills.Add(descriptor.Id);return OperationResult.Ok();}catch(ArgumentException ex){return Track(OperationResult.Fail(ex.Message));}
    }
    public OperationResult AddEvent(string eventName)
    {if(!ValidName(eventName)||!Allowed("event."+eventName))return Track(OperationResult.Fail("Event capability is not declared"));events.Add(eventName);return OperationResult.Ok();}
    public OperationResult AddScenario(ComposerDocument document)
    {if(!Allowed("scenario."+document.Id))return Track(OperationResult.Fail("Scenario capability is not declared"));var result=host.AddScenario(document);if(result.Success)scenarios.Add(document.Id);return Track(result);}
    public OperationResult AddObjectType(string kind)
    {if(!ValidName(kind)||!Allowed("object."+kind))return Track(OperationResult.Fail("Object capability is not declared"));objects.Add(kind);return OperationResult.Ok();}
    public OperationResult AddProposalSource(ProposalSourceDefinition definition)
    {
        if(!ValidName(definition.Id)||!ValidName(definition.ActionId)||definition.Adjustment is <(-.5f) or >.5f||!Allowed("proposal."+definition.Id))return Track(OperationResult.Fail("Proposal capability or limits invalid"));
        host.ProposalSources.Add(definition);proposals.Add(definition.Id);return OperationResult.Ok();
    }
    public OperationResult AddDiagnostic(string id,Func<string> inspector)
    {if(!ValidName(id)||!Allowed("diagnostic."+id))return Track(OperationResult.Fail("Diagnostic capability is not declared"));host.Diagnostics.Add(id,inspector);diagnostics.Add(id);return OperationResult.Ok();}
    internal ExtensionRegistration Registration()=>new(manifest.Id,skills.ToArray(),events.ToArray(),scenarios.ToArray(),objects.ToArray(),proposals.ToArray(),diagnostics.ToArray());
    private OperationResult Track(OperationResult result){if(!result.Success)Error??=result.Error;return result;}
    private bool Allowed(string capability)=>manifest.Capabilities.Contains(capability,StringComparer.Ordinal);
    private static bool ValidName(string value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=100&&value.All(x=>char.IsLetterOrDigit(x)||x is '.' or '_' or '-');
}

public sealed class ExtensionHost
{
    private readonly List<ExtensionRegistration> registrations=[];
    public const int ApiVersion=2;
    public ExtensionHost(LifeSimulation simulation){Simulation=simulation;Skills=simulation.Skills;}
    public LifeSimulation Simulation { get; }
    public SkillEngine Skills { get; }
    internal List<ProposalSourceDefinition> ProposalSources { get; }=[];
    internal Dictionary<string,Func<string>> Diagnostics { get; }=new(StringComparer.Ordinal);
    private Dictionary<string,ComposerDocument> Scenarios { get; }=new(StringComparer.Ordinal);
    public IReadOnlyList<ExtensionRegistration> Registrations=>registrations;
    public OperationResult Load(ITrustedExtension extension)
    {
        var manifest=extension.Manifest;if(registrations.Any(x=>x.Id==manifest.Id))return OperationResult.Fail("Extension already loaded");
        if(manifest.ApiVersion!=ApiVersion||string.IsNullOrWhiteSpace(manifest.Id)||manifest.Capabilities.Count>64||manifest.Capabilities.Any(x=>string.IsNullOrWhiteSpace(x)))
            return OperationResult.Fail("Unsupported extension API or manifest");
        var context=new ExtensionContext(this,manifest);
        try
        {
            extension.Register(context);if(context.Error is not null){Rollback(context.Registration());return OperationResult.Fail("Extension registration rolled back: "+context.Error);}
            var registration=context.Registration();registrations.Add(registration);return OperationResult.Ok();
        }
        catch(Exception ex){Rollback(context.Registration());return OperationResult.Fail("Extension registration rolled back: "+ex.Message);}
    }
    public OperationResult Unload(string id)
    {
        var registration=registrations.FirstOrDefault(x=>x.Id==id);if(registration is null)return OperationResult.Fail("Extension not loaded");
        Rollback(registration);registrations.Remove(registration);return OperationResult.Ok();
    }
    public ComposerDocument Scenario(string id)=>Scenarios.TryGetValue(id,out var scenario)?scenario:throw new InvalidDataException("Unknown extension scenario");
    public IReadOnlyDictionary<string,string> RunDiagnostics()
    {var output=new Dictionary<string,string>(StringComparer.Ordinal);foreach(var pair in Diagnostics)try{output[pair.Key]=pair.Value()[..Math.Min(1000,pair.Value().Length)];}catch(Exception ex){output[pair.Key]="Error: "+ex.GetType().Name;}return output;}
    internal OperationResult AddScenario(ComposerDocument document)
    {var valid=ScenarioComposer.Validate(document);if(!valid.Success||Scenarios.ContainsKey(document.Id))return OperationResult.Fail("Invalid or duplicate extension scenario: "+string.Join("; ",valid.Errors));Scenarios.Add(document.Id,document);return OperationResult.Ok();}
    private void Rollback(ExtensionRegistration registration)
    {
        foreach(string id in registration.Skills)Skills.Unregister(id);foreach(string id in registration.Scenarios)Scenarios.Remove(id);
        foreach(string id in registration.Diagnostics)Diagnostics.Remove(id);ProposalSources.RemoveAll(x=>registration.ProposalSources.Contains(x.Id));
    }
}

public sealed class ProductivityPack : ITrustedExtension
{
    public ExtensionManifest Manifest { get; }=new("builtin.productivity","Productivity Pack",2,"1.0.0",
        ["skill.work.start","skill.work.stop","skill.timer.cancel","skill.task.current","diagnostic.productivity"]);
    public void Register(ExtensionContext c)
    {
        var companion=c.Simulation.Companion;Func<long> clock=()=>c.Simulation.Clock.NowMs;
        c.AddSkill(new("work.start",1,"Начать синтетический рабочий период",["productivity.work"],new(),false,[EventKind.WorkStarted.ToString()]),_=>
        {var result=c.Simulation.StartWorkSession();return new(result.Success,result.Error,result.Success?new(){["started"]=clock().ToString()}:new());});
        c.AddSkill(new("work.stop",1,"Завершить синтетический рабочий период",["productivity.work"],new(),false,[EventKind.WorkStopped.ToString()]),_=>
        {var result=c.Simulation.StopWorkSession();return new(result.Success,result.Error,result.Success?new(){["totalWorkMs"]=companion.State.TotalWorkMs.ToString()}:new());});
        c.AddSkill(new("timer.cancel",1,"Отменить локальный таймер",["companion.timer"],new(){["id"]=new("string",true)},true,[]),call=>
        {var result=companion.CancelTimer(call.Parameters["id"].GetString()??"");return new(result.Success,result.Error,new());});
        c.AddSkill(new("task.current",1,"Показать текущую задачу",["productivity.task"],new(),false,[]),_=>
        {var task=companion.State.Tasks.FirstOrDefault(x=>!x.Completed);return new(true,null,task is null?new(){["task"]="none"}:new(){["id"]=task.Id,["text"]=task.Text});});
        c.AddDiagnostic("productivity",()=>StableHash.OfState(new{companion.State.WorkStartedMs,companion.State.TotalWorkMs,Tasks=companion.State.Tasks.Count}));
    }
}

public sealed class EntertainmentPack : ITrustedExtension
{
    public ExtensionManifest Manifest { get; }=new("builtin.entertainment","Entertainment Pack",2,"1.0.0",
        ["skill.entertainment.play","event.EntertainmentCompleted","scenario.pack_play","object.ribbon","proposal.entertainment.ribbon"]);
    public void Register(ExtensionContext c)
    {
        c.AddSkill(new("entertainment.play",1,"Запустить безопасную игровую сцену",["entertainment.play","scenario.builtin"],new(),true,[EventKind.ScenarioRequested.ToString()]),_=>
        {var result=c.Simulation.StartAuthorizedScenario("play",EventSource.Skill);return new(result.Success,result.Error,new());});
        c.AddEvent("EntertainmentCompleted");c.AddObjectType("ribbon");c.AddScenario(new(){Id="pack_play",Title="Trusted pack play",StartStep="play",Steps=[new(){Id="play",Type="animation",AnimationId="yarn",DurationMs=900}]});
        c.AddProposalSource(new("entertainment.ribbon","toy_play",.12f,"Trusted Entertainment Pack предлагает игру с лентой"));
    }
}

public sealed class RoutinePack : ITrustedExtension
{
    public ExtensionManifest Manifest { get; }=new("builtin.routine","Routine Pack",2,"1.0.0",
        ["skill.routine.remind","event.RoutineDue","scenario.pack_rest","diagnostic.routine"]);
    public void Register(ExtensionContext c)
    {
        c.AddSkill(new("routine.remind",1,"Создать напоминание распорядка",["routine.reminder"],new(){["text"]=new("string",true)},false,[EventKind.ReminderRequested.ToString()]),call=>
            new(true,null,c.Simulation.Companion.State.QuietMode?new(){["deferred"]="true"}:new(){["text"]=call.Parameters["text"].GetString()??""}));
        c.AddEvent("RoutineDue");c.AddScenario(new(){Id="pack_rest",Title="Trusted pack rest",StartStep="rest",Steps=[new(){Id="rest",Type="animation",AnimationId="curl_up",DurationMs=900}]});
        c.AddDiagnostic("routine",()=>StableHash.OfState(new{c.Simulation.Companion.State.QuietMode,c.Simulation.Companion.State.DeferredReminders}));
    }
}

public sealed record ExtensionCatalogItem(string Id,string Name,int ApiVersion,string Version,IReadOnlyList<string> Capabilities);
public static class BuiltInExtensions
{
    public static IReadOnlyList<ITrustedExtension> Create()=>[new ProductivityPack(),new EntertainmentPack(),new RoutinePack()];
    public static IReadOnlyList<ExtensionCatalogItem> Catalog()=>Create().Select(x=>new ExtensionCatalogItem(x.Manifest.Id,x.Manifest.Name,x.Manifest.ApiVersion,x.Manifest.Version,x.Manifest.Capabilities)).ToArray();
    public static string ManifestJson()=>JsonSerializer.Serialize(Catalog(),new JsonSerializerOptions{WriteIndented=true});
}
