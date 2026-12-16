using VapePet.Core;

namespace VapePet.Simulation;

public sealed class EventRule
{
    public string Id { get;set;}="";public string ExtensionId { get;set;}="";public string Trigger { get;set;}="";public string WorkflowId { get;set;}="";public string EmitEvent { get;set;}="";
    public int Priority { get;set;}=50;public int CooldownMs { get;set;}=1000;public int WindowMs { get;set;}=60_000;public int MaxPerWindow { get;set;}=8;public bool Enabled { get;set;}=true;
    public long LastFiredMs { get;set;}=long.MinValue;public List<long> RecentFires { get;set;}=[];
}
public sealed record EventRuleFire(long TimeMs,string RuleId,string EventId,string Trigger,string Status,string Detail);
public sealed record RoutineDispatch(string EntryId,string SkillId,bool Success,string Status);

/// <summary>Bounded event reactions over existing workflows, Event/Routine contracts and SkillEngine.</summary>
public sealed class EventRuleEngine
{
    private readonly Dictionary<string,EventRule> rules=new(StringComparer.Ordinal);private readonly HashSet<string> eventIds=new(StringComparer.Ordinal);private readonly Queue<string> eventOrder=new();
    private readonly Queue<EventRuleFire> journal=[];private readonly WorkflowBuilder workflows;private readonly SkillEngine skills;
    public EventRuleEngine(WorkflowBuilder workflows,SkillEngine skills){this.workflows=workflows;this.skills=skills;}
    public IReadOnlyCollection<EventRule> Rules=>rules.Values;public IReadOnlyList<EventRuleFire> Journal=>journal.ToArray();
    public OperationResult Register(EventRule rule)
    {
        if(!PackageEngine.ValidId(rule.Id)||!PackageEngine.ValidId(rule.ExtensionId)||string.IsNullOrWhiteSpace(rule.Trigger)||rule.Trigger.Length>100||rule.EmitEvent.Length>100||
            rule.Priority is <0 or >100||rule.CooldownMs is <0 or >86_400_000||rule.WindowMs is <1000 or >86_400_000||rule.MaxPerWindow is <1 or >64||rules.ContainsKey(rule.Id))return OperationResult.Fail("Event rule identity or limits invalid");
        if(rule.WorkflowId.Length>0&&workflows.Workflows.All(x=>x.Id!=rule.WorkflowId))return OperationResult.Fail("Rule workflow missing");rules.Add(rule.Id,rule);
        if(HasReactionCycle()){rules.Remove(rule.Id);return OperationResult.Fail("Cyclic event reaction detected");}return OperationResult.Ok();
    }
    public IReadOnlyList<EventRuleFire> Publish(string eventId,string trigger,IReadOnlyDictionary<string,string> context,IReadOnlyDictionary<string,string> grants,long nowMs,int chainDepth=0)
    {
        var output=new List<EventRuleFire>();if(chainDepth>8||!eventIds.Add(eventId)){output.Add(new(nowMs,"",eventId,trigger,"DuplicateSuppressed",""));return output;}
        eventOrder.Enqueue(eventId);while(eventIds.Count>1024&&eventOrder.TryDequeue(out string? id))eventIds.Remove(id);
        var ordered=rules.Values.Where(x=>x.Enabled&&x.Trigger==trigger).OrderByDescending(x=>x.Priority).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();int fired=0;
        foreach(var rule in ordered)
        {
            if(fired>=16){Log(output,new(nowMs,rule.Id,eventId,trigger,"RateSuppressed","Chain event budget"));continue;}
            if(rule.LastFiredMs!=long.MinValue&&nowMs-rule.LastFiredMs<rule.CooldownMs){Log(output,new(nowMs,rule.Id,eventId,trigger,"CooldownSuppressed",""));continue;}
            rule.RecentFires.RemoveAll(x=>nowMs-x>=rule.WindowMs);if(rule.RecentFires.Count>=rule.MaxPerWindow){Log(output,new(nowMs,rule.Id,eventId,trigger,"RateSuppressed",""));continue;}
            rule.LastFiredMs=nowMs;rule.RecentFires.Add(nowMs);fired++;
            if(rule.WorkflowId.Length==0){Log(output,new(nowMs,rule.Id,eventId,trigger,"Fired","No-op declarative reaction"));}
            else
            {
                var result=workflows.Run(rule.WorkflowId,"rule-"+rule.Id+"-"+eventId,trigger,context,grants,nowMs);
                Log(output,new(nowMs,rule.Id,eventId,trigger,result.Success?"Fired":"Failed",result.Outcome+":"+result.Error));
            }
            if(rule.EmitEvent.Length>0)output.AddRange(Publish(eventId+"->"+rule.Id,rule.EmitEvent,context,grants,nowMs,chainDepth+1));
        }
        return output;
    }
    public IReadOnlyList<RoutineDispatch> DispatchRoutines(RoutineEngine routines,IReadOnlyDictionary<string,string> grants)
    {
        var output=new List<RoutineDispatch>();foreach(var routine in routines.Tick())
        {
            if(routine.Status=="SkippedQuiet"){output.Add(new(routine.EntryId,routine.Action,false,routine.Status));continue;}
            if(!skills.Contains(routine.Action)){output.Add(new(routine.EntryId,routine.Action,false,"UnknownOrDeniedSkill"));continue;}
            var result=skills.Invoke(routine.Action,new(),grants:grants);output.Add(new(routine.EntryId,routine.Action,result.Success,result.Success?"Executed":result.Error??"Rejected"));
        }
        return output;
    }
    public bool SetEnabled(string id,bool enabled){if(!rules.TryGetValue(id,out var rule))return false;rule.Enabled=enabled;return true;}
    public OperationResult RemoveExtension(string extensionId){foreach(string id in rules.Values.Where(x=>x.ExtensionId==extensionId).Select(x=>x.Id).ToArray())rules.Remove(id);return OperationResult.Ok();}
    private bool HasReactionCycle()
    {
        var colors=new Dictionary<string,int>(StringComparer.Ordinal);bool Visit(string id)
        {
            if(colors.GetValueOrDefault(id)==2)return false;if(colors.GetValueOrDefault(id)==1)return true;colors[id]=1;var rule=rules[id];
            foreach(var next in rules.Values.Where(x=>x.Trigger==rule.EmitEvent))if(Visit(next.Id))return true;colors[id]=2;return false;
        }
        return rules.Keys.Any(Visit);
    }
    private void Log(List<EventRuleFire> output,EventRuleFire item){output.Add(item);journal.Enqueue(item);if(journal.Count>512)journal.Dequeue();}
}
