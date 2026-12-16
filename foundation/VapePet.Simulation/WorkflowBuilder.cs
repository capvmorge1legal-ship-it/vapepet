using System.Text.Json;
using VapePet.Core;

namespace VapePet.Simulation;

public sealed class WorkflowStep
{
    public string Id { get;set;}="";public string Type { get;set;}="action";public string Action { get;set;}="";public string SkillId { get;set;}="";
    public string Capability { get;set;}="";public Dictionary<string,string> Parameters { get;set;}=new(StringComparer.Ordinal);
    public string Next { get;set;}="";public string OnFalse { get;set;}="";public string ConditionKey { get;set;}="";public string ConditionValue { get;set;}="";
    public string WaitEvent { get;set;}="";public int MaxIterations { get;set;}=1;public int TimeoutMs { get;set;}=5000;
}
public sealed class WorkflowDocument
{
    public int Version { get;set;}=1;public string Id { get;set;}="";public string ExtensionId { get;set;}="";public string Title { get;set;}="";public string StartStep { get;set;}="";
    public List<WorkflowStep> Steps { get;set;}=[];
}
public sealed record WorkflowJournal(long TimeMs,string RunId,string WorkflowId,string StepId,string Status,string Detail);
public sealed record WorkflowResult(string RunId,string WorkflowId,string Outcome,bool Success,int Transitions,IReadOnlyList<WorkflowJournal> Journal,string Error);
public sealed record WorkflowPreview(string WorkflowId,IReadOnlyList<string> OrderedSteps,IReadOnlyList<string> Operations);

/// <summary>Explicit synchronous workflow runner over existing skills, CapabilityBroker and MockDesktopAdapter; no scheduler or worker.</summary>
public sealed class WorkflowBuilder
{
    private static readonly HashSet<string> Types=new(StringComparer.Ordinal){"action","condition","loop","wait_event"};
    private readonly Dictionary<string,WorkflowDocument> workflows=new(StringComparer.Ordinal);private readonly Dictionary<string,string> active=new(StringComparer.Ordinal);private readonly HashSet<string> cancelled=new(StringComparer.Ordinal);
    private readonly Queue<WorkflowJournal> journal=[];private readonly SkillEngine skills;private readonly IAutomationAdapter adapter;private readonly PermissionManager permissions;private readonly Func<ExtensionSandboxSession>? createSandbox;
    public WorkflowBuilder(SkillEngine skills,IAutomationAdapter adapter,PermissionManager permissions,Func<ExtensionSandboxSession>? createSandbox=null){this.skills=skills;this.adapter=adapter;this.permissions=permissions;this.createSandbox=createSandbox;}
    public IReadOnlyCollection<WorkflowDocument> Workflows=>workflows.Values;public IReadOnlyList<WorkflowJournal> Journal=>journal.ToArray();public int ActiveCount=>active.Count;
    public OperationResult Register(WorkflowDocument document)
    {
        var valid=Validate(document);if(!valid.Success)return valid;if(workflows.ContainsKey(document.Id))return OperationResult.Fail("Duplicate workflow ID");workflows.Add(document.Id,document);return OperationResult.Ok();
    }
    public OperationResult Validate(WorkflowDocument document)
    {
        if(document.Version!=1||!PackageEngine.ValidId(document.Id)||!PackageEngine.ValidId(document.ExtensionId)||document.Title.Length>200||document.Steps.Count==0||document.Steps.Count>128)return OperationResult.Fail("Workflow identity or limits invalid");
        var steps=document.Steps.Where(x=>x.Id.Length>0).GroupBy(x=>x.Id,StringComparer.Ordinal).ToDictionary(x=>x.Key,x=>x.First(),StringComparer.Ordinal);
        if(steps.Count!=document.Steps.Count||!steps.ContainsKey(document.StartStep))return OperationResult.Fail("Workflow step IDs or start invalid");
        foreach(var step in document.Steps)
        {
            if(step.Id.Length>80||!Types.Contains(step.Type)||step.MaxIterations is <1 or >32||step.TimeoutMs is <100 or >60000||step.Parameters.Count>16)return OperationResult.Fail("Workflow step limits invalid: "+step.Id);
            if(step.Next.Length>0&&!steps.ContainsKey(step.Next)||step.OnFalse.Length>0&&!steps.ContainsKey(step.OnFalse))return OperationResult.Fail("Workflow reference missing: "+step.Id);
            if(step.Type=="action")
            {
                if(step.Action=="skill.invoke"){if(!skills.Contains(step.SkillId))return OperationResult.Fail("Workflow skill missing: "+step.SkillId);}
                else if(step.Action is not("quiet.enable" or "pet.react" or "activity.lower" or "rest.start" or "notify")||step.Capability!="mock."+step.Action)return OperationResult.Fail("Workflow action is not allowlisted: "+step.Action);
            }
            if(step.Type=="condition"&&step.ConditionKey.Length==0||step.Type=="wait_event"&&step.WaitEvent.Length==0)return OperationResult.Fail("Condition/wait input missing");
        }
        var colors=new Dictionary<string,int>(StringComparer.Ordinal);bool Cycle(string id)
        {
            if(colors.GetValueOrDefault(id)==2)return false;if(colors.GetValueOrDefault(id)==1)return steps[id].Type!="loop";colors[id]=1;
            foreach(string next in new[]{steps[id].Next,steps[id].OnFalse})if(next.Length>0&&Cycle(next))return true;colors[id]=2;return false;
        }
        return steps.Keys.Any(Cycle)?OperationResult.Fail("Unbounded workflow cycle detected"):OperationResult.Ok();
    }
    public WorkflowPreview Preview(string id)
    {
        if(!workflows.TryGetValue(id,out var document))throw new InvalidDataException("Unknown workflow");var ordered=new List<string>();var seen=new HashSet<string>(StringComparer.Ordinal);string? current=document.StartStep;
        while(current?.Length>0&&seen.Add(current)){var step=document.Steps.Single(x=>x.Id==current);ordered.Add(step.Id);current=step.Next;}
        return new(id,ordered,document.Steps.Where(x=>x.Type=="action").Select(x=>x.Action=="skill.invoke"?"skill:"+x.SkillId:x.Action).ToArray());
    }
    public bool Cancel(string runId)=>active.ContainsKey(runId)&&cancelled.Add(runId);
    public WorkflowResult Run(string id,string runId,string triggerEvent,IReadOnlyDictionary<string,string> context,IReadOnlyDictionary<string,string> grants,long nowMs,ExtensionSandboxSession? sandbox=null)
    {
        if(!workflows.TryGetValue(id,out var document))return new(runId,id,"Rejected",false,0,[],"Unknown workflow");if(!active.TryAdd(runId,document.ExtensionId))return new(runId,id,"Rejected",false,0,[],"Duplicate run ID");
        sandbox??=createSandbox?.Invoke();
        permissions.Begin(runId,document.ExtensionId,nowMs);var output=new List<WorkflowJournal>();var steps=document.Steps.ToDictionary(x=>x.Id,StringComparer.Ordinal);var iterations=new Dictionary<string,int>(StringComparer.Ordinal);
        string? current=document.StartStep;string outcome="Completed",error="";int transitions=0;
        try
        {
            while(current?.Length>0)
            {
                if(cancelled.Remove(runId)||permissions.CancellationRequested(runId)){outcome="Cancelled";error="Cancellation or permission revocation requested";break;}
                if(++transitions>512||sandbox?.ChargeOperation(nowMs)==false){outcome="ResourceLimit";error="Workflow operation limit exceeded";break;}
                var step=steps[current];string status="Accepted",detail="";
                switch(step.Type)
                {
                    case "condition":current=context.TryGetValue(step.ConditionKey,out string? value)&&value==step.ConditionValue?step.Next:step.OnFalse;status="Condition";break;
                    case "loop":
                        int count=iterations.GetValueOrDefault(step.Id)+1;iterations[step.Id]=count;current=count>step.MaxIterations?step.OnFalse:step.Next;status="Loop";detail=count.ToString();break;
                    case "wait_event":
                        if(context.ContainsKey("event:"+step.WaitEvent)){current=step.Next;status="EventObserved";}else{current=step.OnFalse;status="TimedOut";detail=step.WaitEvent;}nowMs+=step.TimeoutMs;break;
                    case "action":
                        var result=ExecuteAction(document,step,grants,nowMs);status=result.Success?"Executed":"Failed";detail=result.Error??"";current=result.Success?step.Next:step.OnFalse;break;
                }
                Log(output,new(nowMs,runId,id,step.Id,status,detail));
            }
        }
        catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or TimeoutException){outcome="RecoveredAfterFailure";error=ex.Message;}
        finally{active.Remove(runId);cancelled.Remove(runId);permissions.End(runId);sandbox?.Dispose();}
        bool ok=outcome=="Completed"&&output.All(x=>x.Status is not"Failed" and not"TimedOut");return new(runId,id,outcome,ok,transitions,output,error);
    }
    public OperationResult RemoveExtension(string extensionId)
    {
        foreach(var run in active.Where(x=>x.Value==extensionId).Select(x=>x.Key))cancelled.Add(run);
        foreach(string id in workflows.Values.Where(x=>x.ExtensionId==extensionId).Select(x=>x.Id).ToArray())workflows.Remove(id);return OperationResult.Ok();
    }
    private OperationResult ExecuteAction(WorkflowDocument document,WorkflowStep step,IReadOnlyDictionary<string,string> grants,long nowMs)
    {
        if(step.Action=="skill.invoke")
        {
            var descriptor=skills.Catalog.FirstOrDefault(x=>x.Id==step.SkillId);if(descriptor is null)return OperationResult.Fail("Workflow skill missing");
            if(!permissions.Owns(document.ExtensionId,descriptor.Capabilities,grants))return OperationResult.Fail("Grant owner mismatch");var parameters=step.Parameters.ToDictionary(x=>x.Key,x=>ParseLiteral(x.Value),StringComparer.Ordinal);
            var result=skills.Invoke(step.SkillId,parameters,grants:grants);return result.Success?OperationResult.Ok():OperationResult.Fail(result.Error??"Skill rejected");
        }
        grants.TryGetValue(step.Capability,out string? grant);if(grant is null||!permissions.Authorize(document.ExtensionId,grant,step.Capability,nowMs))return OperationResult.Fail("Unauthorized workflow action");
        var command=new AutomationCommand(document.Id+":"+step.Id,step.Capability,step.Action,new(step.Parameters,StringComparer.Ordinal));return adapter.Execute(command,new AutomationExecutionPermit(command));
    }
    private void Log(List<WorkflowJournal> output,WorkflowJournal item){output.Add(item);journal.Enqueue(item);if(journal.Count>512)journal.Dequeue();}
    private static JsonElement ParseLiteral(string value){try{return JsonSerializer.Deserialize<JsonElement>(value);}catch(JsonException){return JsonSerializer.SerializeToElement(value);}}
}
